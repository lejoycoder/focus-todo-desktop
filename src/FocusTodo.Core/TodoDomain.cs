using System.Globalization;
using System.Text.RegularExpressions;

namespace FocusTodo.Core;

public sealed record CategoryStats(string Id, string Title, int TotalCount, int OpenCount, bool IsDefault);

public static class TodoDomain
{
    public const string DefaultList = "default";
    private const int MaxTitleLength = 60;

    public static readonly IReadOnlyList<string> Priorities = ["urgent", "high", "medium", "low", "none"];

    private static readonly Regex DuePattern = new(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}\z", RegexOptions.Compiled);
    private static readonly Regex ItemPattern = new(@"^(.+?)\s*#([1-9][0-9]*)\z", RegexOptions.Compiled);
    private static readonly Regex LeadingMarkdownPattern = new(
        @"^(?:#{1,6}\s+|[-*+]\s+(?:\[[ xX]\]\s+)?|[0-9]+[.)]\s+|>\s+)", RegexOptions.Compiled);
    private static readonly Regex InlineMarkdownPattern = new(@"[*_`~]", RegexOptions.Compiled);

    public static string ListOf(Todo todo) => string.IsNullOrEmpty(todo.List) ? DefaultList : todo.List;

    public static string PriorityOf(Todo todo) => string.IsNullOrEmpty(todo.Priority) ? "none" : todo.Priority;

    public static Todo WithExplicitList(Todo todo) => todo with { List = ListOf(todo) };

    public static TodoList? FindCategory(IEnumerable<TodoList> lists, string query)
    {
        var needle = query.Trim();
        if (needle.Length == 0) return null;
        return lists.FirstOrDefault(list =>
            list.Id.Equals(needle, StringComparison.OrdinalIgnoreCase) ||
            list.Title.Equals(needle, StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<CategoryStats> GetCategoryStats(IEnumerable<Todo> todos, IEnumerable<TodoList> lists)
    {
        var live = todos.Where(todo => todo.ArchivedAt == null).ToList();
        return lists.Select(list =>
        {
            int totalCount = 0;
            int openCount = 0;
            foreach (var todo in live)
            {
                if (ListOf(todo) == list.Id)
                {
                    totalCount++;
                    if (!todo.Done) openCount++;
                }
            }
            return new CategoryStats(list.Id, list.Title, totalCount, openCount, list.Id == DefaultList);
        }).ToList();
    }

    public static Todo? FindTodo(IEnumerable<Todo> todos, string refOrId)
    {
        var trimmed = refOrId.Trim();
        if (trimmed.Length == 0) return null;
        var items = todos as IReadOnlyList<Todo> ?? todos.ToList();
        var upper = trimmed.ToUpperInvariant();
        return items.FirstOrDefault(todo => string.Equals(todo.Ref, upper, StringComparison.Ordinal))
            ?? items.FirstOrDefault(todo => string.Equals(todo.Id, trimmed, StringComparison.Ordinal));
    }

    public static string TitleOf(Todo todo)
    {
        var firstLine = todo.Text
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0) ?? "";
        var plain = InlineMarkdownPattern.Replace(LeadingMarkdownPattern.Replace(firstLine, ""), "").Trim();
        return plain.Length > MaxTitleLength ? plain[..(MaxTitleLength - 3)] + "..." : plain;
    }

    public static bool IsValidDueDate(string value) =>
        DuePattern.IsMatch(value) &&
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    public static string ParsePriority(string value)
    {
        var lower = value.Trim().ToLowerInvariant();
        if (Priorities.Contains(lower)) return lower;
        throw new ArgumentException($"Invalid priority \"{value}\". Expected one of: {string.Join(", ", Priorities)}.");
    }

    public static string? ParseDue(string value, bool allowNone)
    {
        var trimmed = value.Trim();
        if (allowNone && trimmed.Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
        if (!IsValidDueDate(trimmed))
            throw new ArgumentException($"Invalid due date \"{value}\". Expected YYYY-MM-DD{(allowNone ? " or none" : "")}.");
        return trimmed;
    }

    public static BotRef? ParseBot(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0 || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
        return new BotRef(trimmed);
    }

    public static BotItemLink? ParseBotItem(string value, bool allowNone)
    {
        var trimmed = value.Trim();
        if (allowNone && trimmed.Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
        var match = ItemPattern.Match(trimmed);
        if (!match.Success ||
            string.IsNullOrWhiteSpace(match.Groups[1].Value) ||
            !long.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number <= 0)
        {
            throw new ArgumentException($"Invalid item \"{value}\". Expected <BotName>#<Number>{(allowNone ? " or none" : "")}.");
        }
        return new BotItemLink(match.Groups[1].Value.Trim(), number);
    }
}
