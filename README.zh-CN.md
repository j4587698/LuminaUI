# LuminaUI

[English README](README.md)

LuminaUI 是一套面向 Avalonia 12 的组件库，覆盖桌面、浏览器和移动端风格的应用壳层。它提供统一的视觉体系、可复用控件、导航基础设施、覆盖层、本地化支持，ColorPicker、DataGrid、TreeDataGrid 的可选主题集成，以及主题化的图表、Markdown 与跨平台视频播放包。

NuGet 包当前支持 `.NET 8`、`.NET 9`、`.NET 10` 和 `.NET 11`。桌面、浏览器、Android 和 iOS Demo 宿主均使用 `.NET 11` 编译。Avalonia 版本为 `12.2.0`；ColorPicker 跟随 Avalonia 版本，DataGrid 则保持在 `12.1.2`，等待其独立仓库发布 12.2。

背景模糊会自动更新。已弃用的 `AcrylicCached` 和 `Cached` 模式现在使用实时模糊，不再冻结快照；`RefreshBackdrop()` 和 `Refresh()` 为兼容性保留，但不再执行操作。

## 包结构

| 包名 | 用途 |
| --- | --- |
| `LuminaUI` | 核心主题、语义资源、控件、Shell、导航、覆盖层、本地化和动效辅助 API。 |
| `LuminaUI.ColorPicker` | Avalonia ColorPicker 和 ColorView 的 Lumina 主题集成。 |
| `LuminaUI.DataGrid` | Avalonia DataGrid 的 Lumina 主题集成。 |
| `LuminaUI.TreeDataGrid` | TreeDataGrid.Avalonia 的 Lumina 主题集成。 |
| `LuminaUI.Charts` | 基于 Lumina 主题的手绘图表控件：折线/面积、柱状、散点、饼图/环形图与雷达图。 |
| `LuminaUI.Markdown` | 基于 Lumina 主题的 Markdown 渲染控件：标题、列表、表格、代码块、引用、图片与可点击链接。 |
| `LuminaUI.Video` | 跨平台 Avalonia 视频播放控件（`VideoView`、`VideoPlayerControl`），内置 Windows（D3D11）、Android（ExoPlayer + Skia OES）、Linux（`libmpv` OpenGL/VA-API）、macOS/iOS（AVFoundation + Metal）与 Browser WebAssembly（HTML5 `<video>` + WebGL2 Skia 直绘）GPU 加速后端。 |

## 功能概览

- 浅色和深色主题字典，包含语义色、边框、表面、玻璃效果和阴影 Token。
- 应用壳层基础设施：`LuminaWindow`、`LuminaShell`、`LuminaOverlayHost`、`LuminaPage`、对话框、底部 Sheet 和轻提示表面。
- 基础控件：卡片、玻璃表面、分组框、图片、头像、徽章、加载状态、骨架屏、空状态和禁用容器。
- 操作控件：按钮、切换按钮、重复按钮、按钮组、下拉按钮、拆分按钮、命令栏和弹出确认。
- 导航与布局：导航视图、导航页、抽屉页、标签页容器、标签条、标签页、轮播、面包屑、拆分视图和过渡内容。
- 数据录入与展示：文本输入、验证码输入、表单、选择控件、选择器、日期范围、范围滑块、分页、描述列表、属性列表、时间线、步骤条、索引列表和联动分类。
- 图表：一个可主题化的图表家族，包含笛卡尔折线/面积、分组柱状、散点、样条、阶梯折线、组合/混合序列；以及饼图/环形图和雷达图。支持可配置的数值/类别轴、自定义刻度步长与标签格式化、大数据逐像素降采样、悬停十字线与扇区/多边形提示框、基于可观察集合的响应式实时数据、数据变化过渡动画（含连续实时流动形变）、固定轴实时仪表盘视口。
- Markdown：基于 Markdig 解析、由 Lumina 主题渲染的文档控件，支持标题、列表、表格、代码块、引用、图片与可点击链接，文本可选中复制。
- 视频播放：提供 `VideoView` 与可模板化的 `VideoPlayerControl`，内置深色毛玻璃悬浮控制栏（播放/暂停、快退/快进 10 秒、停止、带缓冲条的进度条、`0.5x–2x` 倍速菜单、循环播放、三段音量/静音、全屏、中央播放/重播浮标与缓冲加载环、快捷键以及结构化 `VideoErrorCode`）。底层覆盖 Windows（MediaPlayer + D3D11 共享纹理）、Android（Media3 ExoPlayer + Skia OES 直绘）、Linux（纯 P/Invoke `libmpv` OpenGL + VA-API 硬解与软件回退）、macOS/iOS（AVFoundation + Skia Metal）与 Browser WebAssembly（HTML5 `<video>` + WebGL2 Skia 直绘与 Canvas 2D 回退）。各平台说明详见 [src/LuminaUI.Video/README.md](src/LuminaUI.Video/README.md)。
- 支持应用层覆盖的本地化资源。
- 共享 Demo 项目，并提供 Desktop、Browser、Android 和 iOS 宿主。

## 快速开始

引用需要的包或项目后，在 `App.axaml` 中注册主题。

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

    <!-- 可选包 -->
    <luminaColorPicker:LuminaColorPickerTheme />
    <luminaDataGrid:LuminaDataGridTheme />
    <luminaTreeDataGrid:LuminaTreeDataGridTheme />
    <luminaCharts:LuminaChartsTheme />
    <luminaMarkdown:LuminaMarkdownTheme />
    <luminaVideo:LuminaVideoTheme />
  </Application.Styles>
</Application>
```

`LuminaTheme` 自带它所基于的 Fluent 基础主题，因此它是唯一必需的条目，不再需要 `<FluentTheme />`。如果应用在 `LuminaTheme` **之前**已经注册了基础主题——例如带自定义调色板的 `<FluentTheme DensityStyle="Compact" />`——Lumina 会直接使用它，而不会再内嵌第二份，因此其密度和调色板设置会被保留。已有的、在 `<lumina:LuminaTheme />` 之前声明了 `<FluentTheme />` 的应用无需任何修改。

在页面中使用 Lumina 命名空间下的控件：

```xml
<lumina:LuminaCard Classes="Glass" Padding="16">
  <StackPanel Spacing="8">
    <TextBlock Classes="SectionTitle" Text="概览" />
    <Button Classes="Primary" Content="保存" />
  </StackPanel>
</lumina:LuminaCard>
```

如果应用使用 `LuminaShell`，推荐直接把 Shell 作为根视图。`LuminaShell` 内部承载 `LuminaOverlayHost`，负责采集平台 safe area、应用到 Shell chrome，并为对话框、底部 Sheet、抽屉和轻提示提供局部覆盖层。

```xml
<lumina:LuminaShell ShellKey="App"
                    DefaultPageTitle="仪表盘"
                    FooterBackground="{DynamicResource LuminaSurfaceBrush}">
  <lumina:LuminaShell.MenuContent>
    <lumina:LuminaNavigationView />
  </lumina:LuminaShell.MenuContent>

  <lumina:LuminaShell.FooterContent>
    <TextBlock Text="常驻底栏" Padding="16,12" />
  </lumina:LuminaShell.FooterContent>

  <lumina:LuminaShell.OverlayContent>
    <Border HorizontalAlignment="Stretch"
            VerticalAlignment="Bottom"
            Margin="16">
      <TextBlock Text="常驻非模态浮层" />
    </Border>
  </lumina:LuminaShell.OverlayContent>

  <lumina:LuminaPage Header="仪表盘">
    <TextBlock Text="内容" />
  </lumina:LuminaPage>
</lumina:LuminaShell>
```

`FooterContent` 参与布局、接管底部安全区，并跟随 Shell chrome 的可见性；`OverlayContent` 铺满 Footer 上方的安全内容区域，其子控件可通过 Avalonia 标准的对齐与边距属性自行定位，无需手动计算安全区或 Footer 偏移，同时始终位于 Shell 的对话框、抽屉、底部 Sheet 和轻提示之下。

根 Shell 在 edge-to-edge 模式下默认使用透明系统栏背景；如需保留平台定义的系统栏颜色，可设置 `UseTransparentSystemBars="False"`。如果应用主题可以脱离操作系统主题独立切换，平台宿主仍需同步系统栏图标明暗，Android Demo 已提供对应实现。

仅在不使用 `LuminaShell`、但仍需要全局覆盖层或平台安全区处理时，才直接使用 `LuminaOverlayHost`。

`LuminaCascader.ChildrenLoadFailed` 在异步加载子节点失败时提供节点和异常信息，节点可再次尝试加载。`LuminaImage` 遵循配置的缓存模式和有效期；应用资源和使用内置网络内存缓存的图片支持解码结果复用，网络图片保留字节缓存的原始创建时间和有效期。本地文件重新读取；自定义字节缓存因未提供过期元数据，每次加载仍会查询。

### 本地化资源

注册自定义 `ResourceManager` 时，可指定其中性资源语言，使缺失翻译优先使用 `LuminaLocalization.FallbackCulture`：

```csharp
LuminaLocalization.RegisterResourceManager(resourceManager, CultureInfo.GetCultureInfo("fr"), priority: 100);
```

不指定中性语言的原有重载保留资源管理器自身的回退行为，可能在配置的回退语言之前返回中性资源。

语言变更事件和可观察字符串的更新在 Avalonia UI 线程执行。后台线程调用会立即更新资源查询结果，并排队发送 UI 通知。显式指定的中性语言仅匹配自身及其派生区域，例如 `zh-CN` 不会匹配 `zh-TW`。

### 系统返回处理

`LuminaShell` 会按“模态覆盖层、普通控件返回项、菜单、页面导航栈”的顺序处理系统返回。普通浮层无需改造成 `Page`，可以直接注册现有的关闭命令：

```xml
<Grid IsVisible="{Binding IsPanelOpen}"
      lumina:LuminaBack.IsEnabled="{Binding IsPanelOpen}"
      lumina:LuminaBack.Command="{Binding ClosePanelCommand}">
  <!-- 浮层内容 -->
</Grid>
```

同一优先级的返回项先按视觉树从内向外处理，同一深度再按后注册先处理。没有任何返回项可处理时，Shell 会触发 `UnhandledBackRequested`；事件仍未标记为已处理时，请求将继续交给平台，可用于实现“再按一次退出”等应用级策略。

### 视频播放器

在共享 UI 项目和各平台宿主项目中安装 `LuminaUI.Video` 元包（`.NET 11`），NuGet 会按目标框架自动引入对应平台后端（`WindowsVideoPlayer`、`AndroidVideoPlayer`、`LinuxVideoPlayer`、`AppleVideoPlayer` 或 `BrowserVideoPlayer`）。Linux 宿主需要系统已安装 `libmpv` 运行时（如 Ubuntu/Debian 执行 `sudo apt install libmpv2`，Fedora 执行 `sudo dnf install mpv-libs`，Arch 执行 `sudo pacman -S mpv`）；浏览器宿主播放跨域网络视频需目标服务器返回 CORS（`Access-Control-Allow-Origin`），也支持通过 `LoadStreamAsync` 播放本地选择的文件。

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

默认内置常用快捷键（`Space` 播放/暂停、`S` 停止、`Left`/`Right` ±5 秒、`Shift+Left`/`Shift+Right` ±10 秒、`Up`/`Down` 音量 ±5%、`M` 静音、`F`/`Esc` 全屏、`L` 循环、`[`/`]`/`Backspace` 倍速）。设置 `EnableKeyboardShortcuts="False"` 可一键关闭全部快捷键；也可通过 `VideoPlayerShortcuts` 自定义任意 `KeyGesture`、置空单个动作、通过 `AdditionalBindings` 绑定多键，或使用 `ActionCommand` 配合 `LuminaShortcut` / 窗口级快捷键绑定。

```csharp
// 在各平台宿主中构造对应后端，并以 IVideoPlayer 传入共享 UI
IVideoPlayer player = new WindowsVideoPlayer(); // 或 AndroidVideoPlayer / LinuxVideoPlayer / AppleVideoPlayer
player.Error += (_, e) => Debug.WriteLine($"{e.Code}: {e.Message}");
PlayerControl.Player = player;
player.Source = new Uri("https://example.com/sample.mp4");
player.Play();
```

完整的架构说明、打包方式与各平台注意事项请查看 [src/LuminaUI.Video/README.md](src/LuminaUI.Video/README.md)。

## 目录结构

```text
src/
  LuminaUI/                核心控件、主题资源、本地化、Shell 和服务。
  LuminaUI.ColorPicker/    可选 ColorPicker 主题包。
  LuminaUI.DataGrid/       可选 DataGrid 主题包。
  LuminaUI.TreeDataGrid/   可选 TreeDataGrid 主题包。
  LuminaUI.Charts/         可选图表控件包。
  LuminaUI.Markdown/       可选 Markdown 渲染包。
  LuminaUI.Video/          共享视频播放控件、IVideoPlayer 契约、主题与本地化。
  LuminaUI.Video.Package/  按目标框架自动选择平台后端的 NuGet 元包。
  LuminaUI.Video.Windows/  Windows MediaPlayer + D3D11 共享纹理后端。
  LuminaUI.Video.Android/  Android Media3 ExoPlayer + Skia OES 后端。
  LuminaUI.Video.Linux/    Linux libmpv OpenGL/VA-API 后端（纯 P/Invoke）。
  LuminaUI.Video.Apple/    macOS/iOS AVFoundation + Skia Metal 后端。
  LuminaUI.Video.Browser/  Browser WebAssembly HTML5 <video> + WebGL2 Skia 后端。

demo/
  LuminaUI.Demo/           共享 Demo 视图和 ViewModel（含 组件 → 视频播放器 页面）。
  LuminaUI.Demo.Desktop/   桌面端宿主（Windows / Linux / macOS）。
  LuminaUI.Demo.Browser/   浏览器宿主。
  LuminaUI.Demo.Android/   Android 宿主。
  LuminaUI.Demo.iOS/       iOS 宿主。

tests/
  LuminaUI.Tests/                核心 Headless 测试。
  LuminaUI.Video.Tests/          视频控件与 Windows 后端测试。
  LuminaUI.Video.Android.Tests/  Android OES GL 清理协调器测试。
  LuminaUI.Video.Linux.Tests/    Linux libmpv 集成测试。
```

## 诊断（MCP & DevTools）

LuminaUI.Diagnostics 是一个独立的[仓库](https://github.com/j4587698/LuminaUI.Diagnostics)，通过命名管道协议提供实时应用诊断能力，包含 MCP stdio server（用于 opencode 等 AI 工具）和可选的 F12 DevTools 窗口。

### 快速接入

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

以上启动诊断 Host（命名管道服务器）并默认注册 F12 打开 DevTools。仅需 MCP 时，可通过 `o.EnableDevTools = false` 关闭 DevTools。

### MCP 工具

```bash
# 全局安装
dotnet tool install -g LuminaUI.Diagnostics.Mcp
lumina-mcp

# 或 .NET 10+ 免安装运行
dnx lumina-mcp
```

MCP 客户端配置：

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

完整文档请查看 [LuminaUI.Diagnostics](https://github.com/j4587698/LuminaUI.Diagnostics) 仓库。

## 构建与运行

还原并构建桌面 Demo 和库项目：

```bash
dotnet restore demo/LuminaUI.Demo.Desktop/LuminaUI.Demo.Desktop.csproj
dotnet build demo/LuminaUI.Demo.Desktop/LuminaUI.Demo.Desktop.csproj
```

运行桌面 Demo：

```bash
dotnet run --project demo/LuminaUI.Demo.Desktop/LuminaUI.Demo.Desktop.csproj
```

安装对应 .NET workload 后，可以运行或构建 Browser、Android 和 iOS 宿主。iOS 宿主需要 macOS 和 Xcode。

```bash
dotnet run --project demo/LuminaUI.Demo.Browser/LuminaUI.Demo.Browser.csproj
dotnet build demo/LuminaUI.Demo.Android/LuminaUI.Demo.Android.csproj
dotnet build demo/LuminaUI.Demo.iOS/LuminaUI.Demo.iOS.csproj
```

安装全部平台 workload 后，可以使用 `dotnet build LuminaUI.slnx` 构建整个工作区。

运行测试（全程 headless，不需要显示器）：

```bash
dotnet test tests/LuminaUI.Tests/LuminaUI.Tests.csproj
dotnet test tests/LuminaUI.Video.Tests/LuminaUI.Video.Tests.csproj
dotnet test tests/LuminaUI.Video.Android.Tests/LuminaUI.Video.Android.Tests.csproj
```

CI 会在每个 pull request 上运行它。

生成本地 NuGet 包：

```bash
dotnet pack src/LuminaUI/LuminaUI.csproj -c Release
dotnet pack src/LuminaUI.ColorPicker/LuminaUI.ColorPicker.csproj -c Release
dotnet pack src/LuminaUI.DataGrid/LuminaUI.DataGrid.csproj -c Release
dotnet pack src/LuminaUI.TreeDataGrid/LuminaUI.TreeDataGrid.csproj -c Release
dotnet pack src/LuminaUI.Charts/LuminaUI.Charts.csproj -c Release
dotnet pack src/LuminaUI.Markdown/LuminaUI.Markdown.csproj -c Release
dotnet pack src/LuminaUI.Video.Package/LuminaUI.Video.Package.csproj -c Release
```

## 版本策略

主控件包统一使用 `LuminaUIVersion`，定义在 `Directory.Build.props` 中。

## 许可证

LuminaUI 使用 MIT License 发布。详见 [LICENSE](LICENSE)。
