using System.Text.Json.Nodes;

namespace FocusTodo.Tests;

public class TransferTests
{
    private static readonly DateOnly Today = new(2026, 12, 31);

    [Theory]
    [InlineData("focus-todo")]
    [InlineData("simple-todo")]
    public void BackupIncludesArchivesAndImportOnlyAddsMissingIds(string format)
    {
        var source = StoreJson.Parse("""
        {"lists":[{"id":"x","title":"Inbox","project":"ABC","extra":42}],
         "todos":[{"id":"1","text":"obsolete"},{"id":"2","text":"old","archivedAt":42,"ref":"AB-4","list":"x",
                   "botItem":{"botName":"B","itemNumber":2,"extension":true}}]}
        """);
        var json = TodoTransfer.ExportJson(source, 123);
        Assert.EndsWith("\n", json);
        var root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(5, root.Count);
        Assert.Equal("focus-todo", (string?)root["format"]);
        Assert.Equal(1, (int)root["version"]!);
        Assert.Equal(123, (long)root["exportedAt"]!);
        Assert.False(root.ContainsKey("refs"));
        root["format"] = format;
        root["todos"]!.AsArray().Add(JsonNode.Parse("""{"id":"3","text":"orphan","list":"missing"}"""));
        var target = new FocusTodoStore
        {
            Lists = [new("default", "Home"), new("here", "Here")],
            Todos = [new("1", "mine")]
        };
        var result = TodoTransfer.Import(root.ToJsonString(), target, "here", 0, Today);
        result = TodoTransfer.Import(root.ToJsonString(), result, "here", 0, Today);
        Assert.Equal(["Home", "Here", "Inbox"], result.Lists.Select(l => l.Title));
        Assert.Equal(42, result.Lists[2].Extra!["extra"].GetInt32());
        Assert.Equal(["mine", "old", "orphan"], result.Todos.Select(t => t.Text));
        Assert.Equal(42, result.Todos[1].ArchivedAt);
        Assert.Equal("AB-4", result.Todos[1].Ref);
        Assert.True(result.Todos[1].BotItem!.Extra!["extension"].GetBoolean());
        Assert.Equal("here", result.Todos[2].List);
    }

    [Fact]
    public void SingleListMarkdownKeepsNotesAndMarkersWithoutArchivedCards()
    {
        var store = new FocusTodoStore
        {
            Todos = [
            new("1","finished") { Done = true }, new("2","archived") { ArchivedAt = 5 },
            new("3","other") { List = "other" },
            new("4","## Fix #208\nnotes\n\n- [ ] nested") { Project = "My App", Priority = "high",
                Tags = ["bug"], Due = "2027-01-01" }
        ]
        };
        var source = TodoTransfer.ExportMarkdown(store, "default");
        Assert.Equal("# Focus Todo\n\n- [ ] Fix #208 !high @My-App #bug due:2027-01-01\n  notes\n\n  - [ ] nested\n\n## Done\n\n- [x] finished\n", source);
        var result = TodoTransfer.Import(source, new(), "default", 2000, Today);
        Assert.Equal(2, result.Todos.Count);
        var open = result.Todos[0];
        Assert.Equal("Fix #208\nnotes\n\n- [ ] nested", open.Text);
        Assert.Equal("My-App", open.Project);
        Assert.Equal("high", open.Priority);
        Assert.Equal(["bug"], open.Tags!);
        Assert.Equal("2027-01-01", open.Due);
        Assert.Equal(2000, result.Todos[1].DoneAt);
        Assert.Equal(2001, result.Todos[1].CreatedAt);
        Assert.NotEqual(open.Id, result.Todos[1].Id);
        var plain = TodoTransfer.Import("# Title\r\none due:today\r\ntwo due:tomorrow", new(), "default", 0, Today);
        Assert.Equal(["2026-12-31", "2027-01-01"], plain.Todos.Select(t => t.Due));
    }
}
