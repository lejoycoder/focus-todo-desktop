using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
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
            else if (e.Key == Key.Escape)
            {
                var openInlinePicker = this.GetVisualDescendants().OfType<CalendarDatePicker>()
                    .FirstOrDefault(p => p.IsDropDownOpen);
                if (openInlinePicker != null)
                {
                    openInlinePicker.IsDropDownOpen = false;
                    e.Handled = true;
                }
                else if (!string.IsNullOrEmpty(vm.Query.Search))
                {
                    ApplySearchText("", fromDesktop: !IsDrawerMode);
                    DrawerSearchBorder.IsVisible = false;
                    e.Handled = true;
                }
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            var openPicker = Dialog.GetVisualDescendants().OfType<CalendarDatePicker>()
                .FirstOrDefault(p => p.IsDropDownOpen);
            if (openPicker != null)
            {
                openPicker.IsDropDownOpen = false;
                e.Handled = true;
                return;
            }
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

    internal static DateOnly NextMonday(DateOnly today)
    {
        int offset = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        return today.AddDays(offset == 0 ? 7 : offset);
    }

    private sealed class DatePickerField
    {
        public CalendarDatePicker Control { get; }
        private readonly Func<DateOnly?> resolve;
        private readonly Action<DateOnly?> setDate;
        private readonly Func<DateOnly?> currentDate;
        private readonly Func<bool> hasAnyInput;

        public DatePickerField(
            CalendarDatePicker control,
            Func<DateOnly?> resolve,
            Action<DateOnly?> setDate,
            Func<DateOnly?> currentDate,
            Func<bool> hasAnyInput)
        {
            Control = control;
            this.resolve = resolve;
            this.setDate = setDate;
            this.currentDate = currentDate;
            this.hasAnyInput = hasAnyInput;
        }

        public DateOnly? ResolveDate() => resolve();
        public void SetDate(DateOnly? date) => setDate(date);
        public DateOnly? CurrentDate() => currentDate();
        public bool HasAnyInput() => hasAnyInput();
    }

    private static bool TryParseStrictDate(string? value, out DateOnly date)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            date = default;
            return false;
        }
        return DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private DatePickerField CreateDatePicker(string? name, DateOnly? initial, string watermark, Action? onChanged = null)
    {
        var picker = new CalendarDatePicker
        {
            Name = name,
            SelectedDateFormat = CalendarDatePickerFormat.Custom,
            CustomDateFormatString = "yyyy-MM-dd",
            FirstDayOfWeek = DayOfWeek.Monday,
            IsTodayHighlighted = true,
            Watermark = watermark,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            DisplayDate = (initial ?? vm.TodayDate).ToDateTime(TimeOnly.MinValue),
            SelectedDate = initial?.ToDateTime(TimeOnly.MinValue)
        };

        bool calendarOpen = false;
        void SetCalendarOpen(bool open)
        {
            if (open == calendarOpen) return;
            calendarOpen = open;
            openMenus = open ? openMenus + 1 : Math.Max(0, openMenus - 1);
            Interaction(false);
        }

        picker.CalendarOpened += (_, _) => SetCalendarOpen(true);
        picker.CalendarClosed += (_, _) => SetCalendarOpen(false);
        picker.DetachedFromVisualTree += (_, _) => SetCalendarOpen(false);

        TextBox? innerBox = null;
        string? invalidInput = null;
        bool suppressInvalidClear = false;
        bool textEditedSinceSelection = false;

        void HandleInnerTextChanged()
        {
            if (suppressInvalidClear) return;
            var raw = innerBox?.Text ?? picker.Text;
            var formattedSelected = picker.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!string.Equals(raw?.Trim(), formattedSelected, StringComparison.Ordinal))
                textEditedSinceSelection = true;

            if (string.IsNullOrWhiteSpace(raw) || TryParseStrictDate(raw, out _))
                invalidInput = null;
            else
                invalidInput = raw;
            onChanged?.Invoke();
        }

        picker.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<Popup>("PART_Popup") is { } popup)
            {
                popup.PlacementConstraintAdjustment =
                    PopupPositionerConstraintAdjustment.SlideX |
                    PopupPositionerConstraintAdjustment.FlipY |
                    PopupPositionerConstraintAdjustment.SlideY;
            }
            if (e.NameScope.Find<TextBox>("PART_TextBox") is { } tb)
            {
                innerBox = tb;
                tb.TextChanged += (_, _) => HandleInnerTextChanged();
            }
        };

        picker.DateValidationError += (_, e) =>
        {
            invalidInput = e.Text;
            textEditedSinceSelection = true;
            suppressInvalidClear = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => suppressInvalidClear = false);
            onChanged?.Invoke();
        };

        picker.PropertyChanged += (_, e) =>
        {
            if (e.Property == CalendarDatePicker.SelectedDateProperty && !suppressInvalidClear)
            {
                invalidInput = null;
                textEditedSinceSelection = false;
                onChanged?.Invoke();
            }
            else if (e.Property == CalendarDatePicker.TextProperty && innerBox == null && !suppressInvalidClear)
            {
                HandleInnerTextChanged();
            }
        };

        DateOnly? CurrentDate()
        {
            if (!string.IsNullOrWhiteSpace(invalidInput)) return null;
            if (textEditedSinceSelection)
            {
                var raw = innerBox?.Text ?? picker.Text;
                return TryParseStrictDate(raw, out var typed) ? typed : null;
            }
            if (picker.SelectedDate is DateTime dt) return DateOnly.FromDateTime(dt);
            return TryParseStrictDate(innerBox?.Text ?? picker.Text, out var parsed) ? parsed : null;
        }

        bool HasAnyInput() =>
            picker.SelectedDate != null ||
            !string.IsNullOrWhiteSpace(innerBox?.Text ?? picker.Text) ||
            !string.IsNullOrWhiteSpace(invalidInput);

        void SetDate(DateOnly? date)
        {
            invalidInput = null;
            textEditedSinceSelection = false;
            suppressInvalidClear = true;
            try
            {
                if (date is { } d)
                {
                    var dt = d.ToDateTime(TimeOnly.MinValue);
                    var formatted = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    picker.DisplayDate = dt;
                    picker.SelectedDate = dt;
                    if (innerBox != null)
                    {
                        picker.Text = formatted;
                        innerBox.Text = formatted;
                    }
                }
                else
                {
                    picker.SelectedDate = null;
                    if (innerBox != null)
                    {
                        picker.Text = "";
                        innerBox.Text = "";
                    }
                }
            }
            finally
            {
                suppressInvalidClear = false;
            }
            onChanged?.Invoke();
        }

        DateOnly? ResolveDate()
        {
            if (!string.IsNullOrWhiteSpace(invalidInput))
                throw new ArgumentException("请使用 YYYY-MM-DD 日期格式");
            if (textEditedSinceSelection)
                return ParseDate(innerBox?.Text ?? picker.Text);
            if (picker.SelectedDate is DateTime dt)
                return DateOnly.FromDateTime(dt);
            return ParseDate(innerBox?.Text ?? picker.Text);
        }

        return new DatePickerField(picker, ResolveDate, SetDate, CurrentDate, HasAnyInput);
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
            MinHeight = 124,
            MaxHeight = 260
        };
        var lists = vm.Store.Lists.ToArray();
        var listIndex = Array.FindIndex(lists, l => l.Id == (item == null ? vm.CurrentList : item.List ?? "default"));
        var list = Choice(lists.Select(l => l.Title).ToArray(), listIndex < 0 ? 0 : listIndex);
        var priority = Choice(PriorityLabels, Array.IndexOf(Priorities, item?.Priority ?? "none"));
        var originalTags = string.Join(", ", item?.Tags ?? []);
        var tags = new TextBox { Name = "Tags", Watermark = "多个标签以逗号分隔", Text = originalTags };
        var bot = new TextBox { Name = "BotName", Watermark = "可选，输入 Bot 名称", Text = item?.Bot?.Name };

        var today = vm.TodayDate;
        var tomorrow = today.AddDays(1);
        var nextMonday = NextMonday(today);
        DateOnly? initialDue = TryParseStrictDate(item?.Due, out var parsedInitial) ? parsedInitial : null;

        Button dueTodayBtn = null!, dueTomorrowBtn = null!, dueNextMonBtn = null!, dueClearBtn = null!;
        DatePickerField dueField = null!;

        void UpdateDuePresetStates()
        {
            if (dueTodayBtn == null || dueField == null) return;
            var current = dueField.CurrentDate();
            dueTodayBtn.Classes.Set("active", current == today);
            dueTomorrowBtn.Classes.Set("active", current == tomorrow);
            dueNextMonBtn.Classes.Set("active", current == nextMonday);
            dueClearBtn.IsEnabled = dueField.HasAnyInput();
        }

        dueField = CreateDatePicker("Due", initialDue, "选择或输入 YYYY-MM-DD", UpdateDuePresetStates);

        Button PresetButton(string name, string label, DateOnly? target, bool isClear = false)
        {
            var btn = new Button
            {
                Name = name,
                Content = label,
                Classes = { "date-preset" }
            };
            if (isClear) btn.Classes.Add("clear");
            btn.Click += (_, _) =>
            {
                dueField.SetDate(target);
                dueField.Control.IsDropDownOpen = false;
            };
            return btn;
        }

        dueTodayBtn = PresetButton("DueToday", "今天", today);
        dueTomorrowBtn = PresetButton("DueTomorrow", "明天", tomorrow);
        dueNextMonBtn = PresetButton("DueNextMonday", "下周一", nextMonday);
        dueClearBtn = PresetButton("DueClear", "清除", null, isClear: true);
        ToolTip.SetTip(dueTodayBtn, today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        ToolTip.SetTip(dueTomorrowBtn, tomorrow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        ToolTip.SetTip(dueNextMonBtn, nextMonday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        ToolTip.SetTip(dueClearBtn, "清除到期日");
        UpdateDuePresetStates();

        var presetsRow = Row(6);
        presetsRow.VerticalAlignment = VerticalAlignment.Center;
        presetsRow.Children.Add(dueTodayBtn);
        presetsRow.Children.Add(dueTomorrowBtn);
        presetsRow.Children.Add(dueNextMonBtn);
        presetsRow.Children.Add(dueClearBtn);

        Control dueContent;
        if (IsDrawerMode)
        {
            dueContent = new StackPanel
            {
                Spacing = 8,
                Children = { dueField.Control, presetsRow }
            };
        }
        else
        {
            var dueRow = new Grid { ColumnDefinitions = new("*,8,Auto") };
            dueRow.Children.Add(dueField.Control);
            Grid.SetColumn(presetsRow, 2);
            dueRow.Children.Add(presetsRow);
            dueContent = dueRow;
        }

        var twoCol = new Grid { ColumnDefinitions = new("*,10,*") };
        twoCol.Children.Add(LabeledField("分类", list));
        var priField = LabeledField("优先级", priority);
        Grid.SetColumn(priField, 2);
        twoCol.Children.Add(priField);

        var tagsAndBot = new Grid { ColumnDefinitions = new("*,10,*") };
        tagsAndBot.Children.Add(LabeledField("标签", tags));
        var botField = LabeledField("绑定 Bot", bot);
        Grid.SetColumn(botField, 2);
        tagsAndBot.Children.Add(botField);

        var form = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                LabeledField("待办内容", input),
                twoCol,
                LabeledField("到期日", dueContent, "YYYY-MM-DD"),
                tagsAndBot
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
                var resolvedDue = dueField.ResolveDate()?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var name = bot.Text?.Trim();
                var edited = (item ?? new Todo(Guid.NewGuid().ToString("N"), "", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) with
                {
                    Text = input.Text == item?.Text ? item.Text : input.Text.Trim(),
                    List = lists[list.SelectedIndex].Id,
                    Tags = tags.Text == originalTags ? item?.Tags : SplitTags(tags.Text),
                    Due = resolvedDue == item?.Due ? item?.Due : resolvedDue,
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
