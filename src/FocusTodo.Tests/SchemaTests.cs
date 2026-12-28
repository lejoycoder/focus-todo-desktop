using System.Reflection;
using System.Text;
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

    [Fact]
    public void StoreJsonDoesNotExposeMutableSerializerOptionsPublicly()
    {
        const BindingFlags publicStatic = BindingFlags.Public | BindingFlags.Static;
        Assert.Null(typeof(StoreJson).GetField("Options", publicStatic));
        Assert.Null(typeof(StoreJson).GetField("CompactOptions", publicStatic));
        Assert.Null(typeof(StoreJson).GetProperty("Options", publicStatic));
        Assert.Null(typeof(StoreJson).GetProperty("CompactOptions", publicStatic));
    }

    [Fact]
    public void JsonSerializationEmitsRawSupplementaryUtf8AndPreservesRfc8259Escaping()
    {
        const string cjkExtB = "\U00020000"; // 𠀀 -> UTF-8 F0 A0 80 80
        const string emoji = "\U0001F680";   // 🚀 -> UTF-8 F0 9F 9A 80
        const string literalEscape = @"\uD840\uDC00";
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        // 1. Pure supplementary CJK and Emoji in both indented and compact modes
        foreach (var indented in new[] { true, false })
        {
            var json = StoreJson.SerializeJson(new { text = $"{cjkExtB}字 {emoji}" }, indented);
            Assert.Contains(cjkExtB, json);
            Assert.Contains(emoji, json);
            Assert.DoesNotContain(@"\uD840", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"\uDC00", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"\uD83D", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"\uDE80", json, StringComparison.OrdinalIgnoreCase);

            var bytes = strictUtf8.GetBytes(json);
            Assert.True(bytes.AsSpan().IndexOf(new byte[] { 0xF0, 0xA0, 0x80, 0x80 }) >= 0);
            Assert.True(bytes.AsSpan().IndexOf(new byte[] { 0xF0, 0x9F, 0x9A, 0x80 }) >= 0);
            Assert.Equal($"{cjkExtB}字 {emoji}", (string)JsonNode.Parse(json)!["text"]!);
        }

        // 2. Mixed quotes, backslashes, all control chars (< 0x20), and supplementary scalars
        var allControls = new string(Enumerable.Range(0, 0x20).Select(c => (char)c).ToArray());
        var mixed = $"\"{cjkExtB}\\{allControls}{emoji}\"";
        var mixedJson = StoreJson.SerializeJson(new { mixed }, indented: false);
        Assert.Contains(cjkExtB, mixedJson);
        Assert.Contains(emoji, mixedJson);
        Assert.DoesNotContain(@"\uD840", mixedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"\uD83D", mixedJson, StringComparison.OrdinalIgnoreCase);
        Assert.All(strictUtf8.GetBytes(mixedJson), b => Assert.True(b >= 0x20, $"Raw control byte 0x{b:X2} found in JSON."));
        Assert.Equal(mixed, (string)JsonNode.Parse(mixedJson)!["mixed"]!);

        // 3. Literal "\uD840\uDC00" stays escaped as literal text and never turns into 𠀀
        var literalJson = StoreJson.SerializeJson(new { raw = literalEscape }, indented: false);
        Assert.Contains(@"\\uD840\\uDC00", literalJson);
        Assert.DoesNotContain(cjkExtB, literalJson);
        Assert.Equal(literalEscape, (string)JsonNode.Parse(literalJson)!["raw"]!);

        // 4. Isolated/lone surrogates produce valid RFC 8259 JSON without breaking adjacent valid supplementary chars
        foreach (var (bad, expected) in new[]
        {
            ("\uD800", "\uFFFD"),
            ("\uDC00", "\uFFFD"),
            ($"a\uD800{cjkExtB}b", $"a\uFFFD{cjkExtB}b"),
            ($"{cjkExtB}\uDC00", $"{cjkExtB}\uFFFD"),
            ("\uDC00\uD800", "\uFFFD\uFFFD")
        })
        {
            var badJson = StoreJson.SerializeJson(new { bad }, indented: false);
            var badBytes = strictUtf8.GetBytes(badJson);
            var decoded = strictUtf8.GetString(badBytes);
            var parsed = (string)JsonNode.Parse(decoded)!["bad"]!;
            Assert.Equal(expected, parsed);
            if (bad.Contains(cjkExtB, StringComparison.Ordinal))
            {
                Assert.Contains(cjkExtB, badJson);
                Assert.True(badBytes.AsSpan().IndexOf(new byte[] { 0xF0, 0xA0, 0x80, 0x80 }) >= 0);
            }
            Assert.DoesNotContain(@"\uD840", badJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"\uD800", badJson, StringComparison.OrdinalIgnoreCase);
        }

        // 5. Property names and JS line separators U+2028/U+2029 remain safe while supplementary keys stay raw UTF-8
        var mapJson = StoreJson.SerializeJson(
            new Dictionary<string, string> { [cjkExtB] = $"{emoji}\u2028\u2029" },
            indented: false);
        Assert.Contains($"\"{cjkExtB}\":\"{emoji}\\u2028\\u2029\"", mapJson);

        // 6. StoreJson.Serialize / StoreJson.Parse round-trip
        var store = new FocusTodoStore
        {
            Todos = [new("id-ext", $"{cjkExtB}字 {emoji} {literalEscape}", 10) { Ref = "TODO-1" }]
        };
        var serializedStore = StoreJson.Serialize(store);
        Assert.Contains(cjkExtB, serializedStore);
        Assert.Contains(emoji, serializedStore);
        Assert.Contains(@"\\uD840\\uDC00", serializedStore);
        var roundTripped = StoreJson.Parse(serializedStore);
        Assert.Equal($"{cjkExtB}字 {emoji} {literalEscape}", roundTripped.Todos.Single().Text);
    }
}
