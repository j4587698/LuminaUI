using Avalonia;
using Avalonia.Headless;
using LuminaUI;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(LuminaUI.Tests.TestAppBuilder))]

namespace LuminaUI.Tests;

[CollectionDefinition("Localization state", DisableParallelization = true)]
public sealed class LocalizationStateCollection;

/// <summary>
/// Hosts the headless application every <c>[AvaloniaFact]</c> runs inside.
/// </summary>
/// <remarks>
/// No standalone <c>FluentTheme</c> is registered, on purpose. LuminaTheme embeds the Fluent base
/// theme it patches when the host has none, and the whole suite is meant to fail loudly if that
/// ever stops working — adding a standalone <c>FluentTheme</c> here would hide exactly the
/// regression we care about. The Charts theme only adds palette resources on top.
/// </remarks>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<TestApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>The application shell used by the headless tests.</summary>
public sealed class TestApp : Application
{
    /// <inheritdoc />
    public override void Initialize()
    {
        // Same registration as the demo app: core theme first, then every optional package.
        Styles.Add(new LuminaTheme());
        Styles.Add(new LuminaUI.ColorPicker.LuminaColorPickerTheme());
        Styles.Add(new LuminaUI.DataGrid.LuminaDataGridTheme());
        Styles.Add(new LuminaUI.TreeDataGrid.LuminaTreeDataGridTheme());
        Styles.Add(new LuminaUI.Charts.LuminaChartsTheme());
        Styles.Add(new LuminaUI.Markdown.LuminaMarkdownTheme());
    }
}
