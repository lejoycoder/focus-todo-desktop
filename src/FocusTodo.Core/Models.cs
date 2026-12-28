using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusTodo.Core;

public abstract record Extensible
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record FocusTodoStore : Extensible
{
    public int SchemaVersion { get; init; } = 1;
    public List<TodoList> Lists { get; init; } = [new("default", "Focus Todo")];
    public List<Todo> Todos { get; init; } = [];
    public RefState Refs { get; init; } = new();
}

public sealed record RefState : Extensible
{
    public Dictionary<string, string> Prefixes { get; init; } = [];
    public Dictionary<string, long> Next { get; init; } = [];
}

public sealed record TodoList(string Id, string Title, string? Project = null) : Extensible;

public sealed record Todo(string Id, string Text, long CreatedAt = 0) : Extensible
{
    public Todo WithDone(bool done, long now) => this with
    {
        Done = done,
        DoneAt = done ? now : null,
        BotItem = !done && BotItem?.AutoTicked == true ? BotItem with { AutoTicked = false } : BotItem
    };

    public string? Ref { get; init; }
    public bool Done { get; init; }
    public string? Project { get; init; }
    public BotRef? Bot { get; init; }
    public BotChatLink? BotChat { get; init; }
    public string? Priority { get; init; }
    public string[]? Tags { get; init; }
    public string? Due { get; init; }
    public long? DoneAt { get; init; }
    public long? ArchivedAt { get; init; }
    public string? List { get; init; }
    public BotItemLink? BotItem { get; init; }
    public string? Color { get; init; }
}

public sealed record BotRef(string Name, string? Id = null, string? Server = null) : Extensible;

public sealed record BotChatLink(string BotName, long SentAt) : Extensible
{
    public string? BotId { get; init; }
    public string? ChatId { get; init; }
    public string? Title { get; init; }
    public string? Server { get; init; }
    public string? MessageId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoBindSuppressed { get; init; }
}

public sealed record BotItemLink(string BotName, long ItemNumber) : Extensible
{
    public string? Uid { get; init; }
    public string? BotId { get; init; }
    public string? ChatId { get; init; }
    public string? Status { get; init; }
    public string? Title { get; init; }
    public string? Summary { get; init; }
    public string? Detail { get; init; }
    public long? UpdatedAt { get; init; }
    public long? SyncedAt { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoTicked { get; init; }
}
