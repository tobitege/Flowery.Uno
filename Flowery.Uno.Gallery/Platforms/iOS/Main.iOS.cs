using Uno.UI.Hosting;

namespace Flowery.Uno.Gallery.iOS;

public class EntryPoint
{
    // This is the main entry point of the application.
    public static void Main(string[] args)
    {
        // Uno 7 changes the iOS settings domain; preserve existing gallery settings before starting the host.
        global::Uno.Storage.ApplicationDataMigrator.MigrateSettings();

        var host = UnoPlatformHostBuilder.Create()
            .App(() => new App())
            .UseAppleUIKit()
            .Build();

        host.Run();
    }
}
