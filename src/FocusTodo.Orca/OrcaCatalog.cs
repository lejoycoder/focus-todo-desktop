using System.Text.Json.Nodes;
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

public sealed partial class OrcaCatalog(OrcaCliClient cli, TimeProvider clock)
{
    private readonly Cache<AvailableBot[]> bots = new(clock, 15);
    private sealed record Page(BotItemLink[] Listed)
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<(string?, string, long), Lazy<Task<BotItemLink?>>> Lookups = new();
    }
    private readonly Cache<Page> items = new(clock, 15);
    public void ExpireItems() => items.Expire();

    public Task<AvailableBot[]> BotsAsync() => bots.Get(async () =>
    {
        var result = await cli.CallAsync("bot", "list");
        List<AvailableBot> list = [];
        foreach (var row in result.Rows("bots"))
        {
            if (row["id"].Word() is not string id || row["name"].Word() is not string name) continue;
            var obj = row["server"] as JsonObject;
            var server = row["server"].Word() ?? obj?["on"].Word() ?? obj?["name"].Word();
            list.Add(new(new(name, id, server), row["agent"].Word(), row["paused"].Flag()));
        }
        return list.ToArray();
    });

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

    internal static bool Matches(BotItemLink link, BotItemLink item) => link.Uid != null
        ? link.Uid == item.Uid
        : link.ItemNumber == item.ItemNumber && link.BotName.Equals(item.BotName, StringComparison.OrdinalIgnoreCase);

    public async Task<BotItemLink?> ShowAsync(BotItemLink link)
    {
        var result = await cli.CallAsync("bot", "item", "show", link.Uid ?? link.ItemNumber.ToString()) as JsonObject;
        var raw = result?["item"] as JsonObject ?? result;
        var item = raw == null ? null : ItemParser.Parse(raw, link.Uid != null ? link.BotName : null);
        return item != null && Matches(link, item) ? item : null;
    }

    public async Task<BotItemLink[]> ItemsAsync(IEnumerable<Todo> todos)
    {
        var page = await items.Get(async () => new Page(await LocalAsync(async bot =>
        {
            var result = await cli.CallAsync("bot", "item", "list", "--bot", bot.Name, "--all", "--limit", "100");
            return result.Rows("items").Select(row => ItemParser.Parse(row, bot.Name)).OfType<BotItemLink>().ToArray();
        })));
        var listed = page.Listed;
        var missing = todos.Where(t => t.ArchivedAt == null).Select(t => t.BotItem).OfType<BotItemLink>()
            .Where(link => !listed.Any(i => Matches(link, i))).DistinctBy(i => (i.Uid, i.BotName, i.ItemNumber));
        var extra = await Task.WhenAll(missing.Select(async link =>
        {
            try
            {
                return await page.Lookups.GetOrAdd((link.Uid, link.BotName, link.ItemNumber),
                    _ => new(() => ShowAsync(link))).Value;
            }
            catch (OrcaException e) { System.Diagnostics.Trace.WriteLine(e); return null; }
        }));
        return listed.Concat(extra.OfType<BotItemLink>()).OrderByDescending(i => i.UpdatedAt).DistinctBy(i => i.Uid)
            .OrderBy(i => i.Status switch { "needs_you" => 0, "in_progress" => 1, "waiting" => 2, "planned" => 3, _ => 4 })
            .ThenByDescending(i => i.UpdatedAt).ThenByDescending(i => i.ItemNumber).ToArray();
    }
}
