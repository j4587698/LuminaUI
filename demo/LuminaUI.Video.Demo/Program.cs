using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using LuminaUI.Video;
using LuminaUI.Video.Windows;
#if DEBUG
using LuminaUI.Diagnostics;
#endif

namespace LuminaUI.Video.Demo;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
#if DEBUG
        builder.UseLuminaUIDiagnostics();
#endif
        builder.StartWithClassicDesktopLifetime(args);
    }
}

public sealed class App : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

public sealed class MainWindow : Window
{
    private readonly WindowsVideoPlayer player = new();
    private readonly TextBox address = new() { PlaceholderText = "Paste a video URL or file path", MinWidth = 0 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#FF9A9A")), IsVisible = false };
    private readonly TextBlock rendererStatus = new() { FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#B6B9C8")), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock sourceTitle = new() { Text = "Choose a video to start", FontSize = 13, Foreground = new SolidColorBrush(Color.Parse("#DBDCE6")), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Grid linkRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, IsVisible = false };
    private readonly VideoPlayerControl video = new();
    private readonly StackPanel sourcePanel = new() { Spacing = 6 };
    private readonly Grid layout = new() { RowDefinitions = new RowDefinitions("Auto,*") };
    private WindowState previousWindowState = WindowState.Normal;

    public MainWindow()
    {
        Title = "LuminaUI video demo";
        Width = 1000;
        Height = 700;
        MinWidth = 480;
        MinHeight = 320;
        Background = new SolidColorBrush(Color.Parse("#0B0C10"));
        video.FullScreenRequested += (_, _) => ToggleFullScreen();
        video.Player = player;
        var open = HeaderButton("Open file");
        open.Click += async (_, _) =>
        {
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false, Title = "Choose video" });
                if (files.Count > 0)
                {
                    var path = files[0].TryGetLocalPath() ?? throw new NotSupportedException("The selected file has no local path.");
                    address.Text = path;
                    Load(path);
                }
            }
            catch (Exception ex) { ShowError(ex.Message); }
        };
        var link = HeaderButton("Open link");
        var load = HeaderButton("Open");
        linkRow.Children.Add(address);
        Grid.SetColumn(load, 1); linkRow.Children.Add(load);
        link.Click += (_, _) =>
        {
            linkRow.IsVisible = !linkRow.IsVisible;
            if (linkRow.IsVisible) address.Focus();
        };
        load.Click += (_, _) => Load(address.Text ?? "");
        address.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Load(address.Text ?? ""); e.Handled = true; }
            else if (e.Key == Key.Escape) { linkRow.IsVisible = false; e.Handled = true; }
        };
        player.Error += (_, e) => ShowError(e.Message);
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WindowsVideoPlayer.RenderingMode))
                UpdateRendererStatus();
        };
        UpdateRendererStatus();
        var mark = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#8B78E8")),
            CornerRadius = new CornerRadius(8),
            Width = 32, Height = 32,
            Child = new PathIcon
            {
                Data = Geometry.Parse("M7 4 L19 12 L7 20 Z"),
                Width = 13, Height = 13, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        var title = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Spacing = 2,
            Children =
            {
                new TextBlock { Text = "LUMINA VIDEO", FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#8F92A3")), LetterSpacing = 0.8 },
                sourceTitle
            }
        };
        var rendererBadge = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#252733")),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = rendererStatus
        };
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"),
            ColumnSpacing = 12
        };
        header.Children.Add(mark);
        Grid.SetColumn(title, 1); header.Children.Add(title);
        Grid.SetColumn(rendererBadge, 2); header.Children.Add(rendererBadge);
        Grid.SetColumn(link, 3); header.Children.Add(link);
        Grid.SetColumn(open, 4); header.Children.Add(open);
        sourcePanel.Margin = new Thickness(20, 12);
        sourcePanel.Children.Add(header);
        sourcePanel.Children.Add(linkRow);
        sourcePanel.Children.Add(status);
        layout.Children.Add(sourcePanel);
        Grid.SetRow(video, 1); layout.Children.Add(video);
        Content = layout;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                var full = WindowState == WindowState.FullScreen;
                video.IsFullScreen = full;
                sourcePanel.IsVisible = !full;
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F11 || (e.Key == Key.Escape && WindowState == WindowState.FullScreen))
            {
                ToggleFullScreen();
                e.Handled = true;
            }
        };
        Closed += (_, _) => video.Player = null;
    }

    private void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen)
            WindowState = previousWindowState;
        else
        {
            previousWindowState = WindowState;
            WindowState = WindowState.FullScreen;
        }
    }
    private static Button HeaderButton(string text) => new()
    {
        Content = text,
        Padding = new Thickness(14, 8),
        CornerRadius = new CornerRadius(7),
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center
    };
    private void UpdateRendererStatus()
    {
        var mode = player.RenderingMode;
        rendererStatus.Text = mode.StartsWith("GPU", StringComparison.Ordinal) ? "GPU"
            : mode.StartsWith("CPU fallback", StringComparison.Ordinal) ? "CPU fallback" : "Starting";
        ToolTip.SetTip(rendererStatus, mode);
    }
    private void ShowError(string message) { status.Text = message; status.IsVisible = true; }
    private void Run(Action action) { try { action(); } catch (Exception ex) { ShowError(ex.Message); } }
    private void Load(string text) => Run(() =>
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Enter a file path or URL.");
        var uri = Uri.TryCreate(text, UriKind.Absolute, out var value) && !string.IsNullOrEmpty(value.Scheme)
            ? value : new Uri(Path.GetFullPath(text));
        status.Text = "";
        status.IsVisible = false;
        player.Source = uri;
        if (player.State != VideoPlaybackState.Failed)
        {
            sourceTitle.Text = uri.IsFile ? Path.GetFileName(uri.LocalPath) : uri.Host;
            player.Play();
            linkRow.IsVisible = false;
        }
    });
}
