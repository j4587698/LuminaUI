using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Resources;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LuminaUI.Charts;
using LuminaUI.Controls;
using LuminaUI.Localization;
using LuminaUI.Markdown;
using LuminaUI.Markdown.Controls;
using LuminaUI.Services;
using LuminaUI.Theming;
using Xunit;

[assembly: NeutralResourcesLanguage("fr")]

namespace LuminaUI.Tests;

[Collection("Localization state")]
public class AuditRegressionTests
{
    [AvaloniaFact]
    public async Task ShellPreservesNavigationStackWhenReattached()
    {
        var shell = new LuminaShell();
        shell.RegisterRoute("home", () => new TextBlock { Text = "Home" });
        shell.NavigateTo("home");
        var window = new Window { Content = shell };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var detail = new ContentPage { Content = new TextBlock { Text = "Detail" } };
            await shell.PushAsync(detail, LuminaShellPushOptions.WithoutPageTransition());
            Assert.Equal(2, shell.NavigationStackDepth);

            window.Content = null;
            window.Content = shell;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(2, shell.NavigationStackDepth);
            Assert.Same(detail, shell.ActiveRouteContent);
            await shell.PopAsync();
            Assert.Equal(1, shell.NavigationStackDepth);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void RefreshPreservesExistingThemeResourceInclude()
    {
        var root = Application.Current!.Resources;
        bool hadOriginal = root.ThemeDictionaries.TryGetValue(ThemeVariant.Light, out var original);
        var include = new ResourceInclude(new Uri("avares://LuminaUI/"))
        {
            Source = new Uri("avares://LuminaUI/Themes/Light.axaml"),
        };
        root.ThemeDictionaries[ThemeVariant.Light] = include;
        try
        {
            LuminaThemeManager.Refresh();
            var wrapper = Assert.IsAssignableFrom<IResourceDictionary>(root.ThemeDictionaries[ThemeVariant.Light]);
            Assert.Contains(include, wrapper.MergedDictionaries);
            Assert.True(wrapper.TryGetResource("LuminaBackground", ThemeVariant.Light, out _));
            LuminaThemeManager.Refresh();
            Assert.Same(wrapper, root.ThemeDictionaries[ThemeVariant.Light]);
            Assert.Single(wrapper.MergedDictionaries);
        }
        finally
        {
            if (hadOriginal)
                root.ThemeDictionaries[ThemeVariant.Light] = original!;
            else
                root.ThemeDictionaries.Remove(ThemeVariant.Light);
        }
    }

    [AvaloniaFact]
    public void PaginationPageSizeSelectorTracksSelectionAndVisibility()
    {
        var pagination = new LuminaPagination { TotalCount = 100, ShowPageSizeSelector = true };
        var window = new Window { Content = pagination };
        window.Show();
        try
        {
            pagination.CurrentPage = 10;
            var selector = pagination.GetVisualDescendants().OfType<ComboBox>()
                .Single(item => item.Name == "PART_PageSizeSelector");
            Assert.True(selector.IsVisible);
            Assert.Equal(10, selector.SelectedItem);
            selector.SelectedItem = 50;
            Assert.Equal(50, pagination.PageSize);
            Assert.Equal(2, pagination.CurrentPage);
            Assert.Equal("2 / 2", pagination.PageInfoText);
            pagination.PageSize = 20;
            Assert.Equal(20, selector.SelectedItem);
            pagination.PageSizeOptions!.Add(0);
            selector.SelectedItem = 0;
            Assert.Equal(20, pagination.PageSize);
            Assert.Equal(20, selector.SelectedItem);
            pagination.PageSizeOptions.Add(25);
            selector.SelectedItem = 25;
            Assert.Equal(25, pagination.PageSize);
            Assert.Equal("2 / 4", pagination.PageInfoText);
            pagination.PageSizeOptions.Remove(25);
            Assert.Equal(25, pagination.PageSize);
            pagination.PageSizeOptions.Add(25);
            Assert.Equal(25, selector.SelectedItem);
            pagination.ShowPageSizeSelector = false;
            Assert.False(selector.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CustomResourceManagersUseTheirOwnNeutralLanguage()
    {
        var previousCulture = LuminaLocalization.CurrentCulture;
        var previousFallback = LuminaLocalization.FallbackCulture;
        var manager = new ResourceManager("LuminaUI.Tests.Resources.RegressionStrings", typeof(AuditRegressionTests).Assembly);
        try
        {
            var legacyManager = new ResourceManager("LuminaUI.Tests.Resources.LegacyStrings", typeof(AuditRegressionTests).Assembly);
            LuminaLocalization.RegisterResourceManager(legacyManager, 900);
            LuminaLocalization.SetFallbackCulture("zh-CN");
            LuminaLocalization.SetCulture("fr-FR");
            Assert.Equal("Annuler", LuminaLocalization.Get("Regression.Legacy"));

            LuminaLocalization.RegisterResourceManager(manager, CultureInfo.GetCultureInfo("fr"), 901);
            Assert.Equal("Annuler", LuminaLocalization.Get("Regression.Strict"));
            LuminaLocalization.SetCulture("de-DE");
            Assert.Equal("Chinese override", LuminaLocalization.Get("Regression.Strict"));
        }
        finally
        {
            LuminaLocalization.SetFallbackCulture(previousFallback);
            LuminaLocalization.SetCulture(previousCulture);
        }
    }

    [AvaloniaFact]
    public void DisableContainerHasControlThemeAndRendersContent()
    {
        var child = new TextBlock { Text = "Protected content" };
        var container = new LuminaDisableContainer
        {
            IsDisabled = true,
            DisabledTip = "Locked",
            Content = child,
        };
        var window = new Window { Width = 320, Height = 160, Content = container };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(container.Template);
            Assert.Contains(child, container.GetVisualDescendants());
            var overlay = container.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "PART_DisableOverlay");
            Assert.NotNull(overlay);
            Assert.True(overlay.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void LoadingVisualBarDoesNotCrashOnNarrowWidth()
    {
        var loading = new LuminaLoading
        {
            Kind = LuminaLoadingKind.Bar,
            IsActive = true,
            Width = 20,
            Height = 16,
        };
        var window = new Window { Width = 100, Height = 60, Content = loading };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TimePickerAndDateTimePickerClearWithoutReentrancyCorruption()
    {
        var timePicker = new LuminaTimePicker { UseSeconds = true };
        var dateTimePicker = new LuminaDateTimePicker { UseSeconds = true };
        var panel = new StackPanel { Children = { timePicker, dateTimePicker } };
        var window = new Window { Width = 400, Height = 300, Content = panel };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var targetTime = new TimeSpan(14, 35, 42);
            timePicker.SelectedTime = targetTime;
            Assert.Equal(targetTime, timePicker.SelectedTime);
            timePicker.SelectedTime = null;
            Assert.Null(timePicker.SelectedTime);

            var targetDateTime = new DateTime(2026, 6, 15, 9, 25, 33);
            dateTimePicker.SelectedDateTime = targetDateTime;
            Assert.Equal(targetDateTime, dateTimePicker.SelectedDateTime);
            dateTimePicker.SelectedDateTime = null;
            Assert.Null(dateTimePicker.SelectedDateTime);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ShowConfirmAsyncResolvesFalseWhenDialogDismissedExternally()
    {
        var host = new LuminaOverlayHost();
        var window = new Window { Width = 480, Height = 360, Content = host };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Task<bool> confirmTask = LuminaDialogService.Instance.ShowConfirmAsync(host, "Confirm", "Proceed?");
            Dispatcher.UIThread.RunJobs();
            Assert.True(host.IsDialogOpen);

            host.CloseDialog();
            Dispatcher.UIThread.RunJobs();

            Task completed = await Task.WhenAny(confirmTask, Task.Delay(TimeSpan.FromSeconds(2)));
            Assert.Same(confirmTask, completed);
            Assert.False(await confirmTask);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ShowConfirmAsyncReturnsButtonResult()
    {
        var host = new LuminaOverlayHost();
        var window = new Window { Width = 480, Height = 360, Content = host };
        window.Show();
        try
        {
            foreach (bool confirm in new[] { true, false })
            {
                Task<bool> task = LuminaDialogService.Instance.ShowConfirmAsync(
                    host, "Confirm", "Proceed?", confirmText: "Yes", cancelText: "No");
                Dispatcher.UIThread.RunJobs();
                var button = host.GetVisualDescendants().OfType<Button>()
                    .Single(item => Equals(item.Content, confirm ? "Yes" : "No"));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(confirm, await task);
                Assert.False(host.IsDialogOpen);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ShowConfirmAsyncResolvesWhenShellDialogIsClosedOrReplaced()
    {
        var shell = new LuminaShell();
        var window = new Window { Width = 480, Height = 360, Content = shell };
        window.Show();
        try
        {
            foreach (bool replace in new[] { false, true })
            {
                Task<bool> task = LuminaDialogService.Instance.ShowConfirmAsync(shell, "Confirm", "Proceed?");
                Dispatcher.UIThread.RunJobs();
                Assert.True(shell.IsDialogOpen);
                if (replace)
                {
                    shell.ShowDialog(new LuminaDialog());
                }
                else
                {
                    shell.CloseDialog();
                }

                Assert.True(task.IsCompleted);
                Assert.False(await task);
            }

            Task<bool> confirmTask = LuminaDialogService.Instance.ShowConfirmAsync(
                shell, "Confirm", "Proceed?", confirmText: "Yes");
            Dispatcher.UIThread.RunJobs();
            var confirmButton = shell.GetVisualDescendants().OfType<Button>()
                .Single(item => Equals(item.Content, "Yes"));
            confirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(await confirmTask);
            Assert.False(shell.IsDialogOpen);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void MarkdownBlocksUnsafeImageUrlsAndRendersHtmlEntities()
    {
        var markdown = new LuminaMarkdown
        {
            Text = """
                A &amp; B &lt;C&gt; &copy;

                ![local](file:///C:/Windows/win.ini)

                ![smb](<\\attacker\share\leak.png>)

                ![data](< data:image/png;base64,iVBORw0KGgo=>)

                ![safe](https://example.com/ok.png)
                """
        };
        var window = new Window { Width = 600, Height = 500, Content = markdown };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var images = markdown.GetVisualDescendants().OfType<LuminaImage>().ToList();
            Assert.Single(images);
            Assert.Equal("https://example.com/ok.png", images[0].Source);

            string renderedText = string.Join(
                "\n",
                markdown.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Select(tb => tb.Inlines is { Count: > 0 }
                        ? string.Concat(tb.Inlines.OfType<Run>().Select(r => r.Text))
                        : tb.Text ?? string.Empty));
            Assert.Contains("A & B <C> \u00A9", renderedText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ChartsSurviveNullEntriesInvalidPropertiesAndOverflow()
    {
        var lineChart = new LuminaLineChart
        {
            Width = 320,
            Height = 200,
            TransitionDuration = double.PositiveInfinity,
            AxisLabelFontSize = double.NaN,
            GridLineThickness = double.NaN,
            XAxis = new LuminaChartAxis
            {
                Kind = LuminaChartAxisKind.Category,
                Categories = new List<string> { "Q1", null!, "Q3" },
            },
            Series = new List<LuminaChartSeries>
            {
                new LuminaChartSeries
                {
                    Points = new List<LuminaChartPoint>
                    {
                        new(0, 10),
                        null!,
                        new(2, 30),
                    },
                },
            },
        };

        var pieChart = new LuminaPieChart
        {
            Width = 200,
            Height = 200,
            Slices = new List<LuminaPieSlice>
            {
                new() { Label = "A", Value = 1e308 },
                new() { Label = "B", Value = 1e308 },
            },
        };

        var panel = new StackPanel { Children = { lineChart, pieChart } };
        var window = new Window { Width = 400, Height = 450, Content = panel };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void LocalizationHonorsCustomFallbackCultureAndGuardsNullCulture()
    {
        var prevCurrent = LuminaLocalization.CurrentCulture;
        var prevFallback = LuminaLocalization.FallbackCulture;
        try
        {
            Assert.Throws<ArgumentNullException>(() => LuminaLocalization.RegisterSupportedCulture((CultureInfo)null!));
            Assert.Throws<ArgumentNullException>(() => LuminaLocalization.Get(LuminaLocalizationKeys.CommonCancel, null!));
            Assert.Throws<ArgumentNullException>(() => LuminaLocalization.TryGet(LuminaLocalizationKeys.CommonCancel, null!, out _));

            LuminaLocalization.SetFallbackCulture("en-US");
            LuminaLocalization.SetCulture("zh-CN");
            Assert.Equal("取消", LuminaLocalization.Get(LuminaLocalizationKeys.CommonCancel));
            LuminaLocalization.SetFallbackCulture("zh-CN");
            LuminaLocalization.SetCulture("en-US");
            Assert.Equal("Cancel", LuminaLocalization.Get(LuminaLocalizationKeys.CommonCancel));
            LuminaLocalization.SetCulture("en-GB");
            Assert.Equal("Cancel", LuminaLocalization.Get(LuminaLocalizationKeys.CommonCancel));

            LuminaLocalization.Get(LuminaLocalizationKeys.CommonCancel, CultureInfo.GetCultureInfo("fr-FR"));
            LuminaLocalization.SetCulture("fr-FR");
            string cancel = LuminaLocalization.Get(LuminaLocalizationKeys.CommonCancel);
            Assert.Equal("取消", cancel);
        }
        finally
        {
            LuminaLocalization.SetFallbackCulture(prevFallback);
            LuminaLocalization.SetCulture(prevCurrent);
        }
    }
}
