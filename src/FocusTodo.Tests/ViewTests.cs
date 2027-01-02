using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Diagnostics;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Logging;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FocusTodo.Desktop;
using FocusTodo.Desktop.Views;

[assembly: AvaloniaTestApplication(typeof(FocusTodo.Tests.ViewTests))]

namespace FocusTodo.Tests;

public class ViewTests : IDisposable
{
    private readonly StorePaths paths = new(Directory.CreateTempSubdirectory("focus-headless-").FullName);
    public void Dispose() => Directory.Delete(paths.Directory, true);
    public static AppBuilder BuildAvaloniaApp() => Program.Headless();

    sealed class Startup : FocusTodo.Desktop.Platform.IStartup
    {
        public bool Enabled { get; set; }
    }

    [AvaloniaFact]
    public async Task SettingsDialogSavesPreferencesAndTogglesIsolatedStartup()
    {
        var offline = LaunchOptions.Parse(["--data-dir", paths.Directory, "--disable-orca"]);
        Assert.True(offline.DisableOrca);
        var vm = new MainViewModel(paths, TimeProvider.System);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var startup = new Startup();
        var view = new MainView(vm, drawer) { Startup = startup };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            view.ShowSettings();
            window.UpdateLayout();
            T Named<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(x => x.Name == name);
            Named<ComboBox>("DefaultModeChoice").SelectedIndex = 1;
            Named<ComboBox>("CloseBehaviorChoice").SelectedIndex = 1;
            Named<ComboBox>("ThemeChoice").SelectedIndex = 1;
            Named<NumericUpDown>("CollapseDelay").Value = 500;
            Named<NumericUpDown>("ArchiveDays").Value = 17;
            Named<ToggleSwitch>("Login").IsChecked = true;
            Named<ToggleSwitch>("AutoTick").IsChecked = true;
            Named<ToggleSwitch>("Reminders").IsChecked = false;
            Named<ToggleSwitch>("GlobalHotkeys").IsChecked = false;
            window.UpdateLayout();
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            view.FindControl<Border>("Overlay")!.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.IsVisibleProperty && Equals(e.NewValue, false)) closed.TrySetResult();
            };
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存")));
            if (view.FindControl<Border>("Overlay")!.IsVisible)
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.True(startup.Enabled);
            var saved = await new DesktopSettingsStore(paths).ReadAsync();
            Assert.Equal("drawer", saved.DefaultWindowMode);
            Assert.False(saved.CloseToTray);
            Assert.Equal(500, saved.DrawerCollapseDelayMs);
            Assert.False(saved.GlobalHotkeysEnabled);
            Assert.True(saved.StartAtLogin && saved.AutoTickOnItemDone);
            Assert.False(saved.DueReminders);
            Assert.Equal(17, saved.ArchiveAfterDays);
            Assert.Equal("light", saved.Theme);
        }
        finally { window.Close(); }
    }

    sealed class DialogRunner : FocusTodo.Orca.IProcessRunner
    {
        public TaskCompletionSource ReleaseList { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Calls { get; } = [];
        public async Task<string> RunAsync(System.Diagnostics.ProcessStartInfo info, CancellationToken token)
        {
            Calls.Add(string.Join(" ", info.ArgumentList));
            if (info.ArgumentList[1] == "list")
            {
                await ReleaseList.Task.WaitAsync(token);
                return """{"ok":true,"result":{"bots":[{"name":"Sam","id":"s"}]}}""";
            }
            return """{"ok":true,"result":{"messageId":"sent","chatId":"chat:2"}}""";
        }
    }

    [AvaloniaTheory]
    [InlineData(false, "chat:1", "chat:1")]
    [InlineData(true, "new", "chat:2")]
    public async Task EnterInSendNoteHonorsResumeChoiceWhileBotsLoad(bool uncheck, string target, string opened)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        var runner = new DialogRunner();
        vm.Connect(new(runner), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("a", "review") { BotChat = new("Sam", 1) { ChatId = "chat:1" } });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Send"));
            window.UpdateLayout();
            var bot = view.GetVisualDescendants().OfType<ComboBox>().Single();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bot.PropertyChanged += (_, e) => { if (e.Property == Control.IsEnabledProperty && bot.IsEnabled) ready.TrySetResult(); };
            Assert.False(bot.IsEnabled);
            var resume = view.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "ContinueChat");
            Assert.True(resume.IsChecked);
            if (uncheck) Click(window, resume);
            Assert.Equal(!uncheck, resume.IsChecked);
            runner.ReleaseList.SetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal(!uncheck, resume.IsChecked);
            var note = view.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "SendNote");
            note.Focus();
            note.Text = "extra";
            var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Store.Todos[0].BotChat?.MessageId == "sent") sent.TrySetResult(); };
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await sent.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var send = Assert.Single(runner.Calls, call => call.StartsWith("orchestration send "));
            Assert.Contains($"--chat {target} --type handoff --subject review --body-file", send);
            Assert.Equal($"bot chats open {opened} --bot Sam --focus --json", runner.Calls.Last());
        }
        finally { window.Close(); }
    }

    private class BindingErrors : ILogSink
    {
        public List<string> Errors { get; } = [];
        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning && area == LogArea.Binding;
        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) => Errors.Add(messageTemplate);
        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] values) =>
            Errors.Add(messageTemplate + string.Join(" ", values));
    }

    private static void Click(Window window, Control control)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task DesktopAndDrawerRenderBoundCountAndThemeSwitchWithoutBindingErrors()
    {
        var errors = new BindingErrors();
        var original = Logger.Sink;
        Logger.Sink = errors;
        var window = new Window { Width = 1140, Height = 740 };
        try
        {
            var vm = new MainViewModel(paths, TimeProvider.System);
            await vm.ImportAsync("""
                {"format":"focus-todo","todos":[{"id":"a","text":"验收","botItem":{"botName":"Sam","itemNumber":8,"status":"needs_you"}}]}
                """);
            using var drawer = new DrawerStateMachine(TimeProvider.System);
            drawer.ShowDesktop();
            var view = new MainView(vm, drawer);
            window.Content = view;
            window.Show();
            using var dark = Capture.Snapshot(view);
            Assert.NotNull(dark);
            Assert.Equal(ThemeVariant.Dark, view.ActualThemeVariant);
            Assert.Equal("1", view.FindControl<TextBlock>("NeedsNumber")!.Text);
            Click(window, view.FindControl<Button>("ThemeButton")!);
            using var light = Capture.Snapshot(view);
            Assert.NotNull(light);
            Assert.Equal(ThemeVariant.Light, view.ActualThemeVariant);

            drawer.ShowDrawer();
            window.Width = 420;
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("DrawerThemeButton")!);
            using var drawerDark = Capture.Snapshot(view);
            Assert.NotNull(drawerDark);
            Assert.Equal(ThemeVariant.Dark, view.ActualThemeVariant);

            Assert.Empty(errors.Errors);
            await vm.SaveSettingsAsync(vm.Settings);
        }
        finally { window.Close(); Logger.Sink = original; }
    }

    [AvaloniaFact]
    public async Task QuickAddSupportsEscapeAndControlEnterThenRendersChecklistWithoutPrivateFields()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("AddButton")!);
            window.UpdateLayout();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Empty(vm.Open);
            Assert.False(view.FindControl<Border>("Overlay")!.IsVisible);
            view.QuickAdd();
            window.UpdateLayout();
            var input = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
            input.Focus();
            input.Text = "验收清单\n- [x] 复核\n- [ ] 发版";
            var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Open.Any()) saved.TrySetResult(); };
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await saved.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var todo = Assert.Single(vm.Open);
            await vm.UpdateAsync(todo, todo with { Project = "private-project" });
            using var frame = Capture.Snapshot(view);
            var labels = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("验收清单", labels);
            Assert.Contains("子任务 1 / 2", labels);
            Assert.DoesNotContain(labels, s => s?.Contains("private-project") == true || s?.Contains("TODO-") == true || s?.Contains("%") == true);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task NeedsYouTooltipContainsFullSummaryWithoutTitleOrDetail()
    {
        var summary = new string('待', 118) + "确认";
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("a", "评审")
        {
            BotItem = new("Lee", 7) { Status = "needs_you", Summary = summary }
        });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");
        shell.Main.UpdateLayout();
        var line = shell.View.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == summary);
        var status = line.FindAncestorOfType<Button>()!;
        ToolTip.SetIsOpen(status, true);
        try
        {
            var tip = Assert.IsAssignableFrom<Control>(ToolTip.GetTip(status));
            var texts = tip.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains(texts, t => t?.Contains(summary) == true);
            Assert.Contains(texts, t => t?.Contains("Lee · Item #7") == true);
        }
        finally
        {
            ToolTip.SetIsOpen(status, false);
        }
    }

    [AvaloniaFact]
    public async Task CardCleanlyTruncatesLongTextWithoutFadeMaskAndOpensConfirmationToContinueLinkedChat()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("1", "标题行\n正文第一行\n第二行\n第三行\n第四行\n第五行\n第六行")
        {
            Bot = new("Sam"),
            BotItem = new("Sam", 42) { Status = "needs_you", ChatId = "chat", Title = "完整标题", Summary = "确认版本" },
            BotChat = new("Sam", 1) { ChatId = "chat", Title = "重复回链" }
        });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            using var frame = Capture.Snapshot(view);
            T Named<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(x => x.Name == name);
            Assert.Null(Named<Border>("Preview").OpacityMask);
            Assert.True(Named<Button>("ExpandText").IsVisible);
            var cardLabels = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("需我决策", cardLabels);
            Assert.Contains("确认版本", cardLabels);
            Assert.Contains("正文第一行", cardLabels);
            Assert.DoesNotContain("第六行", cardLabels);
            Assert.DoesNotContain("重复回链", cardLabels);
            Assert.DoesNotContain("完整标题", cardLabels);
            var statusBtn = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == "确认版本").FindAncestorOfType<Button>()!;
            ToolTip.SetIsOpen(statusBtn, true);
            try
            {
                var tipTexts = Assert.IsAssignableFrom<Control>(ToolTip.GetTip(statusBtn))
                    .GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                Assert.Contains(tipTexts, t => t?.Contains("Sam · Item #42") == true);
            }
            finally
            {
                ToolTip.SetIsOpen(statusBtn, false);
            }

            Click(window, Named<Button>("ExpandText"));
            window.UpdateLayout();
            Assert.Null(Named<Border>("Preview").OpacityMask);
            var expandedLabels = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("第六行", expandedLabels);
            Click(window, Named<Button>("Send"));
            window.UpdateLayout();
            Assert.True(Named<CheckBox>("ContinueChat").IsChecked);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ShortRightPressSharesRowMenuButEightDipExcursionSuppressesIt(bool done, bool archived)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        var todo = new Todo("one", "核对发布清单\n- [x] 核对版本\n- [ ] 确认安装目录", 1)
        {
            Done = done, ArchivedAt = archived ? 123 : null
        };
        await vm.AddAsync(todo);
        vm.ShowCompleted = true;
        if (archived) vm.SelectSmartView(SmartView.Archived);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var clipboard = new MemoryClipboard();
        var view = new MainView(vm, drawer) { TextClipboard = clipboard };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var row = view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo);
            var more = row.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var at = row.TranslatePoint(new Point(135, 20), window)!.Value;
            window.MouseDown(at, MouseButton.Right);
            window.MouseMove(at + new Point(8, 0), RawInputModifiers.RightMouseButton);
            window.MouseUp(at, MouseButton.Right);
            Assert.False(menu.IsOpen);
            Assert.Equal(done, Assert.Single(vm.Store.Todos).Done);

            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at + new Point(7, 0), MouseButton.Right);
            var presenter = AssertOpenMenuFlyoutPresenter(window, menu);
            var items = presenter.GetVisualDescendants().OfType<MenuItem>().ToArray();
            Assert.Equal("复制", items[0].Header);
            Assert.Equal("编辑", items[1].Header);
            Click(window, items[0]);
            Assert.Equal(todo.Text, clipboard.Text);
            clipboard.Text = null;
            DoubleClickAt(window, at);
            Assert.Equal(todo.Text, clipboard.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CardMoreMenuExcludesMoveUpDownAndIncludesCoreActions()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("1", "检查菜单") { BotItem = new("Desk", 9) { Status = "in_progress" } });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var headers = menu.Items.OfType<MenuItem>().Select(m => m.Header as string ?? "").ToList();
            Assert.Contains("编辑", headers);
            Assert.Contains("换绑 Item", headers);
            Assert.Contains("解绑 Item", headers);
            Assert.Contains("移至分类", headers);
            Assert.Contains("归档", headers);
            Assert.Contains("删除", headers);
            Assert.DoesNotContain(headers, h => h.Contains("Move up", StringComparison.OrdinalIgnoreCase)
                || h.Contains("Move down", StringComparison.OrdinalIgnoreCase)
                || h.Contains("上移") || h.Contains("下移"));
            menu.Hide();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DefaultStartupUsesDesktopModeAndModeSwitchPreservesQuickAddDraft()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.LoadAsync();
        await vm.AddAsync(new Todo("need", "需确认") { BotItem = new("Desk", 1) { Status = "needs_you" } });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start();
        Assert.Equal(DrawerState.WideWindow, drawer.State);
        Assert.True(shell.Main.IsVisible);
        Assert.True(shell.Main.ShowInTaskbar);
        Assert.False(shell.Main.Topmost);
        Assert.False(shell.Edge.IsVisible);

        shell.Main.UpdateLayout();
        var quick = shell.View.FindControl<TextBox>("QuickAddInput")!;
        quick.Focus();
        quick.Text = "切换形态不丢草稿";

        Click(shell.Main, shell.View.FindControl<Button>("NavNeeds")!);
        Assert.Equal("切换形态不丢草稿", quick.Text);
        Click(shell.Main, shell.View.FindControl<Button>("SwitchToDrawerButton")!);
        Assert.Equal(DrawerState.Expanded, drawer.State);
        Assert.True(shell.Main.Topmost);
        Assert.False(shell.Main.ShowInTaskbar);
        Assert.Equal("切换形态不丢草稿", quick.Text);

        Click(shell.Main, shell.View.FindControl<Button>("Wide")!);
        Assert.Equal(DrawerState.WideWindow, drawer.State);
        Assert.Equal("切换形态不丢草稿", quick.Text);

        quick.Focus();
        var added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, _) => { if (vm.Store.Todos.Any(t => t.Text == "切换形态不丢草稿")) added.TrySetResult(); };
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await added.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Equal("", quick.Text);

        drawer.HideToTray();
        Assert.False(shell.Main.IsVisible);
        Assert.False(shell.Edge.IsVisible);
    }

    [AvaloniaFact]
    public async Task ToolbarNavigatesSmartViewsAndDrawerControls()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("a", "决策") { BotItem = new("Lee", 1) { Status = "needs_you" } });
        await vm.CreateListAsync("产品");
        await vm.AddAsync("产品任务");
        await vm.ToggleDoneAsync(vm.Open.Single());
        vm.SelectSmartView(SmartView.All);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            void Press(string name)
            {
                window.UpdateLayout();
                Click(window, view.GetVisualDescendants().OfType<Button>().Single(x => x.Name == name));
            }
            Press("NavNeeds");
            Assert.Equal("决策", Assert.Single(vm.Open).Text);
            Press("NavAll");
            Press("CompletedHeader");
            Assert.True(vm.CompletedVisible);
            Press("Filter");
            Assert.True(view.FindControl<Border>("Overlay")!.IsVisible);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(view.FindControl<Border>("Overlay")!.IsVisible);

            Press("SwitchToDrawerButton");
            window.Width = 420;
            window.UpdateLayout();
            Assert.Equal(DrawerState.Expanded, drawer.State);
            Press("Pin");
            Assert.Equal(DrawerState.Pinned, drawer.State);
            Press("SearchButton");
            Assert.True(view.FindControl<Border>("DrawerSearchBorder")!.IsVisible);
            Press("Wide");
            Assert.Equal(DrawerState.WideWindow, drawer.State);
        }
        finally { window.Close(); }
    }

    private static void OpenCardEditor(DrawerShell shell)
    {
        shell.Main.UpdateLayout();
        var more = shell.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
        Click(shell.Main, more);
        var menu = Assert.IsType<MenuFlyout>(more.Flyout);
        var edit = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "编辑");
        edit.RaiseEvent(new(MenuItem.ClickEvent));
        menu.Hide();
        shell.Main.UpdateLayout();
    }

    [AvaloniaFact]
    public async Task EditingOnlyTextPreservesExternalListTagsAndColor()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync("原文");
        await vm.CreateListAsync("评审");
        var list = vm.CurrentList;
        vm.Query = new();
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");
        OpenCardEditor(shell);

        var external = new FocusTodoStoreRepository(paths);
        var before = await external.ReadAsync();
        var changed = before.Todos.Single() with { List = list, Tags = ["同步", "待确认"], Color = "blue" };
        await external.SaveAsync(before, before with { Todos = [changed] });
        await vm.RefreshAsync();
        var editor = shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
        editor.Focus();
        editor.Text = "修订正文";
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await vm.RefreshAsync();

        var saved = Assert.Single((await external.ReadAsync()).Todos);
        Assert.Equal("修订正文", saved.Text);
        Assert.Equal(list, saved.List);
        Assert.Equal(["同步", "待确认"], saved.Tags!);
        Assert.Equal("blue", saved.Color);
        Assert.Null(vm.UndoLabel);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QuickAddKeepsDraftAndRefocusesActiveInput(bool existing)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        if (existing) await vm.AddAsync(new Todo("original", "原文"));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");
        if (existing)
        {
            OpenCardEditor(shell);
            shell.Main.UpdateLayout();
            TextBox Field(string name) => shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == name);
            Field("Editor").Text = "未提交的草稿";
            Field("Tags").Text = "草稿标签";
            Assert.True(Field("Tags").Focus());

            shell.QuickAdd();
            shell.Main.UpdateLayout();
            Assert.Equal("未提交的草稿", Field("Editor").Text);
            Assert.Equal("草稿标签", Field("Tags").Text);
            Assert.True(Field("Editor").IsFocused);
            shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await vm.RefreshAsync();
            var saved = Assert.Single(vm.Open);
            Assert.Equal("未提交的草稿", saved.Text);
            Assert.Equal("original", saved.Id);
        }
        else
        {
            shell.QuickAdd();
            shell.Main.UpdateLayout();
            var quick = shell.View.FindControl<TextBox>("QuickAddInput")!;
            Assert.True(quick.IsFocused);
            quick.Text = "行内快速草稿";
            shell.View.FindControl<TextBox>("Search")!.Focus();
            Assert.False(quick.IsFocused);

            shell.QuickAdd();
            shell.Main.UpdateLayout();
            Assert.Equal("行内快速草稿", quick.Text);
            Assert.True(quick.IsFocused);
            shell.Main.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await vm.RefreshAsync();
            Assert.Equal("行内快速草稿", Assert.Single(vm.Open).Text);
        }
    }

    [AvaloniaFact]
    public async Task UndoEditorMoveRestoresListAndKeepsEditedText()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync("原文");
        await vm.CreateListAsync("里程碑");
        var list = vm.CurrentList;
        vm.Query = new();
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");
        OpenCardEditor(shell);
        var fields = shell.View.GetVisualDescendants();
        var editor = fields.OfType<TextBox>().Single(t => t.Name == "Editor");
        editor.Focus();
        editor.Text = "修改后";
        fields.OfType<ComboBox>().Single(c => c.Items.Contains("里程碑")).SelectedItem = "里程碑";
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await vm.RefreshAsync();
        shell.Main.UpdateLayout();
        Assert.Equal(list, Assert.Single(vm.Open).List);
        var undo = shell.View.FindControl<Button>("Undo")!;
        Assert.True(undo.IsVisible);

        Click(shell.Main, undo);
        await vm.RefreshAsync();
        var restored = Assert.Single(vm.Open);
        Assert.Null(restored.List);
        Assert.Equal("修改后", restored.Text);
        Assert.False(undo.IsVisible);
    }

    [AvaloniaFact]
    public async Task DragOntoCategoryThenUndoAndOpenCardMenu()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.CreateListAsync("里程碑");
        var list = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);
        await vm.AddAsync("拖到分类");
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var source = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "拖到分类");
            var tab = view.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == list);
            var moved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Open.Single().List == list) moved.TrySetResult(); };
            var start = source.TranslatePoint(new Point(7, 7), window)!.Value;
            var end = tab.TranslatePoint(new Point(20, 14), window)!.Value;
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            await moved.Task.WaitAsync(TimeSpan.FromSeconds(3));
            window.UpdateLayout();
            Assert.True(view.FindControl<Button>("Undo")!.IsVisible);
            await vm.UndoAsync();
            window.UpdateLayout();
            Assert.Null(vm.Open.Single().List);
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More"));
            Assert.True(view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More").Flyout!.IsOpen);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CreateListFromToolbarAndEditWithMetadata()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new CallbackRunner(cmd => cmd switch
        {
            "bot list --json" => """{"ok":true,"result":{"bots":[{"name":"Zoey","id":"z-1"}]}}""",
            _ => """{"ok":true,"result":{}}"""
        })), () => Task.CompletedTask);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("AddList")!);
            window.UpdateLayout();
            TextBox Field(string name) => view.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == name);
            Field("ListName").Focus();
            Field("ListName").Text = "迭代";
            var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Query.List != null) created.TrySetResult(); };
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await created.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal("迭代", vm.Store.Lists.Last().Title);
            view.QuickAdd();
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Field("Editor").Focus();
            Field("Editor").Text = "排期";
            Field("Tags").Text = "版本, 发布";
            view.GetVisualDescendants().OfType<CalendarDatePicker>().Single(x => x.Name == "Due").Text = "2027-01-31";
            var botCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(x => x.Name == "BotChoice");
            botCombo.SelectedIndex = 1;
            var added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Open.Any()) added.TrySetResult(); };
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await added.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var todo = Assert.Single(vm.Open);
            Assert.Equal(new BotRef("Zoey", "z-1", null), todo.Bot);
            Assert.Equal("2027-01-31", todo.Due);
            Assert.Equal(["版本", "发布"], todo.Tags!);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ShellMovesBetweenEdgeDockAndFreeWindowAndRemembersGeometry()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("drawer");
        Assert.True(shell.Edge.IsVisible);
        Assert.InRange(shell.Edge.Width, 6, 8);
        drawer.Enter();
        Assert.True(shell.Main.IsVisible);
        Assert.True(shell.Main.Topmost);
        Assert.Equal(420, shell.Main.Width);
        drawer.TogglePin();
        drawer.ToggleWide();
        Assert.False(shell.Main.Topmost);
        Assert.True(shell.Main.CanResize);
        shell.Main.Width = 975;
        shell.Main.Height = 665;
        shell.Main.Position = new(41, 59);
        drawer.ToggleWide();
        Assert.True(vm.Settings.Pinned);
        Assert.Equal(420, shell.Main.Width);
        drawer.ToggleWide();
        Assert.Equal(975, shell.Main.Width);
        Assert.Equal(665, shell.Main.Height);
        Assert.Equal(new PixelPoint(41, 59), shell.Main.Position);
        await vm.SaveSettingsAsync(vm.Settings);
    }

    [AvaloniaFact]
    public async Task CaptureWritesTenDistinctPngsWithoutChangingTheIsolatedStore()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync("离屏\n1\n2\n3\n4\n5\n6\n7");
        await vm.AddAsync(new Todo("done1", "已完成示例") { Done = true, DoneAt = 10 });
        var original = await File.ReadAllTextAsync(paths.StoreFile);
        var output = Path.Combine(paths.Directory, "shots");
        Capture.Render(vm, output, dialogs: true);
        var files = Directory.GetFiles(output, "*.png").Order().ToList();
        Assert.Equal(10, files.Count);
        Assert.Equal(10, files.Select(f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))).Distinct().Count());
        Assert.Equal(original, await File.ReadAllTextAsync(paths.StoreFile));
        Assert.False(File.Exists(paths.SettingsFile));
    }

    [AvaloniaFact]
    public async Task CaptureOnEmptyIsolatedStoreWritesAllTenContractPngsWithoutModifyingDisk()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.LoadAsync();
        Assert.Empty(vm.Store.Todos);
        Assert.False(File.Exists(paths.StoreFile));

        var output = Path.Combine(paths.Directory, "empty-shots");
        var report = Capture.RenderWithReport(vm, output, dialogs: true);

        Assert.True(report.UsedMemoryPreview);
        Assert.False(string.IsNullOrWhiteSpace(report.ExpandedTodoId));
        Assert.True(report.ExpandedSubtaskCount >= 4, $"Expected >= 4 expanded subtasks in 05, got {report.ExpandedSubtaskCount}");
        Assert.True(report.VisibleCompletedCount >= 1, $"Expected >= 1 visible completed item in 05, got {report.VisibleCompletedCount}");
        Assert.True(report.CompletedTimePillsVisible, "Expected completed time range pills visible in 05");
        Assert.True(report.CardMenuItemCount >= 5);
        Assert.Contains("Needs you", report.NeedsTooltipText);
        Assert.Equal(Capture.ContractFiles.Count, report.Files.Count);
        foreach (var name in Capture.ContractFiles)
        {
            var path = Path.Combine(output, name);
            Assert.True(File.Exists(path), $"Missing expected capture file: {name}");
            Assert.True(new FileInfo(path).Length > 0, $"Empty capture file: {name}");
        }
        var hashes = Capture.ContractFiles
            .Select(name => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(output, name)))))
            .ToList();
        Assert.Equal(10, hashes.Distinct().Count());
        Assert.False(File.Exists(paths.StoreFile));
        Assert.False(File.Exists(paths.SettingsFile));
        Assert.Empty(vm.Store.Todos);
    }

    [AvaloniaFact]
    public async Task CaptureOnChatOnlyIsolatedStoreRendersNeedsYouTooltipAndPreservesDisk()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("chat-only", "仅绑对话待办", 1)
        {
            BotChat = new("Sam", 1) { ChatId = "c1", Title = "普通对话" }
        });
        var original = await File.ReadAllTextAsync(paths.StoreFile);
        var output = Path.Combine(paths.Directory, "chat-only-shots");

        var report = Capture.RenderWithReport(vm, output, dialogs: true);

        Assert.True(report.UsedMemoryPreview);
        Assert.False(string.IsNullOrWhiteSpace(report.ExpandedTodoId));
        Assert.True(report.ExpandedSubtaskCount >= 4, $"Expected >= 4 expanded subtasks in 05, got {report.ExpandedSubtaskCount}");
        Assert.True(report.VisibleCompletedCount >= 1, $"Expected >= 1 visible completed item in 05, got {report.VisibleCompletedCount}");
        Assert.True(report.CompletedTimePillsVisible, "Expected completed time range pills visible in 05");
        Assert.True(report.CardMenuItemCount >= 5);
        Assert.Contains("Needs you", report.NeedsTooltipText);
        Assert.Contains("需你决策", report.NeedsTooltipText);
        Assert.DoesNotContain("在 Orca 中打开对话", report.NeedsTooltipText);
        foreach (var name in Capture.ContractFiles)
        {
            var path = Path.Combine(output, name);
            Assert.True(File.Exists(path), $"Missing expected capture file: {name}");
            Assert.True(new FileInfo(path).Length > 0, $"Empty capture file: {name}");
        }
        var hashes = Capture.ContractFiles
            .Select(name => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(output, name)))))
            .ToList();
        Assert.Equal(10, hashes.Distinct().Count());
        Assert.Equal(original, await File.ReadAllTextAsync(paths.StoreFile));
        Assert.False(File.Exists(paths.SettingsFile));
        Assert.Equal(["chat-only"], vm.Store.Todos.Select(t => t.Id).ToArray());
    }

    [Fact]
    public void CaptureValidateOutputFailsClosedOnMissingOrEmptyContractFiles()
    {
        var dir = Path.Combine(paths.Directory, "validate-contract");
        Directory.CreateDirectory(dir);
        foreach (var name in Capture.ContractFiles.Take(9))
            File.WriteAllBytes(Path.Combine(dir, name), [1, 2, 3]);

        // Missing 10th file must throw
        Assert.Throws<InvalidOperationException>(() => Capture.ValidateOutput(dir, Capture.ContractFiles));

        // 0-byte 10th file must also throw
        File.WriteAllBytes(Path.Combine(dir, Capture.ContractFiles[9]), []);
        Assert.Throws<InvalidOperationException>(() => Capture.ValidateOutput(dir, Capture.ContractFiles));

        // All 10 non-empty files pass
        File.WriteAllBytes(Path.Combine(dir, Capture.ContractFiles[9]), [4, 5, 6]);
        Capture.ValidateOutput(dir, Capture.ContractFiles);
    }

    [AvaloniaFact]
    public async Task DrawerKeepsUserWidthBelowDefaultAndReturnsToRightEdge()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.SaveSettingsAsync(vm.Settings with { DrawerWidth = 400 });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("expanded");
        Assert.Equal(400, shell.Main.Width);
        Assert.Equal(shell.Main.Screens.Primary!.WorkingArea.Right, shell.Main.Position.X + shell.Main.Width);
        drawer.ToggleWide();
        drawer.ToggleWide();
        Assert.Equal(400, shell.Main.Width);
        await vm.SaveSettingsAsync(vm.Settings);
    }

    [AvaloniaFact]
    public async Task TextFocusAndAnOpenEditorProtectAnOutsideDrawer()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        drawer.Enter();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 420, Height = 860 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("SearchButton")!);
            drawer.Leave();
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(DrawerState.Expanded, drawer.State);
            view.QuickAdd();
            window.UpdateLayout();
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(DrawerState.Expanded, drawer.State);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            clock.Advance(TimeSpan.FromMilliseconds(350));
            Assert.Equal(DrawerState.Collapsed, drawer.State);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ExitFlushesLastResizeWithoutWaitingForDebounce()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");
        shell.Main.Width = 960;
        shell.Main.Height = 640;
        await shell.FlushAsync();
        var restored = new MainViewModel(paths, TimeProvider.System);
        await restored.LoadAsync();
        Assert.Equal(960, restored.Settings.WideWidth);
        Assert.Equal(640, restored.Settings.WideHeight);
    }

    [AvaloniaFact]
    public async Task QuickAddIgnoresReentryWhileLockedAndPreservesNewDraft()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var quick = view.FindControl<TextBox>("QuickAddInput")!;
            var submit = view.FindControl<Button>("QuickAddSubmit")!;
            var savedOnce = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(vm.Store) && vm.Store.Todos.Count > 0) savedOnce.TrySetResult();
            };
            await using (await StoreLock.AcquireAsync(paths))
            {
                quick.Text = "first";
                Click(window, submit);
                Click(window, submit);
                quick.Text = "second";
            }
            await savedOnce.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.RefreshAsync();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var saved = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.Equal("first", Assert.Single(saved.Todos).Text);
            Assert.Equal("first", Assert.Single(vm.Store.Todos).Text);
            Assert.Equal("second", quick.Text);
            Assert.Equal("second", vm.QuickAddDraft);

            var savedSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(vm.Store) && vm.Store.Todos.Count == 2) savedSecond.TrySetResult();
            };
            Click(window, submit);
            await savedSecond.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.RefreshAsync();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(["first", "second"], vm.Store.Todos.Select(t => t.Text).ToArray());
            Assert.Equal("", quick.Text);
            Assert.Equal("", vm.QuickAddDraft);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("desktop", DrawerState.WideWindow)]
    [InlineData("drawer", DrawerState.Expanded)]
    public async Task TrayClickRestoresIdempotentlyOnDoubleClickAndHidesAfterDebounceWindow(string mode, DrawerState visibleState)
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start(mode);
        if (drawer.State != DrawerState.Collapsed) drawer.HideToTray();
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.False(shell.Main.IsVisible);

        // Single click restores and activates.
        shell.HandleTrayClick();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(visibleState, drawer.State);
        Assert.True(shell.Main.IsVisible);
        Assert.True(shell.Main.IsActive);

        // Hide after debounce window passes.
        clock.Advance(TimeSpan.FromMilliseconds(500));
        shell.HandleTrayClick();
        if (mode == "drawer")
        {
            clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.CollapseDurationMs));
            shell.StepSlideAnimation();
        }
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.False(shell.Main.IsVisible);

        // Double click (two callbacks within debounce window) keeps window visible instead of re-hiding.
        shell.HandleTrayClick();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        clock.Advance(TimeSpan.FromMilliseconds(150));
        shell.HandleTrayClick();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(visibleState, drawer.State);
        Assert.True(shell.Main.IsVisible);
        Assert.True(shell.Main.IsActive);

        // After debounce window elapses, an intentional click hides again.
        clock.Advance(TimeSpan.FromMilliseconds(350));
        shell.HandleTrayClick();
        if (mode == "drawer")
        {
            clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.CollapseDurationMs));
            shell.StepSlideAnimation();
        }
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.False(shell.Main.IsVisible);
    }

    [AvaloniaFact]
    public async Task ConsecutiveDeletesReshowUndoToastAfterDismissAndUndoSecondDelete()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("a", "待办 A", 1));
        await vm.AddAsync(new Todo("b", "待办 B", 2));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var toast = view.FindControl<Border>("ToastBar")!;
            var toastText = view.FindControl<TextBlock>("ToastText")!;
            var undo = view.FindControl<Button>("Undo")!;

            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "a")]);
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.True(undo.IsVisible);

            // Dismiss toast by clicking on the toast text (outside Undo button).
            Click(window, toastText);
            Assert.False(toast.IsVisible);

            // Delete a second item with the same undo label ("已删除").
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "b")]);
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.True(undo.IsVisible);

            // Clicking Undo restores B while keeping A deleted.
            Click(window, undo);
            await vm.RefreshAsync();
            window.UpdateLayout();
            Assert.Equal("b", Assert.Single(vm.Store.Todos).Id);
            Assert.False(toast.IsVisible);
            Assert.False(undo.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, 1140)]
    [InlineData(true, 400)]
    public async Task LongSingleLineTodoIsHeightConstrainedWithoutFadeAndExpandsInDesktopAndDrawer(bool drawerMode, double width)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("long", new string('测', 600), 1));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        if (drawerMode) drawer.ShowDrawer();
        else drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = width, Height = 740 };
        window.Show();
        try
        {
            using var collapsedFrame = Capture.Snapshot(view);
            var card = view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo);
            var preview = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Preview");
            var expand = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ExpandText");
            Assert.InRange(card.Bounds.Height, 60, 210);
            Assert.Null(preview.OpacityMask);
            Assert.True(expand.IsVisible);

            var collapsedHeight = card.Bounds.Height;
            Click(window, expand);
            using var expandedFrame = Capture.Snapshot(view);
            var expandedCard = view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo);
            var expandedPreview = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Preview");
            Assert.Null(expandedPreview.OpacityMask);
            Assert.True(expandedCard.Bounds.Height > collapsedHeight + 80,
                $"Expected expanded height ({expandedCard.Bounds.Height}) > collapsed ({collapsedHeight}) + 80");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ChecklistStartingOnFirstLineRendersAllCheckboxesWithAccurateCountAndTogglesLineZero()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("steps", "- [ ] 甲\n- [x] 乙", 1));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            using var frame = Capture.Snapshot(view);
            var card = view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo);
            var subChecks = card.GetVisualDescendants().OfType<CheckBox>().Where(c => c.Name != "Complete").ToList();
            Assert.Equal(2, subChecks.Count);
            Assert.False(subChecks[0].IsChecked);
            Assert.True(subChecks[1].IsChecked);
            var labels = card.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("子任务 1 / 2", labels);

            var toggled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Store.Todos[0].Text.StartsWith("- [x] 甲")) toggled.TrySetResult(); };
            Click(window, subChecks[0]);
            await toggled.Task.WaitAsync(TimeSpan.FromSeconds(4));
            using var after = Capture.Snapshot(view);
            var updatedCard = view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo);
            var updatedLabels = updatedCard.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("子任务 2 / 2", updatedLabels);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true, 400)]
    [InlineData(false, 860)]
    [InlineData(false, 1140)]
    public async Task LongCategoryAndLongTagsKeepTitleAndActionButtonsInsideCardBounds(bool drawerMode, double width)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        var longCategory = new string('分', 40);
        await vm.CreateListAsync(longCategory);
        var listId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);
        await vm.AddAsync(new Todo("cat-only", "验证长分类标题可见", 1) { List = listId });
        await vm.AddAsync(new Todo("tags-and-cat", "验证多长标签标题可见", 2)
        {
            List = listId,
            Priority = "high",
            Due = DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd"),
            Tags = [new string('标', 18), new string('签', 18), new string('测', 18)]
        });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        if (drawerMode) drawer.ShowDrawer();
        else drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = width, Height = 740 };
        window.Show();
        try
        {
            using var frame = Capture.Snapshot(view);
            var cards = view.GetVisualDescendants().OfType<Border>().Where(b => b.Tag is Todo).ToList();
            Assert.Equal(2, cards.Count);
            foreach (var card in cards)
            {
                var todo = (Todo)card.Tag!;
                var cardTopLeft = card.TranslatePoint(new Point(0, 0), window)!.Value;
                var cardRightInWindow = cardTopLeft.X + card.Bounds.Width;
                Assert.True(cardRightInWindow <= width + 0.5,
                    $"Card {todo.Id} overflows window: right={cardRightInWindow}, width={width}");

                var title = card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == todo.Text);
                Assert.True(title.Bounds.Width >= 80,
                    $"Card {todo.Id} title squeezed at width={width}: titleWidth={title.Bounds.Width}");

                foreach (var btnName in new[] { "Send", "More" })
                {
                    var btn = card.GetVisualDescendants().OfType<Button>().Single(b => b.Name == btnName);
                    Assert.True(btn.Bounds.Width >= 24 && btn.Bounds.Height >= 24);
                    var topLeftInCard = btn.TranslatePoint(new Point(0, 0), card)!.Value;
                    var bottomRightInCard = btn.TranslatePoint(new Point(btn.Bounds.Width, btn.Bounds.Height), card)!.Value;
                    Assert.True(topLeftInCard.X >= 0 && bottomRightInCard.X <= card.Bounds.Width + 0.5,
                        $"Card {todo.Id} {btnName} outside card horizontally at width={width}: [{topLeftInCard.X}, {bottomRightInCard.X}] vs cardWidth={card.Bounds.Width}");
                    var rightInWindow = btn.TranslatePoint(new Point(btn.Bounds.Width, 0), window)!.Value.X;
                    Assert.True(rightInWindow <= width + 0.5,
                        $"Card {todo.Id} {btnName} outside window at width={width}: right={rightInWindow}");
                }
            }
        }
        finally { window.Close(); }
    }

    sealed class RecordingRunner : FocusTodo.Orca.IProcessRunner
    {
        public List<string> Calls { get; } = [];
        public Task<string> RunAsync(System.Diagnostics.ProcessStartInfo info, CancellationToken token)
        {
            var args = info.ArgumentList.ToArray();
            Calls.Add(string.Join(" ", args));
            if (args is ["bot", "chats", "--bot", "LocalBot", "--json"])
                return Task.FromResult("""{"ok":true,"result":{"chats":[{"id":"chat:local-home","title":"Home","lastActivityAt":100,"home":true}]}}""");
            return Task.FromResult("""{"ok":true,"result":{}}""");
        }
    }

    [AvaloniaFact]
    public async Task ClickingBotOnlyCardButtonOpensLocalBotAndHintsRemoteServer()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        var runner = new RecordingRunner();
        int focuses = 0;
        vm.Connect(new(runner), () => { focuses++; return Task.CompletedTask; });
        await vm.AddAsync(new Todo("local", "本机任务", 1) { Bot = new("LocalBot") });
        await vm.AddAsync(new Todo("remote", "远程任务", 2) { Bot = new("RemoteBot", "r", "lab-01") });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var toastText = view.FindControl<TextBlock>("ToastText")!;
            Button FindBotLink(string botName) => view.FindControl<StackPanel>("Cards")!
                .GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == botName).FindAncestorOfType<Button>()!;

            async Task WaitToastAsync(string expected)
            {
                if (toastText.Text?.Contains(expected) == true) return;
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnChanged(object? s, AvaloniaPropertyChangedEventArgs e)
                {
                    if (e.Property == TextBlock.TextProperty && toastText.Text?.Contains(expected) == true)
                        done.TrySetResult();
                }
                toastText.PropertyChanged += OnChanged;
                try { await done.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
                finally { toastText.PropertyChanged -= OnChanged; }
            }

            Click(window, FindBotLink("LocalBot"));
            await WaitToastAsync("LocalBot");
            Assert.Equal(["bot chats --bot LocalBot --json", "bot chats open chat:local-home --bot LocalBot --focus --json"], runner.Calls);
            Assert.DoesNotContain(runner.Calls, c => c.Contains("--new-window"));
            Assert.Equal(1, focuses);
            Assert.Contains("LocalBot", toastText.Text);
            Assert.DoesNotContain("新窗口", toastText.Text);

            Click(window, FindBotLink("RemoteBot"));
            await WaitToastAsync("lab-01");
            Assert.Equal(2, runner.Calls.Count);
            Assert.Equal(1, focuses);
            Assert.Contains("lab-01", toastText.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ValidationErrorToastAppearsAboveModalOverlayInMinDesktopWindow()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 860, Height = 580 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("AddButton")!);
            window.UpdateLayout();
            var save = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存"));
            Click(window, save);
            window.UpdateLayout();

            var toast = view.FindControl<Border>("ToastBar")!;
            var toastText = view.FindControl<TextBlock>("ToastText")!;
            Assert.True(toast.IsVisible);
            Assert.Equal("请输入待办内容", toastText.Text);

            var center = toast.TranslatePoint(new Point(toast.Bounds.Width / 2, toast.Bounds.Height / 2), window)!.Value;
            var hit = window.InputHitTest(center) as Visual;
            Assert.NotNull(hit);
            Assert.True(hit == toast || hit.GetSelfAndVisualAncestors().Contains(toast),
                $"Toast center ({center}) was occluded by {hit?.GetType().Name} ({(hit as Control)?.Name})");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task SendTooltipReflectsCanResumeForLocalAndRemoteChats()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("local", "本机对话", 1)
        {
            BotChat = new("Sam", 1) { ChatId = "chat:1", Title = "方案评审" }
        });
        await vm.AddAsync(new Todo("remote", "远程对话", 2)
        {
            BotChat = new("Sam", 2) { ChatId = "chat:2", Server = "lab", Title = "远程会话" }
        });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            string SendTip(string todoId)
            {
                var card = view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo t && t.Id == todoId);
                var send = card.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Send");
                return ToolTip.GetTip(send) as string ?? "";
            }
            Assert.Contains("续发", SendTip("local"));
            Assert.Contains("方案评审", SendTip("local"));
            var remoteTip = SendTip("remote");
            Assert.DoesNotContain("续发", remoteTip);
            Assert.Contains("lab", remoteTip);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FilterDialogAppliesTodayCompletionRangeAndClearsBanner()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync("今天完成");
        await vm.ToggleDoneAsync(vm.Open.Single());
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("Filter")!);
            window.UpdateLayout();
            var rangeCombo = view.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => c.ItemsSource is string[] arr && arr.Contains("今天"));
            rangeCombo.SelectedIndex = (int)DoneRange.Today;
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "应用")));
            window.UpdateLayout();

            Assert.Equal(DoneRange.Today, vm.Query.Completed);
            Assert.True(vm.CompletedVisible);
            Assert.True(view.FindControl<Border>("BannerCard")!.IsVisible);

            var clearBanner = view.FindControl<StackPanel>("Banner")!
                .GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(ToolTip.GetTip(b), "关闭完成时间筛选"));
            Click(window, clearBanner);
            window.UpdateLayout();

            Assert.Equal(DoneRange.Any, vm.Query.Completed);
            Assert.False(view.FindControl<Border>("BannerCard")!.IsVisible);
        }
        finally { window.Close(); }
    }

    private static MenuFlyoutPresenter AssertOpenMenuFlyoutPresenter(Window window, MenuFlyout? flyout = null)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        MenuFlyoutPresenter? presenter = null;
        if (flyout is IPopupHostProvider provider)
        {
            Assert.True(flyout.IsOpen, "Expected MenuFlyout.IsOpen to be true");
            presenter = (provider.PopupHost as ContentControl)?.Content as MenuFlyoutPresenter;
        }
        else
        {
            var overlay = OverlayLayer.GetOverlayLayer(window);
            presenter = overlay?.GetVisualDescendants().OfType<MenuFlyoutPresenter>().FirstOrDefault();
        }
        Assert.NotNull(presenter);
        Assert.True(presenter.IsVisible, "MenuFlyoutPresenter must be visible");
        Assert.True(presenter.ItemCount > 0, $"MenuFlyoutPresenter rendered 0 items (Bounds={presenter.Bounds})");
        Assert.True(presenter.Bounds.Width > 60 && presenter.Bounds.Height > 30,
            $"MenuFlyoutPresenter collapsed to empty box: Bounds={presenter.Bounds}");
        return presenter;
    }

    [AvaloniaFact]
    public async Task CardMoreMenuOpensRenderedPopupWithAllItemsAndClickingEditOpensDialog()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.CreateListAsync("研发");
        vm.SelectSmartView(SmartView.All);
        await vm.AddAsync(new Todo("active", "检查待办卡片菜单\n附带正文", 1)
        {
            BotItem = new("Desk", 9) { Status = "needs_you", Summary = "待确认" },
            BotChat = new("Desk", 1) { ChatId = "chat:9", Title = "菜单排查" }
        });
        await vm.AddAsync(new Todo("arch", "已归档任务", 2) { ArchivedAt = 100 });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var presenter = AssertOpenMenuFlyoutPresenter(window, menu);
            var renderedItems = presenter.GetVisualDescendants().OfType<MenuItem>().ToList();
            var headers = renderedItems.Select(m => m.Header as string ?? "").ToList();
            Assert.Contains("编辑", headers);
            Assert.Contains("换绑 Item", headers);
            Assert.Contains("解绑 Item", headers);
            Assert.Contains("换绑对话", headers);
            Assert.Contains("解绑对话", headers);
            Assert.Contains("移至分类", headers);
            Assert.Contains("卡色", headers);
            Assert.Contains("归档", headers);
            Assert.Contains("删除", headers);
            Assert.DoesNotContain(headers, h => h.Contains("Move up", StringComparison.OrdinalIgnoreCase)
                || h.Contains("Move down", StringComparison.OrdinalIgnoreCase)
                || h.Contains("上移") || h.Contains("下移"));
            Assert.All(renderedItems, item =>
                Assert.True(item.Bounds.Width > 60 && item.Bounds.Height >= 20,
                    $"MenuItem '{item.Header}' had collapsed bounds {item.Bounds}"));

            // Close and reopen to verify repeatable rendering.
            menu.Hide();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(menu.IsOpen);
            Click(window, more);
            presenter = AssertOpenMenuFlyoutPresenter(window, menu);

            // Real pointer click on the rendered "编辑" MenuItem inside the popup.
            var editItem = presenter.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "编辑"));
            Click(window, editItem);
            window.UpdateLayout();
            Assert.False(menu.IsOpen);
            Assert.True(view.FindControl<Border>("Overlay")!.IsVisible);
            Assert.Equal("编辑待办", view.FindControl<TextBlock>("DialogTitle")!.Text);
            Assert.Equal("检查待办卡片菜单\n附带正文",
                view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor").Text);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.UpdateLayout();

            // Verify archived card shows rendered "移出归档" item.
            Click(window, view.FindControl<Button>("NavArchived")!);
            window.UpdateLayout();
            var archivedMore = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, archivedMore);
            var archivedMenu = Assert.IsType<MenuFlyout>(archivedMore.Flyout);
            var archivedPresenter = AssertOpenMenuFlyoutPresenter(window, archivedMenu);
            var archivedHeaders = archivedPresenter.GetVisualDescendants().OfType<MenuItem>()
                .Select(m => m.Header as string ?? "").ToList();
            Assert.Contains("移出归档", archivedHeaders);
            archivedMenu.Hide();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ToolbarSortDrawerMenusAndSidebarManageOpenWithRenderedItems()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.CreateListAsync("研发");
        vm.SelectSmartView(SmartView.All);
        await vm.AddAsync(new Todo("n1", "需决策项", 1) { BotItem = new("Desk", 1) { Status = "needs_you" } });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            // Desktop top bar Sort menu
            var sort = view.FindControl<Button>("Sort")!;
            Click(window, sort);
            var sortPresenter = AssertOpenMenuFlyoutPresenter(window, sort.Flyout as MenuFlyout);
            var sortItems = sortPresenter.GetVisualDescendants().OfType<MenuItem>().ToList();
            Assert.Equal(5, sortItems.Count);
            Click(window, sortItems.Single(m => Equals(m.Header, "最新")));
            Assert.Equal(TodoSort.Newest, vm.Query.Sort);

            // Sidebar category "..." Manage button opens category management dialog
            Click(window, view.FindControl<Button>("Manage")!);
            window.UpdateLayout();
            Assert.True(view.FindControl<Border>("Overlay")!.IsVisible);
            Assert.Equal("管理分类", view.FindControl<TextBlock>("DialogTitle")!.Text);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.UpdateLayout();
            Assert.False(view.FindControl<Border>("Overlay")!.IsVisible);

            // Drawer mode: DrawerSort & DrawerViewSelector menus
            drawer.ShowDrawer();
            window.Width = 420;
            window.UpdateLayout();

            var drawerSort = view.FindControl<Button>("DrawerSort")!;
            Click(window, drawerSort);
            var drawerSortPresenter = AssertOpenMenuFlyoutPresenter(window, drawerSort.Flyout as MenuFlyout);
            Click(window, drawerSortPresenter.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "到期")));
            Assert.Equal(TodoSort.Due, vm.Query.Sort);

            var drawerNav = view.FindControl<Button>("DrawerViewSelector")!;
            Click(window, drawerNav);
            var navPresenter = AssertOpenMenuFlyoutPresenter(window, drawerNav.Flyout as MenuFlyout);
            var navItems = navPresenter.GetVisualDescendants().OfType<MenuItem>().ToList();
            Assert.Contains(navItems, m => (m.Header as string)?.StartsWith("研发") == true);
            Click(window, navItems.Single(m => (m.Header as string)?.StartsWith("需我决策") == true));
            Assert.Equal(SmartView.NeedsYou, vm.ActiveSmartView);
        }
        finally { window.Close(); }
    }

    private sealed class MemoryClipboard : ITextClipboard
    {
        public string? Text { get; set; }
        public bool Fail { get; set; }
        public Task SetTextAsync(string text)
        {
            if (Fail) throw new InvalidOperationException("剪贴板忙");
            Text = text;
            return Task.CompletedTask;
        }
    }

    private static void EditFromMenu(Window window, Control title)
    {
        var row = title.GetVisualAncestors().OfType<Border>().First(b => b.Tag is Todo);
        var more = row.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
        Click(window, more);
        var menu = Assert.IsType<MenuFlyout>(more.Flyout);
        menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "编辑")).RaiseEvent(new(MenuItem.ClickEvent));
        menu.Hide();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void DoubleClickAt(Window window, Point at)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void DoubleClick(Window window, Control control)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        DoubleClickAt(window, at);
    }

    [AvaloniaTheory]
    [InlineData(false, 1140)]
    [InlineData(true, 420)]
    public async Task DoubleClickingTodoCardTitleBodyAndBlankAreaCopiesFullTextInDesktopAndDrawer(bool drawerMode, double width)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        var longText = "长待办标题\n正文1\n正文2\n正文3\n正文4\n正文5\n正文6";
        var checklistText = "- [ ] 首行子任务\n- [x] 第二子任务";
        await vm.AddAsync(new Todo("short", "短标题", 1));
        await vm.AddAsync(new Todo("long", longText, 2));
        await vm.AddAsync(new Todo("steps", checklistText, 3));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        if (drawerMode) drawer.ShowDrawer();
        else drawer.ShowDesktop();
        var clipboard = new MemoryClipboard();
        var view = new MainView(vm, drawer) { TextClipboard = clipboard };
        var window = new Window { Content = view, Width = width, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Border CardFor(string id) => view.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Tag is Todo t && t.Id == id);
            void AssertCopied(string expectedText)
            {
                Assert.False(view.FindControl<Border>("Overlay")!.IsVisible);
                Assert.Equal(expectedText, clipboard.Text);
                clipboard.Text = null;
                Assert.Equal("已复制", view.FindControl<TextBlock>("ToastText")!.Text);
            }

            // 1. Double-click title of short card
            var shortTitle = CardFor("short").GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "短标题");
            DoubleClick(window, shortTitle);
            AssertCopied("短标题");

            // 2. Double-click blank area inside short card (padding / right of short text, left of action buttons)
            var shortCard = CardFor("short");
            var blankPoint = shortCard.TranslatePoint(new Point(shortCard.Bounds.Width - 95, shortCard.Bounds.Height - 4), window)!.Value;
            var hit = window.InputHitTest(blankPoint) as Visual;
            Assert.NotNull(hit);
            Assert.Equal(shortCard, hit);
            DoubleClickAt(window, blankPoint);
            AssertCopied("短标题");

            // 3. Double-click body of long expandable card (must copy even the hidden lines)
            var longCard = CardFor("long");
            Assert.True(longCard.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ExpandText").IsVisible);
            var longBodyLine = longCard.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "正文1");
            DoubleClick(window, longBodyLine);
            AssertCopied(longText);

            // 4. Double-click blank area of checklist-first card
            var stepsCard = CardFor("steps");
            var stepsBlank = stepsCard.TranslatePoint(new Point(stepsCard.Bounds.Width - 95, stepsCard.Bounds.Height - 4), window)!.Value;
            DoubleClickAt(window, stepsBlank);
            AssertCopied(checklistText);

            clipboard.Fail = true;
            DoubleClick(window, shortTitle);
            Assert.Equal("剪贴板忙", view.FindControl<TextBlock>("ToastText")!.Text);
            Assert.Contains("error", view.FindControl<Border>("ToastBar")!.Classes);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DoubleClickingRowBadgesPreservesClipboardButBodyCopiesFullText()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.CreateListAsync("研发");
        vm.SelectSmartView(SmartView.All);
        vm.Settings = vm.Settings with { GroupByCategory = false };
        const string text = "发布检查\n检查目录和版本";
        await vm.AddAsync(new Todo("badges", text, 1)
        {
            Priority = "urgent", Tags = ["发布"], Due = vm.TodayDate.ToString("yyyy-MM-dd"),
            Bot = new("Desk"), BotChat = new("Desk", 1) { Title = "对话" }
        });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var clipboard = new MemoryClipboard { Text = "原有内容" };
        var view = new MainView(vm, drawer) { TextClipboard = clipboard };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var row = view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo);
            TextBlock Label(string label) => row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == label);
            var category = row.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CategoryBadge");
            foreach (var badge in new Control[] { Label("紧急"), category, Label("今天"), Label("Desk"), Label("#发布") })
            {
                DoubleClick(window, badge);
                Assert.Equal("原有内容", clipboard.Text);
            }
            DoubleClick(window, Label("检查目录和版本"));
            Assert.Equal(text, clipboard.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DoubleClickingInteractiveControlsInsideCardDoesNotCopyOrEdit()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        var runner = new RecordingRunner();
        vm.Connect(new(runner), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("rich", "富交互卡片\n- [ ] 子任务项\n行2\n行3\n行4\n行5\n行6", 1)
        {
            Bot = new("LocalBot"),
            BotItem = new("LocalBot", 42) { Status = "needs_you", ChatId = "chat:item", Summary = "等待决策" },
            BotChat = new("LocalBot", 2) { ChatId = "chat:other", Title = "另一会话" }
        });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var clipboard = new MemoryClipboard();
        var view = new MainView(vm, drawer) { TextClipboard = clipboard };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Border Card() => view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "rich");
            void AssertEditDialogDidNotOpen(string controlName)
            {
                Assert.Null(clipboard.Text);
                var overlay = view.FindControl<Border>("Overlay")!;
                var title = view.FindControl<TextBlock>("DialogTitle")!.Text;
                Assert.False(overlay.IsVisible && title == "编辑待办",
                    $"Double-clicking {controlName} falsely opened the Edit dialog");
            }

            async Task SettleAsync()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await vm.RefreshAsync();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            // 1. Subtask CheckBox
            var subCheck = Card().GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name != "Complete");
            DoubleClick(window, subCheck);
            await SettleAsync();
            AssertEditDialogDidNotOpen("subtask CheckBox");

            // 2. Expand/Collapse button
            var expand = Card().GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ExpandText");
            Assert.True(expand.IsVisible);
            DoubleClick(window, expand);
            await SettleAsync();
            AssertEditDialogDidNotOpen("ExpandText Button");

            // 3. Needs you / Item jump button
            var itemBtn = Card().GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == "等待决策").FindAncestorOfType<Button>()!;
            DoubleClick(window, itemBtn);
            await SettleAsync();
            AssertEditDialogDidNotOpen("Item status Button");

            // 4. Bound Chat link button
            var chatBtn = Card().GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == "另一会话").FindAncestorOfType<Button>()!;
            DoubleClick(window, chatBtn);
            await SettleAsync();
            AssertEditDialogDidNotOpen("Chat link Button");

            // 5. Paper-plane Send button (opens Send dialog, never Edit dialog)
            var sendBtn = Card().GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Send");
            DoubleClick(window, sendBtn);
            AssertEditDialogDidNotOpen("Send Button");
            if (view.FindControl<Border>("Overlay")!.IsVisible)
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
            await SettleAsync();

            // 6. More ("...") menu button
            var moreBtn = Card().GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            DoubleClick(window, moreBtn);
            AssertEditDialogDidNotOpen("More Button");
            moreBtn.Flyout?.Hide();
            await SettleAsync();

            // 7. Main CheckBox (Complete)
            var mainCheck = Card().GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete");
            DoubleClick(window, mainCheck);
            await SettleAsync();
            AssertEditDialogDidNotOpen("Complete CheckBox");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CardDragRequiresMovementThresholdAndPreservesReorderAndMove()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.CreateListAsync("目标分类");
        var targetList = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);
        await vm.AddAsync(new Todo("first", "卡片甲", 1));
        await vm.AddAsync(new Todo("second", "卡片乙", 2));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var clipboard = new MemoryClipboard();
        var view = new MainView(vm, drawer) { TextClipboard = clipboard };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var firstTitle = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "卡片甲");
            var start = firstTitle.TranslatePoint(new Point(10, 10), window)!.Value;

            // Sub-threshold movement (3px) does NOT start a drag or mutate store or open edit.
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(start.X + 3, start.Y + 2), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(start.X + 3, start.Y + 2), MouseButton.Left);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(view.FindControl<Border>("Overlay")!.IsVisible);
            Assert.Equal(["first", "second"], vm.Open.Select(t => t.Id).ToArray());

            // Dragging >= threshold onto second card reorders manually (from a distinct point so it is not a double-click).
            var reorderStart = firstTitle.TranslatePoint(new Point(60, 10), window)!.Value;
            var secondCard = view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "second");
            var secondCenter = secondCard.TranslatePoint(new Point(secondCard.Bounds.Width / 2, secondCard.Bounds.Height / 2), window)!.Value;
            var reordered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) =>
            {
                if (vm.Query.Sort == TodoSort.Manual && vm.Open.First().Id == "second")
                    reordered.TrySetResult();
            };
            window.MouseMove(reorderStart);
            window.MouseDown(reorderStart, MouseButton.Left);
            window.MouseMove(secondCenter, RawInputModifiers.LeftMouseButton);
            window.MouseUp(secondCenter, MouseButton.Left);
            await reordered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(["second", "first"], vm.Open.Select(t => t.Id).ToArray());

            // Dragging >= threshold onto sidebar category moves the card.
            window.UpdateLayout();
            var firstTitleAfter = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "卡片甲");
            var dragStart = firstTitleAfter.TranslatePoint(new Point(20, 10), window)!.Value;
            var tab = view.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == targetList);
            var tabPoint = tab.TranslatePoint(new Point(24, 14), window)!.Value;
            var moved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) =>
            {
                if (vm.Store.Todos.Single(t => t.Id == "first").List == targetList)
                    moved.TrySetResult();
            };
            window.MouseMove(dragStart);
            window.MouseDown(dragStart, MouseButton.Left);
            window.MouseMove(tabPoint, RawInputModifiers.LeftMouseButton);
            window.MouseUp(tabPoint, MouseButton.Left);
            await moved.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(targetList, vm.Store.Todos.Single(t => t.Id == "first").List);

            // Double-click still works after dragging.
            window.UpdateLayout();
            var secondTitle = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "卡片乙");
            DoubleClick(window, secondTitle);
            Assert.Equal("卡片乙", clipboard.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RerenderDuringActiveCardDragReleasesPointerCaptureBeforeMouseRelease()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("first", "卡片甲", 1));
        await vm.AddAsync(new Todo("second", "卡片乙", 2));
        await vm.AddAsync(new Todo("done1", "已完成项", 3) { Done = true, DoneAt = 10 });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        IPointer? pointer = null;
        window.AddHandler(InputElement.PointerMovedEvent, (_, e) => pointer = e.Pointer,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        window.Show();
        try
        {
            window.UpdateLayout();
            var firstTitle = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "卡片甲");
            var secondCard = view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "second");
            var start = firstTitle.TranslatePoint(new Point(12, 10), window)!.Value;
            var secondCenter = secondCard.TranslatePoint(new Point(secondCard.Bounds.Width / 2, secondCard.Bounds.Height / 2), window)!.Value;

            // Press left button and move >= 8px onto the second card to enter active drag state.
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(secondCenter, RawInputModifiers.LeftMouseButton);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.NotNull(pointer);
            Assert.Same(view, pointer!.Captured);
            Assert.True(secondCard.Opacity < 1, $"Expected highlighted drag target opacity < 1, got {secondCard.Opacity}");

            // Trigger Render() while left mouse button is still held down.
            vm.ShowCompleted = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            // Capture and drag target highlight must be cleared BEFORE mouse release.
            Assert.Null(pointer.Captured);
            Assert.Equal(1, secondCard.Opacity);
            Assert.All(view.GetVisualDescendants().OfType<Border>().Where(b => b.Tag is Todo),
                card => Assert.Equal(1, card.Opacity));

            // Subsequent mouse release must not reorder cards, and card "..." menu must still open normally.
            window.MouseUp(secondCenter, MouseButton.Left);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Null(pointer.Captured);
            Assert.Equal(["first", "second"], vm.Open.Select(t => t.Id).ToArray());

            var firstCard = view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "first");
            var more = firstCard.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            AssertOpenMenuFlyoutPresenter(window, menu);
            menu.Hide();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task WindowDeactivateAndVisualTreeDetachCancelActiveCardDragAndReleaseCapture()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("first", "卡片甲", 1));
        await vm.AddAsync(new Todo("second", "卡片乙", 2));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        IPointer? pointer = null;
        window.AddHandler(InputElement.PointerMovedEvent, (_, e) => pointer = e.Pointer,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        bool deactivated = false;
        window.Deactivated += (_, _) => deactivated = true;
        bool detached = false;
        view.DetachedFromVisualTree += (_, _) => detached = true;
        window.Show();
        window.Activate();
        try
        {
            window.UpdateLayout();
            (Border SecondCard, Point End) StartDrag(double offsetX)
            {
                window.UpdateLayout();
                var firstTitle = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "卡片甲");
                var secondCard = view.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "second");
                var start = firstTitle.TranslatePoint(new Point(offsetX, 10), window)!.Value;
                var end = secondCard.TranslatePoint(new Point(secondCard.Bounds.Width / 2, secondCard.Bounds.Height / 2), window)!.Value;
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.NotNull(pointer);
                Assert.Same(view, pointer!.Captured);
                Assert.True(secondCard.Opacity < 1);
                return (secondCard, end);
            }

            // 1. Hiding/deactivating the host window cancels active drag and releases capture before mouse release.
            var (targetOnHide, endOnHide) = StartDrag(12);
            window.Hide();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(deactivated, "Expected host window Deactivated event to fire");
            Assert.False(detached, "Hiding window should exercise Deactivated rather than DetachedFromVisualTree");
            Assert.Null(pointer!.Captured);
            Assert.Equal(1, targetOnHide.Opacity);

            window.Show();
            window.Activate();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.MouseUp(endOnHide, MouseButton.Left);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(["first", "second"], vm.Open.Select(t => t.Id).ToArray());

            // 2. Detaching MainView from visual tree cancels active drag and releases capture before mouse release.
            deactivated = false;
            var (targetOnDetach, endOnDetach) = StartDrag(60);
            window.Content = null;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(deactivated, "Detaching MainView should exercise DetachedFromVisualTree rather than Deactivated");
            Assert.True(detached, "Expected MainView DetachedFromVisualTree event to fire");
            Assert.Null(pointer.Captured);
            Assert.Equal(1, targetOnDetach.Opacity);

            window.MouseUp(endOnDetach, MouseButton.Left);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(["first", "second"], vm.Open.Select(t => t.Id).ToArray());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SidebarBotFocusFiltersAndClearsAndTodayDoneAndInlineCompletedRangeWork()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(8)));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("s1", "拍板 UI 精修方向", 1) { Bot = new("Shirley") });
        await vm.AddAsync(new Todo("x1", "补齐打粗测试集", 2) { Bot = new("小星"), Priority = "urgent" });
        await vm.AddAsync(new Todo("d-today", "今天完成的任务", 3).WithDone(true, clock.GetUtcNow().ToUnixTimeMilliseconds()));
        await vm.AddAsync(new Todo("d-week", "三天前完成的任务", 4).WithDone(true, clock.GetUtcNow().AddDays(-3).ToUnixTimeMilliseconds()));
        await vm.AddAsync(new Todo("d-old", "二十天前完成的任务", 5).WithDone(true, clock.GetUtcNow().AddDays(-20).ToUnixTimeMilliseconds()));
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var botPanel = view.FindControl<StackPanel>("BotFocusPanel")!;
            Assert.True(view.FindControl<StackPanel>("BotFocusSection")!.IsVisible);

            // Click "小星" in sidebar Bot focus
            var xiaoXingBtn = botPanel.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == "小星").FindAncestorOfType<Button>()!;
            Click(window, xiaoXingBtn);
            window.UpdateLayout();
            Assert.Equal("小星", vm.Query.Bot);
            Assert.Equal("小星 的待办", view.FindControl<TextBlock>("ViewTitle")!.Text);
            Assert.Equal("x1", Assert.Single(vm.Open).Id);
            Assert.True(view.FindControl<Button>("ClearBotFocusButton")!.IsVisible);

            // Click "显示全部 Bot" to clear Bot filter
            Click(window, view.FindControl<Button>("ClearBotFocusButton")!);
            window.UpdateLayout();
            Assert.Null(vm.Query.Bot);
            Assert.Equal("全部待办", view.FindControl<TextBlock>("ViewTitle")!.Text);
            Assert.Equal(2, vm.Open.Count());

            // Click "Shirley" then click "Shirley" again to toggle off
            var shirleyBtn = botPanel.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == "Shirley").FindAncestorOfType<Button>()!;
            Click(window, shirleyBtn);
            Assert.Equal("Shirley", vm.Query.Bot);
            var shirleyBtnAgain = botPanel.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == "Shirley").FindAncestorOfType<Button>()!;
            Click(window, shirleyBtnAgain);
            Assert.Null(vm.Query.Bot);

            // Switch to "今天完成" view
            Assert.Equal("1", view.FindControl<TextBlock>("TodayDoneCountText")!.Text);
            Click(window, view.FindControl<Button>("NavTodayDone")!);
            window.UpdateLayout();
            Assert.Equal(SmartView.TodayDone, vm.ActiveSmartView);
            Assert.Equal("今天完成", view.FindControl<TextBlock>("ViewTitle")!.Text);
            var todayCards = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Where(b => b.Tag is Todo).Select(b => ((Todo)b.Tag!).Id).ToArray();
            Assert.Equal(["d-today"], todayCards);

            // Return to "全部待办" and switch inline Completed time scope pills: 今天 / 近 7 天 / 全部
            Click(window, view.FindControl<Button>("NavAll")!);
            window.UpdateLayout();
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DoneScopeToday"));
            window.UpdateLayout();
            Assert.Equal(CompletedTimeScope.Today, vm.CompletedScope);
            Assert.True(vm.CompletedVisible);
            var doneCardsToday = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Where(b => b.Tag is Todo t && t.Done).Select(b => ((Todo)b.Tag!).Id).ToArray();
            Assert.Equal(["d-today"], doneCardsToday);

            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DoneScopeWeek"));
            window.UpdateLayout();
            var doneCardsWeek = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Where(b => b.Tag is Todo t && t.Done).Select(b => ((Todo)b.Tag!).Id).ToArray();
            Assert.Equal(["d-today", "d-week"], doneCardsWeek);

            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DoneScopeAll"));
            window.UpdateLayout();
            var doneCardsAll = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Where(b => b.Tag is Todo t && t.Done).Select(b => ((Todo)b.Tag!).Id).ToArray();
            Assert.Equal(["d-today", "d-week", "d-old"], doneCardsAll);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task InlineQuickAddSelectsBotAndSavesOnEnter()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("seed", "已有待办", 1) { Bot = new("Shirley") });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var botBtn = view.FindControl<Button>("QuickAddBotButton")!;
            Click(window, botBtn);
            var presenter = AssertOpenMenuFlyoutPresenter(window, botBtn.Flyout as MenuFlyout);
            var shirleyOption = presenter.GetVisualDescendants().OfType<MenuItem>()
                .Single(m => Equals(m.Header, "Shirley"));
            Click(window, shirleyOption);
            window.UpdateLayout();
            Assert.Equal("Shirley", vm.QuickAddBot);

            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "通过内联录入直接绑 Shirley";
            var added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) =>
            {
                if (vm.Store.Todos.Any(t => t.Text == "通过内联录入直接绑 Shirley"))
                    added.TrySetResult();
            };
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await added.Task.WaitAsync(TimeSpan.FromSeconds(4));

            var created = vm.Store.Todos.Single(t => t.Text == "通过内联录入直接绑 Shirley");
            Assert.Equal("Shirley", created.Bot?.Name);
            Assert.Equal("", quickInput.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task InlineQuickAddExplicitNoBotUnderFocusedBotSavesWithoutBot()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("seed", "已有小星任务", 1) { Bot = new("小星") });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var xiaoXingBtn = view.FindControl<StackPanel>("BotFocusPanel")!.GetVisualDescendants()
                .OfType<TextBlock>().Single(t => t.Text == "小星").FindAncestorOfType<Button>()!;
            Click(window, xiaoXingBtn);
            window.UpdateLayout();
            Assert.Equal("小星", vm.Query.Bot);
            Assert.Equal("小星", vm.QuickAddBot);

            var botBtn = view.FindControl<Button>("QuickAddBotButton")!;
            Click(window, botBtn);
            var presenter = AssertOpenMenuFlyoutPresenter(window, botBtn.Flyout as MenuFlyout);
            var noBotOption = presenter.GetVisualDescendants().OfType<MenuItem>()
                .Single(m => Equals(m.Header, "不绑 Bot"));
            Click(window, noBotOption);
            window.UpdateLayout();
            Assert.Null(vm.QuickAddBot);
            Assert.Contains("不绑 Bot", botBtn.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "聚焦小星但明确不绑 Bot";
            var added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) =>
            {
                if (vm.Store.Todos.Any(t => t.Text == "聚焦小星但明确不绑 Bot"))
                    added.TrySetResult();
            };
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await added.Task.WaitAsync(TimeSpan.FromSeconds(4));

            var created = vm.Store.Todos.Single(t => t.Text == "聚焦小星但明确不绑 Bot");
            Assert.Null(created.Bot);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CompletedMultiLineTodoRetainsBodySubtaskExpansionAndOrcaChatLink()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(8)));
        var vm = new MainViewModel(paths, clock);
        var calls = new List<string>();
        TaskCompletionSource<string>? nextCall = null;
        var runner = new CallbackRunner(cmd =>
        {
            calls.Add(cmd);
            nextCall?.TrySetResult(cmd);
            return """{"ok":true,"result":{}}""";
        });
        vm.Connect(new(runner), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("done-rich",
            "已完成的长待办\n这是需要回看的正文说明\n第二段验收细节\n- [x] 子任务一\n- [x] 子任务二\n- [ ] 子任务三", 1)
        {
            BotChat = new("Sam", 1) { ChatId = "chat:done-99", Title = "回看上线讨论" }
        }.WithDone(true, clock.GetUtcNow().ToUnixTimeMilliseconds()));

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            async Task AssertCompletedCardExpandedAndLinkClickable(string areaName)
            {
                window.UpdateLayout();
                Border DoneCard() => view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                    .OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "done-rich");

                var chatBtn = DoneCard().GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Classes.Contains("orca-strip") &&
                                 b.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.Text == "回看上线讨论"));
                nextCall = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                Click(window, chatBtn);
                var invoked = await nextCall.Task.WaitAsync(TimeSpan.FromSeconds(4));
                Assert.Equal("bot chats open chat:done-99 --bot Sam --focus --json", invoked);

                var expandBtn = DoneCard().GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Name == "ExpandText");
                Assert.True(expandBtn.IsVisible, $"{areaName}: ExpandText should be visible");

                Click(window, expandBtn);
                window.UpdateLayout();
                var expandedCard = DoneCard();
                var preview = expandedCard.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Preview");
                Assert.Null(preview.OpacityMask);
                var subChecks = expandedCard.GetVisualDescendants().OfType<CheckBox>()
                    .Where(c => c.Name != "Complete").ToList();
                Assert.Equal(3, subChecks.Count);
                var texts = expandedCard.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                Assert.Contains("这是需要回看的正文说明", texts);
                Assert.Contains("第二段验收细节", texts);
                Assert.Contains("子任务一", texts);
                Assert.Contains("子任务二", texts);
                Assert.Contains("子任务三", texts);

                // Collapse back cleanly
                Click(window, expandedCard.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ExpandText"));
                window.UpdateLayout();
                Assert.DoesNotContain(DoneCard().GetVisualDescendants().OfType<CheckBox>(), c => c.Name != "Complete");
            }

            // 1. 「今天完成」视图
            Click(window, view.FindControl<Button>("NavTodayDone")!);
            await AssertCompletedCardExpandedAndLinkClickable("今天完成");

            // 2. 「全部待办」底部「已完成」区
            Click(window, view.FindControl<Button>("NavAll")!);
            window.UpdateLayout();
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CompletedHeader"));
            await AssertCompletedCardExpandedAndLinkClickable("已完成区");
        }
        finally { window.Close(); }
    }

    sealed class CallbackRunner(Func<string, string> respond) : FocusTodo.Orca.IProcessRunner
    {
        public Task<string> RunAsync(System.Diagnostics.ProcessStartInfo info, CancellationToken token) =>
            Task.FromResult(respond(string.Join(" ", info.ArgumentList)));
    }

    [AvaloniaFact]
    public async Task NeedsYouTooltipShowsFiveOrMoreOptionsIncludingFifthRecommendation()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("five-opts", "拍板技术选型", 1)
        {
            BotItem = new("Shirley", 501)
            {
                Status = "needs_you",
                Summary = "请从五个备选方案中确认最终实现",
                Detail = "请从五个备选方案中确认最终实现：\n\nA 方案一：保守兼容\nB 方案二：轻量改造\nC 方案三：渐进迁移\nD 方案四：双轨并行\nE 方案五：一步到位（推荐）"
            }
        });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var statusBtn = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Button>().Single(b => b.Classes.Contains("orca-strip"));
            ToolTip.SetIsOpen(statusBtn, true);
            try
            {
                var tip = Assert.IsAssignableFrom<Control>(ToolTip.GetTip(statusBtn));
                var texts = tip.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

                Assert.Contains(texts, t => t?.Contains("A 方案一") == true);
                Assert.Contains(texts, t => t?.Contains("B 方案二") == true);
                Assert.Contains(texts, t => t?.Contains("C 方案三") == true);
                Assert.Contains(texts, t => t?.Contains("D 方案四") == true);
                Assert.Contains(texts, t => t?.Contains("E 方案五") == true);
                Assert.Contains("推荐", texts);

                // Verify option E's border actually carries the "推荐" badge
                var optionEBorders = tip.GetLogicalDescendants().OfType<Border>()
                    .Where(b => b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("E 方案五") == true))
                    .ToList();
                Assert.Contains(optionEBorders, b =>
                    b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "推荐"));
            }
            finally
            {
                ToolTip.SetIsOpen(statusBtn, false);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task NeedsYouTooltipWithSixLongOptionsInCompactDrawerScrollsWithoutClippingViewport()
    {
        var body = "先保留当前系统，同时把测试迁移到独立环境。通过全量回归后，逐步将新流程开放给首批使用者，收集反馈后继续推广。如遇状态同步异常，保留旧流程并按记录回滚，每个阶段均需复核交互与历史数据。";
        var detail = string.Join("\n",
            "请选择交付方式：",
            "",
            $"A 备选方案 1。{body}",
            $"B 备选方案 2。{body}",
            $"C 备选方案 3。{body}",
            $"D 备选方案 4。{body}",
            $"E 备选方案 5。{body}",
            $"F 备选方案 6。{body}（推荐）");
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("six-long", "确认交付方式", 1)
        {
            BotItem = new("Sam", 42)
            {
                Status = "needs_you",
                Summary = "请选择交付方式",
                Detail = detail
            }
        });
        await vm.AddAsync(new Todo("three-short", "确认配色", 2)
        {
            BotItem = new("Sam", 43)
            {
                Status = "needs_you",
                Summary = "请选择主题色",
                Detail = "请选择主题色：\n\nA 深钴蓝（推荐）\nB 静墨灰\nC 暖琥珀"
            }
        });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDrawer();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 380, Height = 580 };
        window.Show();
        try
        {
            void Pump()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            Pump();
            var cards = view.FindControl<StackPanel>("Cards")!;
            Button FindNeedsButton(string todoId) => cards.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Tag is Todo t && t.Id == todoId)
                .GetVisualDescendants().OfType<Button>()
                .Single(b => b.Classes.Contains("needs-you-strip"));

            // 1. Six ~100-char options in 380x580 drawer: scrollable, unclipped, all 6 + recommendation present
            var longBtn = FindNeedsButton("six-long");
            ToolTip.SetIsOpen(longBtn, true);
            try
            {
                var longTip = Assert.IsAssignableFrom<Control>(ToolTip.GetTip(longBtn));
                Pump();
                Assert.True(ToolTip.GetIsOpen(longBtn));

                var scroller = Assert.Single(longTip.GetVisualDescendants().OfType<ScrollViewer>());
                Assert.Equal(ScrollBarVisibility.Auto, scroller.VerticalScrollBarVisibility);
                Assert.InRange(scroller.Bounds.Height, 120, 240.5);
                Assert.True(scroller.Extent.Height > scroller.Viewport.Height + 100,
                    $"Expected long options to overflow viewport for scrolling: extent={scroller.Extent.Height}, viewport={scroller.Viewport.Height}");
                Assert.True(scroller.ScrollBarMaximum.Y > 0);

                var tooltipHost = Assert.IsType<ToolTip>(longTip.FindAncestorOfType<ToolTip>());
                Assert.True(tooltipHost.Bounds.Height < window.Height - 40,
                    $"Tooltip height ({tooltipHost.Bounds.Height}) too tall for 580px drawer viewport");
                var bottomInWindow = tooltipHost.TranslatePoint(new Point(0, tooltipHost.Bounds.Height), window);
                Assert.NotNull(bottomInWindow);
                Assert.True(bottomInWindow.Value.Y <= window.Height + 0.5,
                    $"Tooltip bottom ({bottomInWindow.Value.Y}) clipped past drawer viewport height ({window.Height})");

                // Scroll to the bottom to verify option F is reachable inside the ScrollViewer
                scroller.Offset = new Vector(0, scroller.ScrollBarMaximum.Y);
                Pump();
                Assert.True(scroller.Offset.Y > 0);

                var renderedTexts = longTip.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
                foreach (var prefix in new[] { "A 备选方案 1", "B 备选方案 2", "C 备选方案 3", "D 备选方案 4", "E 备选方案 5", "F 备选方案 6" })
                    Assert.Contains(renderedTexts, text => text.Contains(prefix, StringComparison.Ordinal));

                var optionFBorders = longTip.GetVisualDescendants().OfType<Border>()
                    .Where(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("F 备选方案 6") == true))
                    .ToList();
                Assert.Contains(optionFBorders, b =>
                    b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "推荐"));
            }
            finally
            {
                ToolTip.SetIsOpen(longBtn, false);
                Pump();
            }

            // 2. Short options still render at natural compact height with no redundant scrollbar
            var shortBtn = FindNeedsButton("three-short");
            ToolTip.SetIsOpen(shortBtn, true);
            try
            {
                var shortTip = Assert.IsAssignableFrom<Control>(ToolTip.GetTip(shortBtn));
                Pump();
                var shortScroller = Assert.Single(shortTip.GetVisualDescendants().OfType<ScrollViewer>());
                Assert.Equal(0, shortScroller.ScrollBarMaximum.Y);
                Assert.True(shortScroller.Bounds.Height < 180,
                    $"Expected short options to size to content, got height={shortScroller.Bounds.Height}");
            }
            finally
            {
                ToolTip.SetIsOpen(shortBtn, false);
                Pump();
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task MidnightMaintenanceRefreshesTodayDoneCountAndView()
    {
        var beforeMidnight = new DateTimeOffset(new DateTime(2026, 12, 27, 23, 59, 30, DateTimeKind.Local));
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(beforeMidnight);
        clock.SetLocalTimeZone(TimeZoneInfo.Local);

        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("done-yesterday", "午夜前完成的任务", 1)
            .WithDone(true, clock.GetUtcNow().ToUnixTimeMilliseconds()));

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Click(window, view.FindControl<Button>("NavTodayDone")!);
            window.UpdateLayout();
            Assert.Equal("1", view.FindControl<TextBlock>("TodayDoneCountText")!.Text);
            Assert.Single(view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>(), b => b.Tag is Todo t && t.Id == "done-yesterday");

            var queue = new Queue<Func<Task>>();
            using var timer = vm.StartMaintenance(queue.Enqueue);
            await queue.Dequeue()();
            window.UpdateLayout();
            Assert.Equal("1", view.FindControl<TextBlock>("TodayDoneCountText")!.Text);

            // Advance 1 minute across local midnight (23:59:30 -> 00:00:30 next day) without any store write
            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Single(queue);
            await queue.Dequeue()();
            window.UpdateLayout();

            Assert.Equal("0", view.FindControl<TextBlock>("TodayDoneCountText")!.Text);
            Assert.DoesNotContain(view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>(), b => b.Tag is Todo t && t.Id == "done-yesterday");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DrawerShowsSelectedCategoryPillAndCompletedScopeSearchShowsRangeHint()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(8)));
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("产品研发");
        var devId = vm.CurrentList;
        await vm.AddAsync(new Todo("open-dev", "研发未完成项", 1) { List = devId });
        await vm.AddAsync(new Todo("done-3d", "三天前完成项", 2) { List = devId }
            .WithDone(true, clock.GetUtcNow().AddDays(-3).ToUnixTimeMilliseconds()));
        vm.SelectSmartView(SmartView.All);

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDrawer();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 380, Height = 760 };
        window.Show();
        try
        {
            window.UpdateLayout();
            vm.SelectList(devId);
            window.UpdateLayout();

            var pills = view.FindControl<StackPanel>("DrawerViewPills")!;
            var categoryPill = pills.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == "DrawerPillActiveCategory");
            Assert.Contains(categoryPill.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text?.Contains("产品研发") == true);

            // Clicking the active category pill clears back to All Todos
            Click(window, categoryPill);
            window.UpdateLayout();
            Assert.Null(vm.Query.List);

            // Search in All Todos while CompletedScope is restricted to Today
            drawer.ShowDesktop();
            window.Width = 1140;
            window.Height = 740;
            vm.CompletedScope = CompletedTimeScope.Today;
            vm.Query = vm.Query with { Search = "三天前完成项" };
            window.UpdateLayout();

            var cards = view.FindControl<StackPanel>("Cards")!;
            var labels = cards.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            Assert.Contains(labels, text => text.Contains("当前筛选：今天"));
            Assert.DoesNotContain(cards.GetVisualDescendants().OfType<Border>(),
                b => b.Tag is Todo t && t.Id == "done-3d");

            // Clicking "全部" immediately reveals the matching completed todo
            Click(window, cards.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DoneScopeAll"));
            window.UpdateLayout();
            Assert.Single(cards.GetVisualDescendants().OfType<Border>(), b => b.Tag is Todo t && t.Id == "done-3d");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task MultiSubtaskTodoTruncatesWholeCheckboxesWithoutFadeAndExpandsCleanly()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("multi-sub",
            "激光标定界面与整体风格对齐\n把视觉密度和交互手势统一收口：\n- [x] 子任务一\n- [x] 子任务二\n- [ ] 子任务三\n- [ ] 子任务四", 1));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            using var collapsed = Capture.Snapshot(view);
            var card = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Single(b => b.Tag is Todo);
            Assert.Equal(new Thickness(0), card.BorderThickness);
            var preview = card.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Preview");
            Assert.Null(preview.OpacityMask);

            // Only first 2 complete subtasks rendered when collapsed; no half-cut 3rd checkbox
            var collapsedSubChecks = card.GetVisualDescendants().OfType<CheckBox>()
                .Where(c => c.Name != "Complete").ToList();
            Assert.Equal(2, collapsedSubChecks.Count);
            var collapsedLabels = card.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("展开其余 2 项", collapsedLabels);
            Assert.Contains("子任务 2 / 4", collapsedLabels);
            Assert.DoesNotContain("子任务三", collapsedLabels);

            // Expand shows all 4 complete subtasks
            Click(window, card.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ExpandText"));
            using var expanded = Capture.Snapshot(view);
            var expandedCard = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Single(b => b.Tag is Todo);
            var expandedSubChecks = expandedCard.GetVisualDescendants().OfType<CheckBox>()
                .Where(c => c.Name != "Complete").ToList();
            Assert.Equal(4, expandedSubChecks.Count);
            var expandedLabels = expandedCard.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("收起", expandedLabels);
            Assert.Contains("子任务三", expandedLabels);
            Assert.Contains("子任务四", expandedLabels);

            // Collapse returns to 2 complete subtasks
            Click(window, expandedCard.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ExpandText"));
            window.UpdateLayout();
            var recollapsedSubChecks = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<CheckBox>().Where(c => c.Name != "Complete").ToList();
            Assert.Equal(2, recollapsedSubChecks.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task SingleCategoryConvergesSidebarWhileMultipleCategoriesShowListAndDistinctDrawerIcon()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync("第一条待办");
        await vm.AddAsync("第二条待办");
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            // Single default category converges list while keeping + and ... controls accessible
            Assert.False(view.FindControl<StackPanel>("CategoryListPanel")!.IsVisible);
            Assert.True(view.FindControl<Button>("AddList")!.IsVisible);
            Assert.True(view.FindControl<Button>("Manage")!.IsVisible);

            // Distinct icons for sidebar toggle vs drawer switch
            var sidebarIcon = view.FindControl<Button>("SidebarToggle")!
                .GetVisualDescendants().OfType<AppIcon>().Single();
            var drawerIcon = view.FindControl<Button>("SwitchToDrawerButton")!
                .GetVisualDescendants().OfType<AppIcon>().Single();
            Assert.Equal(AppIconKind.PanelRightOpen, drawerIcon.Kind);
            Assert.NotEqual(sidebarIcon.Kind, drawerIcon.Kind);

            // Indented hairline divider exists between consecutive borderless todo rows
            var cardsPanel = view.FindControl<StackPanel>("Cards")!;
            Assert.Equal(2, cardsPanel.Children.OfType<Border>().Count(b => b.Tag is Todo));
            Assert.Contains(cardsPanel.Children.OfType<Border>(), b => b.Tag == null && b.Height == 1 && b.Margin.Left > 20);

            // Adding a second category expands "我的分类"
            await vm.CreateListAsync("产品研发");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(view.FindControl<StackPanel>("CategoryListPanel")!.IsVisible);
            Assert.Equal("我的分类", view.FindControl<TextBlock>("CategoriesHeaderText")!.Text);
            Assert.Equal(2, view.FindControl<StackPanel>("CategoryListPanel")!.Children.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DrawerWidthStaysStableAcrossHideReopenAndThreeDesktopMaximizedRoundtrips()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");
        Assert.Equal(1140, shell.Main.Width);

        // First open of right drawer uses clean default width (420 DIP), right-edge docked.
        drawer.ShowDrawer();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(420, shell.Main.Width);
        Assert.Equal(420, vm.Settings.DrawerWidth);
        var area = shell.Main.Screens.Primary!.WorkingArea;
        var scale = shell.Main.Screens.Primary.Scaling;
        Assert.Equal(area.Right - (int)Math.Round(420 * scale), shell.Main.Position.X);

        // Hide and reopen keeps exact width.
        drawer.HideToTray();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        drawer.Enter();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(420, shell.Main.Width);
        Assert.Equal(420, vm.Settings.DrawerWidth);

        // Three consecutive Desktop (including 1140 & Maximized) <-> Right Drawer roundtrips.
        for (int i = 0; i < 3; i++)
        {
            drawer.ShowDesktop();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(1140, shell.Main.Width);
            if (i == 1)
            {
                shell.Main.WindowState = WindowState.Maximized;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            drawer.ShowDrawer();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await shell.FlushAsync();
            Assert.Equal(WindowState.Normal, shell.Main.WindowState);
            Assert.Equal(420, shell.Main.Width);
            Assert.Equal(420, vm.Settings.DrawerWidth);
            Assert.Equal(area.Right - (int)Math.Round(420 * scale), shell.Main.Position.X);
        }

        // Stray non-grip width mutation in drawer mode must NEVER pollute persisted DrawerWidth.
        shell.Main.Width = 1140;
        await shell.FlushAsync();
        var onDisk = await new DesktopSettingsStore(paths).ReadAsync();
        Assert.Equal(420, onDisk.DrawerWidth);
    }

    [AvaloniaFact]
    public async Task PollutedDrawerWidthSelfHealsAndManualGripDragPersistsWithinBounds()
    {
        await File.WriteAllTextAsync(paths.SettingsFile, """
            {
              "settingsVersion": 2,
              "defaultWindowMode": "desktop",
              "theme": "dark",
              "drawerWidth": 1140
            }
            """);

        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.LoadAsync();
        Assert.Equal(560, vm.Settings.DrawerWidth);

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("expanded");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(560, shell.Main.Width);

        // Explicit user drawer resize persists within [360, 560] and clamps extreme drags.
        shell.ResizeDrawer(480);
        await shell.FlushAsync();
        Assert.Equal(480, shell.Main.Width);
        Assert.Equal(480, (await new DesktopSettingsStore(paths).ReadAsync()).DrawerWidth);

        shell.ResizeDrawer(980);
        await shell.FlushAsync();
        Assert.Equal(560, shell.Main.Width);
        Assert.Equal(560, (await new DesktopSettingsStore(paths).ReadAsync()).DrawerWidth);

        shell.ResizeDrawer(210);
        await shell.FlushAsync();
        Assert.Equal(360, shell.Main.Width);
        Assert.Equal(360, (await new DesktopSettingsStore(paths).ReadAsync()).DrawerWidth);

        // Survives desktop <-> drawer roundtrip and reload.
        shell.ResizeDrawer(460);
        await shell.FlushAsync();
        drawer.ShowDesktop();
        drawer.ShowDrawer();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(460, shell.Main.Width);

        var reloaded = new MainViewModel(paths, TimeProvider.System);
        await reloaded.LoadAsync();
        Assert.Equal(460, reloaded.Settings.DrawerWidth);
    }

    [AvaloniaFact]
    public async Task DueDateQuickPresetsSelectSaveAndClearWithVisualActiveState()
    {
        // Monday 2026-12-28 -> Today: 2026-12-28, Tomorrow: 2026-12-29, Next Monday: 2027-01-04
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(8)));
        clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("due-1", "核对排期日期", 1));
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            void OpenEdit()
            {
                window.UpdateLayout();
                var title = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "核对排期日期");
                EditFromMenu(window, title);
                window.UpdateLayout();
            }

            T Named<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(x => x.Name == name);

            OpenEdit();
            var picker = Named<CalendarDatePicker>("Due");
            var todayBtn = Named<Button>("DueToday");
            var tomorrowBtn = Named<Button>("DueTomorrow");
            var nextMonBtn = Named<Button>("DueNextMonday");
            var clearBtn = Named<Button>("DueClear");

            Assert.Null(picker.SelectedDate);
            Assert.DoesNotContain("active", todayBtn.Classes);

            Click(window, todayBtn);
            window.UpdateLayout();
            Assert.Equal(new DateTime(2026, 12, 28), picker.SelectedDate?.Date);
            Assert.Equal("2026-12-28", picker.Text);
            Assert.Contains("active", todayBtn.Classes);
            Assert.DoesNotContain("active", tomorrowBtn.Classes);
            Assert.DoesNotContain("active", nextMonBtn.Classes);

            Click(window, tomorrowBtn);
            window.UpdateLayout();
            Assert.Equal(new DateTime(2026, 12, 29), picker.SelectedDate?.Date);
            Assert.Equal("2026-12-29", picker.Text);
            Assert.DoesNotContain("active", todayBtn.Classes);
            Assert.Contains("active", tomorrowBtn.Classes);

            Click(window, nextMonBtn);
            window.UpdateLayout();
            Assert.Equal(new DateTime(2027, 1, 4), picker.SelectedDate?.Date);
            Assert.Equal("2027-01-04", picker.Text);
            Assert.Contains("active", nextMonBtn.Classes);

            var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Store.Todos.Single().Due == "2027-01-04") saved.TrySetResult(); };
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存")));
            await saved.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal("2027-01-04", (await new FocusTodoStoreRepository(paths).ReadAsync()).Todos.Single().Due);

            // Re-open edit dialog -> preset active state reflects persisted date, then clear it.
            OpenEdit();
            Assert.Equal(new DateTime(2027, 1, 4), Named<CalendarDatePicker>("Due").SelectedDate?.Date);
            Assert.Contains("active", Named<Button>("DueNextMonday").Classes);

            Click(window, Named<Button>("DueClear"));
            window.UpdateLayout();
            Assert.Null(Named<CalendarDatePicker>("Due").SelectedDate);
            Assert.True(string.IsNullOrEmpty(Named<CalendarDatePicker>("Due").Text));
            Assert.DoesNotContain("active", Named<Button>("DueNextMonday").Classes);

            var cleared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Store.Todos.Single().Due == null) cleared.TrySetResult(); };
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存")));
            await cleared.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Null((await new FocusTodoStoreRepository(paths).ReadAsync()).Todos.Single().Due);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(2026, 12, 30, "2027-01-04")] // Wednesday -> next Monday
    [InlineData(2027, 1, 3, "2027-01-04")]   // Sunday -> next Monday (tomorrow)
    public void DueDateNextMondayPresetComputesUpcomingMondayAcrossWeekdays(int year, int month, int day, string expected)
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(year, month, day, 9, 0, 0, TimeSpan.FromHours(8)));
        clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"));
        var vm = new MainViewModel(paths, clock);
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("AddButton")!);
            window.UpdateLayout();
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DueNextMonday"));
            window.UpdateLayout();
            Assert.Equal(expected, view.GetVisualDescendants().OfType<CalendarDatePicker>().Single(p => p.Name == "Due").Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DueDatePickerSavesAndRoundTripsWithNodeCliAndRejectsInvalidManualInput()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(8)));
        clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("cli-due", "跨端日期测试", 1) { Due = "2026-12-30" });
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            EditFromMenu(window, view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "跨端日期测试"));
            window.UpdateLayout();

            var picker = view.GetVisualDescendants().OfType<CalendarDatePicker>().Single(p => p.Name == "Due");
            var innerBox = picker.GetVisualDescendants().OfType<TextBox>().Single();
            var saveBtn = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存"));

            // 1. Invalid manual input + Ctrl+Enter is rejected without closing or mutating store.
            innerBox.Focus();
            innerBox.Text = "2026-02-30";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(view.FindControl<Border>("Overlay")!.IsVisible);
            Assert.Contains("YYYY-MM-DD", view.FindControl<TextBlock>("ToastText")!.Text);
            Assert.Equal("2026-12-30", vm.Store.Todos.Single().Due);

            // 2. Invalid manual input + clicking Save (triggers LostFocus / DateValidationError) is also rejected, never silently wiped!
            innerBox.Focus();
            innerBox.Text = "not-a-date";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Click(window, saveBtn);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(view.FindControl<Border>("Overlay")!.IsVisible);
            Assert.Contains("YYYY-MM-DD", view.FindControl<TextBlock>("ToastText")!.Text);
            Assert.Equal("2026-12-30", vm.Store.Todos.Single().Due);

            // 3. Picking a valid date via CalendarDatePicker SelectedDate saves cleanly and is readable by Node CLI.
            picker.SelectedDate = new DateTime(2027, 1, 15);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Store.Todos.Single().Due == "2027-01-15") saved.TrySetResult(); };
            Click(window, saveBtn);
            await saved.Task.WaitAsync(TimeSpan.FromSeconds(4));

            var listJson = await NodeInteropTests.RunCliAsync(paths.Directory, "list");
            Assert.Equal("2027-01-15", (string?)listJson["todos"]![0]!["due"]);

            // Node CLI updates due -> Desktop reads it back cleanly in the picker.
            await NodeInteropTests.RunCliAsync(paths.Directory, "update", "TODO-1", "--due", "2027-02-14");
            await vm.RefreshAsync();
            window.UpdateLayout();
            EditFromMenu(window, view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "跨端日期测试"));
            window.UpdateLayout();
            var reopened = view.GetVisualDescendants().OfType<CalendarDatePicker>().Single(p => p.Name == "Due");
            Assert.Equal(new DateTime(2027, 2, 14), reopened.SelectedDate?.Date);
            Assert.Equal("2027-02-14", reopened.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task OpeningDatePickerCalendarInDrawerBlocksAutoCollapseAndEscClosesCalendarFirst()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(8)));
        clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("t1", "抽屉日历防误收", 1));
        using var drawer = new DrawerStateMachine(clock);
        drawer.Enter();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 420, Height = 780 };
        window.Show();
        try
        {
            window.UpdateLayout();

            // 1. Direct test without Modal Overlay: CompletionBanner's CalendarDatePicker blocks drawer auto-collapse.
            vm.Query = vm.Query with { Completed = DoneRange.Custom };
            window.UpdateLayout();
            var bannerFrom = view.FindControl<StackPanel>("Banner")!
                .GetVisualDescendants().OfType<CalendarDatePicker>().First();
            bannerFrom.IsDropDownOpen = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(bannerFrom.IsDropDownOpen);

            drawer.Leave();
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(DrawerState.Expanded, drawer.State);

            bannerFrom.IsDropDownOpen = false;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            clock.Advance(TimeSpan.FromMilliseconds(350));
            Assert.Equal(DrawerState.Collapsed, drawer.State);

            // 2. Edit dialog in 420px drawer: opening CalendarDatePicker keeps popup within drawer width,
            //    Escape closes only the calendar dropdown first, second Escape closes the modal and lets drawer collapse.
            drawer.Enter();
            vm.Query = new();
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("AddButton")!);
            window.UpdateLayout();
            var duePicker = view.GetVisualDescendants().OfType<CalendarDatePicker>().Single(p => p.Name == "Due");
            duePicker.IsDropDownOpen = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(duePicker.IsDropDownOpen);

            drawer.Leave();
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(DrawerState.Expanded, drawer.State);

            // First Escape closes calendar dropdown while keeping Edit modal open.
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(duePicker.IsDropDownOpen);
            Assert.True(view.FindControl<Border>("Overlay")!.IsVisible);

            // Second Escape closes Edit modal; drawer collapses after delay (no leaked popup counter).
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(view.FindControl<Border>("Overlay")!.IsVisible);
            clock.Advance(TimeSpan.FromMilliseconds(350));
            Assert.Equal(DrawerState.Collapsed, drawer.State);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FilterDialogCustomCompletedRangeUsesCalendarDatePickers()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(8)));
        clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("d1", "区间内完成", 1).WithDone(true,
            new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds()));
        await vm.AddAsync(new Todo("d2", "区间外完成", 2).WithDone(true,
            new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds()));

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("Filter")!);
            window.UpdateLayout();
            var rangeCombo = view.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => c.ItemsSource is string[] arr && arr.Contains("自定义"));
            rangeCombo.SelectedIndex = (int)DoneRange.Custom;
            window.UpdateLayout();

            var fromPicker = view.GetVisualDescendants().OfType<CalendarDatePicker>().Single(p => p.Name == "FilterFrom");
            var toPicker = view.GetVisualDescendants().OfType<CalendarDatePicker>().Single(p => p.Name == "FilterTo");
            fromPicker.SelectedDate = new DateTime(2026, 12, 18);
            toPicker.SelectedDate = new DateTime(2026, 12, 22);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "应用")));
            window.UpdateLayout();

            Assert.Equal(DoneRange.Custom, vm.Query.Completed);
            Assert.Equal(new DateOnly(2026, 12, 18), vm.Query.From);
            Assert.Equal(new DateOnly(2026, 12, 22), vm.Query.To);
            Assert.Equal("d1", Assert.Single(vm.Completed).Id);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task EditingOtherFieldsPreservesUnparseableLegacyDueUntilExplicitlyCleared()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(8)));
        clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"));
        await File.WriteAllTextAsync(paths.StoreFile, """
            {
              "schemaVersion": 1,
              "lists": [{ "id": "default", "title": "Focus Todo" }],
              "todos": [
                { "id": "legacy-due", "text": "历史到期日待办", "createdAt": 1, "due": "2026-02-30" }
              ]
            }
            """);

        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        Assert.Equal("2026-02-30", vm.Store.Todos.Single().Due);

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            void OpenEdit(string titleText)
            {
                window.UpdateLayout();
                var title = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == titleText);
                EditFromMenu(window, title);
                window.UpdateLayout();
            }

            // 1. Open edit dialog, do not touch due date, edit title and save -> legacy "2026-02-30" stays intact.
            OpenEdit("历史到期日待办");
            var editor = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
            editor.Text = "历史到期日待办（已改标题）";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var titleSaved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) =>
            {
                if (vm.Store.Todos.Single().Text == "历史到期日待办（已改标题）") titleSaved.TrySetResult();
            };
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存")));
            await titleSaved.Task.WaitAsync(TimeSpan.FromSeconds(4));

            var afterTitleEdit = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.Equal("历史到期日待办（已改标题）", afterTitleEdit.Todos.Single().Text);
            Assert.Equal("2026-02-30", afterTitleEdit.Todos.Single().Due);

            // 2. Reopen edit dialog, explicitly click "清除", save -> due is cleared on disk.
            OpenEdit("历史到期日待办（已改标题）");
            var clearBtn = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DueClear");
            Assert.True(clearBtn.IsEnabled);
            Click(window, clearBtn);
            window.UpdateLayout();

            var dueCleared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) =>
            {
                if (vm.Store.Todos.Single().Due == null) dueCleared.TrySetResult();
            };
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存")));
            await dueCleared.Task.WaitAsync(TimeSpan.FromSeconds(4));

            var afterClear = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.Null(afterClear.Todos.Single().Due);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task HeadlessGripDragStaysStableOnRepeatedScreenCoordinatesAndClampsPastRightEdge()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("expanded");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();
        Assert.Equal(420, shell.Main.Width);

        var screen = shell.Main.Screens.Primary!;
        var area = screen.WorkingArea;
        var scale = screen.Scaling > 0 && double.IsFinite(screen.Scaling) ? screen.Scaling : 1.0;

        Point LocalForScreenX(int screenX) => new((screenX - shell.Main.Position.X) / scale, 120);

        // Grab left-edge grip at local x = 3 DIP.
        shell.Main.MouseMove(new Point(3, 120));
        shell.Main.MouseDown(new Point(3, 120), MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // Drag to screenX = area.Right - 480*scale (e.g., 1440 on 1920@1.0x -> width = 483 DIP).
        var targetScreenX = area.Right - (int)Math.Round(480 * scale);
        shell.Main.MouseMove(LocalForScreenX(targetScreenX), RawInputModifiers.LeftMouseButton);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(483, shell.Main.Width);

        // Repeating the exact same screen coordinate (recomputed against the moved window) must stay at 483, never jump back to 420.
        shell.Main.MouseMove(LocalForScreenX(targetScreenX), RawInputModifiers.LeftMouseButton);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(483, shell.Main.Width);

        // Sweeping right past the working area right edge (negative target width) must clamp to 360, never bounce back to 420.
        var pastRightEdgeX = area.Right + (int)Math.Round(80 * scale);
        shell.Main.MouseMove(LocalForScreenX(pastRightEdgeX), RawInputModifiers.LeftMouseButton);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(360, shell.Main.Width);

        shell.Main.MouseUp(LocalForScreenX(pastRightEdgeX), MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        await shell.FlushAsync();

        Assert.Equal(360, shell.Main.Width);
        Assert.Equal(360, (await new DesktopSettingsStore(paths).ReadAsync()).DrawerWidth);

        // Direct non-positive interactive resize also clamps to 360 rather than jumping to default 420.
        shell.ResizeDrawer(0);
        Assert.Equal(360, shell.Main.Width);
        shell.ResizeDrawer(-120);
        Assert.Equal(360, shell.Main.Width);
        await shell.FlushAsync();
        Assert.Equal(360, (await new DesktopSettingsStore(paths).ReadAsync()).DrawerWidth);
    }

    [AvaloniaFact]
    public async Task DueDateCalendarDisplaysChineseMonthAndWeekdayHeadersUnderEnglishCulture()
    {
        var originalCulture = System.Globalization.CultureInfo.CurrentCulture;
        var originalUiCulture = System.Globalization.CultureInfo.CurrentUICulture;
        var enUs = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        System.Globalization.CultureInfo.CurrentCulture = enUs;
        System.Globalization.CultureInfo.CurrentUICulture = enUs;
        try
        {
            var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
                new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(8)));
            clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"));
            var vm = new MainViewModel(paths, clock);
            await vm.AddAsync(new Todo("en-due", "英文区域日历检查", 1) { Due = "2026-12-28" });

            using var drawer = new DrawerStateMachine(clock);
            drawer.ShowDesktop();
            var view = new MainView(vm, drawer);
            var window = new Window { Content = view, Width = 1140, Height = 740 };
            window.Show();
            try
            {
                window.UpdateLayout();
                EditFromMenu(window, view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "英文区域日历检查"));
                window.UpdateLayout();

                var picker = view.GetVisualDescendants().OfType<CalendarDatePicker>().Single(p => p.Name == "Due");
                Assert.Equal("2026-12-28", picker.Text);

                picker.IsDropDownOpen = true;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(picker.IsDropDownOpen);

                var popup = picker.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
                var calendar = popup.Child?.GetVisualDescendants().OfType<Avalonia.Controls.Calendar>().FirstOrDefault()
                    ?? Assert.IsType<Avalonia.Controls.Calendar>(popup.Child);
                calendar.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();

                var calendarItem = calendar.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.CalendarItem>().Single();
                var headerBtn = calendarItem.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_HeaderButton");
                var prevBtn = calendarItem.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_PreviousButton");
                var nextBtn = calendarItem.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_NextButton");
                var monthView = calendarItem.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "PART_MonthView");
                var yearView = calendarItem.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "PART_YearView");

                string[] expectedMonths = ["1月", "2月", "3月", "4月", "5月", "6月", "7月", "8月", "9月", "10月", "11月", "12月"];

                string[] ReadYearMonthLabels() => yearView.Children
                    .OfType<Avalonia.Controls.Primitives.CalendarButton>()
                    .OrderBy(Grid.GetRow).ThenBy(Grid.GetColumn)
                    .Select(b => b.Content?.ToString() ?? "")
                    .ToArray();

                void AssertChineseMonths()
                {
                    var labels = ReadYearMonthLabels();
                    Assert.Equal(expectedMonths, labels);
                    Assert.DoesNotContain(labels, l => l.Contains("Jan", StringComparison.OrdinalIgnoreCase)
                        || l.Contains("Feb", StringComparison.OrdinalIgnoreCase));
                }

                void ClickInCalendar(Control target)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    calendar.UpdateLayout();
                    var topLevel = TopLevel.GetTopLevel(target)!;
                    topLevel.UpdateLayout();
                    var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), topLevel)!.Value;
                    topLevel.MouseMove(at);
                    topLevel.MouseDown(at, MouseButton.Left);
                    topLevel.MouseUp(at, MouseButton.Left);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    calendar.UpdateLayout();
                }

                var headerText = headerBtn.Content?.ToString() ?? "";
                Assert.Equal("2026年12月", headerText);
                Assert.DoesNotContain("December", headerText, StringComparison.OrdinalIgnoreCase);

                var weekdayHeaders = monthView.Children
                    .Where(c => Grid.GetRow(c) == 0)
                    .OrderBy(Grid.GetColumn)
                    .Select(c => (c as TextBlock)?.Text ?? c.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text ?? c.DataContext?.ToString() ?? "")
                    .ToArray();
                Assert.Equal(["一", "二", "三", "四", "五", "六", "日"], weekdayHeaders);

                // Navigating to next month also stays localized in zh-CN.
                ClickInCalendar(nextBtn);
                Assert.Equal("2027年1月", headerBtn.Content?.ToString());

                // Switching to year view renders Chinese month labels (1月..12月) instead of Jan..Dec.
                ClickInCalendar(headerBtn);
                Assert.Equal(CalendarMode.Year, calendar.DisplayMode);
                Assert.Equal("2027", headerBtn.Content?.ToString());
                AssertChineseMonths();

                // Clicking next arrow in year view (2027 -> 2028) keeps all 12 months localized in zh-CN.
                ClickInCalendar(nextBtn);
                Assert.Equal(CalendarMode.Year, calendar.DisplayMode);
                Assert.Equal("2028", headerBtn.Content?.ToString());
                AssertChineseMonths();

                // Clicking previous arrow in year view (2028 -> 2027) also keeps all 12 months localized in zh-CN.
                ClickInCalendar(prevBtn);
                Assert.Equal(CalendarMode.Year, calendar.DisplayMode);
                Assert.Equal("2027", headerBtn.Content?.ToString());
                AssertChineseMonths();

                // Keyboard and mouse-wheel navigation in year view also preserve Chinese month labels.
                var popupTopLevel = TopLevel.GetTopLevel(calendar)!;
                calendar.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.PageDown, Source = calendar });
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                calendar.UpdateLayout();
                Assert.Equal("2028", headerBtn.Content?.ToString());
                AssertChineseMonths();

                // Same-year keyboard arrow navigation also triggers UpdateYearMode without changing header text.
                calendar.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right, Source = calendar });
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                calendar.UpdateLayout();
                Assert.Equal("2028", headerBtn.Content?.ToString());
                AssertChineseMonths();

                // Mouse-wheel navigation in year view (2028-02 wheel up -> 2027-10) also keeps Chinese month labels.
                var yearViewCenter = yearView.TranslatePoint(new Point(yearView.Bounds.Width / 2, yearView.Bounds.Height / 2), popupTopLevel)!.Value;
                popupTopLevel.MouseWheel(yearViewCenter, new Vector(0, 1));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                calendar.UpdateLayout();
                Assert.Equal(CalendarMode.Year, calendar.DisplayMode);
                Assert.Equal("2027", headerBtn.Content?.ToString());
                AssertChineseMonths();

                // Switching to decade view preserves numeric year labels instead of overwriting with month names.
                ClickInCalendar(headerBtn);
                Assert.Equal(CalendarMode.Decade, calendar.DisplayMode);
                var decadeLabels = ReadYearMonthLabels();
                Assert.All(decadeLabels, label => Assert.Matches(@"^\d{4}$", label));

                // Clicking 2027 returns to year view with Chinese months, then picking 2月 -> day 18 saves yyyy-MM-dd.
                var year2027Btn = yearView.Children.OfType<Avalonia.Controls.Primitives.CalendarButton>()
                    .Single(b => Equals(b.Content?.ToString(), "2027"));
                ClickInCalendar(year2027Btn);
                Assert.Equal(CalendarMode.Year, calendar.DisplayMode);
                Assert.Equal("2027", headerBtn.Content?.ToString());
                AssertChineseMonths();

                var febBtn = yearView.Children.OfType<Avalonia.Controls.Primitives.CalendarButton>()
                    .Single(b => Equals(b.Content?.ToString(), "2月"));
                ClickInCalendar(febBtn);
                Assert.Equal(CalendarMode.Month, calendar.DisplayMode);
                Assert.Equal("2027年2月", headerBtn.Content?.ToString());

                var day18Btn = monthView.Children.OfType<Avalonia.Controls.Primitives.CalendarDayButton>()
                    .Single(b => b.DataContext is DateTime d && d == new DateTime(2027, 2, 18));
                ClickInCalendar(day18Btn);
                Assert.Equal(new DateTime(2027, 2, 18), picker.SelectedDate?.Date);
                Assert.Equal("2027-02-18", picker.Text);
                var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.PropertyChanged += (_, _) => { if (vm.Store.Todos.Single().Due == "2027-02-18") saved.TrySetResult(); };
                Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存")));
                await saved.Task.WaitAsync(TimeSpan.FromSeconds(4));
                Assert.Equal("2027-02-18", (await new FocusTodoStoreRepository(paths).ReadAsync()).Todos.Single().Due);
            }
            finally { window.Close(); }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = originalCulture;
            System.Globalization.CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [AvaloniaFact]
    public async Task EdgeHandleRemainsSlimRightAlignedAndNeverBloatsAcrossRepeatedCycles()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        await vm.AddAsync(new Todo("n1", "待回应") { BotItem = new("Shirley", 1) { Status = "needs_you" } });
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("drawer");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var pill = Assert.IsType<Border>(shell.Edge.Content);
        Assert.Equal("EdgeHandlePill", pill.Name);
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Right, pill.HorizontalAlignment);
        Assert.Equal(new CornerRadius(6, 0, 0, 6), pill.CornerRadius);
        Assert.Equal(DrawerShell.EdgeHandleRestWidth, shell.Edge.Width);
        Assert.Equal(DrawerShell.EdgeHandleRestWidth, pill.Width);
        Assert.Equal(DrawerShell.EdgeHandleHeight, shell.Edge.Height);
        Assert.Equal(1, shell.Edge.MinWidth);
        Assert.Equal(DrawerShell.EdgeHandleRestWidth, shell.Edge.MaxWidth);

        // Hover widens cleanly to hover width and stays flush right.
        shell.SetEdgeHovered(true);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(DrawerShell.EdgeHandleHoverWidth, shell.Edge.Width);
        Assert.Equal(DrawerShell.EdgeHandleHoverWidth, pill.Width);
        Assert.Equal(DrawerShell.EdgeHandleHoverHeight, shell.Edge.Height);

        // Leaving hover shrinks right back to slim resting width.
        shell.SetEdgeHovered(false);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(DrawerShell.EdgeHandleRestWidth, shell.Edge.Width);
        Assert.Equal(DrawerShell.EdgeHandleRestWidth, pill.Width);

        // Repeated drawer <-> desktop <-> collapsed transitions keep Edge slim and right-aligned.
        var area = shell.Edge.Screens.Primary!.WorkingArea;
        for (int i = 0; i < 4; i++)
        {
            drawer.ShowDrawer();
            Assert.False(shell.Edge.IsVisible);
            drawer.ShowDesktop();
            Assert.False(shell.Edge.IsVisible);
            drawer.ShowDrawer();
            drawer.ToggleVisibility();
            clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.CollapseDurationMs));
            shell.StepSlideAnimation();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.True(shell.Edge.IsVisible);
            Assert.Equal(DrawerShell.EdgeHandleRestWidth, shell.Edge.Width);
            Assert.Equal(DrawerShell.EdgeHandleRestWidth, pill.Width);
            Assert.Equal(DrawerShell.EdgeHandleHeight, shell.Edge.Height);
            Assert.Equal(area.Right, shell.Edge.Position.X + (int)Math.Round(shell.Edge.Width * shell.Edge.Screens.Primary!.Scaling));
        }

        // Hover intent: entering edge expands visually immediately and opens drawer after brief intent delay.
        shell.Edge.MouseMove(new Point(2, 20));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(DrawerShell.EdgeHandleHoverWidth, pill.Width);
        clock.Advance(TimeSpan.FromMilliseconds(DrawerShell.EdgeHoverExpandDelayMs));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(DrawerState.Expanded, drawer.State);
        Assert.False(shell.Edge.IsVisible);
    }

    [AvaloniaFact]
    public async Task EdgeHandleRealignsOnPositionDriftWithoutSizeChangeAndDisposesCleanly()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("drawer");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var screen = shell.Edge.Screens.Primary!;
        var area = screen.WorkingArea;
        var scale = shell.Edge.RenderScaling > 0 && double.IsFinite(shell.Edge.RenderScaling)
            ? shell.Edge.RenderScaling
            : screen.Scaling;
        var restGeo = DrawerShell.ComputeEdgeHandleGeometry(false, area, scale);
        Assert.Equal(restGeo.Position, shell.Edge.Position);

        // Simulate OS suggested rect shifting Edge left by 25 px while keeping identical DIP size (6x68).
        shell.Edge.Position = new PixelPoint(restGeo.Position.X - 25, restGeo.Position.Y);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(DrawerShell.EdgeHandleRestWidth, shell.Edge.Width);
        Assert.Equal(DrawerShell.EdgeHandleHeight, shell.Edge.Height);
        Assert.Equal(restGeo.Position, shell.Edge.Position);
        Assert.Equal(area.Right, shell.Edge.Position.X + restGeo.PhysicalWidth);

        // Same check in hovered state (10x76).
        shell.SetEdgeHovered(true);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var hoverGeo = DrawerShell.ComputeEdgeHandleGeometry(true, area, scale);
        shell.Edge.Position = new PixelPoint(hoverGeo.Position.X - 25, hoverGeo.Position.Y);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(DrawerShell.EdgeHandleHoverWidth, shell.Edge.Width);
        Assert.Equal(DrawerShell.EdgeHandleHoverHeight, shell.Edge.Height);
        Assert.Equal(hoverGeo.Position, shell.Edge.Position);
        Assert.Equal(area.Right, shell.Edge.Position.X + hoverGeo.PhysicalWidth);

        // Queue a deferred realign via drift and dispose immediately before pumping -> must not throw.
        shell.Edge.Position = new PixelPoint(hoverGeo.Position.X - 25, hoverGeo.Position.Y);
        shell.Dispose();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    private static Avalonia.Media.Color CompositeOver(Avalonia.Media.Color fg, Avalonia.Media.Color bg)
    {
        double a = fg.A / 255.0;
        byte Blend(byte f, byte b) => (byte)Math.Round(f * a + b * (1.0 - a));
        return Avalonia.Media.Color.FromRgb(Blend(fg.R, bg.R), Blend(fg.G, bg.G), Blend(fg.B, bg.B));
    }

    private static double RelativeLuminance(Avalonia.Media.Color c)
    {
        static double Channel(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static double ContrastRatio(Avalonia.Media.Color fg, Avalonia.Media.Color bg)
    {
        var opaqueFg = fg.A < 255 ? CompositeOver(fg, bg) : fg;
        double l1 = RelativeLuminance(opaqueFg);
        double l2 = RelativeLuminance(bg);
        if (l1 < l2) (l1, l2) = (l2, l1);
        return (l1 + 0.05) / (l2 + 0.05);
    }

    private static Avalonia.Media.Color EffectiveSurfaceColor(Control control, Avalonia.Media.Color canvasFallback)
    {
        var chain = new Stack<Avalonia.Media.Color>();
        for (Visual? v = control; v != null; v = v.GetVisualParent())
        {
            Avalonia.Media.IBrush? bg = v switch
            {
                Border b => b.Background,
                Avalonia.Controls.Presenters.ContentPresenter cp => cp.Background,
                Panel p => p.Background,
                TextBlock tb => tb.Background,
                TemplatedControl tc when ReferenceEquals(v, control) => tc.Background,
                _ => null
            };
            if (bg is Avalonia.Media.ISolidColorBrush scb && scb.Color.A > 0)
            {
                var c = Avalonia.Media.Color.FromArgb(
                    (byte)Math.Round(scb.Color.A * Math.Clamp(scb.Opacity, 0, 1)),
                    scb.Color.R, scb.Color.G, scb.Color.B);
                chain.Push(c);
                if (c.A == 255) break;
            }
        }
        var resolved = canvasFallback;
        while (chain.Count > 0) resolved = CompositeOver(chain.Pop(), resolved);
        return resolved;
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task PlainAndRichNeedsYouTooltipsMaintainHighWcagContrastInBothThemes(string theme)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.SaveSettingsAsync(vm.Settings with { Theme = theme });
        await vm.AddAsync(new Todo("t1", "审查 Tooltip 对比度")
        {
            Bot = new("Shirley"),
            BotItem = new("Shirley", 408)
            {
                Status = "needs_you",
                Title = "确认视觉方案",
                Summary = "确认深浅两套主题的悬浮卡可读性",
                Detail = "确认深浅两套主题的悬浮卡可读性\n\nA 静墨清单（推荐）\nB 双栏工作台"
            }
        });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var canvasColor = theme == "light"
                ? Avalonia.Media.Color.Parse("#FFFFFF")
                : Avalonia.Media.Color.Parse("#121419");

            // 1. Plain string ToolTip (toolbar Filter button)
            var filterBtn = view.FindControl<Button>("Filter")!;
            Assert.IsType<string>(ToolTip.GetTip(filterBtn));
            ToolTip.SetIsOpen(filterBtn, true);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            try
            {
                var tipHost = window.GetVisualDescendants().OfType<ToolTip>()
                    .FirstOrDefault(t => t.IsVisible && Equals(t.Content, ToolTip.GetTip(filterBtn)))
                    ?? throw new InvalidOperationException("Expected live visible ToolTip instance on Filter button.");
                var tipBg = EffectiveSurfaceColor(tipHost, canvasColor);
                var tipFgBrush = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(tipHost.Foreground);
                var tipFg = tipFgBrush.Color;
                Assert.NotEqual(tipBg, tipFg);
                double plainRatio = ContrastRatio(tipFg, tipBg);
                Assert.True(plainRatio >= 4.5,
                    $"Plain ToolTip ({theme}) contrast {plainRatio:F2}:1 < 4.5:1 (fg={tipFg}, bg={tipBg})");

                // Also verify the actual rendered TextBlock inside the plain ToolTip
                var innerText = tipHost.GetVisualDescendants().OfType<TextBlock>()
                    .FirstOrDefault(tb => !string.IsNullOrWhiteSpace(tb.Text));
                Assert.NotNull(innerText);
                var textFg = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(innerText.Foreground).Color;
                var textBg = EffectiveSurfaceColor(innerText, tipBg);
                double textRatio = ContrastRatio(textFg, textBg);
                Assert.True(textRatio >= 4.5,
                    $"Plain ToolTip TextBlock ({theme}) contrast {textRatio:F2}:1 < 4.5:1 (fg={textFg}, bg={textBg})");
            }
            finally
            {
                ToolTip.SetIsOpen(filterBtn, false);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }

            // 2. Rich Needs you ToolTip card: every single visible TextBlock must exceed 4.5:1 contrast.
            var needsBtn = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Classes.Contains("needs-you-strip"));
            ToolTip.SetIsOpen(needsBtn, true);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            try
            {
                var tipContent = Assert.IsAssignableFrom<Control>(ToolTip.GetTip(needsBtn));
                var richHost = Assert.IsType<ToolTip>(tipContent.FindAncestorOfType<ToolTip>());
                var richBg = EffectiveSurfaceColor(richHost, canvasColor);
                var allTexts = richHost.GetVisualDescendants().OfType<TextBlock>()
                    .Where(tb => tb.IsVisible && !string.IsNullOrWhiteSpace(tb.Text))
                    .ToList();
                Assert.True(allTexts.Count >= 5, $"Expected rich Needs you tooltip text blocks, got {allTexts.Count}");
                foreach (var tb in allTexts)
                {
                    var fg = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(tb.Foreground).Color;
                    var bg = EffectiveSurfaceColor(tb, richBg);
                    double ratio = ContrastRatio(fg, bg);
                    Assert.True(ratio >= 4.5,
                        $"Rich ToolTip text '{tb.Text}' ({theme}) contrast {ratio:F2}:1 < 4.5:1 (fg={fg}, bg={bg})");
                }
            }
            finally
            {
                ToolTip.SetIsOpen(needsBtn, false);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task PrioritySelectorsRenderDistinctSemanticColorsInEditFilterAndCardMenu(string theme)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.SaveSettingsAsync(vm.Settings with { Theme = theme });
        await vm.AddAsync(new Todo("p-item", "优先级语义测试", 1) { Priority = "low" });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var canvasColor = theme == "light"
                ? Avalonia.Media.Color.Parse("#FFFFFF")
                : Avalonia.Media.Color.Parse("#121419");

            // 1. Edit dialog PriorityChoice: 5 distinct semantic colors in dropdown AND retained when closed.
            Click(window, view.FindControl<Button>("AddButton")!);
            window.UpdateLayout();
            var editCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "PriorityChoice");
            editCombo.IsDropDownOpen = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var popup = editCombo.GetVisualDescendants().OfType<Popup>().First(p => p.Name == "PART_Popup");
            var dropdownItems = popup.Child!.GetVisualDescendants().OfType<ComboBoxItem>().ToList();
            Assert.Equal(5, dropdownItems.Count);

            var expectedLabels = new[] { "紧急", "高", "中", "低", "无优先级" };
            var colorsByLabel = new Dictionary<string, Avalonia.Media.Color>();
            for (int i = 0; i < expectedLabels.Length; i++)
            {
                var labelBlock = dropdownItems[i].GetVisualDescendants().OfType<TextBlock>()
                    .Single(tb => tb.Text == expectedLabels[i]);
                var indicator = dropdownItems[i].GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().FirstOrDefault();
                Assert.NotNull(indicator);
                var fg = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(labelBlock.Foreground).Color;
                var bg = EffectiveSurfaceColor(labelBlock, canvasColor);
                double ratio = ContrastRatio(fg, bg);
                Assert.True(ratio >= 4.5,
                    $"Priority item '{expectedLabels[i]}' ({theme}) contrast {ratio:F2}:1 < 4.5:1 (fg={fg}, bg={bg})");
                colorsByLabel[expectedLabels[i]] = fg;
            }
            Assert.Equal(5, colorsByLabel.Values.Distinct().Count());

            // Select "高" and close dropdown -> closed selector keeps "高" with its exact semantic color.
            editCombo.SelectedIndex = 1;
            editCombo.IsDropDownOpen = false;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var closedLabel = editCombo.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Text == "高");
            var closedFg = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(closedLabel.Foreground).Color;
            Assert.Equal(colorsByLabel["高"], closedFg);

            // Save todo with "中" priority and verify store.json persistence.
            editCombo.SelectedIndex = 2; // medium
            var editorBox = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
            editorBox.Text = "中优新任务";
            var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Store.Todos.Any(t => t.Text == "中优新任务")) saved.TrySetResult(); };
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存")));
            await saved.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var diskStore = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.Equal("medium", diskStore.Todos.Single(t => t.Text == "中优新任务").Priority);

            // 2. Filter dialog FilterPriorityChoice: distinct semantic colors + filters cleanly.
            Click(window, view.FindControl<Button>("Filter")!);
            window.UpdateLayout();
            var filterCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "FilterPriorityChoice");
            filterCombo.IsDropDownOpen = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var filterPopup = filterCombo.GetVisualDescendants().OfType<Popup>().First(p => p.Name == "PART_Popup");
            var filterItems = filterPopup.Child!.GetVisualDescendants().OfType<ComboBoxItem>().ToList();
            Assert.Equal(6, filterItems.Count);
            foreach (var label in new[] { "紧急", "高", "中", "低" })
            {
                var tb = filterItems.SelectMany(ci => ci.GetVisualDescendants().OfType<TextBlock>())
                    .Single(t => t.Text == label);
                var fg = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(tb.Foreground).Color;
                Assert.Equal(colorsByLabel[label], fg);
            }
            filterCombo.SelectedIndex = 4; // low
            filterCombo.IsDropDownOpen = false;
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "应用")));
            window.UpdateLayout();
            Assert.Equal("low", vm.Query.Priority);
            Assert.Equal("p-item", Assert.Single(vm.Open).Id);

            // 3. Card "..." menu includes semantic "优先级" submenu and persists updates.
            var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var priSubmenu = menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "优先级"));
            var subItems = priSubmenu.Items.OfType<MenuItem>().ToList();
            Assert.Equal(5, subItems.Count);
            var subColors = subItems.Select(mi => Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(mi.Foreground).Color).ToList();
            Assert.Equal(5, subColors.Distinct().Count());
            var highSub = subItems.Single(mi => Equals(mi.Header, "高"));
            var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Store.Todos.Single(t => t.Id == "p-item").Priority == "high") updated.TrySetResult(); };
            highSub.RaiseEvent(new(MenuItem.ClickEvent));
            menu.Hide();
            await updated.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal("high", (await new FocusTodoStoreRepository(paths).ReadAsync()).Todos.Single(t => t.Id == "p-item").Priority);
        }
        finally { window.Close(); }
    }

    private static Avalonia.Media.Color SolidColor(Avalonia.Media.IBrush? brush) =>
        Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(brush).Color;

    private static void AssertPriorityChipVisuals(
        Control container,
        string label,
        string expectedInkHex,
        string expectedDotHex,
        string? expectedBgHex,
        string? expectedBorderHex,
        bool hollowDot,
        bool urgentHalo,
        Avalonia.Media.Color canvasFallback,
        string context)
    {
        var labelBlock = container.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Text == label);
        var actualFg = SolidColor(labelBlock.Foreground);
        var expectedInk = Avalonia.Media.Color.Parse(expectedInkHex);
        Assert.True(actualFg == expectedInk,
            $"{context} '{label}' ink mismatch: expected {expectedInk}, got {actualFg}");

        var effectiveBg = EffectiveSurfaceColor(labelBlock, canvasFallback);
        double ratio = ContrastRatio(actualFg, effectiveBg);
        Assert.True(ratio >= 4.5,
            $"{context} '{label}' contrast {ratio:F2}:1 < 4.5:1 (fg={actualFg}, bg={effectiveBg})");

        var dot = container.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single();
        var expectedDot = Avalonia.Media.Color.Parse(expectedDotHex);
        if (hollowDot)
        {
            Assert.Equal(expectedDot, SolidColor(dot.Stroke));
        }
        else
        {
            Assert.Equal(expectedDot, SolidColor(dot.Fill));
            var chipBorder = labelBlock.FindAncestorOfType<Border>()!;
            Assert.Equal(Avalonia.Media.Color.Parse(expectedBgHex!), SolidColor(chipBorder.Background));
            Assert.Equal(Avalonia.Media.Color.Parse(expectedBorderHex!), SolidColor(chipBorder.BorderBrush));
            if (urgentHalo)
            {
                var haloBorder = dot.FindAncestorOfType<Border>()!;
                Assert.NotSame(chipBorder, haloBorder);
                Assert.Equal(Avalonia.Media.Color.Parse(expectedBgHex!), SolidColor(haloBorder.Background));
            }
        }
    }

    [AvaloniaFact]
    public async Task OpenPrioritySelectorsAndCardMenuUpdateColorsLiveWhenThemeTogglesBothWays()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.SaveSettingsAsync(vm.Settings with { Theme = "dark" });
        await vm.AddAsync(new Todo("p-live", "实时切换主题测试", 1) { Priority = "urgent" });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            void Pump()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }

            async Task ToggleThemeAndPumpAsync(ThemeVariant expected)
            {
                await view.ToggleThemeAsync();
                Pump();
                Assert.Equal(expected, view.ActualThemeVariant);
            }

            static Avalonia.Media.Color CanvasFor(ThemeVariant theme) =>
                theme == ThemeVariant.Light
                    ? Avalonia.Media.Color.Parse("#FFFFFF")
                    : Avalonia.Media.Color.Parse("#121419");

            var darkSpecs = new (string Label, string Ink, string Dot, string? Bg, string? Border, bool Hollow, bool Halo)[]
            {
                ("紧急", "#FE9393", "#EF4444", "#24EF4444", "#55EF4444", false, true),
                ("高", "#FB923C", "#F97316", "#22F97316", "#52F97316", false, false),
                ("中", "#FBBF24", "#F59E0B", "#20F59E0B", "#4DF59E0B", false, false),
                ("低", "#75B2FA", "#3B82F6", "#203B82F6", "#4D3B82F6", false, false),
                ("无优先级", "#9BA3B4", "#666E80", null, null, true, false),
            };
            var lightSpecs = new (string Label, string Ink, string Dot, string? Bg, string? Border, bool Hollow, bool Halo)[]
            {
                ("紧急", "#B91C1C", "#EF4444", "#14DC2626", "#3DDC2626", false, true),
                ("高", "#A43106", "#F97316", "#14EA580C", "#3DEA580C", false, false),
                ("中", "#864904", "#EAB308", "#18F59E0B", "#44D97706", false, false),
                ("低", "#1D4ED8", "#3B82F6", "#122563EB", "#3A2563EB", false, false),
                ("无优先级", "#525C70", "#8C95A6", null, null, true, false),
            };

            Pump();

            // 1. New Todo dialog: select "高", keep dialog open, toggle Dark -> Light -> Dark (collapsed & expanded).
            Click(window, view.FindControl<Button>("AddButton")!);
            Pump();
            var editCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "PriorityChoice");
            editCombo.SelectedIndex = 1; // 高
            Pump();
            AssertPriorityChipVisuals(editCombo, "高", "#FB923C", "#F97316", "#22F97316", "#52F97316",
                false, false, CanvasFor(ThemeVariant.Dark), "Edit collapsed (Dark initial)");

            await ToggleThemeAndPumpAsync(ThemeVariant.Light);
            Assert.True(view.FindControl<Border>("Overlay")!.IsVisible);
            AssertPriorityChipVisuals(editCombo, "高", "#A43106", "#F97316", "#14EA580C", "#3DEA580C",
                false, false, CanvasFor(ThemeVariant.Light), "Edit collapsed (after Dark->Light)");

            // Open dropdown in Light, verify all 5 items, then toggle Light -> Dark while dropdown stays open.
            editCombo.IsDropDownOpen = true;
            Pump();
            var editPopup = editCombo.GetVisualDescendants().OfType<Popup>().First(p => p.Name == "PART_Popup");
            var editItems = editPopup.Child!.GetVisualDescendants().OfType<ComboBoxItem>().ToList();
            Assert.Equal(5, editItems.Count);
            for (int i = 0; i < lightSpecs.Length; i++)
            {
                var s = lightSpecs[i];
                AssertPriorityChipVisuals(editItems[i], s.Label, s.Ink, s.Dot, s.Bg, s.Border,
                    s.Hollow, s.Halo, CanvasFor(ThemeVariant.Light), "Edit dropdown (Light)");
            }

            await ToggleThemeAndPumpAsync(ThemeVariant.Dark);
            Assert.True(editCombo.IsDropDownOpen);
            for (int i = 0; i < darkSpecs.Length; i++)
            {
                var s = darkSpecs[i];
                AssertPriorityChipVisuals(editItems[i], s.Label, s.Ink, s.Dot, s.Bg, s.Border,
                    s.Hollow, s.Halo, CanvasFor(ThemeVariant.Dark), "Edit dropdown (after Light->Dark)");
            }
            editCombo.IsDropDownOpen = false;
            Pump();
            AssertPriorityChipVisuals(editCombo, "高", "#FB923C", "#F97316", "#22F97316", "#52F97316",
                false, false, CanvasFor(ThemeVariant.Dark), "Edit collapsed (after Light->Dark)");

            Click(window, view.FindControl<Button>("DialogClose")!);
            Pump();

            // 2. Edit existing "urgent" todo: verify urgent halo + chip live-update Dark -> Light -> Dark.
            EditFromMenu(window, view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "实时切换主题测试"));
            Pump();
            var existingPri = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "PriorityChoice");
            AssertPriorityChipVisuals(existingPri, "紧急", "#FE9393", "#EF4444", "#24EF4444", "#55EF4444",
                false, true, CanvasFor(ThemeVariant.Dark), "Edit existing urgent (Dark)");
            await ToggleThemeAndPumpAsync(ThemeVariant.Light);
            AssertPriorityChipVisuals(existingPri, "紧急", "#B91C1C", "#EF4444", "#14DC2626", "#3DDC2626",
                false, true, CanvasFor(ThemeVariant.Light), "Edit existing urgent (Dark->Light)");
            await ToggleThemeAndPumpAsync(ThemeVariant.Dark);
            AssertPriorityChipVisuals(existingPri, "紧急", "#FE9393", "#EF4444", "#24EF4444", "#55EF4444",
                false, true, CanvasFor(ThemeVariant.Dark), "Edit existing urgent (Light->Dark)");
            Click(window, view.FindControl<Button>("DialogClose")!);
            Pump();

            // 3. Filter dialog: keep open while toggling Dark -> Light -> Dark (collapsed "中" + all 6 dropdown items).
            Click(window, view.FindControl<Button>("Filter")!);
            Pump();
            var filterCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "FilterPriorityChoice");
            filterCombo.SelectedIndex = 3; // 中
            Pump();
            await ToggleThemeAndPumpAsync(ThemeVariant.Light);
            AssertPriorityChipVisuals(filterCombo, "中", "#864904", "#EAB308", "#18F59E0B", "#44D97706",
                false, false, CanvasFor(ThemeVariant.Light), "Filter collapsed (Dark->Light)");

            filterCombo.IsDropDownOpen = true;
            Pump();
            var filterPopup = filterCombo.GetVisualDescendants().OfType<Popup>().First(p => p.Name == "PART_Popup");
            var filterItems = filterPopup.Child!.GetVisualDescendants().OfType<ComboBoxItem>().ToList();
            Assert.Equal(6, filterItems.Count);
            AssertPriorityChipVisuals(filterItems[0], "全部优先级", "#525C70", "#8C95A6", null, null,
                true, false, CanvasFor(ThemeVariant.Light), "Filter dropdown All (Light)");
            for (int i = 0; i < lightSpecs.Length; i++)
            {
                var s = lightSpecs[i];
                AssertPriorityChipVisuals(filterItems[i + 1], s.Label, s.Ink, s.Dot, s.Bg, s.Border,
                    s.Hollow, s.Halo, CanvasFor(ThemeVariant.Light), "Filter dropdown (Light)");
            }

            await ToggleThemeAndPumpAsync(ThemeVariant.Dark);
            AssertPriorityChipVisuals(filterItems[0], "全部优先级", "#9BA3B4", "#666E80", null, null,
                true, false, CanvasFor(ThemeVariant.Dark), "Filter dropdown All (Light->Dark)");
            for (int i = 0; i < darkSpecs.Length; i++)
            {
                var s = darkSpecs[i];
                AssertPriorityChipVisuals(filterItems[i + 1], s.Label, s.Ink, s.Dot, s.Bg, s.Border,
                    s.Hollow, s.Halo, CanvasFor(ThemeVariant.Dark), "Filter dropdown (Light->Dark)");
            }
            filterCombo.IsDropDownOpen = false;
            Click(window, view.FindControl<Button>("DialogClose")!);
            Pump();

            // 4. Card "..." priority submenu: keep open while toggling Dark -> Light -> Dark.
            var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var presenter = AssertOpenMenuFlyoutPresenter(window, menu);
            var priSubmenu = presenter.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "优先级"));
            priSubmenu.IsSubMenuOpen = true;
            Pump();

            void AssertSubmenuTheme(
                (string Label, string Ink, string Dot, string? Bg, string? Border, bool Hollow, bool Halo)[] specs,
                ThemeVariant theme,
                string ctx)
            {
                var subItems = priSubmenu.Items.OfType<MenuItem>().ToList();
                Assert.Equal(5, subItems.Count);
                var menuBg = theme == ThemeVariant.Light
                    ? Avalonia.Media.Color.Parse("#FFFFFF")
                    : Avalonia.Media.Color.Parse("#1E232E");
                for (int i = 0; i < specs.Length; i++)
                {
                    var s = specs[i];
                    var mi = subItems[i];
                    var fg = SolidColor(mi.Foreground);
                    Assert.True(fg == Avalonia.Media.Color.Parse(s.Ink),
                        $"{ctx} submenu '{s.Label}' fg mismatch: expected {s.Ink}, got {fg}");
                    double ratio = ContrastRatio(fg, EffectiveSurfaceColor(mi, menuBg));
                    Assert.True(ratio >= 4.5, $"{ctx} submenu '{s.Label}' contrast {ratio:F2}:1 < 4.5:1");

                    var icon = Assert.IsAssignableFrom<Control>(mi.Icon);
                    var dot = icon as Avalonia.Controls.Shapes.Ellipse
                        ?? icon.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single();
                    if (s.Hollow)
                        Assert.Equal(Avalonia.Media.Color.Parse(s.Dot), SolidColor(dot.Stroke));
                    else
                        Assert.Equal(Avalonia.Media.Color.Parse(s.Dot), SolidColor(dot.Fill));
                    if (s.Halo)
                    {
                        var halo = Assert.IsType<Border>(icon);
                        Assert.Equal(Avalonia.Media.Color.Parse(s.Bg!), SolidColor(halo.Background));
                    }
                }
            }

            AssertSubmenuTheme(darkSpecs, ThemeVariant.Dark, "Card submenu (Dark initial)");
            // 4a. Live theme variant change while card menu & priority submenu stay visibly open.
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            Pump();
            Assert.True(menu.IsOpen, "Menu should remain open on live RequestedThemeVariant switch");
            AssertSubmenuTheme(lightSpecs, ThemeVariant.Light, "Card submenu (live Dark->Light)");
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            Pump();
            Assert.True(menu.IsOpen, "Menu should remain open on live RequestedThemeVariant switch back");
            AssertSubmenuTheme(darkSpecs, ThemeVariant.Dark, "Card submenu (live Light->Dark)");

            // 4b. ToggleThemeAsync triggers a full MainView.Render(), so the transient card MenuFlyout closes
            // as expected on card rebuild; reopening the card menu renders the new Light theme colors.
            await ToggleThemeAndPumpAsync(ThemeVariant.Light);
            Assert.False(menu.IsOpen);
            var moreLight = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, moreLight);
            var menuLight = Assert.IsType<MenuFlyout>(moreLight.Flyout);
            var presenterLight = AssertOpenMenuFlyoutPresenter(window, menuLight);
            priSubmenu = presenterLight.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "优先级"));
            priSubmenu.IsSubMenuOpen = true;
            Pump();
            AssertSubmenuTheme(lightSpecs, ThemeVariant.Light, "Card submenu reopened after ToggleThemeAsync (Dark->Light)");
            menuLight.Hide();
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task PriorityDropdownStatesIncludingSelectedAndHoveredMeetWcagContrastInBothThemes(string theme)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.SaveSettingsAsync(vm.Settings with { Theme = theme });
        await vm.AddAsync(new Todo("p-contrast", "下拉悬停选中对比度测试", 1) { Priority = "high" });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            void Pump(TopLevel? top = null)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                top?.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }

            var canvasColor = theme == "light"
                ? Avalonia.Media.Color.Parse("#FFFFFF")
                : Avalonia.Media.Color.Parse("#121419");
            var failures = new List<string>();

            void CheckComboStates(ComboBox combo, string[] expectedLabels, string dialogName)
            {
                for (int i = 0; i < expectedLabels.Length; i++)
                {
                    var label = expectedLabels[i];

                    // Collapsed selected state
                    combo.IsDropDownOpen = false;
                    combo.SelectedIndex = i;
                    Pump();
                    var collapsedText = combo.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Text == label);
                    var collapsedFg = SolidColor(collapsedText.Foreground);
                    var collapsedBg = EffectiveSurfaceColor(collapsedText, canvasColor);
                    double collapsedRatio = ContrastRatio(collapsedFg, collapsedBg);
                    if (collapsedRatio < 4.5)
                        failures.Add($"{dialogName} ({theme}) '{label}' collapsed: {collapsedRatio:F2}:1 < 4.5:1 (fg={collapsedFg}, bg={collapsedBg})");

                    // Open dropdown with item i selected
                    combo.IsDropDownOpen = true;
                    Pump();
                    var popup = combo.GetVisualDescendants().OfType<Popup>().First(p => p.Name == "PART_Popup");
                    var items = popup.Child!.GetVisualDescendants().OfType<ComboBoxItem>().ToList();
                    Assert.Equal(expectedLabels.Length, items.Count);

                    var selectedItem = items[i];
                    var topLevel = TopLevel.GetTopLevel(selectedItem)!;
                    Pump(topLevel);
                    Assert.True(selectedItem.IsSelected, $"{dialogName} ({theme}) '{label}' should be selected");

                    // Move pointer away from selectedItem (to a different item) to verify selected (not hovered) and hovered (not selected)
                    int otherIdx = (i + 1) % items.Count;
                    var otherItem = items[otherIdx];
                    var otherPt = otherItem.TranslatePoint(new Point(otherItem.Bounds.Width / 2, otherItem.Bounds.Height / 2), topLevel)!.Value;
                    topLevel.MouseMove(otherPt);
                    Pump(topLevel);
                    Assert.True(selectedItem.IsSelected && !selectedItem.IsPointerOver,
                        $"{dialogName} ({theme}) '{label}' expected IsSelected && !IsPointerOver");
                    Assert.True(!otherItem.IsSelected && otherItem.IsPointerOver,
                        $"{dialogName} ({theme}) '{expectedLabels[otherIdx]}' expected !IsSelected && IsPointerOver");

                    var selText = selectedItem.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Text == label);
                    var selFg = SolidColor(selText.Foreground);
                    var selBg = EffectiveSurfaceColor(selText, canvasColor);
                    double selRatio = ContrastRatio(selFg, selBg);
                    if (selRatio < 4.5)
                        failures.Add($"{dialogName} ({theme}) '{label}' selected: {selRatio:F2}:1 < 4.5:1 (fg={selFg}, bg={selBg})");

                    var hovText = otherItem.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Text == expectedLabels[otherIdx]);
                    var hovFg = SolidColor(hovText.Foreground);
                    var hovBg = EffectiveSurfaceColor(hovText, canvasColor);
                    double hovRatio = ContrastRatio(hovFg, hovBg);
                    if (hovRatio < 4.5)
                        failures.Add($"{dialogName} ({theme}) '{expectedLabels[otherIdx]}' hovered: {hovRatio:F2}:1 < 4.5:1 (fg={hovFg}, bg={hovBg})");

                    // Default state (an item that is neither selected nor hovered)
                    int defaultIdx = (i + 2) % items.Count;
                    var defItem = items[defaultIdx];
                    Assert.True(!defItem.IsSelected && !defItem.IsPointerOver);
                    var defText = defItem.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Text == expectedLabels[defaultIdx]);
                    var defFg = SolidColor(defText.Foreground);
                    var defBg = EffectiveSurfaceColor(defText, canvasColor);
                    double defRatio = ContrastRatio(defFg, defBg);
                    if (defRatio < 4.5)
                        failures.Add($"{dialogName} ({theme}) '{expectedLabels[defaultIdx]}' default: {defRatio:F2}:1 < 4.5:1 (fg={defFg}, bg={defBg})");

                    // Selected + Hovered state (IsSelected && IsPointerOver)
                    var selPt = selectedItem.TranslatePoint(new Point(selectedItem.Bounds.Width / 2, selectedItem.Bounds.Height / 2), topLevel)!.Value;
                    topLevel.MouseMove(selPt);
                    Pump(topLevel);
                    Assert.True(selectedItem.IsSelected && selectedItem.IsPointerOver,
                        $"{dialogName} ({theme}) '{label}' expected IsSelected && IsPointerOver");
                    var presenter = selectedItem.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First();
                    var presenterBg = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(presenter.Background);
                    Assert.True(presenterBg.Color.A > 0,
                        $"{dialogName} ({theme}) '{label}' expected Semi ContentPresenter selected+hovered overlay");

                    var shBg = EffectiveSurfaceColor(selText, canvasColor);
                    double shRatio = ContrastRatio(selFg, shBg);
                    if (shRatio < 4.5)
                        failures.Add($"{dialogName} ({theme}) '{label}' selected+hovered: {shRatio:F2}:1 < 4.5:1 (fg={selFg}, bg={shBg})");
                }
                combo.IsDropDownOpen = false;
                Pump();
            }

            // 1. New/Edit dialog PriorityChoice
            Pump();
            Click(window, view.FindControl<Button>("AddButton")!);
            Pump();
            var editCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "PriorityChoice");
            CheckComboStates(editCombo, ["紧急", "高", "中", "低", "无优先级"], "EditPriorityChoice");
            Click(window, view.FindControl<Button>("DialogClose")!);
            Pump();

            // 2. Filter dialog FilterPriorityChoice
            Click(window, view.FindControl<Button>("Filter")!);
            Pump();
            var filterCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "FilterPriorityChoice");
            CheckComboStates(filterCombo, ["全部优先级", "紧急", "高", "中", "低", "无优先级"], "FilterPriorityChoice");
            Click(window, view.FindControl<Button>("DialogClose")!);
            Pump();

            // 3. Card "..." -> "优先级" submenu (default & pointerover states)
            var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var menuPresenter = AssertOpenMenuFlyoutPresenter(window, menu);
            var priSubmenu = menuPresenter.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "优先级"));
            priSubmenu.IsSubMenuOpen = true;
            Pump();
            try
            {
                var menuFallback = theme == "light"
                    ? Avalonia.Media.Color.Parse("#FFFFFF")
                    : Avalonia.Media.Color.Parse("#1E232E");
                var subItems = priSubmenu.Items.OfType<MenuItem>().ToList();
                Assert.Equal(5, subItems.Count);
                foreach (var sub in subItems)
                {
                    var label = sub.Header?.ToString() ?? "";
                    var subTop = TopLevel.GetTopLevel(sub);
                    Assert.NotNull(subTop);
                    Pump(subTop);
                    Assert.True(sub.Bounds.Width > 0 && sub.Bounds.Height > 0,
                        $"CardPriorityMenu ({theme}) '{label}' submenu item was not laid out");
                    var textBlock = sub.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Text == label);
                    var defFg = SolidColor(textBlock.Foreground);
                    var defBg = EffectiveSurfaceColor(textBlock, menuFallback);
                    double defRatio = ContrastRatio(defFg, defBg);
                    if (defRatio < 4.5)
                        failures.Add($"CardPriorityMenu ({theme}) '{label}' default: {defRatio:F2}:1 < 4.5:1 (fg={defFg}, bg={defBg})");

                    var subPt = sub.TranslatePoint(new Point(sub.Bounds.Width / 2, sub.Bounds.Height / 2), subTop)!.Value;
                    subTop.MouseMove(subPt);
                    Pump(subTop);
                    Assert.True(sub.IsPointerOver, $"CardPriorityMenu ({theme}) '{label}' expected IsPointerOver");
                    var hovFg = SolidColor(textBlock.Foreground);
                    var hovBg = EffectiveSurfaceColor(textBlock, menuFallback);
                    double hovRatio = ContrastRatio(hovFg, hovBg);
                    if (hovRatio < 4.5)
                        failures.Add($"CardPriorityMenu ({theme}) '{label}' hovered: {hovRatio:F2}:1 < 4.5:1 (fg={hovFg}, bg={hovBg})");
                }
            }
            finally
            {
                menu.Hide();
                Pump();
            }

            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task BindItemPickerLoadsActiveItemsFirstAndFetchesClosedWhenChecked()
    {
        ConcurrentQueue<string> calls = new();
        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new CallbackRunner(cmd =>
        {
            calls.Enqueue(cmd);
            return cmd switch
            {
                "bot list --json" => """{"ok":true,"result":{"bots":[{"name":"Alpha","id":"a"},{"name":"Beta","id":"b"}]}}""",
                "bot item list --bot Alpha --json" => """{"ok":true,"result":{"items":[{"uid":"a-open","number":1,"status":"in_progress","title":"活跃事项"}]}}""",
                "bot item list --bot Beta --json" => """{"ok":true,"result":{"items":[]}}""",
                "bot item list --bot Alpha --all --limit 100 --json" => """{"ok":true,"result":{"items":[{"uid":"a-open","number":1,"status":"in_progress","title":"活跃事项"},{"uid":"a-done","number":2,"status":"done","title":"已结历史事项"}]}}""",
                "bot item list --bot Beta --all --limit 100 --json" => """{"ok":true,"result":{"items":[]}}""",
                _ => """{"ok":true,"result":{}}"""
            };
        })), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("t1", "待绑定任务", 1));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            void Pump()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
            Pump();
            var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var presenter = AssertOpenMenuFlyoutPresenter(window, menu);
            var bindItem = presenter.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "绑定 Item"));
            Click(window, bindItem);

            // Wait for initial active-only picker load
            var deadline = Environment.TickCount64 + 3000;
            ListBox? results = null;
            while (Environment.TickCount64 < deadline)
            {
                Pump();
                results = view.FindControl<StackPanel>("Dialog")?.GetVisualDescendants().OfType<ListBox>().FirstOrDefault();
                if (results != null && results.Items.Count == 1) break;
                await Task.Delay(15);
            }
            Assert.NotNull(results);
            Assert.Single(results!.Items);
            Assert.DoesNotContain(calls.ToArray(), c => c.Contains("--all"));

            // Check "显示已完成和已取消的事项" -> triggers on-demand --all --limit 100 load
            var includeClosed = view.FindControl<StackPanel>("Dialog")!.GetVisualDescendants().OfType<CheckBox>()
                .Single(cb => Equals(cb.Content, "显示已完成和已取消的事项"));
            includeClosed.IsChecked = true;
            deadline = Environment.TickCount64 + 3000;
            while (Environment.TickCount64 < deadline)
            {
                Pump();
                if (results.Items.Count == 2) break;
                await Task.Delay(15);
            }
            Assert.Equal(2, results.Items.Count);
            var recorded = calls.ToArray();
            Assert.Contains("bot item list --bot Alpha --all --limit 100 --json", recorded);
            Assert.Contains("bot item list --bot Beta --all --limit 100 --json", recorded);
        }
        finally { window.Close(); }
    }

    sealed class AsyncCallbackRunner(Func<string, CancellationToken, Task<string>> run) : FocusTodo.Orca.IProcessRunner
    {
        public Task<string> RunAsync(System.Diagnostics.ProcessStartInfo info, CancellationToken token) =>
            run(string.Join(" ", info.ArgumentList), token);
    }

    [AvaloniaFact]
    public async Task BindItemPickerMergesActiveAndClosedItemsWithoutEvictingActiveWhenHistoryHitsLimit()
    {
        var closedRows = string.Join(",", Enumerable.Range(2, 100).Select(n =>
            "{\"uid\":\"closed-" + n + "\",\"number\":" + n + ",\"status\":\"done\",\"title\":\"历史事项" + n + "\",\"updatedAt\":" + (1000 + n) + "}"));
        var closedPayload = "{\"ok\":true,\"result\":{\"items\":[" + closedRows + "]}}";
        var activePayload = """{"ok":true,"result":{"items":[{"uid":"active","number":1,"status":"in_progress","title":"唯一活跃事项","updatedAt":500}]}}""";

        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new CallbackRunner(cmd => cmd switch
        {
            "bot list --json" => """{"ok":true,"result":{"bots":[{"name":"Alpha","id":"a"}]}}""",
            "bot item list --bot Alpha --json" => activePayload,
            "bot item list --bot Alpha --all --limit 100 --json" => closedPayload,
            _ => """{"ok":true,"result":{}}"""
        })), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("t1", "待绑定任务", 1));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            void Pump()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            async Task<(ListBox Results, CheckBox IncludeClosed)> OpenPickerAndWaitAsync(int expectedCount)
            {
                Pump();
                var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
                Click(window, more);
                var menu = Assert.IsType<MenuFlyout>(more.Flyout);
                var presenter = AssertOpenMenuFlyoutPresenter(window, menu);
                var bindItem = presenter.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "绑定 Item"));
                Click(window, bindItem);

                var deadline = Environment.TickCount64 + 3000;
                ListBox? list = null;
                while (Environment.TickCount64 < deadline)
                {
                    Pump();
                    list = view.FindControl<StackPanel>("Dialog")?.GetVisualDescendants().OfType<ListBox>().FirstOrDefault();
                    if (list != null && list.Items.Count == expectedCount) break;
                    await Task.Delay(15);
                }
                Assert.NotNull(list);
                var cb = view.FindControl<StackPanel>("Dialog")!.GetVisualDescendants().OfType<CheckBox>()
                    .Single(c => Equals(c.Content, "显示已完成和已取消的事项"));
                return (list!, cb);
            }

            // 1. Initial open -> 1 active item.
            var (results, includeClosed) = await OpenPickerAndWaitAsync(1);
            int initialCount = results.Items.Count;

            // 2. Check closed -> merges active + 100 closed = 101 items (active is NOT evicted!).
            includeClosed.IsChecked = true;
            var deadline = Environment.TickCount64 + 3000;
            while (Environment.TickCount64 < deadline)
            {
                Pump();
                if (results.Items.Count >= 100) break;
                await Task.Delay(15);
            }
            int checkedCount = results.Items.Count;
            var checkedUids = results.Items.OfType<ListBoxItem>()
                .Select(i => ((FocusTodo.Orca.PickerEntry)i.Tag!).Item!.Uid)
                .ToArray();

            // 3. Uncheck closed -> restores active item (1 item, NOT 0!).
            includeClosed.IsChecked = false;
            Pump();
            int uncheckedCount = results.Items.Count;

            // 4. Close and reopen -> 1 active item.
            view.FindControl<Button>("DialogClose")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            var (reopenedResults, _) = await OpenPickerAndWaitAsync(1);
            int reopenedCount = reopenedResults.Items.Count;

            Assert.Equal((1, 101, 1, 1), (initialCount, checkedCount, uncheckedCount, reopenedCount));
            Assert.Contains("active", checkedUids);
            Assert.Equal(101, checkedUids.Distinct().Count());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task BindItemPickerIgnoresStaleClosedResponseAfterCloseAndReopenAndHandlesUncheckInFlight()
    {
        var firstClosedStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstClosedGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondClosedStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondClosedGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int closedCalls = 0;

        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new AsyncCallbackRunner((cmd, _) =>
        {
            if (cmd == "bot list --json")
                return Task.FromResult("""{"ok":true,"result":{"bots":[{"name":"Alpha","id":"a"}]}}""");
            if (cmd == "bot item list --bot Alpha --json")
                return Task.FromResult("""{"ok":true,"result":{"items":[{"uid":"active-1","number":1,"status":"in_progress","title":"活跃项","updatedAt":10}]}}""");
            if (cmd == "bot item list --bot Alpha --all --limit 100 --json")
            {
                int call = Interlocked.Increment(ref closedCalls);
                if (call == 1)
                {
                    firstClosedStarted.TrySetResult();
                    return firstClosedGate.Task;
                }
                secondClosedStarted.TrySetResult();
                return secondClosedGate.Task;
            }
            return Task.FromResult("""{"ok":true,"result":{}}""");
        })), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("t1", "待绑定任务", 1));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            void Pump()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            async Task<(ListBox Results, CheckBox IncludeClosed)> OpenPickerAsync()
            {
                Pump();
                var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
                Click(window, more);
                var menu = Assert.IsType<MenuFlyout>(more.Flyout);
                var presenter = AssertOpenMenuFlyoutPresenter(window, menu);
                var bindItem = presenter.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "绑定 Item"));
                Click(window, bindItem);

                var deadline = Environment.TickCount64 + 3000;
                ListBox? list = null;
                while (Environment.TickCount64 < deadline)
                {
                    Pump();
                    list = view.FindControl<StackPanel>("Dialog")?.GetVisualDescendants().OfType<ListBox>().FirstOrDefault();
                    if (list != null && list.Items.Count == 1) break;
                    await Task.Delay(15);
                }
                Assert.NotNull(list);
                var cb = view.FindControl<StackPanel>("Dialog")!.GetVisualDescendants().OfType<CheckBox>()
                    .Single(c => Equals(c.Content, "显示已完成和已取消的事项"));
                return (list!, cb);
            }

            // 1. Open picker, check closed (request #1 stays in flight), then immediately close & reopen picker.
            var (_, firstClosedBox) = await OpenPickerAsync();
            firstClosedBox.IsChecked = true;
            await firstClosedStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

            view.FindControl<Button>("DialogClose")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();

            // Reopen a brand new picker while request #1 is still in flight.
            var (reopenedList, reopenedClosedBox) = await OpenPickerAsync();
            Assert.Single(reopenedList.Items);
            Assert.False(reopenedClosedBox.IsChecked == true);

            // Resolve stale request #1 -> MUST NOT overwrite or alter the reopened picker.
            firstClosedGate.SetResult("""{"ok":true,"result":{"items":[{"uid":"stale-closed","number":99,"status":"done","title":"陈旧历史项","updatedAt":99}]}}""");
            await Task.Delay(50);
            Pump();
            Assert.Single(reopenedList.Items);
            Assert.Equal("active-1", ((FocusTodo.Orca.PickerEntry)((ListBoxItem)reopenedList.Items[0]!).Tag!).Item!.Uid);

            // 2. Expire cache, check closed, then uncheck while request #2 is still in flight ->
            // when request #2 resolves, unchecked state keeps showing only active-1, and re-checking shows both.
            vm.Bridge!.Catalog.ExpireItems();
            reopenedClosedBox.IsChecked = true;
            await secondClosedStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            reopenedClosedBox.IsChecked = false;
            Pump();
            Assert.Single(reopenedList.Items);

            secondClosedGate.SetResult("""{"ok":true,"result":{"items":[{"uid":"closed-new","number":2,"status":"done","title":"已结项","updatedAt":20}]}}""");
            await Task.Delay(50);
            Pump();
            Assert.Single(reopenedList.Items);
            Assert.Equal("active-1", ((FocusTodo.Orca.PickerEntry)((ListBoxItem)reopenedList.Items[0]!).Tag!).Item!.Uid);

            reopenedClosedBox.IsChecked = true;
            Pump();
            Assert.Equal(2, reopenedList.Items.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task BindItemPickerUncheckingInFlightKeepsActiveSnapshotEvenWhenHistoryHasDifferentActiveItems()
    {
        var historyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var historyGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new AsyncCallbackRunner((cmd, _) => cmd switch
        {
            "bot list --json" => Task.FromResult("""{"ok":true,"result":{"bots":[{"name":"Alpha","id":"a"}]}}"""),
            "bot item list --bot Alpha --json" => Task.FromResult("""{"ok":true,"result":{"items":[{"uid":"active","number":1,"status":"in_progress","title":"原始活跃项","updatedAt":10}]}}"""),
            "bot item list --bot Alpha --all --limit 100 --json" => WaitHistoryAsync(),
            _ => Task.FromResult("""{"ok":true,"result":{}}""")
        })), () => Task.CompletedTask);

        Task<string> WaitHistoryAsync()
        {
            historyStarted.TrySetResult();
            return historyGate.Task;
        }

        await vm.AddAsync(new Todo("t1", "待绑定任务", 1));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            void Pump()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            Pump();
            var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var presenter = AssertOpenMenuFlyoutPresenter(window, menu);
            var bindItem = presenter.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "绑定 Item"));
            Click(window, bindItem);

            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Pump();
            var results = view.FindControl<StackPanel>("Dialog")!.GetVisualDescendants().OfType<ListBox>().Single();
            var includeClosed = view.FindControl<StackPanel>("Dialog")!.GetVisualDescendants().OfType<CheckBox>()
                .Single(c => Equals(c.Content, "显示已完成和已取消的事项"));

            string[] RenderedUids() => results.Items.OfType<ListBoxItem>()
                .Select(i => ((FocusTodo.Orca.PickerEntry)i.Tag!).Item!.Uid!)
                .ToArray();

            Assert.Equal(["active"], RenderedUids());

            // Check closed -> request stays in flight -> uncheck BEFORE response arrives.
            includeClosed.IsChecked = true;
            await historyStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            includeClosed.IsChecked = false;
            Pump();

            // History response returns a history-only active row plus a closed row.
            historyGate.SetResult("""
                {"ok":true,"result":{"items":[
                    {"uid":"history-only-active","number":2,"status":"in_progress","title":"历史页独有活跃项","updatedAt":15},
                    {"uid":"closed","number":3,"status":"done","title":"已结历史项","updatedAt":20}
                ]}}
                """);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Pump();

            // Unchecked list MUST strictly render activeItems only ([active]), with zero history leakage.
            Assert.Equal(["active"], RenderedUids());

            // Re-checking includes merged history items; unchecking again returns strictly to [active].
            includeClosed.IsChecked = true;
            Pump();
            Assert.Equal(3, RenderedUids().Length);
            Assert.Contains("active", RenderedUids());
            Assert.Contains("history-only-active", RenderedUids());
            Assert.Contains("closed", RenderedUids());

            includeClosed.IsChecked = false;
            Pump();
            Assert.Equal(["active"], RenderedUids());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task BindItemPickerSameUidUsesNewestDoneWhenCheckedAndRestoresActiveSnapshotWhenUnchecked()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new CallbackRunner(cmd => cmd switch
        {
            "bot list --json" => """{"ok":true,"result":{"bots":[{"name":"Alpha","id":"a"}]}}""",
            "bot item list --bot Alpha --json" => """{"ok":true,"result":{"items":[{"uid":"same-uid","number":1,"status":"in_progress","title":"旧活跃快照","updatedAt":10}]}}""",
            "bot item list --bot Alpha --all --limit 100 --json" => """{"ok":true,"result":{"items":[{"uid":"same-uid","number":1,"status":"done","title":"新终态记录","updatedAt":20}]}}""",
            _ => """{"ok":true,"result":{}}"""
        })), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("t1", "待绑定任务", 1));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            void Pump()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            Pump();
            var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var presenter = AssertOpenMenuFlyoutPresenter(window, menu);
            var bindItem = presenter.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "绑定 Item"));
            Click(window, bindItem);

            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Pump();
            var results = view.FindControl<StackPanel>("Dialog")!.GetVisualDescendants().OfType<ListBox>().Single();
            var includeClosed = view.FindControl<StackPanel>("Dialog")!.GetVisualDescendants().OfType<CheckBox>()
                .Single(c => Equals(c.Content, "显示已完成和已取消的事项"));

            BotItemLink[] RenderedItems() => results.Items.OfType<ListBoxItem>()
                .Select(i => ((FocusTodo.Orca.PickerEntry)i.Tag!).Item!)
                .ToArray();

            // Initial unchecked: 1 active item at timestamp 10.
            var initial = Assert.Single(RenderedItems());
            Assert.Equal("same-uid", initial.Uid);
            Assert.Equal("in_progress", initial.Status);
            Assert.Equal(10, initial.UpdatedAt);

            // Checked: deduplicated to 1 row showing the newer done record at timestamp 20.
            includeClosed.IsChecked = true;
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Pump();
            var checkedItem = Assert.Single(RenderedItems());
            Assert.Equal("same-uid", checkedItem.Uid);
            Assert.Equal("done", checkedItem.Status);
            Assert.Equal(20, checkedItem.UpdatedAt);

            // Unchecked: strictly restores the original active snapshot (1 row, NOT 0 rows!).
            includeClosed.IsChecked = false;
            Pump();
            var restored = Assert.Single(RenderedItems());
            Assert.Equal("same-uid", restored.Uid);
            Assert.Equal("in_progress", restored.Status);
            Assert.Equal(10, restored.UpdatedAt);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task PickerWithAnUnmatchedChatOnlyTodoMustNotLoadHistoryUntilChecked()
    {
        ConcurrentQueue<string> calls = new();
        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new CallbackRunner(cmd =>
        {
            calls.Enqueue(cmd);
            return cmd switch
            {
                "bot list --json" => """{"ok":true,"result":{"bots":[{"name":"Alpha","id":"a"}]}}""",
                "bot item list --bot Alpha --json" => """{"ok":true,"result":{"items":[{"uid":"active-other","number":1,"owner":{"name":"Alpha","botId":"a"},"chat":{"id":"other-chat"},"status":"in_progress","title":"其他对话活跃项","updatedAt":10}]}}""",
                "bot item list --bot Alpha --all --limit 100 --json" => """{"ok":true,"result":{"items":[{"uid":"closed-match","number":2,"owner":{"name":"Alpha","botId":"a"},"chat":{"id":"unmatched-chat"},"status":"done","title":"历史已结项","updatedAt":20}]}}""",
                _ => throw new InvalidOperationException("Unexpected call: " + cmd)
            };
        })), () => Task.CompletedTask);

        // Store contains an open chat-only todo whose chat is NOT present in Alpha's active page.
        await vm.AddAsync(new Todo("t-chat-only", "仅绑对话待办", 1)
        {
            BotChat = new("Alpha", 1) { BotId = "a", ChatId = "unmatched-chat" }
        });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            void Pump()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            Pump();
            var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var presenter = AssertOpenMenuFlyoutPresenter(window, menu);
            var bindItem = presenter.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "绑定 Item"));
            Click(window, bindItem);

            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Pump();

            var results = view.FindControl<StackPanel>("Dialog")!.GetVisualDescendants().OfType<ListBox>().Single();
            var includeClosed = view.FindControl<StackPanel>("Dialog")!.GetVisualDescendants().OfType<CheckBox>()
                .Single(c => Equals(c.Content, "显示已完成和已取消的事项"));

            Assert.False(includeClosed.IsChecked == true);
            Assert.Single(results.Items);

            // Initial picker open MUST ONLY issue bot list + active item list, with 0 --all history requests.
            Assert.Equal(["bot list --json", "bot item list --bot Alpha --json"], calls.ToArray());

            // Checking the box loads history on demand.
            includeClosed.IsChecked = true;
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Pump();

            Assert.Contains("bot item list --bot Alpha --all --limit 100 --json", calls.ToArray());
            Assert.Equal(2, results.Items.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task EditDialogLoadsOnlineBotsWithLocalRemotePausedDistinctionAndSavesFullBotRefOrClears()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new CallbackRunner(cmd => cmd switch
        {
            "bot list --json" => """
                {"ok":true,"result":{"bots":[
                    {"name":"Alpha","id":"a-1","paused":false},
                    {"name":"Alpha","id":"a-1","paused":false},
                    {"name":"Alpha","id":"a-remote","server":"server-b","paused":true},
                    {"name":"Beta","id":"b-1","paused":false}
                ]}}
                """,
            _ => """{"ok":true,"result":{}}"""
        })), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("t1", "待编辑任务", 1) { Bot = new("Alpha", "a-1", null) });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");

        OpenCardEditor(shell);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        var botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        var labels = botCombo.Items.Cast<object>().Select(x => x.ToString() ?? "").ToArray();
        Assert.Equal(["不绑 Bot", "Alpha · 本机", "Alpha · server-b（暂停）", "Beta · 本机"], labels);
        Assert.Equal("Alpha · 本机", botCombo.SelectedItem?.ToString());

        // Switch to remote paused Bot and save -> writes full BotRef(Name, Id, Server)
        botCombo.SelectedIndex = 2;
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();
        Assert.Equal(new BotRef("Alpha", "a-remote", "server-b"), Assert.Single(vm.Open).Bot);

        // Reopen -> matches remote Bot by (Server, Id), then pick "不绑 Bot" to clear
        OpenCardEditor(shell);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        Assert.Equal("Alpha · server-b（暂停）", botCombo.SelectedItem?.ToString());
        botCombo.SelectedIndex = 0;
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();
        Assert.Null(Assert.Single(vm.Open).Bot);
    }

    [AvaloniaFact]
    public async Task EditDialogPreservesUnmatchedLegacyBotAndOriginalBotMetadataWhenUnchanged()
    {
        var external = new FocusTodoStoreRepository(paths);
        await File.WriteAllTextAsync(paths.StoreFile, """
            {
              "schemaVersion": 1,
              "lists": [{"id": "default", "title": "Focus Todo"}],
              "todos": [
                {
                  "id": "t-legacy",
                  "text": "历史旧Bot待办",
                  "createdAt": 1,
                  "bot": {"name": "LegacyBot", "id": "old-id", "customMeta": "keep-legacy"}
                },
                {
                  "id": "t-matched",
                  "text": "命中在线待办",
                  "createdAt": 2,
                  "bot": {"name": "Alpha", "customMeta": "keep-matched"}
                },
                {
                  "id": "t-concurrent",
                  "text": "并发合并待办",
                  "createdAt": 3,
                  "bot": {"name": "Alpha"}
                }
              ]
            }
            """);

        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.RefreshAsync();
        vm.Connect(new(new CallbackRunner(cmd => cmd switch
        {
            "bot list --json" => """{"ok":true,"result":{"bots":[{"name":"Alpha","id":"a-1","paused":false}]}}""",
            _ => """{"ok":true,"result":{}}"""
        })), () => Task.CompletedTask);

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");

        void OpenEditByTitle(string titleText)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();
            var row = shell.View.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Single(b => b.Tag is Todo t && t.Text == titleText);
            var more = row.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(shell.Main, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var edit = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "编辑");
            edit.RaiseEvent(new(MenuItem.ClickEvent));
            menu.Hide();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();
        }

        // 1. Legacy Bot not in online list -> preserved with compat label and intact Extra after title edit
        OpenEditByTitle("历史旧Bot待办");
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        var legacyCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        var legacyLabels = legacyCombo.Items.Cast<object>().Select(x => x.ToString() ?? "").ToArray();
        Assert.Equal(["不绑 Bot", "LegacyBot（已保存 · 未在当前列表中）", "Alpha · 本机"], legacyLabels);
        Assert.Equal("LegacyBot（已保存 · 未在当前列表中）", legacyCombo.SelectedItem?.ToString());

        var editorBox = shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
        editorBox.Focus();
        editorBox.Text = "历史旧Bot待办（已改标题）";
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();

        var savedLegacy = (await external.ReadAsync()).Todos.Single(t => t.Id == "t-legacy");
        Assert.Equal("历史旧Bot待办（已改标题）", savedLegacy.Text);
        Assert.Equal("LegacyBot", savedLegacy.Bot?.Name);
        Assert.Equal("old-id", savedLegacy.Bot?.Id);
        Assert.Equal("keep-legacy", savedLegacy.Bot?.Extra?["customMeta"].GetString());

        // 2. Matched online Bot without user change -> preserves original BotRef & Extra
        OpenEditByTitle("命中在线待办");
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        var matchedCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        Assert.Equal("Alpha · 本机", matchedCombo.SelectedItem?.ToString());
        editorBox = shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
        editorBox.Focus();
        editorBox.Text = "命中在线待办（已改标题）";
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();

        var savedMatched = (await external.ReadAsync()).Todos.Single(t => t.Id == "t-matched");
        Assert.Equal("命中在线待办（已改标题）", savedMatched.Text);
        Assert.Equal("Alpha", savedMatched.Bot?.Name);
        Assert.Null(savedMatched.Bot?.Id);
        Assert.Equal("keep-matched", savedMatched.Bot?.Extra?["customMeta"].GetString());

        // 3. Concurrent external Bot edit while dialog is open -> title-only edit does not clobber external Bot
        OpenEditByTitle("并发合并待办");
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        var beforeDisk = await external.ReadAsync();
        await external.SaveAsync(beforeDisk, beforeDisk with
        {
            Todos = beforeDisk.Todos.Select(t => t.Id == "t-concurrent"
                ? t with { Bot = new BotRef("ExternalBot", "ext-9", null) }
                : t).ToList()
        });
        await vm.RefreshAsync();

        editorBox = shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
        editorBox.Focus();
        editorBox.Text = "并发合并待办（已改标题）";
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();

        var savedConcurrent = (await external.ReadAsync()).Todos.Single(t => t.Id == "t-concurrent");
        Assert.Equal("并发合并待办（已改标题）", savedConcurrent.Text);
        Assert.Equal(new BotRef("ExternalBot", "ext-9", null), savedConcurrent.Bot);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditDialogOfflineOrBotsAsyncFailurePreservesSavedBotAndMergesActiveBotsWithoutBlocking(bool simulateFailure)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        if (simulateFailure)
        {
            vm.Connect(new(new CallbackRunner(_ => """{"ok":false,"error":{"code":"UNAVAILABLE","message":"Orca offline"}}""")),
                () => Task.CompletedTask);
        }
        await vm.AddAsync(new Todo("t1", "主待办", 1) { Bot = new("SavedBot", "s-1", null) });
        await vm.AddAsync(new Todo("t2", "同伴待办", 2) { Bot = new("LocalPeer") });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");

        void OpenFirstEditor()
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();
            var row = shell.View.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "t1");
            var more = row.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(shell.Main, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var edit = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "编辑");
            edit.RaiseEvent(new(MenuItem.ClickEvent));
            menu.Hide();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();
        }

        OpenFirstEditor();
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        var botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        var labels = botCombo.Items.Cast<object>().Select(x => x.ToString() ?? "").ToArray();
        Assert.Equal(["不绑 Bot", "SavedBot（已保存 · 未在当前列表中）", "LocalPeer"], labels);
        Assert.Equal("SavedBot（已保存 · 未在当前列表中）", botCombo.SelectedItem?.ToString());

        var hint = shell.View.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "BotStatusHint");
        Assert.True(hint.IsVisible);
        Assert.Contains("已有候选", hint.Text);
        Assert.False(shell.View.FindControl<Border>("ToastBar")!.IsVisible);

        // Save title edit -> preserves SavedBot with Id
        var editorBox = shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
        editorBox.Focus();
        editorBox.Text = "主待办（已改）";
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();
        Assert.Equal(new BotRef("SavedBot", "s-1", null), vm.Store.Todos.Single(t => t.Id == "t1").Bot);

        // Reopen and switch to LocalPeer candidate -> saves LocalPeer cleanly
        OpenFirstEditor();
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        botCombo.SelectedIndex = 2;
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();
        Assert.Equal(new BotRef("LocalPeer"), vm.Store.Todos.Single(t => t.Id == "t1").Bot);
    }

    [AvaloniaFact]
    public async Task EditDialogAsyncBotsLoadDoesNotOverwriteUserChoiceAndIgnoresStaleDialogCallback()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new AsyncCallbackRunner((cmd, _) => cmd switch
        {
            "bot list --json" => gate.Task,
            _ => Task.FromResult("""{"ok":true,"result":{}}""")
        })), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("t1", "竞态待办", 1) { Bot = new("Alpha", "a-1", null) });
        await vm.AddAsync(new Todo("t2", "同伴待办", 2) { Bot = new("Beta") });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");

        void OpenEditorFor(string id)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();
            var row = shell.View.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Single(b => b.Tag is Todo t && t.Id == id);
            var more = row.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(shell.Main, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var edit = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "编辑");
            edit.RaiseEvent(new(MenuItem.ClickEvent));
            menu.Hide();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();
        }

        // 1. User changes from Alpha to "不绑 Bot" BEFORE BotsAsync completes -> callback must NOT revert to Alpha
        OpenEditorFor("t1");
        var botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        Assert.Equal("Alpha", botCombo.SelectedItem?.ToString());
        botCombo.SelectedIndex = 0; // user explicitly selects "不绑 Bot"

        gate.SetResult("""
            {"ok":true,"result":{"bots":[
                {"name":"Alpha","id":"a-1","paused":false},
                {"name":"Beta","id":"b-1","paused":false},
                {"name":"Gamma","id":"g-1","paused":false}
            ]}}
            """);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        Assert.Equal("不绑 Bot", botCombo.SelectedItem?.ToString());
        Assert.Equal(["不绑 Bot", "Alpha · 本机", "Beta · 本机", "Gamma · 本机"],
            botCombo.Items.Cast<object>().Select(x => x.ToString() ?? "").ToArray());

        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();
        Assert.Null(vm.Store.Todos.Single(t => t.Id == "t1").Bot);

        // 2. Expire cache; user picks Beta before load finishes -> callback keeps Beta (upgraded to online Beta · 本机)
        vm.Bridge!.Catalog.ExpireAll();
        gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        OpenEditorFor("t1");
        botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        var betaIndex = botCombo.Items.Cast<object>().ToList().FindIndex(x => x.ToString() == "Beta");
        Assert.True(betaIndex > 0);
        botCombo.SelectedIndex = betaIndex;

        gate.SetResult("""
            {"ok":true,"result":{"bots":[
                {"name":"Alpha","id":"a-1","paused":false},
                {"name":"Beta","id":"b-1","paused":false}
            ]}}
            """);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        Assert.Equal("Beta · 本机", botCombo.SelectedItem?.ToString());
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();
        Assert.Equal(new BotRef("Beta", "b-1", null), vm.Store.Todos.Single(t => t.Id == "t1").Bot);

        // 3. Closing dialog while load is in flight -> stale callback must NOT mutate closed dialog's ComboBox
        vm.Bridge!.Catalog.ExpireAll();
        gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        OpenEditorFor("t2");
        var closedCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        var beforeCloseItems = closedCombo.Items.Cast<object>().Select(x => x.ToString() ?? "").ToArray();
        shell.View.FindControl<Button>("DialogClose")!.RaiseEvent(new(Button.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(shell.View.FindControl<Border>("Overlay")!.IsVisible);

        gate.SetResult("""{"ok":true,"result":{"bots":[{"name":"StaleBot","id":"s-9","paused":false}]}}""");
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.False(shell.View.FindControl<Border>("Overlay")!.IsVisible);
        Assert.Equal(beforeCloseItems, closedCombo.Items.Cast<object>().Select(x => x.ToString() ?? "").ToArray());
    }

    [AvaloniaFact]
    public async Task FullFormCreatePreselectsFocusedOrQuickAddBot()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new CallbackRunner(cmd => cmd switch
        {
            "bot list --json" => """
                {"ok":true,"result":{"bots":[
                    {"name":"Shirley","id":"s-local","paused":false},
                    {"name":"Shirley","id":"s-remote","server":"server-b","paused":false},
                    {"name":"Nova","id":"n-1","paused":false}
                ]}}
                """,
            _ => """{"ok":true,"result":{}}"""
        })), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("seed", "已有任务", 1) { Bot = new("Shirley") });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            // 1. Focused local Bot via sidebar -> Edit(null) preselects matched online local Shirley
            vm.ToggleBotFocus("Shirley");
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("AddButton")!);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var botCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
            Assert.Equal("Shirley · 本机", botCombo.SelectedItem?.ToString());

            var editor = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
            editor.Focus();
            editor.Text = "聚焦后完整弹窗新建";
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await vm.RefreshAsync();
            Assert.Equal(new BotRef("Shirley", "s-local", null),
                vm.Store.Todos.Single(t => t.Text == "聚焦后完整弹窗新建").Bot);

            // 2. QuickAddBot set to local-only Bot not in online list -> Edit(null) keeps local selection
            vm.QuickAddBot = "LocalOnlyBot";
            Click(window, view.FindControl<Button>("AddButton")!);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            botCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
            Assert.Equal("LocalOnlyBot", botCombo.SelectedItem?.ToString());
            editor = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
            editor.Focus();
            editor.Text = "本地自定义Bot新建";
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await vm.RefreshAsync();
            Assert.Equal(new BotRef("LocalOnlyBot"),
                vm.Store.Todos.Single(t => t.Text == "本地自定义Bot新建").Bot);

            // 3. QuickAddBotRef set to remote Bot -> Edit(null) aligns to remote online entry
            vm.QuickAddBotRef = new BotRef("Shirley", "s-remote", "server-b");
            Click(window, view.FindControl<Button>("AddButton")!);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            botCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
            Assert.Equal("Shirley · server-b", botCombo.SelectedItem?.ToString());
            editor = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
            editor.Focus();
            editor.Text = "远程预选新建";
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await vm.RefreshAsync();
            Assert.Equal(new BotRef("Shirley", "s-remote", "server-b"),
                vm.Store.Todos.Single(t => t.Text == "远程预选新建").Bot);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task QuickAddBotButtonListsNewOnlineOrcaBotsWithLocalRemotePausedAndSavesFullBotRef()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new CallbackRunner(cmd => cmd switch
        {
            "bot list --json" => """
                {"ok":true,"result":{"bots":[
                    {"name":"Shirley","id":"s-1","paused":false},
                    {"name":"BrandNew","id":"new-1","paused":false},
                    {"name":"BrandNew","id":"new-1","paused":false},
                    {"name":"BrandNew","id":"new-remote","server":"server-b","paused":true}
                ]}}
                """,
            _ => """{"ok":true,"result":{}}"""
        })), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("seed-1", "已有 Shirley 任务", 1) { Bot = new("Shirley") });
        await vm.AddAsync(new Todo("seed-2", "历史本地 Bot 任务", 2) { Bot = new("OfflineOnlyBot") });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var botBtn = view.FindControl<Button>("QuickAddBotButton")!;
            Click(window, botBtn);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var presenter = AssertOpenMenuFlyoutPresenter(window, botBtn.Flyout as MenuFlyout);
            var headers = presenter.GetVisualDescendants().OfType<MenuItem>()
                .Select(m => m.Header as string ?? "").ToArray();
            Assert.Equal(
                ["不绑 Bot", "Shirley · 本机", "BrandNew · 本机", "BrandNew · server-b（暂停）", "OfflineOnlyBot"],
                headers);

            var remoteNewOption = presenter.GetVisualDescendants().OfType<MenuItem>()
                .Single(m => Equals(m.Header, "BrandNew · server-b（暂停）"));
            Click(window, remoteNewOption);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal("BrandNew", vm.QuickAddBot);
            Assert.Equal(new BotRef("BrandNew", "new-remote", "server-b"), vm.QuickAddBotRef);
            Assert.Contains("BrandNew · server-b", botBtn.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "快速录入远程新Bot";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await vm.RefreshAsync();
            Assert.Equal(new BotRef("BrandNew", "new-remote", "server-b"),
                vm.Store.Todos.Single(t => t.Text == "快速录入远程新Bot").Bot);

            // Reopen with warm cache and switch to local BrandNew
            Click(window, botBtn);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            presenter = AssertOpenMenuFlyoutPresenter(window, botBtn.Flyout as MenuFlyout);
            var localNewOption = presenter.GetVisualDescendants().OfType<MenuItem>()
                .Single(m => Equals(m.Header, "BrandNew · 本机"));
            Click(window, localNewOption);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            quickInput.Focus();
            quickInput.Text = "快速录入本机新Bot";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await vm.RefreshAsync();
            Assert.Equal(new BotRef("BrandNew", "new-1", null),
                vm.Store.Todos.Single(t => t.Text == "快速录入本机新Bot").Bot);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuickAddBotButtonFallsBackToActiveBotsWithoutBlockingWhenOfflineOrFailed(bool simulateFailure)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        if (simulateFailure)
        {
            vm.Connect(new(new CallbackRunner(_ => """{"ok":false,"error":{"code":"UNAVAILABLE","message":"Orca offline"}}""")),
                () => Task.CompletedTask);
        }
        await vm.AddAsync(new Todo("seed-1", "任务一", 1) { Bot = new("Shirley") });
        await vm.AddAsync(new Todo("seed-2", "任务二", 2) { Bot = new("小星") });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var botBtn = view.FindControl<Button>("QuickAddBotButton")!;
            Click(window, botBtn);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.False(view.FindControl<Border>("ToastBar")!.IsVisible);
            var presenter = AssertOpenMenuFlyoutPresenter(window, botBtn.Flyout as MenuFlyout);
            var headers = presenter.GetVisualDescendants().OfType<MenuItem>()
                .Select(m => m.Header as string ?? "").ToArray();
            Assert.Equal(["不绑 Bot", "Shirley", "小星"], headers);

            var xiaoXingOption = presenter.GetVisualDescendants().OfType<MenuItem>()
                .Single(m => Equals(m.Header, "小星"));
            Click(window, xiaoXingOption);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "离线回退录入";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await vm.RefreshAsync();
            Assert.Equal(new BotRef("小星"), vm.Store.Todos.Single(t => t.Text == "离线回退录入").Bot);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task EditDialogBotDropdownAndQuickAddBotMenuRenderVisiblyWithoutBindingErrors()
    {
        var errors = new BindingErrors();
        var originalSink = Logger.Sink;
        Logger.Sink = errors;

        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new CallbackRunner(cmd => cmd switch
        {
            "bot list --json" => """
                {"ok":true,"result":{"bots":[
                    {"name":"Shirley","id":"s-1","paused":false},
                    {"name":"小星","id":"x-1","paused":false},
                    {"name":"Turtle","id":"t-1","paused":true},
                    {"name":"Nova","id":"n-1","paused":false},
                    {"name":"Shirley","id":"s-remote","server":"server-b","paused":false}
                ]}}
                """,
            _ => """{"ok":true,"result":{}}"""
        })), () => Task.CompletedTask);
        await vm.CreateListAsync("产品研发");
        var devList = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);
        await vm.AddAsync(new Todo("t1", "升级编辑弹窗与顶部快速录入 Bot 下拉选择器\n- [x] 编辑弹窗改为异步 ComboBox\n- [ ] 核对离屏截图排版与深浅色对比度", 1)
        {
            List = devList,
            Priority = "high",
            Due = vm.TodayDate.ToString("yyyy-MM-dd"),
            Tags = ["桌面端", "Bot联动"],
            Bot = new("LegacyBot", "old-1", null)
        });
        await vm.AddAsync(new Todo("t2", "核对远程与本机同名 Bot 去重展示", 2)
        {
            List = devList,
            Priority = "medium",
            Bot = new("Shirley", "s-1", null)
        });
        await vm.AddAsync(new Todo("t3", "同步本机小星最新待办状态", 3)
        {
            Bot = new("小星", "x-1", null)
        });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740, SystemDecorations = SystemDecorations.None };
        window.Show();
        try
        {
            byte[] CaptureFrame()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame()!;
                using var ms = new MemoryStream();
                frame.Save(ms);
                return ms.ToArray();
            }

            // 1. QuickAddBotButton menu opens visibly with online Bots (including brand-new Nova & remote Shirley)
            var beforeMenu = CaptureFrame();
            var botBtn = view.FindControl<Button>("QuickAddBotButton")!;
            Click(window, botBtn);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            var afterMenu = CaptureFrame();
            Assert.False(beforeMenu.AsSpan().SequenceEqual(afterMenu));
            var quickPresenter = AssertOpenMenuFlyoutPresenter(window, botBtn.Flyout as MenuFlyout);
            var quickHeaders = quickPresenter.GetVisualDescendants().OfType<MenuItem>()
                .Select(m => m.Header as string ?? "").ToArray();
            Assert.Equal(
                ["不绑 Bot", "Shirley · 本机", "小星 · 本机", "Turtle · 本机（暂停）", "Nova · 本机", "Shirley · server-b", "LegacyBot"],
                quickHeaders);
            Assert.IsType<MenuFlyout>(botBtn.Flyout).Hide();

            // 2. Edit dialog BotChoice dropdown opens visibly with preserved + online Bots
            var firstRow = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "t1");
            var more = firstRow.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            var cardMenu = Assert.IsType<MenuFlyout>(more.Flyout);
            var editItem = cardMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "编辑"));
            editItem.RaiseEvent(new(MenuItem.ClickEvent));
            cardMenu.Hide();
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var botCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
            var beforeDropdown = CaptureFrame();
            botCombo.IsDropDownOpen = true;
            var afterDropdown = CaptureFrame();
            Assert.False(beforeDropdown.AsSpan().SequenceEqual(afterDropdown));
            botCombo.IsDropDownOpen = false;

            // Escape closes open BotChoice dropdown before closing modal
            botCombo.IsDropDownOpen = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(botCombo.IsDropDownOpen);
            Assert.True(view.FindControl<Border>("Overlay")!.IsVisible);

            Assert.Empty(errors.Errors);
        }
        finally
        {
            window.Close();
            Logger.Sink = originalSink;
        }
    }

    [AvaloniaFact]
    public async Task EditDialogSwitchingAwayAndBackToOriginalBotPreservesExtraMetadataAndConcurrentMerge()
    {
        var external = new FocusTodoStoreRepository(paths);
        await File.WriteAllTextAsync(paths.StoreFile, """
            {
              "schemaVersion": 1,
              "lists": [{"id": "default", "title": "Focus Todo"}],
              "todos": [
                {
                  "id": "t-extra",
                  "text": "含扩展字段待办",
                  "createdAt": 1,
                  "bot": {"name": "Alpha", "id": "a-1", "extensionField": "keep"}
                },
                {
                  "id": "t-no-id",
                  "text": "缺Id含扩展字段待办",
                  "createdAt": 2,
                  "bot": {"name": "Alpha", "extensionField": "keep-no-id"}
                },
                {
                  "id": "t-concurrent",
                  "text": "并发修改待办",
                  "createdAt": 3,
                  "bot": {"name": "Alpha", "id": "a-1", "extensionField": "keep-concurrent"}
                }
              ]
            }
            """);

        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.RefreshAsync();
        vm.Connect(new(new CallbackRunner(cmd => cmd switch
        {
            "bot list --json" => """
                {"ok":true,"result":{"bots":[
                    {"name":"Alpha","id":"a-1","paused":false},
                    {"name":"Beta","id":"b-1","paused":false}
                ]}}
                """,
            _ => """{"ok":true,"result":{}}"""
        })), () => Task.CompletedTask);

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");

        void OpenEditById(string todoId)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();
            var row = shell.View.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Single(b => b.Tag is Todo t && t.Id == todoId);
            var more = row.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(shell.Main, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var edit = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "编辑");
            edit.RaiseEvent(new(MenuItem.ClickEvent));
            menu.Hide();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();
        }

        // 1. Original Bot with Id + Extra: switch to Beta -> switch back to Alpha -> edit title -> save
        OpenEditById("t-extra");
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        var botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        var alphaIdx = botCombo.Items.Cast<object>().ToList().FindIndex(x => x.ToString() == "Alpha · 本机");
        var betaIdx = botCombo.Items.Cast<object>().ToList().FindIndex(x => x.ToString() == "Beta · 本机");
        Assert.True(alphaIdx > 0 && betaIdx > 0);
        Assert.Equal(alphaIdx, botCombo.SelectedIndex);

        botCombo.SelectedIndex = betaIdx;
        botCombo.SelectedIndex = alphaIdx;

        var editorBox = shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
        editorBox.Focus();
        editorBox.Text = "含扩展字段待办（已改标题）";
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));

        var savedExtra = (await external.ReadAsync()).Todos.Single(t => t.Id == "t-extra");
        Assert.Equal("含扩展字段待办（已改标题）", savedExtra.Text);
        Assert.Equal("Alpha", savedExtra.Bot?.Name);
        Assert.Equal("a-1", savedExtra.Bot?.Id);
        Assert.Equal("keep", savedExtra.Bot?.Extra?["extensionField"].GetString());

        // 2. Original Bot missing Id + Extra: switch to Beta -> switch back to Alpha -> edit title -> save
        OpenEditById("t-no-id");
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        alphaIdx = botCombo.Items.Cast<object>().ToList().FindIndex(x => x.ToString() == "Alpha · 本机");
        betaIdx = botCombo.Items.Cast<object>().ToList().FindIndex(x => x.ToString() == "Beta · 本机");
        botCombo.SelectedIndex = betaIdx;
        botCombo.SelectedIndex = alphaIdx;

        editorBox = shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
        editorBox.Focus();
        editorBox.Text = "缺Id含扩展字段待办（已改标题）";
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));

        var savedNoId = (await external.ReadAsync()).Todos.Single(t => t.Id == "t-no-id");
        Assert.Equal("缺Id含扩展字段待办（已改标题）", savedNoId.Text);
        Assert.Equal("Alpha", savedNoId.Bot?.Name);
        Assert.Equal("keep-no-id", savedNoId.Bot?.Extra?["extensionField"].GetString());

        // 3. Concurrent external Bot edit while dialog open: switching away and back preserves external Bot
        OpenEditById("t-concurrent");
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        var beforeDisk = await external.ReadAsync();
        await external.SaveAsync(beforeDisk, beforeDisk with
        {
            Todos = beforeDisk.Todos.Select(t => t.Id == "t-concurrent"
                ? t with { Bot = new BotRef("ExternalBot", "ext-9", null) }
                : t).ToList()
        });
        await vm.RefreshAsync();

        botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        alphaIdx = botCombo.Items.Cast<object>().ToList().FindIndex(x => x.ToString() == "Alpha · 本机");
        betaIdx = botCombo.Items.Cast<object>().ToList().FindIndex(x => x.ToString() == "Beta · 本机");
        botCombo.SelectedIndex = betaIdx;
        botCombo.SelectedIndex = alphaIdx;

        editorBox = shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
        editorBox.Focus();
        editorBox.Text = "并发修改待办（已改标题）";
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));

        var savedConcurrent = (await external.ReadAsync()).Todos.Single(t => t.Id == "t-concurrent");
        Assert.Equal("并发修改待办（已改标题）", savedConcurrent.Text);
        Assert.Equal(new BotRef("ExternalBot", "ext-9", null), savedConcurrent.Bot);
    }

    [AvaloniaFact]
    public async Task EditDialogOnlineMissingSavedBotMergesLocalActiveBotsWithFullIdentityAndShowsHint()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new CallbackRunner(cmd => cmd switch
        {
            "bot list --json" => """
                {"ok":true,"result":{"bots":[
                    {"name":"Alpha","id":"a-1","paused":false},
                    {"name":"Beta","id":"b-1","paused":false}
                ]}}
                """,
            _ => """{"ok":true,"result":{}}"""
        })), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("t-legacy", "遗留待办", 1) { Bot = new("Legacy", "old-1", null) });
        await vm.AddAsync(new Todo("t-local", "本地同伴待办", 2) { Bot = new("LocalPeer") });
        await vm.AddAsync(new Todo("t-remote", "远程同伴待办", 3) { Bot = new("RemotePeer", "rp-1", "server-b") });
        await vm.AddAsync(new Todo("t-online", "在线命中待办", 4) { Bot = new("Alpha", "a-1", null) });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");

        void OpenEditById(string todoId)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();
            var row = shell.View.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Single(b => b.Tag is Todo t && t.Id == todoId);
            var more = row.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(shell.Main, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var edit = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "编辑");
            edit.RaiseEvent(new(MenuItem.ClickEvent));
            menu.Hide();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();
        }

        // 1. Saved Legacy missing from online catalog -> includes preserved Legacy, online Bots, and local ActiveBots + visible hint
        OpenEditById("t-legacy");
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        var botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        var labels = botCombo.Items.Cast<object>().Select(x => x.ToString() ?? "").ToArray();
        Assert.Equal(
            ["不绑 Bot", "Legacy（已保存 · 未在当前列表中）", "Alpha · 本机", "Beta · 本机", "LocalPeer", "RemotePeer · server-b"],
            labels);
        Assert.Equal("Legacy（已保存 · 未在当前列表中）", botCombo.SelectedItem?.ToString());

        var hint = shell.View.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "BotStatusHint");
        Assert.True(hint.IsVisible);
        Assert.Contains("不在当前 Orca 列表中", hint.Text);
        Assert.False(shell.View.FindControl<Border>("ToastBar")!.IsVisible);

        // Selecting local RemotePeer carries full BotRef(Name, Id, Server)
        botCombo.SelectedIndex = 5;
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();
        Assert.Equal(new BotRef("RemotePeer", "rp-1", "server-b"), vm.Store.Todos.Single(t => t.Id == "t-legacy").Bot);

        // 2. Warm-cache path when saved Bot IS missing from online catalog still shows hint and merges local candidates
        OpenEditById("t-legacy");
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        hint = shell.View.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "BotStatusHint");
        Assert.Equal("RemotePeer · server-b（已保存 · 未在当前列表中）", botCombo.SelectedItem?.ToString());
        Assert.Contains("LocalPeer", botCombo.Items.Cast<object>().Select(x => x.ToString() ?? ""));
        Assert.True(hint.IsVisible);
        Assert.Contains("不在当前 Orca 列表中", hint.Text);
        shell.View.FindControl<Button>("DialogClose")!.RaiseEvent(new(Button.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // 3. Warm-cache path when saved Bot IS in online catalog hides hint while still merging local ActiveBots without duplicating Alpha
        OpenEditById("t-online");
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        botCombo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        hint = shell.View.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "BotStatusHint");
        Assert.Equal(
            ["不绑 Bot", "Alpha · 本机", "Beta · 本机", "RemotePeer · server-b", "LocalPeer"],
            botCombo.Items.Cast<object>().Select(x => x.ToString() ?? "").ToArray());
        Assert.Equal("Alpha · 本机", botCombo.SelectedItem?.ToString());
        Assert.False(hint.IsVisible);
        shell.View.FindControl<Button>("DialogClose")!.RaiseEvent(new(Button.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // 4. Offline mode selecting local RemotePeer also preserves full BotRef(Name, Id, Server)
        var offlineVm = new MainViewModel(paths, TimeProvider.System);
        await offlineVm.RefreshAsync();
        using var offlineDrawer = new DrawerStateMachine(TimeProvider.System);
        using var offlineShell = new DrawerShell(offlineVm, offlineDrawer);
        offlineShell.Start("desktop");

        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        offlineShell.Main.UpdateLayout();
        var offlineRow = offlineShell.View.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
            .OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "t-local");
        var offlineMore = offlineRow.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
        Click(offlineShell.Main, offlineMore);
        var offlineMenu = Assert.IsType<MenuFlyout>(offlineMore.Flyout);
        offlineMenu.Items.OfType<MenuItem>().Single(m => m.Header as string == "编辑").RaiseEvent(new(MenuItem.ClickEvent));
        offlineMenu.Hide();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        offlineShell.Main.UpdateLayout();

        var offlineCombo = offlineShell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
        var remoteIdx = offlineCombo.Items.Cast<object>().ToList().FindIndex(x => x.ToString() == "RemotePeer · server-b");
        Assert.True(remoteIdx > 0);
        offlineCombo.SelectedIndex = remoteIdx;
        offlineShell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await offlineShell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await offlineVm.RefreshAsync();
        Assert.Equal(new BotRef("RemotePeer", "rp-1", "server-b"), offlineVm.Store.Todos.Single(t => t.Id == "t-local").Bot);
    }

    [AvaloniaFact]
    public async Task SidebarSameNameBotFocusResetsQuickAddRemoteBotIdentityBeforeEnterSubmit()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        vm.Connect(new(new CallbackRunner(cmd => cmd switch
        {
            "bot list --json" => """
                {"ok":true,"result":{"bots":[
                    {"name":"Alpha","id":"local-id","paused":false},
                    {"name":"Alpha","id":"remote-id","server":"server-b","paused":false}
                ]}}
                """,
            _ => """{"ok":true,"result":{}}"""
        })), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("seed-local", "本机 Alpha 任务", 1) { Bot = new("Alpha", "local-id", null) });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();

            // 1. Manually pick remote "Alpha · server-b" from QuickAddBotButton menu under All Todos
            var botBtn = view.FindControl<Button>("QuickAddBotButton")!;
            Click(window, botBtn);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var presenter = AssertOpenMenuFlyoutPresenter(window, botBtn.Flyout as MenuFlyout);
            var remoteOption = presenter.GetVisualDescendants().OfType<MenuItem>()
                .Single(m => Equals(m.Header, "Alpha · server-b"));
            Click(window, remoteOption);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(new BotRef("Alpha", "remote-id", "server-b"), vm.QuickAddBotRef);
            Assert.Contains("Alpha · server-b", botBtn.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

            // 2. Click sidebar "Alpha" focus button (aggregated by name)
            var alphaFocusBtn = view.FindControl<StackPanel>("BotFocusPanel")!.GetVisualDescendants()
                .OfType<TextBlock>().Single(t => t.Text == "Alpha").FindAncestorOfType<Button>()!;
            Click(window, alphaFocusBtn);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal("Alpha", vm.Query.Bot);
            Assert.Equal(new BotRef("Alpha"), vm.QuickAddBotRef);
            Assert.DoesNotContain("Alpha · server-b", botBtn.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            Assert.Contains("Alpha", botBtn.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

            // 3. Submit via Enter in QuickAddInput -> must NOT inherit remote-id or server-b
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "侧栏同名聚焦后录入";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await vm.RefreshAsync();

            var created = vm.Store.Todos.Single(t => t.Text == "侧栏同名聚焦后录入");
            Assert.Equal(new BotRef("Alpha"), created.Bot);
            Assert.Null(created.Bot?.Id);
            Assert.Null(created.Bot?.Server);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditDialogMissingIdPreservedBotDoesNotShadowCompleteLocalCandidateAndAllowsExplicitUpgrade(bool warmCache)
    {
        var external = new FocusTodoStoreRepository(paths);
        await File.WriteAllTextAsync(paths.StoreFile, """
            {
              "schemaVersion": 1,
              "lists": [{"id": "default", "title": "Focus Todo"}],
              "todos": [
                {
                  "id": "t-legacy-noid",
                  "text": "缺Id遗留待办",
                  "createdAt": 1,
                  "bot": {"name": "Legacy", "server": "server-b", "legacyMeta": "keep-original"}
                },
                {
                  "id": "t-legacy-full",
                  "text": "完整身份同伴待办",
                  "createdAt": 2,
                  "bot": {"name": "Legacy", "id": "legacy-stable-id", "server": "server-b"}
                }
              ]
            }
            """);

        const string onlineJson = """
            {"ok":true,"result":{"bots":[
                {"name":"OnlineOther","id":"other-1","paused":false}
            ]}}
            """;

        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.RefreshAsync();
        vm.Connect(new(new AsyncCallbackRunner((cmd, _) => cmd switch
        {
            "bot list --json" => warmCache ? Task.FromResult(onlineJson) : gate.Task,
            _ => Task.FromResult("""{"ok":true,"result":{}}""")
        })), () => Task.CompletedTask);

        if (warmCache)
        {
            var warmed = await vm.Bridge!.Catalog.BotsAsync();
            Assert.Single(warmed);
            Assert.True(vm.Bridge.Catalog.BotsAsync().IsCompletedSuccessfully);
        }

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("desktop");

        async Task<(ComboBox BotCombo, TextBlock Hint)> OpenLegacyEditorAsync()
        {
            if (!warmCache)
            {
                vm.Bridge!.Catalog.ExpireAll();
                gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();
            var row = shell.View.FindControl<StackPanel>("Cards")!.GetVisualDescendants()
                .OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "t-legacy-noid");
            var more = row.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(shell.Main, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            var edit = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "编辑");
            edit.RaiseEvent(new(MenuItem.ClickEvent));
            menu.Hide();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            shell.Main.UpdateLayout();

            if (!warmCache)
            {
                var loadingHint = shell.View.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "BotStatusHint");
                Assert.True(loadingHint.IsVisible);
                Assert.Contains("正在刷新", loadingHint.Text);
                gate.SetResult(onlineJson);
                await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                shell.Main.UpdateLayout();
            }

            var combo = shell.View.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BotChoice");
            var hint = shell.View.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "BotStatusHint");
            return (combo, hint);
        }

        // 1. Both preserved (missing Id) and complete local candidate coexist; unchanged save preserves original binding + Extra
        var (botCombo, hint) = await OpenLegacyEditorAsync();
        Assert.True(hint.IsVisible);
        Assert.Contains("不在当前 Orca 列表中", hint.Text);
        Assert.Equal(
            ["不绑 Bot", "Legacy · server-b（已保存 · 未在当前列表中）", "OnlineOther · 本机", "Legacy · server-b"],
            botCombo.Items.Cast<object>().Select(x => x.ToString() ?? "").ToArray());
        Assert.Equal(1, botCombo.SelectedIndex);
        Assert.Equal("Legacy · server-b（已保存 · 未在当前列表中）", botCombo.SelectedItem?.ToString());

        var editorBox = shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
        editorBox.Focus();
        editorBox.Text = "缺Id遗留待办（未改选）";
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();

        var savedUnchanged = (await external.ReadAsync()).Todos.Single(t => t.Id == "t-legacy-noid");
        Assert.Equal("缺Id遗留待办（未改选）", savedUnchanged.Text);
        Assert.Equal("Legacy", savedUnchanged.Bot?.Name);
        Assert.Null(savedUnchanged.Bot?.Id);
        Assert.Equal("server-b", savedUnchanged.Bot?.Server);
        Assert.Equal("keep-original", savedUnchanged.Bot?.Extra?["legacyMeta"].GetString());

        // 2. Switching away to OnlineOther and back to preserved option still preserves original binding + Extra
        (botCombo, hint) = await OpenLegacyEditorAsync();
        Assert.True(hint.IsVisible);
        botCombo.SelectedIndex = 2;
        botCombo.SelectedIndex = 1;
        editorBox = shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
        editorBox.Focus();
        editorBox.Text = "缺Id遗留待办（选回兼容项）";
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();

        var savedBack = (await external.ReadAsync()).Todos.Single(t => t.Id == "t-legacy-noid");
        Assert.Equal("缺Id遗留待办（选回兼容项）", savedBack.Text);
        Assert.Equal("Legacy", savedBack.Bot?.Name);
        Assert.Null(savedBack.Bot?.Id);
        Assert.Equal("server-b", savedBack.Bot?.Server);
        Assert.Equal("keep-original", savedBack.Bot?.Extra?["legacyMeta"].GetString());

        // 3. Explicitly choosing the complete local candidate upgrades saved Bot with full Id and Server
        (botCombo, hint) = await OpenLegacyEditorAsync();
        Assert.True(hint.IsVisible);
        Assert.Equal("Legacy · server-b", botCombo.Items[3]?.ToString());
        botCombo.SelectedIndex = 3;
        shell.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await shell.View.DrainAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await vm.RefreshAsync();

        var savedUpgraded = (await external.ReadAsync()).Todos.Single(t => t.Id == "t-legacy-noid");
        Assert.Equal("Legacy", savedUpgraded.Bot?.Name);
        Assert.Equal("legacy-stable-id", savedUpgraded.Bot?.Id);
        Assert.Equal("server-b", savedUpgraded.Bot?.Server);

        // 4. Reopening after upgrade deduplicates same-Id local candidate normally
        (botCombo, hint) = await OpenLegacyEditorAsync();
        Assert.True(hint.IsVisible);
        Assert.Equal(
            ["不绑 Bot", "Legacy · server-b（已保存 · 未在当前列表中）", "OnlineOther · 本机"],
            botCombo.Items.Cast<object>().Select(x => x.ToString() ?? "").ToArray());
        Assert.Equal(1, botCombo.SelectedIndex);
        shell.View.FindControl<Button>("DialogClose")!.RaiseEvent(new(Button.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task ToastBarAutoDismissesByKindAndSyncsCardsBottomMargin()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("t1", "测试自动关闭待办", 1));
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer, clock);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var toast = view.FindControl<Border>("ToastBar")!;
            var toastIcon = view.FindControl<AppIcon>("ToastIcon")!;
            var toastText = view.FindControl<TextBlock>("ToastText")!;
            var undo = view.FindControl<Button>("Undo")!;
            var cards = view.FindControl<StackPanel>("Cards")!;

            Assert.False(toast.IsVisible);
            Assert.Equal(24, cards.Margin.Bottom);

            // 1. Normal toast: 3000ms auto-dismiss, CircleCheck icon, Cards.Margin.Bottom 64 -> 24.
            view.Notify("已添加待办");
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.False(undo.IsVisible);
            Assert.Equal("已添加待办", toastText.Text);
            Assert.Equal(AppIconKind.CircleCheck, toastIcon.Kind);
            Assert.DoesNotContain("error", toast.Classes);
            Assert.Equal(64, cards.Margin.Bottom);

            clock.Advance(TimeSpan.FromMilliseconds(2999));
            view.StepToastDismiss();
            Assert.True(toast.IsVisible);
            Assert.Equal(64, cards.Margin.Bottom);

            clock.Advance(TimeSpan.FromMilliseconds(1));
            view.StepToastDismiss();
            Assert.False(toast.IsVisible);
            Assert.Equal(24, cards.Margin.Bottom);

            // 2. Undo toast: 5000ms auto-dismiss, CircleCheck icon, Undo button visible.
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "t1")]);
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.True(undo.IsVisible);
            Assert.Equal("已删除", toastText.Text);
            Assert.Equal(AppIconKind.CircleCheck, toastIcon.Kind);
            Assert.DoesNotContain("error", toast.Classes);
            Assert.Equal(64, cards.Margin.Bottom);

            clock.Advance(TimeSpan.FromMilliseconds(4999));
            view.StepToastDismiss();
            Assert.True(toast.IsVisible);
            Assert.True(undo.IsVisible);
            Assert.Equal(64, cards.Margin.Bottom);

            clock.Advance(TimeSpan.FromMilliseconds(1));
            view.StepToastDismiss();
            Assert.False(toast.IsVisible);
            Assert.False(undo.IsVisible);
            Assert.Equal(24, cards.Margin.Bottom);

            // 3. Error toast: 4000ms auto-dismiss, CircleAlert icon, error class.
            view.Report(new InvalidOperationException("保存失败：磁盘已满"));
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.False(undo.IsVisible);
            Assert.Equal("保存失败：磁盘已满", toastText.Text);
            Assert.Equal(AppIconKind.CircleAlert, toastIcon.Kind);
            Assert.Contains("error", toast.Classes);
            Assert.Equal(64, cards.Margin.Bottom);

            clock.Advance(TimeSpan.FromMilliseconds(3999));
            view.StepToastDismiss();
            Assert.True(toast.IsVisible);
            Assert.Equal(64, cards.Margin.Bottom);

            clock.Advance(TimeSpan.FromMilliseconds(1));
            view.StepToastDismiss();
            Assert.False(toast.IsVisible);
            Assert.DoesNotContain("error", toast.Classes);
            Assert.Equal(AppIconKind.CircleCheck, toastIcon.Kind);
            Assert.Equal(24, cards.Margin.Bottom);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ToastBarHoverPausesAndResumesCountdownAndSupportsHoverOverwriteAndManualDismissReset()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("t1", "悬停暂停测试待办", 1));
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer, clock);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var toast = view.FindControl<Border>("ToastBar")!;
            var toastText = view.FindControl<TextBlock>("ToastText")!;
            var cards = view.FindControl<StackPanel>("Cards")!;
            var outsidePoint = new Point(40, 40);

            Point ToastCenter()
            {
                window.UpdateLayout();
                return toast.TranslatePoint(new Point(toast.Bounds.Width / 2, toast.Bounds.Height / 2), window)!.Value;
            }

            // 1. Show Normal (3000ms), elapse 1200ms, move pointer into ToastBar -> freezes at 1800ms.
            view.Notify("清单已刷新");
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.True(view.IsToastTimerRunning);

            clock.Advance(TimeSpan.FromMilliseconds(1200));
            window.MouseMove(ToastCenter());
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(view.IsToastTimerRunning);

            // Waiting 10s while hovering keeps toast visible.
            clock.Advance(TimeSpan.FromSeconds(10));
            view.StepToastDismiss();
            Assert.True(toast.IsVisible);
            Assert.Equal(64, cards.Margin.Bottom);

            // Move pointer away -> resumes from 1800ms.
            window.MouseMove(outsidePoint);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(view.IsToastTimerRunning);

            clock.Advance(TimeSpan.FromMilliseconds(1799));
            view.StepToastDismiss();
            Assert.True(toast.IsVisible);

            clock.Advance(TimeSpan.FromMilliseconds(1));
            view.StepToastDismiss();
            Assert.False(toast.IsVisible);
            Assert.False(view.IsToastTimerRunning);
            Assert.Equal(24, cards.Margin.Bottom);

            // 2. Overwriting while hovered resets full duration (Error 4000ms) and stays paused until exit.
            view.Notify("普通提示");
            window.UpdateLayout();
            clock.Advance(TimeSpan.FromMilliseconds(1000));
            window.MouseMove(ToastCenter());
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            view.Report(new InvalidOperationException("网络错误"));
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.Equal("网络错误", toastText.Text);
            Assert.False(view.IsToastTimerRunning);

            clock.Advance(TimeSpan.FromSeconds(10));
            view.StepToastDismiss();
            Assert.True(toast.IsVisible);

            window.MouseMove(outsidePoint);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(view.IsToastTimerRunning);

            clock.Advance(TimeSpan.FromMilliseconds(3999));
            view.StepToastDismiss();
            Assert.True(toast.IsVisible);

            clock.Advance(TimeSpan.FromMilliseconds(1));
            view.StepToastDismiss();
            Assert.False(toast.IsVisible);
            Assert.Equal(24, cards.Margin.Bottom);

            // 3. Manual click dismiss while hovering resets hover flag & margin so next toast auto-dismisses cleanly.
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "t1")]);
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.Equal(64, cards.Margin.Bottom);
            window.MouseMove(ToastCenter());
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Click(window, toastText);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(toast.IsVisible);
            Assert.False(view.IsToastTimerRunning);
            Assert.Equal(24, cards.Margin.Bottom);

            window.MouseMove(outsidePoint);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            view.Notify("手动关闭后新提示");
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.True(view.IsToastTimerRunning);

            clock.Advance(TimeSpan.FromMilliseconds(3000));
            view.StepToastDismiss();
            Assert.False(toast.IsVisible);
            Assert.Equal(24, cards.Margin.Bottom);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task ToastBarErrorStyleDistinguishesFromNormalAndUndoInDarkAndLightThemes(string theme)
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.SaveSettingsAsync(vm.Settings with { Theme = theme });
        await vm.AddAsync(new Todo("t1", "主题对比测试", 1));
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer, clock);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var variant = theme == "light" ? ThemeVariant.Light : ThemeVariant.Dark;
            Avalonia.Media.ISolidColorBrush Resource(string key) =>
                Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(Application.Current!.FindResource(variant, key));

            var toast = view.FindControl<Border>("ToastBar")!;
            var toastIcon = view.FindControl<AppIcon>("ToastIcon")!;
            var toastText = view.FindControl<TextBlock>("ToastText")!;

            // Error state: CircleAlert + high-contrast error accent + BgToast/InkToast preserved.
            view.Report(new ArgumentException("请输入待办内容"));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(toast.IsVisible);
            Assert.Equal(AppIconKind.CircleAlert, toastIcon.Kind);
            Assert.Contains("error", toast.Classes);
            Assert.Equal(Resource("BgToast").Color, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(toast.Background).Color);
            Assert.Equal(Resource("InkToast").Color, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(toastText.Foreground).Color);
            Assert.Equal(Resource("ToastErrorInk").Color, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(toastIcon.Foreground).Color);
            Assert.Equal(Resource("ToastErrorBorder").Color, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(toast.BorderBrush).Color);
            Assert.NotEqual(Resource("InkToast").Color, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(toastIcon.Foreground).Color);

            // Normal state restores CircleCheck, InkToast foreground, and BorderHover border.
            view.Notify("导入完成");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(toast.IsVisible);
            Assert.Equal(AppIconKind.CircleCheck, toastIcon.Kind);
            Assert.DoesNotContain("error", toast.Classes);
            Assert.Equal(Resource("InkToast").Color, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(toastIcon.Foreground).Color);
            Assert.Equal(Resource("BorderHover").Color, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(toast.BorderBrush).Color);

            // Undo state also keeps CircleCheck and InkToast styling.
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "t1")]);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(toast.IsVisible);
            Assert.True(view.FindControl<Button>("Undo")!.IsVisible);
            Assert.Equal(AppIconKind.CircleCheck, toastIcon.Kind);
            Assert.DoesNotContain("error", toast.Classes);
            Assert.Equal(Resource("InkToast").Color, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(toastIcon.Foreground).Color);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ToastBarUndoRevisionClearsActiveUndoWithoutKillingNormalOrErrorToast()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("a", "待办 A", 1));
        await vm.AddAsync(new Todo("b", "待办 B", 2));
        await vm.AddAsync(new Todo("c", "待办 C", 3));
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer, clock);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var toast = view.FindControl<Border>("ToastBar")!;
            var toastIcon = view.FindControl<AppIcon>("ToastIcon")!;
            var toastText = view.FindControl<TextBlock>("ToastText")!;
            var undo = view.FindControl<Button>("Undo")!;
            var cards = view.FindControl<StackPanel>("Cards")!;

            // Case 1: Active Undo toast IS cleared by subsequent non-Undo SaveAsync.
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "a")]);
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.True(undo.IsVisible);
            Assert.Equal(64, cards.Margin.Bottom);

            await vm.AddAsync("普通保存清除撤销态");
            window.UpdateLayout();
            Assert.False(toast.IsVisible);
            Assert.False(undo.IsVisible);
            Assert.False(view.IsToastTimerRunning);
            Assert.Equal(24, cards.Margin.Bottom);

            // Case 2: Error toast overwriting Undo toast is NOT killed when subsequent non-Undo SaveAsync clears vm undo state.
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "b")]);
            window.UpdateLayout();
            Assert.True(undo.IsVisible);

            view.Report(new InvalidOperationException("同步异常"));
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.False(undo.IsVisible);
            Assert.Equal("同步异常", toastText.Text);
            Assert.Equal(AppIconKind.CircleAlert, toastIcon.Kind);

            await vm.AddAsync("不该误杀错误提示");
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.Equal("同步异常", toastText.Text);
            Assert.Equal(AppIconKind.CircleAlert, toastIcon.Kind);
            Assert.Equal(64, cards.Margin.Bottom);

            // Error toast still auto-dismisses cleanly at 4000ms.
            clock.Advance(TimeSpan.FromMilliseconds(4000));
            view.StepToastDismiss();
            Assert.False(toast.IsVisible);
            Assert.Equal(24, cards.Margin.Bottom);

            // Case 3: Normal toast overwriting Undo toast is also NOT killed by non-Undo SaveAsync.
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "c")]);
            window.UpdateLayout();
            view.Notify("清单已刷新");
            window.UpdateLayout();
            Assert.Equal("清单已刷新", toastText.Text);

            await vm.AddAsync("不该误杀普通提示");
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.Equal("清单已刷新", toastText.Text);

            clock.Advance(TimeSpan.FromMilliseconds(3000));
            view.StepToastDismiss();
            Assert.False(toast.IsVisible);
            Assert.Equal(24, cards.Margin.Bottom);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ToastBarUndoClickDismissesImmediatelyBeforeStoreLockReleaseAndRestoresTodo()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("t1", "锁等待期间立即收起撤销提示", 1));
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer, clock);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        StoreLock? heldLock = null;
        try
        {
            window.UpdateLayout();
            var toast = view.FindControl<Border>("ToastBar")!;
            var toastText = view.FindControl<TextBlock>("ToastText")!;
            var toastIcon = view.FindControl<AppIcon>("ToastIcon")!;
            var undo = view.FindControl<Button>("Undo")!;
            var cards = view.FindControl<StackPanel>("Cards")!;
            var outsidePoint = new Point(40, 40);

            // 1. Delete todo -> undo ToastBar pops up and expands bottom margin to 64.
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "t1")]);
            window.UpdateLayout();
            Assert.Empty(vm.Store.Todos);
            Assert.True(toast.IsVisible);
            Assert.True(undo.IsVisible);
            Assert.Equal("已删除", toastText.Text);
            Assert.Equal(64, cards.Margin.Bottom);

            // 2. Hold the isolated store's real StoreLock to block UndoAsync persistence.
            heldLock = await StoreLock.AcquireAsync(paths);

            // 3. Click Undo (enters ToastBar/Undo) then move pointer away.
            Click(window, undo);
            window.MouseMove(outsidePoint);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            // 4. BEFORE releasing StoreLock: undo is still blocked, yet ToastBar is already dismissed,
            // timer is stopped, hover state is cleared, and bottom margin is restored to 24.
            Assert.Empty(vm.Store.Todos);
            Assert.False(view.DrainAsync().IsCompleted);
            Assert.False(toast.IsVisible);
            Assert.False(undo.IsVisible);
            Assert.False(view.IsToastTimerRunning);
            Assert.Equal(24, cards.Margin.Bottom);

            clock.Advance(TimeSpan.FromSeconds(10));
            view.StepToastDismiss();
            Assert.False(toast.IsVisible);
            Assert.False(undo.IsVisible);
            Assert.False(view.IsToastTimerRunning);
            Assert.Equal(24, cards.Margin.Bottom);

            // 5. Release StoreLock and wait for undo persistence to complete -> todo restored cleanly.
            await heldLock.DisposeAsync();
            heldLock = null;
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(4));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var restored = Assert.Single(vm.Store.Todos);
            Assert.Equal("t1", restored.Id);
            Assert.Null(vm.UndoLabel);
            Assert.False(toast.IsVisible);
            Assert.False(undo.IsVisible);
            Assert.False(view.IsToastTimerRunning);
            Assert.Equal(24, cards.Margin.Bottom);

            // 6. A new toast shown while UndoAsync waits on StoreLock starts ticking immediately
            // (hover state already reset) and is not killed when UndoRevision arrives.
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "t1")]);
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.True(undo.IsVisible);

            heldLock = await StoreLock.AcquireAsync(paths);
            Click(window, undo);
            window.MouseMove(outsidePoint);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(toast.IsVisible);
            Assert.Equal(24, cards.Margin.Bottom);

            view.Notify("撤销落盘期间的新提示");
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.False(undo.IsVisible);
            Assert.True(view.IsToastTimerRunning);
            Assert.Equal(64, cards.Margin.Bottom);

            await heldLock.DisposeAsync();
            heldLock = null;
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(4));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal("t1", Assert.Single(vm.Store.Todos).Id);
            Assert.True(toast.IsVisible);
            Assert.Equal("撤销落盘期间的新提示", toastText.Text);
            Assert.True(view.IsToastTimerRunning);
            Assert.Equal(64, cards.Margin.Bottom);

            clock.Advance(TimeSpan.FromMilliseconds(3000));
            view.StepToastDismiss();
            Assert.False(toast.IsVisible);
            Assert.Equal(24, cards.Margin.Bottom);

            // 7. If UndoAsync throws after click, Run -> Report(e) still surfaces Error toast cleanly.
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "t1")]);
            window.UpdateLayout();
            Assert.True(toast.IsVisible);
            Assert.True(undo.IsVisible);

            heldLock = await StoreLock.AcquireAsync(paths);
            await File.WriteAllTextAsync(paths.StoreFile, """{"schemaVersion":2,"lists":[],"todos":[]}""");
            Click(window, undo);
            window.MouseMove(outsidePoint);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(toast.IsVisible);
            Assert.Equal(24, cards.Margin.Bottom);

            await heldLock.DisposeAsync();
            heldLock = null;
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(4));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(toast.IsVisible);
            Assert.False(undo.IsVisible);
            Assert.Equal(AppIconKind.CircleAlert, toastIcon.Kind);
            Assert.Contains("error", toast.Classes);
            Assert.Contains("schemaVersion 2", toastText.Text);
            Assert.True(view.IsToastTimerRunning);
            Assert.Equal(64, cards.Margin.Bottom);

            clock.Advance(TimeSpan.FromMilliseconds(4000));
            view.StepToastDismiss();
            Assert.False(toast.IsVisible);
            Assert.Equal(24, cards.Margin.Bottom);
        }
        finally
        {
            if (heldLock != null)
                await heldLock.DisposeAsync();
            await view.DrainAsync().WaitAsync(TimeSpan.FromSeconds(4));
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ToastBarTimerStopsOnVisualTreeDetachAndSurvivesDesktopDrawerModeSwitch()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        await vm.AddAsync(new Todo("t1", "抽屉切换测试", 1));
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer, clock, new FocusTodo.Desktop.Platform.FixedMotionPreference(true));
        shell.Start("desktop");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();

        var toast = shell.View.FindControl<Border>("ToastBar")!;
        var cards = shell.View.FindControl<StackPanel>("Cards")!;

        // Show Normal toast in desktop mode (pad=28, bottom=64), timer runs.
        shell.View.Notify("切模式保活提示");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(toast.IsVisible);
        Assert.True(shell.View.IsToastTimerRunning);
        Assert.Equal(new Thickness(28, 2, 28, 64), cards.Margin);

        // Switch desktop -> drawer (reparents MainView): pad updates to 14, bottom stays 64, timer stays alive.
        clock.Advance(TimeSpan.FromMilliseconds(1000));
        drawer.ShowDrawer();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        shell.Main.UpdateLayout();
        Assert.True(toast.IsVisible);
        Assert.True(shell.View.IsToastTimerRunning);
        Assert.Equal(new Thickness(14, 2, 14, 64), cards.Margin);

        // Remaining 2000ms elapses -> auto-dismisses and shrinks drawer margin bottom to 24.
        clock.Advance(TimeSpan.FromMilliseconds(2000));
        shell.View.StepToastDismiss();
        Assert.False(toast.IsVisible);
        Assert.False(shell.View.IsToastTimerRunning);
        Assert.Equal(new Thickness(14, 2, 14, 24), cards.Margin);

        // Closing a standalone window detaches MainView and immediately stops its toast timer.
        var standalone = new MainView(vm, drawer, clock);
        var win = new Window { Content = standalone, Width = 1140, Height = 740 };
        win.Show();
        try
        {
            standalone.Notify("窗口关闭停表");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(standalone.IsToastTimerRunning);
        }
        finally
        {
            win.Close();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
        Assert.False(standalone.IsToastTimerRunning);
    }

    [AvaloniaFact]
    public async Task ToastBarFocusedOffscreenSnapshotsRenderErrorAndUndoStatesCleanly()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("t1", "整理底部 ToastBar 自动关闭与错误警示验收", 1)
        {
            Priority = "high",
            Bot = new("Shirley")
        });
        await vm.AddAsync(new Todo("t2", "核对鼠标悬停暂停倒计时与深浅色对比度", 2)
        {
            Priority = "medium",
            Bot = new("小星")
        });
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer, clock);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            var exportDir = Environment.GetEnvironmentVariable("FOCUS_TODO_PR2_SHOT_DIR");
            if (!string.IsNullOrWhiteSpace(exportDir))
                Directory.CreateDirectory(exportDir);

            // 1. Dark theme Error ToastBar state
            await vm.SaveSettingsAsync(vm.Settings with { Theme = "dark" });
            view.Report(new InvalidOperationException("同步失败：无法连接 Orca 服务，请检查网络或重试"));
            using var errorShot = Capture.Snapshot(view);
            Assert.True(errorShot.PixelSize.Width > 0 && errorShot.PixelSize.Height > 0);
            if (!string.IsNullOrWhiteSpace(exportDir))
                errorShot.Save(Path.Combine(exportDir, "01-toast-error-dark.png"));

            // 2. Light theme Undo ToastBar state
            await vm.SaveSettingsAsync(vm.Settings with { Theme = "light" });
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "t2")]);
            using var undoShot = Capture.Snapshot(view);
            Assert.True(undoShot.PixelSize.Width > 0 && undoShot.PixelSize.Height > 0);
            if (!string.IsNullOrWhiteSpace(exportDir))
                undoShot.Save(Path.Combine(exportDir, "02-toast-undo-light.png"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CategoryThemeTokensExistInDarkAndLightWithoutCollidingWithRedOrAmber()
    {
        var app = Application.Current!;
        var tones = new[] { CategoryPalette.DefaultTone }.Concat(CategoryPalette.CustomTones).ToArray();
        Assert.Equal(6, tones.Length);

        foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            var amber = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(app.FindResource(variant, "AmberInk")).Color;
            var red = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(app.FindResource(variant, "RedInk")).Color;
            var urgent = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(app.FindResource(variant, "PriUrgentInk")).Color;
            var high = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(app.FindResource(variant, "PriHighInk")).Color;

            foreach (var tone in tones)
            {
                var ink = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(app.FindResource(variant, tone.InkKey)).Color;
                var bg = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(app.FindResource(variant, tone.BgKey)).Color;
                var border = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(app.FindResource(variant, tone.BorderKey)).Color;

                Assert.Equal(255, ink.A);
                Assert.InRange(bg.A, 22, 42);       // ~9–16% subtle fill
                Assert.InRange(border.A, 60, 84);   // ~24–33% light border

                Assert.NotEqual(amber, ink);
                Assert.NotEqual(red, ink);
                Assert.NotEqual(urgent, ink);
                Assert.NotEqual(high, ink);
                // Ensure none of the category inks sit in red/orange/amber warmth (R strongly dominating B & G).
                Assert.False(ink.R > ink.B + 45 && ink.R >= ink.G,
                    $"Category tone {tone.InkKey} in {variant} looks too warm/red-amber: {ink}");
            }
        }
    }

    [AvaloniaFact]
    public async Task FlatCrossCategoryViewRendersSixPixelIconBadgesForDefaultAndCustomWithUnifiedColorsAcrossApp()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.SaveSettingsAsync(vm.Settings with { GroupByCategory = false });

        // Single-category store must NOT show redundant inline category badge.
        await vm.AddAsync(new Todo("solo", "单分类无徽章", 1));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var cards = view.FindControl<StackPanel>("Cards")!;
            Assert.DoesNotContain(cards.GetVisualDescendants().OfType<Border>(), b => b.Name == "CategoryBadge");

            // Add 2 custom categories and todos across default + custom lists.
            await vm.CreateListAsync("产品研发");
            var devId = vm.CurrentList;
            await vm.CreateListAsync("团队协作");
            var teamId = vm.CurrentList;
            vm.SelectSmartView(SmartView.All);

            await vm.AddAsync(new Todo("dev-todo", "研发待办", 2) { List = devId });
            await vm.AddAsync(new Todo("team-todo", "协作待办", 3) { List = teamId });
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Avalonia.Media.Color ExpectedColor(string key) =>
                Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(
                    Application.Current!.FindResource(Application.Current!.ActualThemeVariant, key)).Color;

            // Every card (INCLUDING default!) has a 6px bordered icon badge with unified palette color.
            foreach (var (todoId, listId, expectedTitle, expectedIcon) in new[]
            {
                ("solo", "default", "Focus Todo", AppIconKind.Inbox),
                ("dev-todo", devId, "产品研发", AppIconKind.Folder),
                ("team-todo", teamId, "团队协作", AppIconKind.Folder)
            })
            {
                var tone = CategoryPalette.Resolve(listId, vm.Store.Lists);
                var card = cards.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo t && t.Id == todoId);
                var badge = card.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CategoryBadge");
                Assert.Equal(new CornerRadius(6), badge.CornerRadius);
                Assert.Equal(new Thickness(1), badge.BorderThickness);
                Assert.Equal(ExpectedColor(tone.BgKey), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(badge.Background).Color);
                Assert.Equal(ExpectedColor(tone.BorderKey), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(badge.BorderBrush).Color);
                Assert.Equal(expectedTitle, ToolTip.GetTip(badge));

                var icon = badge.GetVisualDescendants().OfType<AppIcon>().Single();
                Assert.Equal(expectedIcon, icon.Kind);
                Assert.Equal(11, icon.Size);
                Assert.Equal(ExpectedColor(tone.InkKey), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(icon.Foreground).Color);

                var label = badge.GetVisualDescendants().OfType<TextBlock>().Single();
                Assert.Equal(expectedTitle, label.Text);
                Assert.Equal(11.5, label.FontSize);
                Assert.Equal(Avalonia.Media.FontWeight.Medium, label.FontWeight);
                Assert.Equal(ExpectedColor(tone.InkKey), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(label.Foreground).Color);
                Assert.Equal(108, label.MaxWidth);

                // Sidebar navigation uses the exact same category Ink color.
                var navBtn = view.FindControl<StackPanel>("CategoryListPanel")!
                    .GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == listId);
                var navIcon = navBtn.GetVisualDescendants().OfType<AppIcon>().Single();
                Assert.Equal(expectedIcon, navIcon.Kind);
                Assert.Equal(ExpectedColor(tone.InkKey), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(navIcon.Foreground).Color);
            }

            // Card "..." -> "移至分类" submenu uses the exact same unified palette colors.
            var moreBtn = cards.GetVisualDescendants().OfType<Button>().First(b => b.Name == "More");
            Click(window, moreBtn);
            var flyout = Assert.IsType<MenuFlyout>(moreBtn.Flyout);
            var moveMenu = flyout.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "移至分类"));
            foreach (var list in vm.Store.Lists)
            {
                var tone = CategoryPalette.Resolve(list.Id, vm.Store.Lists);
                var moveItem = moveMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, list.Title));
                var moveIcon = Assert.IsType<AppIcon>(moveItem.Icon);
                Assert.Equal(ExpectedColor(tone.InkKey), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(moveIcon.Foreground).Color);
            }
            flyout.Hide();
            window.UpdateLayout();

            // Manage categories dialog uses the exact same unified palette colors.
            Click(window, view.FindControl<Button>("Manage")!);
            window.UpdateLayout();
            var dialog = view.FindControl<StackPanel>("Dialog")!;
            foreach (var list in vm.Store.Lists)
            {
                var tone = CategoryPalette.Resolve(list.Id, vm.Store.Lists);
                var rowTitle = dialog.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == list.Title);
                var rowIcon = rowTitle.FindAncestorOfType<StackPanel>()!.GetVisualDescendants().OfType<AppIcon>().Single();
                Assert.Equal(ExpectedColor(tone.InkKey), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(rowIcon.Foreground).Color);
            }
            Click(window, view.FindControl<Button>("DialogClose")!);
            window.UpdateLayout();

            // Drawer mode adjusts inline badge label MaxWidth to 92 and DrawerPillActiveCategory matches palette color.
            drawer.ShowDrawer();
            window.Width = 420;
            window.UpdateLayout();
            var drawerBadgeLabel = cards.GetVisualDescendants().OfType<Border>()
                .First(b => b.Name == "CategoryBadge")
                .GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.Equal(92, drawerBadgeLabel.MaxWidth);

            // Filtering into a single category hides redundant inline category badges and tints DrawerPillActiveCategory.
            vm.SelectList(devId);
            window.UpdateLayout();
            Assert.DoesNotContain(cards.GetVisualDescendants().OfType<Border>(), b => b.Name == "CategoryBadge");
            var activePill = view.FindControl<StackPanel>("DrawerViewPills")!
                .GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DrawerPillActiveCategory");
            var pillIcon = activePill.GetVisualDescendants().OfType<AppIcon>().First();
            Assert.Equal(AppIconKind.Folder, pillIcon.Kind);
            Assert.Equal(
                ExpectedColor(CategoryPalette.Resolve(devId, vm.Store.Lists).InkKey),
                Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(pillIcon.Foreground).Color);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CrossCategoryGroupingShowsToggleDefaultsGroupedAndPersistsFlatToggleInDesktopAndDrawer()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("def-open", "默认未完成", 1));

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var desktopToggle = view.FindControl<Button>("GroupByCategoryToggle")!;
            var drawerToggle = view.FindControl<Button>("DrawerGroupByCategoryToggle")!;
            var cards = view.FindControl<StackPanel>("Cards")!;

            // Single category hides grouping toggles and renders no group headers.
            Assert.False(desktopToggle.IsVisible);
            Assert.False(drawerToggle.IsVisible);
            Assert.DoesNotContain(cards.GetVisualDescendants().OfType<Button>(), b => b.Name == "GroupHeader");

            // Create multiple categories + needs_you + completed todos.
            await vm.CreateListAsync("产品研发");
            var devId = vm.CurrentList;
            await vm.CreateListAsync("团队协作");
            var teamId = vm.CurrentList;
            vm.SelectSmartView(SmartView.All);

            await vm.AddAsync(new Todo("dev-open", "研发未完成", 2) { List = devId });
            await vm.AddAsync(new Todo("team-open", "协作未完成", 3) { List = teamId });
            await vm.AddAsync(new Todo("team-need", "协作需决策", 4)
            {
                List = teamId,
                BotItem = new("Shirley", 408) { Status = "needs_you", Summary = "请拍板" }
            });
            await vm.AddAsync(new Todo("dev-done", "研发已完成", 5) { List = devId, Done = true, DoneAt = 9999 });
            vm.ShowCompleted = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            // Multi-category cross-view defaults to grouped with visible selected toggle.
            Assert.True(desktopToggle.IsVisible);
            Assert.Contains("selected", desktopToggle.Classes);

            var headers = cards.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Name == "GroupHeader")
                .ToList();
            Assert.Equal(4, headers.Count);

            var headerTitles = headers
                .Select(h => h.GetVisualDescendants().OfType<TextBlock>().First().Text)
                .ToList();
            Assert.Equal(["需我决策", "Focus Todo", "产品研发", "团队协作"], headerTitles);

            // NeedsYou pinned row KEEPS its inline category badge; regular category group rows OMIT duplicate badge.
            Border CardOf(string id) => cards.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Tag is Todo t && t.Id == id);
            var needBadge = CardOf("team-need").GetVisualDescendants().OfType<Border>()
                .Single(b => b.Name == "CategoryBadge");
            Assert.Equal("团队协作", needBadge.GetVisualDescendants().OfType<TextBlock>().Single().Text);
            Assert.DoesNotContain(CardOf("def-open").GetVisualDescendants().OfType<Border>(), b => b.Name == "CategoryBadge");
            Assert.DoesNotContain(CardOf("dev-open").GetVisualDescendants().OfType<Border>(), b => b.Name == "CategoryBadge");
            Assert.DoesNotContain(CardOf("team-open").GetVisualDescendants().OfType<Border>(), b => b.Name == "CategoryBadge");

            // Completed section stays flat and retains inline category badge.
            var doneBadge = CardOf("dev-done").GetVisualDescendants().OfType<Border>()
                .Single(b => b.Name == "CategoryBadge");
            Assert.Equal("产品研发", doneBadge.GetVisualDescendants().OfType<TextBlock>().Single().Text);

            // Regular category group headers carry unified 6px GroupCategoryBadge.
            var devHeaderBadge = headers[2].GetVisualDescendants().OfType<Border>()
                .Single(b => b.Name == "GroupCategoryBadge");
            Assert.Equal(new CornerRadius(6), devHeaderBadge.CornerRadius);
            var devTone = CategoryPalette.Resolve(devId, vm.Store.Lists);
            var expectedDevInk = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(
                Application.Current!.FindResource(Application.Current!.ActualThemeVariant, devTone.InkKey)).Color;
            Assert.Equal(expectedDevInk,
                Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(
                    devHeaderBadge.GetVisualDescendants().OfType<AppIcon>().Single().Foreground).Color);

            // Click desktop toggle -> immediately switches to flat view & persists false to desktop-settings.json.
            Click(window, desktopToggle);
            await view.DrainAsync();
            window.UpdateLayout();
            Assert.False(vm.Settings.GroupByCategory);
            Assert.DoesNotContain("selected", desktopToggle.Classes);
            Assert.DoesNotContain(cards.GetVisualDescendants().OfType<Button>(), b => b.Name == "GroupHeader");
            Assert.Single(CardOf("def-open").GetVisualDescendants().OfType<Border>(), b => b.Name == "CategoryBadge");
            Assert.Single(CardOf("dev-open").GetVisualDescendants().OfType<Border>(), b => b.Name == "CategoryBadge");
            Assert.False((await new DesktopSettingsStore(paths).ReadAsync()).GroupByCategory);

            // Drawer mode exposes compact toggle inside bounds; clicking switches back to grouped & persists true.
            drawer.ShowDrawer();
            window.Width = 380;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(380, window.Bounds.Width);
            Assert.True(drawerToggle.IsVisible);
            var drawerToggleRight = drawerToggle.TranslatePoint(new Point(drawerToggle.Bounds.Width, 0), window)!.Value.X;
            Assert.True(drawerToggleRight <= 380.5, $"Drawer group toggle clipped at right={drawerToggleRight}");

            Click(window, drawerToggle);
            await view.DrainAsync();
            window.UpdateLayout();
            Assert.True(vm.Settings.GroupByCategory);
            Assert.Contains("selected", drawerToggle.Classes);
            Assert.Equal(4, cards.GetVisualDescendants().OfType<Button>().Count(b => b.Name == "GroupHeader"));
            Assert.True((await new DesktopSettingsStore(paths).ReadAsync()).GroupByCategory);

            // Filtering into a single category hides toggles and disables grouping.
            vm.SelectList(devId);
            window.UpdateLayout();
            Assert.False(drawerToggle.IsVisible);
            Assert.DoesNotContain(cards.GetVisualDescendants().OfType<Button>(), b => b.Name == "GroupHeader");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ClickingGroupHeaderCollapsesAndExpandsSectionAndPersistsAcrossViewSwitches()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.CreateListAsync("产品研发");
        var devId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);
        await vm.AddAsync(new Todo("def-1", "默认项", 1));
        await vm.AddAsync(new Todo("dev-1", "研发项一", 2) { List = devId });
        await vm.AddAsync(new Todo("dev-2", "研发项二", 3) { List = devId });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var cards = view.FindControl<StackPanel>("Cards")!;
            Button DevHeader() => cards.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == "GroupHeader" &&
                             b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "产品研发"));

            Assert.Equal(3, cards.GetVisualDescendants().OfType<Border>().Count(b => b.Tag is Todo));
            Assert.Equal(AppIconKind.ChevronDown, DevHeader().GetVisualDescendants().OfType<AppIcon>().First().Kind);

            // Collapse "产品研发"
            Click(window, DevHeader());
            window.UpdateLayout();
            var visibleAfterCollapse = cards.GetVisualDescendants().OfType<Border>()
                .Where(b => b.Tag is Todo).Select(b => ((Todo)b.Tag!).Id).ToList();
            Assert.Equal(["def-1"], visibleAfterCollapse);
            Assert.Equal(AppIconKind.ChevronRight, DevHeader().GetVisualDescendants().OfType<AppIcon>().First().Kind);

            // Switch views and return -> collapse state preserved
            Click(window, view.FindControl<Button>("NavNeeds")!);
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("NavAll")!);
            window.UpdateLayout();
            Assert.Equal(["def-1"], cards.GetVisualDescendants().OfType<Border>()
                .Where(b => b.Tag is Todo).Select(b => ((Todo)b.Tag!).Id).ToList());
            Assert.Equal(AppIconKind.ChevronRight, DevHeader().GetVisualDescendants().OfType<AppIcon>().First().Kind);

            // Expand "产品研发" back
            Click(window, DevHeader());
            window.UpdateLayout();
            Assert.Equal(3, cards.GetVisualDescendants().OfType<Border>().Count(b => b.Tag is Todo));
            Assert.Equal(AppIconKind.ChevronDown, DevHeader().GetVisualDescendants().OfType<AppIcon>().First().Kind);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true, 360, true)]
    [InlineData(true, 360, false)]
    [InlineData(false, 860, true)]
    [InlineData(false, 860, false)]
    public async Task LongCategoryNameStaysWithinBoundsInBothGroupedAndFlatViews(
        bool drawerMode,
        double width,
        bool groupByCategory)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.SaveSettingsAsync(vm.Settings with { GroupByCategory = groupByCategory });
        var longCat = new string('超', 40);
        await vm.CreateListAsync(longCat);
        var catId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);
        await vm.AddAsync(new Todo("t1", "验证长分类名称在窄宽窗均不裁切溢出", 1)
        {
            List = catId,
            Priority = "urgent",
            Bot = new("Shirley")
        });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        if (drawerMode) drawer.ShowDrawer();
        else drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = width, Height = 740 };
        window.Show();
        try
        {
            using var snap = Capture.Snapshot(view);
            var cards = view.FindControl<StackPanel>("Cards")!;
            if (groupByCategory)
            {
                var header = cards.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "GroupHeader");
                var right = header.TranslatePoint(new Point(header.Bounds.Width, 0), window)!.Value.X;
                Assert.True(right <= width + 0.5, $"Group header overflowed width={width}: right={right}");
            }
            else
            {
                var badge = cards.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CategoryBadge");
                var right = badge.TranslatePoint(new Point(badge.Bounds.Width, 0), window)!.Value.X;
                Assert.True(right <= width + 0.5, $"Inline badge overflowed width={width}: right={right}");
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task GroupedModeDragReordersWithinGroupMovesAcrossGroupHeaderOrCardAndIgnoresInvalidTargets()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.CreateListAsync("产品研发");
        var devId = vm.CurrentList;
        await vm.CreateListAsync("团队协作");
        var teamId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);

        await vm.AddAsync(new Todo("def-1", "默认一", 1));
        await vm.AddAsync(new Todo("def-2", "默认二", 2));
        await vm.AddAsync(new Todo("dev-1", "研发一", 3) { List = devId });
        await vm.AddAsync(new Todo("team-1", "协作一", 4) { List = teamId });
        await vm.AddAsync(new Todo("team-need", "协作决策", 5)
        {
            List = teamId,
            BotItem = new("Shirley", 408) { Status = "needs_you", Summary = "待确认" }
        });

        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var cards = view.FindControl<StackPanel>("Cards")!;

            Border CardOf(string id) => cards.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Tag is Todo t && t.Id == id);
            Button HeaderOf(string title) => cards.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == "GroupHeader" &&
                             b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == title));

            void DragControlTo(Control source, Control target, double startX = 120)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                // Start near the text center of the card (avoid checkbox/buttons on the edges)
                var start = source.TranslatePoint(new Point(Math.Min(startX, source.Bounds.Width * 0.4), source.Bounds.Height * 0.5), window)!.Value;
                var end = target.TranslatePoint(new Point(Math.Min(120, target.Bounds.Width * 0.4), target.Bounds.Height * 0.5), window)!.Value;
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(new Point(start.X + 12, start.Y + 4), RawInputModifiers.LeftMouseButton);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.MouseUp(end, MouseButton.Left);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }

            // 1. Same category group drag -> triggers ReorderAsync
            DragControlTo(CardOf("def-1"), CardOf("def-2"));
            await view.DrainAsync();
            window.UpdateLayout();
            Assert.Equal(TodoSort.Manual, vm.Query.Sort);
            Assert.Equal(["def-2", "def-1"],
                vm.OpenGroups.Single(g => g.ListId == "default").Items.Select(t => t.Id));
            Assert.Null(vm.Store.Todos.Single(t => t.Id == "def-1").List);
            Assert.Equal("已调整顺序", vm.UndoLabel);

            // 2. Drag card onto ANOTHER category group header -> triggers MoveAsync
            DragControlTo(CardOf("def-1"), HeaderOf("产品研发"));
            await view.DrainAsync();
            window.UpdateLayout();
            Assert.Equal(devId, vm.Store.Todos.Single(t => t.Id == "def-1").List);
            Assert.Equal("已移动待办", vm.UndoLabel);

            // 3. Drag card onto a card in ANOTHER category group -> triggers MoveAsync
            DragControlTo(CardOf("def-2"), CardOf("team-1"));
            await view.DrainAsync();
            window.UpdateLayout();
            Assert.Equal(teamId, vm.Store.Todos.Single(t => t.Id == "def-2").List);
            Assert.Equal("已移动待办", vm.UndoLabel);

            // 4. Dragging onto COLLAPSED category group header still triggers MoveAsync
            Click(window, HeaderOf("产品研发"));
            window.UpdateLayout();
            Assert.True(vm.IsGroupCollapsed(TodoGroupSection.CategoryGroupKey(devId)));
            DragControlTo(CardOf("team-1"), HeaderOf("产品研发"));
            await view.DrainAsync();
            window.UpdateLayout();
            Assert.Equal(devId, vm.Store.Todos.Single(t => t.Id == "team-1").List);

            // Expand 产品研发 back for invalid-target checks
            Click(window, HeaderOf("产品研发"));
            window.UpdateLayout();

            // 5. The pinned header has no category to move into.
            long revBefore = vm.UndoRevision;
            DragControlTo(CardOf("def-1"), HeaderOf("需我决策"));
            await view.DrainAsync();
            Assert.Equal(devId, vm.Store.Todos.Single(t => t.Id == "def-1").List);
            Assert.Equal(revBefore, vm.UndoRevision);

            // Offset the next press so Headless treats it as a new drag after the header drop.
            DragControlTo(CardOf("def-1"), CardOf("team-need"), startX: 160);
            await view.DrainAsync();
            window.UpdateLayout();
            Assert.Equal(teamId, vm.Store.Todos.Single(t => t.Id == "def-1").List);
            Assert.Equal("已移动待办", vm.UndoLabel);

            // The pinned card and the category header are both now in the source category.
            revBefore = vm.UndoRevision;
            DragControlTo(CardOf("def-1"), CardOf("team-need"));
            await view.DrainAsync();
            DragControlTo(CardOf("def-1"), HeaderOf("团队协作"), startX: 160);
            await view.DrainAsync();
            Assert.Equal(teamId, vm.Store.Todos.Single(t => t.Id == "def-1").List);
            Assert.Equal(revBefore, vm.UndoRevision);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DragFromDefaultOntoPinnedNeedsYouCardPersistsItsActualCategory()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.CreateListAsync("研发");
        var devId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);
        await vm.AddAsync(new Todo("default-source", "默认待办", 1));
        await vm.AddAsync(new Todo("dev-decision", "研发决策", 2)
        {
            List = devId,
            BotItem = new("Shirley", 408) { Status = "needs_you", Summary = "待确认" }
        });

        using var drawer = new DrawerStateMachine(vm.Clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var cards = view.FindControl<StackPanel>("Cards")!;
            Border CardOf(string id) =>
                cards.Children.OfType<Border>().Single(b => b.Tag is Todo t && t.Id == id);
            Point DragPoint(Control card) =>
                card.TranslatePoint(new Point(120, card.Bounds.Height / 2), window)!.Value;

            var start = DragPoint(CardOf("default-source"));
            var target = CardOf("dev-decision");
            var end = DragPoint(target);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Assert.True(target.Opacity < 1, "The pinned card should highlight as a valid drop target.");
            window.MouseUp(end, MouseButton.Left);
            await view.DrainAsync();

            var persisted = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.Equal(devId, persisted.Todos.Single(t => t.Id == "default-source").List);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CategoryGroupingFocusedOffscreenSnapshotsRenderGroupedFlatAndLightModesCleanly()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.FromHours(8)));
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var today = DateOnly.FromDateTime(clock.GetUtcNow().LocalDateTime).ToString("yyyy-MM-dd");
        var yesterday = DateOnly.FromDateTime(clock.GetUtcNow().LocalDateTime).AddDays(-1).ToString("yyyy-MM-dd");
        var tomorrow = DateOnly.FromDateTime(clock.GetUtcNow().LocalDateTime).AddDays(1).ToString("yyyy-MM-dd");

        var vm = new MainViewModel(paths, clock);
        await vm.RenameAsync("default", "收件箱");
        await vm.CreateListAsync("产品研发");
        var devId = vm.CurrentList;
        await vm.CreateListAsync("团队协作");
        var teamId = vm.CurrentList;
        await vm.CreateListAsync("客户现场");
        var fieldId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);

        await vm.AddAsync(new Todo("n1", "拍板跨分类徽章色板与分组折叠默认态", now - 600_000)
        {
            List = devId,
            Priority = "high",
            Due = today,
            Bot = new("Shirley"),
            BotItem = new("Shirley", 412)
            {
                Status = "needs_you",
                Summary = "确认深/浅色无冲突分类色板与分组头折叠交互细节"
            }
        });
        await vm.AddAsync(new Todo("n2", "确认发版窗口是否合并本周客户热修补丁", now - 500_000)
        {
            List = "default",
            Priority = "medium",
            Bot = new("CEO"),
            BotItem = new("CEO", 89)
            {
                Status = "needs_you",
                Summary = "等待确认是否随本批次一起发版"
            }
        });
        await vm.AddAsync(new Todo("d1", "整理下周版本评审议程并同步给各模块负责人", now - 400_000)
        {
            List = "default",
            Due = tomorrow
        });
        await vm.AddAsync(new Todo("dev1", "修复高 DPI 下分组切换与斜切槽位合拢边界", now - 350_000)
        {
            List = devId,
            Priority = "urgent",
            Due = today,
            Bot = new("小星")
        });
        await vm.AddAsync(new Todo("dev2", "补齐跨组拖拽移分类的 Headless 自动化回归用例", now - 300_000)
        {
            List = devId,
            Priority = "medium",
            Due = tomorrow,
            Bot = new("小星")
        });
        await vm.AddAsync(new Todo("team1", "同步设计系统语义色规范，避免分类色与告警色撞车", now - 250_000)
        {
            List = teamId,
            Priority = "high",
            Due = yesterday,
            Bot = new("Turtle")
        });
        await vm.AddAsync(new Todo("field1", "回访产线调试团队核对桌面端右侧抽屉可读性", now - 200_000)
        {
            List = fieldId,
            Priority = "low",
            Bot = new("CEO")
        });
        await vm.AddAsync(new Todo("field2", "收集客户现场多分类日常使用反馈清单", now - 180_000)
        {
            List = fieldId
        });

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer, clock);
        var window = new Window { Content = view, Width = 1140, Height = 740, SystemDecorations = SystemDecorations.None };
        window.Show();
        try
        {
            var exportDir = Environment.GetEnvironmentVariable("FOCUS_TODO_PR3_SHOT_DIR");
            if (!string.IsNullOrWhiteSpace(exportDir))
                Directory.CreateDirectory(exportDir);

            // 1. Dark Desktop Grouped View (Needs you pinned + multi-category headers + collapsed "客户现场")
            await vm.SaveSettingsAsync(vm.Settings with { Theme = "dark", GroupByCategory = true });
            vm.ToggleGroupCollapsed(TodoGroupSection.CategoryGroupKey(fieldId));
            using var darkGrouped = Capture.Snapshot(view);
            Assert.True(darkGrouped.PixelSize.Width > 0 && darkGrouped.PixelSize.Height > 0);
            if (!string.IsNullOrWhiteSpace(exportDir))
                darkGrouped.Save(Path.Combine(exportDir, "01-dark-grouped-categories.png"));

            // 2. Dark Desktop Flat View (6px light-bordered icon badges including default + Bot capsules + urgent/high)
            await vm.SaveSettingsAsync(vm.Settings with { Theme = "dark", GroupByCategory = false });
            using var darkFlat = Capture.Snapshot(view);
            Assert.True(darkFlat.PixelSize.Width > 0 && darkFlat.PixelSize.Height > 0);
            if (!string.IsNullOrWhiteSpace(exportDir))
                darkFlat.Save(Path.Combine(exportDir, "02-dark-flat-category-badges.png"));

            // 3. Light Right Drawer Grouped View (Light contrast of inline badges in Needs you + group headers + drawer toggle)
            await vm.SaveSettingsAsync(vm.Settings with { Theme = "light", GroupByCategory = true });
            drawer.ShowDrawer();
            window.Width = 420;
            window.Height = 780;
            using var lightDrawer = Capture.Snapshot(view);
            Assert.True(lightDrawer.PixelSize.Width > 0 && lightDrawer.PixelSize.Height > 0);
            if (!string.IsNullOrWhiteSpace(exportDir))
                lightDrawer.Save(Path.Combine(exportDir, "03-light-drawer-grouped-categories.png"));
        }
        finally { window.Close(); }
    }
}
