using FocusTodo.Core;

namespace FocusTodo.Orca;

public sealed record PickerEntry(string Label, string Title, string? Summary, BotItemLink? Item, Chat? Chat)
{
    public static PickerEntry ForItem(BotItemLink item) => new(
        $"{item.BotName} #{item.ItemNumber} · {item.Status}", item.Title ?? "未命名事项", item.Summary, item, null);
    public static PickerEntry ForChat(Chat chat) => new(
        chat.Bot.Name, chat.Title ?? chat.Id, chat.Asked, null, chat);

    public bool Matches(string query, bool includeClosed)
    {
        if (!includeClosed && Item?.Status is "done" or "canceled") return false;
        var text = $"{Label} {Title} {Summary} {Chat?.Id}";
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }
}
