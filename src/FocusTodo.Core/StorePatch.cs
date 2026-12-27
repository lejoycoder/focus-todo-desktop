using System.Text.Json;
using System.Text.Json.Nodes;

namespace FocusTodo.Core;

internal static class StorePatch
{
    public static FocusTodoStore Apply(FocusTodoStore current, FocusTodoStore before, FocusTodoStore after)
    {
        if (after.SchemaVersion > 1) throw new NewerSchemaException(after.SchemaVersion);
        if (!after.Lists.Any(l => l.Id == "default"))
            throw new InvalidOperationException("The default list cannot be deleted.");

        // Account for historical numbers even if the edit deletes their last owner.
        TodoRefs.AdvanceCounters(current);
        foreach (var (project, prefix) in after.Refs.Prefixes)
            current.Refs.Prefixes.TryAdd(project, prefix);
        foreach (var (prefix, next) in after.Refs.Next)
            current.Refs.Next[prefix] = Math.Max(current.Refs.Next.GetValueOrDefault(prefix), next);
        var merged = current with
        {
            Extra = Preserve(current.Extra, after.Extra),
            Refs = current.Refs with { Extra = Preserve(current.Refs.Extra, after.Refs.Extra) },
            Lists = Merge(current.Lists, before.Lists, after.Lists, l => l.Id),
            Todos = Merge(current.Todos, before.Todos, after.Todos, t => t.Id)
        };
        return StoreJson.Normalize(merged);
    }

    private static Dictionary<string, JsonElement>? Preserve(Dictionary<string, JsonElement>? latest,
        Dictionary<string, JsonElement>? incoming)
    {
        if (incoming == null) return latest;
        latest ??= [];
        foreach (var (key, value) in incoming) latest.TryAdd(key, value);
        return latest;
    }

    private static List<T> Merge<T>(List<T> latest, List<T> before, List<T> after, Func<T, string> id)
        where T : Extensible
    {
        var previous = before.DistinctBy(id).ToDictionary(id);
        var present = latest.DistinctBy(id).ToDictionary(id);
        var result = new List<T>();
        foreach (var edited in after.DistinctBy(id))
        {
            var key = id(edited);
            if (!previous.TryGetValue(key, out var old))
                result.Add(present.GetValueOrDefault(key) ?? edited);
            else if (present.TryGetValue(key, out var current))
            {
                if (old == edited) result.Add(current);
                else
                {
                    var target = Fields(current);
                    Patch(target, Fields(old), Fields(edited));
                    result.Add(target.Deserialize<T>(StoreJson.Options)!);
                }
            }
        }
        var ordered = result.Select(id).ToHashSet();
        result.AddRange(latest.Where(item => !previous.ContainsKey(id(item)) && !ordered.Contains(id(item))));
        return result;

        static JsonObject Fields(T value) => JsonSerializer.SerializeToNode(value, StoreJson.Options)!.AsObject();
    }

    private static void Patch(JsonObject target, JsonObject before, JsonObject after)
    {
        foreach (var key in before.Select(p => p.Key).Except(after.Select(p => p.Key)))
            target.Remove(key);
        foreach (var (key, value) in after)
        {
            if (JsonNode.DeepEquals(before[key], value)) continue;
            if (before[key] is JsonObject old && value is JsonObject edited && target[key] is JsonObject latest)
                Patch(latest, old, edited);
            else target[key] = value?.DeepClone();
        }
    }
}
