using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FocusTodo.Core;

public sealed class NewerSchemaException(double version)
    : InvalidOperationException($"store.json schemaVersion {version} is newer than 1. Read-only protection prevents downgrade.");

public static class StoreJson
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = Utf8JsonEncoder.Instance,
        NewLine = "\n",
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = Utf8JsonEncoder.Instance,
        WriteIndented = false
    };

    private sealed class Utf8JsonEncoder : JavaScriptEncoder
    {
        public static readonly Utf8JsonEncoder Instance = new();

        public override int MaxOutputCharactersPerInputCharacter =>
            UnsafeRelaxedJsonEscaping.MaxOutputCharactersPerInputCharacter;

        public override bool WillEncode(int unicodeScalar)
        {
            if (!Rune.IsValid(unicodeScalar)) return true;
            if (unicodeScalar > 0xFFFF) return false;
            return UnsafeRelaxedJsonEscaping.WillEncode(unicodeScalar);
        }

        public override unsafe int FindFirstCharacterToEncode(char* text, int textLength)
        {
            if (textLength < 0) throw new ArgumentOutOfRangeException(nameof(textLength));
            if (textLength == 0) return -1;
            ArgumentNullException.ThrowIfNull(text);

            for (int i = 0; i < textLength;)
            {
                char c = text[i];
                if (!char.IsSurrogate(c))
                {
                    if (UnsafeRelaxedJsonEscaping.WillEncode(c))
                        return i;
                    i++;
                }
                else if (char.IsHighSurrogate(c) && i + 1 < textLength && char.IsLowSurrogate(text[i + 1]))
                {
                    i += 2;
                }
                else
                {
                    return i;
                }
            }
            return -1;
        }

        public override unsafe bool TryEncodeUnicodeScalar(
            int unicodeScalar,
            char* buffer,
            int bufferLength,
            out int numberOfCharactersWritten) =>
            UnsafeRelaxedJsonEscaping.TryEncodeUnicodeScalar(
                unicodeScalar,
                buffer,
                bufferLength,
                out numberOfCharactersWritten);
    }

    public static string Serialize(FocusTodoStore store) => JsonSerializer.Serialize(store, Options) + "\n";

    public static string SerializeJson<T>(T value, bool indented = true) =>
        JsonSerializer.Serialize(value, indented ? Options : CompactOptions);

    internal static string? Str(JsonNode? node) =>
        node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;

    private static long? Integer(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<long>(out var number)) return number;
        return value.TryGetValue<decimal>(out var n) && n is >= long.MinValue and <= long.MaxValue
            && decimal.IsInteger(n) ? (long)n : null;
    }

    private static string Title(JsonNode? value)
    {
        var title = Regex.Replace((Str(value) ?? "").Trim(), @"\s+", " ");
        return title.Length == 0 ? "Focus Todo" : title[..Math.Min(40, title.Length)].TrimEnd();
    }

    public static string[] CleanTags(IEnumerable<string> tags) => tags
        .Select(tag => Regex.Replace(tag.Trim().TrimStart('#'), @"[\s,]+", "-"))
        .Where(tag => tag.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static FocusTodoStore Normalize(FocusTodoStore store)
    {
        var copy = Parse(Serialize(store));
        TodoRefs.Assign(copy);
        return copy;
    }

    public static FocusTodoStore Parse(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject root) throw new JsonException("Expected a store object.");
        if (root["schemaVersion"] is JsonValue schema && schema.TryGetValue<double>(out var version) && version > 1)
            throw new NewerSchemaException(version);
        root["schemaVersion"] = 1;
        var lists = new List<TodoList>();
        var ids = new HashSet<string>();
        foreach (var list in (root["lists"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (Str(list["id"]) is not { Length: > 0 } id || !ids.Add(id)) continue;
            list["title"] = Title(list["title"]);
            list["project"] = Str(list["project"])?.Trim();
            lists.Add(list.Deserialize<TodoList>(Options)!);
        }
        if (!ids.Contains("default")) lists.Insert(0, new("default", Title(root["title"])));

        var todos = ParseTodos(root["todos"]).Select(t =>
            t.List != null && !ids.Contains(t.List) ? t with { List = null } : t).ToList();

        var refs = root["refs"] as JsonObject ?? new();
        var prefixes = refs["prefixes"] as JsonObject ?? new();
        var next = refs["next"] as JsonObject ?? new();
        foreach (var (key, value) in prefixes.ToArray())
            if (!Regex.IsMatch(Str(value) ?? "", @"^[A-Z0-9]{1,4}\z")) prefixes.Remove(key);
        foreach (var (key, value) in next.ToArray())
        {
            if (Integer(value) is long number && number > 0) next[key] = number;
            else next.Remove(key);
        }
        refs["prefixes"] = prefixes;
        refs["next"] = next;
        root.Remove("lists");
        root.Remove("todos");
        root["refs"] = refs;
        return root.Deserialize<FocusTodoStore>(Options)! with { Lists = lists, Todos = todos };
    }

    internal static IEnumerable<Todo> ParseTodos(JsonNode? array)
    {
        foreach (var t in (array as JsonArray ?? []).OfType<JsonObject>())
        {
            if (Str(t["id"]) == null || Str(t["text"]) is not string text) continue;
            t["text"] = Regex.Replace(text, @"\[@([^\]\n]+)\]\(agent:[^)\s]*\)", "@$1");
            t["done"] = t["done"]?.GetValueKind() == JsonValueKind.True;
            t["createdAt"] = Integer(t["createdAt"]) ?? 0;
            t["doneAt"] = Integer(t["doneAt"]);
            t["archivedAt"] = Integer(t["archivedAt"]);
            if (!Regex.IsMatch(Str(t["ref"]) ?? "", @"^[A-Z0-9]{1,4}-[1-9][0-9]{0,8}\z")) t.Remove("ref");
            if (!Regex.IsMatch(Str(t["due"]) ?? "", @"^[0-9]{4}-[0-9]{2}-[0-9]{2}\z")) t.Remove("due");
            if (Str(t["project"]) is null or "") t.Remove("project");
            if (Str(t["list"]) is null or "" or "default") t.Remove("list");
            if (Str(t["priority"]) is not ("urgent" or "high" or "medium" or "low")) t.Remove("priority");
            if (Str(t["color"]) is not ("blue" or "orange" or "aqua" or "yellow" or "magenta" or "green" or "violet"))
                t.Remove("color");
            var tags = CleanTags((t["tags"] as JsonArray ?? []).Select(Str).OfType<string>());
            t["tags"] = tags.Length > 0 ? JsonSerializer.SerializeToNode(tags) : null;
            CleanLinks(t);
            yield return t.Deserialize<Todo>(Options)!;
        }
    }

    private static void CleanLinks(JsonObject todo)
    {
        static void Trim(JsonObject obj, params string[] keys)
        {
            foreach (var key in keys)
                obj[key] = Str(obj[key])?.Trim() is { Length: > 0 } s ? s : null;
        }

        if (todo["bot"] is JsonObject bot && !string.IsNullOrWhiteSpace(Str(bot["name"])))
            Trim(bot, "name", "id", "server");
        else todo.Remove("bot");

        if (todo["botChat"] is JsonObject chat && !string.IsNullOrWhiteSpace(Str(chat["botName"]))
            && Integer(chat["sentAt"]) is long sentAt)
        {
            chat["sentAt"] = sentAt;
            Trim(chat, "botName", "botId", "chatId", "title", "server", "messageId");
            chat["autoBindSuppressed"] = chat["autoBindSuppressed"]?.GetValueKind() == JsonValueKind.True;
        }
        else todo.Remove("botChat");

        if (todo["botItem"] is JsonObject item && !string.IsNullOrWhiteSpace(Str(item["botName"]))
            && Integer(item["itemNumber"]) is long itemNumber && itemNumber > 0)
        {
            item["itemNumber"] = itemNumber;
            Trim(item, "botName", "uid", "botId", "chatId", "title", "summary", "detail");
            if (Str(item["status"]) is not ("needs_you" or "in_progress" or "waiting" or "planned" or "done" or "canceled"))
                item.Remove("status");
            item["updatedAt"] = Integer(item["updatedAt"]);
            item["syncedAt"] = Integer(item["syncedAt"]);
            item["autoTicked"] = item["autoTicked"]?.GetValueKind() == JsonValueKind.True;
        }
        else todo.Remove("botItem");
    }
}
