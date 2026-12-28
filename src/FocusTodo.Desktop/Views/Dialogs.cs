using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FocusTodo.Core;
using Lucide.Avalonia;
using Ursa.Controls;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private Func<Task>? submit;
    private bool sendDialog;
    private int dialogVersion;
    private TextBox? editor;
    private int openMenus;

    private void Interaction(bool editing) =>
        drawer.SetInteraction(editing, Overlay.IsVisible || openMenus > 0 || pickingFile);

    private void SetupModalEvents()
    {
        DialogClose.Click += (_, _) => CloseDialog();
        Overlay.PointerPressed += (_, e) =>
        {
            if (e.Source == Overlay) CloseDialog();
        };
    }

    private void HandleKey(object? sender, KeyEventArgs e)
    {
        if (!Overlay.IsVisible)
        {
            if (e.Key == Key.K && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                if (IsDrawerMode)
                {
                    DrawerSearchBorder.IsVisible = true;
                    DrawerSearch.Focus();
                }
                else
                {
                    Search.Focus();
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && !string.IsNullOrEmpty(vm.Query.Search))
            {
                ApplySearchText("", fromDesktop: !IsDrawerMode);
                DrawerSearchBorder.IsVisible = false;
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            CloseDialog();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter &&
            ((sendDialog && e.KeyModifiers == KeyModifiers.None && e.Source is TextBox) ||
             e.KeyModifiers.HasFlag(KeyModifiers.Control)))
        {
            _ = Run(SubmitAsync);
            e.Handled = true;
        }
    }

    private async Task SubmitAsync()
    {
        if (submit == null) return;
        var action = submit;
        submit = null;
        var version = dialogVersion;
        try
        {
            await action();
            if (dialogVersion == version) CloseDialog();
        }
        catch
        {
            if (dialogVersion == version) submit = action;
            throw;
        }
    }

    private void CloseDialog()
    {
        submit = null;
        editor = null;
        populatePicker = null;
        dialogVersion++;
        sendDialog = false;
        Overlay.IsVisible = false;
        Dialog.Children.Clear();
        DialogFooterLeft.Content = null;
        DialogFooterButtons.Children.Clear();
        Interaction(false);
    }

    private void ShowDialog(
        string title,
        LucideIconKind icon,
        Control content,
        string accept,
        Func<Task> action,
        Control? focus = null,
        bool wide = false,
        Control? footerLeft = null,
        LucideIconKind? acceptIcon = null,
        bool showCancel = true)
    {
        dialogVersion++;
        sendDialog = false;
        submit = action;

        bool drawerMode = IsDrawerMode;
        ModalCard.HorizontalAlignment = drawerMode ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        ModalCard.Width = drawerMode ? double.NaN : (wide ? 524 : 468);
        ModalCard.Margin = drawerMode ? new Thickness(12) : new Thickness(18);
        Dialog.Margin = drawerMode ? new Thickness(16, 14, 16, 16) : new Thickness(22, 16, 22, 20);
        DialogHeader.Margin = drawerMode ? new Thickness(16, 16, 14, 0) : new Thickness(22, 20, 18, 0);
        DialogFooterBar.Padding = drawerMode ? new Thickness(16, 12) : new Thickness(22, 14);

        DialogBadgeIcon.Content = Icons.Create(icon, 18, Paint("AccentInk"));
        DialogTitle.Text = title;

        Dialog.Children.Clear();
        Dialog.Children.Add(content);

        DialogFooterLeft.Content = footerLeft;
        DialogFooterButtons.Children.Clear();
        if (showCancel)
        {
            var cancel = ActionButton("取消", CloseDialog, "toolbar");
            cancel.MinWidth = 74;
            DialogFooterButtons.Children.Add(cancel);
        }

        Button ok;
        if (acceptIcon is { } okIcon)
        {
            ok = new IconButton
            {
                Content = accept,
                Icon = Icons.Create(okIcon, 15, Brushes.White),
                MinWidth = 86
            };
            ok.Classes.Add("primary");
            ok.Click += (_, _) => _ = Run(SubmitAsync);
        }
        else
        {
            ok = ActionButton(accept, () => _ = Run(SubmitAsync), "primary");
            ok.MinWidth = 78;
        }
        DialogFooterButtons.Children.Add(ok);

        Overlay.IsVisible = true;
        Interaction(false);
        var target = focus ?? ok;
        target.Focus();
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (Overlay.IsVisible) target.Focus();
        }, Avalonia.Threading.DispatcherPriority.Input);
    }

    private static StackPanel LabeledField(string label, Control control, string? secondary = null)
    {
        var header = Row(6);
        var title = Label(label, "InkSecondary", 13);
        title.FontWeight = FontWeight.Medium;
        header.Children.Add(title);
        if (!string.IsNullOrEmpty(secondary))
            header.Children.Add(Label(secondary, "InkMuted", 12));
        return new StackPanel { Spacing = 6, Children = { header, control } };
    }

    public void QuickAdd()
    {
        if (editor != null && Overlay.IsVisible) editor.Focus();
        else Edit(null);
    }

    private void Edit(Todo? item)
    {
        var input = new TextBox
        {
            Name = "Editor",
            Text = item?.Text,
            Watermark = "第一行作为标题，下一行可输入 Markdown 或 - [ ] 子任务",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Top,
            Padding = new Thickness(10, 9),
            MinHeight = 132,
            MaxHeight = 280
        };
        var lists = vm.Store.Lists.ToArray();
        var listIndex = Array.FindIndex(lists, l => l.Id == (item == null ? vm.CurrentList : item.List ?? "default"));
        var list = Choice(lists.Select(l => l.Title).ToArray(), listIndex < 0 ? 0 : listIndex);
        var priority = Choice(PriorityLabels, Array.IndexOf(Priorities, item?.Priority ?? "none"));
        var originalTags = string.Join(", ", item?.Tags ?? []);
        var tags = new TextBox { Name = "Tags", Watermark = "多个标签以逗号分隔", Text = originalTags };
        var due = new TextBox { Name = "Due", Watermark = "YYYY-MM-DD", Text = item?.Due };
        var bot = new TextBox { Name = "BotName", Watermark = "可选，输入 Bot 名称", Text = item?.Bot?.Name };

        var twoCol = new Grid { ColumnDefinitions = new("*,10,*") };
        twoCol.Children.Add(LabeledField("分类", list));
        var priField = LabeledField("优先级", priority);
        Grid.SetColumn(priField, 2);
        twoCol.Children.Add(priField);

        var dueAndBot = new Grid { ColumnDefinitions = new("*,10,*") };
        dueAndBot.Children.Add(LabeledField("到期日", due));
        var botField = LabeledField("绑定 Bot", bot);
        Grid.SetColumn(botField, 2);
        dueAndBot.Children.Add(botField);

        var form = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                LabeledField("待办内容", input),
                twoCol,
                LabeledField("标签", tags),
                dueAndBot
            }
        };

        var shortcutHint = Label("Ctrl + Enter 保存", "InkMuted", 12);
        ShowDialog(
            item == null ? "新建待办" : "编辑待办",
            item == null ? LucideIconKind.Plus : LucideIconKind.Pencil,
            form,
            "保存",
            async () =>
            {
                if (string.IsNullOrWhiteSpace(input.Text)) throw new ArgumentException("请输入待办内容");
                var name = bot.Text?.Trim();
                var edited = (item ?? new Todo(Guid.NewGuid().ToString("N"), "", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) with
                {
                    Text = input.Text == item?.Text ? item.Text : input.Text.Trim(),
                    List = lists[list.SelectedIndex].Id,
                    Tags = tags.Text == originalTags ? item?.Tags : SplitTags(tags.Text),
                    Due = due.Text == item?.Due ? item?.Due : ParseDate(due.Text)?.ToString("yyyy-MM-dd"),
                    Priority = priority.SelectedIndex == 4 ? null : Priorities[priority.SelectedIndex],
                    Bot = string.IsNullOrEmpty(name) ? null : name == item?.Bot?.Name ? item.Bot : new BotRef(name)
                };
                if (item == null) await vm.AddAsync(edited);
                else await vm.UpdateAsync(item, edited);
            },
            focus: input,
            wide: true,
            footerLeft: shortcutHint);
        editor = input;
    }
}
