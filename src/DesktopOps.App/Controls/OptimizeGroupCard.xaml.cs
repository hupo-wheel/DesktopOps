using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using DesktopOps.App.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace DesktopOps.App.Controls;

/// <summary>
/// 第 8 步的阶段分组卡片：可折叠标题栏、三态组总开关、高风险警示、
/// 自适应 1~3 列条目网格；折叠时清空条目源以避免创建不可见的行。
/// </summary>
public sealed partial class OptimizeGroupCard : UserControl
{
    /// <summary>卡片标题。</summary>
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header),
        typeof(string),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(string.Empty, OnHeaderChanged));

    /// <summary>卡片说明。</summary>
    public static readonly DependencyProperty SubHeaderProperty = DependencyProperty.Register(
        nameof(SubHeader),
        typeof(string),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(string.Empty, OnVisualOnlyChanged));

    /// <summary>标题右侧计数文案。</summary>
    public static readonly DependencyProperty SummaryProperty = DependencyProperty.Register(
        nameof(Summary),
        typeof(string),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(string.Empty, OnVisualOnlyChanged));

    /// <summary>搜索命中文案（无搜索时为空）。</summary>
    public static readonly DependencyProperty MatchTextProperty = DependencyProperty.Register(
        nameof(MatchText),
        typeof(string),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(string.Empty, OnVisualOnlyChanged));

    /// <summary>折叠状态（双向绑定）。</summary>
    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded),
        typeof(bool),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(false, OnIsExpandedChanged));

    /// <summary>展开时高风险警示条文案。</summary>
    public static readonly DependencyProperty WarningTextProperty = DependencyProperty.Register(
        nameof(WarningText),
        typeof(string),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(string.Empty, OnVisualOnlyChanged));

    /// <summary>组总开关（双向绑定；关闭时批量取消复选项）。</summary>
    public static readonly DependencyProperty IsGroupEnabledProperty = DependencyProperty.Register(
        nameof(IsGroupEnabled),
        typeof(bool),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(false, OnVisualOnlyChanged));

    /// <summary>分组状态（On / Off / Indeterminate）。</summary>
    public static readonly DependencyProperty GroupStateProperty = DependencyProperty.Register(
        nameof(GroupState),
        typeof(OptimizeGroupState),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(OptimizeGroupState.Off, OnGroupStateChanged));

    /// <summary>风险级别。</summary>
    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
        nameof(Severity),
        typeof(OptimizeGroupSeverity),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(OptimizeGroupSeverity.Normal, OnSeverityChanged));

    /// <summary>条目集合。</summary>
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource),
        typeof(IEnumerable<OptimizeItemViewModel>),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(null, OnItemsSourceChanged));

    /// <summary>分类小节集合（非空时按分类分节展示，忽略条目集合的平铺）。</summary>
    public static readonly DependencyProperty SectionsSourceProperty = DependencyProperty.Register(
        nameof(SectionsSource),
        typeof(IEnumerable<OptimizeCategorySectionViewModel>),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(null, OnSectionsSourceChanged));

    /// <summary>可选标题模板覆盖。</summary>
    public static readonly DependencyProperty HeaderTemplateProperty = DependencyProperty.Register(
        nameof(HeaderTemplate),
        typeof(DataTemplate),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(null, OnHeaderTemplateChanged));

    /// <summary>可选条目模板覆盖。</summary>
    public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
        nameof(ItemTemplate),
        typeof(DataTemplate),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(null, OnItemTemplateChanged));

    /// <summary>条目是否使用右侧开关模板（原创工具）。</summary>
    public static readonly DependencyProperty UseToggleItemsProperty = DependencyProperty.Register(
        nameof(UseToggleItems),
        typeof(bool),
        typeof(OptimizeGroupCard),
        new PropertyMetadata(false, OnItemTemplateChanged));

    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);
    private static readonly Duration AnimationDuration = new(TimeSpan.FromMilliseconds(200));

    private bool _isLoaded;
    private Storyboard? _chevronStoryboard;
    private Storyboard? _fadeStoryboard;

    /// <summary>创建阶段分组卡片。</summary>
    public OptimizeGroupCard()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>卡片标题。</summary>
    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    /// <summary>卡片说明。</summary>
    public string SubHeader
    {
        get => (string)GetValue(SubHeaderProperty);
        set => SetValue(SubHeaderProperty, value);
    }

    /// <summary>标题右侧计数文案。</summary>
    public string Summary
    {
        get => (string)GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    /// <summary>搜索命中文案（无搜索时为空）。</summary>
    public string MatchText
    {
        get => (string)GetValue(MatchTextProperty);
        set => SetValue(MatchTextProperty, value);
    }

    /// <summary>折叠状态（双向绑定）。</summary>
    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    /// <summary>展开时高风险警示条文案。</summary>
    public string WarningText
    {
        get => (string)GetValue(WarningTextProperty);
        set => SetValue(WarningTextProperty, value);
    }

    /// <summary>组总开关（双向绑定）。</summary>
    public bool IsGroupEnabled
    {
        get => (bool)GetValue(IsGroupEnabledProperty);
        set => SetValue(IsGroupEnabledProperty, value);
    }

    /// <summary>分组状态。</summary>
    public OptimizeGroupState GroupState
    {
        get => (OptimizeGroupState)GetValue(GroupStateProperty);
        set => SetValue(GroupStateProperty, value);
    }

    /// <summary>风险级别。</summary>
    public OptimizeGroupSeverity Severity
    {
        get => (OptimizeGroupSeverity)GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    /// <summary>条目集合。</summary>
    public IEnumerable<OptimizeItemViewModel>? ItemsSource
    {
        get => (IEnumerable<OptimizeItemViewModel>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    /// <summary>分类小节集合（非空时按分类分节展示）。</summary>
    public IEnumerable<OptimizeCategorySectionViewModel>? SectionsSource
    {
        get => (IEnumerable<OptimizeCategorySectionViewModel>?)GetValue(SectionsSourceProperty);
        set => SetValue(SectionsSourceProperty, value);
    }

    private bool HasSections => SectionsSource?.Any() == true;

    /// <summary>可选标题模板覆盖。</summary>
    public DataTemplate? HeaderTemplate
    {
        get => (DataTemplate?)GetValue(HeaderTemplateProperty);
        set => SetValue(HeaderTemplateProperty, value);
    }

    /// <summary>可选条目模板覆盖。</summary>
    public DataTemplate? ItemTemplate
    {
        get => (DataTemplate?)GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }

    /// <summary>条目是否使用右侧开关模板（原创工具）。</summary>
    public bool UseToggleItems
    {
        get => (bool)GetValue(UseToggleItemsProperty);
        set => SetValue(UseToggleItemsProperty, value);
    }

    private static void OnHeaderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is OptimizeGroupCard card)
        {
            card.HeaderTemplateHost.Content = e.NewValue;
        }
    }

    private static void OnVisualOnlyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // 文本类属性由 x:Bind 直接更新，无需额外处理。
    }

    private static void OnIsExpandedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is OptimizeGroupCard card && card._isLoaded)
        {
            card.ApplyExpandedState(animate: true);
        }
    }

    private static void OnGroupStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is OptimizeGroupCard card && card._isLoaded)
        {
            card.UpdateIndeterminate();
        }
    }

    private static void OnSeverityChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is OptimizeGroupCard card && card._isLoaded)
        {
            card.ApplySeverity();
        }
    }

    private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not OptimizeGroupCard card)
        {
            return;
        }

        if (card._isLoaded)
        {
            card.ObserveCollection(e.NewValue as INotifyCollectionChanged, isSections: false);
            if (card.IsExpanded && !card.HasSections)
            {
                card.ItemsHost.ItemsSource = card.ItemsSource;
                card.UpdateColumnCount(card.CardBorder.ActualWidth);
            }
        }
    }

    private static void OnSectionsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not OptimizeGroupCard card)
        {
            return;
        }

        if (card._isLoaded)
        {
            card.ObserveCollection(e.NewValue as INotifyCollectionChanged, isSections: true);
            if (card.IsExpanded)
            {
                card.ApplyExpandedState(animate: false);
            }
        }
    }

    private INotifyCollectionChanged? _observedItems;
    private INotifyCollectionChanged? _observedSections;

    private void ObserveCollection(INotifyCollectionChanged? newValue, bool isSections)
    {
        if (isSections)
        {
            if (ReferenceEquals(_observedSections, newValue))
            {
                return;
            }

            if (_observedSections is not null)
            {
                _observedSections.CollectionChanged -= OnObservedCollectionChanged;
            }

            _observedSections = newValue;
            if (_observedSections is not null)
            {
                _observedSections.CollectionChanged += OnObservedCollectionChanged;
            }
        }
        else
        {
            if (ReferenceEquals(_observedItems, newValue))
            {
                return;
            }

            if (_observedItems is not null)
            {
                _observedItems.CollectionChanged -= OnObservedCollectionChanged;
            }

            _observedItems = newValue;
            if (_observedItems is not null)
            {
                _observedItems.CollectionChanged += OnObservedCollectionChanged;
            }
        }
    }

    private void AttachObservedCollections()
    {
        if (ItemsSource is INotifyCollectionChanged items)
        {
            ObserveCollection(items, isSections: false);
        }

        if (SectionsSource is INotifyCollectionChanged sections)
        {
            ObserveCollection(sections, isSections: true);
        }
    }

    private void DetachObservedCollections()
    {
        if (_observedItems is not null)
        {
            _observedItems.CollectionChanged -= OnObservedCollectionChanged;
            _observedItems = null;
        }

        if (_observedSections is not null)
        {
            _observedSections.CollectionChanged -= OnObservedCollectionChanged;
            _observedSections = null;
        }
    }

    private void OnObservedCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isLoaded)
        {
            ApplyExpandedState(animate: false);
        }
    }

    private static void OnHeaderTemplateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not OptimizeGroupCard card)
        {
            return;
        }

        card.ApplyHeaderTemplate();
    }

    private static void OnItemTemplateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is OptimizeGroupCard card && card._isLoaded)
        {
            card.ApplyItemTemplate();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        AttachObservedCollections();
        HeaderTemplateHost.Content = Header;
        ApplyHeaderTemplate();
        ApplyItemTemplate();
        ApplySeverity();
        UpdateIndeterminate();
        ApplyExpandedState(animate: false);
        UpdateColumnCount(CardBorder.ActualWidth);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _chevronStoryboard?.Stop();
        _fadeStoryboard?.Stop();
        DetachObservedCollections();
        _isLoaded = false;
    }

    private void ApplyHeaderTemplate()
    {
        var hasTemplate = HeaderTemplate is not null;
        HeaderTemplateHost.ContentTemplate = HeaderTemplate;
        HeaderTemplateHost.Content = Header;
        HeaderTemplateHost.Visibility = hasTemplate ? Visibility.Visible : Visibility.Collapsed;
        HeaderText.Visibility = hasTemplate ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ApplyItemTemplate()
    {
        if (ItemTemplate is not null)
        {
            ItemsHost.ItemTemplate = ItemTemplate;
            return;
        }

        var key = UseToggleItems ? "ToggleItemTemplate" : "CheckItemTemplate";
        ItemsHost.ItemTemplate = (DataTemplate)Resources[key];
    }

    private void ApplySeverity()
    {
        var isWarning = Severity == OptimizeGroupSeverity.Warning;
        WarningBar.Visibility = isWarning ? Visibility.Visible : Visibility.Collapsed;
        GroupWarningBar.Visibility = isWarning ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateIndeterminate()
    {
        IndeterminateDot.Visibility = GroupState == OptimizeGroupState.Indeterminate
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ApplyExpandedState(bool animate)
    {
        ApplySeverity();
        UpdateChevron(animate);
        var useSections = HasSections;
        var host = useSections ? (FrameworkElement)SectionsHost : ItemsHost;
        if (IsExpanded)
        {
            ApplyHostVisibility(useSections);
            if (animate)
            {
                StartFade(host, 1d, null);
            }
            else
            {
                host.Opacity = 1d;
            }
        }
        else if (animate)
        {
            StartFade(host, 0d, () =>
            {
                if (!IsExpanded)
                {
                    ResetHosts();
                }
            });
        }
        else
        {
            ResetHosts();
        }
    }

    private void ApplyHostVisibility(bool useSections)
    {
        if (useSections)
        {
            SectionsHost.ItemsSource = SectionsSource;
            SectionsHost.Visibility = Visibility.Visible;
            ItemsHost.ItemsSource = null;
            ItemsHost.Visibility = Visibility.Collapsed;
            ItemsHost.Opacity = 0d;
        }
        else
        {
            ItemsHost.ItemsSource = ItemsSource;
            ItemsHost.Visibility = Visibility.Visible;
            SectionsHost.ItemsSource = null;
            SectionsHost.Visibility = Visibility.Collapsed;
            SectionsHost.Opacity = 0d;
        }
    }

    private void ResetHosts()
    {
        ItemsHost.ItemsSource = null;
        ItemsHost.Opacity = 0d;
        ItemsHost.Visibility = Visibility.Collapsed;
        SectionsHost.ItemsSource = null;
        SectionsHost.Opacity = 0d;
        SectionsHost.Visibility = Visibility.Collapsed;
    }

    private void UpdateChevron(bool animate)
    {
        var angle = IsExpanded ? 180d : 0d;
        if (!animate)
        {
            ChevronRotation.Angle = angle;
            return;
        }

        var animation = new DoubleAnimation
        {
            To = angle,
            Duration = AnimationDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, ChevronRotation);
        Storyboard.SetTargetProperty(animation, "Angle");
        _chevronStoryboard?.Stop();
        _chevronStoryboard = new Storyboard();
        _chevronStoryboard.Children.Add(animation);
        _chevronStoryboard.Begin();
    }

    private void StartFade(FrameworkElement target, double to, Action? onCompleted)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = AnimationDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, "Opacity");
        _fadeStoryboard?.Stop();
        _fadeStoryboard = new Storyboard();
        _fadeStoryboard.Children.Add(animation);
        if (onCompleted is not null)
        {
            _fadeStoryboard.Completed += (_, _) => onCompleted();
        }

        _fadeStoryboard.Begin();
    }

    private void OnHeaderTapped(object sender, TappedRoutedEventArgs e)
    {
        if (IsInteractiveElement(e.OriginalSource as DependencyObject, HeaderArea))
        {
            return;
        }

        IsExpanded = !IsExpanded;
    }

    private void OnItemRowTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not Grid { DataContext: OptimizeItemViewModel item } row
            || item.IsCombo
            || IsInteractiveElement(e.OriginalSource as DependencyObject, row))
        {
            return;
        }

        item.IsChecked = !item.IsChecked;
    }

    private void OnItemPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Grid row)
        {
            row.Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"];
        }
    }

    private void OnItemPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Grid row)
        {
            row.Background = TransparentBrush;
        }
    }

    private void OnCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateColumnCount(e.NewSize.Width);
    }

    private void UpdateColumnCount(double cardWidth)
    {
        if (cardWidth <= 0)
        {
            return;
        }

        // 自适应列数：按卡片实际宽度折算，宽屏最多 4 列；条目不足时减少列数，让单条占满整行。
        var contentWidth = cardWidth - 23;
        var columns = contentWidth >= 1660d ? 4 : contentWidth >= 1043d ? 3 : contentWidth >= 620d ? 2 : 1;
        var itemCount = ItemsSource?.Count() ?? 0;
        if (itemCount > 0)
        {
            columns = Math.Min(columns, itemCount);
        }

        // UniformGridLayout 的拉伸补偿按 int(W / (MinItemWidth + 间距)) 截断，
        // 若该比值不足整列，补偿会把列宽撑满并固化成一列；预留一个间距的余量。
        var slotWidth = Math.Max(280d, Math.Floor(contentWidth / columns) - 7d);
        if (ItemsLayout.MaximumRowsOrColumns == columns
            && Math.Abs(ItemsLayout.MinItemWidth - slotWidth) < 1d)
        {
            return;
        }

        ItemsLayout.MaximumRowsOrColumns = columns;
        ItemsLayout.MinItemWidth = slotWidth;
    }

    private static bool IsInteractiveElement(DependencyObject? source, DependencyObject boundary)
    {
        while (source is not null && !ReferenceEquals(source, boundary))
        {
            if (source is CheckBox or ComboBox or ToggleSwitch or ButtonBase)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }
}
