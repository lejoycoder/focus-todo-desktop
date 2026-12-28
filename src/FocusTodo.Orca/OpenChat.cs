using FocusTodo.Core;

namespace FocusTodo.Orca;

public sealed partial class OrcaBridge
{
    public async Task<string> OpenAsync(Todo todo, bool chat)
    {
        if (chat && todo.BotChat != null) return await OpenChatAsync(todo.BotChat);
        if (todo.BotItem is { } item)
        {
            var id = string.IsNullOrWhiteSpace(item.ChatId) ? null : item.ChatId.Trim();
            if (id == null)
            {
                try
                {
                    var found = await Catalog.ShowAsync(item);
                    if (!string.IsNullOrWhiteSpace(found?.ChatId))
                    {
                        id = found.ChatId.Trim();
                        await EditAsync(todo.Id, live => live.BotItem is { } current &&
                            string.IsNullOrWhiteSpace(current.ChatId) && OrcaCatalog.Matches(current, found)
                            ? live with { BotItem = current with { ChatId = id, SyncedAt = Now } } : live);
                    }
                }
                catch (OrcaException e) { System.Diagnostics.Trace.WriteLine(e); }
            }
            return await OpenChatAsync(new(item.BotName, Now) { BotId = item.BotId, ChatId = id });
        }
        if (chat && todo.Bot is { } bot && !string.IsNullOrWhiteSpace(bot.Name))
            return await OpenBotAsync(bot);
        return "未绑定事项";
    }

    private async Task<string?> ResolveBotChatIdAsync(BotRef bot)
    {
        var chats = await Catalog.ReadChatsAsync(bot);
        return chats
            .OrderByDescending(c => c.Home)
            .ThenByDescending(c => c.Activity ?? long.MinValue)
            .FirstOrDefault()?.Id;
    }

    private async Task<string> OpenBotAsync(BotRef bot)
    {
        if (bot.Server != null) return $"请在服务器 {bot.Server} 上打开 {bot.Name}";
        var id = await ResolveBotChatIdAsync(bot);
        if (id == null) return $"未找到 {bot.Name} 可打开的对话";
        await cli.CallAsync(_ => 0, "bot", "chats", "open", id, "--bot", bot.Name, "--focus");
        if (focus != null) await focus();
        return $"已打开 {bot.Name} 对话";
    }

    private async Task<string> OpenChatAsync(BotChatLink chat)
    {
        if (chat.Server != null) return $"请在服务器 {chat.Server} 上打开 {chat.BotName} 的对话";
        var id = string.IsNullOrWhiteSpace(chat.ChatId) ? null : chat.ChatId.Trim();
        var fallback = id == null;
        if (fallback)
            id = await ResolveBotChatIdAsync(new(chat.BotName, chat.BotId));
        if (id == null) return $"未找到 {chat.BotName} 可打开的对话";
        await cli.CallAsync(_ => 0, "bot", "chats", "open", id, "--bot", chat.BotName, "--focus");
        if (focus != null) await focus();
        return fallback ? $"未定位到原对话，已切换到 {chat.BotName} 对话" : "已打开 Orca 对话";
    }
}
