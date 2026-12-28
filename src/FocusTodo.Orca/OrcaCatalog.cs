using System.Collections.Concurrent;
using System.Text.Json;
using FocusTodo.Core;

namespace FocusTodo.Orca;

public record AvailableBot(BotRef Bot, string? Agent, bool Paused)
{
    public override string ToString() => Bot.Name + (Bot.Server == null ? "" : $" · {Bot.Server}") + (Paused ? "（暂停）" : "");
}

internal sealed class Cache<T>(TimeProvider clock, int seconds)
{
    private Task<T>? current;
    private DateTimeOffset expires;

    public void Expire()
    {
        lock (this) expires = DateTimeOffset.MinValue;
    }

    public Task<T> Get(Func<Task<T>> load)
    {
        lock (this)
        {
            if (current == null || current.IsCompleted && (!current.IsCompletedSuccessfully || clock.GetUtcNow() >= expires))
            {
                expires = clock.GetUtcNow().AddSeconds(seconds);
                current = load();
            }
            return current;
        }
    }
}

public sealed partial class OrcaCatalog(OrcaCliClient cli, TimeProvider clock, int maxConcurrency = OrcaCatalog.DefaultMaxConcurrency)
{
    public const int BotsCacheSeconds = 60;
    public const int ItemsCacheSeconds = 20;
    public const int DefaultMaxConcurrency = 3;

    private readonly Cache<AvailableBot[]> bots = new(clock, BotsCacheSeconds);
    private readonly SemaphoreSlim concurrencyGate = new(Math.Max(1, maxConcurrency), Math.Max(1, maxConcurrency));

    private sealed class BotItemCacheKeyComparer : IEqualityComparer<(string BotName, bool IncludeClosed)>
    {
        public static readonly BotItemCacheKeyComparer Instance = new();
        public bool Equals((string BotName, bool IncludeClosed) x, (string BotName, bool IncludeClosed) y) =>
            x.IncludeClosed == y.IncludeClosed &&
            StringComparer.OrdinalIgnoreCase.Equals(x.BotName, y.BotName);
        public int GetHashCode((string BotName, bool IncludeClosed) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.BotName), obj.IncludeClosed);
    }

    private sealed class LookupKeyComparer : IEqualityComparer<(string? Uid, string BotName, long ItemNumber)>
    {
        public static readonly LookupKeyComparer Instance = new();
        public bool Equals((string? Uid, string BotName, long ItemNumber) x, (string? Uid, string BotName, long ItemNumber) y) =>
            x.ItemNumber == y.ItemNumber &&
            string.Equals(x.Uid, y.Uid, StringComparison.Ordinal) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.BotName, y.BotName);
        public int GetHashCode((string? Uid, string BotName, long ItemNumber) obj) =>
            HashCode.Combine(obj.Uid, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.BotName), obj.ItemNumber);
    }

    private readonly ConcurrentDictionary<(string BotName, bool IncludeClosed), Cache<BotItemLink[]>> botItems =
        new(BotItemCacheKeyComparer.Instance);
    private readonly ConcurrentDictionary<(string? Uid, string BotName, long ItemNumber), Cache<BotItemLink?>> itemLookups =
        new(LookupKeyComparer.Instance);

    public void ExpireItems()
    {
        botItems.Clear();
        itemLookups.Clear();
    }

    public void ExpireAll()
    {
        bots.Expire();
        ExpireItems();
    }

    public Task<AvailableBot[]> BotsAsync() => bots.Get(() => cli.CallAsync(result =>
    {
        List<AvailableBot> list = [];
        foreach (var row in result.Rows("bots"))
        {
            if (row.Prop("id").Word() is not string id || row.Prop("name").Word() is not string name) continue;
            var serverProp = row.Prop("server");
            var server = serverProp.Word() ?? serverProp.Prop("on").Word() ?? serverProp.Prop("name").Word();
            list.Add(new(new(name, id, server), row.Prop("agent").Word(), row.Prop("paused").Flag()));
        }
        return list.ToArray();
    }, "bot", "list"));

    private async Task<T> RunThrottledAsync<T>(Func<Task<T>> work)
    {
        await concurrencyGate.WaitAsync(cli.Stopping);
        try { return await work(); }
        finally { concurrencyGate.Release(); }
    }

    private async Task<T[]> LocalAsync<T>(Func<BotRef, Task<T[]>> fetch, IReadOnlySet<string>? allowedBots = null)
    {
        var local = (await BotsAsync())
            .Where(b => b.Bot.Server == null && (allowedBots == null || allowedBots.Contains(b.Bot.Name)));
        var groups = await Task.WhenAll(local.Select(async b =>
        {
            try { return await fetch(b.Bot); }
            catch (OrcaException e) { System.Diagnostics.Trace.WriteLine(e); return []; }
        }));
        return groups.SelectMany(g => g).ToArray();
    }

    internal static bool Matches(BotItemLink link, BotItemLink item) => link.Uid != null
        ? link.Uid == item.Uid
        : link.ItemNumber == item.ItemNumber && link.BotName.Equals(item.BotName, StringComparison.OrdinalIgnoreCase);

    public Task<BotItemLink?> ShowAsync(BotItemLink link) => cli.CallAsync(result =>
    {
        var itemProp = result.Prop("item");
        var raw = itemProp.ValueKind == JsonValueKind.Object ? itemProp : result;
        var item = raw.ValueKind == JsonValueKind.Object ? ItemParser.Parse(raw, link.Uid != null ? link.BotName : null) : null;
        return item != null && Matches(link, item) ? item : null;
    }, "bot", "item", "show", link.Uid ?? link.ItemNumber.ToString());

    internal static HashSet<string> CollectBoundLocalBots(IEnumerable<Todo> todos)
    {
        var bound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var todo in todos)
        {
            if (todo.ArchivedAt != null) continue;
            if (todo.BotItem is { } link && !string.IsNullOrWhiteSpace(link.BotName))
                bound.Add(link.BotName);
            else if (todo.BotChat is { Server: null, AutoBindSuppressed: false, ChatId: not null } chat &&
                     !string.IsNullOrWhiteSpace(chat.BotName))
                bound.Add(chat.BotName);
        }
        return bound;
    }

    private Task<BotItemLink[]> FetchBotItemsAsync(BotRef bot, bool includeClosed)
    {
        var cache = botItems.GetOrAdd((bot.Name, includeClosed), _ => new Cache<BotItemLink[]>(clock, ItemsCacheSeconds));
        return cache.Get(() => RunThrottledAsync(() => includeClosed
            ? cli.CallAsync(result =>
                result.Rows("items").Select(row => ItemParser.Parse(row, bot.Name)).OfType<BotItemLink>().ToArray(),
                "bot", "item", "list", "--bot", bot.Name, "--all", "--limit", "100")
            : cli.CallAsync(result =>
                result.Rows("items").Select(row => ItemParser.Parse(row, bot.Name)).OfType<BotItemLink>().ToArray(),
                "bot", "item", "list", "--bot", bot.Name)));
    }

    public async Task<BotItemLink[]> ItemsAsync(IEnumerable<Todo> todos, bool onlyBoundBots = false, bool includeClosed = false)
    {
        var todoList = todos as IReadOnlyCollection<Todo> ?? todos.ToArray();
        HashSet<string>? targetBots = null;
        if (onlyBoundBots)
        {
            targetBots = CollectBoundLocalBots(todoList);
            if (targetBots.Count == 0) return [];
        }

        var listed = await LocalAsync(bot => FetchBotItemsAsync(bot, includeClosed), targetBots);
        var missing = todoList
            .Where(t => t.ArchivedAt == null)
            .Select(t => t.BotItem)
            .OfType<BotItemLink>()
            .Where(link => (includeClosed || link.Status is not ("done" or "canceled")) && !listed.Any(i => Matches(link, i)))
            .DistinctBy(i => (i.Uid, i.BotName.ToLowerInvariant(), i.ItemNumber));
        var extra = await Task.WhenAll(missing.Select(async link =>
        {
            try
            {
                var lookupCache = itemLookups.GetOrAdd((link.Uid, link.BotName, link.ItemNumber),
                    _ => new Cache<BotItemLink?>(clock, ItemsCacheSeconds));
                return await lookupCache.Get(() => RunThrottledAsync(() => ShowAsync(link)));
            }
            catch (OrcaException e) { System.Diagnostics.Trace.WriteLine(e); return null; }
        }));
        return listed.Concat(extra.OfType<BotItemLink>()).OrderByDescending(i => i.UpdatedAt).DistinctBy(i => i.Uid)
            .OrderBy(i => i.Status switch { "needs_you" => 0, "in_progress" => 1, "waiting" => 2, "planned" => 3, _ => 4 })
            .ThenByDescending(i => i.UpdatedAt).ThenByDescending(i => i.ItemNumber).ToArray();
    }
}
