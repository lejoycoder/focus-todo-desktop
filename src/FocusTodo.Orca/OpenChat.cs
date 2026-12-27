using FocusTodo.Core;

namespace FocusTodo.Orca;

public sealed partial class OrcaBridge
{
    public async Task<string> OpenAsync(Todo todo, bool chat)
    {
        if (chat && todo.BotChat != null) return await OpenChatAsync(todo.BotChat);
        if (todo.BotItem is not { } item) return "未绑定事项";
        var id = item.ChatId;
        if (id == null)
        {
            try
            {
                var found = await Catalog.ShowAsync(item);
                if (found?.ChatId != null)
                {
                    id = found.ChatId;
                    await EditAsync(todo.Id, live => live.BotItem is { ChatId: null } current && OrcaCatalog.Matches(current, found)
                        ? live with { BotItem = current with { ChatId = id, SyncedAt = Now } } : live);
                }
            }
            catch (OrcaException e) { System.Diagnostics.Trace.WriteLine(e); }
        }
        return await OpenChatAsync(new(item.BotName, Now) { ChatId = id });
    }

    private async Task<string> OpenChatAsync(BotChatLink chat)
    {
        if (chat.Server != null) return $"请在服务器 {chat.Server} 上打开 {chat.BotName} 的对话";
        if (chat.ChatId != null)
            await cli.CallAsync("bot", "chats", "open", chat.ChatId, "--bot", chat.BotName, "--focus");
        else
            await cli.CallAsync("open", "--new-window", "--bot", chat.BotName);
        if (focus != null) await focus();
        return chat.ChatId == null ? "未定位到对话，已打开 Bot 新窗口" : "已打开 Orca 对话";
    }
}
