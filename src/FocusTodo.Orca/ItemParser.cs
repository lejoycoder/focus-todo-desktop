using System.Text.Json;
using System.Text.RegularExpressions;
using FocusTodo.Core;

namespace FocusTodo.Orca;

internal static class ItemParser
{
    internal static JsonElement Prop(this JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;

    internal static string? Word(this JsonElement element) =>
        element.ValueKind == JsonValueKind.String && element.GetString() is string s && !string.IsNullOrWhiteSpace(s)
            ? s.Trim()
            : null;

    internal static long? Number(this JsonElement element) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var n) ? n : null;

    internal static bool Flag(this JsonElement element) => element.ValueKind == JsonValueKind.True;

    internal static IEnumerable<JsonElement> Rows(this JsonElement element, string key)
    {
        var arr = element.Prop(key);
        if (arr.ValueKind != JsonValueKind.Array) yield break;
        foreach (var item in arr.EnumerateArray())
            if (item.ValueKind == JsonValueKind.Object) yield return item;
    }

    private static string? First(JsonElement obj, params string[] keys)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in keys)
            if (obj.Prop(key).Word() is string s) return s;
        return null;
    }

    private static string? Text(JsonElement node)
    {
        if (node.Word() is string direct) return direct;
        if (First(node, "question", "text", "prompt", "message", "summary") is string found) return found;
        var questions = node.Prop("questions");
        if (questions.ValueKind == JsonValueKind.Array)
        {
            foreach (var q in questions.EnumerateArray())
                if (Text(q) is string nested) return nested;
        }
        return null;
    }

    private static string? Decision(JsonElement d) => First(d, "question", "prompt", "text");

    private static string? Clip(string? s, int max)
    {
        if (s == null || s.Length <= max) return s;
        int end = max - 1;
        if (char.IsSurrogatePair(s, end - 1)) end--;
        return s[..end] + "…";
    }

    private static string? Line(string? s) => s == null ? null : Clip(Regex.Replace(s, @"\s+", " "), 180);

    private static string? Detail(JsonElement node)
    {
        var full = node.Word() ?? node.Prop("text").Word();
        if (full == null)
        {
            List<string> parts = [];
            void AddUnique(string? s)
            {
                if (s != null && !parts.Any(p => p.Contains(s))) parts.Add(s);
            }
            if (node.ValueKind == JsonValueKind.Object)
            {
                foreach (var k in new[] { "gist", "prompt", "message", "summary" })
                    AddUnique(node.Prop(k).Word());
                foreach (var d in node.Rows("decisions"))
                    AddUnique(Decision(d));
                var questions = node.Prop("questions");
                if (questions.ValueKind == JsonValueKind.Array)
                {
                    foreach (var q in questions.EnumerateArray())
                        AddUnique(Detail(q));
                }
            }
            if (parts.Count == 0) return null;
            full = string.Join('\n', parts);
        }
        return Clip(Regex.Replace(full.ReplaceLineEndings("\n"), @"[ \t]*\n(?:[ \t]*\n)*",
            m => m.Value.Count(c => c == '\n') > 1 ? "\n\n" : "\n"), 800);
    }

    public static BotItemLink? Parse(JsonElement item, string? fallback)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        var owner = item.Prop("owner");
        var name = owner.Prop("name").Word() ?? fallback;
        var status = item.Prop("status").Word();
        if (name == null || item.Prop("uid").Word() is not string uid || item.Prop("number").Number() is not long n || n <= 0 ||
            status is not ("needs_you" or "in_progress" or "waiting" or "planned" or "done" or "canceled")) return null;
        var source = status switch
        {
            "needs_you" => item.Prop("question"),
            "waiting" => item.Prop("wait"),
            "canceled" => item.Prop("closeNote"),
            _ => default
        };
        var summary = Line(status == "needs_you" ?
            source.Rows("decisions").Select(Decision).FirstOrDefault(s => s != null) ??
            source.Prop("gist").Word() ?? Text(source) ?? Text(item.Prop("wait")) : Text(source));
        var detail = Detail(source) ?? (status == "needs_you" ? Detail(item.Prop("wait")) : null);
        return new(name, n)
        {
            Uid = uid, Status = status, Title = Line(item.Prop("title").Word()) ?? $"Item #{n}",
            BotId = owner.Prop("botId").Word(), ChatId = item.Prop("chat").Prop("id").Word(),
            UpdatedAt = item.Prop("updatedAt").Number(), Summary = summary, Detail = summary == detail ? null : detail
        };
    }
}
