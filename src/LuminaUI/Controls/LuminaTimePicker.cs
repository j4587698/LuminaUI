using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LuminaUI.Localization;

namespace LuminaUI.Controls;

[TemplatePart("PART_TextBox", typeof(TextBox))]
[TemplatePart("PART_Button", typeof(Button))]
[TemplatePart("PART_Popup", typeof(Popup))]
[TemplatePart("PART_HoursList", typeof(ListBox))]
[TemplatePart("PART_MinutesList", typeof(ListBox))]
[TemplatePart("PART_SecondsList", typeof(ListBox))]
[TemplatePart("PART_NowButton", typeof(Button))]
[TemplatePart("PART_ClearButton", typeof(Button))]
[TemplatePart("PART_ConfirmButton", typeof(Button))]
[PseudoClasses(":has-value", ":dropdownopen")]
public class LuminaTimePicker : TemplatedControl
{
    private static readonly List<string> HoursSource = Enumerable.Range(0, 24).Select(i => i.ToString("D2")).ToList();
    private static readonly List<string> MinutesSource = Enumerable.Range(0, 60).Select(i => i.ToString("D2")).ToList();
    private static readonly List<string> SecondsSource = Enumerable.Range(0, 60).Select(i => i.ToString("D2")).ToList();

    private TextBox? _textBox;
    private Button? _button;
    private Popup? _popup;
    private ListBox? _hoursList;
    private ListBox? _minutesList;
    private ListBox? _secondsList;
    private Button? _nowButton;
    private Button? _clearButton;
    private Button? _confirmButton;

    private bool _isUpdatingInternally;
    private bool _isDropDownOpen;

    public static readonly StyledProperty<TimeSpan?> SelectedTimeProperty =
        AvaloniaProperty.Register<LuminaTimePicker, TimeSpan?>(
            nameof(SelectedTime),
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string> TimeFormatProperty =
        AvaloniaProperty.Register<LuminaTimePicker, string>(
            nameof(TimeFormat),
            "HH:mm:ss");

    public static readonly StyledProperty<string> PlaceholderTextProperty =
        AvaloniaProperty.Register<LuminaTimePicker, string>(
            nameof(PlaceholderText),
            "Select time");

    public static readonly StyledProperty<bool> UseSecondsProperty =
        AvaloniaProperty.Register<LuminaTimePicker, bool>(
            nameof(UseSeconds),
            defaultValue: true);

    public static readonly StyledProperty<bool> ShowNowButtonProperty =
        AvaloniaProperty.Register<LuminaTimePicker, bool>(
            nameof(ShowNowButton),
            defaultValue: true);

    public static readonly StyledProperty<bool> ShowClearButtonProperty =
        AvaloniaProperty.Register<LuminaTimePicker, bool>(
            nameof(ShowClearButton),
            defaultValue: true);

    public static readonly StyledProperty<LuminaPopupType> PopupTypeProperty =
        AvaloniaProperty.Register<LuminaTimePicker, LuminaPopupType>(
            nameof(PopupType),
            LuminaPopupType.Auto);

    public static readonly DirectProperty<LuminaTimePicker, bool> IsDropDownOpenProperty =
        AvaloniaProperty.RegisterDirect<LuminaTimePicker, bool>(
            nameof(IsDropDownOpen),
            o => o.IsDropDownOpen,
            (o, v) => o.IsDropDownOpen = v,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<ICommand?> SelectionChangedCommandProperty =
        AvaloniaProperty.Register<LuminaTimePicker, ICommand?>(
            nameof(SelectionChangedCommand));

    public static readonly RoutedEvent<RoutedEventArgs> SelectedTimeChangedEvent =
        RoutedEvent.Register<LuminaTimePicker, RoutedEventArgs>(
            nameof(SelectedTimeChanged),
            RoutingStrategies.Bubble);

    public TimeSpan? SelectedTime
    {
        get => GetValue(SelectedTimeProperty);
        set => SetValue(SelectedTimeProperty, value);
    }

    public string TimeFormat
    {
        get => GetValue(TimeFormatProperty);
        set => SetValue(TimeFormatProperty, value);
    }

    public string PlaceholderText
    {
        get => GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    public bool UseSeconds
    {
        get => GetValue(UseSecondsProperty);
        set => SetValue(UseSecondsProperty, value);
    }

    public bool ShowNowButton
    {
        get => GetValue(ShowNowButtonProperty);
        set => SetValue(ShowNowButtonProperty, value);
    }

    public bool ShowClearButton
    {
        get => GetValue(ShowClearButtonProperty);
        set => SetValue(ShowClearButtonProperty, value);
    }

    public LuminaPopupType PopupType
    {
        get => GetValue(PopupTypeProperty);
        set => SetValue(PopupTypeProperty, value);
    }

    public bool IsDropDownOpen
    {
        get => _isDropDownOpen;
        set
        {
            if (SetAndRaise(IsDropDownOpenProperty, ref _isDropDownOpen, value))
            {
                PseudoClasses.Set(":dropdownopen", value);
                if (value)
                {
                    OnDropDownOpened();
                }
            }
        }
    }

    public ICommand? SelectionChangedCommand
    {
        get => GetValue(SelectionChangedCommandProperty);
        set => SetValue(SelectionChangedCommandProperty, value);
    }

    public event EventHandler<RoutedEventArgs>? SelectedTimeChanged
    {
        add => AddHandler(SelectedTimeChangedEvent, value);
        remove => RemoveHandler(SelectedTimeChangedEvent, value);
    }

    static LuminaTimePicker()
    {
        FocusableProperty.OverrideDefaultValue<LuminaTimePicker>(true);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        if (_button != null) _button.Click -= OnButtonClick;
        if (_textBox != null)
        {
            _textBox.LostFocus -= OnTextBoxLostFocus;
            _textBox.KeyDown -= OnTextBoxKeyDown;
        }
        if (_nowButton != null) _nowButton.Click -= OnNowButtonClick;
        if (_clearButton != null) _clearButton.Click -= OnClearButtonClick;
        if (_confirmButton != null) _confirmButton.Click -= OnConfirmButtonClick;
        if (_hoursList != null) _hoursList.SelectionChanged -= OnTimeListSelectionChanged;
        if (_minutesList != null) _minutesList.SelectionChanged -= OnTimeListSelectionChanged;
        if (_secondsList != null) _secondsList.SelectionChanged -= OnTimeListSelectionChanged;

        _textBox = e.NameScope.Find<TextBox>("PART_TextBox");
        _button = e.NameScope.Find<Button>("PART_Button");
        _popup = e.NameScope.Find<Popup>("PART_Popup");
        _hoursList = e.NameScope.Find<ListBox>("PART_HoursList");
        _minutesList = e.NameScope.Find<ListBox>("PART_MinutesList");
        _secondsList = e.NameScope.Find<ListBox>("PART_SecondsList");
        _nowButton = e.NameScope.Find<Button>("PART_NowButton");
        _clearButton = e.NameScope.Find<Button>("PART_ClearButton");
        _confirmButton = e.NameScope.Find<Button>("PART_ConfirmButton");

        if (_hoursList != null) _hoursList.ItemsSource = HoursSource;
        if (_minutesList != null) _minutesList.ItemsSource = MinutesSource;
        if (_secondsList != null) _secondsList.ItemsSource = SecondsSource;

        if (_button != null) _button.Click += OnButtonClick;
        if (_textBox != null)
        {
            _textBox.LostFocus += OnTextBoxLostFocus;
            _textBox.KeyDown += OnTextBoxKeyDown;
        }
        if (_nowButton != null) _nowButton.Click += OnNowButtonClick;
        if (_clearButton != null) _clearButton.Click += OnClearButtonClick;
        if (_confirmButton != null) _confirmButton.Click += OnConfirmButtonClick;
        if (_hoursList != null) _hoursList.SelectionChanged += OnTimeListSelectionChanged;
        if (_minutesList != null) _minutesList.SelectionChanged += OnTimeListSelectionChanged;
        if (_secondsList != null) _secondsList.SelectionChanged += OnTimeListSelectionChanged;

        SyncControlsFromValue(SelectedTime);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SelectedTimeProperty)
        {
            var newVal = change.GetNewValue<TimeSpan?>();
            PseudoClasses.Set(":has-value", newVal.HasValue);
            if (!_isUpdatingInternally)
            {
                SyncControlsFromValue(newVal);
            }
            RaiseEvent(new RoutedEventArgs(SelectedTimeChangedEvent, this));
            if (SelectionChangedCommand?.CanExecute(newVal) == true)
            {
                SelectionChangedCommand.Execute(newVal);
            }
        }
        else if (change.Property == TimeFormatProperty)
        {
            SyncTextBoxFromValue(SelectedTime);
        }
    }

    private void OnButtonClick(object? sender, RoutedEventArgs e)
    {
        IsDropDownOpen = !IsDropDownOpen;
    }

    private void OnDropDownOpened()
    {
        var current = SelectedTime ?? DateTime.Now.TimeOfDay;
        _isUpdatingInternally = true;
        try
        {
            if (_hoursList != null) _hoursList.SelectedIndex = Math.Clamp(current.Hours, 0, 23);
            if (_minutesList != null) _minutesList.SelectedIndex = Math.Clamp(current.Minutes, 0, 59);
            if (_secondsList != null) _secondsList.SelectedIndex = Math.Clamp(current.Seconds, 0, 59);

            Dispatcher.UIThread.Post(() =>
            {
                ScrollToCenter(_hoursList, _hoursList?.SelectedIndex ?? -1);
                ScrollToCenter(_minutesList, _minutesList?.SelectedIndex ?? -1);
                ScrollToCenter(_secondsList, _secondsList?.SelectedIndex ?? -1);
            }, DispatcherPriority.Loaded);
        }
        finally
        {
            _isUpdatingInternally = false;
        }
    }

    private void OnTimeListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingInternally) return;

        int h = _hoursList?.SelectedIndex >= 0 ? _hoursList.SelectedIndex : DateTime.Now.Hour;
        int m = _minutesList?.SelectedIndex >= 0 ? _minutesList.SelectedIndex : DateTime.Now.Minute;
        int s = (UseSeconds && _secondsList?.SelectedIndex >= 0) ? _secondsList.SelectedIndex : (SelectedTime?.Seconds ?? 0);

        _isUpdatingInternally = true;
        try
        {
            SelectedTime = new TimeSpan(h, m, s);
            SyncTextBoxFromValue(SelectedTime);
        }
        finally
        {
            _isUpdatingInternally = false;
        }
    }

    private void OnNowButtonClick(object? sender, RoutedEventArgs e)
    {
        var now = DateTime.Now.TimeOfDay;
        SelectedTime = UseSeconds ? new TimeSpan(now.Hours, now.Minutes, now.Seconds) : new TimeSpan(now.Hours, now.Minutes, 0);
        SyncControlsFromValue(SelectedTime);
        IsDropDownOpen = false;
    }

    private void OnClearButtonClick(object? sender, RoutedEventArgs e)
    {
        SelectedTime = null;
        SyncControlsFromValue(null);
        IsDropDownOpen = false;
    }

    private void OnConfirmButtonClick(object? sender, RoutedEventArgs e)
    {
        if (!SelectedTime.HasValue)
        {
            int h = _hoursList?.SelectedIndex >= 0 ? _hoursList.SelectedIndex : DateTime.Now.Hour;
            int m = _minutesList?.SelectedIndex >= 0 ? _minutesList.SelectedIndex : DateTime.Now.Minute;
            int s = (UseSeconds && _secondsList?.SelectedIndex >= 0) ? _secondsList.SelectedIndex : 0;
            SelectedTime = new TimeSpan(h, m, s);
        }
        SyncTextBoxFromValue(SelectedTime);
        IsDropDownOpen = false;
    }

    private void OnTextBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        CommitTextBoxText();
    }

    private void OnTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitTextBoxText();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && !IsDropDownOpen)
        {
            IsDropDownOpen = true;
            e.Handled = true;
        }
    }

    private void CommitTextBoxText()
    {
        if (_textBox == null) return;
        var text = _textBox.Text?.Trim();

        if (string.IsNullOrWhiteSpace(text))
        {
            SelectedTime = null;
            return;
        }

        if (TimeSpan.TryParse(text, CultureInfo.CurrentCulture, out var parsed) ||
            TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out parsed) ||
            (DateTime.TryParse(text, out var dt) && (parsed = dt.TimeOfDay) != default))
        {
            SelectedTime = parsed;
        }
        else
        {
            SyncTextBoxFromValue(SelectedTime);
        }
    }

    private void SyncControlsFromValue(TimeSpan? time)
    {
        bool previousUpdating = _isUpdatingInternally;
        _isUpdatingInternally = true;
        try
        {
            SyncTextBoxFromValue(time);

            if (time.HasValue)
            {
                if (_hoursList != null) _hoursList.SelectedIndex = time.Value.Hours;
                if (_minutesList != null) _minutesList.SelectedIndex = time.Value.Minutes;
                if (_secondsList != null) _secondsList.SelectedIndex = time.Value.Seconds;
            }
            else
            {
                if (_hoursList != null) _hoursList.SelectedIndex = -1;
                if (_minutesList != null) _minutesList.SelectedIndex = -1;
                if (_secondsList != null) _secondsList.SelectedIndex = -1;
            }
        }
        finally
        {
            _isUpdatingInternally = previousUpdating;
        }
    }

    private void SyncTextBoxFromValue(TimeSpan? time)
    {
        if (_textBox != null)
        {
            if (!time.HasValue)
            {
                _textBox.Text = string.Empty;
                return;
            }

            DateTime dummy = DateTime.Today.Add(time.Value);
            _textBox.Text = dummy.ToString(TimeFormat);
        }
    }

    private static void ScrollToCenter(ListBox? list, int index)
    {
        if (list == null || index < 0) return;
        var scrollViewer = list.FindDescendantOfType<ScrollViewer>();
        if (scrollViewer != null)
        {
            const double itemHeight = 38.0;
            const double visibleItems = 6.0;
            double targetY = Math.Max(0, (index - (visibleItems / 2.0 - 0.5)) * itemHeight);
            scrollViewer.Offset = new Vector(scrollViewer.Offset.X, targetY);
        }
        else if (list.SelectedItem != null)
        {
            list.ScrollIntoView(list.SelectedItem);
        }
    }
}
