using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FocusTodo.Core;

public static class TodoTransfer
{
    public static string ExportJson(FocusTodoStore store, long now) =>
        JsonSerializer.Serialize(new { format = "focus-todo", version = 1, exportedAt = now, store.Lists, store.Todos },
            StoreJson.Options) + "\n";

    public static string ExportMarkdown(FocusTodoStore store, string list)
    {
        var own = store.Todos.Where(t => (t.List ?? "default") == list && t.ArchivedAt == null).ToList();
        var lines = new List<string> { "# " + store.Lists.First(l => l.Id == list).Title, "" };
        if (own.Count == 0) lines.Add("No to-dos.");
        lines.AddRange(own.Where(t => !t.Done).Select(MarkdownItem));
        if (own.Any(t => t.Done))
        {
            lines.AddRange(["", "## Done", ""]);
            lines.AddRange(own.Where(t => t.Done).Select(MarkdownItem));
        }
        return string.Join('\n', lines) + "\n";
    }

    private static string MarkdownItem(Todo todo)
    {
        var parts = todo.Text.Split('\n', 2);
        var head = Regex.Replace(parts[0], @"^#{1,6}\s+", "");
        var line = $"- [{(todo.Done ? 'x' : ' ')}] {head}";
        if (todo.Priority is not (null or "none")) line += " !" + todo.Priority;
        if (todo.Project != null) line += " @" + Regex.Replace(todo.Project, @"\s+", "-");
        foreach (var tag in todo.Tags ?? []) line += " #" + tag;
        if (todo.Due != null) line += " due:" + todo.Due;
        if (parts.Length == 1 || string.IsNullOrWhiteSpace(parts[1])) return line;
        return line + "\n" + string.Join('\n', parts[1].Trim().Split('\n').Select(s => s == "" ? "" : "  " + s));
    }

    private static List<Todo> Checklist(string source, string list, long now, DateOnly today)
    {
        var lines = source.ReplaceLineEndings("\n").Split('\n');
        var check = new Regex(@"^[-*+]\s+(?:\[([ xX])\]\s+)?(.*)$");
        var hasList = lines.Any(line => check.IsMatch(line));
        var result = new List<Todo>();
        var body = new List<string>();

        void Flush()
        {
            var text = string.Join('\n', body).Trim();
            if (text.Length > 0) result[^1] = result[^1] with { Text = result[^1].Text + "\n" + text };
            body.Clear();
        }

        foreach (var line in lines)
        {
            var match = check.Match(line);
            if (match.Success || !hasList && line.Trim().Length > 0 && !Regex.IsMatch(line, @"^#{1,6}\s"))
            {
                Flush();
                var todo = QuickLine(match.Success ? match.Groups[2].Value : line, today, now + result.Count);
                if (todo.Text.Length == 0) continue;
                if (match.Groups[1].Value is "x" or "X") todo = todo.WithDone(true, now);
                result.Add(todo with { List = list == "default" ? null : list });
            }
            else if (hasList && result.Count > 0)
            {
                if (Regex.IsMatch(line, @"^\s+\S")) body.Add(Regex.Replace(line, "^ {1,2}", ""));
                else if (Regex.IsMatch(line, @"^\S")) Flush();
                else if (body.Count > 0) body.Add("");
            }
        }
        Flush();
        return result;
    }

    private static Todo QuickLine(string line, DateOnly today, long createdAt)
    {
        var text = new List<string>();
        var tags = new List<string>();
        string? project = null, priority = null, due = null;
        foreach (var word in Regex.Split(line, @"\s+"))
        {
            var lower = word.ToLowerInvariant();
            if (lower is "!urgent" or "!high" or "!medium" or "!low") priority = lower[1..];
            else if (Regex.IsMatch(word, @"^@[a-zA-Z0-9_./-]+$")) project = word[1..];
            else if (Regex.IsMatch(word, @"^#(?![0-9]+$)[a-zA-Z0-9_-]+$")) tags.Add(word[1..]);
            else if (lower is "due:today" or "due:tomorrow")
                due = today.AddDays(lower == "due:today" ? 0 : 1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            else if (Regex.IsMatch(lower, @"^due:[0-9]{4}-[0-9]{2}-[0-9]{2}$")) due = lower[4..];
            else text.Add(word);
        }
        return new(Guid.NewGuid().ToString("N"), string.Join(' ', text).Trim(), createdAt)
        {
            Project = project,
            Priority = priority,
            Due = due,
            Tags = tags.Count > 0 ? StoreJson.CleanTags(tags) : null
        };
    }

    public static FocusTodoStore Import(string source, FocusTodoStore store, string list, long now, DateOnly today)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(source) as JsonObject; }
        catch (JsonException) { root = null; }
        if (StoreJson.Str(root?["format"]) is not ("focus-todo" or "simple-todo"))
            return store with { Todos = [.. store.Todos, .. Checklist(source, list, now, today)] };
        var lists = new List<TodoList>(store.Lists);
        var known = lists.Select(l => l.Id).ToHashSet();
        foreach (var row in (root!["lists"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (StoreJson.Str(row["id"]) is not { Length: > 0 } id ||
                StoreJson.Str(row["title"]) == null || !known.Add(id)) continue;
            row["project"] = StoreJson.Str(row["project"])?.Trim();
            lists.Add(row.Deserialize<TodoList>(StoreJson.Options)!);
        }
        var ids = store.Todos.Select(t => t.Id).ToHashSet();
        var additions = StoreJson.ParseTodos(root["todos"]).Where(t => ids.Add(t.Id))
            .Select(t => t.List == null || known.Contains(t.List) ? t : t with { List = list == "default" ? null : list });
        return store with { Lists = lists, Todos = [.. store.Todos, .. additions] };
    }
}
