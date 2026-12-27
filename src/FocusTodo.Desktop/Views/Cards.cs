using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FocusTodo.Core;
using FocusTodo.Desktop.Platform;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    public IOrcaBridge Bridge { get; init; } = new OfflineBridge();

    private static readonly Dictionary<string, string> ColorsByName = new()
    {
        ["blue"] = "#629DFE", ["orange"] = "#F69361", ["aqua"] = "#49C8CC", ["yellow"] = "#F1C459",
        ["magenta"] = "#ED83C0", ["green"] = "#5FC89E", ["violet"] = "#A088FF"
    };

    private static TextBlock Markdown(string line, bool first, bool done)
    {
        var heading = Regex.IsMatch(line, @"^#{1,6}\s");
        var text = Label("", done || !(first || heading) ? "Muted" : "Ink", first || heading ? 15 : 13);
        text.TextWrapping = TextWrapping.Wrap;
        text.LineHeight = first || heading ? 23 : 20;
        if (first || heading) text.FontWeight = FontWeight.SemiBold;
        if (done) text.TextDecorations = TextDecorations.Strikethrough;
        line = Regex.Replace(Regex.Replace(line, @"^#{1,6}\s+", ""), @"^[-*+]\s+", "•  ");
        if (!line.Contains("**") && !line.Contains('`')) text.Text = line;
        else
        {
            foreach (var part in Regex.Split(line, @"(\*\*.+?\*\*|`[^`]+`)"))
            {
                if (part.StartsWith("**") && part.Length > 4)
                    text.Inlines!.Add(new Run(part[2..^2]) { FontWeight = FontWeight.Bold });
                else if (part.StartsWith('`') && part.Length > 2)
                    text.Inlines!.Add(new Run(part[1..^1]) { FontFamily = "Consolas", Foreground = Paint("Lilac") });
                else text.Inlines!.Add(new Run(part));
            }
        }
        return text;
    }

    private Border Card(Todo item)
    {
        var body = new StackPanel { Spacing = 3 };
        var lines = item.Text.ReplaceLineEndings("\n").Split('\n');
        int steps = 0, complete = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var step = MainViewModel.Step.Match(lines[i]);
            if (!step.Success)
            {
                body.Children.Add(Markdown(lines[i], i == 0, item.Done));
                continue;
            }
            var index = i;
            var done = step.Groups[1].Value != " ";
            steps++;
            if (done) complete++;
            var check = new CheckBox
            {
                Content = Markdown(step.Groups[2].Value, false, done), IsChecked = done, MinHeight = 23,
                Padding = new Thickness(4, 0)
            };
            check.Click += async (_, _) => await Run(() => vm.ToggleStepAsync(item, index));
            body.Children.Add(check);
        }

        var expanded = vm.IsExpanded(item);
        var preview = new Border
        {
            Name = "Preview", ClipToBounds = true, Child = new StackPanel { Children = { body } },
            MaxHeight = expanded ? double.PositiveInfinity : 113
        };
        var expand = ActionButton(expanded ? "收起  ⌃" : "展开  ⌄", () => vm.ToggleExpanded(item));
        expand.Name = "ExpandText";
        expand.Foreground = Paint("Lilac");
        expand.IsVisible = expanded;
        expand.Padding = new(0);
        expand.FontSize = 12;
        body.SizeChanged += (_, e) =>
        {
            if (expanded) return;
            bool clipped = e.NewSize.Height > preview.MaxHeight;
            expand.IsVisible = clipped;
            preview.OpacityMask = !clipped ? null : new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = [new(Colors.Black, 0.66), new(Colors.Transparent, 1)]
            };
        };
        var actions = Row(0);
        var send = ActionButton("\uE724", () => Send(item), "icon", item.BotChat != null ? "续发到 Orca" : "发送到 Orca");
        send.Name = "Send";
        actions.Children.Add(send);
        var more = ActionButton("\uE712", () => { }, "icon", "更多操作");
        more.Name = "More";
        more.Flyout = BuildMenu(CardOptions(item));
        actions.Children.Add(more);
        actions.VerticalAlignment = VerticalAlignment.Top;
        var doneButton = ActionButton(item.Done ? "\uE73E" : "\uEA3A", () => _ = Run(() => vm.ToggleDoneAsync(item)),
            "icon", item.Done ? "重开" : "完成");
        doneButton.Name = "Complete";
        doneButton.FontSize = 17;
        doneButton.VerticalAlignment = VerticalAlignment.Top;
        doneButton.Foreground = Paint(item.Done ? "Green" : "Muted");
        var content = new StackPanel { Spacing = 6, Margin = new Thickness(34, 3, 2, 2) };
        content.Children.Add(Between(preview, actions));
        content.Children.Add(expand);
        var meta = Metadata(item);
        if (steps > 0) meta.Children.Add(Badge($"{complete}/{steps}", "Lilac", "Tint"));
        if (meta.Children.Count > 0) content.Children.Add(meta);
        if (item.BotItem is { } link) content.Children.Add(Status(item, link));

        var panel = new Grid { Children = { doneButton, content } };
        if (item.Color is string color && ColorsByName.TryGetValue(color, out var hex))
            panel.Children.Add(new Border
            {
                Background = Brush.Parse(hex), Width = 3, CornerRadius = new(2),
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new(-9, 3, 0, 3)
            });
        var card = new Border { Classes = { "card" }, Padding = new Thickness(9, 9, 9, 10), Child = panel, Tag = item };
        EnableDrag(card, item, expand);
        return card;
    }

    private static Border Badge(string label, string ink = "Muted", string background = "Soft") =>
        new()
        {
            Background = Paint(background), CornerRadius = new(5), Padding = new(7, 2),
            Margin = new(0, 1, 5, 1), Child = Label(label, ink, 12)
        };

    private WrapPanel Metadata(Todo item)
    {
        var meta = new WrapPanel();
        if (item.Priority is { } priority)
        {
            string title = priority switch { "urgent" => "紧急", "high" => "高", "medium" => "中", _ => "低" };
            meta.Children.Add(Badge("⚑ " + title, priority is "urgent" or "high" ? "Red" : "Muted"));
        }
        if (item.Due != null) meta.Children.Add(Badge(item.Due, "Amber"));
        if (item.Bot != null) meta.Children.Add(Badge("@" + item.Bot.Name, "Lilac", "Tint"));
        if (item.BotChat is { } chat && (chat.ChatId == null || chat.ChatId != item.BotItem?.ChatId))
        {
            var open = ActionButton("↗ " + (chat.Title ?? chat.BotName), () => _ = Run(async () =>
                Notify(await Bridge.OpenAsync(item, true))), tip: "打开聊天");
            open.MaxWidth = 180;
            open.MinHeight = 21;
            open.FontSize = 12;
            open.Padding = new(4, 0);
            open.Foreground = Paint("Lilac");
            meta.Children.Add(open);
        }
        foreach (var tag in item.Tags ?? []) meta.Children.Add(Badge("#" + tag));
        if (item.ArchivedAt != null) meta.Children.Add(Badge("已归档"));
        return meta;
    }

    private Button Status(Todo item, BotItemLink link)
    {
        bool needs = link.Status == "needs_you";
        var ink = needs ? "Amber" : "Lilac";
        var status = Row(7);
        status.Children.Add(Label(needs ? "●  Needs you" : link.Status switch
        {
            "in_progress" => "进行中", "done" => "已完成", "planned" => "计划中",
            "canceled" => "已取消", "waiting" => "等待中", _ => "事项"
        }, ink, 12));
        status.Children.Add(Label($"{link.BotName} #{link.ItemNumber}", ink, 12));
        var stack = new StackPanel { Spacing = 2, Children = { status } };
        if (link.Summary is { } summary)
        {
            var line = Label(summary.ReplaceLineEndings(" "), "Ink", 12);
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            stack.Children.Add(line);
        }
        var button = ActionButton("", () => _ = Run(async () => Notify(await Bridge.OpenAsync(item, false))));
        button.Content = stack;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Background = Paint(needs ? "Attention" : "Soft");
        button.Padding = new(10, 6);
        ToolTip.SetTip(button, new TextBlock
        {
            Text = string.Join("\n", new[] { link.Title, link.Summary, link.Detail }.OfType<string>().Distinct()),
            MaxWidth = 370, TextWrapping = TextWrapping.Wrap
        });
        return button;
    }

    private void Send(Todo item)
    {
        var bot = new TextBox { Text = item.BotChat?.BotName ?? item.Bot?.Name ?? item.BotItem?.BotName, Watermark = "Bot 名称" };
        var message = new TextBox { Text = item.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 220 };
        var resume = new CheckBox { Name = "ContinueChat", Content = "续发到已绑定聊天",
            IsChecked = item.BotChat != null, IsEnabled = item.BotChat != null };
        var form = new StackPanel { Spacing = 8, Children = { bot, message, resume } };
        ShowDialog("发送到 Orca", form, "确认发送", async () =>
            Notify(await Bridge.SendAsync(item, bot.Text ?? "", message.Text ?? "", resume.IsChecked == true)), message);
    }
}
