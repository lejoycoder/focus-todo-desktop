using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FocusTodo.Core;

namespace FocusTodo.Orca;

internal static class ItemParser
{
    internal static string? Word(this JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
    internal static long? Number(this JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<long>(out var n) ? n : null;
    internal static bool Flag(this JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    internal static IEnumerable<JsonObject> Rows(this JsonNode? node, string key) =>
        ((node as JsonObject)?[key] as JsonArray)?.OfType<JsonObject>() ?? [];

    static string? First(JsonObject? obj, params string[] keys) =>
        keys.Select(k => obj?[k].Word()).FirstOrDefault(s => s != null);

    static string? Text(JsonNode? node) => node.Word() ??
        First(node as JsonObject, "question", "text", "prompt", "message", "summary") ??
        ((node as JsonObject)?["questions"] as JsonArray)?.Select(Text).FirstOrDefault(s => s != null);

    static string? Decision(JsonObject d) => First(d, "question", "prompt", "text");
    static string? Clip(string? s, int max)
    {
        if (s == null || s.Length <= max) return s;
        int end = max - 1;
        if (char.IsSurrogatePair(s, end - 1)) end--;
        return s[..end] + "…";
    }

    static string? Line(string? s) => s == null ? null : Clip(Regex.Replace(s, @"\s+", " "), 180);

    static string? Detail(JsonNode? node)
    {
        var obj = node as JsonObject;
        var full = node.Word() ?? obj?["text"].Word();
        if (full == null)
        {
            List<string> parts = [];
            var values = new[] { "gist", "prompt", "message", "summary" }.Select(k => obj?[k].Word())
                .Concat(node.Rows("decisions").Select(Decision))
                .Concat((obj?["questions"] as JsonArray)?.Select(Detail) ?? []);
            foreach (var s in values)
                if (s != null && !parts.Any(p => p.Contains(s))) parts.Add(s);
            if (parts.Count == 0) return null;
            full = string.Join('\n', parts);
        }
        return Clip(Regex.Replace(full.ReplaceLineEndings("\n"), @"[ \t]*\n(?:[ \t]*\n)*",
            m => m.Value.Count(c => c == '\n') > 1 ? "\n\n" : "\n"), 800);
    }

    public static BotItemLink? Parse(JsonObject item, string? fallback)
    {
        var owner = item["owner"] as JsonObject;
        var name = owner?["name"].Word() ?? fallback;
        var status = item["status"].Word();
        if (name == null || item["uid"].Word() is not string uid || item["number"].Number() is not long n || n <= 0 ||
            status is not ("needs_you" or "in_progress" or "waiting" or "planned" or "done" or "canceled")) return null;
        var source = status switch
        {
            "needs_you" => item["question"],
            "waiting" => item["wait"],
            "canceled" => item["closeNote"],
            _ => null
        };
        var summary = Line(status == "needs_you" ?
            source.Rows("decisions").Select(Decision).FirstOrDefault(s => s != null) ??
            (source as JsonObject)?["gist"].Word() ?? Text(source) ?? Text(item["wait"]) : Text(source));
        var detail = Detail(source) ?? (status == "needs_you" ? Detail(item["wait"]) : null);
        return new(name, n)
        {
            Uid = uid, Status = status, Title = Line(item["title"].Word()) ?? $"Item #{n}",
            BotId = owner?["botId"].Word(), ChatId = (item["chat"] as JsonObject)?["id"].Word(),
            UpdatedAt = item["updatedAt"].Number(), Summary = summary, Detail = summary == detail ? null : detail
        };
    }
}
