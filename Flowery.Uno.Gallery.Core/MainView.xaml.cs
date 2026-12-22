using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;
using Flowery.Controls;
using Flowery.Helpers;
using Flowery.Localization;
using Flowery.Theming;
using Flowery.Uno.Gallery.Examples;
using Flowery.Uno.Gallery.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
#if __WASM__
using Microsoft.UI.Xaml.Media.Animation;
#endif
using Windows.Foundation;
using Windows.Storage;

namespace Flowery.Uno.Gallery
{
    public sealed partial class MainView : UserControl
    {
        private const string HomeTabHeader = "Sidebar_Home";
        private const double MinContentWidth = 400;
        private const double MaxSidebarWidthPercent = 0.35;
        private const double HeaderCollapseScrollThreshold = 20;
        // Below this width (phones in portrait) the header uses a smaller title and logo
        private const double NarrowHeaderWidth = 560;
        // Central diagnostics log can grow unbounded during log storms; keep disabled for now.
        // Runtime-readonly flag to avoid CS0162 warnings.
        private static readonly bool EnableCentralDiagnosticsLog = false;

        private readonly Dictionary<string, Func<FrameworkElement>> _categoryFactories;
        private readonly Dictionary<string, SidebarCategory> _categoriesByName;
        private FrameworkElement? _activeCategoryContent;
        private HomePage? _homePage;
        private readonly StringBuilder _diagnosticsLog = new();
        private bool _isHeaderCollapsed;
        private bool _isLandscape;
        private readonly bool _collapsesIntros;
        private ICollapsibleIntroExample? _collapsibleIntro;
        private Thickness _categoryTitleBarPadding = new(24, 4, 24, 20);
        private bool _isHeaderNarrow;
        private bool _isInlinePaneCollapsedByUser;
        private bool? _isCollapsedLayout;
        private bool _hasRenderedFrame;
        private bool _isWaitingForFirstFrame;
        private string _licenseText = "2025, 2026 - MIT licensed";
        private readonly bool _isMobilePlatform;
        private ScrollViewer? _currentScrollViewer;
        private readonly RectangleGeometry _headerClip = new();
        private bool _suppressScrollEvents;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _scrollSuppressTimer;
        private bool _deferInitialSidebarSelection = true;
        private bool _initialRestoreQueued;
        private string? _deferredInitialTabHeader;
        private string? _deferredInitialSectionId;
#if __WASM__
        private long _paneOpenCallbackToken;
        private long _paneDisplayModeCallbackToken;
        private VisualStateGroup? _paneDisplayStates;
        private bool _isWaitingForPaneClosure;
#endif

        public MainView() : this(IsMobilePlatform)
        {
        }

        /// <param name="collapsesIntros">Hide the header and let the category title bar fold the intro of a page that has one
        /// (<see cref="ICollapsibleIntroExample"/>), as on phones.</param>
        public MainView(bool collapsesIntros)
        {
            _collapsesIntros = collapsesIntros;

            // Ensure Gallery localization is initialized before the sidebar resolves strings.
            _ = GalleryLocalization.Instance;
            FloweryLocalization.RefreshBindings();

            InitializeComponent();
            if (EnableCentralDiagnosticsLog)
            {
                GalleryDiagnostics.MessageLogged += OnDiagnosticsMessageLogged;
                FloweryDiagnostics.MessageLogged += OnDiagnosticsMessageLogged;
            }
            DaisyBaseContentControl.GlobalNeumorphicIntensity = 0.25;

            if (HeaderBorder != null)
            {
                HeaderBorder.Clip = _headerClip;
                HeaderBorder.SizeChanged += OnHeaderSizeChanged;
                UpdateHeaderClip();
            }

            SidebarPaneBorder?.RegisterPropertyChangedCallback(Border.PaddingProperty, OnSidebarPanePaddingChanged);

            _isMobilePlatform = IsMobilePlatform;

            // Kept alive by its Loaded/Unloaded subscriptions on this view
            if (_isMobilePlatform && SidebarPaneBorder != null && HeaderBorder != null && MainContentHost != null)
                _ = new GallerySafeAreaPadding(this, SidebarPaneBorder, HeaderBorder, MainContentHost);

            // Show platform hint in header
            if (MitLicenseText != null)
            {
                var platform = GetPlatformName();
                _licenseText = $"2025, 2026 - MIT licensed ({platform})";
                MitLicenseText.Text = $" - {_licenseText}";
            }

            UpdateFlowDirection();
            FloweryLocalization.CultureChanged += OnCultureChanged;

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            SizeChanged += OnSizeChanged;

            _categoryFactories = new Dictionary<string, Func<FrameworkElement>>(StringComparer.OrdinalIgnoreCase)
            {
                ["Sidebar_Home"] = CreateHomePage,
                ["Sidebar_Actions"] = GetOrCreateActionsExamples,
                ["Sidebar_Cards"] = () => new CardsExamples(),
                ["Sidebar_Carousel"] = () => new CarouselExamples(),
#if __WASM__ //&& (HAS_UNO_SKIA || __UNO_SKIA__ || __SKIA__ || HAS_UNO_SKIA_WEBASSEMBLY_BROWSER || __UNO_SKIA_WEBASSEMBLY_BROWSER__)
                ["Sidebar_CarouselGL"] = () => new CarouselGlExamples(),
#if FLOWERY_GL_TRANSITIONS
                ["Sidebar_CarouselGLTransitions"] = () => new CarouselGlTransitionsExamples(),
#endif
#endif
                ["Sidebar_Patterns"] = () => new PatternsExamples(),
                ["Sidebar_DataDisplay"] = () => new DataDisplayExamples(),
                ["Sidebar_DateDisplay"] = () => new DateDisplayExamples(),
                ["Sidebar_DataInput"] = () => new DataInputExamples(),
                ["Sidebar_Divider"] = () => new DividerExamples(),
                ["Sidebar_Feedback"] = () => new FeedbackExamples(),
                ["Sidebar_Layout"] = () => new LayoutExamples(),
                ["Sidebar_Navigation"] = () => new NavigationExamples(),
                ["Sidebar_Theming"] = () => new ThemingExamples(),
                ["Sidebar_LightweightStyling"] = () => new StylingExamples(),
                ["Sidebar_ProductThemes"] = () => new ProductThemesExamples(),
                ["Sidebar_Effects"] = () => new EffectsExamples(),
                ["Sidebar_Scaling"] = () => new ScalingExamples(),
                ["Sidebar_CustomControls"] = () => new CustomControls(),
                ["Sidebar_FlowKanban"] = () => new FlowKanbanExample(),
                ["Sidebar_Scheduler"] = () => new SchedulerExamples(),
                ["Sidebar_ColorPicker"] = () => new ColorPickerExamples(),
                ["Sidebar_Showcase"] = () => new ShowcaseExamples(),
            };

            var categories = GallerySidebarData.CreateCategories();
            _categoriesByName = categories.ToDictionary(category => category.Name, StringComparer.OrdinalIgnoreCase);

            if (ComponentSidebar != null)
            {
                ComponentSidebar.Categories = categories;
                ComponentSidebar.AvailableLanguages = GallerySidebarData.CreateLanguages();
            }

            // Always render Home first for fast first content, then restore last selection after first UI pass.
            NavigateToCategory(HomeTabHeader);
        }

        private void OnCultureChanged(object? sender, string cultureName)
        {
            SuppressScrollEvents();
            DispatcherQueue.TryEnqueue(() =>
            {
                UpdateFlowDirection();
                if (_activeCategoryContent != null && CategoryTitle != null && CategoryTitle.Tag is string key)
                {
                    CategoryTitle.Text = FloweryLocalization.GetString(key);
                }
            });
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            DaisyThemeManager.ThemeChanged += OnThemeChanged;
            FlowerySizeManager.SizeChanged += OnGlobalSizeChanged;
            ApplyTheme();

#if __WASM__
            MainSplitView.ApplyTemplate();
            if (VisualTreeHelper.GetChildrenCount(MainSplitView) > 0 &&
                VisualTreeHelper.GetChild(MainSplitView, 0) is FrameworkElement templateRoot)
            {
                VisualStateGroup? ignoredGroup = null;
                PreparePaneStateTest(templateRoot, ref ignoredGroup);
                _paneDisplayStates = VisualStateManager.GetVisualStateGroups(templateRoot)
                    .FirstOrDefault(group => !ReferenceEquals(group, ignoredGroup) && group.Name == "DisplayModeStates" &&
                        group.States.Any(state => state.Name == "Closed"));
            }
            if (_paneDisplayStates != null)
            {
                _paneDisplayStates.CurrentStateChanged += OnPaneDisplayStateChanged;
            }
            else
            {
                GalleryDiagnostics.Log("SplitView display states are unavailable. GL overlays remain paused until the pane is collapsed.");
            }
            _paneOpenCallbackToken = MainSplitView.RegisterPropertyChangedCallback(
                SplitView.IsPaneOpenProperty, OnPaneStateChanged);
            _paneDisplayModeCallbackToken = MainSplitView.RegisterPropertyChangedCallback(
                SplitView.DisplayModeProperty, OnPaneStateChanged);
            UpdateCarouselOverlaySuspension();
#endif
            if (_isMobilePlatform)
            {
                _isLandscape = ActualWidth > ActualHeight;

                if (!_isLandscape)
                    SetHeaderCollapsed(false);

                if (_activeCategoryContent != null && _currentScrollViewer == null)
                    AttachScrollHandler(_activeCategoryContent);
            }

            ApplySizeToGalleryElements(FlowerySizeManager.CurrentSize);
            QueueDeferredInitialNavigation();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            DaisyThemeManager.ThemeChanged -= OnThemeChanged;
            FlowerySizeManager.SizeChanged -= OnGlobalSizeChanged;
#if __WASM__
            MainSplitView.UnregisterPropertyChangedCallback(SplitView.IsPaneOpenProperty, _paneOpenCallbackToken);
            MainSplitView.UnregisterPropertyChangedCallback(SplitView.DisplayModeProperty, _paneDisplayModeCallbackToken);
            StopWatchingPaneClosure();
            ReleasePaneStateTest();
            if (_paneDisplayStates != null)
            {
                _paneDisplayStates.CurrentStateChanged -= OnPaneDisplayStateChanged;
                _paneDisplayStates = null;
            }
            Flowery.Effects.CarouselGlOverlayService.Instance.SetSuspended(false);
#if FLOWERY_GL_TRANSITIONS
            Effects.CarouselGlTransitionOverlayService.Instance.SetSuspended(false);
#endif
#endif
            if (EnableCentralDiagnosticsLog)
            {
                GalleryDiagnostics.MessageLogged -= OnDiagnosticsMessageLogged;
                FloweryDiagnostics.MessageLogged -= OnDiagnosticsMessageLogged;
            }
        }

        private void OnThemeChanged(object? sender, string themeName) => ApplyTheme();

#if __WASM__
        partial void PreparePaneStateTest(FrameworkElement templateRoot, ref VisualStateGroup? ignoredGroup);
        partial void ReleasePaneStateTest();

        private void OnPaneStateChanged(DependencyObject sender, DependencyProperty property)
        {
            // IsPaneOpen changes before Uno starts the closing transition.
            // Keep the overlays paused until DisplayModeStates reports its completion.
            if (_paneDisplayStates != null &&
                MainSplitView.DisplayMode == SplitViewDisplayMode.Overlay && !MainSplitView.IsPaneOpen &&
                _paneDisplayStates.CurrentState?.Name != "Closed")
                return;

            UpdateCarouselOverlaySuspension();
        }

        private void OnPaneDisplayStateChanged(object? sender, VisualStateChangedEventArgs e)
        {
            if (e.NewState?.Name == "Closed")
                UpdateCarouselOverlaySuspension();
        }

        private void UpdateCarouselOverlaySuspension()
        {
            // DOM overlays cannot be covered by a pane drawn inside the Skia canvas.
            // A reloaded view can still have an active closing storyboard.
            var closing = _paneDisplayStates?.Transitions.Any(transition =>
                transition.To == "Closed" && transition.Storyboard?.GetCurrentState() == ClockState.Active) == true;
            if (_paneDisplayStates == null)
                closing = IsPaneVisible();
            var suspended = MainSplitView.DisplayMode == SplitViewDisplayMode.Overlay && (MainSplitView.IsPaneOpen || closing);
            if (_paneDisplayStates == null && suspended && !MainSplitView.IsPaneOpen)
            {
                if (!_isWaitingForPaneClosure)
                {
                    _isWaitingForPaneClosure = true;
                    CompositionTarget.Rendering += OnPaneClosureRendering;
                }
            }
            else
            {
                StopWatchingPaneClosure();
            }
            Flowery.Effects.CarouselGlOverlayService.Instance.SetSuspended(suspended);
#if FLOWERY_GL_TRANSITIONS
            Effects.CarouselGlTransitionOverlayService.Instance.SetSuspended(suspended);
#endif
        }

        private bool IsPaneVisible()
        {
            if (!SidebarPaneBorder.IsLoaded)
                return false;

            for (DependencyObject? element = SidebarPaneBorder; element != null; element = VisualTreeHelper.GetParent(element))
            {
                if (element is UIElement { Visibility: Visibility.Collapsed })
                    return false;
                if (ReferenceEquals(element, MainSplitView))
                    return true;
            }

            return false;
        }

        private void OnPaneClosureRendering(object? sender, object e) => UpdateCarouselOverlaySuspension();

        private void StopWatchingPaneClosure()
        {
            if (!_isWaitingForPaneClosure)
                return;

            CompositionTarget.Rendering -= OnPaneClosureRendering;
            _isWaitingForPaneClosure = false;
        }
#endif

        private void ApplyTheme()
        {
            if (RootGrid != null)
                RootGrid.Background = DaisyResourceLookup.GetBrush("DaisyBase100Brush");

            if (CategoryTitleBar != null)
            {
                CategoryTitleBar.Background = DaisyResourceLookup.GetBrush("DaisyBase200Brush");
                CategoryTitleBar.BorderBrush = DaisyResourceLookup.GetBrush("DaisyBase300Brush");
            }

            if (CategoryTitle != null)
            {
                CategoryTitle.Foreground = DaisyResourceLookup.GetBrush("DaisyBaseContentBrush");
            }

            // Update chevron fills for category title
            var primaryBrush = DaisyResourceLookup.GetBrush("DaisyPrimaryBrush");
            if (primaryBrush != null && CategoryChevrons?.Child is StackPanel chevronPanel)
            {
                foreach (var child in chevronPanel.Children)
                {
                    if (child is Microsoft.UI.Xaml.Shapes.Path path)
                    {
                        path.Fill = primaryBrush;
                    }
                }
            }
        }

        private void OnDiagnosticsMessageLogged(object? sender, string message)
        {
            if (EnableCentralDiagnosticsLog)
                AppendDiagnosticsMessage(message);
        }

        private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
        {
            _ = sender;
            _ = e;

            UpdateHeaderClip();
        }

        private void UpdateHeaderClip()
        {
            if (HeaderBorder == null)
                return;

            var width = HeaderBorder.ActualWidth;
            var height = HeaderBorder.ActualHeight;

            if (width <= 0 || height <= 0)
                return;

            _headerClip.Rect = new Rect(0, 0, width, height);
        }

        // GallerySafeAreaPadding pads the pane on mobile (e.g. the camera cutout on the left in landscape). Widen the pane by that
        // padding so the size-dependent sidebar is not clipped on the right.
        private void OnSidebarPanePaddingChanged(DependencyObject sender, DependencyProperty dp) => UpdateSidebarPaneWidth();

        private void UpdateSidebarPaneWidth()
        {
            if (MainSplitView == null || SidebarPaneBorder == null)
                return;

            var padding = SidebarPaneBorder.Padding;
            MainSplitView.OpenPaneLength = ComponentSidebar.SidebarWidth + padding.Left + padding.Right;

            if (ActualWidth > 0)
                UpdateResponsiveLayout(ActualWidth);
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateResponsiveLayout(e.NewSize.Width);

            if (!_isMobilePlatform)
                return;

            var wasLandscape = _isLandscape;
            _isLandscape = e.NewSize.Width > e.NewSize.Height;

            if (wasLandscape && !_isLandscape && _isHeaderCollapsed)
            {
                SetHeaderCollapsed(false);
            }
            else if (!_isLandscape && _isHeaderCollapsed)
            {
                SetHeaderCollapsed(false);
            }
        }

        private void UpdateResponsiveLayout(double width)
        {
            if (MainSplitView == null)
                return;

            var paneLength = MainSplitView.OpenPaneLength;
            var contentWidthIfInline = width - paneLength;
            var sidebarPercent = width > 0 ? paneLength / width : 0;

            var shouldCollapse = contentWidthIfInline < MinContentWidth || sidebarPercent > MaxSidebarWidthPercent;

            if (_hasRenderedFrame)
            {
                // Only act when the layout switches between narrow and wide; otherwise a layout update (e.g. the
                // pane's safe-area padding changing as it opens) would close the overlay pane the user just opened.
                if (shouldCollapse != _isCollapsedLayout)
                {
                    _isCollapsedLayout = shouldCollapse;

                    // Close before switching to Overlay and switch to Inline before opening,
                    // so each change moves the pane through a single visual state transition.
                    if (shouldCollapse)
                    {
                        MainSplitView.IsPaneOpen = false;
                        MainSplitView.DisplayMode = SplitViewDisplayMode.Overlay;
                    }
                    else
                    {
                        MainSplitView.DisplayMode = SplitViewDisplayMode.Inline;
                        MainSplitView.IsPaneOpen = !_isInlinePaneCollapsedByUser;
                    }
                }
            }
            else if (!_isWaitingForFirstFrame)
            {
                // WinUI ignores pane changes made before the SplitView has loaded, and a pane that starts open
                // stays visible when it is first closed. The pane therefore starts closed (see MainView.xaml)
                // and is opened or closed here once rendering has started.
                _isWaitingForFirstFrame = true;
                CompositionTarget.Rendering += OnFirstFrameRendering;
            }

            SetHeaderNarrow(width > 0 && width < NarrowHeaderWidth);
        }

        private void SetHeaderNarrow(bool narrow)
        {
            if (narrow == _isHeaderNarrow)
                return;

            _isHeaderNarrow = narrow;

            if (HeaderLogo != null)
            {
                HeaderLogo.Width = narrow ? 36 : 48;
                HeaderLogo.Height = narrow ? 36 : 48;
                HeaderLogo.Margin = new Thickness(0, 0, narrow ? 8 : 12, 0);
            }

            // Narrow: license text goes to its own row under "Created by"
            if (MitLicenseText != null)
            {
                Grid.SetRow(MitLicenseText, narrow ? 1 : 0);
                Grid.SetColumn(MitLicenseText, narrow ? 0 : 2);
                Grid.SetColumnSpan(MitLicenseText, narrow ? 3 : 1);
                MitLicenseText.Text = narrow ? _licenseText : $" - {_licenseText}";
            }

            SetHeaderCollapsed(_isHeaderCollapsed);
        }

        private void OnFirstFrameRendering(object? sender, object e)
        {
            CompositionTarget.Rendering -= OnFirstFrameRendering;
            _isWaitingForFirstFrame = false;
            _hasRenderedFrame = true;
            UpdateResponsiveLayout(ActualWidth);
        }

        private void HamburgerButton_Click(object sender, RoutedEventArgs e)
        {
            if (MainSplitView != null)
            {
                MainSplitView.IsPaneOpen = !MainSplitView.IsPaneOpen;

                // Remember a collapsed inline pane so resizing or rotating does not reopen it
                if (MainSplitView.DisplayMode == SplitViewDisplayMode.Inline)
                    _isInlinePaneCollapsedByUser = !MainSplitView.IsPaneOpen;
            }
        }

        private HomePage CreateHomePage()
        {
            var homePage = new HomePage();
            _homePage = homePage;
            homePage.BrowseComponentsRequested += OnBrowseComponentsRequested;
            homePage.OpenGitHubRequested += OnOpenGitHubRequested;
            homePage.OpenUnoRepoRequested += OnOpenUnoRepoRequested;
            if (_diagnosticsLog.Length > 0)
            {
                homePage.SetDiagnosticsText(_diagnosticsLog.ToString());
            }
            return homePage;
        }

        private ActionsExamples GetOrCreateActionsExamples()
        {
            var actionsExamples = new ActionsExamples();
            actionsExamples.OpenModalRequested += OnOpenModalRequested;
            actionsExamples.OpenModalWithRadiiRequested += OnOpenModalWithRadiiRequested;
            return actionsExamples;
        }

        private void OnBrowseComponentsRequested(object? sender, EventArgs e)
        {
            NavigateToCategory("Sidebar_Actions", "button");
        }

        private void OnOpenGitHubRequested(object? sender, EventArgs e)
        {
            OpenGitHubLink();
        }

        private void OnOpenUnoRepoRequested(object? sender, EventArgs e)
        {
            OpenUnoRepoLink();
        }

        private void OnOpenModalRequested(object? sender, EventArgs e)
        {
            if (DemoModal == null)
                return;

            DemoModal.TopLeftRadius = 16;
            DemoModal.TopRightRadius = 16;
            DemoModal.BottomLeftRadius = 16;
            DemoModal.BottomRightRadius = 16;
            SetModalTitle("Hello!");
            DemoModal.IsOpen = true;
        }

        private void OnOpenModalWithRadiiRequested(object? sender, ModalRadiiEventArgs e)
        {
            if (DemoModal == null)
                return;

            DemoModal.TopLeftRadius = e.TopLeft;
            DemoModal.TopRightRadius = e.TopRight;
            DemoModal.BottomLeftRadius = e.BottomLeft;
            DemoModal.BottomRightRadius = e.BottomRight;
            SetModalTitle(e.Title);
            DemoModal.IsOpen = true;
        }

        private void SetModalTitle(string title)
        {
            if (ModalTitle != null)
                ModalTitle.Text = title;
        }

        private void NavigateToCategory(string tabHeader, string? sectionId = null)
        {
            if (MainContentHost == null)
                return;

            if (CategoryTitle != null)
            {
                CategoryTitle.Text = FloweryLocalization.GetString(tabHeader);
                CategoryTitle.Tag = tabHeader;
            }

            if (CategoryTitleBar != null)
                CategoryTitleBar.Visibility = tabHeader == "Sidebar_Home" ? Visibility.Collapsed : Visibility.Visible;

            var newContent = GetOrCreateCategoryContent(tabHeader);
            var contentChanged = !ReferenceEquals(_activeCategoryContent, newContent);

            if (contentChanged)
            {
                if (_activeCategoryContent != null)
                {
                    MainContentHost.Children.Remove(_activeCategoryContent);
                }

                if (!MainContentHost.Children.Contains(newContent))
                    MainContentHost.Children.Add(newContent);

                newContent.Visibility = Visibility.Visible;
                _activeCategoryContent = newContent;
            }

            if (sectionId != null && newContent is IScrollableExample scrollable)
            {
                if (contentChanged)
                {
                    DispatcherQueue.TryEnqueue(() => scrollable.ScrollToSection(sectionId));
                }
                else
                {
                    scrollable.ScrollToSection(sectionId);
                }
            }

            if (_isMobilePlatform && contentChanged)
            {
                DispatcherQueue.TryEnqueue(() => AttachScrollHandler(newContent));
            }

            // A page with a collapsible intro gives the height to its demo: the header hides, and the category title bar
            // folds the intro, which starts folded on a new page.
            var intro = _collapsesIntros ? newContent as ICollapsibleIntroExample : null;
            if (contentChanged && intro != null)
                intro.IsIntroVisible = false;
            if (!ReferenceEquals(intro, _collapsibleIntro))
            {
                if (_collapsibleIntro != null)
                {
                    _collapsibleIntro.FoldsIntro = false;
                    _collapsibleIntro.IntroVisibilityChanged -= OnIntroVisibilityChanged;
                }
                if (intro != null)
                {
                    intro.FoldsIntro = true;
                    intro.IntroVisibilityChanged += OnIntroVisibilityChanged;
                }
                _collapsibleIntro = intro;
            }
            UpdateCollapsibleIntro();
        }

        // The page folds its intro itself, such as for its editor; the arrow of the title bar follows.
        private void OnIntroVisibilityChanged(object? sender, EventArgs e) => UpdateCollapsibleIntro();

        // Phones and tablets.
        private static bool IsMobilePlatform => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

        private void UpdateCollapsibleIntro()
        {
            var intro = _collapsibleIntro;
            // A header that collapsed on scroll in landscape would leave the title bar small; this page keeps it at the size
            // of the app.
            if (intro != null && _isHeaderCollapsed)
            {
                SetHeaderCollapsed(false);
                ApplySizeToGalleryElements(FlowerySizeManager.CurrentSize);
            }
            if (HeaderBorder?.Child is UIElement header)
            {
                // The border stays, so the safe-area padding keeps the title bar below the status bar.
                header.Visibility = intro == null ? Visibility.Visible : Visibility.Collapsed;
                HeaderBorder.MinHeight = intro != null && _isMobilePlatform ? 1 : 0;
            }
            if (CategoryMenuButton != null)
                CategoryMenuButton.Visibility = intro != null ? Visibility.Visible : Visibility.Collapsed;
            if (CategoryIntroToggle != null)
            {
                CategoryIntroToggle.Visibility = intro != null ? Visibility.Visible : Visibility.Collapsed;
                CategoryIntroToggle.RenderTransform = new RotateTransform { Angle = intro?.IsIntroVisible == true ? 180 : 0 };
            }
            SetCategoryTitleBarPadding(_categoryTitleBarPadding);
        }

        // While the bar folds an intro it is a compact toggle, with the same small space above and below the title.
        private void SetCategoryTitleBarPadding(Thickness padding)
        {
            _categoryTitleBarPadding = padding;
            if (CategoryTitleBar != null)
                CategoryTitleBar.Padding = _collapsibleIntro == null ? padding : new Thickness(padding.Left, 6, padding.Right, 6);
        }

        private void CategoryTitleBar_Tapped(object sender, TappedRoutedEventArgs e) =>
            ToggleCategoryIntro(e.OriginalSource as DependencyObject);

        /// <summary>A tap on the category title bar at <paramref name="source"/>: folds or shows the intro of the page.
        /// A tap on the menu button opens the sidebar only.</summary>
        public void ToggleCategoryIntro(DependencyObject? source)
        {
            if (_collapsibleIntro is not { } intro || IsInsideButton(source))
                return;
            intro.IsIntroVisible = !intro.IsIntroVisible;
        }

        private static bool IsInsideButton(DependencyObject? element)
        {
            for (; element != null; element = VisualTreeHelper.GetParent(element))
            {
                if (element is ButtonBase)
                    return true;
            }
            return false;
        }

        private FrameworkElement GetOrCreateCategoryContent(string tabHeader)
        {
            FrameworkElement newContent;
            if (_categoryFactories.TryGetValue(tabHeader, out var factory))
            {
                try
                {
                    newContent = factory();
                }
                catch (Exception ex)
                {
                    ReportCategoryFailure(tabHeader, ex);
                    if (_categoriesByName.TryGetValue(tabHeader, out var category))
                    {
                        newContent = new CategoryPlaceholderView(category);
                    }
                    else
                    {
                        newContent = new CategoryPlaceholderView(new SidebarCategory { Name = tabHeader });
                    }
                }
            }
            else if (_categoriesByName.TryGetValue(tabHeader, out var category))
            {
                newContent = new CategoryPlaceholderView(category);
            }
            else
            {
                newContent = new CategoryPlaceholderView(new SidebarCategory { Name = tabHeader });
            }

            return newContent;
        }

        private void ReportCategoryFailure(string tabHeader, Exception ex)
        {
            var message = FormatCategoryFailureMessage(tabHeader, ex);
            AppendDiagnosticsMessage(message);
            _ = LogCategoryFailureAsync(message);
        }

        private void AppendDiagnosticsMessage(string message)
        {
            if (!EnableCentralDiagnosticsLog)
                return;
            if (string.IsNullOrWhiteSpace(message))
                return;

            _diagnosticsLog.AppendLine(message);
            _homePage?.AppendDiagnostics(message);
        }

        private static string FormatCategoryFailureMessage(string tabHeader, Exception ex)
        {
            return $"{DateTimeOffset.Now:O} [Gallery] Category '{tabHeader}' failed: {ex}";
        }

        private static async Task LogCategoryFailureAsync(string message)
        {
            try
            {
                System.Diagnostics.Debug.WriteLine(message);
                var folder = ApplicationData.Current.LocalFolder;
                var file = await folder.CreateFileAsync("flowery-gallery.log", CreationCollisionOption.OpenIfExists);
                await FileIO.AppendTextAsync(file, message + Environment.NewLine);
            }
            catch
            {
            }
        }

        private void AttachScrollHandler(FrameworkElement content)
        {
            if (_currentScrollViewer != null)
            {
                _currentScrollViewer.ViewChanged -= OnContentViewChanged;
                _currentScrollViewer = null;
            }

            var scrollViewer = FindFirstScrollViewer(content);
            if (scrollViewer != null)
            {
                _currentScrollViewer = scrollViewer;
                _currentScrollViewer.ViewChanged += OnContentViewChanged;
            }
        }

        private void OnContentViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
        {
            if (_suppressScrollEvents)
                return;

            // The header stays hidden while a page folds its intro.
            if (!_isLandscape || _collapsibleIntro != null)
                return;

            if (sender is not ScrollViewer scrollViewer)
                return;

            var shouldCollapse = scrollViewer.VerticalOffset > HeaderCollapseScrollThreshold;
            if (shouldCollapse != _isHeaderCollapsed)
            {
                SetHeaderCollapsed(shouldCollapse);
            }
        }

        private void SuppressScrollEvents()
        {
            _suppressScrollEvents = true;

            var queue = DispatcherQueue;
            if (queue == null)
                return;

            if (_scrollSuppressTimer == null)
            {
                _scrollSuppressTimer = queue.CreateTimer();
                _scrollSuppressTimer.Interval = TimeSpan.FromMilliseconds(1);
                _scrollSuppressTimer.Tick += OnScrollSuppressTimerTick;
            }

            _scrollSuppressTimer.Stop();
            _scrollSuppressTimer.Start();
        }

        private void OnScrollSuppressTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
        {
            sender.Stop();
            _suppressScrollEvents = false;
        }

        private void SetHeaderCollapsed(bool collapsed)
        {
            _isHeaderCollapsed = collapsed;

            if (HeaderPanel == null || SubtitleRow == null || HeaderTitle == null)
                return;

            if (collapsed)
            {
                SubtitleRow.Visibility = Visibility.Collapsed;
                HeaderTitle.FontSize = 16;
                if (HeaderContentGrid != null)
                    HeaderContentGrid.Margin = new Thickness(12, 6, 16, 4);
                if (HeaderOrbRight != null)
                    HeaderOrbRight.Visibility = Visibility.Collapsed;
                if (HeaderOrbLeft != null)
                    HeaderOrbLeft.Visibility = Visibility.Collapsed;
                if (HeaderAccentBar != null)
                    HeaderAccentBar.Height = 2;
                SetCategoryTitleBarPadding(new Thickness(16, 2, 16, 6));
                if (CategoryTitle != null)
                    CategoryTitle.FontSize = 16;
                if (CategoryChevrons != null)
                    CategoryChevrons.Visibility = Visibility.Collapsed;
            }
            else
            {
                SubtitleRow.Visibility = Visibility.Visible;
                HeaderTitle.FontSize = _isHeaderNarrow ? 22 : 28;
                if (HeaderContentGrid != null)
                    HeaderContentGrid.Margin = new Thickness(12, 16, 16, 8);
                if (HeaderOrbRight != null)
                    HeaderOrbRight.Visibility = Visibility.Visible;
                if (HeaderOrbLeft != null)
                    HeaderOrbLeft.Visibility = Visibility.Visible;
                if (HeaderAccentBar != null)
                    HeaderAccentBar.Height = 3;
                SetCategoryTitleBarPadding(new Thickness(24, 4, 24, 20));
                if (CategoryTitle != null)
                    CategoryTitle.FontSize = 22;
                if (CategoryChevrons != null)
                    CategoryChevrons.Visibility = Visibility.Visible;
            }
        }

        private void UpdateFlowDirection()
        {
            FlowDirection = FloweryLocalization.Instance.IsRtl
                ? FlowDirection.RightToLeft
                : FlowDirection.LeftToRight;
        }

        public void ComponentSidebar_ItemSelected(object sender, SidebarItemSelectedEventArgs e)
        {
            if (_deferInitialSidebarSelection &&
                !string.Equals(e.Item.TabHeader, HomeTabHeader, StringComparison.OrdinalIgnoreCase))
            {
                _deferredInitialTabHeader = e.Item.TabHeader;
                _deferredInitialSectionId = e.Item.Id;
                return;
            }

            NavigateToCategory(e.Item.TabHeader, e.Item.Id);
            if (MainSplitView != null && MainSplitView.DisplayMode == SplitViewDisplayMode.Overlay)
            {
                MainSplitView.IsPaneOpen = false;
            }
        }

        public void CloseModalBtn_Click(object sender, RoutedEventArgs e)
        {
            _ = sender;
            _ = e;

            if (DemoModal != null)
                DemoModal.IsOpen = false;
        }

        public void OpenGitHub_Click(object sender, RoutedEventArgs e)
        {
            _ = sender;
            _ = e;

            OpenGitHubLink();
        }

        public void CaptureAllScreenshots_Click(object sender, RoutedEventArgs e)
        {
            _ = sender;
            _ = e;
        }

        private static void OpenGitHubLink()
        {
            // Process.Start is not supported on iOS/tvOS
            if (OperatingSystem.IsIOS() || OperatingSystem.IsTvOS())
                return;

            const string url = "https://www.github.com/tobitege";
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private static void OpenUnoRepoLink()
        {
            // Process.Start is not supported on iOS/tvOS
            if (OperatingSystem.IsIOS() || OperatingSystem.IsTvOS())
                return;

            const string url = "https://github.com/unoplatform/uno";
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private static string GetPlatformName()
        {
#if __WASM__ || HAS_UNO_WASM
            return "Browser";
#elif __ANDROID__
            return "Android";
#elif __IOS__
            return "iOS";
#elif DESKTOP || __DESKTOP__ || __UNO_SKIA__ || HAS_UNO_SKIA || __SKIA__
            // Skia Desktop (includes Windows Skia, Linux, macOS)
            if (OperatingSystem.IsMacOS())
                return "macOS";
            if (OperatingSystem.IsLinux())
                return "Linux";
            return "Desktop";
#elif WINDOWS
            // Native WinUI on Windows
            return "Windows";
#else
            return "Unknown";
#endif
        }

        private void OnGlobalSizeChanged(object? sender, DaisySize newSize)
        {
            SuppressScrollEvents();
            ApplySizeToGalleryElements(newSize);
        }

        private void ApplySizeToGalleryElements(DaisySize size)
        {
            ComponentSidebar.SidebarWidth = FlowerySizeManager.GetSidebarWidth(size);
            UpdateSidebarPaneWidth();

            if (CategoryTitle != null)
            {
                CategoryTitle.FontSize = size switch
                {
                    DaisySize.ExtraSmall => 16,
                    DaisySize.Small => 18,
                    DaisySize.Medium => 22,
                    DaisySize.Large => 26,
                    DaisySize.ExtraLarge => 30,
                    _ => 22
                };
            }

            if (CategoryTitleBar != null)
            {
                var padding = size switch
                {
                    DaisySize.ExtraSmall => new Thickness(16, 2, 16, 8),
                    DaisySize.Small => new Thickness(20, 3, 20, 14),
                    DaisySize.Medium => new Thickness(24, 4, 24, 20),
                    DaisySize.Large => new Thickness(28, 6, 28, 24),
                    DaisySize.ExtraLarge => new Thickness(32, 8, 32, 28),
                    _ => new Thickness(24, 4, 24, 20)
                };
                SetCategoryTitleBarPadding(padding);
            }

            if (CategoryChevrons != null)
            {
                var chevronSize = size switch
                {
                    DaisySize.ExtraSmall => (Width: 16.0, Height: 10.0),
                    DaisySize.Small => (Width: 20.0, Height: 12.0),
                    DaisySize.Medium => (Width: 24.0, Height: 14.0),
                    DaisySize.Large => (Width: 28.0, Height: 16.0),
                    DaisySize.ExtraLarge => (Width: 32.0, Height: 18.0),
                    _ => (Width: 24.0, Height: 14.0)
                };
                CategoryChevrons.Width = chevronSize.Width;
                CategoryChevrons.Height = chevronSize.Height;
            }
        }

        /// <summary>
        /// Iteratively enumerates the visual tree to avoid StackOverflow.
        /// </summary>
        private static IEnumerable<DependencyObject> EnumerateVisualTree(DependencyObject root)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);

            while (queue.Count > 0)
            {
                var element = queue.Dequeue();
                yield return element;

                int count = VisualTreeHelper.GetChildrenCount(element);
                for (int i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(element, i);
                    if (child != null)
                    {
                        queue.Enqueue(child);
                    }
                }
            }
        }

        private void QueueDeferredInitialNavigation()
        {
            if (_initialRestoreQueued)
                return;

            _initialRestoreQueued = true;

            if (DispatcherQueue == null)
            {
                ApplyDeferredInitialNavigation();
                return;
            }

            // Two low-priority hops to let the Home view render before navigating to a heavy restored page.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ApplyDeferredInitialNavigation);
            });
        }

        private void ApplyDeferredInitialNavigation()
        {
            _deferInitialSidebarSelection = false;

            if (string.IsNullOrWhiteSpace(_deferredInitialTabHeader) ||
                string.Equals(_deferredInitialTabHeader, HomeTabHeader, StringComparison.OrdinalIgnoreCase))
            {
                _deferredInitialTabHeader = null;
                _deferredInitialSectionId = null;
                return;
            }

            NavigateToCategory(_deferredInitialTabHeader, _deferredInitialSectionId);
            _deferredInitialTabHeader = null;
            _deferredInitialSectionId = null;
        }

        private static ScrollViewer? FindFirstScrollViewer(DependencyObject root)
        {
            foreach (var element in EnumerateVisualTree(root))
            {
                if (element is ScrollViewer viewer)
                    return viewer;
            }

            return null;
        }
    }
}
