using FocusTodo.Core;

namespace FocusTodo.Desktop;

public sealed record CategoryTone(string Prefix, string InkKey, string BgKey, string BorderKey)
{
    public static CategoryTone FromPrefix(string prefix) =>
        new(prefix, prefix + "Ink", prefix + "Bg", prefix + "Border");
}

public static class CategoryPalette
{
    public static readonly CategoryTone DefaultTone = CategoryTone.FromPrefix("CatSlate");

    public static readonly IReadOnlyList<CategoryTone> CustomTones =
    [
        CategoryTone.FromPrefix("CatIndigo"),
        CategoryTone.FromPrefix("CatTeal"),
        CategoryTone.FromPrefix("CatEmerald"),
        CategoryTone.FromPrefix("CatSky"),
        CategoryTone.FromPrefix("CatPlum")
    ];

    public static CategoryTone Resolve(string? listId, IReadOnlyList<TodoList> lists)
    {
        var normalized = string.IsNullOrEmpty(listId) ? "default" : listId;
        if (normalized == "default") return DefaultTone;

        int customIndex = 0;
        for (int i = 0; i < lists.Count; i++)
        {
            if (lists[i].Id == "default") continue;
            if (lists[i].Id == normalized)
                return CustomTones[customIndex % CustomTones.Count];
            customIndex++;
        }
        return CustomTones[0];
    }
}

public enum TodoGroupKind
{
    NeedsYou,
    Category
}

public sealed record TodoGroupSection(
    string GroupKey,
    TodoGroupKind Kind,
    string? ListId,
    string Title,
    CategoryTone? Tone,
    IReadOnlyList<Todo> Items)
{
    public const string NeedsYouGroupKey = "needs_you";
    public static string CategoryGroupKey(string listId) => "list:" + listId;
}

public enum CardDropActionKind
{
    None,
    Reorder,
    MoveToCategory
}

public readonly record struct CardDropResolution(CardDropActionKind Kind, string? TargetListId = null);

public static class CategoryGroupProjection
{
    public static IReadOnlyList<TodoGroupSection> Project(
        IReadOnlyList<Todo> openTodos,
        IReadOnlyList<TodoList> lists,
        bool pinNeedsYou = true)
    {
        if (openTodos.Count == 0) return [];

        var sections = new List<TodoGroupSection>();
        var remaining = openTodos;

        if (pinNeedsYou)
        {
            var needs = new List<Todo>();
            var others = new List<Todo>();
            for (int i = 0; i < openTodos.Count; i++)
            {
                var todo = openTodos[i];
                if (!todo.Done && todo.ArchivedAt == null && todo.BotItem?.Status == "needs_you")
                    needs.Add(todo);
                else
                    others.Add(todo);
            }
            if (needs.Count > 0)
            {
                sections.Add(new TodoGroupSection(
                    TodoGroupSection.NeedsYouGroupKey,
                    TodoGroupKind.NeedsYou,
                    ListId: null,
                    Title: "需我决策",
                    Tone: null,
                    Items: needs));
            }
            remaining = others;
        }

        if (remaining.Count == 0) return sections;

        var knownIds = new HashSet<string>(lists.Select(l => l.Id), StringComparer.Ordinal);
        var buckets = new Dictionary<string, List<Todo>>(StringComparer.Ordinal);
        for (int i = 0; i < remaining.Count; i++)
        {
            var todo = remaining[i];
            var listId = todo.List is { Length: > 0 } id && knownIds.Contains(id) ? id : "default";
            if (!buckets.TryGetValue(listId, out var bucket))
                buckets[listId] = bucket = [];
            bucket.Add(todo);
        }

        for (int i = 0; i < lists.Count; i++)
        {
            var list = lists[i];
            if (!buckets.TryGetValue(list.Id, out var items) || items.Count == 0) continue;
            sections.Add(new TodoGroupSection(
                TodoGroupSection.CategoryGroupKey(list.Id),
                TodoGroupKind.Category,
                ListId: list.Id,
                Title: list.Title,
                Tone: CategoryPalette.Resolve(list.Id, lists),
                Items: items));
        }

        return sections;
    }

    public static CardDropResolution ResolveDropOnCategoryHeader(
        Todo source,
        TodoGroupKind headerKind,
        string? headerListId)
    {
        if (headerKind != TodoGroupKind.Category || string.IsNullOrEmpty(headerListId))
            return new(CardDropActionKind.None);
        var sourceList = string.IsNullOrEmpty(source.List) ? "default" : source.List;
        return string.Equals(sourceList, headerListId, StringComparison.Ordinal)
            ? new(CardDropActionKind.None)
            : new(CardDropActionKind.MoveToCategory, headerListId);
    }

    public static CardDropResolution ResolveDropOnCard(
        Todo source,
        Todo target,
        bool isGroupedOpenView,
        bool pinNeedsYou)
    {
        if (string.Equals(source.Id, target.Id, StringComparison.Ordinal))
            return new(CardDropActionKind.None);

        if (!isGroupedOpenView || source.Done || target.Done)
            return new(CardDropActionKind.Reorder);

        bool sourcePinned = pinNeedsYou && source.ArchivedAt == null && source.BotItem?.Status == "needs_you";
        bool targetPinned = pinNeedsYou && target.ArchivedAt == null && target.BotItem?.Status == "needs_you";

        if (targetPinned)
            return sourcePinned ? new(CardDropActionKind.Reorder) : new(CardDropActionKind.None);

        var sourceList = string.IsNullOrEmpty(source.List) ? "default" : source.List;
        var targetList = string.IsNullOrEmpty(target.List) ? "default" : target.List;

        if (sourcePinned)
        {
            return string.Equals(sourceList, targetList, StringComparison.Ordinal)
                ? new(CardDropActionKind.None)
                : new(CardDropActionKind.MoveToCategory, targetList);
        }

        return string.Equals(sourceList, targetList, StringComparison.Ordinal)
            ? new(CardDropActionKind.Reorder)
            : new(CardDropActionKind.MoveToCategory, targetList);
    }
}
