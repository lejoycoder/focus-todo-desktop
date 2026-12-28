using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using FocusTodo.Core;
using Lucide.Avalonia;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private Orca.OrcaBridge Bridge => vm.Bridge ?? throw new InvalidOperationException("Orca 联动已禁用");

    private static readonly Dictionary<string, string> ColorsByName = new()
    {
        ["blue"] = "#629DFE", ["orange"] = "#F69361", ["aqua"] = "#49C8CC", ["yellow"] = "#F1C459",
        ["magenta"] = "#ED83C0", ["green"] = "#5FC89E", ["violet"] = "#A088FF"
    };

    private static readonly string[] CategoryPalette =
        ["PurpleInk", "GreenInk", "AmberInk", "BlueInk", "RedInk", "AccentInk"];

    private string CategoryColorKey(string listId)
    {
        if (listId == "default") return "BlueInk";
        var idx = vm.Store.Lists.FindIndex(l => l.Id == listId);
        if (idx <= 0) return "PurpleInk";
        return CategoryPalette[(idx - 1) % CategoryPalette.Length];
    }

    private static string CleanTitle(string line) =>
        Regex.Replace(line.Trim(), @"^#{1,6}\s+", "");

    private static TextBlock Markdown(string line, bool first, bool done, bool drawerMode)
    {
        var heading = Regex.IsMatch(line, @"^#{1,6}\s");
        var size = first ? (drawerMode ? 14 : 15) : heading ? 14 : 13;
        var text = Label("", done ? "InkMuted" : (first || heading) ? "InkPrimary" : "InkSecondary", size);
        text.TextWrapping = TextWrapping.Wrap;
        text.LineHeight = first ? (drawerMode ? 21 : 23) : 21;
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
                    text.Inlines!.Add(new Run(part[1..^1]) { FontFamily = "Consolas", Foreground = Paint("AccentInk") });
                else text.Inlines!.Add(new Run(part));
            }
        }
        return text;
    }

    private static LinearGradientBrush FadeMask() => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = [new(Colors.Black, 0.60), new(Colors.Transparent, 1)]
    };

    private StackPanel BuildLinesStack(Todo item, string[] lines, int startIndex, bool drawerMode,
        out int steps, out int complete)
    {
        var body = new StackPanel { Spacing = 3 };
        steps = 0;
        complete = 0;
        for (int lineIndex = startIndex; lineIndex < lines.Length; lineIndex++)
        {
            int capturedIndex = lineIndex;
            var line = lines[lineIndex];
            var step = MainViewModel.Step.Match(line);
            if (!step.Success)
            {
                if (string.IsNullOrWhiteSpace(line) && lineIndex == lines.Length - 1) continue;
                body.Children.Add(Markdown(line, first: false, done: item.Done, drawerMode: drawerMode));
                continue;
            }
            var subDone = step.Groups[1].Value != " ";
            steps++;
            if (subDone) complete++;
            var check = new CheckBox
            {
                Content = Markdown(step.Groups[2].Value, first: false, done: subDone, drawerMode: drawerMode),
                IsChecked = subDone,
                MinHeight = 22,
                Padding = new Thickness(6, 0, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            check.Click += async (_, _) => await Run(() => vm.ToggleStepAsync(item, capturedIndex));
            body.Children.Add(check);
        }
        return body;
    }

    private StackPanel BuildExpandFooter(Todo item, Button expand, bool expanded, int steps, int complete)
    {
        var expandContent = Row(4);
        expandContent.Children.Add(Label(expanded ? "收起" : "展开", "AccentInk", 12));
        expandContent.Children.Add(Icons.Create(expanded ? LucideIconKind.ChevronUp : LucideIconKind.ChevronDown,
            13, Paint("AccentInk")));
        expand.Content = expandContent;
        expand.IsVisible = expanded;
        expand.Click += (_, _) => vm.ToggleExpanded(item);

        var footerRow = Row(12);
        footerRow.Children.Add(expand);
        if (steps > 0)
        {
            var subCount = Row(5);
            subCount.Children.Add(Icons.Create(LucideIconKind.ListChecks, 13, Paint("InkMuted")));
            subCount.Children.Add(Label($"子任务 {complete} / {steps}", "InkMuted", 12));
            footerRow.Children.Add(subCount);
        }
        footerRow.IsVisible = expanded || steps > 0;
        return footerRow;
    }

    private Border Card(Todo item)
    {
        bool drawerMode = IsDrawerMode;
        var lines = item.Text.ReplaceLineEndings("\n").Split('\n');
        bool firstIsStep = lines.Length > 0 && MainViewModel.Step.IsMatch(lines[0]);
        bool hasBody = !firstIsStep && lines.Skip(1).Any(l => !string.IsNullOrWhiteSpace(l));
        bool expanded = vm.IsExpanded(item);
        double indent = drawerMode ? 28 : 31;

        // Main CheckBox (Semi CheckBox with Indigo primary check)
        var doneCheck = new CheckBox
        {
            Name = "Complete",
            IsChecked = item.Done,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, drawerMode ? 1 : 2, 0, 0),
            MinHeight = 20,
            MinWidth = 20,
            Padding = new Thickness(0)
        };
        ToolTip.SetTip(doneCheck, item.Done ? "重开待办" : "完成待办");
        doneCheck.Click += async (_, _) => await Run(() => vm.ToggleDoneAsync(item));

        // Right icon actions: Paper Plane (Send) + Three Dots (More)
        var actions = Row(2);
        actions.VerticalAlignment = VerticalAlignment.Top;
        var canResume = item.BotChat is { } linkedChat &&
            Orca.OrcaBridge.CanResume(item, new(linkedChat.BotName, linkedChat.BotId, linkedChat.Server));
        var sendTip = canResume
            ? $"续发到『{item.BotChat!.Title ?? item.BotChat.BotName}』"
            : item.BotChat?.Server is { } remoteServer
                ? $"发送到 Orca（远程 {remoteServer} 仅支持新建）"
                : "发送到 Orca";
        var send = IconActionButton(LucideIconKind.Send, () => Send(item), drawerMode ? 15 : 16, tip: sendTip);
        send.Name = "Send";
        send.Width = drawerMode ? 26 : 29;
        send.Height = drawerMode ? 26 : 28;
        actions.Children.Add(send);

        var more = IconActionButton(LucideIconKind.Ellipsis, () => { }, drawerMode ? 16 : 17, tip: "更多操作");
        more.Name = "More";
        more.Width = drawerMode ? 26 : 29;
        more.Height = drawerMode ? 26 : 28;
        more.Flyout = BuildMenu(CardOptions(item));
        actions.Children.Add(more);

        var metaPanel = BuildMetaStrip(item, out bool inlineFriendly);
        var expand = new Button { Name = "ExpandText", Classes = { "ghost" }, Padding = new Thickness(0), MinHeight = 20 };

        Control topContent;
        StackPanel? extraSection = null;
        StackPanel? standaloneFooter = null;

        if (firstIsStep)
        {
            var body = BuildLinesStack(item, lines, 0, drawerMode, out int steps, out int complete);
            var preview = new Border
            {
                Name = "Preview",
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { body } },
                MaxHeight = expanded ? double.PositiveInfinity : (drawerMode ? 104 : 112)
            };
            var footerRow = BuildExpandFooter(item, expand, expanded, steps, complete);
            footerRow.Margin = new Thickness(indent, 0, 0, 0);
            body.SizeChanged += (_, e) =>
            {
                if (expanded) return;
                bool clipped = e.NewSize.Height > preview.MaxHeight + 1;
                expand.IsVisible = clipped;
                footerRow.IsVisible = clipped || steps > 0;
                preview.OpacityMask = clipped ? FadeMask() : null;
            };
            topContent = preview;
            standaloneFooter = footerRow;
        }
        else if (!hasBody)
        {
            var titleLine = lines.Length > 0 ? lines[0] : "";
            var titleBlock = Markdown(titleLine, first: true, done: item.Done, drawerMode: drawerMode);
            titleBlock.VerticalAlignment = VerticalAlignment.Top;
            titleBlock.DoubleTapped += (_, _) => Edit(item);
            var preview = new Border
            {
                Name = "Preview",
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { titleBlock } },
                MaxHeight = expanded ? double.PositiveInfinity : (drawerMode ? 96 : 106)
            };
            var footerRow = BuildExpandFooter(item, expand, expanded, 0, 0);
            footerRow.Margin = new Thickness(indent, 0, 0, 0);
            titleBlock.SizeChanged += (_, e) =>
            {
                if (expanded) return;
                bool clipped = e.NewSize.Height > preview.MaxHeight + 1;
                expand.IsVisible = clipped;
                footerRow.IsVisible = clipped;
                preview.OpacityMask = clipped ? FadeMask() : null;
            };
            topContent = preview;
            standaloneFooter = footerRow;
        }
        else
        {
            var titleBlock = Markdown(lines[0], first: true, done: item.Done, drawerMode: drawerMode);
            titleBlock.VerticalAlignment = VerticalAlignment.Top;
            titleBlock.DoubleTapped += (_, _) => Edit(item);
            var titleClip = new Border
            {
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { titleBlock } },
                MaxHeight = expanded ? double.PositiveInfinity : (drawerMode ? 44 : 48)
            };
            topContent = titleClip;

            var body = BuildLinesStack(item, lines, 1, drawerMode, out int steps, out int complete);
            var preview = new Border
            {
                Name = "Preview",
                ClipToBounds = true,
                Child = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { body } },
                MaxHeight = expanded ? double.PositiveInfinity : (drawerMode ? 88 : 94)
            };
            var footerRow = BuildExpandFooter(item, expand, expanded, steps, complete);
            double titleHeight = 0, bodyHeight = 0;
            void UpdateClip()
            {
                if (expanded) return;
                bool titleClipped = titleHeight > titleClip.MaxHeight + 1;
                bool bodyClipped = bodyHeight > preview.MaxHeight + 1;
                bool anyClipped = titleClipped || bodyClipped;
                expand.IsVisible = anyClipped;
                footerRow.IsVisible = anyClipped || steps > 0;
                titleClip.OpacityMask = titleClipped ? FadeMask() : null;
                preview.OpacityMask = bodyClipped ? FadeMask() : null;
            }
            titleBlock.SizeChanged += (_, e) => { titleHeight = e.NewSize.Height; UpdateClip(); };
            body.SizeChanged += (_, e) => { bodyHeight = e.NewSize.Height; UpdateClip(); };

            extraSection = new StackPanel { Margin = new Thickness(indent, 0, 0, 0), Spacing = 4 };
            extraSection.Children.Add(preview);
            extraSection.Children.Add(footerRow);
        }

        bool inlineMeta = !firstIsStep && inlineFriendly && metaPanel.Children.Count > 0;

        // First row layout: protected [CheckBox] | [Title (*, MinWidth)] | [Optional compact meta] | [Send + More]
        var cardStack = new StackPanel { Spacing = drawerMode ? 5 : 6 };
        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        topGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = drawerMode ? 110 : 160 });
        if (inlineMeta) topGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        topGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        topGrid.Children.Add(doneCheck);
        var titleWrap = new Border
        {
            Margin = new Thickness(drawerMode ? 9 : 11, 0, inlineMeta ? (drawerMode ? 6 : 12) : 8, 0),
            Child = topContent
        };
        Grid.SetColumn(titleWrap, 1);
        topGrid.Children.Add(titleWrap);

        if (inlineMeta)
        {
            metaPanel.VerticalAlignment = VerticalAlignment.Top;
            metaPanel.MaxWidth = drawerMode ? 104 : 240;
            metaPanel.Margin = new Thickness(0, drawerMode ? 4 : 5, drawerMode ? 4 : 10, 0);
            Grid.SetColumn(metaPanel, 2);
            topGrid.Children.Add(metaPanel);
            Grid.SetColumn(actions, 3);
        }
        else
        {
            Grid.SetColumn(actions, 2);
        }
        topGrid.Children.Add(actions);
        cardStack.Children.Add(topGrid);

        if (firstIsStep && standaloneFooter != null) cardStack.Children.Add(standaloneFooter);
        if (!inlineMeta && metaPanel.Children.Count > 0)
        {
            metaPanel.Margin = new Thickness(indent, 0, 0, 0);
            cardStack.Children.Add(metaPanel);
        }
        if (!firstIsStep && standaloneFooter != null) cardStack.Children.Add(standaloneFooter);

        if (extraSection != null) cardStack.Children.Add(extraSection);

        // Orca Bot Item Status Strip OR Bound Chat Link (item covers chat when same ChatId)
        if (item.BotItem is { } link)
        {
            var statusControl = BuildItemStatus(item, link);
            statusControl.Margin = new Thickness(indent, 1, 0, 0);
            cardStack.Children.Add(statusControl);
        }
        else if (item.BotChat is { } chat)
        {
            var chatBtn = BuildChatLink(item, chat.Title ?? chat.BotName, "在 Orca 中打开对话", true);
            chatBtn.Margin = new Thickness(indent, 1, 0, 0);
            cardStack.Children.Add(chatBtn);
        }
        else if (item.Bot is { } bot)
        {
            var tip = bot.Server != null ? $"位于服务器 {bot.Server}" : "在 Orca 中打开 Bot 对话";
            var botBtn = BuildChatLink(item, bot.Name, tip, true);
            botBtn.Margin = new Thickness(indent, 1, 0, 0);
            cardStack.Children.Add(botBtn);
        }

        // Optional extra chat link when item has a DIFFERENT chatId than botChat
        if (item.BotItem != null && item.BotChat is { } otherChat &&
            (otherChat.ChatId == null || otherChat.ChatId != item.BotItem.ChatId))
        {
            var chatBtn = BuildChatLink(item, otherChat.Title ?? otherChat.BotName, "在 Orca 中打开对话", true);
            chatBtn.Margin = new Thickness(indent, 0, 0, 0);
            cardStack.Children.Add(chatBtn);
        }

        // Card Container with optional left color accent stripe
        Control inner = cardStack;
        if (item.Color is string color && ColorsByName.TryGetValue(color, out var hex))
        {
            var accentGrid = new Grid();
            accentGrid.Children.Add(new Border
            {
                Background = Brush.Parse(hex),
                Width = 3,
                CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(-12, 2, 0, 2)
            });
            accentGrid.Children.Add(cardStack);
            inner = accentGrid;
        }

        var card = new Border
        {
            Classes = { "card" },
            Padding = drawerMode ? new Thickness(12, 9, 9, 9) : new Thickness(15, 11, 12, 11),
            Child = inner,
            Tag = item
        };
        EnableDrag(card, item, expand);
        return card;
    }

    private WrapPanel BuildMetaStrip(Todo item, out bool inlineFriendly)
    {
        bool drawerMode = IsDrawerMode;
        var meta = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var today = DateOnly.FromDateTime(DateTime.Now);
        bool hasPriority = item.Priority is "urgent" or "high";
        bool hasDue = item.Due != null;
        bool hasTags = item.Tags is { Length: > 0 };
        var listId = item.List ?? "default";
        var list = vm.Query.List != listId ? vm.Store.Lists.FirstOrDefault(l => l.Id == listId) : null;

        inlineFriendly = drawerMode
            ? !hasPriority && !hasDue && !hasTags && list != null && list.Title.Length <= 8
            : !hasTags && (list == null || list.Title.Length <= 10);
        double rowGap = inlineFriendly ? 0 : 4;

        // Priority (red flag for urgent / high; muted for medium / low when explicitly set)
        if (hasPriority)
        {
            var p = Row(4);
            p.Margin = new Thickness(0, 0, 12, rowGap);
            p.Children.Add(Icons.Create(LucideIconKind.Flag, 13, Paint("RedInk")));
            p.Children.Add(Label(item.Priority == "urgent" ? "紧急" : "高优先级", "RedInk", 12));
            meta.Children.Add(p);
        }

        // Due date
        if (item.Due is { } dueText)
        {
            bool urgentDue = false;
            string formatted = dueText;
            if (DateOnly.TryParseExact(dueText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                urgentDue = date <= today;
                formatted = date == today ? "今天" : date == today.AddDays(1) ? "明天" :
                    date.Year == today.Year ? date.ToString("MM/dd") : dueText;
            }
            var colorKey = urgentDue ? "AmberInk" : "InkMuted";
            var d = Row(4);
            d.Margin = new Thickness(0, 0, 12, rowGap);
            d.Children.Add(Icons.Create(LucideIconKind.CalendarDays, 13, Paint(colorKey)));
            d.Children.Add(Label(formatted, colorKey, 12));
            meta.Children.Add(d);
        }

        // Category dot + name (only when viewing smart views / all, never duplicate when inside that category)
        bool hasNonCategory = meta.Children.Count > 0;
        if (list != null)
        {
            var cat = Row(5);
            cat.Margin = new Thickness(0, 0, hasNonCategory ? 10 : 6, rowGap);
            cat.Children.Add(new Ellipse
            {
                Width = 7, Height = 7, Fill = Paint(CategoryColorKey(list.Id)),
                VerticalAlignment = VerticalAlignment.Center
            });
            var catLabel = Label(list.Title, "InkMuted", 12);
            catLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            catLabel.MaxLines = 1;
            catLabel.MaxWidth = inlineFriendly ? (drawerMode ? 88 : 120) : (drawerMode ? 240 : 320);
            cat.Children.Add(catLabel);
            ToolTip.SetTip(cat, list.Title);
            meta.Children.Add(cat);
        }

        // Tags (compact capped chips with ellipsis and tooltip)
        if (item.Tags is { Length: > 0 } tags)
        {
            foreach (var tag in tags.Take(3))
            {
                var tagLabel = Label("#" + tag, "InkMuted", 11.5);
                tagLabel.TextTrimming = TextTrimming.CharacterEllipsis;
                tagLabel.MaxLines = 1;
                tagLabel.MaxWidth = drawerMode ? 120 : 160;
                var chip = new Border
                {
                    Background = Paint("BgControl"),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 1),
                    Margin = new Thickness(0, 0, 6, rowGap),
                    Child = tagLabel
                };
                ToolTip.SetTip(chip, "#" + tag);
                meta.Children.Add(chip);
            }
        }

        return meta;
    }

    private Button BuildChatLink(Todo item, string label, string tip, bool openChat)
    {
        var content = Row(6);
        content.Children.Add(Icons.Create(LucideIconKind.MessageSquare, 14, Paint("AccentInk")));
        var text = Label(label, "AccentInk", 12.5);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxWidth = IsDrawerMode ? 260 : 420;
        content.Children.Add(text);
        content.Children.Add(Icons.Create(LucideIconKind.ArrowUpRight, 12, Paint("AccentInk")));

        var btn = new Button
        {
            Content = content,
            Classes = { "ghost" },
            Padding = new Thickness(4, 2),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        ToolTip.SetTip(btn, tip);
        btn.Click += async (_, _) => await Run(async () => Notify(await Bridge.OpenAsync(item, openChat)));
        return btn;
    }

    private static string ItemStatusLabel(string? status, string? fallback = null) => status switch
    {
        "needs_you" => "Needs you",
        "in_progress" => "进行中",
        "waiting" => "等待中",
        "planned" => "计划中",
        "done" => "已完成",
        "canceled" => "已取消",
        _ => fallback ?? "事项"
    };

    private Button BuildItemStatus(Todo item, BotItemLink link)
    {
        bool needs = link.Status == "needs_you";
        bool inProgress = link.Status == "in_progress";
        var toneInk = needs ? "AmberInk" : inProgress ? "BlueInk" : "InkMuted";
        var toneBg = needs ? "AmberBg" : inProgress ? "BlueBg" : "BgControl";
        var statusText = ItemStatusLabel(link.Status);

        var pillContent = Row(4);
        pillContent.Children.Add(Icons.Create(
            needs ? LucideIconKind.MessageCircleQuestionMark : LucideIconKind.CircleDot,
            13, Paint(toneInk)));
        var pillLabel = Label(statusText, toneInk, 12);
        pillLabel.FontWeight = FontWeight.SemiBold;
        pillContent.Children.Add(pillLabel);

        var pill = new Border
        {
            Background = Paint(toneBg),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2),
            Child = pillContent
        };

        var botLabel = Row(4);
        botLabel.Children.Add(Label($"{link.BotName} · #{link.ItemNumber}", "InkSecondary", 12));
        botLabel.Children.Add(Icons.Create(LucideIconKind.ArrowUpRight, 12, Paint("InkMuted")));

        var summaryText = (link.Summary ?? link.Title)?.ReplaceLineEndings(" ");

        Control body;
        if (IsDrawerMode)
        {
            var stack = new StackPanel { Spacing = 4 };
            var firstLine = Row(8);
            firstLine.Children.Add(pill);
            firstLine.Children.Add(botLabel);
            stack.Children.Add(firstLine);
            if (!string.IsNullOrWhiteSpace(summaryText))
            {
                var brief = Label(summaryText, "InkSecondary", 12);
                brief.TextTrimming = TextTrimming.CharacterEllipsis;
                brief.MaxLines = 1;
                stack.Children.Add(brief);
            }
            body = stack;
        }
        else
        {
            var grid = new Grid { ColumnDefinitions = new("Auto,Auto,Auto,*") };
            grid.Children.Add(pill);
            botLabel.Margin = new Thickness(9, 0, 0, 0);
            Grid.SetColumn(botLabel, 1);
            grid.Children.Add(botLabel);
            if (!string.IsNullOrWhiteSpace(summaryText))
            {
                var sep = Label("·", "InkMuted", 12);
                sep.Margin = new Thickness(8, 0);
                Grid.SetColumn(sep, 2);
                grid.Children.Add(sep);

                var brief = Label(summaryText, "InkSecondary", 12.5);
                brief.TextTrimming = TextTrimming.CharacterEllipsis;
                Grid.SetColumn(brief, 3);
                grid.Children.Add(brief);
            }
            body = grid;
        }

        var button = new Button
        {
            Content = body,
            Classes = { "ghost" },
            Padding = new Thickness(2, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        button.Click += async (_, _) => await Run(async () =>
        {
            Notify(await Bridge.OpenAsync(item, false));
            await vm.RefreshAsync();
        });

        // Rich Needs you / Item Hover Tooltip (matching prototype 11-scheme-a-needs-tooltip-dark.png)
        ToolTip.SetTip(button, BuildItemTooltip(link, statusText, toneInk));
        return button;
    }

    private static Control BuildItemTooltip(BotItemLink link, string statusText, string toneInk)
    {
        var panel = new StackPanel { Spacing = 7, MaxWidth = 350 };

        var headerText = !string.IsNullOrWhiteSpace(link.Title)
            ? $"{statusText} · {link.Title}"
            : $"{statusText} · Item #{link.ItemNumber}";
        var header = Label(headerText, toneInk, 13);
        header.FontWeight = FontWeight.SemiBold;
        header.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(header);

        var bodyParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(link.Detail)) bodyParts.Add(link.Detail.Trim());
        if (!string.IsNullOrWhiteSpace(link.Summary) &&
            !bodyParts.Any(p => p.Contains(link.Summary.Trim(), StringComparison.Ordinal)))
            bodyParts.Add(link.Summary.Trim());
        if (bodyParts.Count == 0 && !string.IsNullOrWhiteSpace(link.Title))
            bodyParts.Add(link.Title.Trim());

        if (bodyParts.Count > 0)
        {
            var body = Label(string.Join("\n\n", bodyParts), "InkSecondary", 12.5);
            body.TextWrapping = TextWrapping.Wrap;
            body.LineHeight = 20;
            panel.Children.Add(body);
        }

        panel.Children.Add(new Border
        {
            Height = 1,
            Background = Paint("BorderLine"),
            Margin = new Thickness(0, 2, 0, 1)
        });
        panel.Children.Add(Label($"{link.BotName} · Item #{link.ItemNumber} · 点击在 Orca 中打开", "InkMuted", 11.5));
        return panel;
    }
}
