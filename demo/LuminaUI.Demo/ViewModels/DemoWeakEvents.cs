using System;
using LuminaUI.Localization;
using LuminaUI.Theming;

namespace LuminaUI.Demo.ViewModels;

internal static class DemoWeakEvents
{
    public static void SubscribeLanguageChanged<T>(T target, Action<T> onChanged)
        where T : class
    {
        var weak = new WeakReference<T>(target);
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (weak.TryGetTarget(out var strong))
            {
                onChanged(strong);
            }
            else
            {
                LuminaLocalization.LanguageChanged -= handler;
            }
        };
        LuminaLocalization.LanguageChanged += handler;
    }

    public static void SubscribeThemeModeChanged<T>(T target, Action<T> onChanged)
        where T : class
    {
        var weak = new WeakReference<T>(target);
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (weak.TryGetTarget(out var strong))
            {
                onChanged(strong);
            }
            else
            {
                LuminaThemeManager.ThemeModeChanged -= handler;
            }
        };
        LuminaThemeManager.ThemeModeChanged += handler;
    }
}
