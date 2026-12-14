using System;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Media;
using LuminaUI.Controls;
using LuminaUI.Localization;
using LuminaUI.Demo.ViewModels;

namespace LuminaUI.Demo.Views;

public partial class SandboxRootView : UserControl
{
    private static readonly TimeSpan AndroidBackExitWindow = TimeSpan.FromSeconds(2);

    private const string StaticShowcaseViewModel = "StaticShowcaseViewModel";
    private bool _hasNavigated;

    private DateTimeOffset _lastUnhandledAndroidBackRequestedAt;

    private static readonly string[] RouteKeys =
    [
        "NavLogin",
        "NavDesignSystem",
        "NavLocalizationResources",
        "NavColors",
        "NavFoundation",
        "NavCards",
        "NavGroupBox",
        "NavImages",
        "NavVideo",
        "NavAvatarBadge",
        "NavButtons",
        "NavButtonGroup",
        "NavLoading",
        "NavAutoCompleteBox",
        "NavDropDownButton",
        "NavSplitButton",
        "NavCommandBar",
        "NavPopConfirm",
        "NavNotificationCard",
        "NavHeaderedContentControl",
        "NavItemsControl",
        "NavVirtualizingWrapView",
        "NavSplitView",
        "NavNavigationPage",
        "NavDrawerPage",
        "NavTabbedPage",
        "NavCarousel",
        "NavTransitioningContentControl",
        "NavBreadcrumb",
        "NavTabStrip",
        "NavTabControl",
        "NavTextInputs",
        "NavInputOtp",
        "NavForm",
        "NavMultiSelect",
        "NavTagInput",
        "NavCascader",
        "NavBanner",
        "NavLoadingContainer",
        "NavSelection",
        "NavPickers",
        "NavColorPicker",
        "NavDateRangePicker",
        "NavRange",
        "NavRangeSlider",
        "NavPagination",
        "NavTimeline",
        "NavSteps",
        "NavEmpty",
        "NavDescriptions",
        "NavProperties",
        "NavRating",
        "NavCollections",
        "NavDataGrid",
        "NavTreeDataGrid",
        "NavCharts",
        "NavChartsBar",
        "NavChartsScatter",
        "NavChartsSpline",
        "NavChartsCombo",
        "NavChartsPieRadar",
        "NavAutoScrollText",
        "NavMarkdown",
        "NavFloatingWindow",
        "NavIndexedList",
        "NavLinkedCategory",
        "NavTabsExpanders",
        "NavShell",
        "NavMenus",
        "NavOverlays",
        "NavOverlayScope",
        "NavWindowDialogs",
        "NavLayout",
        "NavMotion",
        "NavMobileRoot",
        "NavSettings"
    ];

    public SandboxNotificationCenter NotificationCenter { get; } = new();

    public SandboxRootView()
    {
        InitializeComponent();
        RegisterRoutes();

        AppShell.UnhandledBackRequested += OnUnhandledBackRequested;
        Loaded += OnLoaded;
    }

    private void OnUnhandledBackRequested(object? sender, LuminaBackRequestedEventArgs e)
    {
        if (!OperatingSystem.IsAndroid())
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (now - _lastUnhandledAndroidBackRequestedAt <= AndroidBackExitWindow)
        {
            _lastUnhandledAndroidBackRequestedAt = default;
            e.Handled = DemoPlatformServices.TryExitApplication();
            return;
        }

        _lastUnhandledAndroidBackRequestedAt = now;
        e.Handled = true;
        NotificationCenter.Show(
            LuminaLocalization.Get(SandboxLocalization.AppTitle),
            LuminaLocalization.Get("Sandbox.Back.ExitHint"),
            NotificationType.Information,
            AndroidBackExitWindow);
    }

    public void NavigateToRoute(string routeKey, bool closeMenuOnNavigate = false)
    {
        AppShell.NavigateTo(routeKey, closeMenuOnNavigate);
    }

    public bool ToggleShellMenu()
    {
        AppShell.IsMenuOpen = !AppShell.IsMenuOpen;
        return AppShell.IsMenuOpen;
    }

    public void ShowMenuNotification(string title, string message, NotificationType type)
    {
        NotificationCenter.Show(title, message, type, TimeSpan.FromSeconds(2.8));
    }

    public void ShowAboutDialog()
    {
        AppShell.ShowDialog(new LuminaDialog
        {
            Title = LuminaLocalization.Get(SandboxLocalization.MenuAbout),
            Content = new LuminaUI.Demo.Views.Popups.AboutDialogView()
        });
    }

    private void OnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_hasNavigated)
        {
            return;
        }

        _hasNavigated = true;
        AppShell.NavigateTo("NavDesignSystem", closeMenuOnNavigate: false);
    }

    private void RegisterRoutes()
    {
        foreach (var routeKey in RouteKeys)
        {
            AppShell.RegisterRoute(routeKey, () => CreateRoutePage(routeKey));
        }
    }

    private Control CreateRoutePage(string navigationName)
    {
        var page = CreatePage(navigationName);
        var sourceInfo = GetSourceInfo(navigationName);
        var routePage = sourceInfo == null
            ? page
            : new ShowcaseReferencePage(page, sourceInfo);

        return routePage;
    }

    private Control CreatePage(string navigationName)
    {
        return navigationName switch
        {
            "NavLogin" => new LoginPage(() => AppShell.NavigateTo("NavDesignSystem", closeMenuOnNavigate: false)),
            "NavDesignSystem" => new DesignSystemPage(),
            "NavLocalizationResources" => new LocalizationResourcesShowcasePage(),
            "NavColors" => new ColorsShowcasePage(),
            "NavFoundation" => new FoundationShowcasePage(),

            "NavCards" => new CardShowcasePage(),
            "NavGroupBox" => new GroupBoxShowcasePage(),
            "NavImages" => new ImageShowcasePage(),
            "NavVideo" => new VideoShowcasePage(),
            "NavAvatarBadge" => new AvatarBadgeShowcasePage(),
            "NavButtons" => new ButtonShowcasePage(),
            "NavButtonGroup" => new ButtonGroupShowcasePage(),
            "NavLoading" => new LoadingShowcasePage(),
            "NavAutoCompleteBox" => new AutoCompleteBoxShowcasePage(),
            "NavDropDownButton" => new DropDownButtonShowcasePage(),
            "NavSplitButton" => new SplitButtonShowcasePage(),
            "NavCommandBar" => new CommandBarShowcasePage(),
            "NavPopConfirm" => new PopConfirmShowcasePage(),
            "NavNotificationCard" => new NotificationCardShowcasePage(NotificationCenter),
            "NavHeaderedContentControl" => new HeaderedContentControlShowcasePage(),
            "NavItemsControl" => new ItemsControlShowcasePage(),
            "NavVirtualizingWrapView" => new VirtualizingWrapViewShowcasePage(),
            "NavSplitView" => new SplitViewShowcasePage(),
            "NavNavigationPage" => new NavigationPageShowcasePage(),
            "NavDrawerPage" => new DrawerPageShowcasePage(),
            "NavTabbedPage" => new TabbedPageShowcasePage(),
            "NavCarousel" => new CarouselShowcasePage(),
            "NavTransitioningContentControl" => new TransitioningContentControlShowcasePage(),
            "NavBreadcrumb" => new BreadcrumbShowcasePage(),
            "NavTabStrip" => new TabStripShowcasePage(),
            "NavTabControl" => new TabControlShowcasePage(),
            "NavTextInputs" => new TextInputShowcasePage(),
            "NavInputOtp" => new InputOtpShowcasePage(),
            "NavForm" => new FormShowcasePage(),
            "NavMultiSelect" => new MultiSelectShowcasePage(),
            "NavTagInput" => new TagInputShowcasePage(),
            "NavCascader" => new CascaderShowcasePage(),
            "NavBanner" => new BannerShowcasePage(),
            "NavLoadingContainer" => new LoadingContainerShowcasePage(),
            "NavSelection" => new SelectionShowcasePage(),
            "NavPickers" => new PickerShowcasePage(),
            "NavColorPicker" => new ColorPickerShowcasePage(),
            "NavDateRangePicker" => new DateRangePickerShowcasePage(),
            "NavRange" => new RangeShowcasePage(),
            "NavRangeSlider" => new RangeSliderShowcasePage(),
            "NavPagination" => new PaginationShowcasePage(),
            "NavTimeline" => new TimelineShowcasePage(),
            "NavSteps" => new StepsShowcasePage(),
            "NavEmpty" => new EmptyShowcasePage(),
            "NavDescriptions" => new DescriptionsShowcasePage(),
            "NavProperties" => new PropertiesShowcasePage(),
            "NavRating" => new RatingShowcasePage(),
            "NavCollections" => new CollectionShowcasePage(),
            "NavDataGrid" => new DataGridShowcasePage(),
            "NavTreeDataGrid" => new TreeDataGridShowcasePage(),
            "NavCharts" => new ChartsShowcasePage(),
            "NavChartsBar" => new ChartsBarShowcasePage(),
            "NavChartsScatter" => new ChartsScatterShowcasePage(),
            "NavChartsSpline" => new ChartsSplineShowcasePage(),
            "NavChartsCombo" => new ChartsComboShowcasePage(),
            "NavChartsPieRadar" => new ChartsPieRadarShowcasePage(),
            "NavAutoScrollText" => new AutoScrollTextShowcasePage(),
            "NavMarkdown" => new MarkdownShowcasePage(),
            "NavFloatingWindow" => new FloatingWindowShowcasePage(),
            "NavIndexedList" => new IndexedListShowcasePage(),
            "NavLinkedCategory" => new LinkedCategoryListShowcasePage(),
            "NavTabsExpanders" => new TabsExpanderShowcasePage(),

            "NavShell" => new ShellShowcasePage(),
            "NavMenus" => new MenuFlyoutShowcasePage(),
            "NavOverlays" => new OverlaysShowcasePage(),
            "NavOverlayScope" => new OverlayScopeShowcasePage(),
            "NavWindowDialogs" => new WindowDialogShowcasePage(),
            "NavLayout" => new LayoutShowcasePage(),
            "NavMotion" => new MotionShowcasePage(),
            "NavMobileRoot" => new MobileRootShowcasePage(),

            "NavSettings" => new SettingsPage(),

            _ => new DetailContentPage()
        };
    }

    private static ShowcaseSourceInfo? GetSourceInfo(string navigationName)
    {
        return navigationName switch
        {
            "NavLogin" => Source("Root/LoginPage", "LoginPageViewModel"),
            "NavDesignSystem" => Source("Design/DesignSystemPage", "DesignSystemPageViewModel"),
            "NavLocalizationResources" => Source("Design/LocalizationResourcesShowcasePage", "LocalizationResourcesShowcaseViewModel"),
            "NavColors" => Source("Design/ColorsShowcasePage", "ColorsShowcaseViewModel"),
            "NavFoundation" => Source("Design/FoundationShowcasePage", "FoundationShowcaseViewModel"),

            "NavCards" => Source("Components/CardShowcasePage", "CardShowcaseViewModel"),
            "NavGroupBox" => Source("Components/GroupBoxShowcasePage", StaticShowcaseViewModel),
            "NavImages" => Source("Components/ImageShowcasePage", "ImageShowcaseViewModel"),
            "NavAvatarBadge" => Source("Components/AvatarBadgeShowcasePage", "AvatarBadgeShowcaseViewModel"),
            "NavButtons" => Source("Components/ButtonShowcasePage", "ButtonShowcaseViewModel"),
            "NavButtonGroup" => Source("Components/ButtonGroupShowcasePage", "ButtonGroupShowcaseViewModel"),
            "NavLoading" => Source("Components/LoadingShowcasePage", "LoadingShowcaseViewModel"),
            "NavAutoCompleteBox" => Source("Components/AutoCompleteBoxShowcasePage", "AutoCompleteBoxShowcaseViewModel"),
            "NavDropDownButton" => Source("Components/DropDownButtonShowcasePage", "DropDownButtonShowcaseViewModel"),
            "NavSplitButton" => Source("Components/SplitButtonShowcasePage", "SplitButtonShowcaseViewModel"),
            "NavCommandBar" => Source("Components/CommandBarShowcasePage", "CommandBarShowcaseViewModel"),
            "NavPopConfirm" => Source("Components/PopConfirmShowcasePage", "PopConfirmShowcaseViewModel"),
            "NavNotificationCard" => Source("Components/NotificationCardShowcasePage", "NotificationCardShowcaseViewModel"),
            "NavHeaderedContentControl" => Source("Components/HeaderedContentControlShowcasePage", StaticShowcaseViewModel),
            "NavItemsControl" => Source("Components/ItemsControlShowcasePage", StaticShowcaseViewModel),
            "NavVirtualizingWrapView" => Source("Components/VirtualizingWrapViewShowcasePage", "VirtualizingWrapViewShowcaseViewModel"),
            "NavSplitView" => Source("Components/SplitViewShowcasePage", StaticShowcaseViewModel),
            "NavNavigationPage" => Source("Components/NavigationPageShowcasePage", "NavigationPageShowcaseViewModel"),
            "NavDrawerPage" => Source("Components/DrawerPageShowcasePage", "DrawerPageShowcaseViewModel"),
            "NavTabbedPage" => Source("Components/TabbedPageShowcasePage", StaticShowcaseViewModel),
            "NavCarousel" => Source("Components/CarouselShowcasePage", "CarouselShowcaseViewModel"),
            "NavTransitioningContentControl" => Source("Components/TransitioningContentControlShowcasePage", "TransitioningContentControlShowcaseViewModel"),
            "NavBreadcrumb" => Source("Components/BreadcrumbShowcasePage", "BreadcrumbShowcaseViewModel"),
            "NavTabStrip" => Source("Components/TabStripShowcasePage", StaticShowcaseViewModel),
            "NavTabControl" => Source("Components/TabControlShowcasePage", StaticShowcaseViewModel),
            "NavTextInputs" => Source("Components/TextInputShowcasePage", "TextInputShowcaseViewModel"),
            "NavInputOtp" => Source("Components/InputOtpShowcasePage", "InputOtpShowcaseViewModel"),
            "NavForm" => Source("Components/FormShowcasePage", "FormShowcaseViewModel"),
            "NavMultiSelect" => Source("Components/MultiSelectShowcasePage", "MultiSelectShowcaseViewModel"),
            "NavTagInput" => Source("Components/TagInputShowcasePage", "TagInputShowcaseViewModel"),
            "NavCascader" => Source("Components/CascaderShowcasePage", "CascaderShowcaseViewModel"),
            "NavBanner" => Source("Components/BannerShowcasePage", "BannerShowcaseViewModel"),
            "NavLoadingContainer" => Source("Components/LoadingContainerShowcasePage", "LoadingContainerShowcaseViewModel"),
            "NavSelection" => Source("Components/SelectionShowcasePage", StaticShowcaseViewModel),
            "NavPickers" => Source("Components/PickerShowcasePage", StaticShowcaseViewModel),
            "NavColorPicker" => Source("Components/ColorPickerShowcasePage", "ColorPickerShowcaseViewModel"),
            "NavDateRangePicker" => Source("Components/DateRangePickerShowcasePage", "DateRangePickerShowcaseViewModel"),
            "NavRange" => Source("Components/RangeShowcasePage", "RangeShowcaseViewModel"),
            "NavRangeSlider" => Source("Components/RangeSliderShowcasePage", "RangeSliderShowcaseViewModel"),
            "NavPagination" => Source("Components/PaginationShowcasePage", "PaginationShowcaseViewModel"),
            "NavTimeline" => Source("Components/TimelineShowcasePage", "TimelineShowcaseViewModel"),
            "NavSteps" => Source("Components/StepsShowcasePage", "StepsShowcaseViewModel"),
            "NavEmpty" => Source("Components/EmptyShowcasePage", "EmptyShowcaseViewModel"),
            "NavDescriptions" => Source("Components/DescriptionsShowcasePage", "DescriptionsShowcaseViewModel"),
            "NavProperties" => Source("Components/PropertiesShowcasePage", "PropertiesShowcaseViewModel"),
            "NavRating" => Source("Components/RatingShowcasePage", "RatingShowcaseViewModel"),
            "NavCollections" => Source("Components/CollectionShowcasePage", StaticShowcaseViewModel),
            "NavDataGrid" => Source("Components/DataGridShowcasePage", "DataGridShowcaseViewModel"),
            "NavTreeDataGrid" => Source("Components/TreeDataGridShowcasePage", "TreeDataGridShowcaseViewModel"),
            "NavCharts" => Source("Components/ChartsShowcasePage", "ChartsShowcaseViewModel"),
            "NavChartsBar" => Source("Components/ChartsBarShowcasePage", "ChartsBarShowcaseViewModel"),
            "NavChartsScatter" => Source("Components/ChartsScatterShowcasePage", "ChartsScatterShowcaseViewModel"),
            "NavChartsSpline" => Source("Components/ChartsSplineShowcasePage", "ChartsSplineShowcaseViewModel"),
            "NavChartsCombo" => Source("Components/ChartsComboShowcasePage", "ChartsComboShowcaseViewModel"),
            "NavChartsPieRadar" => Source("Components/ChartsPieRadarShowcasePage", "ChartsPieRadarShowcaseViewModel"),
            "NavAutoScrollText" => Source("Components/AutoScrollTextShowcasePage", StaticShowcaseViewModel),
            "NavMarkdown" => Source("Components/MarkdownShowcasePage", StaticShowcaseViewModel),
            "NavFloatingWindow" => Source("Components/FloatingWindowShowcasePage", StaticShowcaseViewModel),
            "NavIndexedList" => Source("Components/IndexedListShowcasePage", "IndexedListShowcaseViewModel"),
            "NavLinkedCategory" => Source("Components/LinkedCategoryListShowcasePage", "LinkedCategoryListShowcaseViewModel"),
            "NavTabsExpanders" => Source("Components/TabsExpanderShowcasePage", StaticShowcaseViewModel),

            "NavShell" => Source("Patterns/ShellShowcasePage", StaticShowcaseViewModel),
            "NavMenus" => Source("Patterns/MenuFlyoutShowcasePage", StaticShowcaseViewModel),
            "NavOverlays" => Source("Patterns/OverlaysShowcasePage", "OverlaysShowcaseViewModel"),
            "NavOverlayScope" => Source("Patterns/OverlayScopeShowcasePage", "OverlayScopeShowcaseViewModel"),
            "NavWindowDialogs" => Source("Popups/WindowDialogShowcasePage", "WindowDialogShowcaseViewModel"),
            "NavLayout" => Source("Patterns/LayoutShowcasePage", StaticShowcaseViewModel),
            "NavMotion" => Source("Patterns/MotionShowcasePage", "MotionShowcaseViewModel"),
            "NavMobileRoot" => Source("Patterns/MobileRootShowcasePage", StaticShowcaseViewModel),

            "NavSettings" => Source("Settings/SettingsPage", "SettingsPageViewModel"),

            _ => null
        };
    }

    private static ShowcaseSourceInfo Source(string viewPath, string viewModelName)
    {
        return new ShowcaseSourceInfo(
            $"Views/{viewPath}.axaml",
            $"Views/{viewPath}.axaml.cs",
            $"ViewModels/{viewModelName}.cs");
    }
}
