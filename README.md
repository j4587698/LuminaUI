# LuminaUI

[中文说明](README.zh-CN.md)

LuminaUI is an Avalonia 12 component library for desktop, browser, and mobile-style application shells. It provides a shared visual system, reusable controls, navigation primitives, overlays, localization support, optional themed integrations for ColorPicker, DataGrid, and TreeDataGrid, plus themed packages for Charts, Markdown, and cross-platform Video playback.

The NuGet packages target `.NET 8`, `.NET 9`, `.NET 10`, and `.NET 11`. All demo hosts (desktop, browser, Android, and iOS) compile for `.NET 11`. The current Avalonia version is `12.2.0`; ColorPicker tracks Avalonia while DataGrid remains on `12.1.2` until its separate repository ships a 12.2 release.

Backdrop blur updates automatically. The deprecated `AcrylicCached` and `Cached` modes now use live blur instead of a frozen snapshot; `RefreshBackdrop()` and `Refresh()` remain for compatibility but do nothing.

## Packages

| Package | Purpose |
| --- | --- |
| `LuminaUI` | Core theme, semantic resources, controls, shell, navigation, overlays, localization, and motion helpers. |
| `LuminaUI.ColorPicker` | Lumina theme integration for Avalonia ColorPicker and ColorView. |
| `LuminaUI.DataGrid` | Lumina theme integration for Avalonia DataGrid. |
| `LuminaUI.TreeDataGrid` | Lumina theme integration for TreeDataGrid.Avalonia. |
| `LuminaUI.Charts` | Lumina-themed, custom-drawn chart controls: line/area, bar, scatter, pie/donut, and radar. |
| `LuminaUI.Markdown` | Lumina-themed Markdown renderer: headings, lists, tables, code blocks, quotes, images, and clickable links. |
| `LuminaUI.Video` | Cross-platform Avalonia video player (`VideoView`, `VideoPlayerControl`) with GPU-accelerated backends for Windows (D3D11), Android (ExoPlayer + Skia OES), Linux (`libmpv` OpenGL/VA-API), macOS/iOS (AVFoundation + Metal), and Browser WebAssembly (HTML5 `<video>` + WebGL2 Skia direct). |

## Features

- Light and dark theme dictionaries with semantic color, border, surface, glass, and shadow tokens.
- Application shell primitives: `LuminaWindow`, `LuminaShell`, `LuminaOverlayHost`, `LuminaPage`, dialogs, bottom sheets, and toast surfaces.
- Foundation controls: cards, glass surfaces, group boxes, images, avatars, badges, loading states, skeletons, empty states, and disabled containers.
- Action controls: buttons, toggle buttons, repeat buttons, button groups, drop-down buttons, split buttons, command bars, and pop confirmations.
- Navigation and layout: navigation view, navigation pages, drawer pages, tab pages, tab strips, tab controls, carousel, breadcrumb, split view, and transitioning content.
- Data entry and display: text inputs, OTP input, forms, selection controls, pickers, date range picker, range slider, pagination, descriptions, properties, timeline, steps, indexed lists, and linked categories.
- Charts: a themable chart family including Cartesian line/area, grouped bar, scatter, spline, step-line, and combo/mixed series; plus pie/donut and radar charts. Configurable numeric/category axes, custom tick steps and label formatters, per-pixel decimation for large series, hover crosshairs and slice/polygon tooltips, reactive live data via observable collections, animated data-change transitions (including continuous live-stream morph), and fixed-axis viewports for real-time dashboards.
- Markdown: a Markdig-backed renderer whose document tree is themed by Lumina - headings, lists, tables, code blocks, quotes, images and clickable links, with selection and copy.
- Video: `VideoView` and templated `VideoPlayerControl` with a dark frosted-glass floating toolbar (play/pause, ±10s skip, stop, buffered seek bar, playback speed `0.5x–2x`, loop toggle, 3-state volume/mute, fullscreen, center play/replay badge & buffering spinner, keyboard shortcuts, and structured `VideoErrorCode`). Backed by native GPU pipelines on Windows (MediaPlayer + D3D11 shared textures), Android (Media3 ExoPlayer + direct Skia OES), Linux (`libmpv` OpenGL + VA-API hardware decoding with software fallback), macOS/iOS (AVFoundation + Skia Metal), and Browser WebAssembly (HTML5 `<video>` + direct WebGL2 Skia with Canvas 2D fallback). See [src/LuminaUI.Video/README.md](src/LuminaUI.Video/README.md) for platform details.
- Localization resources with application-level override support.
- Shared demo project with Desktop, Browser, Android, and iOS hosts.

## Quick Start

Reference the packages or projects you need, then register the theme in `App.axaml`.

```xml
<Application xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:lumina="clr-namespace:LuminaUI;assembly=LuminaUI"
             xmlns:luminaColorPicker="using:LuminaUI.ColorPicker"
             xmlns:luminaDataGrid="using:LuminaUI.DataGrid"
             xmlns:luminaTreeDataGrid="using:LuminaUI.TreeDataGrid"
             xmlns:luminaCharts="using:LuminaUI.Charts"
             xmlns:luminaMarkdown="using:LuminaUI.Markdown"
             xmlns:luminaVideo="using:LuminaUI.Video">
  <Application.Styles>
    <lumina:LuminaTheme />

    <!-- Optional packages -->
    <luminaColorPicker:LuminaColorPickerTheme />
    <luminaDataGrid:LuminaDataGridTheme />
    <luminaTreeDataGrid:LuminaTreeDataGridTheme />
    <luminaCharts:LuminaChartsTheme />
    <luminaMarkdown:LuminaMarkdownTheme />
    <luminaVideo:LuminaVideoTheme />
  </Application.Styles>
</Application>
```

`LuminaTheme` brings the Fluent base theme it builds on, so it is the only required entry and no `<FluentTheme />` line is needed. If the application already registers a base theme *before* `LuminaTheme` — for example `<FluentTheme DensityStyle="Compact" />` with custom palettes — Lumina uses that one instead of embedding a second copy, so its density and palette settings are kept. Existing apps that declare `<FluentTheme />` ahead of `<lumina:LuminaTheme />` therefore keep working unchanged.

Use controls with the Lumina namespace:

```xml
<lumina:LuminaCard Classes="Glass" Padding="16">
  <StackPanel Spacing="8">
    <TextBlock Classes="SectionTitle" Text="Overview" />
    <Button Classes="Primary" Content="Save" />
  </StackPanel>
</lumina:LuminaCard>
```

For applications that use `LuminaShell`, make the shell the root view. `LuminaShell` hosts an internal `LuminaOverlayHost` that collects platform safe-area insets, applies them to shell chrome, and scopes dialogs, bottom sheets, drawers, and toasts.

```xml
<lumina:LuminaShell ShellKey="App"
                    DefaultPageTitle="Dashboard"
                    FooterBackground="{DynamicResource LuminaSurfaceBrush}">
  <lumina:LuminaShell.MenuContent>
    <lumina:LuminaNavigationView />
  </lumina:LuminaShell.MenuContent>

  <lumina:LuminaShell.FooterContent>
    <TextBlock Text="Persistent footer" Padding="16,12" />
  </lumina:LuminaShell.FooterContent>

  <lumina:LuminaShell.OverlayContent>
    <Border HorizontalAlignment="Stretch"
            VerticalAlignment="Bottom"
            Margin="16">
      <TextBlock Text="Persistent non-modal overlay" />
    </Border>
  </lumina:LuminaShell.OverlayContent>

  <lumina:LuminaPage Header="Dashboard">
    <TextBlock Text="Content" />
  </lumina:LuminaPage>
</lumina:LuminaShell>
```

`FooterContent` participates in layout, owns the bottom safe-area inset, and follows shell chrome visibility. `OverlayContent` fills the safe content area above the footer, so its children can position themselves with the standard Avalonia alignment and margin properties without manually calculating safe-area or footer offsets. It remains below shell dialogs, drawers, bottom sheets, and toasts.

Root shells use transparent system-bar backgrounds by default while drawing edge to edge. Set `UseTransparentSystemBars="False"` to preserve a platform-defined system-bar color. Platform hosts should still synchronize system-bar icon brightness when an application theme changes independently of the operating-system theme; the Android demo shows this integration.

Use `LuminaOverlayHost` directly only when an application does not use `LuminaShell` but still needs global overlays or platform safe-area handling.

`LuminaCascader.ChildrenLoadFailed` reports the node and exception when asynchronous child loading fails; the node can be retried. `LuminaImage` respects the configured cache mode and duration. Application resources and built-in network memory caching support decoded-image reuse; network images retain the byte cache's original age and expiration. Local files are re-read. Custom byte caches are consulted on each load because their expiration metadata is unavailable.

### Localization resources

When registering a custom `ResourceManager`, specify its neutral resource language to use `LuminaLocalization.FallbackCulture` before neutral resources for missing translations:

```csharp
LuminaLocalization.RegisterResourceManager(resourceManager, CultureInfo.GetCultureInfo("fr"), priority: 100);
```

The existing overload without a neutral language keeps the resource manager's own fallback behavior, which can return neutral resources before the configured fallback culture.

Language-change events and observable updates run on the Avalonia UI thread. Calls from background threads update resource lookups immediately and queue the UI notifications. An explicit neutral culture matches only itself and its descendants (for example, `zh-CN` does not match `zh-TW`).

### System back handling

`LuminaShell` handles system back requests in this order: modal overlays, ordinary control handlers, the shell menu, and the navigation page stack. An ordinary overlay does not need to become a `Page`; register its existing close command directly:

```xml
<Grid IsVisible="{Binding IsPanelOpen}"
      lumina:LuminaBack.IsEnabled="{Binding IsPanelOpen}"
      lumina:LuminaBack.Command="{Binding ClosePanelCommand}">
  <!-- Overlay content -->
</Grid>
```

Handlers at the same priority run from the deepest visual owner outward, then in last-in-first-out order at the same depth. When no handler consumes the request, the shell raises `UnhandledBackRequested`. If the event remains unhandled, the request is passed to the platform, which enables application policies such as “press back again to exit.”

### Video player

Install the `LuminaUI.Video` meta-package (`.NET 11`) in both your shared UI project and platform host projects; NuGet automatically selects the matching backend (`WindowsVideoPlayer`, `AndroidVideoPlayer`, `LinuxVideoPlayer`, `AppleVideoPlayer`, or `BrowserVideoPlayer`). Linux hosts require system `libmpv` installed (e.g. `sudo apt install libmpv2`, `sudo dnf install mpv-libs`, or `sudo pacman -S mpv`). Browser hosts require CORS headers (`Access-Control-Allow-Origin`) for cross-origin URLs or a local file (`LoadStreamAsync`).

```xml
<luminaVideo:VideoPlayerControl x:Name="PlayerControl"
                                Stretch="Uniform"
                                EnableKeyboardShortcuts="True"
                                SeekStep="0:0:5"
                                LargeSeekStep="0:0:10"
                                VolumeStep="0.05">
  <luminaVideo:VideoPlayerControl.Shortcuts>
    <luminaVideo:VideoPlayerShortcuts PlayPause="Space"
                                      ToggleMute="Ctrl+M"
                                      ToggleFullScreen="F11"
                                      Stop="{x:Null}" />
  </luminaVideo:VideoPlayerControl.Shortcuts>
</luminaVideo:VideoPlayerControl>
```

Keyboard shortcuts are enabled by default (`Space` play/pause, `S` stop, `Left`/`Right` ±5s, `Shift+Left`/`Shift+Right` ±10s, `Up`/`Down` volume ±5%, `M` mute, `F`/`Esc` fullscreen, `L` loop, `[`/`]`/`Backspace` speed). Set `EnableKeyboardShortcuts="False"` to disable all shortcuts at once, set individual properties on `VideoPlayerShortcuts` to `null` or customize them with `KeyGesture` / `AdditionalBindings`, or bind external shortcuts to `ActionCommand` (`VideoPlayerAction`).

```csharp
// Construct the platform backend in the host and pass it as IVideoPlayer
IVideoPlayer player = new WindowsVideoPlayer(); // or AndroidVideoPlayer / LinuxVideoPlayer / AppleVideoPlayer
player.Error += (_, e) => Debug.WriteLine($"{e.Code}: {e.Message}");
PlayerControl.Player = player;
player.Source = new Uri("https://example.com/sample.mp4");
player.Play();
```

Full architecture notes, packaging details, and platform caveats are documented in [src/LuminaUI.Video/README.md](src/LuminaUI.Video/README.md).

## Repository Layout

```text
src/
  LuminaUI/                Core controls, theme resources, localization, shell, and services.
  LuminaUI.ColorPicker/    Optional ColorPicker theme package.
  LuminaUI.DataGrid/       Optional DataGrid theme package.
  LuminaUI.TreeDataGrid/   Optional TreeDataGrid theme package.
  LuminaUI.Charts/         Optional chart controls package.
  LuminaUI.Markdown/       Optional Markdown renderer package.
  LuminaUI.Video/          Shared video player controls, IVideoPlayer contract, theme, and localization.
  LuminaUI.Video.Package/  Multi-TFM meta-package selecting platform video backends.
  LuminaUI.Video.Windows/  Windows MediaPlayer + D3D11 shared-texture backend.
  LuminaUI.Video.Android/  Android Media3 ExoPlayer + Skia OES backend.
  LuminaUI.Video.Linux/    Linux libmpv OpenGL/VA-API backend (pure P/Invoke).
  LuminaUI.Video.Apple/    macOS/iOS AVFoundation + Skia Metal backend.
  LuminaUI.Video.Browser/  Browser WebAssembly HTML5 <video> + WebGL2 Skia backend.

demo/
  LuminaUI.Demo/           Shared demo views and view models (includes Components -> Video Player).
  LuminaUI.Demo.Desktop/   Desktop host (Windows, Linux, macOS).
  LuminaUI.Demo.Browser/   Browser host.
  LuminaUI.Demo.Android/   Android host.
  LuminaUI.Demo.iOS/       iOS host.

tests/
  LuminaUI.Tests/                Core headless test suite.
  LuminaUI.Video.Tests/          Video UI and Windows backend tests.
  LuminaUI.Video.Android.Tests/  Android OES GL cleanup coordinator tests.
  LuminaUI.Video.Linux.Tests/    Linux libmpv integration tests.
```

## Diagnostics (MCP & DevTools)

LuminaUI.Diagnostics is a separate [repository](https://github.com/j4587698/LuminaUI.Diagnostics) that provides live application diagnostics over a named-pipe protocol, including an MCP stdio server for AI tooling (e.g. opencode) and an optional F12 DevTools window.

### Quick setup

```bash
dotnet add package LuminaUI.Diagnostics
```

```csharp
// Program.cs
using LuminaUI.Diagnostics;

public static AppBuilder BuildAvaloniaApp()
    => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .UseSkia()
        .UseHarfBuzz()
        .WithInterFont()
        .LogToTrace()
#if DEBUG
        .UseLuminaUIDiagnostics();
#endif
```

This starts the diagnostics host (named-pipe server) and registers F12 to open the DevTools window. Disable DevTools with `o.EnableDevTools = false` if you only need MCP.

### MCP tool

```bash
# install globally
dotnet tool install -g LuminaUI.Diagnostics.Mcp
lumina-mcp

# or .NET 10+ one-shot
dnx lumina-mcp
```

Configure your MCP client:

```json
{
  "servers": {
    "LuminaUI.Diagnostics": {
      "type": "stdio",
      "command": "lumina-mcp"
    }
  }
}
```

See the [LuminaUI.Diagnostics](https://github.com/j4587698/LuminaUI.Diagnostics) repository for full documentation.

## Build and Run

Restore and build the desktop demo and library projects:

```bash
dotnet restore demo/LuminaUI.Demo.Desktop/LuminaUI.Demo.Desktop.csproj
dotnet build demo/LuminaUI.Demo.Desktop/LuminaUI.Demo.Desktop.csproj
```

Run the desktop demo:

```bash
dotnet run --project demo/LuminaUI.Demo.Desktop/LuminaUI.Demo.Desktop.csproj
```

Run the browser, Android, or iOS hosts when the corresponding .NET workloads are installed. The iOS host requires macOS and Xcode.

```bash
dotnet run --project demo/LuminaUI.Demo.Browser/LuminaUI.Demo.Browser.csproj
dotnet build demo/LuminaUI.Demo.Android/LuminaUI.Demo.Android.csproj
dotnet build demo/LuminaUI.Demo.iOS/LuminaUI.Demo.iOS.csproj
```

After all platform workloads are installed, `dotnet build LuminaUI.slnx` builds the full workspace.

Run the test suite (headless, no display needed):

```bash
dotnet test tests/LuminaUI.Tests/LuminaUI.Tests.csproj
dotnet test tests/LuminaUI.Video.Tests/LuminaUI.Video.Tests.csproj
dotnet test tests/LuminaUI.Video.Android.Tests/LuminaUI.Video.Android.Tests.csproj
```

CI runs it on every pull request.

Create local packages:

```bash
dotnet pack src/LuminaUI/LuminaUI.csproj -c Release
dotnet pack src/LuminaUI.ColorPicker/LuminaUI.ColorPicker.csproj -c Release
dotnet pack src/LuminaUI.DataGrid/LuminaUI.DataGrid.csproj -c Release
dotnet pack src/LuminaUI.TreeDataGrid/LuminaUI.TreeDataGrid.csproj -c Release
dotnet pack src/LuminaUI.Charts/LuminaUI.Charts.csproj -c Release
dotnet pack src/LuminaUI.Markdown/LuminaUI.Markdown.csproj -c Release
dotnet pack src/LuminaUI.Video.Package/LuminaUI.Video.Package.csproj -c Release
```

## Versioning

The main control packages follow `LuminaUIVersion` in `Directory.Build.props`.

## License

LuminaUI is released under the MIT License. See [LICENSE](LICENSE).
