using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Logging;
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
        var startup = new Startup();
        var view = new MainView(vm, drawer) { Startup = startup };
        var window = new Window { Content = view, Width = 420, Height = 860 };
        window.Show();
        try
        {
            view.ShowSettings();
            window.UpdateLayout();
            T Named<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(x => x.Name == name);
            Named<NumericUpDown>("ArchiveDays").Value = 17;
            Named<CheckBox>("Login").IsChecked = true;
            Named<CheckBox>("AutoTick").IsChecked = true;
            Named<CheckBox>("Reminders").IsChecked = false;
            Named<ComboBox>("ThemeChoice").SelectedIndex = 1;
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
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 420, Height = 850 };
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
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task DrawerRendersBoundCountAndThemeSwitchWithoutBindingErrors()
    {
        var errors = new BindingErrors();
        var original = Logger.Sink;
        Logger.Sink = errors;
        var window = new Window { Width = 420, Height = 800 };
        try
        {
            var vm = new MainViewModel(paths, TimeProvider.System);
            await vm.ImportAsync("""
                {"format":"focus-todo","todos":[{"id":"a","text":"验收","botItem":{"botName":"Sam","itemNumber":8,"status":"needs_you"}}]}
                """);
            using var drawer = new DrawerStateMachine(TimeProvider.System);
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
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 420, Height = 860 };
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
            Assert.Contains("1/2", labels);
            Assert.DoesNotContain(labels, s => s?.Contains("private-project") == true || s?.Contains("TODO-") == true);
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
        shell.Start("expanded");
        shell.Main.UpdateLayout();
        var line = shell.View.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == summary);
        var status = line.FindAncestorOfType<Button>()!;
        var tip = Assert.IsType<TextBlock>(ToolTip.GetTip(status));
        Assert.Contains(summary, tip.Text);
    }

    [AvaloniaFact]
    public async Task CardFadesLongTextAndOpensConfirmationToContinueLinkedChat()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("1", "正文\n第二行\n第三行\n第四行\n第五行\n第六行")
        {
            Bot = new("Sam"),
            BotItem = new("Sam", 42) { Status = "needs_you", ChatId = "chat", Title = "完整标题", Summary = "确认版本" },
            BotChat = new("Sam", 1) { ChatId = "chat", Title = "重复回链" }
        });
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 420, Height = 840 };
        window.Show();
        try
        {
            using var frame = Capture.Snapshot(view);
            T Named<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(x => x.Name == name);
            Assert.NotNull(Named<Border>("Preview").OpacityMask);
            var labels = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("Sam #42", labels);
            Assert.Contains("确认版本", labels);
            Assert.DoesNotContain("重复回链", labels);
            Assert.DoesNotContain("完整标题", labels);
            Click(window, Named<Button>("ExpandText"));
            window.UpdateLayout();
            Assert.Null(Named<Border>("Preview").OpacityMask);
            Click(window, Named<Button>("Send"));
            window.UpdateLayout();
            Assert.True(Named<CheckBox>("ContinueChat").IsChecked);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ToolbarNavigatesListsNeedsAndCompletedWithDrawerControls()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync(new Todo("a", "决策") { BotItem = new("Lee", 1) { Status = "needs_you" } });
        await vm.CreateListAsync("产品");
        await vm.AddAsync("产品任务");
        await vm.ToggleDoneAsync(vm.Open.Single());
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.Enter();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 420, Height = 860 };
        window.Show();
        try
        {
            void Press(string name)
            {
                window.UpdateLayout();
                Click(window, view.GetVisualDescendants().OfType<Button>().Single(x => x.Name == name));
            }
            Press("NeedsButton");
            Assert.Equal("决策", Assert.Single(vm.Open).Text);
            Press("Pin");
            Assert.Equal(DrawerState.Pinned, drawer.State);
            Press("Wide");
            Assert.Equal(DrawerState.WideWindow, drawer.State);
            Press("History");
            Assert.Equal(DoneRange.Today, vm.Query.Completed);
            Press("History");
            Press("CompletedHeader");
            Assert.True(vm.CompletedVisible);
            Press("SearchButton");
            Assert.True(view.FindControl<TextBox>("Search")!.IsVisible);
            Press("Filter");
            Assert.True(view.FindControl<Border>("Overlay")!.IsVisible);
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
        shell.Start("wide");
        OpenCardEditor(shell);

        var external = new FocusTodoStoreRepository(paths);
        var before = await external.ReadAsync();
        var changed = before.Todos.Single() with { List = list, Tags = ["同步", "待确认"], Color = "blue" };
        await external.SaveAsync(before, before with { Todos = [changed] });
        await vm.RefreshAsync();
        shell.View.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor").Text = "修订正文";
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
    public async Task QuickAddKeepsDraftAndRefocusesEditor(bool existing)
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        if (existing) await vm.AddAsync(new Todo("original", "原文"));
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        using var shell = new DrawerShell(vm, drawer);
        shell.Start("wide");
        if (existing) OpenCardEditor(shell);
        else shell.QuickAdd();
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
        if (existing) Assert.Equal("original", saved.Id);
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
        shell.Start("wide");
        OpenCardEditor(shell);
        var fields = shell.View.GetVisualDescendants();
        fields.OfType<TextBox>().Single(t => t.Name == "Editor").Text = "修改后";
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
        vm.Query = new();
        await vm.AddAsync("拖到分类");
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 450, Height = 800 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var source = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "拖到分类");
            var tab = view.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "里程碑  0");
            var moved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Open.Single().List == list) moved.TrySetResult(); };
            var start = source.TranslatePoint(new Point(7, 7), window)!.Value;
            var end = tab.TranslatePoint(new Point(10, 10), window)!.Value;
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
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 420, Height = 850 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Click(window, view.FindControl<Button>("AddList")!);
            window.UpdateLayout();
            TextBox Field(string name) => view.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == name);
            Field("ListName").Text = "迭代";
            var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Query.List != null) created.TrySetResult(); };
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await created.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal("迭代", vm.Store.Lists.Last().Title);
            view.QuickAdd();
            window.UpdateLayout();
            Field("Editor").Text = "排期";
            Field("Tags").Text = "版本, 发布";
            Field("Due").Text = "2027-01-31";
            Field("BotName").Text = "Zoey";
            var added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, _) => { if (vm.Open.Any()) added.TrySetResult(); };
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await added.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var todo = Assert.Single(vm.Open);
            Assert.Equal("Zoey", todo.Bot?.Name);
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
        shell.Main.Width = 875;
        shell.Main.Height = 665;
        shell.Main.Position = new(41, 59);
        drawer.ToggleWide();
        Assert.True(vm.Settings.Pinned);
        Assert.Equal(420, shell.Main.Width);
        drawer.ToggleWide();
        Assert.Equal(875, shell.Main.Width);
        Assert.Equal(665, shell.Main.Height);
        Assert.Equal(new PixelPoint(41, 59), shell.Main.Position);
        await vm.SaveSettingsAsync(vm.Settings);
    }

    [AvaloniaFact]
    public async Task CaptureWritesFourDistinctPngsWithoutChangingTheIsolatedStore()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync("离屏\n1\n2\n3\n4\n5\n6\n7");
        var original = await File.ReadAllTextAsync(paths.StoreFile);
        var output = Path.Combine(paths.Directory, "shots");
        Capture.Render(vm, output);
        var files = Directory.GetFiles(output, "*.png").Order().ToList();
        Assert.Equal(4, files.Count);
        Assert.Equal(4, files.Select(f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))).Distinct().Count());
        Assert.Equal(original, await File.ReadAllTextAsync(paths.StoreFile));
        Assert.False(File.Exists(paths.SettingsFile));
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
        shell.Start("wide");
        shell.Main.Width = 800;
        shell.Main.Height = 600;
        await shell.FlushAsync();
        var restored = new MainViewModel(paths, TimeProvider.System);
        await restored.LoadAsync();
        Assert.Equal(800, restored.Settings.WideWidth);
        Assert.Equal(600, restored.Settings.WideHeight);
    }
}
