using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FocusTodo.Core;
using FocusTodo.Orca;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    internal void Send(Todo item)
    {
        var target = item.BotChat is { } chat ? new BotRef(chat.BotName, chat.BotId, chat.Server)
            : item.Bot ?? (item.BotItem is { } link ? new BotRef(link.BotName, link.BotId) : null);
        var bots = new ComboBox { PlaceholderText = "选择 Bot", HorizontalAlignment = HorizontalAlignment.Stretch };
        var resume = new CheckBox { Name = "ContinueChat", Content = "续发到已绑定聊天", IsEnabled = false };
        var open = new CheckBox { Content = "发送后打开对话", IsChecked = true };
        var note = new TextBox { Name = "SendNote", Watermark = "补充说明（可选）" };
        var hint = Label("", "Muted", 12);
        void Update()
        {
            var bot = (bots.SelectedItem as AvailableBot)?.Bot;
            bool can = bot != null && OrcaBridge.CanResume(item, bot);
            resume.Content = can && item.BotChat?.Title is string title ? $"续发到「{title[..Math.Min(15, title.Length)]}」" : "续发到已绑定聊天";
            resume.IsEnabled = can;
            resume.IsChecked = can;
            open.IsEnabled = bot?.Server == null;
            hint.Text = bot?.Server != null ? $"远程 · {bot.Server}，仅可新建对话" :
                can ? "取消续发可另开新对话" : "将在所选 Bot 中新建对话";
        }
        bots.SelectionChanged += (_, _) => Update();
        void Populate(AvailableBot[] choices)
        {
            // Replacing ItemsSource fires SelectionChanged even for the same target.
            bool declined = resume.IsEnabled && resume.IsChecked == false;
            bots.ItemsSource = choices;
            bots.SelectedIndex = Array.FindIndex(choices, b => b.Bot.Server == target?.Server &&
                (target?.Id != null ? b.Bot.Id == target.Id : b.Bot.Name == target?.Name));
            Update();
            if (declined) resume.IsChecked = false;
        }
        if (target != null) Populate([new(target, null, false)]);
        var title = Label(SendPayload.Build(item.Text, "", false).Title, "Ink", 15);
        title.TextWrapping = TextWrapping.Wrap;
        title.MaxLines = 3;
        var form = new StackPanel
        {
            Spacing = 9,
            Children =
        {
            title, Label("接收 Bot", "Muted", 12), bots, resume, hint, note, open
        }
        };
        ShowDialog("发送到 Orca", form, "确认发送", async () =>
        {
            if (!bots.IsEnabled) throw new ArgumentException("尚未载入 Bot 列表");
            if (bots.SelectedItem is not AvailableBot bot) throw new ArgumentException("请选择 Bot");
            Notify(await Bridge.SendAsync(item, bot.Bot, note.Text ?? "", resume.IsChecked == true, open.IsChecked == true));
            await vm.RefreshAsync();
        }, note);
        sendDialog = true;
        if (vm.Bridge == null) return;
        var version = dialogVersion;
        bots.IsEnabled = false;
        hint.Text = "正在读取 Bot 列表…";
        _ = Run(async () =>
        {
            AvailableBot[] choices;
            try { choices = await Bridge.Catalog.BotsAsync(); }
            catch { hint.Text = "读取失败，请重新打开发送面板"; throw; }
            if (version != dialogVersion) return;
            Populate(choices);
            bots.IsEnabled = true;
        });
    }

    private async Task BindAsync(Todo todo, bool chat, PickerEntry? choice)
    {
        if (chat) await Bridge.BindChatAsync(todo.Id, choice?.Chat);
        else await Bridge.BindItemAsync(todo.Id, choice?.Item, vm.Settings.AutoTickOnItemDone);
        await vm.RefreshAsync();
        if (chat && choice != null) await vm.SyncAsync();
    }

    private async Task PickAsync(Todo todo, bool chat)
    {
        ShowPicker(todo, chat, []);
        var version = dialogVersion;
        var choices = chat ? (await Bridge.Catalog.ChatsAsync()).Select(PickerEntry.ForChat) :
            (await Bridge.Catalog.ItemsAsync(vm.Store.Todos)).Select(PickerEntry.ForItem);
        if (version == dialogVersion) populatePicker?.Invoke(choices.ToArray());
    }

    private Action<PickerEntry[]>? populatePicker;

    internal void ShowPicker(Todo todo, bool chat, PickerEntry[] choices)
    {
        var search = new TextBox { Watermark = "输入关键词…" };
        var closed = new CheckBox { Content = "显示已完成和已取消的事项", IsVisible = !chat };
        var results = new ListBox { MaxHeight = 330, MinHeight = 90 };
        var status = Label("正在读取…", "Muted", 12);
        var panel = new StackPanel { Spacing = 8, Children = { Label(chat ? "搜索 Bot、对话标题或内容" : "搜索 Bot、#编号、标题或摘要", "Muted", 12), search, closed, status, results } };
        void Filter()
        {
            results.Items.Clear();
            foreach (var entry in choices.Where(c => c.Matches(search.Text ?? "", closed.IsChecked == true)))
            {
                var row = new StackPanel { Spacing = 3 };
                row.Children.Add(Label(entry.Label, entry.Item?.Status == "needs_you" ? "Amber" : "Lilac", 12));
                row.Children.Add(Label(entry.Title));
                if (!string.IsNullOrEmpty(entry.Summary)) row.Children.Add(Label(entry.Summary.ReplaceLineEndings(" "), "Muted", 12));
                foreach (var text in row.Children.OfType<TextBlock>()) text.TextTrimming = TextTrimming.CharacterEllipsis;
                results.Items.Add(new ListBoxItem { Content = row, Tag = entry });
            }
            status.Text = results.Items.Count == 0 ? "暂无匹配结果" : $"本机 · {results.Items.Count} 条结果";
        }
        populatePicker = rows => { choices = rows; Filter(); };
        search.TextChanged += (_, _) => Filter();
        closed.IsCheckedChanged += (_, _) => Filter();
        if (choices.Length > 0) Filter();
        ShowDialog(chat ? "绑定 Bot 对话" : "绑定 Bot 事项", panel, "确认绑定", () =>
        {
            if (results.SelectedItem is not ListBoxItem { Tag: PickerEntry entry }) throw new ArgumentException("请选择一条结果");
            return BindAsync(todo, chat, entry);
        }, search);
    }
}
