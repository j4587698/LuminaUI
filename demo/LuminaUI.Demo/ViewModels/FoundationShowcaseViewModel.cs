using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using LuminaUI.Localization;

namespace LuminaUI.Demo.ViewModels;

public partial class FoundationShowcaseViewModel : ObservableObject
{
    public FoundationShowcaseViewModel()
    {
        RefreshValidationErrors();
        DemoWeakEvents.SubscribeLanguageChanged(this, vm => vm.OnLanguageChanged(null, EventArgs.Empty));
    }

    [ObservableProperty]
    private string _invalidEmail = "duplicate@lumina.dev";

    [ObservableProperty]
    private IReadOnlyList<object> _invalidEmailErrors = [];

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        RefreshValidationErrors();
    }

    private void RefreshValidationErrors()
    {
        InvalidEmailErrors =
        [
            LuminaLocalization.Get("Sandbox.Text.0499"),
            LuminaLocalization.Get("Sandbox.Text.0500")
        ];
    }
}
