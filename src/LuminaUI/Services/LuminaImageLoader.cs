using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LuminaUI.Controls;

namespace LuminaUI.Services;

public sealed class LuminaImageLoader : ILuminaImageLoader
{
    private static readonly HttpClient SharedHttpClient = new HttpClient();

    private static readonly LuminaAsyncLockStripes WebLoadLocks = new LuminaAsyncLockStripes(64);

    private static readonly LuminaAsyncLockStripes DecodedLoadLocks = new LuminaAsyncLockStripes(128);

    private static readonly SemaphoreSlim DecodeGate = new SemaphoreSlim(GetDefaultDecodeConcurrency());

    public static LuminaImageLoader Shared { get; } = new LuminaImageLoader();

    private ILuminaImageCache _cache;

    public HttpClient HttpClient { get; set; }

    public ILuminaImageCache Cache
    {
        get => _cache;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!ReferenceEquals(_cache, value))
            {
                _cache = value;
                DecodedCache.Clear();
            }
        }
    }

    /// <summary>
    /// 当前使用的 LuminaUI 内置缓存。使用自定义 <see cref="ILuminaImageCache"/> 时为 null。
    /// 可通过此属性统一配置物理缓存开关、容量和清理操作。
    /// </summary>
    public LuminaImageCache? BuiltInCache => Cache as LuminaImageCache;

    /// <summary>
    /// 应用资源和内置网络缓存的已解码位图内存缓存。网络图片沿用字节缓存的原始有效期。
    /// </summary>
    public LuminaDecodedImageCache DecodedCache { get; } = new LuminaDecodedImageCache();

    public static LuminaImageLoader WithHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient, "httpClient");
        return new LuminaImageLoader(httpClient);
    }

    public static LuminaImageLoader WithCache(ILuminaImageCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache, "cache");
        return new LuminaImageLoader(null, cache);
    }

    public static LuminaImageLoader WithHttpClientAndCache(HttpClient httpClient, ILuminaImageCache cache)
    {
        ArgumentNullException.ThrowIfNull(httpClient, "httpClient");
        ArgumentNullException.ThrowIfNull(cache, "cache");
        return new LuminaImageLoader(httpClient, cache);
    }

    public LuminaImageLoader()
        : this(SharedHttpClient, new LuminaImageCache())
    {
    }

    public LuminaImageLoader(HttpClient? httpClient, ILuminaImageCache? cache = null)
    {
        HttpClient = httpClient ?? SharedHttpClient;
        _cache = cache ?? new LuminaImageCache();
    }

    public IImage? TryGetCachedImage(object? source, LuminaImageLoadOptions options)
    {
        if (!TryGetCacheableSource(source, out string sourceText) || !CanUseDecodedCache(sourceText, options))
        {
            return null;
        }

        string key = LuminaDecodedImageCache.BuildKey(sourceText, options.DecodePixelWidth, options.DecodePixelHeight);
        return DecodedCache.TryGet(key, options.CacheDuration, out IImage image) ? image : null;
    }

    public async Task<IImage?> LoadAsync(object? source, LuminaImageLoadOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source == null)
        {
            return null;
        }
        if (source is IImage image)
        {
            return image;
        }
        if (source is byte[] bytes)
        {
            return await DecodeAsync(bytes, options, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        }
        string? sourceText = source switch
        {
            Uri uri => uri.ToString(),
            string s => s,
            _ => source.ToString()
        };
        if (string.IsNullOrWhiteSpace(sourceText))
        {
            return null;
        }
        sourceText = sourceText.Trim();

        bool useDecodedCache = CanUseDecodedCache(sourceText, options);
        string decodedKey = useDecodedCache
            ? LuminaDecodedImageCache.BuildKey(sourceText, options.DecodePixelWidth, options.DecodePixelHeight)
            : string.Empty;
        if (useDecodedCache && DecodedCache.TryGet(decodedKey, options.CacheDuration, out IImage cachedImage))
        {
            return cachedImage;
        }

        if (!useDecodedCache)
        {
            return await LoadSourceTextAsync(sourceText, options, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        }

        SemaphoreSlim decodedLoadLock = DecodedLoadLocks.GetLock(decodedKey);
        await decodedLoadLock.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        try
        {
            if (DecodedCache.TryGet(decodedKey, options.CacheDuration, out cachedImage))
            {
                return cachedImage;
            }

            LuminaImageCache.Entry? webEntry = IsWebUri(sourceText)
                ? await ReadWebBytesAsync(sourceText, options, cancellationToken).ConfigureAwait(false)
                : null;
            IImage? decoded = webEntry != null
                ? await DecodeAsync(webEntry.Bytes, options, cancellationToken).ConfigureAwait(false)
                : await LoadSourceTextAsync(sourceText, options, cancellationToken).ConfigureAwait(false);
            if (decoded != null)
            {
                DateTimeOffset created = webEntry?.CreatedAt ?? DateTimeOffset.UtcNow;
                DecodedCache.Set(decodedKey, decoded, created, webEntry?.ExpiresAt ?? LuminaImageCache.AddExpiration(created, options.CacheDuration));
            }

            return decoded;
        }
        finally
        {
            decodedLoadLock.Release();
        }
    }

    private bool CanUseDecodedCache(string source, LuminaImageLoadOptions options)
    {
        return options.CacheMode is LuminaImageCacheMode.Memory or LuminaImageCacheMode.MemoryAndDisk
            && options.CacheDuration > TimeSpan.Zero
            && (source.StartsWith("avares:", StringComparison.OrdinalIgnoreCase)
                || source.StartsWith("resm:", StringComparison.OrdinalIgnoreCase)
                || (IsWebUri(source) && BuiltInCache is { MemoryCapacityBytes: > 0 }));
    }

    public void ClearMemoryCache()
    {
        Cache.Clear();
        DecodedCache.Clear();
    }

    private async Task<IImage?> LoadWebImageAsync(string url, LuminaImageLoadOptions options, CancellationToken cancellationToken)
    {
        LuminaImageCache.Entry entry = await ReadWebBytesAsync(url, options, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        return await DecodeAsync(entry.Bytes, options, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
    }

    private async Task<LuminaImageCache.Entry> ReadWebBytesAsync(string url, LuminaImageLoadOptions options, CancellationToken cancellationToken)
    {
        ILuminaImageCache cache = Cache;
        if (options.CacheMode == LuminaImageCacheMode.None || options.CacheDuration <= TimeSpan.Zero)
        {
            byte[] bytes = await HttpClient.GetByteArrayAsync(url, cancellationToken).ConfigureAwait(false);
            return new LuminaImageCache.Entry(url, bytes, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        }
        LuminaImageCache.Entry? cached = await ReadCacheEntryAsync(cache, url, options, cancellationToken).ConfigureAwait(false);
        if (cached != null)
        {
            return cached;
        }
        SemaphoreSlim webLock = WebLoadLocks.GetLock(url);
        await webLock.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        try
        {
            cached = await ReadCacheEntryAsync(cache, url, options, cancellationToken).ConfigureAwait(false);
            if (cached != null)
            {
                return cached;
            }
            byte[] downloadedBytes = await HttpClient.GetByteArrayAsync(url, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            DateTimeOffset created = DateTimeOffset.UtcNow;
            await cache.SetAsync(url, downloadedBytes, options, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            return new LuminaImageCache.Entry(url, downloadedBytes, created, LuminaImageCache.AddExpiration(created, options.CacheDuration));
        }
        finally
        {
            webLock.Release();
        }
    }

    private static async Task<LuminaImageCache.Entry?> ReadCacheEntryAsync(
        ILuminaImageCache cache, string url, LuminaImageLoadOptions options, CancellationToken cancellationToken)
    {
        if (cache is LuminaImageCache builtIn)
            return await builtIn.GetEntryAsync(url, options, cancellationToken).ConfigureAwait(false);

        byte[]? bytes = await cache.GetAsync(url, options, cancellationToken).ConfigureAwait(false);
        DateTimeOffset created = DateTimeOffset.UtcNow;
        return bytes == null ? null : new LuminaImageCache.Entry(url, bytes, created, LuminaImageCache.AddExpiration(created, options.CacheDuration));
    }

    private async Task<IImage?> LoadSourceTextAsync(string source, LuminaImageLoadOptions options, CancellationToken cancellationToken)
    {
        if (IsPotentialBase64(source))
        {
            IImage? base64Image = await DecodeBase64Async(source, options, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            if (base64Image != null || source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return base64Image;
            }
        }

        if (IsWebUri(source))
        {
            return await LoadWebImageAsync(source, options, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        }

        return await RunDecodeWorkAsync(
            () => LoadLocalImage(source, options),
            cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
    }

    private static IImage? LoadLocalImage(string source, LuminaImageLoadOptions options)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) && (uri.Scheme.Equals("avares", StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals("resm", StringComparison.OrdinalIgnoreCase)))
        {
            using (Stream stream = AssetLoader.Open(uri))
            {
                return Decode(stream, options);
            }
        }
        if (File.Exists(source))
        {
            using (FileStream stream = File.OpenRead(source))
            {
                return Decode(stream, options);
            }
        }
        if (Uri.TryCreate(source, UriKind.Absolute, out uri) && uri.IsFile && File.Exists(uri.LocalPath))
        {
            using (FileStream stream = File.OpenRead(uri.LocalPath))
            {
                return Decode(stream, options);
            }
        }
        return null;
    }

    private static Bitmap? Decode(byte[] bytes, LuminaImageLoadOptions options)
    {
        using MemoryStream stream = new MemoryStream(bytes);
        return Decode(stream, options);
    }

    private static Bitmap? Decode(Stream stream, LuminaImageLoadOptions options)
    {
        // 按目标显示尺寸降采样解码：只把图片解到实际需要的像素，
        // 大幅降低内存占用、解码耗时与 GPU 纹理上传成本（大列表卡顿主因）。
        int width = options.DecodePixelWidth;
        int height = options.DecodePixelHeight;

        if (width > 0)
        {
            return Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.MediumQuality);
        }
        if (height > 0)
        {
            return Bitmap.DecodeToHeight(stream, height, BitmapInterpolationMode.MediumQuality);
        }
        return new Bitmap(stream);
    }

    private static async Task<Bitmap?> DecodeAsync(
        byte[] bytes,
        LuminaImageLoadOptions options,
        CancellationToken cancellationToken)
    {
        return await RunDecodeWorkAsync(
            () => Decode(bytes, options),
            cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
    }

    private static async Task<IImage?> DecodeBase64Async(
        string source,
        LuminaImageLoadOptions options,
        CancellationToken cancellationToken)
    {
        return await RunDecodeWorkAsync(
            () => TryDecodeBase64(source, out byte[] bytes) ? Decode(bytes, options) : null,
            cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
    }

    private static async Task<T> RunDecodeWorkAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        await DecodeGate.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await Task.Run(work, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
        }
        finally
        {
            DecodeGate.Release();
        }
    }

    private static int GetDefaultDecodeConcurrency()
    {
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsBrowser())
        {
            return 1;
        }

        return Math.Clamp(Environment.ProcessorCount / 2, 1, 2);
    }

    private static bool IsPotentialBase64(string source)
    {
        return source.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
               (!source.Contains("://", StringComparison.Ordinal) &&
                !source.StartsWith("avares:", StringComparison.OrdinalIgnoreCase) &&
                !source.StartsWith("resm:", StringComparison.OrdinalIgnoreCase) &&
                source.Length >= 32);
    }

    private static bool TryGetCacheableSource(object? source, out string sourceText)
    {
        sourceText = string.Empty;
        string? text = source switch
        {
            Uri uri => uri.ToString(),
            string s => s,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        text = text.Trim();
        if (text.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        sourceText = text;
        return true;
    }

    private static bool TryDecodeBase64(string source, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        string payload = source;
        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            int commaIndex = source.IndexOf(',');
            if (commaIndex < 0)
            {
                return false;
            }
            string metadata = source.Substring(0, commaIndex);
            if (!metadata.Contains(";base64", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            int payloadStart = commaIndex + 1;
            payload = source.Substring(payloadStart, source.Length - payloadStart);
        }
        else if (source.Contains("://", StringComparison.Ordinal) || source.StartsWith("avares:", StringComparison.OrdinalIgnoreCase) || source.StartsWith("resm:", StringComparison.OrdinalIgnoreCase) || source.Length < 32)
        {
            return false;
        }
        try
        {
            payload = NormalizeBase64Payload(payload);
            bytes = Convert.FromBase64String(payload);
            return bytes.Length != 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string NormalizeBase64Payload(string payload)
    {
        payload = string.Concat(payload.Where(c => !char.IsWhiteSpace(c))).Replace('-', '+').Replace('_', '/');
        int padding = payload.Length % 4;
        return (padding == 0) ? payload : payload.PadRight(payload.Length + 4 - padding, '=');
    }

    private static bool IsWebUri(string source)
    {
        Uri? uri;
        return Uri.TryCreate(source, UriKind.Absolute, out uri) && (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
    }
}
