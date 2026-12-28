using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Lucide.Avalonia;

namespace FocusTodo.Desktop.Views;

public partial class MainView : UserControl
{
    private MainViewModel vm => (MainViewModel)DataContext!;
    private DrawerStateMachine drawer = null!;
    private readonly HashSet<Task> pending = [];
    private bool sidebarCollapsed;
    private bool syncingSearch;
    private bool syncingQuickAdd;
    private (string Theme, bool IncludeArchived) appearance;
    internal Task DrainAsync() => Task.WhenAll(pending);

    public bool IsDrawerMode => drawer != null && drawer.State != DrawerState.WideWindow;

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

    public void Report(Exception e) => Notify(e.Message);

    internal void Notify(string text, bool withUndo = false)
    {
        ToastText.Text = text;
        Undo.IsVisible = withUndo && vm.UndoLabel != null;
        ToastBar.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    public MainView() => InitializeComponent();

    public MainView(MainViewModel model, DrawerStateMachine machine) : this()
    {
        DataContext = model;
        drawer = machine;
        sidebarCollapsed = vm.Settings.SidebarCollapsed;
        appearance = (vm.Settings.Theme, vm.Settings.IncludeArchived);
        vm.PropertyChanged += OnViewModelPropertyChanged;

        SetupChrome();
        SetupToolbar();
        SetupQuickAdd();
        SetupCardDrag();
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
        if (e.PropertyName == nameof(vm.UndoLabel)) return;
        if (e.PropertyName == nameof(vm.UndoRevision))
        {
            if (vm.UndoLabel is { } label) Notify(label, withUndo: true);
            else if (Undo.IsVisible)
            {
                Undo.IsVisible = false;
                ToastBar.IsVisible = false;
            }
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
        if (e.PropertyName == nameof(vm.Settings))
        {
            var next = (vm.Settings.Theme, vm.Settings.IncludeArchived);
            if (next == appearance) return;
            appearance = next;
        }
        Render();
    }

    internal void Detach()
    {
        if (DataContext is MainViewModel model) model.PropertyChanged -= OnViewModelPropertyChanged;
        if (drawer != null) drawer.Changed -= OnDrawerStateChanged;
        DetachCardDragWindow();
        ClearCardDrag();
    }

    private void SetupChrome()
    {
        TitleBarRoot.PointerPressed += (_, e) =>
        {
            if (IsDrawerMode) return;
            if (!e.GetCurrentPoint(TitleBarRoot).Properties.IsLeftButtonPressed) return;
            if ((e.Source as Visual)?.FindAncestorOfType<Button>(true) != null) return;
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
        CollapsedThemeButton.Click += async (_, _) => await Run(ToggleThemeAsync);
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
        MaximizeIcon.Kind = maximized ? LucideIconKind.Copy : LucideIconKind.Square;
        ToolTip.SetTip(MaximizeButton, maximized ? "还原" : "最大化");
    }

    private void SetupQuickAdd()
    {
        SyncQuickAddInput();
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
            if (await vm.SubmitQuickAddAsync())
                Notify("已添加待办");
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

    private void Render()
    {
        Application.Current!.RequestedThemeVariant = vm.Settings.Theme == "light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var themeKind = vm.Settings.Theme == "light" ? LucideIconKind.Moon : LucideIconKind.Sun;
        var themeTip = vm.Settings.Theme == "light" ? "切换到深色主题" : "切换到浅色主题";
        foreach (var btn in new[] { ThemeButton, DrawerThemeButton, CollapsedThemeButton })
        {
            btn.Content = Icons.Create(themeKind, 17);
            ToolTip.SetTip(btn, themeTip);
        }

        RenderLayoutMode();
        RenderToolbar();
        RenderOrcaStatus();
        SyncQuickAddInput();

        ClearCardDrag();
        Cards.Children.Clear();
        if (vm.ArchivedOnly)
        {
            foreach (var item in vm.Open.Concat(vm.Completed)) Cards.Children.Add(Card(item));
            if (Cards.Children.Count == 0) RenderEmptyState();
        }
        else
        {
            foreach (var item in vm.Open) Cards.Children.Add(Card(item));
            RenderCompleted();
        }
    }

    private void RenderLayoutMode()
    {
        bool drawerMode = IsDrawerMode;
        DesktopTitleBar.IsVisible = !drawerMode;
        DrawerTitleBar.IsVisible = drawerMode;
        TitleBarRoot.BorderThickness = drawerMode ? new Thickness(0) : new Thickness(0, 0, 0, 1);

        SidebarBorder.IsVisible = !drawerMode && !sidebarCollapsed;
        CollapsedThemeButton.IsVisible = !drawerMode && sidebarCollapsed;
        CollapsedSettingsButton.IsVisible = !drawerMode && sidebarCollapsed;
        BrandArea.Width = sidebarCollapsed ? double.NaN : 230;
        ToolTip.SetTip(SidebarToggle, sidebarCollapsed ? "展开侧栏" : "收起侧栏");

        DesktopHeader.IsVisible = !drawerMode;
        DrawerHeader.IsVisible = drawerMode;
        if (!drawerMode) DrawerSearchBorder.IsVisible = false;

        double pad = drawerMode ? 14 : 28;
        FilterBannerArea.Margin = new Thickness(pad, 0, pad, 10);
        QuickAddBorder.Margin = new Thickness(pad, 0, pad, drawerMode ? 9 : 13);
        QuickAddBorder.Height = drawerMode ? 38 : 42;
        QuickAddBorder.Padding = drawerMode ? new Thickness(11, 0) : new Thickness(14, 0);
        Cards.Margin = new Thickness(pad, 0, pad, ToastBar.IsVisible ? 64 : 20);
        Cards.Spacing = drawerMode ? 7 : 9;
    }

    private void RenderOrcaStatus()
    {
        OrcaDot.Fill = Paint(vm.OrcaOnline ? "GreenInk" : "InkMuted");
        OrcaStatusLabel.Text = vm.OrcaStatusText;
    }

    private static IBrush Paint(string key) =>
        (IBrush)Application.Current!.FindResource(Application.Current!.ActualThemeVariant, key)!;

    private static TextBlock Label(string text, string color = "InkPrimary", double size = 13) =>
        new() { Text = text, FontSize = size, Foreground = Paint(color), VerticalAlignment = VerticalAlignment.Center };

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

    private static Button IconActionButton(LucideIconKind kind, Action action, double iconSize = 16,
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
