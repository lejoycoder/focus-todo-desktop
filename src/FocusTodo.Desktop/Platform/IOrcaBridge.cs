using FocusTodo.Core;

namespace FocusTodo.Desktop.Platform;

public interface IOrcaBridge
{
    Task<IReadOnlyList<BotRef>> BotsAsync();
    Task<BotItemLink?> ItemAsync(BotItemLink item);
    Task<string> OpenAsync(Todo item, bool chat);
    Task<string> SendAsync(Todo item, string bot, string message, bool continueChat);
}

public sealed class OfflineBridge : IOrcaBridge
{
    public Task<IReadOnlyList<BotRef>> BotsAsync() => Task.FromResult<IReadOnlyList<BotRef>>([]);
    public Task<BotItemLink?> ItemAsync(BotItemLink item) => Task.FromResult<BotItemLink?>(null);
    public Task<string> OpenAsync(Todo item, bool chat) => Task.FromResult("Orca 跳转尚未接入");
    public Task<string> SendAsync(Todo item, string bot, string message, bool continueChat) =>
        Task.FromResult("Orca 尚未接入，消息未发送");
}
