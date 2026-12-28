using FocusTodo.Core;

namespace FocusTodo.Orca;

public sealed partial class OrcaBridge(FocusTodoStoreRepository repo, OrcaCliClient cli, TimeProvider clock, Func<Task>? focus = null)
{
    public OrcaCatalog Catalog { get; } = new(cli, clock);
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private readonly Cache<bool> sync = new(clock, 0);

    static bool SameBot(BotChatLink chat, BotRef bot) =>
        chat.Server == bot.Server && (chat.BotId != null && bot.Id != null
            ? chat.BotId == bot.Id : chat.BotName.Equals(bot.Name, StringComparison.OrdinalIgnoreCase));

    static bool SameChat(BotChatLink? chat, BotItemLink? item) =>
        chat is { Server: null, ChatId: not null } && item != null && chat.ChatId == item.ChatId &&
        SameBot(chat, new(item.BotName, item.BotId));

    private Todo Apply(Todo todo, BotItemLink found, bool autoTick)
    {
        var old = todo.BotItem is { } link && OrcaCatalog.Matches(link, found) ? link : null;
        if (old?.UpdatedAt > found.UpdatedAt) return todo;
        bool tick = autoTick && !todo.Done && found.Status == "done" && old?.Status != "done";
        var snapshot = found with
        {
            AutoTicked = tick || (old?.AutoTicked == true && todo.Done),
            SyncedAt = old?.SyncedAt, Extra = old?.Extra
        };
        if (old == snapshot && !tick) return todo;
        return (tick ? todo.WithDone(true, Now) : todo) with { BotItem = snapshot with { SyncedAt = Now } };
    }

    public Task<bool> SyncAsync(bool autoTick) => sync.Get(() => Task.Run(async () =>
    {
        var snapshot = await repo.ReadAsync();
        var items = await Catalog.ItemsAsync(snapshot.Todos, onlyBoundBots: true, includeClosed: false);
        if (items.Length == 0) return false;
        Todo Refresh(Todo todo)
        {
            if (todo.ArchivedAt != null) return todo;
            var match = todo.BotItem != null ? items.FirstOrDefault(i => OrcaCatalog.Matches(todo.BotItem, i)) :
                todo.BotChat is { AutoBindSuppressed: false } ? items.FirstOrDefault(i => SameChat(todo.BotChat, i)) : null;
            return match == null ? todo : Apply(todo, match, autoTick);
        }
        bool anyChanged = false;
        foreach (var todo in snapshot.Todos)
        {
            if (!Equals(Refresh(todo), todo))
            {
                anyChanged = true;
                break;
            }
        }
        if (!anyChanged) return false;

        bool changed = false;
        await repo.UpdateAsync(store =>
        {
            var todos = store.Todos.Select(Refresh).ToList();
            changed = !todos.SequenceEqual(store.Todos);
            return changed ? store with { Todos = todos } : store;
        }, cli.Stopping);
        return changed;
    }, cli.Stopping));

    private Task EditAsync(string id, Func<Todo, Todo> edit) => repo.UpdateAsync(store => store with
    {
        Todos = store.Todos.Select(t => t.Id == id ? edit(t) : t).ToList()
    }, cli.Stopping);

    public Task BindItemAsync(string id, BotItemLink? item, bool autoTick) => EditAsync(id, todo =>
    {
        if (item != null) return Apply(todo, item, autoTick);
        var chat = todo.BotChat;
        return todo with
        {
            BotItem = null,
            BotChat = SameChat(chat, todo.BotItem) ? chat! with { AutoBindSuppressed = true } : chat
        };
    });
}
