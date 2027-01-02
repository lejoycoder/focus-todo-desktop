using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using FocusTodo.Core;

namespace FocusTodo.Desktop;

public enum SmartView { All, NeedsYou, TodayDone, BoundBot, Archived }
public enum CompletedTimeScope { All, Today, LastSevenDays }
public sealed record BotFocusSummary(string Name, int OpenCount);

public sealed partial class MainViewModel(StorePaths paths, TimeProvider clock) : ObservableObject
{
    private readonly FocusTodoStoreRepository repository = new(paths);
    private readonly SemaphoreSlim writes = new(1);
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().LocalDateTime);
    private DateOnly lastObservedDate = DateOnly.FromDateTime(clock.GetUtcNow().LocalDateTime);
    public TimeProvider Clock => clock;
    public DateOnly TodayDate => Today;

    [ObservableProperty] private TodoQuery query = new();
    [ObservableProperty] private bool showCompleted;
    [ObservableProperty] private SmartView activeSmartView = SmartView.All;
    [ObservableProperty] private CompletedTimeScope completedScope = CompletedTimeScope.All;
    [ObservableProperty] private string quickAddDraft = "";
    private BotRef? quickAddBotRef;
    public FocusTodoStore Store { get; private set; } = new();

    internal FocusTodoStore SwapMemoryStoreForPreview(FocusTodoStore preview)
    {
        var previous = Store;
        Store = preview;
        OnPropertyChanged(nameof(Store));
        OnPropertyChanged(nameof(NeedsCount));
        return previous;
    }

    private bool IsCompletedWithin(Todo todo, DoneRange range) =>
        TodoQuery.MatchesCompletedRange(todo, range, Today);

    public string? FormatDoneTime(long? doneAt)
    {
        if (!TodoQuery.TryToLocalDateTime(doneAt, out var local)) return null;
        var date = DateOnly.FromDateTime(local);
        if (date == Today) return $"今天 {local:HH:mm}";
        if (date == Today.AddDays(-1)) return "昨天";
        var days = Today.DayNumber - date.DayNumber;
        if (days is > 1 and <= 7) return $"{days} 天前";
        return date.Year == Today.Year ? date.ToString("MM/dd") : date.ToString("yyyy-MM-dd");
    }

    private IEnumerable<Todo> Results
    {
        get
        {
            IEnumerable<Todo> source = ActiveSmartView switch
            {
                SmartView.Archived => Store.Todos.Where(t => t.ArchivedAt != null),
                SmartView.NeedsYou => Store.Todos.Where(t => !t.Done && t.ArchivedAt == null && t.BotItem?.Status == "needs_you"),
                SmartView.TodayDone => Store.Todos.Where(t => t.Done && t.ArchivedAt == null && IsCompletedWithin(t, DoneRange.Today)),
                SmartView.BoundBot => Store.Todos.Where(t => TodoQuery.ResolvedBotName(t) != null),
                _ => ArchivedOnly ? Store.Todos.Where(t => t.ArchivedAt != null) : Store.Todos
            };
            return (Query with
            {
                IncludeArchived = ArchivedOnly || ActiveSmartView == SmartView.Archived ||
                    (Query.Completed != DoneRange.Any && Settings.IncludeArchived)
            }).Apply(source, Today);
        }
    }

    public IEnumerable<Todo> Open => Results.Where(t => !t.Done);
    public IEnumerable<Todo> Completed => Results.Where(t => t.Done);
    public bool CanGroupByCategory => Store.Lists.Count > 1 && Query.List == null &&
        !ArchivedOnly && ActiveSmartView is not (SmartView.TodayDone or SmartView.Archived);
    public bool IsGroupedByCategory => CanGroupByCategory && Settings.GroupByCategory;
    public bool PinNeedsYouInGroups => ActiveSmartView != SmartView.NeedsYou;
    public IReadOnlyList<TodoGroupSection> OpenGroups => IsGroupedByCategory
        ? CategoryGroupProjection.Project(Open.ToList(), Store.Lists, pinNeedsYou: PinNeedsYouInGroups)
        : [];
    public IEnumerable<Todo> VisibleCompleted =>
        ArchivedOnly || ActiveSmartView == SmartView.TodayDone || Query.Completed != DoneRange.Any
            ? Completed
            : CompletedScope switch
            {
                CompletedTimeScope.Today => Completed.Where(t => IsCompletedWithin(t, DoneRange.Today)),
                CompletedTimeScope.LastSevenDays => Completed.Where(t => IsCompletedWithin(t, DoneRange.LastSevenDays)),
                _ => Completed
            };

    public bool CompletedVisible => ShowCompleted || ArchivedOnly || ActiveSmartView is SmartView.Archived or SmartView.TodayDone ||
        Query.Completed != DoneRange.Any || (!string.IsNullOrWhiteSpace(Query.Search) && Completed.Any());

    internal static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static BotRef? NormalizeBotRef(BotRef? bot)
    {
        if (bot == null || string.IsNullOrWhiteSpace(bot.Name)) return null;
        return new BotRef(bot.Name.Trim(), NormalizeOptional(bot.Id), NormalizeOptional(bot.Server));
    }

    internal static BotRef? NormalizeBotName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : new BotRef(name.Trim());

    public BotRef? QuickAddBotRef
    {
        get => quickAddBotRef;
        set
        {
            var normalized = NormalizeBotRef(value);
            var previousName = quickAddBotRef?.Name;
            if (!SetProperty(ref quickAddBotRef, normalized)) return;
            if (!string.Equals(previousName, normalized?.Name, StringComparison.Ordinal))
                OnPropertyChanged(nameof(QuickAddBot));
        }
    }

    public string? QuickAddBot
    {
        get => quickAddBotRef?.Name;
        set => QuickAddBotRef = NormalizeBotName(value);
    }

    partial void OnQueryChanged(TodoQuery? oldValue, TodoQuery newValue)
    {
        if (!string.Equals(oldValue?.Bot, newValue.Bot, StringComparison.OrdinalIgnoreCase))
            QuickAddBotRef = NormalizeBotName(newValue.Bot);
    }

    partial void OnArchivedOnlyChanged(bool value)
    {
        if (value) ActiveSmartView = SmartView.Archived;
        else if (ActiveSmartView == SmartView.Archived) ActiveSmartView = SmartView.All;
    }

    partial void OnActiveSmartViewChanged(SmartView value)
    {
        ArchivedOnly = value == SmartView.Archived;
    }

    public void SelectSmartView(SmartView view)
    {
        ActiveSmartView = view;
        ArchivedOnly = view == SmartView.Archived;
        Query = Query with { List = null, Completed = DoneRange.Any, Bot = null, Unbound = false };
        QuickAddBotRef = null;
    }

    public void SelectList(string? listId)
    {
        ActiveSmartView = SmartView.All;
        ArchivedOnly = false;
        Query = Query with { List = listId };
    }

    public void ToggleBotFocus(string botName)
    {
        if (string.Equals(Query.Bot, botName, StringComparison.OrdinalIgnoreCase))
        {
            ClearBotFocus();
            return;
        }
        var nextView = ActiveSmartView is SmartView.Archived or SmartView.TodayDone ? SmartView.All : ActiveSmartView;
        ActiveSmartView = nextView;
        ArchivedOnly = false;
        var normalized = NormalizeBotName(botName);
        Query = Query with { Bot = normalized?.Name, Unbound = false, Completed = DoneRange.Any };
        QuickAddBotRef = normalized;
    }

    public void ClearBotFocus()
    {
        QuickAddBotRef = null;
        if (Query.Bot == null && !Query.Unbound) return;
        Query = Query with { Bot = null, Unbound = false };
    }

    public string CurrentViewTitle => Query.List != null
        ? Store.Lists.FirstOrDefault(l => l.Id == Query.List)?.Title ?? "全部待办"
        : ActiveSmartView switch
        {
            SmartView.NeedsYou => "需我决策",
            SmartView.TodayDone => "今天完成",
            SmartView.BoundBot => "已绑 Bot",
            SmartView.Archived => "已归档",
            _ => Query.Bot is { Length: > 0 } bot ? $"{bot} 的待办" : "全部待办"
        };

    public int AllOpenCount => Store.Todos.Count(t => !t.Done && t.ArchivedAt == null);
    public int TodayDoneCount => Store.Todos.Count(t => t.Done && t.ArchivedAt == null && IsCompletedWithin(t, DoneRange.Today));
    public int BoundBotCount => Store.Todos.Count(t => !t.Done && t.ArchivedAt == null &&
        TodoQuery.ResolvedBotName(t) != null);
    public int ArchivedCount => Store.Todos.Count(t => t.ArchivedAt != null);
    public int ListOpenCount(string listId) => Store.Todos.Count(t => !t.Done && t.ArchivedAt == null &&
        (t.List ?? "default") == listId);

    public IReadOnlyList<BotFocusSummary> ActiveBots
    {
        get
        {
            var counts = new Dictionary<string, (string Display, int Open, int FirstIndex)>(StringComparer.OrdinalIgnoreCase);
            int index = 0;
            foreach (var todo in Store.Todos)
            {
                index++;
                if (todo.ArchivedAt != null) continue;
                var name = TodoQuery.ResolvedBotName(todo);
                if (name == null) continue;
                if (!counts.TryGetValue(name, out var entry))
                    entry = (name, 0, index);
                if (!todo.Done) entry.Open++;
                counts[name] = entry;
            }
            if (Query.Bot is string active && !string.IsNullOrWhiteSpace(active) && !counts.ContainsKey(active))
                counts[active] = (active, 0, int.MaxValue);
            return counts.Values
                .OrderBy(v => v.FirstIndex)
                .Select(v => new BotFocusSummary(v.Display, v.Open))
                .ToList();
        }
    }

    internal IReadOnlyList<BotRef> LocalActiveBotCandidates()
    {
        var candidates = new List<BotRef>();
        foreach (var todo in Store.Todos)
        {
            if (todo.ArchivedAt != null) continue;
            var candidate = ResolveLocalBotRef(todo);
            if (candidate == null) continue;
            MergeLocalBotCandidate(candidates, candidate);
        }
        if (NormalizeBotName(Query.Bot) is { } focused &&
            !candidates.Any(c => string.Equals(c.Name, focused.Name, StringComparison.OrdinalIgnoreCase)))
        {
            candidates.Add(focused);
        }
        return candidates;
    }

    private static BotRef? ResolveLocalBotRef(Todo todo)
    {
        if (NormalizeBotRef(todo.Bot) is { } bot) return bot;
        if (todo.BotItem is { } item && !string.IsNullOrWhiteSpace(item.BotName))
            return new BotRef(item.BotName.Trim(), NormalizeOptional(item.BotId));
        if (todo.BotChat is { } chat && !string.IsNullOrWhiteSpace(chat.BotName))
            return new BotRef(chat.BotName.Trim(), NormalizeOptional(chat.BotId), NormalizeOptional(chat.Server));
        return null;
    }

    private static void MergeLocalBotCandidate(List<BotRef> candidates, BotRef candidate)
    {
        for (int i = 0; i < candidates.Count; i++)
        {
            var existing = candidates[i];
            if (!string.Equals(existing.Server, candidate.Server, StringComparison.OrdinalIgnoreCase))
                continue;
            if (existing.Id != null && candidate.Id != null)
            {
                if (string.Equals(existing.Id, candidate.Id, StringComparison.Ordinal))
                    return;
                continue;
            }
            if (!string.Equals(existing.Name, candidate.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (existing.Id == null && candidate.Id != null)
                candidates[i] = candidate;
            return;
        }
        candidates.Add(candidate);
    }

    private int submittingQuickAdd;

    public async Task<bool> SubmitQuickAddAsync() => await SubmitQuickAddItemAsync() != null;

    public async Task<string?> SubmitQuickAddItemAsync()
    {
        var raw = QuickAddDraft;
        var text = raw.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (Interlocked.CompareExchange(ref submittingQuickAdd, 1, 0) != 0) return null;
        try
        {
            var list = Query.List;
            var id = NewId();
            await AddAsync(new Todo(id, text, Now)
            {
                List = list,
                Bot = QuickAddBotRef
            });
            if (string.Equals(QuickAddDraft, raw, StringComparison.Ordinal))
                QuickAddDraft = "";
            if (ActiveSmartView != SmartView.All) SelectSmartView(SmartView.All);
            return id;
        }
        finally { Volatile.Write(ref submittingQuickAdd, 0); }
    }

    private void Display(FocusTodoStore store)
    {
        var previous = Store;
        Store = store;
        lastObservedDate = Today;
        if (Reminder != null && Settings.DueReminders)
        {
            var waiting = previous.Todos.Where(t => t.BotItem?.Status == "needs_you").Select(t => t.Id).ToHashSet();
            Alert("Needs you", store.Todos.Where(t => !t.Done && t.ArchivedAt == null &&
                t.BotItem?.Status == "needs_you" && !waiting.Contains(t.Id)).Take(4));
        }
        if (Query.List != null && store.Lists.All(l => l.Id != Query.List))
            Query = Query with { List = null };
        OnPropertyChanged(nameof(Store));
        OnPropertyChanged(nameof(NeedsCount));
    }

    public StoreFileWatcher Watch(Action<Func<Task>> dispatch, Action<Exception> report) =>
        new(repository, Store, _ => dispatch(async () =>
        {
            // Read inside the write queue so delayed notifications never install a stale snapshot.
            try
            {
                Bridge?.Catalog.ExpireItems();
                await RefreshAsync();
                await SyncAsync();
            }
            catch (OperationCanceledException) when (Shutdown.IsCancellationRequested) { }
            catch (Exception e) { report(e); }
        }), e => dispatch(() => { report(e); return Task.CompletedTask; }));

    public async Task RefreshAsync()
    {
        await writes.WaitAsync();
        try { Display(await repository.ReadAsync()); }
        finally { writes.Release(); }
    }

    private async Task SaveAsync(FocusTodoStore before, FocusTodoStore after,
        string? label = null, TodoSort? previousSort = null, FocusTodoStore? undoBefore = null)
    {
        await writes.WaitAsync();
        try
        {
            var result = await repository.SaveAsync(before, after);
            var hadUndo = undo != null;
            undo = label == null ? null : (undoBefore ?? before, after, previousSort);
            UndoLabel = label;
            if (label != null || hadUndo) UndoRevision++;
            Display(result);
        }
        finally { writes.Release(); }
    }

    public int NeedsCount => Store.Todos.Count(t => !t.Done && t.ArchivedAt == null &&
        t.BotItem?.Status == "needs_you");

    public string CurrentList => Query.List ?? "default";
    public string ExportJson() => TodoTransfer.ExportJson(Store, Now);
    public string ExportMarkdown() => TodoTransfer.ExportMarkdown(Store, CurrentList);
    public Task ImportAsync(string source) => SaveAsync(Store,
        TodoTransfer.Import(source, Store, CurrentList, Now, Today));

    private readonly HashSet<string> expanded = [];
    public bool IsExpanded(Todo todo) => expanded.Contains(todo.Id);

    public void ToggleExpanded(Todo todo)
    {
        if (!expanded.Add(todo.Id)) expanded.Remove(todo.Id);
        OnPropertyChanged(nameof(IsExpanded));
    }

    private readonly HashSet<string> collapsedGroups = new(StringComparer.Ordinal);
    public bool IsGroupCollapsed(string groupKey) => collapsedGroups.Contains(groupKey);

    public void ToggleGroupCollapsed(string groupKey)
    {
        if (!collapsedGroups.Add(groupKey)) collapsedGroups.Remove(groupKey);
        OnPropertyChanged(nameof(IsGroupCollapsed));
    }

    public bool ExpandGroup(string groupKey)
    {
        if (!collapsedGroups.Remove(groupKey)) return false;
        OnPropertyChanged(nameof(IsGroupCollapsed));
        return true;
    }

    public Task ToggleGroupByCategoryAsync() =>
        SaveSettingsAsync(Settings with { GroupByCategory = !Settings.GroupByCategory });

    public static readonly Regex Step = new(@"^\s*[-*+] \[([ xX])\]\s*(.*)");

    public Task ToggleStepAsync(Todo todo, int line)
    {
        var lines = todo.Text.Split('\n');
        lines[line] = Step.Replace(lines[line], match =>
        {
            var mark = match.Groups[1];
            return match.Value[..mark.Index] + (mark.Value == " " ? "x" : " ") + match.Value[(mark.Index + 1)..];
        });
        return UpdateAsync(todo, todo with { Text = string.Join('\n', lines) });
    }

    private (FocusTodoStore Before, FocusTodoStore After, TodoSort? Sort)? undo;
    [ObservableProperty] private string? undoLabel;
    [ObservableProperty] private long undoRevision;

    public async Task UndoAsync()
    {
        if (undo is not { } edit) return;
        await SaveAsync(edit.After, edit.Before);
        if (edit.Sort is { } sort) Query = Query with { Sort = sort };
    }

    public Task MoveAsync(Todo item, string list) => UpdateAsync(item, item with { List = list });

    public Task ArchiveAsync(IEnumerable<Todo> items)
    {
        var ids = items.Select(t => t.Id).ToHashSet();
        return SaveAsync(Store, Store with
        {
            Todos = Store.Todos.Select(t => ids.Contains(t.Id) ? t with { ArchivedAt = Now } : t).ToList()
        }, "已归档");
    }

    public Task UnarchiveAsync(Todo item) => SaveAsync(Replace(item), Replace(item with { ArchivedAt = null }), "已移出归档");

    public Task DeleteAsync(IEnumerable<Todo> items)
    {
        var ids = items.Select(t => t.Id).ToHashSet();
        return SaveAsync(Store, Store with { Todos = Store.Todos.Where(t => !ids.Contains(t.Id)).ToList() },
            "已删除");
    }

    public async Task ReorderAsync(Todo source, Todo target)
    {
        var visible = (source.Done ? Completed : Open).ToList();
        var from = visible.FindIndex(t => t.Id == source.Id);
        var to = visible.FindIndex(t => t.Id == target.Id);
        if (from < 0 || to < 0 || from == to) return;
        var moving = visible[from];
        visible.RemoveAt(from);
        visible.Insert(to, moving);
        var ids = visible.Select(t => t.Id).ToHashSet();
        int i = 0;
        await SaveAsync(Store, Store with
        {
            Todos = Store.Todos.Select(t => ids.Contains(t.Id) ? visible[i++] : t).ToList()
        }, "已调整顺序", Query.Sort);
        Query = Query with { Sort = TodoSort.Manual };
    }

    private readonly DesktopSettingsStore preferences = new(paths);
    private readonly SemaphoreSlim settingWrites = new(1);
    [ObservableProperty] private DesktopSettings settings = new();
    [ObservableProperty] private bool archivedOnly;

    public async Task LoadAsync()
    {
        Settings = await preferences.ReadAsync();
        await RefreshAsync();
    }

    public async Task SaveSettingsAsync(DesktopSettings value)
    {
        Settings = value;
        await settingWrites.WaitAsync().ConfigureAwait(false);
        try { await preferences.SaveAsync(value).ConfigureAwait(false); }
        finally { settingWrites.Release(); }
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    public async Task CreateListAsync(string title)
    {
        var list = new TodoList(NewId(), title);
        await SaveAsync(Store, Store with { Lists = [.. Store.Lists, list] });
        SelectList(list.Id);
    }

    public Task RenameAsync(string id, string title) => SaveAsync(Store, Store with
    {
        Lists = Store.Lists.Select(l => l.Id == id ? l with { Title = title } : l).ToList()
    });

    public async Task DeleteListAsync(string id)
    {
        if (id == "default") throw new InvalidOperationException("不能删除默认分类");
        await SaveAsync(Store, Store with
        {
            Lists = Store.Lists.Where(l => l.Id != id).ToList(),
            Todos = Store.Todos.Select(t => t.List == id ? t with { List = null } : t).ToList()
        });
    }

    public Task AddAsync(string text) => AddAsync(new Todo(NewId(), text, Now) { List = Query.List });
    public Task AddAsync(Todo item) => SaveAsync(Store, Store with
    {
        Todos = [.. Store.Todos, item]
    });

    private FocusTodoStore Replace(Todo item) => Store with
    {
        Todos = Store.Todos.Select(t => t.Id == item.Id ? item : t).ToList()
    };

    // Use the version the editor opened as the base, even after an external refresh.
    public Task UpdateAsync(Todo original, Todo edited)
    {
        var moved = (original.List ?? "default") != (edited.List ?? "default");
        edited = edited with
        {
            List = moved ? edited.List : original.List,
            Tags = (original.Tags ?? []).SequenceEqual(edited.Tags ?? []) ? original.Tags : edited.Tags
        };
        if (!moved) return SaveAsync(Replace(original), Replace(edited));

        // Undo only the move, keeping any other edits submitted in the same dialog.
        return SaveAsync(Replace(original), Replace(edited), "已移动待办",
            undoBefore: Replace(edited with { List = original.List }));
    }

    public Task CompleteBySlashAsync(Todo item) =>
        SaveAsync(Replace(item), Replace(item.WithDone(true, Now)), "已完成");

    public Task ToggleDoneAsync(Todo item) => UpdateAsync(item, item.WithDone(!item.Done, Now));
}
