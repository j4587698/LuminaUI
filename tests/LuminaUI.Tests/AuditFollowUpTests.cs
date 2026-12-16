using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Resources;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LuminaUI.Charts;
using LuminaUI.Controls;
using LuminaUI.Localization;
using LuminaUI.Services;
using Xunit;

namespace LuminaUI.Tests;

[Collection("Localization state")]
public class AuditFollowUpTests
{
    [AvaloniaFact]
    public async Task ConfirmCompletesWhenClosedDuringOpenNotification()
    {
        var host = new LuminaOverlayHost();
        var window = new Window { Content = host };
        window.Show();
        try
        {
            host.PropertyChanged += (_, e) =>
            {
                if (e.Property == LuminaOverlayHost.IsDialogOpenProperty && e.NewValue is true)
                    host.CloseDialog();
            };
            Task<bool> task = LuminaDialogService.Instance.ShowConfirmAsync(host, "Title", "Message");
            Dispatcher.UIThread.RunJobs();
            Assert.True(task.IsCompleted);
            Assert.False(await task);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void NeutralResourceLookupHonorsIgnoreCase()
    {
        var previousCulture = LuminaLocalization.CurrentCulture;
        var previousFallback = LuminaLocalization.FallbackCulture;
        var manager = new ResourceManager("LuminaUI.Tests.Resources.RegressionStrings", typeof(AuditRegressionTests).Assembly) { IgnoreCase = true };
        try
        {
            LuminaLocalization.RegisterResourceManager(manager, CultureInfo.GetCultureInfo("fr"), 2001);
            LuminaLocalization.SetFallbackCulture("zh-CN");
            LuminaLocalization.SetCulture("fr-FR");
            Assert.Equal("Annuler", LuminaLocalization.Get("regression.strict"));
        }
        finally
        {
            LuminaLocalization.SetFallbackCulture(previousFallback);
            LuminaLocalization.SetCulture(previousCulture);
        }
    }

    [AvaloniaFact]
    public async Task BackgroundCultureChangesNotifyOnUIThread()
    {
        var previousCulture = LuminaLocalization.CurrentCulture;
        var previousFallback = LuminaLocalization.FallbackCulture;
        var confirm = new LuminaPopConfirm();
        var window = new Window { Content = confirm };
        window.Show();
        int events = 0;
        int values = 0;
        EventHandler changed = (_, _) =>
        {
            Dispatcher.UIThread.VerifyAccess();
            events++;
        };
        LuminaLocalization.LanguageChanged += changed;
        using var subscription = LuminaLocalization.Observe(LuminaLocalizationKeys.CommonCancel)
            .Subscribe(new StringObserver(value =>
            {
                Dispatcher.UIThread.VerifyAccess();
                values++;
            }));
        try
        {
            await Task.Run(() =>
            {
                LuminaLocalization.SetCulture(previousCulture.Name == "en-US" ? "zh-CN" : "en-US");
                LuminaLocalization.SetFallbackCulture("en-US");
                LuminaLocalization.RegisterResourceManager(
                    new ResourceManager("LuminaUI.Tests.Resources.LegacyStrings", typeof(AuditRegressionTests).Assembly));
            });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, events);
            Assert.True(values >= 4);
        }
        finally
        {
            LuminaLocalization.LanguageChanged -= changed;
            LuminaLocalization.SetFallbackCulture(previousFallback);
            LuminaLocalization.SetCulture(previousCulture);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void StrictResourcesRespectCultureAncestryAndSatelliteOnlyManagers()
    {
        var previousCulture = LuminaLocalization.CurrentCulture;
        var previousFallback = LuminaLocalization.FallbackCulture;
        try
        {
            var manager = new TestResourceManager(hasNeutral: true);
            LuminaLocalization.RegisterResourceManager(manager, CultureInfo.GetCultureInfo("zh-CN"), 3000);
            LuminaLocalization.SetFallbackCulture("zh-Hant");
            LuminaLocalization.SetCulture("zh-TW");
            Assert.Equal("Traditional", LuminaLocalization.Get("Audit.Script"));
            LuminaLocalization.SetCulture("zh-CN");
            Assert.Equal("Simplified", LuminaLocalization.Get("Audit.Script"));

            LuminaLocalization.RegisterResourceManager(new TestResourceManager(hasNeutral: false), CultureInfo.GetCultureInfo("en"), 3001);
            LuminaLocalization.SetCulture("de-DE");
            Assert.Equal("Satellite", LuminaLocalization.Get("Audit.Satellite"));
        }
        finally
        {
            LuminaLocalization.SetFallbackCulture(previousFallback);
            LuminaLocalization.SetCulture(previousCulture);
        }
    }

    [AvaloniaFact]
    public void SeparatedTagsKeepRejectedInputAndAllowStyleOverride()
    {
        var input = new LuminaTagInput { MaxCount = 1 };
        var style = new Style(x => x.OfType<LuminaTagInput>());
        style.Setters.Add(new Setter(LuminaTagInput.AllowDuplicatesProperty, false));
        var window = new Window { Content = input };
        window.Styles.Add(style);
        window.Show();
        try
        {
            Assert.False(input.AllowDuplicates);
            var box = input.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "PART_TextBox");
            box.Text = "first, second,third";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("first", Assert.Single(input.Tags!.Cast<string>()));
            Assert.Equal(" second,third", input.PendingText);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void NavigationTracksCollectionChangesAndDenseInheritance()
    {
        var children = new ObservableCollection<LuminaNavigationItem>();
        var parent = new LuminaNavigationItem { NavigationKey = "parent", ItemsSource = children };
        var roots = new ObservableCollection<LuminaNavigationItem> { parent };
        var navigation = new LuminaNavigationView { ItemsSource = roots, SelectedKey = "leaf" };
        var window = new Window { Content = navigation };
        window.Show();
        try
        {
            Assert.False(parent.HasNavigationChildren());
            var leaf = new LuminaNavigationItem { NavigationKey = "leaf" };
            children.Add(leaf);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(leaf, navigation.SelectedItem);
            Assert.True(parent.HasNavigationChildren());
            navigation.IsDense = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(parent.IsDense);
            parent.IsDense = false;
            Assert.False(parent.IsDense);
            parent.ClearValue(LuminaNavigationItem.IsDenseProperty);
            Assert.True(parent.IsDense);
            navigation.IsDense = false;
            Assert.False(parent.IsDense);
            children.Remove(leaf);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(navigation.SelectedItem);
            Assert.False(leaf.IsSelected);
            Assert.False(parent.HasNavigationChildren());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CollectionChangesPreserveUnkeyedSelectionUntilRemoved()
    {
        var selected = new LuminaNavigationItem();
        var siblings = new ObservableCollection<LuminaNavigationItem> { selected };
        var parent = new LuminaNavigationItem { ItemsSource = siblings, IsExpanded = true };
        var roots = new ObservableCollection<LuminaNavigationItem> { parent };
        var navigation = new LuminaNavigationView { ItemsSource = roots };
        var window = new Window { Content = navigation };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            selected.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.Same(selected, navigation.SelectedItem);
            Assert.Null(navigation.SelectedKey);
            var unrelated = new LuminaNavigationItem();
            roots.Add(unrelated);
            siblings.Add(new LuminaNavigationItem());
            Dispatcher.UIThread.RunJobs();
            Assert.Same(selected, navigation.SelectedItem);
            roots.Remove(unrelated);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(selected, navigation.SelectedItem);
            siblings.Remove(selected);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(navigation.SelectedItem);
            Assert.False(selected.IsSelected);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(",")]
    [InlineData(" , ")]
    public void SeparatorOnlyInputDoesNotCommitNextLetter(string text)
    {
        var input = new LuminaTagInput();
        var window = new Window { Content = input };
        window.Show();
        try
        {
            var box = input.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "PART_TextBox");
            box.Text = text;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Empty, input.PendingText);
            box.Text += "h";
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(input.Tags!);
            Assert.Equal("h", input.PendingText);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void NavigationItemWithEmptySourceIsInvoked()
    {
        var leaf = new LuminaNavigationItem { NavigationKey = "leaf", ItemsSource = new ObservableCollection<LuminaNavigationItem>() };
        var navigation = new LuminaNavigationView();
        navigation.Items.Add(leaf);
        var window = new Window { Content = navigation };
        window.Show();
        try
        {
            leaf.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.Same(leaf, navigation.SelectedItem);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task EmptyLazyNodeCanBeSelectedAndFailuresAreReported()
    {
        var error = new InvalidOperationException("load failed");
        var node = new LuminaCascaderNode
        {
            Label = "Leaf",
            Value = "leaf",
            HasUnloadedChildren = true,
            LoadChildrenAsync = _ => Task.FromException<System.Collections.Generic.IEnumerable<LuminaCascaderNode>>(error)
        };
        var cascader = new LuminaCascader { ItemsSource = new[] { node } };
        LuminaCascaderLoadFailedEventArgs? failure = null;
        cascader.ChildrenLoadFailed += (_, args) => failure = args;
        var click = typeof(LuminaCascader).GetMethod("OnNodeClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)click.Invoke(cascader, new object[] { node })!;
        Assert.Same(node, failure?.Node);
        Assert.Same(error, failure?.Exception);
        Assert.False(node.IsLoaded);
        node.LoadChildrenAsync = _ => Task.FromResult<System.Collections.Generic.IEnumerable<LuminaCascaderNode>>(Array.Empty<LuminaCascaderNode>());
        await (Task)click.Invoke(cascader, new object[] { node })!;
        Assert.True(node.IsLeaf);
        await (Task)click.Invoke(cascader, new object[] { node })!;
        Assert.Equal("leaf", cascader.SelectedValue);
    }

    [AvaloniaFact]
    public void RadarRedrawsForCategoryChanges()
    {
        var categories = new ObservableCollection<string> { "A", "B", "C" };
        var chart = new CountingRadarChart { Categories = categories };
        var window = new Window { Width = 400, Height = 300, Content = chart };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()?.Dispose();
            int before = chart.Renders;
            categories[0] = "Updated";
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()?.Dispose();
            Assert.True(chart.Renders > before);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ImageCachesRespectBypassAndCurrentDuration()
    {
        var loader = new LuminaImageLoader();
        using var bitmap = new WriteableBitmap(new PixelSize(2, 2), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        const string url = "https://example.test/image.png";
        const string resource = "avares://App/image.png";
        loader.DecodedCache.Set(LuminaDecodedImageCache.BuildKey(url, 0, 0), bitmap);
        loader.DecodedCache.Set(LuminaDecodedImageCache.BuildKey(resource, 0, 0), bitmap);
        var cached = new LuminaImageLoadOptions(LuminaImageCacheMode.Memory, TimeSpan.FromMinutes(1), null);
        Assert.Same(bitmap, loader.TryGetCachedImage(url, cached));
        Assert.Same(bitmap, loader.TryGetCachedImage(resource, cached));
        Assert.Null(loader.TryGetCachedImage(resource, cached with { CacheMode = LuminaImageCacheMode.None }));
        Assert.Null(loader.TryGetCachedImage(resource, cached with { CacheDuration = TimeSpan.Zero }));
        Assert.Same(bitmap, loader.TryGetCachedImage(resource, cached));

        var cache = new LuminaImageCache();
        await cache.SetAsync(url, new byte[] { 1 }, cached, CancellationToken.None);
        Assert.NotNull(await cache.GetAsync(url, cached, CancellationToken.None));
        Assert.Null(await cache.GetAsync(url, cached with { CacheDuration = TimeSpan.Zero }, CancellationToken.None));
        Assert.NotNull(await cache.GetAsync(url, cached, CancellationToken.None));
    }

    [AvaloniaFact]
    public async Task RemoteImageBypassAndExpiryActuallyRefetch()
    {
        using var bitmap = new WriteableBitmap(new PixelSize(2, 2), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        var handler = new ImageHandler(stream.ToArray());
        using var client = new HttpClient(handler);
        var loader = new LuminaImageLoader(client, new LuminaImageCache { IsDiskCacheEnabled = false });
        var options = new LuminaImageLoadOptions(LuminaImageCacheMode.None, TimeSpan.FromMinutes(1), null);
        const string url = "https://example.test/image.png";

        Assert.NotNull(await loader.LoadAsync(url, options, CancellationToken.None));
        Assert.NotNull(await loader.LoadAsync(url, options, CancellationToken.None));
        Assert.Equal(2, handler.Requests);
        options = options with { CacheMode = LuminaImageCacheMode.Memory };
        IImage? first = await loader.LoadAsync(url, options, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Same(first, await loader.LoadAsync(url, options, CancellationToken.None));
        Assert.Same(first, loader.TryGetCachedImage(url, options));
        Assert.Equal(3, handler.Requests);
        Assert.NotNull(await loader.LoadAsync(url, options with { CacheDuration = TimeSpan.Zero }, CancellationToken.None));
        Assert.Equal(4, handler.Requests);
        Assert.Same(first, loader.TryGetCachedImage(url, options));
        var customCache = new CountingByteCache(stream.ToArray());
        loader.Cache = customCache;
        Assert.Null(loader.TryGetCachedImage(url, options));
        Assert.NotNull(await loader.LoadAsync(url, options, CancellationToken.None));
        Assert.NotNull(await loader.LoadAsync(url, options, CancellationToken.None));
        Assert.Equal(2, customCache.Reads);
        Assert.Equal(4, handler.Requests);
    }

    [AvaloniaFact]
    public async Task RemoteDecodedImagesKeepOriginalByteCacheAge()
    {
        string directory = Path.Combine(Path.GetTempPath(), "LuminaImageTest-" + Guid.NewGuid().ToString("N"));
        using var bitmap = new WriteableBitmap(new PixelSize(2, 2), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        byte[] bytes = stream.ToArray();
        var handler = new ImageHandler(bytes);
        using var client = new HttpClient(handler);
        var cache = new LuminaImageCache();
        var loader = new LuminaImageLoader(client, cache);
        var options = new LuminaImageLoadOptions(LuminaImageCacheMode.Disk, TimeSpan.FromDays(3), directory);
        const string url = "https://example.test/aged.png";
        string? file = null;
        try
        {
            await cache.SetAsync(url, bytes, options, CancellationToken.None);
            file = Assert.Single(Directory.GetFiles(directory));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
            options = options with { CacheMode = LuminaImageCacheMode.MemoryAndDisk };
            foreach (int width in new[] { 1, 2 })
            {
                var sized = options with { DecodePixelWidth = width };
                IImage? image = await loader.LoadAsync(url, sized, CancellationToken.None);
                Assert.NotNull(image);
                Assert.Null(loader.TryGetCachedImage(url, sized with { CacheDuration = TimeSpan.FromDays(1) }));
                Assert.Same(image, loader.TryGetCachedImage(url, sized));
            }
            Assert.Equal(0, handler.Requests);
            Assert.NotNull(await loader.LoadAsync(url, options with { DecodePixelWidth = 1, CacheDuration = TimeSpan.FromDays(1) }, CancellationToken.None));
            Assert.Equal(1, handler.Requests);
        }
        finally
        {
            if (file != null && File.Exists(file)) File.Delete(file);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    [Fact]
    public async Task DiskCacheReadDoesNotExtendOriginalExpiry()
    {
        string directory = Path.Combine(Path.GetTempPath(), "LuminaImageTest-" + Guid.NewGuid().ToString("N"));
        var cache = new LuminaImageCache { IsDiskCacheEnabled = true };
        var options = new LuminaImageLoadOptions(LuminaImageCacheMode.Disk, TimeSpan.FromDays(3), directory);
        const string url = "https://example.test/old.png";
        string? file = null;
        try
        {
            await cache.SetAsync(url, new byte[] { 1 }, options, CancellationToken.None);
            file = Assert.Single(Directory.GetFiles(directory));
            DateTime oldWrite = DateTime.UtcNow.AddDays(-2);
            File.SetLastWriteTimeUtc(file, oldWrite);
            oldWrite = File.GetLastWriteTimeUtc(file);
            options = options with { CacheMode = LuminaImageCacheMode.MemoryAndDisk };
            Assert.NotNull(await cache.GetAsync(url, options, CancellationToken.None));
            Assert.Equal(oldWrite, File.GetLastWriteTimeUtc(file));
            Assert.Null(await cache.GetAsync(url, options with { CacheDuration = TimeSpan.FromDays(1) }, CancellationToken.None));
            Assert.NotNull(await cache.GetAsync(url, options, CancellationToken.None));
            var diskOnly = options with { CacheMode = LuminaImageCacheMode.Disk };
            Assert.Null(await cache.GetAsync(url, diskOnly with { CacheDuration = TimeSpan.FromDays(1) }, CancellationToken.None));
            Assert.True(File.Exists(file));
            Assert.NotNull(await cache.GetAsync(url, diskOnly, CancellationToken.None));
        }
        finally
        {
            if (file != null && File.Exists(file)) File.Delete(file);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    [AvaloniaFact]
    public async Task ImageCachesHandleMaxValueDurationAndCacheReplacement()
    {
        using var bitmap = new WriteableBitmap(new PixelSize(2, 2), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        var handler = new ImageHandler(stream.ToArray());
        using var client = new HttpClient(handler);
        var loader = new LuminaImageLoader(client, new LuminaImageCache { IsDiskCacheEnabled = false });
        var options = new LuminaImageLoadOptions(LuminaImageCacheMode.Memory, TimeSpan.MaxValue, null);
        const string url = "https://example.test/max-duration.png";

        IImage? first = await loader.LoadAsync(url, options, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Same(first, loader.TryGetCachedImage(url, options));
        Assert.Equal(1, handler.Requests);

        loader.Cache = new LuminaImageCache { IsDiskCacheEnabled = false };
        Assert.Null(loader.TryGetCachedImage(url, options));
        IImage? second = await loader.LoadAsync(url, options, CancellationToken.None);
        Assert.NotNull(second);
        Assert.Equal(2, handler.Requests);
    }

    private sealed class StringObserver(Action<string> onNext) : IObserver<string>
    {
        public void OnNext(string value) => onNext(value);
        public void OnError(Exception error) => throw error;
        public void OnCompleted() { }
    }

    private sealed class TestResourceManager : ResourceManager
    {
        private readonly bool _hasNeutral;
        private readonly ResourceSet _neutral = CreateSet("Audit.Script", "Simplified");
        private readonly ResourceSet _traditional = CreateSet("Audit.Script", "Traditional");
        private readonly ResourceSet _satellite = CreateSet("Audit.Satellite", "Satellite");

        public TestResourceManager(bool hasNeutral) => _hasNeutral = hasNeutral;

        private static ResourceSet CreateSet(string key, string value)
        {
            using var stream = new MemoryStream();
            using var writer = new ResourceWriter(stream);
            writer.AddResource(key, value);
            writer.Generate();
            return new ResourceSet(new MemoryStream(stream.ToArray()));
        }

        public override ResourceSet? GetResourceSet(CultureInfo culture, bool createIfNotExists, bool tryParents)
        {
            if (culture.Name.Length == 0)
                return _hasNeutral ? _neutral : throw new MissingManifestResourceException();
            return culture.Name switch
            {
                "zh-Hant" => _traditional,
                "de" => _satellite,
                "zh-CN" when _hasNeutral => _neutral,
                _ => null
            };
        }

        public override string? GetString(string name, CultureInfo? culture)
        {
            for (CultureInfo current = culture ?? CultureInfo.InvariantCulture; ; current = current.Parent)
            {
                string? value = GetResourceSet(current, true, false)?.GetString(name);
                if (value != null || current.Name.Length == 0) return value;
            }
        }
    }

    private sealed class ImageHandler(byte[] image) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image) });
        }
    }

    private sealed class CountingByteCache(byte[] bytes) : ILuminaImageCache
    {
        public int Reads { get; private set; }
        public Task<byte[]?> GetAsync(string key, LuminaImageLoadOptions options, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult<byte[]?>(bytes);
        }
        public Task SetAsync(string key, byte[] value, LuminaImageLoadOptions options, CancellationToken cancellationToken) => Task.CompletedTask;
        public void Clear() { }
    }

    private sealed class CountingRadarChart : LuminaRadarChart
    {
        public int Renders { get; private set; }
        public override void Render(DrawingContext context)
        {
            Renders++;
            base.Render(context);
        }
    }
}
