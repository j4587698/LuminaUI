using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace LuminaUI.Video.Browser;

[SupportedOSPlatform("browser")]
internal static partial class BrowserVideoInterop
{
    private const string ModuleName = "LuminaUI.Video.Browser";
    private const string ModulePath = "../_content/LuminaUI.Video.Browser/lumina-video.js";

    private static Task? loadTask;
    private static bool isLoaded;
    private static readonly Dictionary<int, BrowserVideoPlayer> Players = new();

    public static bool IsLoaded => isLoaded;

    public static Task EnsureLoadedAsync()
    {
        if (isLoaded) return Task.CompletedTask;
        return loadTask ??= LoadCoreAsync();
    }

    private static async Task LoadCoreAsync()
    {
        try
        {
            await JSHost.ImportAsync(ModuleName, ModulePath).ConfigureAwait(true);
            isLoaded = true;
        }
        catch
        {
            loadTask = null;
            throw;
        }
    }

    public static void Register(int id, BrowserVideoPlayer player) => Players[id] = player;

    public static void Unregister(int id) => Players.Remove(id);

    [JSExport]
    internal static void OnJsEvent(int id, string kind, string detail)
    {
        if (Players.TryGetValue(id, out var player))
            player.HandleJsEvent(kind, detail);
    }

    [JSImport("createPlayer", ModuleName)]
    public static partial int CreatePlayer();

    [JSImport("setSource", ModuleName)]
    public static partial void SetSource(int id, string? url, bool isOwnedBlob);

    [JSImport("createBlobUrl", ModuleName)]
    public static partial string CreateBlobUrl([JSMarshalAs<JSType.MemoryView>] Span<byte> bytes, string mimeType);

    [JSImport("revokeBlobUrl", ModuleName)]
    public static partial void RevokeBlobUrl(string url);

    [JSImport("play", ModuleName)]
    public static partial void Play(int id);

    [JSImport("pause", ModuleName)]
    public static partial void Pause(int id);

    [JSImport("seek", ModuleName)]
    public static partial void Seek(int id, double seconds);

    [JSImport("setVolume", ModuleName)]
    public static partial void SetVolume(int id, double volume);

    [JSImport("setMuted", ModuleName)]
    public static partial void SetMuted(int id, bool muted);

    [JSImport("setPlaybackRate", ModuleName)]
    public static partial void SetPlaybackRate(int id, double rate);

    [JSImport("setLoop", ModuleName)]
    public static partial void SetLoop(int id, bool looping);

    [JSImport("getPosition", ModuleName)]
    public static partial double GetPosition(int id);

    [JSImport("getDuration", ModuleName)]
    public static partial double GetDuration(int id);

    [JSImport("getBufferingProgress", ModuleName)]
    public static partial double GetBufferingProgress(int id);

    [JSImport("getVideoWidth", ModuleName)]
    public static partial int GetVideoWidth(int id);

    [JSImport("getVideoHeight", ModuleName)]
    public static partial int GetVideoHeight(int id);

    [JSImport("isSeekable", ModuleName)]
    public static partial bool IsSeekable(int id);

    [JSImport("getReadyState", ModuleName)]
    public static partial int GetReadyState(int id);

    [JSImport("isPaused", ModuleName)]
    public static partial bool IsPaused(int id);

    [JSImport("isEnded", ModuleName)]
    public static partial bool IsEnded(int id);

    [JSImport("hasFrame", ModuleName)]
    public static partial bool HasFrame(int id);

    [JSImport("hasRvfc", ModuleName)]
    public static partial bool HasRvfc(int id);

    [JSImport("uploadFrameToWebGl", ModuleName)]
    public static partial int UploadFrameToWebGl(int id);

    [JSImport("wasLastUploadPerformed", ModuleName)]
    public static partial bool WasLastUploadPerformed(int id);

    [JSImport("releaseWebGlTexture", ModuleName)]
    public static partial void ReleaseWebGlTexture(int id);

    [JSImport("copyFrameRgba", ModuleName)]
    public static partial byte[]? CopyFrameRgba(int id, int maxWidth, int maxHeight);

    [JSImport("getLastFrameWidth", ModuleName)]
    public static partial int GetLastFrameWidth(int id);

    [JSImport("getLastFrameHeight", ModuleName)]
    public static partial int GetLastFrameHeight(int id);

    [JSImport("isCorsError", ModuleName)]
    public static partial bool IsCorsError(int id);

    [JSImport("getLastError", ModuleName)]
    public static partial string GetLastError(int id);

    [JSImport("disposePlayer", ModuleName)]
    public static partial void DisposePlayer(int id);

    [JSImport("setDocumentFullscreen", ModuleName)]
    public static partial void SetDocumentFullscreen(bool enabled);
}
