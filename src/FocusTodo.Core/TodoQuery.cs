using System.Globalization;

namespace FocusTodo.Core;

public enum DoneRange { Any, Today, Yesterday, LastSevenDays, Custom }
public enum DueFilter { Any, Overdue, Today, Week, None }

public enum TodoSort { Priority, Manual, Due, Newest, Oldest }

public sealed record TodoQuery
{
    public DoneRange Completed { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public bool IncludeArchived { get; init; }
    public string? List { get; init; }
    public string? Bot { get; init; }
    public bool Unbound { get; init; }
    public string? Priority { get; init; }
    public string[] Tags { get; init; } = [];
    public DueFilter Due { get; init; }
    public string Search { get; init; } = "";
    public TodoSort Sort { get; init; }

    public static string? ResolvedBotName(Todo todo) =>
        FirstNonBlank(todo.Bot?.Name, todo.BotItem?.BotName, todo.BotChat?.BotName);

    private static string? FirstNonBlank(params string?[] candidates)
    {
        foreach (var value in candidates)
        {
            var trimmed = value?.Trim();
            if (!string.IsNullOrEmpty(trimmed)) return trimmed;
        }
        return null;
    }

    public IReadOnlyList<Todo> Apply(IEnumerable<Todo> source, DateOnly today)
    {
        var ordered = source.Where(t => IncludeArchived || t.ArchivedAt == null)
            .Where(t => MatchesCompletion(t, today))
            .Where(t => List == null || (t.List ?? "default") == List)
            .Where(t =>
            {
                var resolved = ResolvedBotName(t);
                return Unbound ? resolved == null : Bot == null || Bot.Equals(resolved, StringComparison.OrdinalIgnoreCase);
            })
            .Where(t => Priority == null || (t.Priority ?? "none") == Priority)
            .Where(t => Tags.Length == 0 || Tags.Intersect(t.Tags ?? [], StringComparer.OrdinalIgnoreCase).Any())
            .Where(t => MatchesDue(t.Due, today) && MatchesSearch(t))
            .OrderByDescending(t => !t.Done && t.ArchivedAt == null && t.BotItem?.Status == "needs_you");
        return (Sort switch
        {
            TodoSort.Manual => ordered,
            TodoSort.Newest => ordered.ThenByDescending(t => t.CreatedAt),
            TodoSort.Oldest => ordered.ThenBy(t => t.CreatedAt),
            TodoSort.Due => ordered.ThenBy(t => t.Due ?? "~", StringComparer.Ordinal)
                .ThenBy(Rank).ThenBy(t => t.CreatedAt),
            _ => ordered.ThenBy(Rank).ThenBy(t => t.CreatedAt)
        }).ToList();
    }

    public static bool ShouldArchive(Todo todo, int archiveAfterDays, long now) =>
        archiveAfterDays > 0 && todo.Done && todo.ArchivedAt == null
        && todo.DoneAt <= now - archiveAfterDays * 86_400_000L;

    public static bool TryToLocalDateTime(long? unixMs, out DateTime localDateTime)
    {
        if (unixMs is long ms &&
            ms >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds() &&
            ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            localDateTime = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
            return true;
        }
        localDateTime = default;
        return false;
    }

    public static bool MatchesCompletedRange(Todo todo, DoneRange range, DateOnly today,
        DateOnly? from = null, DateOnly? to = null)
    {
        if (range == DoneRange.Any) return true;
        if (!todo.Done || !TryToLocalDateTime(todo.DoneAt, out var local)) return false;
        var date = DateOnly.FromDateTime(local);
        return range switch
        {
            DoneRange.Today => date == today,
            DoneRange.Yesterday => date == today.AddDays(-1),
            DoneRange.LastSevenDays => date >= today.AddDays(-6) && date <= today,
            _ when from > to => date >= to && date <= from,
            _ => (from == null || date >= from) && (to == null || date <= to)
        };
    }

    private bool MatchesCompletion(Todo todo, DateOnly today) =>
        MatchesCompletedRange(todo, Completed, today, From, To);

    private bool MatchesDue(string? due, DateOnly today)
    {
        if (Due == DueFilter.Any) return true;
        if (Due == DueFilter.None) return due == null;
        if (!DateOnly.TryParseExact(due, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return false;
        return Due switch
        {
            DueFilter.Today => date == today,
            DueFilter.Overdue => date < today,
            _ => date.DayNumber - today.DayNumber <= 7
        };
    }

    private bool MatchesSearch(Todo t)
    {
        var raw = Search.Trim();
        var key = raw.StartsWith('#') ? raw[1..] : raw;
        if (key.Length == 0) return true;
        bool Has(string? text) => text?.Contains(key, StringComparison.OrdinalIgnoreCase) == true;
        var item = t.BotItem;
        return Has(t.Text) || key.Equals(t.Ref, StringComparison.OrdinalIgnoreCase) || t.Tags?.Any(Has) == true
            || Has(t.Bot?.Name) || Has(t.Bot?.Server) || Has(t.BotChat?.Title) || Has(t.BotChat?.BotName)
            || item != null && (Has(item.BotName) || Has(item.Title) || Has(item.Summary)
                || $"#{item.ItemNumber}".Contains(raw) || $"item:{item.ItemNumber}".Contains(raw, StringComparison.OrdinalIgnoreCase));
    }

    private static int Rank(Todo t) => t.Priority switch
    {
        "urgent" => 0,
        "high" => 1,
        "medium" => 2,
        "low" => 3,
        _ => 4
    };
}
