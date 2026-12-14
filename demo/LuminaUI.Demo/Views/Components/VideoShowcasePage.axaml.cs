using System;
using System.ComponentModel;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LuminaUI.Controls;
using LuminaUI.Localization;
using LuminaUI.Video;

namespace LuminaUI.Demo.Views;

public partial class VideoShowcasePage : LuminaPage
{
    private IVideoPlayer? _player;
    private Window? _window;
    private WindowState _previousWindowState;
    private bool _fullScreen;
    private IDisposable? _backRegistration;

    public VideoShowcasePage()
    {
        InitializeComponent();
        PlayerControl.Error += (_, e) => ShowError(e.Message);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        _backRegistration = LuminaBackDispatcher.FindFor(this)?.Register(this, HandleBack);
        var factory = DemoPlatformServices.CreateVideoPlayer;
        if (factory is null)
        {
            PlayerControl.IsVisible = false;
            SourcePanel.IsVisible = false;
            UnsupportedMessage.IsVisible = true;
            return;
        }

        try
        {
            _player = factory();
            _player.PropertyChanged += OnPlayerPropertyChanged;
            PlayerControl.Player = _player;
            PlayerControl.IsVisible = true;
            SourcePanel.IsVisible = true;
            UnsupportedMessage.IsVisible = false;
            ErrorStatus.IsVisible = false;
            UpdateRendererStatus();
            DemoPlatformServices.PauseVideo = PauseForBackground;
            if (_window is not null || DemoPlatformServices.SetVideoFullscreen is not null)
                PlayerControl.FullScreenRequested += OnFullScreenRequested;
            if (_window is not null)
            {
                _window.AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
                _window.PropertyChanged += OnWindowPropertyChanged;
            }
        }
        catch (Exception ex)
        {
            if (_player is not null)
            {
                _player.PropertyChanged -= OnPlayerPropertyChanged;
                if (ReferenceEquals(PlayerControl.Player, _player))
                    PlayerControl.Player = null;
                else
                    _player.Dispose();
                _player = null;
            }
            PlayerControl.IsVisible = false;
            SourcePanel.IsVisible = false;
            UnsupportedMessage.IsVisible = false;
            UpdateRendererStatus();
            ShowError(ex.Message);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ExitFullScreen(restoreWindow: true);
        _backRegistration?.Dispose();
        _backRegistration = null;
        if (DemoPlatformServices.PauseVideo == PauseForBackground)
            DemoPlatformServices.PauseVideo = null;
        PlayerControl.FullScreenRequested -= OnFullScreenRequested;
        if (_window is not null)
        {
            _window.RemoveHandler(KeyDownEvent, OnWindowKeyDown);
            _window.PropertyChanged -= OnWindowPropertyChanged;
            _window = null;
        }

        if (_player is not null)
            _player.PropertyChanged -= OnPlayerPropertyChanged;
        PlayerControl.Player = null;
        _player = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or "RenderingMode")
            UpdateRendererStatus();
    }

    private void UpdateRendererStatus()
    {
        RendererStatus.Text = _player is null
            ? string.Empty
            : DemoPlatformServices.GetVideoRenderingMode?.Invoke(_player)
              ?? _player.RenderingMode
              ?? string.Empty;
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel) return;
        var player = _player;
        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                Title = LuminaLocalization.Get("Sandbox.Video.Browse")
            });
            if (files.Count == 0 || player is null || !ReferenceEquals(_player, player)) return;
            var path = files[0].TryGetLocalPath() ?? files[0].Path.ToString();
            Address.Text = path;
            Load(path);
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void OnOpenClick(object? sender, RoutedEventArgs e) => Load(Address.Text ?? string.Empty);

    private void OnAddressKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Load(Address.Text ?? string.Empty);
        e.Handled = true;
    }

    private void Load(string text)
    {
        if (_player is not { } player) return;
        try
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new ArgumentException(LuminaLocalization.Get("Sandbox.Video.AddressRequired"));
            var uri = Uri.TryCreate(text, UriKind.Absolute, out var value) && !string.IsNullOrEmpty(value.Scheme)
                ? value : new Uri(Path.GetFullPath(text));
            ErrorStatus.IsVisible = false;
            player.Source = uri;
            if (player.State != VideoPlaybackState.Failed)
                player.Play();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        ErrorStatus.Text = message;
        ErrorStatus.IsVisible = true;
    }

    private void OnFullScreenRequested(object? sender, EventArgs e) => ToggleFullScreen();

    private bool HandleBack()
    {
        if (!_fullScreen) return false;
        ExitFullScreen(restoreWindow: true);
        return true;
    }

    private void PauseForBackground()
    {
        if (_player is not { State: VideoPlaybackState.Playing or VideoPlaybackState.Opening } player) return;
        try { player.Pause(); }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11 || (e.Key == Key.Escape && _fullScreen))
        {
            ToggleFullScreen();
            e.Handled = true;
        }
    }

    private void ToggleFullScreen()
    {
        if (_window is null && DemoPlatformServices.SetVideoFullscreen is null) return;
        if (_fullScreen)
        {
            ExitFullScreen(restoreWindow: true);
            return;
        }

        if (_window is not null) _previousWindowState = _window.WindowState;
        _fullScreen = true;
        ShowShellChrome = false;
        ShowShellHeader = false;
        Padding = new Thickness(0);
        SourcePanel.IsVisible = false;
        PlayerControl.IsFullScreen = true;
        if (_window is not null)
            _window.WindowState = WindowState.FullScreen;
        else
            DemoPlatformServices.SetVideoFullscreen?.Invoke(true);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_fullScreen && e.Property == Window.WindowStateProperty && _window?.WindowState != WindowState.FullScreen)
            ExitFullScreen(restoreWindow: false);
    }

    private void ExitFullScreen(bool restoreWindow)
    {
        if (!_fullScreen) return;
        _fullScreen = false;
        ShowShellChrome = true;
        ShowShellHeader = true;
        Padding = new Thickness(8, 0, 8, 8);
        SourcePanel.IsVisible = true;
        PlayerControl.IsFullScreen = false;
        if (restoreWindow && _window is not null)
            _window.WindowState = _previousWindowState;
        else if (_window is null)
            DemoPlatformServices.SetVideoFullscreen?.Invoke(false);
    }
}
