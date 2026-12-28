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
    public const int ClosedChatMissCacheSeconds = 300;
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
    private readonly object closedChatMissLock = new();
    private long historyThrottleEpoch;
    private readonly Dictionary<(string BotKey, string ChatId), DateTimeOffset> closedChatMisses = new();

    public void ExpireItems()
    {
        botItems.Clear();
        itemLookups.Clear();
    }

    public void ExpireAll()
    {
        bots.Expire();
        ExpireItems();
        lock (closedChatMissLock)
        {
            historyThrottleEpoch++;
            closedChatMisses.Clear();
        }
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

    private async Task<T[]> LocalAsync<T>(Func<BotRef, Task<T[]>> fetch)
    {
        var local = (await BotsAsync()).Where(b => b.Bot.Server == null);
        var groups = await Task.WhenAll(local.Select(async b =>
        {
            try { return await fetch(b.Bot); }
            catch (OrcaException e) { System.Diagnostics.Trace.WriteLine(e); return []; }
        }));
        return groups.SelectMany(g => g).ToArray();
    }

    internal static bool SameBot(BotChatLink chat, BotRef bot) =>
        chat.Server == bot.Server && (chat.BotId != null && bot.Id != null
            ? chat.BotId == bot.Id : chat.BotName.Equals(bot.Name, StringComparison.OrdinalIgnoreCase));

    internal static bool SameChat(BotChatLink? chat, BotItemLink? item) =>
        chat is { Server: null, ChatId: not null } && item != null && chat.ChatId == item.ChatId &&
        SameBot(chat, new(item.BotName, item.BotId));

    private static string BotCacheKey(BotRef bot) =>
        bot.Id is { Length: > 0 } id ? "id:" + id : "name:" + bot.Name.ToLowerInvariant();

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

    internal readonly record struct BoundBotTarget(string? BotId, string BotName)
    {
        public bool Matches(BotRef bot) =>
            bot.Server == null &&
            (!string.IsNullOrWhiteSpace(BotId) && !string.IsNullOrWhiteSpace(bot.Id)
                ? string.Equals(BotId, bot.Id, StringComparison.Ordinal)
                : !string.IsNullOrWhiteSpace(BotName) && BotName.Equals(bot.Name, StringComparison.OrdinalIgnoreCase));
    }

    internal static List<BoundBotTarget> CollectBoundLocalBotTargets(IEnumerable<Todo> todos)
    {
        List<BoundBotTarget> targets = [];
        foreach (var todo in todos)
        {
            if (todo.ArchivedAt != null) continue;
            if (todo.BotItem is { } link && (!string.IsNullOrWhiteSpace(link.BotId) || !string.IsNullOrWhiteSpace(link.BotName)))
                targets.Add(new(link.BotId, link.BotName));
            else if (todo.BotChat is { Server: null, AutoBindSuppressed: false, ChatId: not null } chat &&
                     (!string.IsNullOrWhiteSpace(chat.BotId) || !string.IsNullOrWhiteSpace(chat.BotName)))
                targets.Add(new(chat.BotId, chat.BotName));
        }
        return targets;
    }

    private Task<BotItemLink[]> FetchBotItemsAsync(BotRef bot, bool includeClosed)
    {
        var cache = botItems.GetOrAdd((bot.Name, includeClosed), _ => new Cache<BotItemLink[]>(clock, ItemsCacheSeconds));
        string[] args = includeClosed
            ? ["bot", "item", "list", "--bot", bot.Name, "--all", "--limit", "100"]
            : ["bot", "item", "list", "--bot", bot.Name];
        return cache.Get(() => RunThrottledAsync(() => cli.CallAsync(
            result => result.Rows("items").Select(row => ItemParser.Parse(row, bot.Name)).OfType<BotItemLink>().ToArray(),
            args)));
    }

    public async Task<BotItemLink[]> ItemsAsync(IEnumerable<Todo> todos, bool onlyBoundBots = false, bool includeClosed = false)
    {
        var todoList = todos as IReadOnlyCollection<Todo> ?? todos.ToArray();
        List<BoundBotTarget>? boundTargets = null;
        if (onlyBoundBots)
        {
            boundTargets = CollectBoundLocalBotTargets(todoList);
            if (boundTargets.Count == 0) return [];
        }

        var localBots = (await BotsAsync()).Where(b => b.Bot.Server == null).Select(b => b.Bot).ToArray();
        var queriedBots = boundTargets == null
            ? localBots
            : localBots.Where(bot => boundTargets.Any(t => t.Matches(bot))).ToArray();
        var groups = await Task.WhenAll(queriedBots.Select(async bot =>
        {
            try { return await FetchBotItemsAsync(bot, includeClosed); }
            catch (OrcaException e) { System.Diagnostics.Trace.WriteLine(e); return []; }
        }));
        var listed = groups.SelectMany(g => g).ToArray();

        BotItemLink[] closedChatMatches = [];
        if (onlyBoundBots && !includeClosed)
        {
            long historyEpoch;
            (BotRef Bot, BotChatLink[] Chats)[] unmatchedChatsByBot;
            lock (closedChatMissLock)
            {
                historyEpoch = historyThrottleEpoch;
                var now = clock.GetUtcNow();
                unmatchedChatsByBot = todoList
                    .Where(t => t.ArchivedAt == null && !t.Done && t.BotItem == null &&
                                t.BotChat is { Server: null, AutoBindSuppressed: false, ChatId: not null })
                    .Select(t => t.BotChat!)
                    .Where(chat => !listed.Any(i => SameChat(chat, i)))
                    .Select(chat => (Chat: chat, Bot: queriedBots.FirstOrDefault(b => SameBot(chat, b))))
                    .Where(pair => pair.Bot != null &&
                                   (!closedChatMisses.TryGetValue((BotCacheKey(pair.Bot!), pair.Chat.ChatId!), out var missUntil) ||
                                    now >= missUntil))
                    .GroupBy(pair => BotCacheKey(pair.Bot!))
                    .Select(g => (Bot: g.First().Bot!, Chats: g.Select(x => x.Chat).DistinctBy(c => c.ChatId!).ToArray()))
                    .ToArray();
            }

            if (unmatchedChatsByBot.Length > 0)
            {
                var historicalGroups = await Task.WhenAll(unmatchedChatsByBot.Select(async entry =>
                {
                    try
                    {
                        var history = await FetchBotItemsAsync(entry.Bot, includeClosed: true);
                        var botKey = BotCacheKey(entry.Bot);
                        List<BotItemLink> matched = [];
                        List<string> hitChatIds = [];
                        List<string> missedChatIds = [];
                        foreach (var chat in entry.Chats)
                        {
                            var hits = history.Where(i => SameChat(chat, i)).ToArray();
                            if (hits.Length > 0)
                            {
                                hitChatIds.Add(chat.ChatId!);
                                matched.AddRange(hits);
                            }
                            else
                            {
                                missedChatIds.Add(chat.ChatId!);
                            }
                        }

                        lock (closedChatMissLock)
                        {
                            if (historyThrottleEpoch == historyEpoch)
                            {
                                foreach (var chatId in hitChatIds)
                                    closedChatMisses.Remove((botKey, chatId));
                                if (missedChatIds.Count > 0)
                                {
                                    var missUntil = clock.GetUtcNow().AddSeconds(ClosedChatMissCacheSeconds);
                                    foreach (var chatId in missedChatIds)
                                        closedChatMisses[(botKey, chatId)] = missUntil;
                                }
                            }
                        }
                        return matched.ToArray();
                    }
                    catch (OrcaException e)
                    {
                        System.Diagnostics.Trace.WriteLine(e);
                        return [];
                    }
                }));
                closedChatMatches = historicalGroups.SelectMany(g => g).ToArray();
            }
        }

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
        return listed.Concat(closedChatMatches).Concat(extra.OfType<BotItemLink>())
            .OrderByDescending(i => i.UpdatedAt).DistinctBy(i => i.Uid)
            .OrderBy(i => i.Status switch { "needs_you" => 0, "in_progress" => 1, "waiting" => 2, "planned" => 3, _ => 4 })
            .ThenByDescending(i => i.UpdatedAt).ThenByDescending(i => i.ItemNumber).ToArray();
    }
}
