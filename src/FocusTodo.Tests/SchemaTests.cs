using System.Text.Json.Nodes;

namespace FocusTodo.Tests;

public class SchemaTests
{
    [Fact]
    public void DirtyV1IsCleanedWithoutLosingExtensions()
    {
        var store = StoreJson.Parse("""
        {
          "schemaVersion":1,"future":{"nested":[null,2]},
          "lists":[{"id":"x","title":"   A    B  ","project":" ","extra":"ok"},
                   {"id":"x"},{"id":"default","title":" "},{"id":"long","title":"01234567890123456789012345678901234567890"}],
          "todos":[null,{"text":"gone"},{"id":1,"text":"gone"},{"id":"a","text":0},
            {"id":"t","text":"[@Joe](agent:joe)","done":1,"list":"gone","priority":"none","ref":"A-01",
             "tags":["##Blue","blue","a ,  b",3],"due":"bad","color":"red","extra":1,
             "bot":{"name":" Sam ","extra":2},"botChat":{"botName":"Sam","sentAt":0,"autoBindSuppressed":false,"extra":3},
             "botItem":{"botName":"Sam","itemNumber":1,"autoTicked":false,"extra":4,"status":"stale"}},
            {"id":"b","text":"","list":"default","bot":{"name":2},"botChat":{},"botItem":{"botName":"A","itemNumber":0}}],
          "refs":{"prefixes":{"a":"ab"},"next":{"X":0},"extra":5}
        }
        """);
        Assert.Equal(["A B", "Focus Todo", "0123456789012345678901234567890123456789"],
            store.Lists.Select(l => l.Title));
        Assert.Equal("", store.Lists[0].Project);
        Assert.Equal(2, store.Todos.Count);
        var todo = store.Todos[0];
        Assert.Equal("@Joe", todo.Text);
        Assert.False(todo.Done);
        Assert.Equal(["Blue", "a-b"], todo.Tags!);
        Assert.Equal("Sam", todo.Bot!.Name);
        var root = JsonNode.Parse(StoreJson.Serialize(store))!;
        Assert.Equal(2, (int)root["future"]!["nested"]![1]!);
        Assert.Equal("ok", (string?)root["lists"]![0]!["extra"]);
        var t = root["todos"]![0]!.AsObject();
        foreach (var key in new[] { "list", "priority", "due", "color", "ref" }) Assert.False(t.ContainsKey(key));
        Assert.Equal(1, (int)t["extra"]!);
        Assert.Equal(2, (int)t["bot"]!["extra"]!);
        Assert.Equal(3, (int)t["botChat"]!["extra"]!);
        Assert.Equal(4, (int)t["botItem"]!["extra"]!);
        Assert.False(t["botChat"]!.AsObject().ContainsKey("autoBindSuppressed"));
        Assert.False(t["botItem"]!.AsObject().ContainsKey("autoTicked"));
        Assert.Null(t["botItem"]!["status"]);
        Assert.Equal(5, (int)root["refs"]!["extra"]!);
        Assert.Empty(store.Refs.Prefixes);
        Assert.Empty(store.Refs.Next);
        Assert.Equal(4, root["todos"]![1]!.AsObject().Count);
        Assert.Equal("default", StoreJson.Parse("{}").Lists.First().Id);
    }

    [Fact]
    public void ReopeningClearsOnlyCompletionAndAutoTick()
    {
        var t = new Todo("a", "a") { BotItem = new("Joe", 4) { AutoTicked = true, Status = "done" } };
        var done = t.WithDone(true, 42);
        Assert.True(done.Done);
        Assert.Equal(42, done.DoneAt);
        Assert.True(done.BotItem!.AutoTicked);
        var open = done.WithDone(false, 43);
        Assert.False(open.Done);
        Assert.Null(open.DoneAt);
        Assert.False(open.BotItem!.AutoTicked);
        Assert.Equal("done", open.BotItem.Status);
    }

    [Fact]
    public void NumbersFollowAgeAndSurviveProjectChangesAndDeletion()
    {
        var store = new FocusTodoStore
        {
            Todos = [
                new("newer", "", 9) { Ref = "ST-7", Project = "simpleTodo" },
                new("older", "", 1) { Ref = "ST-7" },
                new("tie", "", 9) { Project = "SIMPLETODO" },
                new("conflict", "", 10) { Project = "Simple Task" },
                new("unicode", "", 11) { Project = "中文" },
                new("accent", "", 12) { Project = "École" },
                new("bad", "", 13) { Ref = "TODO-1000000000" },
                new("single", "", 14) { Project = "a" },
                new("ok", "", 15) { Ref = "7-999999999" }
            ]
        };
        var given = StoreJson.Normalize(store);
        Assert.Equal(["ST-8", "ST-7", "ST-9", "SIM-1", "PRJ-1", "EC-1", "TODO-1", "A2-1", "7-999999999"],
            given.Todos.Select(t => t.Ref));
        Assert.Equal(1000000000, given.Refs.Next["7"]);
        Assert.Equal("ST", given.Refs.Prefixes["simpletodo"]);
        var after = StoreJson.Normalize(given with
        {
            Todos = [
            given.Todos[0] with { Project = "other" }, new("another", "") { Project = "SimpleTodo" }, new("x","")
        ]
        });
        Assert.Equal(["ST-8", "ST-10", "TODO-2"], after.Todos.Select(t => t.Ref));
    }

    [Fact]
    public void NeverPersistAnInvalidTenDigitRefWhenSeriesRunsOut()
    {
        var given = StoreJson.Normalize(new FocusTodoStore
        {
            Todos = [
            new("last","old") { Ref = "TODO-999999999" }, new("next","new")
        ]
        });
        Assert.Null(given.Todos[1].Ref);
        Assert.Equal(1000000001, given.Refs.Next["TODO"]);
    }

    [Fact]
    public void IntegralJsonNumbersUseTheSameValuesAsNode()
    {
        var store = StoreJson.Parse("""
            {"refs":{"next":{"TODO":4.0}},"todos":[{"id":"a","text":"T","createdAt":1e3,
             "botChat":{"botName":"X","sentAt":5.0},"botItem":{"botName":"X","itemNumber":1.0}}]}
            """);
        var todo = store.Todos.Single();
        Assert.Equal(1000, todo.CreatedAt);
        Assert.Equal(5, todo.BotChat!.SentAt);
        Assert.Equal(1, todo.BotItem!.ItemNumber);
        Assert.Equal(4, store.Refs.Next["TODO"]);
    }
}
