using System.Text;
using System.Text.RegularExpressions;

namespace FocusTodo.Core;

internal static class TodoRefs
{
    private const string Default = "TODO";

    internal static void AdvanceCounters(FocusTodoStore store)
    {
        var next = store.Refs.Next;
        foreach (var todo in store.Todos)
        {
            if (todo.Ref == null) continue;
            var parts = todo.Ref.Split('-');
            next[parts[0]] = Math.Max(next.GetValueOrDefault(parts[0]), long.Parse(parts[1]) + 1);
        }
    }

    internal static void Assign(FocusTodoStore store)
    {
        AdvanceCounters(store);
        var prefixes = store.Refs.Prefixes;
        var next = store.Refs.Next;
        var taken = prefixes.Values.Append(Default).ToHashSet();
        var seen = new HashSet<string>();
        // LINQ's stable sort breaks ties in file order. Keep the manual order in the store.
        foreach (var index in Enumerable.Range(0, store.Todos.Count).OrderBy(i => store.Todos[i].CreatedAt))
        {
            var todo = store.Todos[index];
            if (todo.Ref != null && seen.Add(todo.Ref)) continue;
            var prefix = Default;
            if (todo.Project is string project)
            {
                var key = project.ToLowerInvariant();
                if (!prefixes.TryGetValue(key, out prefix))
                    prefixes[key] = prefix = Candidates(project).FirstOrDefault(taken.Add) ?? Default;
            }
            var number = next.GetValueOrDefault(prefix, 1);
            next[prefix] = number + 1;
            store.Todos[index] = todo with { Ref = number <= 999_999_999 ? $"{prefix}-{number}" : null };
        }
    }

    private static IEnumerable<string> Candidates(string project)
    {
        static string Take(string value, int count) => value[..Math.Min(value.Length, count)];
        var split = Regex.Replace(project.Normalize(NormalizationForm.FormKD), "([a-z0-9])([A-Z])", "$1 $2");
        var words = Regex.Matches(split.ToUpperInvariant(), "[A-Z0-9]+").Select(m => m.Value).ToArray();
        var compact = words.Length == 0 ? "PRJ" : string.Concat(words);
        var stem = words.Length > 1 ? string.Concat(words.Take(4).Select(w => w[0])) : Take(compact, 3);
        var options = new[] { stem, Take(compact, 3), Take(compact, 4), Take(compact, 2) };
        return options.Concat(Enumerable.Range(2, 98).Select(i => Take(stem, i < 10 ? 3 : 2) + i))
            .Where(s => s.Length is >= 2 and <= 4 && s != Default).Distinct();
    }
}
