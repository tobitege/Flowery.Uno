const { test, expect } = require("@playwright/test");
const { readFileSync } = require("node:fs");
const { mkdir, writeFile } = require("node:fs/promises");
const path = require("node:path");

const expression = readFileSync(path.join(__dirname, "../carousel-drawer.browser.js"), "utf8");
// Debug builds can contain IDE endpoints, but CI does not run Uno's remote-control server.
const unavailableDevServer = /^WebSocket connection to 'wss?:\/\/[^/]+\/rc' failed: Error in connection establishment: net::ERR_(CONNECTION_REFUSED|ADDRESS_UNREACHABLE)$/;

for (const group of ["normal", "missing"]) {
    test(`Drawer with ${group} state group`, async ({ page, baseURL }, testInfo) => {
        await mkdir(testInfo.outputDir, { recursive: true });
        const errors = [];
        const consoleLog = [];
        const runtimeCacheMisses = new Map();
        const loadedRuntimes = new Set();
        const origin = new URL(baseURL).origin;
        // Chromium reports a cache miss on cold startup before the runtime is fetched.
        // Match the exact console URL to a successful fetch in this page, regardless of event delivery order.
        const isLocalRuntime = url => url.startsWith(`${origin}/`) &&
            /^\/_framework\/dotnet\.native\.[a-z0-9]+\.wasm$/.test(new URL(url).pathname);
        page.on("response", response => {
            const url = response.url();
            if (isLocalRuntime(url) && response.status() === 200 && response.request().resourceType() === "fetch" &&
                response.headers()["content-type"] === "application/wasm")
                loadedRuntimes.add(url);
        });
        page.on("pageerror", error => errors.push(error.message));
        page.on("console", message => {
            consoleLog.push(`${message.type()}: ${message.text()}`);
            if (message.type() !== "error" || unavailableDevServer.test(message.text()))
                return;
            const url = message.location().url;
            if (message.text() === "Failed to load resource: net::ERR_CACHE_MISS" && isLocalRuntime(url))
                runtimeCacheMisses.set(url, (runtimeCacheMisses.get(url) ?? 0) + 1);
            else
                errors.push(message.text());
        });
        try {
            await page.goto(`/?drawer-test=${group}`);
            await expect.poll(() => page.evaluate(async () => {
                if (!globalThis.Module?.getAssemblyExports) return false;
                try {
                    const exports = await Module.getAssemblyExports("Flowery.Uno.Gallery.Core");
                    exports.Flowery.Uno.Gallery.MainView.GetDrawerProbeState();
                    return true;
                } catch (error) {
                    // The exports can exist before MainView.Loaded registers the probe.
                    return String(error);
                }
            }), { timeout: 90000, message: "The Debug Gallery drawer probe must be ready." }).toBe(true);

            const report = await page.evaluate(expression);
            const reportPath = testInfo.outputPath("drawer-results.json");
            await writeFile(reportPath, JSON.stringify(report, null, 2));
            await testInfo.attach("drawer-results", {
                path: reportPath,
                contentType: "application/json"
            });
            expect(report.passed).toBe(true);
            expect(report.missingGroup).toBe(group === "missing");
            expect(report.results).toHaveLength(4);
            for (const [url, count] of runtimeCacheMisses) {
                if (count !== 1 || !loadedRuntimes.has(url))
                    errors.push(`Unrecovered WASM runtime cache miss: ${url}`);
            }
            expect(errors).toEqual([]);
        } finally {
            const consolePath = testInfo.outputPath("browser-console.txt");
            await writeFile(consolePath, consoleLog.concat(errors.map(error => `ERROR: ${error}`)).join("\n"));
            await testInfo.attach("browser-console", {
                path: consolePath,
                contentType: "text/plain"
            });
        }
    });
}
