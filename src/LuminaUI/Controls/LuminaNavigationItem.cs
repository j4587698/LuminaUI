using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LuminaUI.Extensions;

namespace LuminaUI.Controls;

[TemplatePart("PART_Header", typeof(Control))]
[TemplatePart("PART_ItemsContainer", typeof(Border))]
[TemplatePart("PART_ItemsPresenter", typeof(ItemsPresenter))]
public class LuminaNavigationItem : ItemsControl
{
    private Control? _headerElement;

    private Border? _itemsContainer;

    private ItemsPresenter? _itemsPresenter;

    private int _expansionStateVersion;

    private bool _hasAppliedInitialExpansion;

    public static readonly StyledProperty<object?> HeaderProperty = AvaloniaProperty.Register<LuminaNavigationItem, object?>(nameof(Header));

    public static readonly StyledProperty<IDataTemplate?> HeaderTemplateProperty = AvaloniaProperty.Register<LuminaNavigationItem, IDataTemplate?>(nameof(HeaderTemplate));

    public static readonly StyledProperty<object?> IconProperty = AvaloniaProperty.Register<LuminaNavigationItem, object?>(nameof(Icon));

    public static readonly StyledProperty<IDataTemplate?> IconTemplateProperty = AvaloniaProperty.Register<LuminaNavigationItem, IDataTemplate?>(nameof(IconTemplate));

    public static readonly StyledProperty<string?> NavigationKeyProperty = AvaloniaProperty.Register<LuminaNavigationItem, string?>(nameof(NavigationKey));

    public static readonly StyledProperty<bool> IsSelectedProperty = AvaloniaProperty.Register<LuminaNavigationItem, bool>(nameof(IsSelected), defaultValue: false, inherits: false, BindingMode.TwoWay);

    public static readonly StyledProperty<bool> IsExpandedProperty = AvaloniaProperty.Register<LuminaNavigationItem, bool>(nameof(IsExpanded), defaultValue: false, inherits: false, BindingMode.TwoWay);

    public static readonly StyledProperty<bool> IsDenseProperty = AvaloniaProperty.Register<LuminaNavigationItem, bool>(nameof(IsDense), defaultValue: false, inherits: true);

    public static readonly StyledProperty<int> LevelProperty = AvaloniaProperty.Register<LuminaNavigationItem, int>(nameof(Level), defaultValue: 0);

    public static readonly StyledProperty<ICommand?> CommandProperty = AvaloniaProperty.Register<LuminaNavigationItem, ICommand?>(nameof(Command));

    public static readonly StyledProperty<object?> CommandParameterProperty = AvaloniaProperty.Register<LuminaNavigationItem, object?>(nameof(CommandParameter));

    public static readonly RoutedEvent<RoutedEventArgs> InvokedEvent = RoutedEvent.Register<LuminaNavigationItem, RoutedEventArgs>(nameof(Invoked), RoutingStrategies.Bubble);

    public object? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public IDataTemplate? HeaderTemplate
    {
        get => GetValue(HeaderTemplateProperty);
        set => SetValue(HeaderTemplateProperty, value);
    }

    public object? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public IDataTemplate? IconTemplate
    {
        get => GetValue(IconTemplateProperty);
        set => SetValue(IconTemplateProperty, value);
    }

    public string? NavigationKey
    {
        get => GetValue(NavigationKeyProperty);
        set => SetValue(NavigationKeyProperty, value);
    }

    public bool IsSelected
    {
        get => GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public bool IsDense
    {
        get => GetValue(IsDenseProperty);
        set => SetValue(IsDenseProperty, value);
    }

    public int Level
    {
        get => GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    public event EventHandler<RoutedEventArgs>? Invoked
    {
        add
        {
            AddHandler(InvokedEvent, value);
        }
        remove
        {
            RemoveHandler(InvokedEvent, value);
        }
    }

    public LuminaNavigationItem()
    {
        Items.CollectionChanged += (_, _) =>
        {
            UpdatePseudoClasses();
            if (IsExpanded)
            {
                QueueExpansionRefresh();
            }
        };
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_headerElement != null)
        {
            _headerElement.PointerEntered -= OnHeaderPointerEntered;
            _headerElement.PointerExited -= OnHeaderPointerExited;
            _headerElement.PointerReleased -= OnHeaderPointerReleased;
        }
        base.OnApplyTemplate(e);
        _headerElement = e.NameScope.FindRequired<Control>("PART_Header");
        _itemsContainer = e.NameScope.FindRequired<Border>("PART_ItemsContainer");
        _itemsPresenter = e.NameScope.FindRequired<ItemsPresenter>("PART_ItemsPresenter");
        if (_headerElement != null)
        {
            _headerElement.PointerEntered += OnHeaderPointerEntered;
            _headerElement.PointerExited += OnHeaderPointerExited;
            _headerElement.PointerReleased += OnHeaderPointerReleased;
        }
        PseudoClasses.Set(":headerpointerover", value: false);
        UpdatePseudoClasses();
        ApplyExpansionState(animated: false);
        int version = _expansionStateVersion;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => {
            if (version == _expansionStateVersion)
            {
                ApplyExpansionState(animated: false);
            }
            _hasAppliedInitialExpansion = true;
        }, DispatcherPriority.Loaded);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsSelectedProperty || change.Property == ItemsControl.ItemsSourceProperty || change.Property == IsDenseProperty)
        {
            UpdatePseudoClasses();
        }
        if (change.Property == LevelProperty)
        {
            Classes.Set("Child", Level > 0);
            UpdatePseudoClasses();
        }
        if (change.Property == LuminaShell.IsMenuCompactProperty)
        {
            UpdatePseudoClasses();
            ApplyExpansionState(animated: false);
        }
        if (change.Property == IsExpandedProperty)
        {
            _expansionStateVersion++;
            UpdatePseudoClasses();
            ApplyExpansionState(_hasAppliedInitialExpansion);
        }
        else if (change.Property == ItemsControl.ItemsSourceProperty && IsExpanded)
        {
            QueueExpansionRefresh();
        }
    }

    protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        UpdatePseudoClasses();
        QueueExpansionRefresh();
    }

    protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromLogicalTree(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled)
        {
            if (e.Key == Key.Return || e.Key == Key.Space)
            {
                InvokeOrToggle();
                e.Handled = true;
            }
            else if (e.Key == Key.Right && HasNavigationChildren())
            {
                IsExpanded = true;
                e.Handled = true;
            }
            else if (e.Key == Key.Left && HasNavigationChildren())
            {
                IsExpanded = false;
                e.Handled = true;
            }
        }
    }

    private void OnHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left)
        {
            InvokeOrToggle();
            e.Handled = true;
        }
    }

    private void OnHeaderPointerEntered(object? sender, PointerEventArgs e)
    {
        PseudoClasses.Set(":headerpointerover", value: true);
    }

    private void OnHeaderPointerExited(object? sender, PointerEventArgs e)
    {
        PseudoClasses.Set(":headerpointerover", value: false);
    }

    private void InvokeOrToggle()
    {
        bool hasNavigationChildren = HasNavigationChildren();
        // 紧凑模式下，父级项通过浮层展示子项，不展开整个菜单。
        if (LuminaShell.GetIsMenuCompact(this) && hasNavigationChildren)
        {
            IsExpanded = true;
            ShowCompactSubMenu();
            return;
        }

        if (hasNavigationChildren)
        {
            IsExpanded = !IsExpanded;
            return;
        }

        InvokeLeaf();
    }

    private void InvokeLeaf()
    {
        object parameter = CommandParameter ?? this;
        ICommand? command = Command;
        if (command != null && command.CanExecute(parameter))
        {
            command.Execute(parameter);
        }
        RaiseEvent(new RoutedEventArgs(InvokedEvent, this));
    }

    private void ShowCompactSubMenu()
    {
        IReadOnlyList<MenuItem> items = CreateCompactSubMenuItems(this);
        if (items.Count == 0)
        {
            return;
        }

        MenuFlyout flyout = new MenuFlyout
        {
            Placement = PlacementMode.RightEdgeAlignedTop,
            HorizontalOffset = 4,
            ItemsSource = items
        };
        flyout.ShowAt(_headerElement ?? this);
    }

    private static IReadOnlyList<MenuItem> CreateCompactSubMenuItems(LuminaNavigationItem owner)
    {
        return EnumerateDirectNavigationItems(owner).Select(CreateCompactSubMenuItem).ToArray();
    }

    private static MenuItem CreateCompactSubMenuItem(LuminaNavigationItem navigationItem)
    {
        MenuItem menuItem = new MenuItem
        {
            Header = CreateMenuFlyoutContent(navigationItem.Header, navigationItem.Name),
            HeaderTemplate = navigationItem.HeaderTemplate,
            Icon = CreateMenuFlyoutIcon(navigationItem),
            IsEnabled = navigationItem.IsEnabled
        };

        IReadOnlyList<MenuItem> children = CreateCompactSubMenuItems(navigationItem);
        if (children.Count > 0)
        {
            menuItem.ItemsSource = children;
        }
        else if (navigationItem.HasNavigationChildren())
        {
            menuItem.IsEnabled = false;
        }
        else
        {
            menuItem.Click += (_, _) => navigationItem.InvokeLeaf();
        }

        return menuItem;
    }

    private static object? CreateMenuFlyoutContent(object? value, object? fallback = null)
    {
        return value is Control ? fallback : value ?? fallback;
    }

    private static object? CreateMenuFlyoutIcon(LuminaNavigationItem navigationItem)
    {
        object? icon = navigationItem.Icon;
        if (icon == null || icon is Control)
        {
            return null;
        }

        ContentControl iconHost = new ContentControl
        {
            Content = icon,
            ContentTemplate = navigationItem.IconTemplate,
            IsHitTestVisible = false,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        CopyDataTemplates(iconHost, navigationItem);
        return iconHost;
    }

    private static void CopyDataTemplates(Control target, Control source)
    {
        foreach (Control control in EnumerateSelfAndLogicalAncestorControls(source))
        {
            foreach (IDataTemplate dataTemplate in control.DataTemplates)
            {
                target.DataTemplates.Add(dataTemplate);
            }
        }
    }

    private static IEnumerable<Control> EnumerateSelfAndLogicalAncestorControls(Control source)
    {
        yield return source;
        foreach (ILogical ancestor in source.GetLogicalAncestors())
        {
            if (ancestor is Control control)
            {
                yield return control;
            }
        }
    }

    private static IEnumerable<LuminaNavigationItem> EnumerateDirectNavigationItems(ItemsControl owner)
    {
        foreach (object? item in EnumerateItems(owner.Items))
        {
            if (item is LuminaNavigationItem navigationItem)
            {
                yield return navigationItem;
            }
        }
        if (owner.ItemsSource == null)
        {
            yield break;
        }
        foreach (object? item in EnumerateItems(owner.ItemsSource))
        {
            if (item is LuminaNavigationItem navigationItem)
            {
                yield return navigationItem;
            }
        }
    }

    private static IEnumerable<object?> EnumerateItems(IEnumerable source)
    {
        foreach (object? item in source)
        {
            yield return item;
        }
    }

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        recycleKey = null;
        return item is not LuminaNavigationItem;
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
    {
        return (item as LuminaNavigationItem) ?? new LuminaNavigationItem();
    }

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (container is LuminaNavigationItem navItem)
        {
            if (item is not LuminaNavigationItem)
            {
                if (!navItem.IsSet(HeaderProperty))
                {
                    navItem.SetCurrentValue(HeaderProperty, item);
                }
                if (!navItem.IsSet(HeaderTemplateProperty) && HeaderTemplate != null)
                {
                    navItem.SetCurrentValue(HeaderTemplateProperty, HeaderTemplate);
                }
            }
            navItem.SetCurrentValue(LevelProperty, Level + 1);
            navItem.Classes.Set("Child", true);
        }
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        base.ClearContainerForItemOverride(container);
        if (container is LuminaNavigationItem navItem)
        {
            navItem.Classes.Set("Child", false);
        }
    }

    public bool HasNavigationChildren()
    {
        return Items.Count > 0;
    }

    private void UpdatePseudoClasses()
    {
        PseudoClasses.Set(":selected", IsSelected);
        PseudoClasses.Set(":expanded", IsExpanded);
        PseudoClasses.Set(":hasitems", HasNavigationChildren());
        PseudoClasses.Set(":compact", LuminaShell.GetIsMenuCompact(this));
        PseudoClasses.Set(":dense", IsDense);
        PseudoClasses.Set(":child", Level > 0);
    }

    private void QueueExpansionRefresh()
    {
        int version = _expansionStateVersion;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => {
            if (version == _expansionStateVersion)
            {
                ApplyExpansionState(animated: false);
            }
        }, DispatcherPriority.Loaded);
    }

    private void ApplyExpansionState(bool animated)
    {
        if (_itemsContainer != null)
        {
            bool canShowItems = IsExpanded && !LuminaShell.GetIsMenuCompact(this);
            double targetHeight = canShowItems ? MeasureItemsHeight() : 0.0;
            if (!canShowItems)
            {
                _itemsContainer.Height = 0.0;
                _itemsContainer.Opacity = 0.0;
                if (!animated)
                {
                    _itemsContainer.IsVisible = false;
                }
                else
                {
                    int version = ++_expansionStateVersion;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => {
                        if (version == _expansionStateVersion && !IsExpanded)
                        {
                            _itemsContainer.IsVisible = false;
                        }
                    }, DispatcherPriority.Background);
                }
            }
            else
            {
                _itemsContainer.IsVisible = true;
                _itemsContainer.Height = targetHeight;
                _itemsContainer.Opacity = 1.0;
            }
        }
    }

    private double MeasureItemsHeight()
    {
        if (_itemsPresenter == null)
        {
            return 0.0;
        }
        double width = _itemsContainer?.Bounds.Width ?? Bounds.Width;
        if (width <= 0.0)
        {
            width = (Bounds.Width > 0.0) ? Bounds.Width : 220.0;
        }
        _itemsPresenter.Measure(new Size(width, double.PositiveInfinity));
        return Math.Ceiling(Math.Max(0.0, _itemsPresenter.DesiredSize.Height));
    }
}
