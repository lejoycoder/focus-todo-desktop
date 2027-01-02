using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FocusTodo.Desktop.Views;

public partial class MainView : UserControl
{
    private MainViewModel vm => (MainViewModel)DataContext!;
    private DrawerStateMachine drawer = null!;
    private readonly HashSet<Task> pending = [];
    private readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private ToastDismissController? toastDismiss;
    private bool sidebarCollapsed;
    private bool syncingSearch;
    private bool syncingQuickAdd;
    private (string Theme, bool IncludeArchived, bool GroupByCategory) appearance;
    public Task DrainAsync() => Task.WhenAll(pending);

    public bool IsDrawerMode => drawer != null && drawer.State != DrawerState.WideWindow;
    internal bool IsToastTimerRunning => toastTimer.IsEnabled;

    internal async Task Run(Func<Task> operation)
    {
        if (vm.Shutdown.IsCancellationRequested) return;
        async Task ExecuteAsync()
        {
            try { await operation(); }
            catch (OperationCanceledException) when (vm.Shutdown.IsCancellationRequested) { }
            catch (Exception e) { Report(e); }
        }
        var task = ExecuteAsync();
        pending.Add(task);
        try { await task; }
        finally { pending.Remove(task); }
    }

    public void Report(Exception e) =>
        Notify(string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message, ToastKind.Error);

    internal void Notify(string text, ToastKind kind = ToastKind.Normal)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            DismissToast();
            return;
        }

        bool showUndo = kind == ToastKind.Undo && vm.UndoLabel != null;
        var effectiveKind = kind == ToastKind.Undo && !showUndo ? ToastKind.Normal : kind;
        bool isError = effectiveKind == ToastKind.Error;

        ToastText.Text = text;
        Undo.IsVisible = showUndo;
        ToastIcon.Kind = isError ? AppIconKind.CircleAlert : AppIconKind.CircleCheck;
        ToastBar.Classes.Set("error", isError);
        ToastBar.IsVisible = true;
        SyncToastCardsMargin();

        toastDismiss?.Show(effectiveKind);
        if (toastDismiss is { IsHovered: false })
            StartToastTimer();
        else
            toastTimer.Stop();
    }

    public void StepToastDismiss()
    {
        if (toastDismiss == null) return;
        toastDismiss.Tick();
        if (!toastDismiss.IsActive || toastDismiss.IsHovered)
            toastTimer.Stop();
    }

    private void SetupToast(TimeProvider clock)
    {
        toastDismiss = new ToastDismissController(clock, OnToastAutoDismiss);
        toastTimer.Tick += (_, _) => StepToastDismiss();
        ToastBar.PointerEntered += (_, _) => OnToastPointerEntered();
        ToastBar.PointerExited += (_, _) => OnToastPointerExited();
        ToastBar.PointerPressed += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<Button>(true) == null)
                DismissToast();
        };
    }

    private void StartToastTimer()
    {
        if (this.IsAttachedToVisualTree() && !toastTimer.IsEnabled)
            toastTimer.Start();
    }

    private void OnToastPointerEntered()
    {
        if (toastDismiss == null || !toastDismiss.IsActive) return;
        toastDismiss.OnPointerEntered();
        toastTimer.Stop();
    }

    private void OnToastPointerExited()
    {
        if (toastDismiss == null || !toastDismiss.IsActive) return;
        toastDismiss.OnPointerExited();
        if (toastDismiss.Remaining <= TimeSpan.Zero)
            StepToastDismiss();
        else
            StartToastTimer();
    }

    private void PauseToastForDetach()
    {
        toastTimer.Stop();
        if (toastDismiss is { IsActive: true, IsHovered: true })
            toastDismiss.OnPointerExited();
    }

    private void ResumeToastAfterAttach()
    {
        if (toastDismiss is not { IsActive: true, IsHovered: false }) return;
        if (toastDismiss.Remaining <= TimeSpan.Zero)
            StepToastDismiss();
        else
            StartToastTimer();
    }

    private void DismissToast()
    {
        toastTimer.Stop();
        toastDismiss?.Dismiss();
        HideToastVisuals();
    }

    private void OnToastAutoDismiss()
    {
        toastTimer.Stop();
        HideToastVisuals();
    }

    private void HideToastVisuals()
    {
        Undo.IsVisible = false;
        ToastBar.IsVisible = false;
        ToastBar.Classes.Set("error", false);
        ToastIcon.Kind = AppIconKind.CircleCheck;
        SyncToastCardsMargin();
    }

    private void SyncToastCardsMargin()
    {
        double pad = IsDrawerMode ? 14 : 28;
        UpdateToastBar.IsVisible = updatePending && !ToastBar.IsVisible;
        Cards.Margin = new Thickness(pad, 2, pad, ToastBar.IsVisible ? 64 :
            UpdateToastBar.IsVisible ? (IsDrawerMode ? 118 : 80) : 24);
    }

    public MainView()
    {
        InitializeComponent();
        TextClipboard = new WindowClipboard(this);
    }

    public MainView(MainViewModel model, DrawerStateMachine machine, TimeProvider? clock = null) : this()
    {
        DataContext = model;
        drawer = machine;
        sidebarCollapsed = vm.Settings.SidebarCollapsed;
        appearance = (vm.Settings.Theme, vm.Settings.IncludeArchived, vm.Settings.GroupByCategory);
        vm.PropertyChanged += OnViewModelPropertyChanged;

        SetupChrome();
        var effectiveClock = clock ?? model.Clock ?? TimeProvider.System;
        SetupToast(effectiveClock);
        SetupToolbar();
        SetupQuickAdd();
        SetupCardDrag();
        SetupSliceEffects();
        SetupEnterEffects(effectiveClock);
        SetupModalEvents();

        AddHandler(KeyDownEvent, HandleKey, RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, e) => Interaction(e.Source is TextBox), RoutingStrategies.Bubble, true);
        AddHandler(LostFocusEvent, (_, _) => Interaction(false), RoutingStrategies.Bubble, true);

        Render();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(vm.QuickAddDraft))
        {
            SyncQuickAddInput();
            return;
        }
        if (e.PropertyName is nameof(vm.QuickAddBot) or nameof(vm.QuickAddBotRef))
        {
            RenderQuickAddBotButton();
            return;
        }
        if (e.PropertyName == nameof(vm.UndoLabel)) return;
        if (e.PropertyName == nameof(vm.UndoRevision))
        {
            if (vm.UndoLabel is { } label) Notify(label, ToastKind.Undo);
            else if (toastDismiss is { IsActive: true, Kind: ToastKind.Undo })
                DismissToast();
            return;
        }
        if (e.PropertyName == nameof(vm.NeedsCount))
        {
            RenderNavigationCounts();
            return;
        }
        if (e.PropertyName == nameof(vm.OrcaOnline))
        {
            RenderOrcaStatus();
            return;
        }
        if (e.PropertyName is nameof(vm.Query) or nameof(vm.ActiveSmartView) or nameof(vm.ArchivedOnly))
        {
            CancelAllSliceEffects();
            CancelAllEnterEffects();
        }
        if (e.PropertyName == nameof(vm.IsGroupCollapsed))
        {
            CancelAllSliceEffects();
            if (!expandingGroupForInteractiveAdd)
                CancelAllEnterEffects();
        }
        if (e.PropertyName == nameof(vm.Settings))
        {
            if (!vm.Settings.CompleteSliceAnimationEnabled)
                CancelAllSliceEffects();
            var next = (vm.Settings.Theme, vm.Settings.IncludeArchived, vm.Settings.GroupByCategory);
            if (next == appearance) return;
            if (next.Theme != appearance.Theme || next.GroupByCategory != appearance.GroupByCategory)
            {
                CancelAllSliceEffects();
                CancelAllEnterEffects();
            }
            appearance = next;
        }
        Render();
    }

    internal void Detach()
    {
        if (DataContext is MainViewModel model) model.PropertyChanged -= OnViewModelPropertyChanged;
        if (drawer != null) drawer.Changed -= OnDrawerStateChanged;
        DismissToast();
        DetachCardDragWindow();
        ClearCardDrag();
        DisposeSliceEffects();
        DisposeEnterEffects();
    }

    private void SetupChrome()
    {
        TitleBarRoot.PointerPressed += (_, e) =>
        {
            if (IsDrawerMode) return;
            if (!e.GetCurrentPoint(TitleBarRoot).Properties.IsLeftButtonPressed) return;
            if (e.Source is Visual v &&
                (v.FindAncestorOfType<Button>(true) != null ||
                 v.FindAncestorOfType<TextBox>(true) != null ||
                 v == DesktopSearchBorder ||
                 v.GetVisualAncestors().Contains(DesktopSearchBorder))) return;
            if (TopLevel.GetTopLevel(this) is not Window win) return;
            if (e.ClickCount == 2) ToggleMaximize(win);
            else win.BeginMoveDrag(e);
        };
        MinimizeButton.Click += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window win) win.WindowState = WindowState.Minimized;
        };
        MaximizeButton.Click += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window win) ToggleMaximize(win);
        };
        CloseButton.Click += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window win) win.Close();
        };
        SidebarToggle.Click += async (_, _) =>
        {
            sidebarCollapsed = !sidebarCollapsed;
            RenderLayoutMode();
            await Run(() => vm.SaveSettingsAsync(vm.Settings with { SidebarCollapsed = sidebarCollapsed }));
        };
        DrawerHideButton.Click += (_, _) => drawer.HideToTray();
        ThemeButton.Click += async (_, _) => await Run(ToggleThemeAsync);
        DrawerThemeButton.Click += async (_, _) => await Run(ToggleThemeAsync);
        SettingsButton.Click += (_, _) => ShowSettings();
        DrawerSettingsButton.Click += (_, _) => ShowSettings();
        CollapsedSettingsButton.Click += (_, _) => ShowSettings();
    }

    private static void ToggleMaximize(Window win) =>
        win.WindowState = win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    public void UpdateWindowChrome(WindowState state, Thickness offScreenMargin)
    {
        bool maximized = state == WindowState.Maximized && !IsDrawerMode;
        ChromeRoot.Margin = maximized ? offScreenMargin : default;
        MaximizeIcon.Kind = maximized ? AppIconKind.Copy : AppIconKind.Square;
        ToolTip.SetTip(MaximizeButton, maximized ? "还原" : "最大化");
    }

    private void SetupQuickAdd()
    {
        SyncQuickAddInput();
        QuickAddBotButton.Flyout = BuildQuickAddBotMenu();
        QuickAddInput.TextChanged += (_, _) =>
        {
            if (syncingQuickAdd) return;
            vm.QuickAddDraft = QuickAddInput.Text ?? "";
        };
        QuickAddInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                await CommitQuickAddAsync();
            }
        };
        QuickAddSubmit.Click += async (_, _) => await CommitQuickAddAsync();
    }

    private void SyncQuickAddInput()
    {
        if (QuickAddInput.Text == vm.QuickAddDraft) return;
        syncingQuickAdd = true;
        QuickAddInput.Text = vm.QuickAddDraft;
        syncingQuickAdd = false;
    }

    private async Task CommitQuickAddAsync()
    {
        if (string.IsNullOrWhiteSpace(QuickAddInput.Text))
        {
            QuickAddInput.Focus();
            return;
        }
        await Run(async () =>
        {
            if (await vm.SubmitQuickAddItemAsync() is { } createdId)
            {
                Notify("已添加待办");
                OnInteractiveTodoAdded(createdId);
            }
        });
    }

    public void FocusQuickAdd()
    {
        if (editor != null && Overlay.IsVisible)
        {
            editor.Focus();
            return;
        }
        if (Overlay.IsVisible) CloseDialog();
        QuickAddInput.Focus();
        QuickAddInput.CaretIndex = QuickAddInput.Text?.Length ?? 0;
    }

    public Task ToggleThemeAsync() =>
        vm.SaveSettingsAsync(vm.Settings with { Theme = vm.Settings.Theme == "dark" ? "light" : "dark" });

    private void AddHairlineRow(Control row, bool needsDivider)
    {
        if (needsDivider)
        {
            Cards.Children.Add(new Border
            {
                Height = 1,
                Background = Paint("BorderHairline"),
                Margin = IsDrawerMode ? new Thickness(30, 0, 6, 0) : new Thickness(38, 0, 10, 0)
            });
        }
        Cards.Children.Add(row);
    }

    private void Render()
    {
        Application.Current!.RequestedThemeVariant = vm.Settings.Theme == "light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var themeKind = vm.Settings.Theme == "light" ? AppIconKind.Moon : AppIconKind.Sun;
        var themeTip = vm.Settings.Theme == "light" ? "切换到深色主题" : "切换到浅色主题";
        ThemeButton.Content = Icons.Create(themeKind, 15);
        ToolTip.SetTip(ThemeButton, themeTip);
        DrawerThemeButton.Content = Icons.Create(themeKind, 14.5);
        ToolTip.SetTip(DrawerThemeButton, themeTip);

        RefreshActiveBotsCache();
        RenderLayoutMode();
        RenderToolbar();
        RenderOrcaStatus();
        RenderQuickAddBotButton();
        SyncQuickAddInput();

        ClearCardDrag();
        Cards.Children.Clear();
        if (vm.ArchivedOnly)
        {
            BeginEnterRenderPass(null);
            var archivedItems = vm.Open.Concat(vm.Completed).ToList();
            for (int i = 0; i < archivedItems.Count; i++)
                AddHairlineRow(Card(archivedItems[i]), i > 0);
            if (archivedItems.Count == 0) RenderEmptyState();
        }
        else if (vm.ActiveSmartView == SmartView.TodayDone)
        {
            BeginEnterRenderPass(null);
            var todayItems = vm.VisibleCompleted.ToList();
            for (int i = 0; i < todayItems.Count; i++)
                AddHairlineRow(Card(todayItems[i]), i > 0);
            if (todayItems.Count == 0) RenderEmptyState();
        }
        else
        {
            var openItems = vm.Open.ToList();
            RenderOpenWithActiveSliceSpacers(openItems);
            RenderCompleted(openItems.Count);
        }
    }

    private void RenderLayoutMode()
    {
        bool drawerMode = IsDrawerMode;
        DesktopTitleBar.IsVisible = !drawerMode;
        DrawerTitleBar.IsVisible = drawerMode;
        DrawerSubbar.IsVisible = drawerMode;
        TitleBarRoot.BorderThickness = new Thickness(0, 0, 0, 1);

        SidebarBorder.IsVisible = !drawerMode && !sidebarCollapsed;
        CollapsedSettingsButton.IsVisible = !drawerMode && sidebarCollapsed;
        SidebarToggleIcon.Kind = sidebarCollapsed ? AppIconKind.PanelLeftOpen : AppIconKind.PanelLeftClose;
        ToolTip.SetTip(SidebarToggle, sidebarCollapsed ? "展开侧栏" : "收起侧栏");

        DesktopHeader.IsVisible = !drawerMode;
        if (!drawerMode) DrawerSearchBorder.IsVisible = false;

        double pad = drawerMode ? 14 : 28;
        DesktopHeader.Margin = new Thickness(pad, 20, pad, 12);
        FilterBannerArea.Margin = new Thickness(pad, drawerMode ? 8 : 0, pad, 8);
        QuickAddBorder.Margin = new Thickness(pad, drawerMode ? 8 : 0, pad, 6);
        QuickAddBorder.Padding = drawerMode ? new Thickness(2, 5, 2, 7) : new Thickness(4, 6, 2, 8);
        SyncToastCardsMargin();
    }

    private void RenderOrcaStatus()
    {
        OrcaDot.Fill = Paint(vm.OrcaOnline ? "GreenInk" : "InkMuted");
        OrcaDotHalo.Background = vm.OrcaOnline ? Paint("GreenGlow") : Brushes.Transparent;
        OrcaStatusLabel.Text = vm.OrcaStatusText;
    }

    private static IBrush Paint(string key) =>
        (IBrush)Application.Current!.FindResource(Application.Current!.ActualThemeVariant, key)!;

    private static T BindResource<T>(T target, AvaloniaProperty property, string key)
        where T : StyledElement
    {
        target.Bind(property, target.GetResourceObservable(key));
        return target;
    }

    private static TextBlock Label(string text, string color = "InkPrimary", double size = 13) =>
        BindResource(
            new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center },
            TextBlock.ForegroundProperty,
            color);

    private static StackPanel Row(double spacing = 6) => new() { Orientation = Orientation.Horizontal, Spacing = spacing };

    private static Button ActionButton(string text, Action action, string? style = null, string? tip = null)
    {
        var button = new Button { Content = text };
        if (style != null)
            foreach (var cls in style.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                button.Classes.Add(cls);
        if (tip != null) ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    private static Button IconActionButton(AppIconKind kind, Action action, double iconSize = 15,
        string style = "icon", string? tip = null, IBrush? foreground = null)
    {
        var button = new Button { Content = Icons.Create(kind, iconSize, foreground) };
        button.Classes.Add(style);
        if (tip != null) ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    private static Grid Between(Control left, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto") };
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }
}
