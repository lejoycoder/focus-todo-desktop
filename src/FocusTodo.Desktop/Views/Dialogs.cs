using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FocusTodo.Core;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private Func<Task>? submit;
    private bool sendDialog;
    private int dialogVersion;
    private TextBox? editor;
    private bool menuOpen;
    private void Interaction(bool editing) => drawer.SetInteraction(editing, Overlay.IsVisible || menuOpen || pickingFile);

    private void HandleKey(object? sender, KeyEventArgs e)
    {
        if (!Overlay.IsVisible) return;
        if (e.Key == Key.Escape) CloseDialog();
        else if (e.Key == Key.Enter && (sendDialog && e.KeyModifiers == KeyModifiers.None && e.Source is TextBox || e.KeyModifiers.HasFlag(KeyModifiers.Control))) _ = Run(SubmitAsync);
        else return;
        e.Handled = true;
    }

    private async Task SubmitAsync()
    {
        if (submit == null) return;
        var action = submit;
        submit = null;
        var version = dialogVersion;
        try { await action(); if (dialogVersion == version) CloseDialog(); }
        catch { if (dialogVersion == version) submit = action; throw; }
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
        Interaction(false);
    }

    private void ShowDialog(string title, Control content, string accept, Func<Task> action, Control? focus = null)
    {
        dialogVersion++;
        sendDialog = false;
        submit = action;
        Dialog.Children.Clear();
        var heading = Label(title, size: 17);
        heading.FontWeight = FontWeight.SemiBold;
        Dialog.Children.Add(Between(heading, ActionButton("\uE711", CloseDialog, "icon", "关闭")));
        Dialog.Children.Add(content);
        var buttons = Row();
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(ActionButton("取消", CloseDialog));
        var ok = ActionButton(accept, () => _ = Run(SubmitAsync), "primary");
        buttons.Children.Add(ok);
        Dialog.Children.Add(buttons);
        Overlay.IsVisible = true;
        Interaction(false);
        (focus ?? ok).Focus();
    }

    public void QuickAdd()
    {
        if (editor != null) editor.Focus();
        else Edit(null);
    }

    private void Edit(Todo? item)
    {
        var input = new TextBox
        {
            Name = "Editor", Text = item?.Text, Watermark = "写下待办，支持 Markdown 和 - [ ] 子清单",
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140, MaxHeight = 320
        };
        var form = new StackPanel { Spacing = 10 };
        form.Children.Add(input);
        var lists = vm.Store.Lists.ToArray();
        var list = Choice(lists.Select(l => l.Title).ToArray(),
            Array.FindIndex(lists, l => l.Id == (item == null ? vm.CurrentList : item.List ?? "default")));
        var priority = Choice(PriorityLabels, Array.IndexOf(Priorities, item?.Priority ?? "none"));
        var originalTags = string.Join(", ", item?.Tags ?? []);
        var tags = new TextBox { Name = "Tags", Watermark = "标签，用逗号分隔", Text = originalTags };
        var due = new TextBox { Name = "Due", Watermark = "到期日 YYYY-MM-DD", Text = item?.Due };
        var bot = new TextBox { Name = "BotName", Watermark = "绑定 Bot 名称", Text = item?.Bot?.Name };
        form.Children.Add(Label("分类与优先级", "Muted", 12));
        form.Children.Add(Between(list, priority));
        form.Children.Add(tags);
        form.Children.Add(due);
        form.Children.Add(bot);
        form.Children.Add(Label("Ctrl + Enter 保存    ·    Esc 取消", "Muted", 12));
        ShowDialog(item == null ? "新建待办" : "编辑待办", form, "保存", async () =>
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
        }, input);
        editor = input;
    }
}
