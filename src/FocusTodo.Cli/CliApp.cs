using FocusTodo.Core;

namespace FocusTodo.Cli;

public sealed record CliResult(int ExitCode, string Stdout, string Stderr);

public static class CliApp
{
    private static readonly string Usage = """
        Usage: focus-todo <command> [options]

        Commands:
          categories [--data-dir <dir>] [--json]
          list [--category <id|title>] [--bot <name|none>] [--open|--done|--all|--archived]
               [--data-dir <dir>] [--json]
          add <text> [--category <id|title>] [--priority urgent|high|medium|low|none]
                     [--due YYYY-MM-DD] [--tag <t> ...] [--bot <name|none>] [--item <Bot#N>]
                     [--data-dir <dir>] [--json]
          done <id|ref> [--undo] [--data-dir <dir>] [--json]
          move <id|ref> --category <id|title> [--data-dir <dir>] [--json]
          update <id|ref> [--text <t>] [--category <id|title>] [--priority <p>]
                          [--due <YYYY-MM-DD|none>] [--tag <t> ...] [--clear-tags]
                          [--bot <name|none>] [--item <Bot#N|none>] [--data-dir <dir>] [--json]

        Global options:
          --data-dir <dir>   Override store directory (takes precedence over ORCA_FOCUS_TODO_DIR)
          -h, --help         Show help for focus-todo or a subcommand

        """.ReplaceLineEndings("\n");

    private static readonly Dictionary<string, string> SubcommandUsage = new(StringComparer.Ordinal)
    {
        ["categories"] = """
            Usage: focus-todo categories [--data-dir <dir>] [--json]

            List all categories with open and total non-archived to-do counts.

            """.ReplaceLineEndings("\n"),
        ["list"] = """
            Usage: focus-todo list [--category <id|title>] [--bot <name|none>] [--open|--done|--all|--archived]
                                   [--data-dir <dir>] [--json]

            List to-dos in storage order (defaults to --open).

            """.ReplaceLineEndings("\n"),
        ["add"] = """
            Usage: focus-todo add <text> [--category <id|title>] [--priority urgent|high|medium|low|none]
                                  [--due YYYY-MM-DD] [--tag <t> ...] [--bot <name|none>] [--item <Bot#N>]
                                  [--data-dir <dir>] [--json]

            Add a new to-do. Unknown --category falls back to the default category without creating one.

            """.ReplaceLineEndings("\n"),
        ["done"] = """
            Usage: focus-todo done <id|ref> [--undo] [--data-dir <dir>] [--json]

            Mark a to-do done, or reopen it with --undo.

            """.ReplaceLineEndings("\n"),
        ["move"] = """
            Usage: focus-todo move <id|ref> --category <id|title> [--data-dir <dir>] [--json]

            Move a to-do to an existing category.

            """.ReplaceLineEndings("\n"),
        ["update"] = """
            Usage: focus-todo update <id|ref> [--text <t>] [--category <id|title>] [--priority <p>]
                                     [--due <YYYY-MM-DD|none>] [--tag <t> ...] [--clear-tags]
                                     [--bot <name|none>] [--item <Bot#N|none>] [--data-dir <dir>] [--json]

            Update one or more fields on an existing to-do.

            """.ReplaceLineEndings("\n")
    };

    private sealed record ParsedArgs(
        List<string> Positionals,
        Dictionary<string, List<string>> Flags,
        HashSet<string> Booleans,
        bool HelpRequested);

    public static async Task<CliResult> RunAsync(
        IReadOnlyList<string> args,
        string? storeDirOverride = null,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        var wantsJson = HasFlagBeforeSeparator(args, "--json");
        try
        {
            string? leadingDataDir = null;
            int cmdIndex = 0;
            while (cmdIndex < args.Count)
            {
                var token = args[cmdIndex];
                if (token == "--data-dir")
                {
                    if (cmdIndex + 1 >= args.Count || args[cmdIndex + 1] == "--")
                        throw new InvalidOperationException("Missing value for --data-dir.");
                    leadingDataDir = NormalizeDataDir(args[cmdIndex + 1]);
                    cmdIndex += 2;
                    continue;
                }
                if (token.StartsWith("--data-dir=", StringComparison.Ordinal))
                {
                    leadingDataDir = NormalizeDataDir(token["--data-dir=".Length..]);
                    cmdIndex += 1;
                    continue;
                }
                break;
            }

            if (cmdIndex >= args.Count)
                return new CliResult(0, Usage, "");

            var cmd = args[cmdIndex];
            if (cmd is "--help" or "-h")
                return new CliResult(0, Usage, "");

            if (cmd == "help")
            {
                if (cmdIndex + 1 < args.Count && SubcommandUsage.TryGetValue(args[cmdIndex + 1], out var helpText))
                    return new CliResult(0, helpText, "");
                return new CliResult(0, Usage, "");
            }

            if (!SubcommandUsage.TryGetValue(cmd, out var subHelp))
                throw new InvalidOperationException($"Unknown command \"{cmd}\". Run \"focus-todo --help\" for usage.");

            var rest = args.Skip(cmdIndex + 1).ToArray();
            var (valueFlags, boolFlags) = CommandFlags(cmd);
            var parsed = ParseArgs(rest, valueFlags, boolFlags);
            if (parsed.HelpRequested)
                return new CliResult(0, subHelp, "");

            var paths = ResolvePaths(parsed, leadingDataDir, storeDirOverride);
            var repo = new FocusTodoStoreRepository(paths);
            var clock = timeProvider ?? TimeProvider.System;

            return cmd switch
            {
                "categories" => await RunCategoriesAsync(parsed, repo),
                "list" => await RunListAsync(parsed, repo),
                "add" => await RunAddAsync(parsed, repo, clock, cancellationToken),
                "done" => await RunDoneAsync(parsed, repo, clock, cancellationToken),
                "move" => await RunMoveAsync(parsed, repo, cancellationToken),
                "update" => await RunUpdateAsync(parsed, repo, cancellationToken),
                _ => throw new InvalidOperationException($"Unknown command \"{cmd}\". Run \"focus-todo --help\" for usage.")
            };
        }
        catch (Exception ex)
        {
            return Fail(wantsJson, ex.Message);
        }
    }

    private static async Task<CliResult> RunCategoriesAsync(ParsedArgs parsed, FocusTodoStoreRepository repo)
    {
        if (parsed.Positionals.Count > 0)
            throw new InvalidOperationException($"Unexpected argument \"{parsed.Positionals[0]}\".");

        var store = await repo.ReadAsync();
        var categories = TodoDomain.GetCategoryStats(store.Todos, store.Lists);
        var text = string.Join('\n', categories.Select(c =>
            $"{c.Id}\t{c.Title}{(c.IsDefault ? " [default]" : "")}\topen:{c.OpenCount} total:{c.TotalCount}"));
        return Ok(parsed.Booleans.Contains("json"), new { categories }, text);
    }

    private static async Task<CliResult> RunListAsync(ParsedArgs parsed, FocusTodoStoreRepository repo)
    {
        if (parsed.Positionals.Count > 0)
            throw new InvalidOperationException($"Unexpected argument \"{parsed.Positionals[0]}\".");

        string[] modeNames = ["open", "done", "all", "archived"];
        var modes = modeNames.Where(parsed.Booleans.Contains).ToArray();
        if (modes.Length > 1)
            throw new InvalidOperationException($"Conflicting list filters: {string.Join(", ", modes.Select(m => $"--{m}"))}.");

        var mode = modes.Length == 1 ? modes[0] : "open";
        var store = await repo.ReadAsync();
        var catArg = LastFlag(parsed, "category");
        var cat = catArg != null ? RequireCategory(store.Lists, catArg) : null;
        var botArg = LastFlag(parsed, "bot");
        var botFilter = botArg?.Trim();

        var filtered = store.Todos.Where(todo =>
        {
            if (cat != null && TodoDomain.ListOf(todo) != cat.Id)
                return false;

            if (botFilter != null)
            {
                if (botFilter.Length == 0 || botFilter.Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    if (todo.Bot != null) return false;
                }
                else if (todo.Bot == null || !todo.Bot.Name.Equals(botFilter, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (mode == "archived")
                return todo.ArchivedAt != null;
            if (todo.ArchivedAt != null)
                return false;

            return mode switch
            {
                "all" => true,
                "done" => todo.Done,
                _ => !todo.Done
            };
        }).ToList();

        var todos = filtered.Select(TodoDomain.WithExplicitList).ToList();
        var text = filtered.Count == 0
            ? "No to-dos."
            : string.Join('\n', filtered.Select(todo => FormatTodoLine(todo, store.Lists)));
        return Ok(parsed.Booleans.Contains("json"), new { todos, count = todos.Count }, text);
    }

    private static async Task<CliResult> RunAddAsync(
        ParsedArgs parsed,
        FocusTodoStoreRepository repo,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var text = string.Join(' ', parsed.Positionals).Trim();
        if (text.Length == 0)
            throw new InvalidOperationException("Missing to-do text. Usage: focus-todo add <text> [options]");

        var priorityArg = LastFlag(parsed, "priority");
        var priority = priorityArg != null ? TodoDomain.ParsePriority(priorityArg) : "none";
        var dueArg = LastFlag(parsed, "due");
        var due = dueArg != null ? TodoDomain.ParseDue(dueArg, allowNone: false) : null;
        var botArg = LastFlag(parsed, "bot");
        var bot = botArg != null ? TodoDomain.ParseBot(botArg) : null;
        var projectArg = LastFlag(parsed, "project")?.Trim();
        var project = string.IsNullOrEmpty(projectArg) ? null : projectArg;
        var itemArg = LastFlag(parsed, "item");
        var botItem = itemArg != null ? TodoDomain.ParseBotItem(itemArg, allowNone: false) : null;
        var tags = parsed.Flags.TryGetValue("tag", out var rawTags)
            ? StoreJson.CleanTags(rawTags.SelectMany(t => t.Split(',')))
            : [];
        var catArg = LastFlag(parsed, "category");

        var id = Guid.NewGuid().ToString("N");
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        TodoList chosenCat = new(TodoDomain.DefaultList, "Focus Todo");
        bool fallbackToDefault = false;
        Todo? created = null;

        var saved = await repo.UpdateAsync(current =>
        {
            var matched = catArg != null ? TodoDomain.FindCategory(current.Lists, catArg) : null;
            var defaultCat = current.Lists.FirstOrDefault(l => l.Id == TodoDomain.DefaultList) ?? current.Lists[0];
            chosenCat = matched ?? defaultCat;
            fallbackToDefault = catArg != null && matched == null;
            var todo = new Todo(id, text, now)
            {
                Project = project,
                Bot = bot,
                Priority = priority != "none" ? priority : null,
                Tags = tags.Length > 0 ? tags : null,
                Due = due,
                List = chosenCat.Id != TodoDomain.DefaultList ? chosenCat.Id : null,
                BotItem = botItem
            };
            var normalized = StoreJson.Normalize(current with { Todos = [.. current.Todos, todo] });
            created = normalized.Todos[^1];
            return normalized;
        }, cancellationToken);

        var note = fallbackToDefault
            ? $" (category \"{catArg}\" not found; placed in \"{chosenCat.Title}\")"
            : "";
        return Ok(
            parsed.Booleans.Contains("json"),
            new { todo = TodoDomain.WithExplicitList(created!), category = CategoryForOutput(chosenCat), fallbackToDefault },
            $"Added {FormatTodoLine(created!, saved.Lists)}{note}");
    }

    private static async Task<CliResult> RunDoneAsync(
        ParsedArgs parsed,
        FocusTodoStoreRepository repo,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (parsed.Positionals.Count != 1)
            throw new InvalidOperationException("Expected exactly one <id|ref>. Usage: focus-todo done <id|ref> [--undo]");

        var targetRef = parsed.Positionals[0];
        var done = !parsed.Booleans.Contains("undo");
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        Todo? updated = null;

        var saved = await repo.UpdateAsync(current =>
        {
            var targetIndex = RequireTodoIndex(current, targetRef);
            var todos = current.Todos.ToList();
            todos[targetIndex] = todos[targetIndex].WithDone(done, now);
            var normalized = StoreJson.Normalize(current with { Todos = todos });
            updated = normalized.Todos[targetIndex];
            return normalized;
        }, cancellationToken);

        return Ok(
            parsed.Booleans.Contains("json"),
            new { todo = TodoDomain.WithExplicitList(updated!) },
            $"{(done ? "Done" : "Reopened")} {FormatTodoLine(updated!, saved.Lists)}");
    }

    private static async Task<CliResult> RunMoveAsync(
        ParsedArgs parsed,
        FocusTodoStoreRepository repo,
        CancellationToken cancellationToken)
    {
        if (parsed.Positionals.Count != 1)
            throw new InvalidOperationException("Expected exactly one <id|ref>. Usage: focus-todo move <id|ref> --category <id|title>");

        var catArg = LastFlag(parsed, "category");
        if (string.IsNullOrEmpty(catArg))
            throw new InvalidOperationException("Missing required --category <id|title>.");

        var targetRef = parsed.Positionals[0];
        Todo? updated = null;
        TodoList chosenCat = new(TodoDomain.DefaultList, "Focus Todo");

        var saved = await repo.UpdateAsync(current =>
        {
            var targetIndex = RequireTodoIndex(current, targetRef);
            chosenCat = RequireCategory(current.Lists, catArg);
            var nextList = chosenCat.Id == TodoDomain.DefaultList ? null : chosenCat.Id;
            var todos = current.Todos.ToList();
            todos[targetIndex] = todos[targetIndex] with { List = nextList };
            var normalized = StoreJson.Normalize(current with { Todos = todos });
            updated = normalized.Todos[targetIndex];
            return normalized;
        }, cancellationToken);

        return Ok(
            parsed.Booleans.Contains("json"),
            new { todo = TodoDomain.WithExplicitList(updated!), category = CategoryForOutput(chosenCat) },
            $"Moved {FormatTodoLine(updated!, saved.Lists)}");
    }

    private static async Task<CliResult> RunUpdateAsync(
        ParsedArgs parsed,
        FocusTodoStoreRepository repo,
        CancellationToken cancellationToken)
    {
        if (parsed.Positionals.Count != 1)
            throw new InvalidOperationException("Expected exactly one <id|ref>. Usage: focus-todo update <id|ref> [options]");

        var targetRef = parsed.Positionals[0];
        var textArg = LastFlag(parsed, "text");
        var catArg = LastFlag(parsed, "category");
        var priorityArg = LastFlag(parsed, "priority");
        var dueArg = LastFlag(parsed, "due");
        var hasTagArgs = parsed.Flags.TryGetValue("tag", out var tagArgs);
        var clearTags = parsed.Booleans.Contains("clear-tags");
        var botArg = LastFlag(parsed, "bot");
        var projectArg = LastFlag(parsed, "project");
        var itemArg = LastFlag(parsed, "item");

        if (textArg == null &&
            catArg == null &&
            priorityArg == null &&
            dueArg == null &&
            !hasTagArgs &&
            !clearTags &&
            botArg == null &&
            projectArg == null &&
            itemArg == null)
        {
            throw new InvalidOperationException("No update fields specified.");
        }

        string? nextText = null;
        if (textArg != null)
        {
            nextText = textArg.Trim();
            if (nextText.Length == 0)
                throw new InvalidOperationException("Text cannot be empty.");
        }

        var nextPriority = priorityArg != null ? TodoDomain.ParsePriority(priorityArg) : null;
        var nextDue = dueArg != null ? TodoDomain.ParseDue(dueArg, allowNone: true) : null;
        var nextBot = botArg != null ? TodoDomain.ParseBot(botArg) : null;
        var nextItem = itemArg != null ? TodoDomain.ParseBotItem(itemArg, allowNone: true) : null;
        string? nextProject = null;
        if (projectArg != null)
        {
            var trimmed = projectArg.Trim();
            nextProject = trimmed.Length == 0 || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : trimmed;
        }
        string[]? nextTags = hasTagArgs
            ? StoreJson.CleanTags(tagArgs!.SelectMany(t => t.Split(',')))
            : clearTags
                ? []
                : null;

        Todo? updated = null;
        var saved = await repo.UpdateAsync(current =>
        {
            var targetIndex = RequireTodoIndex(current, targetRef);
            var nextCat = catArg != null ? RequireCategory(current.Lists, catArg) : null;
            var todos = current.Todos.ToList();
            var todo = todos[targetIndex];
            todos[targetIndex] = todo with
            {
                Text = nextText ?? todo.Text,
                List = nextCat != null ? (nextCat.Id == TodoDomain.DefaultList ? null : nextCat.Id) : todo.List,
                Priority = nextPriority != null ? (nextPriority == "none" ? null : nextPriority) : todo.Priority,
                Due = dueArg != null ? nextDue : todo.Due,
                Tags = nextTags != null ? (nextTags.Length > 0 ? nextTags : null) : todo.Tags,
                Bot = botArg != null ? MergeBot(todo.Bot, nextBot) : todo.Bot,
                Project = projectArg != null ? nextProject : todo.Project,
                BotItem = itemArg != null ? MergeBotItem(todo.BotItem, nextItem) : todo.BotItem
            };
            var normalized = StoreJson.Normalize(current with { Todos = todos });
            updated = normalized.Todos[targetIndex];
            return normalized;
        }, cancellationToken);

        return Ok(
            parsed.Booleans.Contains("json"),
            new { todo = TodoDomain.WithExplicitList(updated!) },
            $"Updated {FormatTodoLine(updated!, saved.Lists)}");
    }

    private static BotRef? MergeBot(BotRef? existing, BotRef? parsed)
    {
        if (parsed == null) return null;
        if (existing != null && existing.Name.Equals(parsed.Name, StringComparison.OrdinalIgnoreCase))
            return existing.Name.Equals(parsed.Name, StringComparison.Ordinal) ? existing : existing with { Name = parsed.Name };
        return parsed;
    }

    private static BotItemLink? MergeBotItem(BotItemLink? existing, BotItemLink? parsed)
    {
        if (parsed == null) return null;
        if (existing != null &&
            existing.ItemNumber == parsed.ItemNumber &&
            existing.BotName.Equals(parsed.BotName, StringComparison.OrdinalIgnoreCase))
        {
            return existing.BotName.Equals(parsed.BotName, StringComparison.Ordinal)
                ? existing
                : existing with { BotName = parsed.BotName };
        }
        return parsed;
    }

    private static (HashSet<string> ValueFlags, HashSet<string> BoolFlags) CommandFlags(string cmd) => cmd switch
    {
        "categories" => ([], ["json"]),
        "list" => (["category", "bot"], ["open", "done", "all", "archived", "json"]),
        "add" => (["category", "priority", "due", "tag", "bot", "project", "item"], ["json"]),
        "done" => ([], ["undo", "json"]),
        "move" => (["category"], ["json"]),
        "update" => (["text", "category", "priority", "due", "tag", "bot", "project", "item"], ["clear-tags", "json"]),
        _ => ([], [])
    };

    private static bool HasFlagBeforeSeparator(IReadOnlyList<string> args, string flag)
    {
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == "--") break;
            if (args[i] == flag) return true;
        }
        return false;
    }

    private static string? NormalizeDataDir(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static StorePaths ResolvePaths(ParsedArgs parsed, string? leadingDataDir, string? storeDirOverride)
    {
        string? explicitDir = leadingDataDir;
        if (parsed.Flags.TryGetValue("data-dir", out var values))
        {
            foreach (var raw in values)
                explicitDir = NormalizeDataDir(raw);
        }
        return StorePaths.Resolve(explicitDir ?? storeDirOverride);
    }

    private static ParsedArgs ParseArgs(
        IReadOnlyList<string> argv,
        HashSet<string> valueFlags,
        HashSet<string> boolFlags)
    {
        var positionals = new List<string>();
        var flags = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var booleans = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < argv.Count; i++)
        {
            var token = argv[i];
            if (token == "--")
            {
                for (int j = i + 1; j < argv.Count; j++)
                    positionals.Add(argv[j]);
                break;
            }
            if (token is "-h" or "--help")
                return new ParsedArgs(positionals, flags, booleans, HelpRequested: true);
            if (token.StartsWith("--help=", StringComparison.Ordinal))
                throw new InvalidOperationException("Flag --help does not take a value.");
            if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length == 2)
            {
                positionals.Add(token);
                continue;
            }
            var eq = token.IndexOf('=');
            var name = eq == -1 ? token[2..] : token[2..eq];
            if (boolFlags.Contains(name))
            {
                if (eq != -1)
                    throw new InvalidOperationException($"Flag --{name} does not take a value.");
                booleans.Add(name);
                continue;
            }
            if (name == "data-dir" || valueFlags.Contains(name))
            {
                string val;
                if (eq == -1)
                {
                    if (i + 1 >= argv.Count || argv[i + 1] == "--")
                        throw new InvalidOperationException($"Missing value for --{name}.");
                    val = argv[++i];
                }
                else
                {
                    val = token[(eq + 1)..];
                }
                if (!flags.TryGetValue(name, out var list))
                {
                    list = [];
                    flags[name] = list;
                }
                list.Add(val);
                continue;
            }
            throw new InvalidOperationException($"Unknown option \"--{name}\".");
        }

        return new ParsedArgs(positionals, flags, booleans, HelpRequested: false);
    }

    private static string? LastFlag(ParsedArgs parsed, string name) =>
        parsed.Flags.TryGetValue(name, out var values) && values.Count > 0 ? values[^1] : null;

    private static TodoList RequireCategory(IReadOnlyList<TodoList> lists, string query)
    {
        var found = TodoDomain.FindCategory(lists, query);
        if (found != null) return found;
        var names = string.Join(", ", lists.Select(l => $"{l.Title} ({l.Id})"));
        throw new InvalidOperationException($"Category \"{query}\" not found. Existing categories: {names}.");
    }

    private static int RequireTodoIndex(FocusTodoStore store, string refOrId)
    {
        var trimmed = refOrId.Trim();
        if (trimmed.Length > 0)
        {
            var upper = trimmed.ToUpperInvariant();
            for (int i = 0; i < store.Todos.Count; i++)
            {
                if (string.Equals(store.Todos[i].Ref, upper, StringComparison.Ordinal))
                    return i;
            }
            for (int i = 0; i < store.Todos.Count; i++)
            {
                if (string.Equals(store.Todos[i].Id, trimmed, StringComparison.Ordinal))
                    return i;
            }
        }
        throw new InvalidOperationException($"To-do \"{refOrId}\" not found.");
    }

    private static object CategoryForOutput(TodoList category) =>
        new { id = category.Id, title = category.Title, isDefault = category.Id == TodoDomain.DefaultList };

    private static string FormatTodoLine(Todo todo, IReadOnlyList<TodoList> lists)
    {
        var mark = todo.Done ? "[x]" : "[ ]";
        var @ref = string.IsNullOrEmpty(todo.Ref) ? "" : $"{todo.Ref} ";
        var listId = TodoDomain.ListOf(todo);
        var cat = lists.FirstOrDefault(l => l.Id == listId)?.Title ?? TodoDomain.DefaultList;
        var priority = TodoDomain.PriorityOf(todo);
        var prio = priority != "none" ? $" !{priority}" : "";
        var due = string.IsNullOrEmpty(todo.Due) ? "" : $" due:{todo.Due}";
        var bot = todo.Bot != null
            ? $" @bot:{todo.Bot.Name}{(string.IsNullOrEmpty(todo.Bot.Server) ? "" : $"@{todo.Bot.Server}")}"
            : "";
        var proj = string.IsNullOrEmpty(todo.Project) ? "" : $" @{todo.Project}";
        var tags = todo.Tags is { Length: > 0 } ? string.Concat(todo.Tags.Select(t => $" #{t}")) : "";
        var item = todo.BotItem != null ? $" [{todo.BotItem.BotName}#{todo.BotItem.ItemNumber}]" : "";
        return $"{mark} {@ref}{TodoDomain.TitleOf(todo)} ({cat}){prio}{due}{bot}{proj}{tags}{item}";
    }

    private static CliResult Ok<T>(bool json, T payload, string text) =>
        new(0, json ? StoreJson.SerializeJson(payload, indented: true) + "\n" : (text.Length > 0 ? text + "\n" : ""), "");

    private static CliResult Fail(bool json, string message) =>
        new(1, "", json ? StoreJson.SerializeJson(new { error = message }, indented: false) + "\n" : $"Error: {message}\n");
}
