using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Resources;
using Avalonia.Threading;

namespace LuminaUI.Localization;

public static class LuminaLocalization
{
    private sealed record ResourceSource(ResourceManager ResourceManager, int Priority, int Order, CultureInfo? NeutralCulture);

    private readonly record struct ResourceCacheKey(string Key, string CultureName);

    private readonly record struct ObservableCacheKey(string Key, string? Fallback);

    private const string CoreResourceBaseName = "LuminaUI.Localization.Resources.LuminaUIStrings";

    private static readonly CultureInfo DefaultFallbackCulture = CultureInfo.GetCultureInfo("en-US");

    private static readonly List<CultureInfo> RegisteredCultures;

    private static readonly List<ResourceSource> ResourceSources;

    private static readonly Dictionary<ResourceCacheKey, string> ResourceCache = new();

    private static readonly Dictionary<ObservableCacheKey, LocalizedStringObservable> Observables = new();

    private static readonly object SyncRoot = new();

    private static int _nextResourceOrder;

    private static long _cacheGeneration;

    public static CultureInfo FallbackCulture { get; private set; }

    public static CultureInfo CurrentCulture { get; private set; }

    public static IReadOnlyList<CultureInfo> SupportedCultures
    {
        get
        {
            lock (SyncRoot)
            {
                return RegisteredCultures.ToArray();
            }
        }
    }

    public static event EventHandler? LanguageChanged;

    public static CultureInfo DetectSystemCulture()
    {
        return FindSupportedCulture(CultureInfo.CurrentUICulture) ?? FallbackCulture;
    }

    public static void UseSystemCulture()
    {
        SetCulture(DetectSystemCulture());
    }

    public static void SetCulture(string cultureName)
    {
        SetCulture(CultureInfo.GetCultureInfo(cultureName));
    }

    public static void SetCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        if (CurrentCulture.Name.Equals(culture.Name, StringComparison.OrdinalIgnoreCase))
        {
            ApplyThreadCulture(culture);
            return;
        }

        CurrentCulture = culture;
        ApplyThreadCulture(culture);
        NotifyLanguageChanged();
    }

    public static void SetFallbackCulture(string cultureName)
    {
        SetFallbackCulture(CultureInfo.GetCultureInfo(cultureName));
    }

    public static void SetFallbackCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        FallbackCulture = culture;
        RegisterSupportedCulture(culture);
        ClearResourceCache();
        NotifyLanguageChanged();
    }

    public static void RegisterSupportedCulture(string cultureName)
    {
        RegisterSupportedCulture(CultureInfo.GetCultureInfo(cultureName));
    }

    public static void RegisterSupportedCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        lock (SyncRoot)
        {
            if (!RegisteredCultures.Any(item => item.Name.Equals(culture.Name, StringComparison.OrdinalIgnoreCase)))
            {
                RegisteredCultures.Add(culture);
            }
        }
    }

    /// <summary>
    /// Registers a resource manager using its normal resource fallback behavior.
    /// </summary>
    public static void RegisterResourceManager(ResourceManager resourceManager, int priority = 100)
    {
        RegisterResourceManagerCore(resourceManager, priority, neutralCulture: null);
    }

    /// <summary>
    /// Registers a resource manager with the language of its neutral resources, so the configured
    /// fallback culture takes precedence when the current language has no translation.
    /// </summary>
    public static void RegisterResourceManager(ResourceManager resourceManager, CultureInfo neutralCulture, int priority = 100)
    {
        ArgumentNullException.ThrowIfNull(neutralCulture);
        RegisterResourceManagerCore(resourceManager, priority, neutralCulture);
    }

    private static void RegisterResourceManagerCore(ResourceManager resourceManager, int priority, CultureInfo? neutralCulture)
    {
        ArgumentNullException.ThrowIfNull(resourceManager, "resourceManager");
        lock (SyncRoot)
        {
            ResourceSources.Add(new ResourceSource(resourceManager, priority, _nextResourceOrder++, neutralCulture));
            ResourceSources.Sort((ResourceSource left, ResourceSource right) =>
            {
                int num = right.Priority.CompareTo(left.Priority);
                return (num != 0) ? num : right.Order.CompareTo(left.Order);
            });
            ResourceCache.Clear();
            _cacheGeneration++;
        }
        NotifyLanguageChanged();
    }

    public static string Get(string key)
    {
        string value;
        return TryGet(key, out value) ? value : string.Empty;
    }

    public static string Get(string key, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        string value;
        return TryGet(key, culture, out value) ? value : string.Empty;
    }

    public static bool TryGet(string key, out string value)
    {
        value = string.Empty;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }
        CultureInfo current = CurrentCulture;
        CultureInfo fallback = FallbackCulture;
        if (!current.Name.Equals(fallback.Name, StringComparison.OrdinalIgnoreCase))
        {
            string? exact = GetResourceString(key, current, allowNeutralFallback: false);
            if (!string.IsNullOrEmpty(exact))
            {
                value = exact;
                return true;
            }
        }
        return TryGet(key, fallback, out value);
    }

    public static bool TryGet(string key, CultureInfo culture, out string value)
    {
        ArgumentNullException.ThrowIfNull(culture);
        value = string.Empty;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }
        value = GetResourceString(key, culture, allowNeutralFallback: true) ?? string.Empty;
        return value.Length > 0;
    }

    public static string Format(string key, params object?[] args)
    {
        return string.Format(CurrentCulture, Get(key), args);
    }

    public static IObservable<string> Observe(string key, string? fallback = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var cacheKey = new ObservableCacheKey(key, fallback);
        lock (SyncRoot)
        {
            if (!Observables.TryGetValue(cacheKey, out var observable))
            {
                observable = new LocalizedStringObservable(key, fallback);
                Observables.Add(cacheKey, observable);
            }

            return observable;
        }
    }

    private static CultureInfo? FindSupportedCulture(CultureInfo culture)
    {
        CultureInfo[] snapshot;
        lock (SyncRoot)
        {
            snapshot = RegisteredCultures.ToArray();
        }
        CultureInfo current = culture;
        while (!string.IsNullOrEmpty(current.Name))
        {
            CultureInfo? exact = snapshot.FirstOrDefault(item => item.Name.Equals(current.Name, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
            {
                return exact;
            }
            current = current.Parent;
        }
        return snapshot.FirstOrDefault(item => item.TwoLetterISOLanguageName.Equals(culture.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase));
    }

    private static string? GetResourceString(string key, CultureInfo culture, bool allowNeutralFallback)
    {
        ArgumentNullException.ThrowIfNull(culture);
        string cacheCulture = allowNeutralFallback ? culture.Name : $"strict:{culture.Name}";
        var cacheKey = new ResourceCacheKey(key, cacheCulture);
        long capturedGeneration;
        ResourceSource[] sourcesSnapshot;
        lock (SyncRoot)
        {
            if (ResourceCache.TryGetValue(cacheKey, out var cachedValue))
            {
                return cachedValue.Length == 0 ? null : cachedValue;
            }
            capturedGeneration = _cacheGeneration;
            sourcesSnapshot = ResourceSources.ToArray();
        }

        string value = GetResourceStringCore(sourcesSnapshot, key, culture, allowNeutralFallback) ?? string.Empty;
        lock (SyncRoot)
        {
            if (_cacheGeneration == capturedGeneration)
            {
                ResourceCache[cacheKey] = value;
            }
        }

        return value.Length == 0 ? null : value;
    }

    private static string? GetResourceStringCore(ResourceSource[] sources, string key, CultureInfo culture, bool allowNeutralFallback)
    {
        foreach (ResourceSource source in sources)
        {
            try
            {
                if (allowNeutralFallback || source.NeutralCulture is null)
                {
                    string? value = source.ResourceManager.GetString(key, culture);
                    if (!string.IsNullOrEmpty(value))
                    {
                        return value;
                    }
                }
                else
                {
                    ResourceSet? neutral = TryGetResourceSet(source.ResourceManager, CultureInfo.InvariantCulture);
                    bool useNeutral = false;
                    for (CultureInfo ancestor = culture; !string.IsNullOrEmpty(ancestor.Name); ancestor = ancestor.Parent)
                    {
                        if (ancestor.Name.Equals(source.NeutralCulture.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            useNeutral = true;
                            break;
                        }
                    }
                    CultureInfo current = culture;
                    while (!string.IsNullOrEmpty(current.Name))
                    {
                        ResourceSet? set = TryGetResourceSet(source.ResourceManager, current);
                        string? value = set != neutral || useNeutral ? set?.GetString(key, source.ResourceManager.IgnoreCase) : null;
                        if (!string.IsNullOrEmpty(value))
                        {
                            return value;
                        }
                        current = current.Parent;
                    }
                    if (useNeutral)
                    {
                        string? value = neutral?.GetString(key, source.ResourceManager.IgnoreCase);
                        if (!string.IsNullOrEmpty(value))
                        {
                            return value;
                        }
                    }
                }
            }
            catch (MissingManifestResourceException)
            {
            }
        }
        return null;
    }

    private static ResourceSet? TryGetResourceSet(ResourceManager manager, CultureInfo culture)
    {
        try
        {
            return manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false);
        }
        catch (MissingManifestResourceException)
        {
            // A manager can contain satellite resources without a neutral manifest.
            return null;
        }
    }

    private static void ApplyThreadCulture(CultureInfo culture)
    {
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    private static void ClearResourceCache()
    {
        lock (SyncRoot)
        {
            ResourceCache.Clear();
            _cacheGeneration++;
        }
    }

    private static void NotifyLanguageChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(NotifyLanguageChanged);
            return;
        }

        ApplyThreadCulture(CurrentCulture);
        LocalizedStringObservable[] observables;
        lock (SyncRoot)
        {
            observables = Observables.Values.ToArray();
        }

        foreach (var observable in observables)
        {
            observable.Notify();
        }

        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    private sealed class LocalizedStringObservable : IObservable<string>
    {
        private readonly List<IObserver<string>> _observers = [];
        private readonly string _key;
        private readonly string? _fallback;

        public LocalizedStringObservable(string key, string? fallback)
        {
            _key = key;
            _fallback = fallback;
        }

        public IDisposable Subscribe(IObserver<string> observer)
        {
            ArgumentNullException.ThrowIfNull(observer);
            lock (_observers)
            {
                _observers.Add(observer);
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                observer.OnNext(GetValue());
            }
            else
            {
                Dispatcher.UIThread.Post(() =>
                {
                    lock (_observers)
                    {
                        if (!_observers.Contains(observer))
                            return;
                    }
                    observer.OnNext(GetValue());
                });
            }
            return new Subscription(this, observer);
        }

        public void Notify()
        {
            IObserver<string>[] observers;
            lock (_observers)
            {
                if (_observers.Count == 0)
                {
                    return;
                }

                observers = _observers.ToArray();
            }

            var value = GetValue();
            foreach (var observer in observers)
            {
                observer.OnNext(value);
            }
        }

        private string GetValue()
        {
            return TryGet(_key, out var value) ? value : _fallback ?? _key;
        }

        private void Unsubscribe(IObserver<string> observer)
        {
            lock (_observers)
            {
                _observers.Remove(observer);
            }
        }

        private sealed class Subscription : IDisposable
        {
            private LocalizedStringObservable? _owner;
            private IObserver<string>? _observer;

            public Subscription(LocalizedStringObservable owner, IObserver<string> observer)
            {
                _owner = owner;
                _observer = observer;
            }

            public void Dispose()
            {
                var owner = _owner;
                var observer = _observer;
                if (owner != null && observer != null)
                {
                    owner.Unsubscribe(observer);
                    _owner = null;
                    _observer = null;
                }
            }
        }
    }

    static LuminaLocalization()
    {
        RegisteredCultures = [DefaultFallbackCulture, CultureInfo.GetCultureInfo("zh-CN")];
        ResourceSources =
        [
            new ResourceSource(new ResourceManager(CoreResourceBaseName, typeof(LuminaLocalization).Assembly), 0, 0, CultureInfo.GetCultureInfo("en"))
        ];
        _nextResourceOrder = 1;
        FallbackCulture = DefaultFallbackCulture;
        CurrentCulture = DetectSystemCulture();
    }
}
