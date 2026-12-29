using System.Text;
using System.Text.Json;

namespace FocusTodo.Tests;

public class RepositoryTests : IDisposable
{
    readonly StorePaths paths = new(Directory.CreateTempSubdirectory("focus-tests-").FullName);
    public void Dispose() => Directory.Delete(paths.Directory, true);

    [Fact]
    public async Task MissingAndUnchangedStoresAreNotWritten()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var empty = await repo.ReadAsync();
        Assert.Empty(empty.Todos);
        await repo.SaveAsync(empty, empty);
        Assert.False(File.Exists(paths.StoreFile));
        var first = await repo.SaveAsync(empty, empty with { Todos = [new("a", "新建")] });
        var bytes = await File.ReadAllBytesAsync(paths.StoreFile);
        var text = Encoding.UTF8.GetString(bytes);
        Assert.StartsWith("{\n  \"schemaVersion\": 1,", text);
        Assert.EndsWith("}\n", text);
        Assert.DoesNotContain("\r", text);
        Assert.Equal("TODO-1", (await repo.ReadAsync()).Todos.Single().Ref);
        var compact = JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(text));
        await File.WriteAllTextAsync(paths.StoreFile, compact);
        await repo.SaveAsync(first, first);
        Assert.Equal(compact, await File.ReadAllTextAsync(paths.StoreFile));
        Assert.Single(Directory.GetFiles(paths.Directory));
    }

    [Theory]
    [InlineData("{bad", typeof(JsonException))]
    [InlineData("null", typeof(JsonException))]
    [InlineData("""{"schemaVersion":2,"todos":[{"v2":1}]}""", typeof(NewerSchemaException))]
    public async Task RefuseToOverwriteUnreadableData(string raw, Type error)
    {
        var repo = new FocusTodoStoreRepository(paths);
        var before = await repo.ReadAsync();
        File.WriteAllText(paths.StoreFile, raw);
        await Assert.ThrowsAnyAsync<Exception>(() => repo.ReadAsync());
        var exception = await Record.ExceptionAsync(() => repo.SaveAsync(before, before with { Todos = [new("x", "")] }));
        Assert.IsAssignableFrom(error, exception);
        Assert.Equal(raw, File.ReadAllText(paths.StoreFile));
    }

    [Fact]
    public async Task StaleEditorAppliesOnlyChangedFieldsAndKeepsForeignAdditionsAtTail()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var empty = await repo.ReadAsync();
        var original = await repo.SaveAsync(empty, empty with
        {
            Lists = [.. empty.Lists, new("x", "Work")],
            Todos = [new("a","A") { Due = "2026-12-01", BotItem = new("B", 9) { Title = "old" } },
                new("b","B"), new("c","C"), new("d","D")]
        });
        var a = original.Todos[0];
        await repo.SaveAsync(original, original with
        {
            Todos = [a with { Priority = "urgent", BotItem = a.BotItem! with { Summary = "new" } },
                original.Todos[2], original.Todos[3], new("e", "E")]
        });
        var saved = await repo.SaveAsync(original, original with
        {
            Lists = [original.Lists[0]],
            Todos = [original.Todos[2] with { List = "x" }, original.Todos[1] with { Text = "gone" },
                a with { Text = "updated", Due = null, BotItem = a.BotItem! with { Title = "edited" } }, new("f","F")]
        });
        Assert.Equal(["c", "a", "f", "e"], saved.Todos.Select(t => t.Id));
        Assert.Null(saved.Todos[0].List);
        Assert.Equal("TODO-3", saved.Todos[0].Ref);
        Assert.Equal("updated", saved.Todos[1].Text);
        Assert.Null(saved.Todos[1].Due);
        Assert.Equal("urgent", saved.Todos[1].Priority);
        Assert.Equal("new", saved.Todos[1].BotItem!.Summary);
        Assert.Equal("edited", saved.Todos[1].BotItem!.Title);
        Assert.Equal("TODO-6", saved.Todos[2].Ref);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SaveAsync(saved, saved with { Lists = [] }));
    }

    [Theory]
    [InlineData(null, 0, null)]
    [InlineData("Max", 1, "one")]
    [InlineData("Sam", 2, "one")]
    [InlineData("Sam", 1, "two")]
    public async Task StaleReopenPreservesExternalUnlinkOrReplacement(string? bot, long number, string? uid)
    {
        var repo = new FocusTodoStoreRepository(paths);
        var empty = await repo.ReadAsync();
        var original = await repo.SaveAsync(empty, empty with
        {
            Todos = [new("a", "A")
            {
                Done = true, DoneAt = 10, BotItem = new("Sam", 1) { Uid = "one", AutoTicked = true }
            }]
        });
        var todo = original.Todos.Single();
        var replacement = bot == null ? null : new BotItemLink(bot, number) { Uid = uid, AutoTicked = true };
        await repo.SaveAsync(original, original with { Todos = [todo with { BotItem = replacement }] });

        var saved = await repo.SaveAsync(original, original with { Todos = [todo.WithDone(false, 20)] });
        var reopened = Assert.Single(saved.Todos);
        Assert.False(reopened.Done);
        Assert.Null(reopened.DoneAt);
        Assert.Equal(replacement, reopened.BotItem);
    }

    [Fact]
    public async Task StaleLinkEditsRespectExternalBotAndChatChanges()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var empty = await repo.ReadAsync();
        var original = await repo.SaveAsync(empty, empty with
        {
            Todos = [new("a", "A")
            {
                Bot = new("Sam", "1"), BotChat = new("Sam", 10) { ChatId = "first" }
            }]
        });
        var todo = original.Todos.Single();
        var edit = todo with
        {
            Bot = todo.Bot! with { Server = "office" },
            BotChat = todo.BotChat! with { Title = "old" }
        };
        var stale = original with { Todos = [edit] };
        var unlinked = todo with { Bot = null, BotChat = null };
        var detached = await repo.SaveAsync(original, original with { Todos = [unlinked] });
        Assert.Equal(unlinked, (await repo.SaveAsync(original, stale)).Todos.Single());

        var rebound = todo with { Bot = new("Sam", "2"), BotChat = new("Sam", 20) { ChatId = "second" } };
        await repo.SaveAsync(detached, detached with { Todos = [rebound] });
        Assert.Equal(rebound, (await repo.SaveAsync(original, stale)).Todos.Single());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleSaveKeepsExternalTodoOrderWithOrWithoutTextEdit(bool editText)
    {
        var repo = new FocusTodoStoreRepository(paths);
        var empty = await repo.ReadAsync();
        var original = await repo.SaveAsync(empty, empty with { Todos = [new("a", "A"), new("b", "B")] });
        var a = original.Todos[0];
        var b = original.Todos[1];
        await repo.SaveAsync(original, original with { Todos = [b, a] });

        var edit = editText ? original with { Todos = [a with { Text = "Edited" }, b] } : original;
        var saved = await repo.SaveAsync(original, edit);
        Assert.Equal(["b", "a"], saved.Todos.Select(t => t.Id));
        Assert.Equal(editText ? "Edited" : "A", saved.Todos[1].Text);
    }

    [Fact]
    public async Task StaleSaveKeepsExternalListOrderAcrossLocalAddsAndDeletes()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var empty = await repo.ReadAsync();
        var original = await repo.SaveAsync(empty, empty with
        {
            Lists = [.. empty.Lists, new("a", "A"), new("b", "B"), new("c", "C")]
        });
        var lists = original.Lists;
        await repo.SaveAsync(original, original with
        {
            Lists = [lists[0], lists[2], new("other", "Other"), lists[1], lists[3]]
        });

        var saved = await repo.SaveAsync(original, original with
        {
            Lists = [lists[0], new("mine", "Mine"), lists[1] with { Title = "Edited" }, lists[2]]
        });
        Assert.Equal(["default", "b", "other", "a", "mine"], saved.Lists.Select(l => l.Id));
        Assert.Equal("Edited", saved.Lists[3].Title);
    }

    [Fact]
    public async Task WritersWaitForLiveLockThenRecoverStaleGuardAndLock()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var before = await repo.ReadAsync();
        File.WriteAllText(paths.LockFile, "owner\n");
        var guard = paths.LockFile + ".takeover";
        File.WriteAllText(guard, "");
        var first = repo.SaveAsync(before, before with { Todos = [new("a", "A")] });
        Assert.False(first.IsCompleted);
        Assert.False(File.Exists(paths.StoreFile));
        File.SetLastWriteTimeUtc(paths.LockFile, DateTime.UtcNow.AddSeconds(-6));
        File.SetLastWriteTimeUtc(guard, DateTime.UtcNow.AddSeconds(-31));
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.WhenAll(Enumerable.Range(1, 16).Select(i =>
            new FocusTodoStoreRepository(paths).SaveAsync(before, before with { Todos = [new(i.ToString(), "B")] })));
        var saved = await repo.ReadAsync();
        Assert.Equal(17, saved.Todos.Count);
        Assert.Equal(17, saved.Todos.Select(t => t.Ref).Distinct().Count());
        Assert.Single(Directory.GetFiles(paths.Directory));
    }

    [Fact]
    public async Task LeaseOnlyRenewsAndDeletesItsOwnToken()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        await using (await StoreLock.AcquireAsync(paths, clock))
        {
            Assert.EndsWith("\n", File.ReadAllText(paths.LockFile));
            clock.Advance(TimeSpan.FromMilliseconds(1250));
            Assert.Equal(clock.GetUtcNow().UtcDateTime, File.GetLastWriteTimeUtc(paths.LockFile));
            File.WriteAllText(paths.LockFile, "next-owner\n");
            var modified = File.GetLastWriteTimeUtc(paths.LockFile);
            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.Equal(modified, File.GetLastWriteTimeUtc(paths.LockFile));
        }
        Assert.Equal("next-owner\n", File.ReadAllText(paths.LockFile));
    }

    [Fact]
    public async Task SharingConflictsAreRetriedAndFailedRenameLeavesOriginalOnly()
    {
        var repo = new FocusTodoStoreRepository(paths);
        File.WriteAllText(paths.StoreFile, "{}");
        Task<FocusTodoStore> read;
        using (File.Open(paths.StoreFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            read = repo.ReadAsync();
        var before = await read;
        if (!OperatingSystem.IsWindows()) return;
        using (File.Open(paths.StoreFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Record.ExceptionAsync(() => repo.SaveAsync(before, before with { Todos = [new("a", "")] }));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        Assert.Equal("{}", File.ReadAllText(paths.StoreFile));
        Assert.Single(Directory.GetFiles(paths.Directory));
    }

    [Fact]
    public async Task WatcherIgnoresSelfAndFormattingButNotExternalRenameOrRevert()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var before = await repo.ReadAsync();
        var seen = System.Threading.Channels.Channel.CreateUnbounded<FocusTodoStore>();
        await using var watcher = new StoreFileWatcher(repo, before, store => seen.Writer.TryWrite(store),
            ex => seen.Writer.TryComplete(ex));
        var mine = await repo.SaveAsync(before, before with { Todos = [new("mine", "")] });
        await watcher.RefreshAsync();
        File.AppendAllText(paths.StoreFile, "  ");
        await watcher.RefreshAsync();
        Assert.False(seen.Reader.TryRead(out _));
        var other = new FocusTodoStoreRepository(paths);
        var external = await other.SaveAsync(mine, mine with { Todos = [new("other", "")] });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Equal("other", (await seen.Reader.ReadAsync(deadline.Token)).Todos.Single().Id);
        File.WriteAllText(Path.Combine(paths.Directory, "incoming"), StoreJson.Serialize(mine));
        File.Move(Path.Combine(paths.Directory, "incoming"), paths.StoreFile, true);
        Assert.Equal("mine", (await seen.Reader.ReadAsync(deadline.Token)).Todos.Single().Id);
    }

    [Fact]
    public async Task PreferencesUseOnlyTheDesktopFile()
    {
        var settings = new DesktopSettingsStore(paths);
        var defaults = await settings.ReadAsync();
        Assert.Equal("dark", defaults.Theme);
        Assert.True(defaults.DrawerWidth > 0);
        Assert.False(defaults.Pinned);
        Assert.False(defaults.StartAtLogin);
        Assert.True(defaults.DueReminders);
        Assert.Equal(14, defaults.ArchiveAfterDays);
        Assert.Empty(Directory.GetFiles(paths.Directory));
        var updated = defaults with
        {
            Theme = "light",
            Pinned = true,
            DrawerWidth = 510,
            StartAtLogin = true,
            GlobalHotkey = "Ctrl+Alt+T",
            ArchiveAfterDays = 0,
            DueReminders = false
        };
        await settings.SaveAsync(updated);
        Assert.Equal(updated, await new DesktopSettingsStore(paths).ReadAsync());
        Assert.Equal(paths.SettingsFile, Assert.Single(Directory.GetFiles(paths.Directory)));
        Assert.Contains("\"archiveAfterDays\": 0", File.ReadAllText(paths.SettingsFile));
    }

    [Fact]
    public async Task SettingsV2DefaultsAndMigratesLegacyV1WithoutLosingUserPreferences()
    {
        var store = new DesktopSettingsStore(paths);
        var fresh = await store.ReadAsync();
        Assert.Equal(2, fresh.SettingsVersion);
        Assert.Equal("desktop", fresh.DefaultWindowMode);
        Assert.True(fresh.CloseToTray);
        Assert.Equal(350, fresh.DrawerCollapseDelayMs);
        Assert.True(fresh.GlobalHotkeysEnabled);
        Assert.Equal(1140, fresh.WideWidth);
        Assert.Equal(740, fresh.WideHeight);

        // Legacy v0/v1 file (no settingsVersion or settingsVersion=1) with user preferences
        await File.WriteAllTextAsync(paths.SettingsFile, """
            {
              "theme": "light",
              "drawerWidth": 400,
              "wideWidth": 920,
              "wideHeight": 780,
              "pinned": true,
              "globalHotkey": "Ctrl+Alt+.",
              "startAtLogin": true,
              "autoTickOnItemDone": true,
              "archiveAfterDays": 7,
              "dueReminders": false,
              "defaultWindowMode": "drawer",
              "customExtra": "keep"
            }
            """);
        var migrated = await store.ReadAsync();
        Assert.Equal(2, migrated.SettingsVersion);
        Assert.Equal("desktop", migrated.DefaultWindowMode);
        Assert.True(migrated.CloseToTray);
        Assert.Equal(350, migrated.DrawerCollapseDelayMs);
        Assert.True(migrated.GlobalHotkeysEnabled);
        Assert.Equal("light", migrated.Theme);
        Assert.Equal(400, migrated.DrawerWidth);
        Assert.Equal(1140, migrated.WideWidth);
        Assert.Equal(740, migrated.WideHeight);
        Assert.True(migrated.Pinned);
        Assert.Equal("Ctrl+Alt+.", migrated.GlobalHotkey);
        Assert.True(migrated.StartAtLogin);
        Assert.True(migrated.AutoTickOnItemDone);
        Assert.Equal(7, migrated.ArchiveAfterDays);
        Assert.False(migrated.DueReminders);
        Assert.Equal("keep", migrated.Extra!["customExtra"].GetString());

        // Explicit v2 user preferences (drawer + direct exit + custom delay + hotkeys off) are preserved
        var v2 = migrated with
        {
            DefaultWindowMode = "drawer",
            CloseToTray = false,
            DrawerCollapseDelayMs = 600,
            GlobalHotkeysEnabled = false,
            WideWidth = 1000,
            WideHeight = 680
        };
        await store.SaveAsync(v2);
        var loaded = await store.ReadAsync();
        Assert.Equal(2, loaded.SettingsVersion);
        Assert.Equal("drawer", loaded.DefaultWindowMode);
        Assert.False(loaded.CloseToTray);
        Assert.Equal(600, loaded.DrawerCollapseDelayMs);
        Assert.False(loaded.GlobalHotkeysEnabled);
        Assert.Equal(1000, loaded.WideWidth);
        Assert.Equal(680, loaded.WideHeight);
    }

    [Theory]
    [InlineData(1140, 560)]
    [InlineData(860, 560)]
    [InlineData(200, 360)]
    [InlineData(0, 420)]
    [InlineData(-40, 420)]
    [InlineData(360, 360)]
    [InlineData(420, 420)]
    [InlineData(560, 560)]
    public async Task PollutedOrOutOfRangeDrawerWidthIsClampedSafelyOnRead(int rawWidth, int expectedWidth)
    {
        var store = new DesktopSettingsStore(paths);
        await File.WriteAllTextAsync(paths.SettingsFile, $$"""
            {
              "settingsVersion": 2,
              "defaultWindowMode": "desktop",
              "theme": "dark",
              "drawerWidth": {{rawWidth}}
            }
            """);

        var loaded = await store.ReadAsync();
        Assert.Equal(expectedWidth, loaded.DrawerWidth);
    }

    [Fact]
    public async Task FirstSaveAndLaterEditsKeepExtensionDataAndHistoricalCounters()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var seed = StoreJson.Parse("""
        {"future":[null,2],"refs":{"prefixes":{"web":"W"},"next":{"W":17},"policy":{"revision":9}},
         "lists":[{"id":"default","title":"Home","badge":"X"}],
         "todos":[{"id":"x","text":"one","project":"Web","future":true,"bot":{"name":"A","extra":"bot"},
           "botChat":{"botName":"A","sentAt":0,"extra":"chat"},"botItem":{"botName":"A","itemNumber":3,"extra":"item"}}]}
        """);
        var first = await repo.SaveAsync(await repo.ReadAsync(), seed);
        await repo.SaveAsync(first, first with { Todos = [first.Todos[0] with { Text = "two" }] });
        var persisted = await repo.ReadAsync();
        var updated = persisted.Todos.Single();
        Assert.Equal("W-17", updated.Ref);
        Assert.Equal(18, persisted.Refs.Next["W"]);
        Assert.Equal(9, persisted.Refs.Extra!["policy"].GetProperty("revision").GetInt32());
        Assert.Equal(2, persisted.Extra!["future"][1].GetInt32());
        Assert.Equal("X", persisted.Lists[0].Extra!["badge"].GetString());
        Assert.True(updated.Extra!["future"].GetBoolean());
        Assert.Equal("bot", updated.Bot!.Extra!["extra"].GetString());
        Assert.Equal("chat", updated.BotChat!.Extra!["extra"].GetString());
        Assert.Equal("item", updated.BotItem!.Extra!["extra"].GetString());
    }

    [Fact]
    public async Task NumberOldAndImportedItemsTogetherAfterAdvancingPastDeletedRefs()
    {
        File.WriteAllText(paths.StoreFile, """
            {"todos":[{"id":"late","text":"a","createdAt":10},{"id":"deleted","text":"b","ref":"TODO-7"}]}
            """);
        var repo = new FocusTodoStoreRepository(paths);
        var before = await repo.ReadAsync();
        var after = await repo.SaveAsync(before, before with { Todos = [before.Todos[0], new("early", "", 1)] });
        Assert.Equal(["TODO-9", "TODO-8"], after.Todos.Select(t => t.Ref));
    }

    [Fact]
    public async Task FutureSettingsVersionPreservesVersionUnknownFieldsModeAndThemeOnReadAndSave()
    {
        var store = new DesktopSettingsStore(paths);
        await File.WriteAllTextAsync(paths.SettingsFile, """
            {
              "settingsVersion": 3,
              "defaultWindowMode": "floating",
              "theme": "solarized",
              "pinned": false,
              "futureOption": { "enabled": true, "level": 7 }
            }
            """);
        var loaded = await store.ReadAsync();
        Assert.Equal(3, loaded.SettingsVersion);
        Assert.Equal("floating", loaded.DefaultWindowMode);
        Assert.Equal("solarized", loaded.Theme);
        Assert.Equal(7, loaded.Extra!["futureOption"].GetProperty("level").GetInt32());

        await store.SaveAsync(loaded with { Pinned = true });
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(paths.SettingsFile));
        Assert.Equal(3, doc.RootElement.GetProperty("settingsVersion").GetInt32());
        Assert.Equal("floating", doc.RootElement.GetProperty("defaultWindowMode").GetString());
        Assert.Equal("solarized", doc.RootElement.GetProperty("theme").GetString());
        Assert.True(doc.RootElement.GetProperty("pinned").GetBoolean());
        Assert.Equal(7, doc.RootElement.GetProperty("futureOption").GetProperty("level").GetInt32());
    }

    [Fact]
    public async Task CompleteSliceSettingsDefaultToTruePersistCleanlyAndNeverPolluteStore()
    {
        var store = new DesktopSettingsStore(paths);
        var fresh = await store.ReadAsync();
        Assert.True(fresh.CompleteSliceAnimationEnabled);
        Assert.True(fresh.CompleteSliceSoundEnabled);

        // Legacy v2 config missing the new slice fields falls back smoothly to true and preserves unknown fields.
        await File.WriteAllTextAsync(paths.SettingsFile, """
            {
              "settingsVersion": 2,
              "defaultWindowMode": "desktop",
              "theme": "dark",
              "unknownFutureToggle": "keep-me"
            }
            """);
        var legacy = await store.ReadAsync();
        Assert.True(legacy.CompleteSliceAnimationEnabled);
        Assert.True(legacy.CompleteSliceSoundEnabled);
        Assert.Equal("keep-me", legacy.Extra!["unknownFutureToggle"].GetString());

        // Independent toggle persistence into desktop-settings.json only (never creates/touches store.json).
        var updated = legacy with
        {
            CompleteSliceAnimationEnabled = false,
            CompleteSliceSoundEnabled = true
        };
        await store.SaveAsync(updated);
        var reloaded = await store.ReadAsync();
        Assert.False(reloaded.CompleteSliceAnimationEnabled);
        Assert.True(reloaded.CompleteSliceSoundEnabled);
        Assert.Equal("keep-me", reloaded.Extra!["unknownFutureToggle"].GetString());
        Assert.False(File.Exists(paths.StoreFile));

        var bothOff = reloaded with { CompleteSliceSoundEnabled = false };
        await store.SaveAsync(bothOff);
        var reloadedOff = await store.ReadAsync();
        Assert.False(reloadedOff.CompleteSliceAnimationEnabled);
        Assert.False(reloadedOff.CompleteSliceSoundEnabled);
    }

    [Fact]
    public async Task GroupByCategoryDefaultsToTruePersistsInDesktopSettingsAndHandlesLegacyConfig()
    {
        var store = new DesktopSettingsStore(paths);
        var fresh = await store.ReadAsync();
        Assert.True(fresh.GroupByCategory);

        // Legacy v2 config missing groupByCategory falls back to true and preserves unknown fields.
        await File.WriteAllTextAsync(paths.SettingsFile, """
            {
              "settingsVersion": 2,
              "defaultWindowMode": "desktop",
              "theme": "dark",
              "customLegacyFlag": 42
            }
            """);
        var legacy = await store.ReadAsync();
        Assert.True(legacy.GroupByCategory);
        Assert.Equal(42, legacy.Extra!["customLegacyFlag"].GetInt32());

        // Persisting false writes only to desktop-settings.json and never creates store.json.
        await store.SaveAsync(legacy with { GroupByCategory = false });
        var reloadedFalse = await store.ReadAsync();
        Assert.False(reloadedFalse.GroupByCategory);
        Assert.Equal(42, reloadedFalse.Extra!["customLegacyFlag"].GetInt32());
        Assert.False(File.Exists(paths.StoreFile));
        Assert.Contains("\"groupByCategory\": false", await File.ReadAllTextAsync(paths.SettingsFile));

        // Persisting back to true round-trips cleanly.
        await store.SaveAsync(reloadedFalse with { GroupByCategory = true });
        var reloadedTrue = await store.ReadAsync();
        Assert.True(reloadedTrue.GroupByCategory);
    }
}
