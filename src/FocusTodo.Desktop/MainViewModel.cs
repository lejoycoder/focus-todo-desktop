using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using FocusTodo.Core;

namespace FocusTodo.Desktop;

public enum SmartView { All, NeedsYou, BoundBot, Archived }

public sealed partial class MainViewModel(StorePaths paths, TimeProvider clock) : ObservableObject
{
    private readonly FocusTodoStoreRepository repository = new(paths);
    private readonly SemaphoreSlim writes = new(1);
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().LocalDateTime);

    [ObservableProperty] private TodoQuery query = new();
    [ObservableProperty] private bool showCompleted;
    [ObservableProperty] private SmartView activeSmartView = SmartView.All;
    [ObservableProperty] private string quickAddDraft = "";
    public FocusTodoStore Store { get; private set; } = new();

    private IEnumerable<Todo> Results
    {
        get
        {
            IEnumerable<Todo> source = ActiveSmartView switch
            {
                SmartView.Archived => Store.Todos.Where(t => t.ArchivedAt != null),
                SmartView.NeedsYou => Store.Todos.Where(t => !t.Done && t.ArchivedAt == null && t.BotItem?.Status == "needs_you"),
                SmartView.BoundBot => Store.Todos.Where(t => t.Bot != null || t.BotChat != null || t.BotItem != null),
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
    public bool CompletedVisible => ShowCompleted || ArchivedOnly || ActiveSmartView == SmartView.Archived ||
        Query.Completed != DoneRange.Any || (!string.IsNullOrWhiteSpace(Query.Search) && Completed.Any());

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
        Query = Query with { List = null, Completed = DoneRange.Any };
    }

    public void SelectList(string? listId)
    {
        ActiveSmartView = SmartView.All;
        ArchivedOnly = false;
        Query = Query with { List = listId };
    }

    public string CurrentViewTitle => Query.List != null
        ? Store.Lists.FirstOrDefault(l => l.Id == Query.List)?.Title ?? "全部待办"
        : ActiveSmartView switch
        {
            SmartView.NeedsYou => "需我决策",
            SmartView.BoundBot => "已绑 Bot",
            SmartView.Archived => "已归档",
            _ => "全部待办"
        };

    public int AllOpenCount => Store.Todos.Count(t => !t.Done && t.ArchivedAt == null);
    public int BoundBotCount => Store.Todos.Count(t => !t.Done && t.ArchivedAt == null &&
        (t.Bot != null || t.BotChat != null || t.BotItem != null));
    public int ArchivedCount => Store.Todos.Count(t => t.ArchivedAt != null);
    public int ListOpenCount(string listId) => Store.Todos.Count(t => !t.Done && t.ArchivedAt == null &&
        (t.List ?? "default") == listId);

    private int submittingQuickAdd;

    public async Task<bool> SubmitQuickAddAsync()
    {
        var raw = QuickAddDraft;
        var text = raw.Trim();
        if (string.IsNullOrEmpty(text)) return false;
        if (Interlocked.CompareExchange(ref submittingQuickAdd, 1, 0) != 0) return false;
        try
        {
            var list = Query.List;
            await AddAsync(new Todo(NewId(), text, Now) { List = list });
            if (string.Equals(QuickAddDraft, raw, StringComparison.Ordinal))
                QuickAddDraft = "";
            if (ActiveSmartView != SmartView.All) SelectSmartView(SmartView.All);
            return true;
        }
        finally { Volatile.Write(ref submittingQuickAdd, 0); }
    }

    private void Display(FocusTodoStore store)
    {
        var previous = Store;
        Store = store;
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
        await settingWrites.WaitAsync();
        try { await preferences.SaveAsync(value); }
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

    public Task ToggleDoneAsync(Todo item) => UpdateAsync(item, item.WithDone(!item.Done, Now));
}
