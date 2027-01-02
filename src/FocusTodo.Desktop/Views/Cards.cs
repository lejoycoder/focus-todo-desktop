using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FocusTodo.Core;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private Orca.OrcaBridge Bridge => vm.Bridge ?? throw new InvalidOperationException("Orca 联动已禁用");

    private static readonly Dictionary<string, string> ColorsByName = new()
    {
        ["blue"] = "#629DFE", ["orange"] = "#F69361", ["aqua"] = "#49C8CC", ["yellow"] = "#F1C459",
        ["magenta"] = "#ED83C0", ["green"] = "#5FC89E", ["violet"] = "#A088FF"
    };

    private static readonly Regex OptionLinePattern = new(@"^([A-Z]\s+|[-*•]\s+|\d+[.)、]\s+)(.+)$");
    private static readonly object LazyItemTooltipPlaceholder = new();

    private CategoryTone CategoryToneFor(string? listId) =>
        CategoryPalette.Resolve(listId, vm.Store.Lists);

    private static AppIconKind CategoryIconKind(string? listId) =>
        string.IsNullOrEmpty(listId) || listId == "default" ? AppIconKind.Inbox : AppIconKind.Folder;

    private Border BuildCategoryBadge(
        string listId,
        string title,
        CategoryTone tone,
        bool drawerMode,
        bool isHeader = false)
    {
        var content = Row(4);
        content.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(Icons.Create(CategoryIconKind(listId), 11, Paint(tone.InkKey), 1.9));
        var text = Label(title, tone.InkKey, 11.5);
        text.FontWeight = FontWeight.Medium;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxLines = 1;
        text.MaxWidth = isHeader
            ? (drawerMode ? 190 : 280)
            : (drawerMode ? 92 : 108);
        content.Children.Add(text);

        var badge = new Border
        {
            Name = isHeader ? "GroupCategoryBadge" : "CategoryBadge",
            Background = Paint(tone.BgKey),
            BorderBrush = Paint(tone.BorderKey),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = isHeader ? new Thickness(7, 2) : new Thickness(6, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = content
        };
        ToolTip.SetTip(badge, title);
        return badge;
    }

    internal sealed record CategoryGroupHeaderTag(string GroupKey, TodoGroupKind Kind, string? ListId);

    private static double GroupHeaderTopMargin(bool isFirst) => isFirst ? 4 : 12;

    private Button BuildGroupSectionHeader(
        TodoGroupSection section, bool collapsed, bool isFirst, bool drawerMode, bool interactive = true)
    {
        bool isNeeds = section.Kind == TodoGroupKind.NeedsYou;
        var grid = new Grid
        {
            ColumnDefinitions = new("Auto,Auto,Auto,*"),
            VerticalAlignment = VerticalAlignment.Center
        };

        var chevron = Icons.Create(
            collapsed ? AppIconKind.ChevronRight : AppIconKind.ChevronDown,
            13,
            Paint(isNeeds ? "AmberInk" : "InkMuted"),
            1.9);
        chevron.Margin = new Thickness(0, 0, 6, 0);
        grid.Children.Add(chevron);

        Control badge;
        if (isNeeds)
        {
            var needsContent = Row(5);
            needsContent.VerticalAlignment = VerticalAlignment.Center;
            needsContent.Children.Add(Icons.Create(AppIconKind.MessageCircleQuestionMark, 12, Paint("AmberInk"), 1.9));
            var needsTitle = Label(section.Title, "AmberInk", 11.5);
            needsTitle.FontWeight = FontWeight.SemiBold;
            needsContent.Children.Add(needsTitle);
            badge = new Border
            {
                Name = "NeedsYouGroupBadge",
                Background = Paint("AmberBg"),
                BorderBrush = Paint("AmberBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = needsContent
            };
        }
        else
        {
            badge = BuildCategoryBadge(section.ListId!, section.Title, section.Tone!, drawerMode, isHeader: true);
        }
        Grid.SetColumn(badge, 1);
        grid.Children.Add(badge);

        var count = Label(section.Items.Count.ToString(), isNeeds ? "AmberInk" : "InkMuted", 11.5);
        if (isNeeds) count.FontWeight = FontWeight.SemiBold;
        count.Margin = new Thickness(8, 0, 10, 0);
        Grid.SetColumn(count, 2);
        grid.Children.Add(count);

        var line = new Border
        {
            Height = 1,
            Background = Paint(isNeeds ? "AmberBorder" : "BorderHairline"),
            Opacity = isNeeds ? 0.65 : 1.0,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(line, 3);
        grid.Children.Add(line);

        var button = new Button
        {
            Name = interactive ? "GroupHeader" : null,
            Classes = { "group-header" },
            Content = grid,
            Margin = new Thickness(-4, GroupHeaderTopMargin(isFirst), -4, 2),
            Focusable = interactive,
            IsHitTestVisible = interactive
        };
        if (isNeeds) button.Classes.Add("needs-you-group-header");
        if (!interactive) return button;

        button.Tag = new CategoryGroupHeaderTag(section.GroupKey, section.Kind, section.ListId);
        ToolTip.SetTip(button, collapsed
            ? $"展开「{section.Title}」（{section.Items.Count} 项）"
            : $"收起「{section.Title}」");
        button.Click += (_, _) => vm.ToggleGroupCollapsed(section.GroupKey);
        return button;
    }

    private static string CleanTitle(string line) =>
        Regex.Replace(line.Trim(), @"^#{1,6}\s+", "");

    private static TextBlock Markdown(string line, bool first, bool done, bool drawerMode, bool strikethrough = true)
    {
        var heading = Regex.IsMatch(line, @"^#{1,6}\s");
        var size = first ? (drawerMode ? 13.5 : 14) : heading ? 13 : 12.5;
        var text = Label("", done ? "InkMuted" : (first || heading) ? "InkPrimary" : "InkSecondary", size);
        text.TextWrapping = TextWrapping.Wrap;
        text.LineHeight = first ? (drawerMode ? 20 : 21) : 19.5;
        if (first || heading) text.FontWeight = FontWeight.Medium;
        if (done && strikethrough) text.TextDecorations = TextDecorations.Strikethrough;
        line = Regex.Replace(Regex.Replace(line, @"^#{1,6}\s+", ""), @"^[-*+]\s+", "•  ");
        if (!line.Contains("**") && !line.Contains('`')) text.Text = line;
        else
        {
            foreach (var part in Regex.Split(line, @"(\*\*.+?\*\*|`[^`]+`)"))
            {
                if (part.StartsWith("**") && part.Length > 4)
                    text.Inlines!.Add(new Run(part[2..^2]) { FontWeight = FontWeight.SemiBold });
                else if (part.StartsWith('`') && part.Length > 2)
                    text.Inlines!.Add(new Run(part[1..^1]) { FontFamily = "Cascadia Mono, Consolas", Foreground = Paint("AccentInk") });
                else text.Inlines!.Add(new Run(part));
            }
        }
        return text;
    }

    private static bool IsTextBlockTruncated(TextBlock tb) =>
        tb.Bounds.Width > 0 && tb.TextLayout.TextLines.Any(line => line.HasCollapsed);

    private static void WatchTextOverflow(
        IReadOnlyList<TextBlock> blocks,
        Button expand,
        Control footerRow,
        bool keepFooterVisible)
    {
        void UpdateOverflow()
        {
            bool clipped = false;
            for (int i = 0; i < blocks.Count; i++)
            {
                if (IsTextBlockTruncated(blocks[i]))
                {
                    clipped = true;
                    break;
                }
            }
            if (expand.IsVisible != clipped) expand.IsVisible = clipped;
            bool showFooter = clipped || keepFooterVisible;
            if (footerRow.IsVisible != showFooter) footerRow.IsVisible = showFooter;
        }

        for (int i = 0; i < blocks.Count; i++)
            blocks[i].SizeChanged += (_, _) => UpdateOverflow();
    }

    private StackPanel BuildBodyLines(
        Todo item,
        string[] lines,
        int startIndex,
        bool expanded,
        bool drawerMode,
        out int totalSteps,
        out int doneSteps,
        out int hiddenSubtasks,
        out int hiddenProse,
        out List<TextBlock> proseBlocks)
    {
        var body = new StackPanel { Spacing = 4 };
        totalSteps = 0;
        doneSteps = 0;
        hiddenSubtasks = 0;
        hiddenProse = 0;
        proseBlocks = [];

        int lastNonBlank = lines.Length - 1;
        while (lastNonBlank >= startIndex && string.IsNullOrWhiteSpace(lines[lastNonBlank]))
            lastNonBlank--;

        for (int i = startIndex; i <= lastNonBlank; i++)
        {
            var match = MainViewModel.Step.Match(lines[i]);
            if (!match.Success) continue;
            totalSteps++;
            if (match.Groups[1].Value != " ") doneSteps++;
        }

        int maxSubtasks = expanded ? int.MaxValue : 2;
        int maxProse = expanded ? int.MaxValue : (totalSteps > 0 ? 2 : 3);
        int shownSubtasks = 0;
        int shownProse = 0;

        for (int lineIndex = startIndex; lineIndex <= lastNonBlank; lineIndex++)
        {
            int capturedIndex = lineIndex;
            var line = lines[lineIndex];
            var step = MainViewModel.Step.Match(line);
            if (!step.Success)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (shownProse < maxProse)
                {
                    var tb = Markdown(line, first: false, done: item.Done, drawerMode: drawerMode, strikethrough: false);
                    if (!expanded)
                    {
                        tb.MaxLines = 2;
                        tb.TextTrimming = TextTrimming.CharacterEllipsis;
                    }
                    proseBlocks.Add(tb);
                    body.Children.Add(tb);
                    shownProse++;
                }
                else
                {
                    hiddenProse++;
                }
                continue;
            }

            if (shownSubtasks < maxSubtasks)
            {
                var subDone = step.Groups[1].Value != " ";
                var check = new CheckBox
                {
                    Classes = { "sub-check" },
                    Content = Markdown(step.Groups[2].Value, first: false, done: subDone, drawerMode: drawerMode),
                    IsChecked = subDone
                };
                check.Click += async (_, _) => await Run(() => vm.ToggleStepAsync(item, capturedIndex));
                body.Children.Add(check);
                shownSubtasks++;
            }
            else
            {
                hiddenSubtasks++;
            }
        }
        return body;
    }

    private StackPanel BuildExpandFooter(
        Todo item,
        Button expand,
        bool expanded,
        bool initiallyExpandable,
        int totalSteps,
        int doneSteps,
        int hiddenSubtasks,
        string? collapsedLabel = null)
    {
        var triggerContent = Row(4);
        triggerContent.Children.Add(Icons.Create(
            expanded ? AppIconKind.ChevronDown : AppIconKind.ChevronRight,
            12, Paint("InkMuted")));
        var triggerText = expanded
            ? "收起"
            : collapsedLabel ?? (hiddenSubtasks > 0
                ? $"展开其余 {hiddenSubtasks} 项"
                : "展开全文");
        triggerContent.Children.Add(Label(triggerText, "InkMuted", 11.5));

        expand.Content = triggerContent;
        expand.IsVisible = expanded || initiallyExpandable;
        expand.Click += (_, _) => vm.ToggleExpanded(item);

        var footerRow = Row(4);
        footerRow.Children.Add(expand);
        if (totalSteps > 0)
        {
            var sep = Label("·", "InkMuted", 11.5);
            sep.IsVisible = expand.IsVisible;
            footerRow.Children.Add(sep);
            var progress = Label($"子任务 {doneSteps} / {totalSteps}", "InkMuted", 11.5);
            progress.Classes.Add("todo-metadata");
            footerRow.Children.Add(progress);
            expand.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty) sep.IsVisible = expand.IsVisible;
            };
        }
        footerRow.IsVisible = expand.IsVisible || totalSteps > 0;
        return footerRow;
    }

    private Border Card(Todo item, bool showCategoryBadge = true)
    {
        bool drawerMode = IsDrawerMode;
        var lines = item.Text.ReplaceLineEndings("\n").Split('\n');
        bool firstIsStep = lines.Length > 0 && MainViewModel.Step.IsMatch(lines[0]);
        bool hasBody = !firstIsStep && lines.Skip(1).Any(l => !string.IsNullOrWhiteSpace(l));
        bool expanded = vm.IsExpanded(item);
        double indent = drawerMode ? 25 : 28;

        // Custom-crafted 16x16 checkbox with priority ring
        var doneCheck = new CheckBox
        {
            Name = "Complete",
            Classes = { "todo-check" },
            IsChecked = item.Done,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2.5, 0, 0)
        };
        if (!item.Done)
        {
            if (item.Priority == "urgent") doneCheck.Classes.Add("pri-urgent");
            else if (item.Priority == "high") doneCheck.Classes.Add("pri-high");
        }
        ToolTip.SetTip(doneCheck, item.Done ? "重开待办" : "完成待办");

        // Progressive-disclosure actions: Send + More
        var actions = Row(2);
        actions.Classes.Add("row-actions");
        if (drawerMode) actions.Classes.Add("always-visible");
        actions.VerticalAlignment = VerticalAlignment.Top;

        var canResume = item.BotChat is { } linkedChat &&
            Orca.OrcaBridge.CanResume(item, new(linkedChat.BotName, linkedChat.BotId, linkedChat.Server));
        var sendTip = canResume
            ? $"续发到『{item.BotChat!.Title ?? item.BotChat.BotName}』"
            : item.BotChat?.Server is { } remoteServer
                ? $"发送到 Orca（远程 {remoteServer} 仅支持新建）"
                : "发送到 Orca";
        var send = IconActionButton(AppIconKind.Send, () => Send(item), 13.5, tip: sendTip);
        send.Name = "Send";
        send.Width = 26;
        send.Height = 26;
        actions.Children.Add(send);

        var more = IconActionButton(AppIconKind.Ellipsis, () => { }, 14.5, tip: "更多操作");
        more.Name = "More";
        more.Width = 26;
        more.Height = 26;
        more.Flyout = BuildMenu(() => CardOptions(item));
        actions.Children.Add(more);

        var expand = new Button { Name = "ExpandText", Classes = { "expand-trigger" } };

        Control topContent;
        StackPanel? bodySection = null;
        StackPanel? standaloneFooter = null;

        if (firstIsStep)
        {
            var body = BuildBodyLines(item, lines, 0, expanded, drawerMode,
                out int totalSteps, out int doneSteps, out int hiddenSub, out int hiddenProse, out var proseBlocks);
            bool truncated = hiddenSub > 0 || hiddenProse > 0;
            var preview = new Border { Name = "Preview", Child = body };
            var footerRow = BuildExpandFooter(item, expand, expanded, truncated, totalSteps, doneSteps, hiddenSub);
            footerRow.Margin = new Thickness(indent, 0, 0, 0);
            if (!expanded && !truncated && proseBlocks.Count > 0)
                WatchTextOverflow(proseBlocks, expand, footerRow, keepFooterVisible: totalSteps > 0);
            topContent = preview;
            standaloneFooter = footerRow;
        }
        else if (!hasBody)
        {
            var titleLine = lines.Length > 0 ? lines[0] : "";
            var titleBlock = Markdown(titleLine, first: true, done: item.Done, drawerMode: drawerMode);
            if (!expanded)
            {
                titleBlock.MaxLines = 3;
                titleBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            }
            var preview = new Border { Name = "Preview", Child = titleBlock };
            var footerRow = BuildExpandFooter(item, expand, expanded, initiallyExpandable: false, 0, 0, 0);
            footerRow.Margin = new Thickness(indent, 0, 0, 0);
            if (!expanded)
                WatchTextOverflow([titleBlock], expand, footerRow, keepFooterVisible: false);
            topContent = preview;
            standaloneFooter = footerRow;
        }
        else
        {
            var titleBlock = Markdown(lines[0], first: true, done: item.Done, drawerMode: drawerMode);
            if (!expanded)
            {
                titleBlock.MaxLines = 2;
                titleBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            }
            topContent = titleBlock;

            if (item.Done && !expanded)
            {
                int totalSteps = 0, doneSteps = 0, proseCount = 0;
                foreach (var raw in lines.Skip(1))
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var match = MainViewModel.Step.Match(raw);
                    if (match.Success)
                    {
                        totalSteps++;
                        if (match.Groups[1].Value != " ") doneSteps++;
                    }
                    else proseCount++;
                }
                var label = totalSteps > 0 && proseCount > 0
                    ? "展开正文与子任务"
                    : totalSteps > 0 ? "展开子任务" : "展开正文";
                var footerRow = BuildExpandFooter(item, expand, expanded: false, initiallyExpandable: true,
                    totalSteps, doneSteps, hiddenSubtasks: 0, collapsedLabel: label);
                footerRow.Margin = new Thickness(indent, 0, 0, 0);
                standaloneFooter = footerRow;
            }
            else
            {
                var body = BuildBodyLines(item, lines, 1, expanded, drawerMode,
                    out int totalSteps, out int doneSteps, out int hiddenSub, out int hiddenProse, out var proseBlocks);
                bool truncated = hiddenSub > 0 || hiddenProse > 0;
                var preview = new Border { Name = "Preview", Child = body };
                var footerRow = BuildExpandFooter(item, expand, expanded, truncated, totalSteps, doneSteps, hiddenSub);
                if (!expanded && !truncated)
                {
                    var watched = new List<TextBlock>(proseBlocks.Count + 1) { titleBlock };
                    watched.AddRange(proseBlocks);
                    WatchTextOverflow(watched, expand, footerRow, keepFooterVisible: totalSteps > 0);
                }
                bodySection = new StackPanel { Margin = new Thickness(indent, 0, 0, 0), Spacing = 3 };
                bodySection.Children.Add(preview);
                bodySection.Children.Add(footerRow);
            }
        }

        // Right-side concise metadata (urgent badge, due/done time, category when multi-list, Bot chip)
        var metaControls = BuildInlineMetaControls(item, drawerMode, showCategoryBadge);
        foreach (var control in metaControls) control.Classes.Add("todo-metadata");

        var rowStack = new StackPanel { Spacing = 4 };
        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        topGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = drawerMode ? 100 : 140 });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        topGrid.Children.Add(doneCheck);
        var titleWrap = new Border
        {
            Margin = new Thickness(drawerMode ? 9 : 12, 0, 8, 0),
            Child = topContent
        };
        Grid.SetColumn(titleWrap, 1);
        topGrid.Children.Add(titleWrap);

        if (!drawerMode && !firstIsStep && metaControls.Count > 0)
        {
            var rightCluster = Row(6);
            rightCluster.VerticalAlignment = VerticalAlignment.Top;
            foreach (var ctrl in metaControls) rightCluster.Children.Add(ctrl);
            rightCluster.Children.Add(actions);
            Grid.SetColumn(rightCluster, 2);
            topGrid.Children.Add(rightCluster);
        }
        else
        {
            Grid.SetColumn(actions, 2);
            topGrid.Children.Add(actions);
        }
        rowStack.Children.Add(topGrid);

        // Secondary metadata strip in drawer mode (or first-line checklist rows) so title never squeezes
        if ((drawerMode || firstIsStep) && metaControls.Count > 0)
        {
            var metaWrap = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(indent, 0, 0, 0)
            };
            foreach (var ctrl in metaControls)
            {
                ctrl.Margin = new Thickness(0, 0, 6, 2);
                metaWrap.Children.Add(ctrl);
            }
            rowStack.Children.Add(metaWrap);
        }

        // Tags row (compact capped pills, placed cleanly below title so buttons never clip)
        if (item.Tags is { Length: > 0 } tags && !item.Done)
        {
            var tagsWrap = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(indent, 0, 0, 0)
            };
            foreach (var tag in tags.Take(3))
            {
                var tagLabel = Label("#" + tag, "InkMuted", 11);
                tagLabel.TextTrimming = TextTrimming.CharacterEllipsis;
                tagLabel.MaxLines = 1;
                tagLabel.MaxWidth = drawerMode ? 110 : 150;
                var chip = new Border
                {
                    Background = Paint("BgControl"),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 1.5),
                    Margin = new Thickness(0, 0, 5, 2),
                    Child = tagLabel
                };
                chip.Classes.Add("todo-metadata");
                ToolTip.SetTip(chip, "#" + tag);
                tagsWrap.Children.Add(chip);
            }
            rowStack.Children.Add(tagsWrap);
        }

        if (standaloneFooter != null) rowStack.Children.Add(standaloneFooter);
        if (bodySection != null) rowStack.Children.Add(bodySection);

        // Single-line compact Orca linkage strip (Needs you / In progress / Bound chat)
        if (item.BotItem is { } link)
        {
            var statusControl = BuildItemStatus(item, link);
            statusControl.Margin = new Thickness(indent - 4, 1, 0, 0);
            if (item.Done) statusControl.Opacity = 0.82;
            rowStack.Children.Add(statusControl);
        }
        else if (item.BotChat is { } chat)
        {
            var chatBtn = BuildChatLink(item, chat.Title ?? chat.BotName, "在 Orca 中打开对话", true, muted: item.Done);
            chatBtn.Margin = new Thickness(indent - 4, 1, 0, 0);
            rowStack.Children.Add(chatBtn);
        }

        if (item.BotItem != null && item.BotChat is { } otherChat &&
            (otherChat.ChatId == null || otherChat.ChatId != item.BotItem.ChatId))
        {
            var chatBtn = BuildChatLink(item, otherChat.Title ?? otherChat.BotName, "在 Orca 中打开对话", true, muted: item.Done);
            chatBtn.Margin = new Thickness(indent - 4, 0, 0, 0);
            rowStack.Children.Add(chatBtn);
        }

        // Restrained 3px color accent bar when custom card color is set
        Control inner = rowStack;
        if (item.Color is string color && ColorsByName.TryGetValue(color, out var hex))
        {
            var accentGrid = new Grid();
            accentGrid.Children.Add(new Border
            {
                Background = Brush.Parse(hex),
                Width = 2.5,
                CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(drawerMode ? -5 : -7, 4, 0, 4)
            });
            accentGrid.Children.Add(rowStack);
            inner = accentGrid;
        }

        var row = new Border
        {
            Classes = { "todorow" },
            Padding = drawerMode ? new Thickness(8, 10, 6, 10) : new Thickness(10, 12, 10, 12),
            Child = inner,
            Tag = item
        };
        FlyoutBase.SetAttachedFlyout(row, more.Flyout);
        doneCheck.Click += async (_, _) => await OnTodoCheckboxClickedAsync(row, item);
        EnableCardInteractions(row, item);
        return row;
    }

    private List<Control> BuildInlineMetaControls(Todo item, bool drawerMode, bool showCategoryBadge)
    {
        var controls = new List<Control>();
        var today = vm.TodayDate;

        // Compact urgent badge (high priority is already expressed via amber checkbox ring)
        if (!item.Done && item.Priority == "urgent")
        {
            var urgentLabel = Label("紧急", "RedInk", 11);
            urgentLabel.FontWeight = FontWeight.Medium;
            controls.Add(new Border
            {
                Background = Paint("PriUrgentBg"),
                BorderBrush = Paint("PriUrgentBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = urgentLabel
            });
        }

        // Due date (for open todos) or done timestamp (for completed todos)
        if (!item.Done && item.Due is { } dueText)
        {
            bool overdue = false;
            string formatted = dueText;
            if (DateOnly.TryParseExact(dueText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                overdue = date < today;
                formatted = date == today ? "今天" : date == today.AddDays(1) ? "明天" :
                    date.Year == today.Year ? date.ToString("MM/dd") : dueText;
            }
            controls.Add(Label(formatted, overdue ? "AmberInk" : "InkMuted", 11.5));
        }
        else if (item.Done && vm.FormatDoneTime(item.DoneAt) is { } doneTime)
        {
            controls.Add(Label(doneTime, "InkMuted", 11));
        }

        // Category icon badge (only when user has multiple categories and is in a cross-category view)
        if (showCategoryBadge && vm.Store.Lists.Count > 1 && vm.Query.List == null)
        {
            var listId = item.List ?? "default";
            var list = vm.Store.Lists.FirstOrDefault(l => l.Id == listId)
                ?? vm.Store.Lists.FirstOrDefault(l => l.Id == "default");
            if (list != null)
                controls.Add(BuildCategoryBadge(list.Id, list.Title, CategoryToneFor(list.Id), drawerMode));
        }

        // Bot chip (clickable to open Orca when the todo has ONLY Bot without BotItem/BotChat)
        var botName = TodoQuery.ResolvedBotName(item);
        if (botName != null)
        {
            var chipRow = Row(5);
            chipRow.Children.Add(BotDot(botName, 6.5));
            var botLabel = Label(botName, "InkSecondary", 11.5);
            botLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            botLabel.MaxLines = 1;
            botLabel.MaxWidth = drawerMode ? 84 : 96;
            chipRow.Children.Add(botLabel);

            if (item.BotItem == null && item.BotChat == null && item.Bot != null)
            {
                var tip = item.Bot.Server != null
                    ? $"位于服务器 {item.Bot.Server}"
                    : "在 Orca 中打开 Bot 对话";
                var botBtn = new Button
                {
                    Content = chipRow,
                    Classes = { "bot-chip" },
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTip.SetTip(botBtn, tip);
                botBtn.Click += async (_, _) => await Run(async () => Notify(await Bridge.OpenAsync(item, true)));
                controls.Add(botBtn);
            }
            else
            {
                var chipBorder = new Border
                {
                    Background = Paint("BgControl"),
                    CornerRadius = new CornerRadius(999),
                    Padding = new Thickness(7, 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = chipRow
                };
                ToolTip.SetTip(chipBorder, botName);
                controls.Add(chipBorder);
            }
        }

        return controls;
    }

    private Button BuildChatLink(Todo item, string label, string tip, bool openChat, bool muted = false)
    {
        var content = Row(6);
        content.Children.Add(Icons.Create(AppIconKind.MessageSquare, 12.5, Paint("InkMuted")));
        var text = Label(label, muted ? "InkMuted" : "InkSecondary", 12);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxLines = 1;
        text.MaxWidth = IsDrawerMode ? 240 : 480;
        content.Children.Add(text);
        content.Children.Add(Icons.Create(AppIconKind.ArrowUpRight, 11.5, Paint("InkMuted")));

        var btn = new Button
        {
            Content = content,
            Classes = { "orca-strip" },
            HorizontalAlignment = HorizontalAlignment.Left,
            Opacity = muted ? 0.85 : 1.0
        };
        ToolTip.SetTip(btn, tip);
        btn.Click += async (_, _) => await Run(async () => Notify(await Bridge.OpenAsync(item, openChat)));
        return btn;
    }

    private static string ItemStatusLabel(string? status, string? fallback = null) => status switch
    {
        "needs_you" => "需我决策",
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
        var toneInk = needs ? "AmberInk" : inProgress ? "BlueInk" : "InkSecondary";
        var toneBg = needs ? "AmberBg" : inProgress ? "BlueBg" : "BgControl";
        var toneBorder = needs ? "AmberBorder" : inProgress ? "BlueBorder" : "BorderLine";
        var statusText = ItemStatusLabel(link.Status);

        var pillContent = Row(5);
        if (needs)
        {
            pillContent.Children.Add(new Ellipse
            {
                Width = 6, Height = 6, Fill = Paint("AmberInk"),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        var pillLabel = Label(statusText, toneInk, 11);
        pillLabel.FontWeight = needs ? FontWeight.SemiBold : FontWeight.Medium;
        pillContent.Children.Add(pillLabel);

        var pill = new Border
        {
            Background = Paint(toneBg),
            BorderBrush = Paint(toneBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(7, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = pillContent
        };

        var summaryText = (link.Summary ?? link.Title ?? $"{link.BotName} #{link.ItemNumber}").ReplaceLineEndings(" ");

        var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto") };
        grid.Children.Add(pill);

        var brief = Label(summaryText, "InkSecondary", 12);
        brief.TextTrimming = TextTrimming.CharacterEllipsis;
        brief.MaxLines = 1;
        brief.Margin = new Thickness(8, 0, 6, 0);
        Grid.SetColumn(brief, 1);
        grid.Children.Add(brief);

        var arrow = Icons.Create(AppIconKind.ArrowUpRight, 11.5, Paint("InkMuted"));
        Grid.SetColumn(arrow, 2);
        grid.Children.Add(arrow);

        var button = new Button
        {
            Content = grid,
            Classes = { "orca-strip" },
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        if (needs) button.Classes.Add("needs-you-strip");
        button.Click += async (_, _) => await Run(async () =>
        {
            Notify(await Bridge.OpenAsync(item, false));
            await vm.RefreshAsync();
        });

        ToolTip.SetTip(button, LazyItemTooltipPlaceholder);
        ToolTip.SetPlacement(button, PlacementMode.BottomEdgeAlignedLeft);
        ToolTip.SetVerticalOffset(button, 6);
        void OnToolTipOpening(object? sender, CancelRoutedEventArgs _)
        {
            if (ReferenceEquals(ToolTip.GetTip(button), LazyItemTooltipPlaceholder))
                ToolTip.SetTip(button, BuildItemTooltip(link, statusText, toneInk));
            ToolTip.RemoveToolTipOpeningHandler(button, OnToolTipOpening);
        }
        ToolTip.AddToolTipOpeningHandler(button, OnToolTipOpening);
        return button;
    }

    internal static Control BuildItemTooltip(BotItemLink link, string statusText, string toneInk)
    {
        bool needs = link.Status == "needs_you";
        var panel = new StackPanel { Spacing = 8, MaxWidth = 326, Margin = new Thickness(2, 4) };

        var headerLeft = Label(
            needs ? $"需你决策 · {link.BotName} #{link.ItemNumber}"
                  : $"{statusText} · {link.BotName} #{link.ItemNumber}",
            toneInk, 11.5);
        headerLeft.FontWeight = FontWeight.SemiBold;
        var headerRight = Label(needs ? "Needs you" : statusText, toneInk, 11);
        headerRight.FontWeight = FontWeight.SemiBold;
        panel.Children.Add(Between(headerLeft, headerRight));

        var (questionText, options) = ParseDetailOptions(link.Detail);
        if (string.IsNullOrWhiteSpace(questionText))
            questionText = !string.IsNullOrWhiteSpace(link.Summary) ? link.Summary.Trim() : link.Title?.Trim() ?? "";

        if (!string.IsNullOrWhiteSpace(questionText))
        {
            var body = Label(questionText, "ToolTipInk", 12.5);
            body.TextWrapping = TextWrapping.Wrap;
            body.LineHeight = 19;
            panel.Children.Add(body);
        }

        if (options.Count > 0)
        {
            var optsStack = new StackPanel { Spacing = 5 };
            foreach (var opt in options)
            {
                bool rec = opt.Contains("推荐", StringComparison.Ordinal);
                var displayOpt = rec
                    ? Regex.Replace(opt, @"\s*[（(]推荐[）)]\s*$", "")
                    : opt;
                var optText = Label(displayOpt, rec ? "ToolTipInk" : "ToolTipMutedInk", 11.5);
                optText.TextWrapping = TextWrapping.Wrap;
                Control rowChild = optText;
                if (rec)
                {
                    var badge = Label("推荐", "AmberInk", 10.5);
                    badge.FontWeight = FontWeight.SemiBold;
                    badge.Margin = new Thickness(8, 0, 0, 0);
                    rowChild = Between(optText, badge);
                }
                optsStack.Children.Add(new Border
                {
                    Background = Paint("ToolTipCardSurface"),
                    BorderBrush = Paint(rec ? "AmberBorder" : "BorderLine"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(9, 6),
                    Child = rowChild
                });
            }
            panel.Children.Add(new ScrollViewer
            {
                MaxHeight = 220,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = optsStack
            });
        }

        panel.Children.Add(new Border
        {
            Height = 1,
            Background = Paint("BorderLine"),
            Margin = new Thickness(0, 1, 0, 0)
        });
        var footText = needs
            ? $"点击直接切回当前 Orca 窗口回复 · {link.BotName} · Item #{link.ItemNumber}"
            : $"{link.BotName} · Item #{link.ItemNumber} · 点击在 Orca 中打开";
        panel.Children.Add(Label(footText, "ToolTipMutedInk", 11));
        return panel;
    }

    private static (string Question, List<string> Options) ParseDetailOptions(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return ("", []);
        var lines = detail.ReplaceLineEndings("\n").Split('\n');
        var prose = new List<string>();
        var options = new List<string>();
        foreach (var raw in lines)
        {
            var trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            if (OptionLinePattern.IsMatch(trimmed)) options.Add(trimmed);
            else if (options.Count == 0) prose.Add(trimmed);
            else options[^1] += " " + trimmed;
        }
        return (string.Join("\n", prose), options);
    }
}
