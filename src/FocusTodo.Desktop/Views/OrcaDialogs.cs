using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FocusTodo.Core;
using FocusTodo.Orca;
using Lucide.Avalonia;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private sealed record BotChoice(AvailableBot Entry)
    {
        public override string ToString()
        {
            var suffix = Entry.Bot.Server == null ? " · 本机" : $" · {Entry.Bot.Server}";
            var paused = Entry.Paused ? "（暂停）" : "";
            return $"{Entry.Bot.Name}{suffix}{paused}";
        }
    }

    internal void Send(Todo item)
    {
        var target = item.BotChat is { } chat ? new BotRef(chat.BotName, chat.BotId, chat.Server)
            : item.Bot ?? (item.BotItem is { } link ? new BotRef(link.BotName, link.BotId) : null);

        // Todo Summary Preview Card (matching prototype 10-scheme-a-send-dialog-dark.png)
        var previewHeaderLeft = Row(6);
        previewHeaderLeft.Children.Add(Icons.Create(LucideIconKind.ListTodo, 14, Paint("InkMuted")));
        previewHeaderLeft.Children.Add(Label("待办内容", "InkMuted", 12));

        Control previewHeader = previewHeaderLeft;
        if (item.BotItem?.Status == "needs_you")
        {
            var pill = new Border
            {
                Background = Paint("AmberBg"),
                BorderBrush = Paint("AmberBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 2),
                Child = Label("Needs you", "AmberInk", 11.5)
            };
            ((TextBlock)pill.Child!).FontWeight = FontWeight.SemiBold;
            previewHeader = Between(previewHeaderLeft, pill);
        }

        var previewTitle = Label(SendPayload.Build(item.Text, "", false).Title, "InkPrimary", 14.5);
        previewTitle.FontWeight = FontWeight.SemiBold;
        previewTitle.TextWrapping = TextWrapping.Wrap;
        previewTitle.MaxLines = 3;

        var previewCard = new Border
        {
            Background = Paint("BgInput"),
            BorderBrush = Paint("BorderLine"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12),
            Child = new StackPanel { Spacing = 6, Children = { previewHeader, previewTitle } }
        };

        var bots = new ComboBox { PlaceholderText = "选择接收 Bot", HorizontalAlignment = HorizontalAlignment.Stretch };
        var resume = new CheckBox { Name = "ContinueChat", Content = "续发到已绑定对话", IsEnabled = false };
        var hint = Label("", "InkMuted", 12);
        hint.Margin = new Thickness(26, 2, 0, 0);
        var open = new CheckBox { Content = "发送后打开对话", IsChecked = true };
        var note = new TextBox
        {
            Name = "SendNote",
            Watermark = "添加背景、要求或下一步安排…",
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 82,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(10, 9)
        };

        void Update()
        {
            var bot = (bots.SelectedItem as BotChoice)?.Entry.Bot;
            bool can = bot != null && OrcaBridge.CanResume(item, bot);
            resume.Content = can && item.BotChat?.Title is string title
                ? $"续发到『{title[..Math.Min(18, title.Length)]}』"
                : "续发到已绑定对话";
            resume.IsEnabled = can;
            resume.IsChecked = can;
            open.IsEnabled = bot?.Server == null;
            if (bot?.Server != null) open.IsChecked = false;
            else if (!open.IsEnabled) open.IsChecked = true;
            hint.Text = bot?.Server != null ? $"远程 · {bot.Server}，仅支持新建对话"
                : can ? "取消勾选将新建对话" : "将在所选 Bot 中新建对话";
        }

        bots.SelectionChanged += (_, _) => Update();

        void Populate(AvailableBot[] choices)
        {
            bool declined = resume.IsEnabled && resume.IsChecked == false;
            var wrapped = choices.Select(c => new BotChoice(c)).ToArray();
            bots.ItemsSource = wrapped;
            bots.SelectedIndex = Array.FindIndex(choices, b => b.Bot.Server == target?.Server &&
                (target?.Id != null ? b.Bot.Id == target.Id : b.Bot.Name == target?.Name));
            if (bots.SelectedIndex < 0 && wrapped.Length > 0) bots.SelectedIndex = 0;
            Update();
            if (declined) resume.IsChecked = false;
        }

        if (target != null) Populate([new(target, null, false)]);

        var resumeGroup = new StackPanel { Spacing = 0, Children = { resume, hint } };
        var form = new StackPanel
        {
            Spacing = 13,
            Children =
            {
                previewCard,
                LabeledField("接收 Bot", bots),
                resumeGroup,
                LabeledField("补充说明", note, "（可选）"),
                open
            }
        };

        ShowDialog(
            "发送到 Orca",
            LucideIconKind.Send,
            form,
            "确认发送",
            async () =>
            {
                if (!bots.IsEnabled) throw new ArgumentException("尚未载入 Bot 列表");
                if (bots.SelectedItem is not BotChoice chosen) throw new ArgumentException("请选择 Bot");
                Notify(await Bridge.SendAsync(item, chosen.Entry.Bot, note.Text ?? "", resume.IsChecked == true, open.IsChecked == true));
                await vm.RefreshAsync();
            },
            focus: note,
            acceptIcon: LucideIconKind.Send);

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

    private static PickerEntry[] MergePickerItems(BotItemLink[] activeItems, BotItemLink[] closedItems) =>
        activeItems.Concat(closedItems)
            .OrderByDescending(i => i.UpdatedAt)
            .DistinctBy(i => i.Uid ?? $"{i.BotName.ToLowerInvariant()}#{i.ItemNumber}")
            .OrderBy(i => i.Status switch { "needs_you" => 0, "in_progress" => 1, "waiting" => 2, "planned" => 3, _ => 4 })
            .ThenByDescending(i => i.UpdatedAt)
            .ThenByDescending(i => i.ItemNumber)
            .Select(PickerEntry.ForItem)
            .ToArray();

    private async Task PickAsync(Todo todo, bool chat)
    {
        if (chat)
        {
            ShowPicker(todo, true, []);
            var chatVersion = dialogVersion;
            var choices = (await Bridge.Catalog.ChatsAsync()).Select(PickerEntry.ForChat).ToArray();
            if (chatVersion == dialogVersion) populatePicker?.Invoke(choices, null);
            return;
        }

        bool loadedClosed = false;
        bool loadingClosed = false;
        BotItemLink[] activeItems = [];
        BotItemLink[] closedItems = [];
        var pickerVersion = dialogVersion + 1;

        void PublishPicker()
        {
            if (pickerVersion != dialogVersion) return;
            var activeRows = activeItems.Select(PickerEntry.ForItem).ToArray();
            var mergedRows = loadedClosed ? MergePickerItems(activeItems, closedItems) : null;
            populatePicker?.Invoke(activeRows, mergedRows);
        }

        async Task LoadItemsAsync(bool includeClosed)
        {
            if (includeClosed) loadingClosed = true;
            try
            {
                var fetched = await Bridge.Catalog.ItemsAsync(vm.Store.Todos, onlyBoundBots: false, includeClosed: includeClosed);
                if (pickerVersion != dialogVersion) return;
                if (includeClosed)
                {
                    closedItems = fetched;
                    loadedClosed = true;
                }
                else
                {
                    activeItems = fetched;
                }
                PublishPicker();
            }
            catch
            {
                if (includeClosed && pickerVersion == dialogVersion) PublishPicker();
                throw;
            }
            finally
            {
                if (includeClosed) loadingClosed = false;
            }
        }

        ShowPicker(todo, false, [], onIncludeClosedRequested: () =>
        {
            if (loadedClosed) return false;
            if (!loadingClosed) _ = Run(() => LoadItemsAsync(includeClosed: true));
            return true;
        });
        await LoadItemsAsync(includeClosed: false);
    }

    private Action<PickerEntry[], PickerEntry[]?>? populatePicker;

    internal void ShowPicker(Todo todo, bool chat, PickerEntry[] choices, Func<bool>? onIncludeClosedRequested = null)
    {
        var search = new TextBox
        {
            Watermark = chat ? "搜索 Bot、对话标题或内容" : "搜索 Bot、#编号、标题或摘要"
        };
        var closed = new CheckBox
        {
            Content = "显示已完成和已取消的事项",
            IsVisible = !chat
        };
        var status = Label("正在读取…", "InkMuted", 12);
        var results = new ListBox
        {
            MaxHeight = 320,
            MinHeight = 110,
            Background = Brushes.Transparent
        };

        PickerEntry[] activeChoices = choices;
        PickerEntry[]? mergedChoices = null;

        void Filter()
        {
            bool includeClosed = closed.IsChecked == true;
            var source = includeClosed ? (mergedChoices ?? activeChoices) : activeChoices;
            results.Items.Clear();
            foreach (var entry in source.Where(c => c.Matches(search.Text ?? "", includeClosed)))
            {
                bool needs = entry.Item?.Status == "needs_you";
                bool inProgress = entry.Item?.Status == "in_progress";
                var toneInk = needs ? "AmberInk" : inProgress ? "BlueInk" : "InkSecondary";
                var toneBg = needs ? "AmberBg" : inProgress ? "BlueBg" : "BgControl";

                var topRow = Row(7);
                if (entry.Item != null)
                {
                    var stateText = ItemStatusLabel(entry.Item.Status, entry.Item.Status);
                    var badge = new Border
                    {
                        Background = Paint(toneBg),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(7, 1.5),
                        Child = Label(stateText, toneInk, 11.5)
                    };
                    ((TextBlock)badge.Child!).FontWeight = FontWeight.SemiBold;
                    topRow.Children.Add(badge);
                    topRow.Children.Add(Label($"{entry.Item.BotName} · #{entry.Item.ItemNumber}", "InkMuted", 12));
                }
                else
                {
                    topRow.Children.Add(Icons.Create(LucideIconKind.MessageSquare, 13, Paint("AccentInk")));
                    topRow.Children.Add(Label(entry.Label, "AccentInk", 12));
                }

                var title = Label(entry.Title, "InkPrimary", 13.5);
                title.FontWeight = FontWeight.SemiBold;
                title.TextTrimming = TextTrimming.CharacterEllipsis;

                var cardBody = new StackPanel { Spacing = 4, Children = { topRow, title } };
                if (!string.IsNullOrEmpty(entry.Summary))
                {
                    var brief = Label(entry.Summary.ReplaceLineEndings(" "), "InkMuted", 12);
                    brief.TextTrimming = TextTrimming.CharacterEllipsis;
                    cardBody.Children.Add(brief);
                }

                var itemBorder = new Border
                {
                    Background = Paint("BgInput"),
                    BorderBrush = Paint("BorderLine"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 9),
                    Margin = new Thickness(0, 2),
                    Child = cardBody
                };
                results.Items.Add(new ListBoxItem
                {
                    Content = itemBorder,
                    Tag = entry,
                    Padding = new Thickness(0),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                });
            }
            status.Text = results.Items.Count == 0 ? "暂无匹配结果" : $"本机 · {results.Items.Count} 条结果";
        }

        populatePicker = (activeRows, mergedRows) =>
        {
            activeChoices = activeRows;
            mergedChoices = mergedRows;
            Filter();
        };
        search.TextChanged += (_, _) => Filter();
        closed.IsCheckedChanged += (_, _) =>
        {
            if (closed.IsChecked == true && onIncludeClosedRequested?.Invoke() == true)
            {
                status.Text = "正在读取…";
                return;
            }
            Filter();
        };
        if (choices.Length > 0) Filter();

        var panel = new StackPanel
        {
            Spacing = 10,
            Children = { search, closed, status, results }
        };

        ShowDialog(
            chat ? "绑定 Bot 对话" : "绑定 Orca Item",
            chat ? LucideIconKind.MessageSquare : LucideIconKind.LinkHorizontal,
            panel,
            "确认绑定",
            () =>
            {
                if (results.SelectedItem is not ListBoxItem { Tag: PickerEntry entry })
                    throw new ArgumentException("请先选择一条结果");
                return BindAsync(todo, chat, entry);
            },
            focus: search,
            wide: true);
    }
}
