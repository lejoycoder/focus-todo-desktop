using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using FocusTodo.Core;
using FocusTodo.Orca;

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
            var openCombo = Dialog.GetVisualDescendants().OfType<ComboBox>()
                .FirstOrDefault(c => c.IsDropDownOpen);
            if (openCombo != null)
            {
                openCombo.IsDropDownOpen = false;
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
        download?.Cancel();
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
        AppIconKind icon,
        Control content,
        string accept,
        Func<Task> action,
        Control? focus = null,
        bool wide = false,
        Control? footerLeft = null,
        AppIconKind? acceptIcon = null,
        bool showCancel = true)
    {
        download?.Cancel();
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

        DialogBadgeIcon.Content = BindResource(Icons.Create(icon, 18), TemplatedControl.ForegroundProperty, "AccentInk");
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
            ok = new Button
            {
                Content = accept,
                ContentTemplate = new FuncDataTemplate<string>((text, _) =>
                {
                    var row = Row(8);
                    row.HorizontalAlignment = HorizontalAlignment.Center;
                    row.VerticalAlignment = VerticalAlignment.Center;
                    row.Children.Add(Icons.Create(okIcon, 15, Brushes.White));
                    row.Children.Add(new TextBlock
                    {
                        Text = text,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    return row;
                }),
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
        var title = Label(label, "InkSecondary", 12.5);
        title.FontWeight = FontWeight.Medium;
        header.Children.Add(title);
        if (!string.IsNullOrEmpty(secondary))
            header.Children.Add(Label(secondary, "InkMuted", 11.5));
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
        private static readonly CultureInfo ZhCnCulture = CultureInfo.GetCultureInfo("zh-CN");

        public CalendarDatePicker Control { get; }

        private readonly string? initialRawValue;
        private readonly string defaultWatermark;
        private readonly Action<bool> onCalendarOpenChanged;
        private readonly Action? onChanged;
        private TextBox? innerBox;
        private Avalonia.Controls.Calendar? innerCalendar;
        private CalendarItem? innerCalendarItem;
        private Button? calendarHeaderButton;
        private Grid? calendarMonthView;
        private Grid? calendarYearView;
        private bool localizingCalendar;
        private string? invalidInput;
        private bool suppressEvents;
        private bool textEditedSinceSelection;
        private bool userEdited;
        private bool calendarOpen;

        public DatePickerField(
            string? name,
            DateOnly? initialDate,
            string? initialRawValue,
            DateOnly fallbackDisplayDate,
            string watermark,
            Action<bool> onCalendarOpenChanged,
            Action? onChanged)
        {
            this.initialRawValue = initialRawValue;
            defaultWatermark = watermark;
            this.onCalendarOpenChanged = onCalendarOpenChanged;
            this.onChanged = onChanged;

            Control = new CalendarDatePicker
            {
                Name = name,
                SelectedDateFormat = CalendarDatePickerFormat.Custom,
                CustomDateFormatString = "yyyy-MM-dd",
                FirstDayOfWeek = DayOfWeek.Monday,
                IsTodayHighlighted = true,
                Watermark = initialDate == null && !string.IsNullOrEmpty(initialRawValue)
                    ? initialRawValue
                    : watermark,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                DisplayDate = (initialDate ?? fallbackDisplayDate).ToDateTime(TimeOnly.MinValue),
                SelectedDate = initialDate?.ToDateTime(TimeOnly.MinValue)
            };

            Control.CalendarOpened += (_, _) =>
            {
                SetCalendarOpen(true);
                LocalizeCalendar();
            };
            Control.CalendarClosed += (_, _) => SetCalendarOpen(false);
            Control.DetachedFromVisualTree += (_, _) => SetCalendarOpen(false);

            Control.TemplateApplied += (_, e) =>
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
                if (e.NameScope.Find<Avalonia.Controls.Calendar>("PART_Calendar") is { } calendar)
                    AttachCalendar(calendar);
            };

            Control.DateValidationError += (_, e) =>
            {
                invalidInput = e.Text;
                textEditedSinceSelection = true;
                MarkUserEdited();
                suppressEvents = true;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => suppressEvents = false);
                this.onChanged?.Invoke();
            };

            Control.PropertyChanged += (_, e) =>
            {
                if (e.Property == CalendarDatePicker.SelectedDateProperty && !suppressEvents)
                {
                    invalidInput = null;
                    textEditedSinceSelection = false;
                    MarkUserEdited();
                    this.onChanged?.Invoke();
                }
                else if (e.Property == CalendarDatePicker.TextProperty && innerBox == null && !suppressEvents)
                {
                    HandleInnerTextChanged();
                }
            };
        }

        private void AttachCalendar(Avalonia.Controls.Calendar calendar)
        {
            if (ReferenceEquals(innerCalendar, calendar)) return;
            innerCalendar = calendar;
            calendar.DisplayDateChanged += (_, _) => LocalizeCalendar();
            calendar.DisplayModeChanged += (_, _) => LocalizeCalendar();
            calendar.TemplateApplied += (_, e) =>
            {
                if (e.NameScope.Find<CalendarItem>("PART_CalendarItem") is { } item)
                    AttachCalendarItem(item);
            };
            if (calendar.GetVisualDescendants().OfType<CalendarItem>().FirstOrDefault() is { } existing)
                AttachCalendarItem(existing);
        }

        private void AttachCalendarItem(CalendarItem item)
        {
            if (ReferenceEquals(innerCalendarItem, item)) return;
            innerCalendarItem = item;
            item.TemplateApplied += (_, e) =>
            {
                BindCalendarItemParts(
                    e.NameScope.Find<Button>("PART_HeaderButton"),
                    e.NameScope.Find<Grid>("PART_MonthView"),
                    e.NameScope.Find<Grid>("PART_YearView"));
            };
            var header = item.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "PART_HeaderButton");
            var month = item.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g => g.Name == "PART_MonthView");
            var year = item.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g => g.Name == "PART_YearView");
            if (header != null || month != null || year != null)
                BindCalendarItemParts(header, month, year);
        }

        private void BindCalendarItemParts(Button? header, Grid? monthView, Grid? yearView)
        {
            if (!ReferenceEquals(calendarHeaderButton, header))
            {
                calendarHeaderButton = header;
                if (calendarHeaderButton != null)
                {
                    calendarHeaderButton.PropertyChanged += (_, e) =>
                    {
                        if (e.Property == ContentControl.ContentProperty && !localizingCalendar)
                            LocalizeCalendar();
                    };
                }
            }
            if (!ReferenceEquals(calendarMonthView, monthView))
            {
                calendarMonthView = monthView;
                if (calendarMonthView != null)
                {
                    foreach (var child in calendarMonthView.Children)
                    {
                        if (Grid.GetRow(child) != 0) continue;
                        child.PropertyChanged += (_, e) =>
                        {
                            if (e.Property == StyledElement.DataContextProperty && !localizingCalendar)
                                LocalizeDayTitle(child);
                        };
                    }
                }
            }
            if (!ReferenceEquals(calendarYearView, yearView))
            {
                calendarYearView = yearView;
                if (calendarYearView != null)
                {
                    foreach (var button in calendarYearView.Children.OfType<CalendarButton>())
                    {
                        button.PropertyChanged += (_, e) =>
                        {
                            if (e.Property == ContentControl.ContentProperty && !localizingCalendar)
                                LocalizeYearButton(button);
                        };
                    }
                }
            }
            LocalizeCalendar();
        }

        private void LocalizeCalendar()
        {
            if (localizingCalendar || innerCalendar == null) return;
            localizingCalendar = true;
            try
            {
                var format = ZhCnCulture.DateTimeFormat;
                if (calendarMonthView != null)
                {
                    int firstDay = (int)innerCalendar.FirstDayOfWeek;
                    foreach (var child in calendarMonthView.Children)
                    {
                        if (Grid.GetRow(child) != 0) continue;
                        ApplyDayTitle(child, format, firstDay);
                    }
                }

                if (calendarHeaderButton != null && innerCalendar.DisplayMode == CalendarMode.Month)
                {
                    var expectedHeader = innerCalendar.DisplayDate.ToString(format.YearMonthPattern, ZhCnCulture);
                    if (!Equals(calendarHeaderButton.Content, expectedHeader))
                        calendarHeaderButton.Content = expectedHeader;
                }

                if (calendarYearView != null && innerCalendar.DisplayMode == CalendarMode.Year)
                {
                    foreach (var child in calendarYearView.Children.OfType<CalendarButton>())
                        ApplyYearButton(child, format);
                }
            }
            finally
            {
                localizingCalendar = false;
            }
        }

        private void LocalizeDayTitle(Control child)
        {
            if (localizingCalendar || innerCalendar == null) return;
            localizingCalendar = true;
            try
            {
                ApplyDayTitle(child, ZhCnCulture.DateTimeFormat, (int)innerCalendar.FirstDayOfWeek);
            }
            finally
            {
                localizingCalendar = false;
            }
        }

        private void LocalizeYearButton(CalendarButton button)
        {
            if (localizingCalendar || innerCalendar?.DisplayMode != CalendarMode.Year) return;
            localizingCalendar = true;
            try
            {
                ApplyYearButton(button, ZhCnCulture.DateTimeFormat);
            }
            finally
            {
                localizingCalendar = false;
            }
        }

        private static void ApplyDayTitle(Control child, DateTimeFormatInfo format, int firstDay)
        {
            int col = Grid.GetColumn(child);
            if (col is >= 0 and < 7)
            {
                var dayName = format.ShortestDayNames[(col + firstDay) % 7];
                if (!Equals(child.DataContext, dayName))
                    child.DataContext = dayName;
            }
        }

        private static void ApplyYearButton(CalendarButton button, DateTimeFormatInfo format)
        {
            int index = Grid.GetRow(button) * 4 + Grid.GetColumn(button);
            if (index is >= 0 and < 12)
            {
                var monthLabel = format.AbbreviatedMonthNames[index];
                if (!Equals(button.Content, monthLabel))
                    button.Content = monthLabel;
            }
        }

        private void SetCalendarOpen(bool open)
        {
            if (open == calendarOpen) return;
            calendarOpen = open;
            onCalendarOpenChanged(open);
        }

        private void MarkUserEdited()
        {
            if (userEdited) return;
            userEdited = true;
            Control.Watermark = defaultWatermark;
        }

        private void HandleInnerTextChanged()
        {
            if (suppressEvents) return;
            var raw = innerBox?.Text ?? Control.Text;
            var normalizedRaw = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
            var formattedSelected = Control.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!string.Equals(normalizedRaw, formattedSelected, StringComparison.Ordinal))
            {
                textEditedSinceSelection = true;
                MarkUserEdited();
            }

            if (string.IsNullOrWhiteSpace(raw) || TryParseStrictDate(raw, out _))
                invalidInput = null;
            else
                invalidInput = raw;
            onChanged?.Invoke();
        }

        public DateOnly? CurrentDate()
        {
            if (!string.IsNullOrWhiteSpace(invalidInput)) return null;
            if (textEditedSinceSelection)
            {
                var raw = innerBox?.Text ?? Control.Text;
                return TryParseStrictDate(raw, out var typed) ? typed : null;
            }
            if (Control.SelectedDate is DateTime dt) return DateOnly.FromDateTime(dt);
            return TryParseStrictDate(innerBox?.Text ?? Control.Text, out var parsed) ? parsed : null;
        }

        public bool HasAnyInput() =>
            Control.SelectedDate != null ||
            !string.IsNullOrWhiteSpace(innerBox?.Text ?? Control.Text) ||
            !string.IsNullOrWhiteSpace(invalidInput) ||
            (!userEdited && !string.IsNullOrEmpty(initialRawValue));

        public void SetDate(DateOnly? date)
        {
            invalidInput = null;
            textEditedSinceSelection = false;
            MarkUserEdited();
            suppressEvents = true;
            try
            {
                if (date is { } d)
                {
                    var dt = d.ToDateTime(TimeOnly.MinValue);
                    var formatted = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    Control.DisplayDate = dt;
                    Control.SelectedDate = dt;
                    if (innerBox != null)
                    {
                        Control.Text = formatted;
                        innerBox.Text = formatted;
                    }
                }
                else
                {
                    Control.SelectedDate = null;
                    if (innerBox != null)
                    {
                        Control.Text = "";
                        innerBox.Text = "";
                    }
                }
            }
            finally
            {
                suppressEvents = false;
            }
            onChanged?.Invoke();
        }

        public DateOnly? ResolveDate()
        {
            if (!string.IsNullOrWhiteSpace(invalidInput))
                throw new ArgumentException("请使用 YYYY-MM-DD 日期格式");
            if (textEditedSinceSelection)
                return ParseDate(innerBox?.Text ?? Control.Text);
            if (Control.SelectedDate is DateTime dt)
                return DateOnly.FromDateTime(dt);
            return ParseDate(innerBox?.Text ?? Control.Text);
        }

        public string? ResolveRawDue()
        {
            if (!userEdited && string.IsNullOrWhiteSpace(invalidInput))
                return initialRawValue;
            return ResolveDate()?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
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

    private void OnDatePickerCalendarOpenChanged(bool open)
    {
        openMenus = open ? openMenus + 1 : Math.Max(0, openMenus - 1);
        Interaction(false);
    }

    private DatePickerField CreateDatePicker(string? name, DateOnly? initial, string watermark, Action? onChanged = null) =>
        new(name, initial, initial?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), vm.TodayDate, watermark,
            OnDatePickerCalendarOpenChanged, onChanged);

    private DatePickerField CreateDatePicker(string? name, string? initialRawDue, string watermark, Action? onChanged = null)
    {
        DateOnly? initial = TryParseStrictDate(initialRawDue, out var parsed) ? parsed : null;
        return new(name, initial, initialRawDue, vm.TodayDate, watermark, OnDatePickerCalendarOpenChanged, onChanged);
    }

    internal static AvailableBot[] DeduplicateOnlineBots(IEnumerable<AvailableBot> bots)
    {
        var seen = new HashSet<(string Server, string Identity)>();
        var result = new List<AvailableBot>();
        foreach (var entry in bots)
        {
            if (MainViewModel.NormalizeBotRef(entry.Bot) is not { } normalized) continue;
            var serverKey = (normalized.Server ?? "").ToLowerInvariant();
            var idKey = normalized.Id != null
                ? "id:" + normalized.Id
                : "name:" + normalized.Name.ToLowerInvariant();
            if (seen.Add((serverKey, idKey)))
                result.Add(entry with { Bot = normalized });
        }
        return result.ToArray();
    }

    internal static bool MatchesBotRef(BotRef candidate, BotRef target)
    {
        var candServer = MainViewModel.NormalizeOptional(candidate.Server);
        var targetServer = MainViewModel.NormalizeOptional(target.Server);
        if (!string.Equals(candServer, targetServer, StringComparison.OrdinalIgnoreCase))
            return false;
        var targetId = MainViewModel.NormalizeOptional(target.Id);
        if (targetId != null)
            return string.Equals(MainViewModel.NormalizeOptional(candidate.Id), targetId, StringComparison.Ordinal);
        return string.Equals(candidate.Name.Trim(), target.Name.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSameBotOption(BotRef a, BotRef b) =>
        MatchesBotRef(a, b) || MatchesBotRef(b, a);

    internal static string FormatOnlineBotLabel(AvailableBot entry)
    {
        var server = MainViewModel.NormalizeOptional(entry.Bot.Server);
        var suffix = server == null ? " · 本机" : $" · {server}";
        var paused = entry.Paused ? "（暂停）" : "";
        return $"{entry.Bot.Name.Trim()}{suffix}{paused}";
    }

    internal static string FormatLocalBotLabel(BotRef bot)
    {
        var server = MainViewModel.NormalizeOptional(bot.Server);
        return server == null ? bot.Name.Trim() : $"{bot.Name.Trim()} · {server}";
    }

    private static string FormatPreservedBotLabel(BotRef bot, bool listResolved)
    {
        var baseLabel = FormatLocalBotLabel(bot);
        return listResolved ? $"{baseLabel}（已保存 · 未在当前列表中）" : baseLabel;
    }

    private sealed record EditBotOption(
        BotRef? Bot,
        string Label,
        bool IsPreserved = false,
        bool RepresentsOriginal = false)
    {
        public static readonly EditBotOption None = new(null, "不绑 Bot");
        public override string ToString() => Label;
    }

    private static BotRef? ResolveEditedBot(Todo? item, bool userChangedBot, EditBotOption? chosen)
    {
        if (item == null) return chosen?.Bot;
        if (!userChangedBot || chosen == null) return item.Bot;
        if (chosen.Bot == null) return null;
        if (chosen.RepresentsOriginal || chosen.IsPreserved) return item.Bot;
        return chosen.Bot;
    }

    private Control BuildEditBotOptionView(EditBotOption option)
    {
        var grid = new Grid { ColumnDefinitions = new("Auto,*"), VerticalAlignment = VerticalAlignment.Center };
        if (option.Bot != null)
        {
            var dot = BotDot(option.Bot.Name, 7);
            dot.Margin = new Thickness(0, 0, 7, 0);
            grid.Children.Add(dot);
        }
        var text = Label(option.Label, option.Bot == null ? "InkMuted" : "InkPrimary", 12.5);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxLines = 1;
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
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
        var priority = CreatePriorityComboBox("PriorityChoice", item?.Priority, includeAll: false);
        var originalTags = string.Join(", ", item?.Tags ?? []);
        var tags = new TextBox { Name = "Tags", Watermark = "多个标签以逗号分隔", Text = originalTags };

        BotRef? initialBotTarget = item?.Bot ?? (item == null ? vm.QuickAddBotRef : null);
        bool hasSavedOriginalBot = item?.Bot != null;
        bool userChangedBot = false;
        bool suppressBotSelection = false;

        var botCombo = new ComboBox
        {
            Name = "BotChoice",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<EditBotOption>((option, _) =>
                option == null ? new Panel() : BuildEditBotOptionView(option))
        };
        botCombo.SelectionChanged += (_, _) =>
        {
            ToolTip.SetTip(botCombo, (botCombo.SelectedItem as EditBotOption)?.Label);
            if (suppressBotSelection) return;
            userChangedBot = true;
        };

        var botStatusHint = Label("", "InkMuted", 11.5);
        botStatusHint.Name = "BotStatusHint";
        botStatusHint.TextWrapping = TextWrapping.Wrap;
        botStatusHint.IsVisible = false;

        void ApplyBotOptions(EditBotOption[] options, int selectedIndex, string? statusText)
        {
            suppressBotSelection = true;
            try
            {
                botCombo.ItemsSource = options;
                botCombo.SelectedIndex = Math.Clamp(selectedIndex, 0, Math.Max(0, options.Length - 1));
            ToolTip.SetTip(botCombo, (botCombo.SelectedItem as EditBotOption)?.Label);
            }
            finally
            {
                suppressBotSelection = false;
            }
            botStatusHint.Text = statusText ?? "";
            botStatusHint.IsVisible = !string.IsNullOrEmpty(statusText);
        }

        static bool DeduplicatesLocalBot(EditBotOption existing, BotRef localBot)
        {
            if (existing.Bot == null) return false;
            if (existing.IsPreserved &&
                MainViewModel.NormalizeOptional(existing.Bot.Id) == null &&
                MainViewModel.NormalizeOptional(localBot.Id) != null)
                return false;
            return IsSameBotOption(existing.Bot, localBot);
        }

        void AppendLocalBotOptions(List<EditBotOption> options)
        {
            foreach (var localBot in vm.LocalActiveBotCandidates())
            {
                if (options.Any(o => DeduplicatesLocalBot(o, localBot)))
                    continue;
                options.Add(new EditBotOption(localBot, FormatLocalBotLabel(localBot)));
            }
        }

        List<EditBotOption> BuildFallbackOptions(bool listResolved, out int defaultIndex)
        {
            var options = new List<EditBotOption> { EditBotOption.None };
            defaultIndex = 0;
            if (initialBotTarget != null)
            {
                if (hasSavedOriginalBot)
                {
                    options.Add(new EditBotOption(
                        item!.Bot,
                        FormatPreservedBotLabel(item.Bot!, listResolved),
                        IsPreserved: true,
                        RepresentsOriginal: true));
                }
                else
                {
                    options.Add(new EditBotOption(initialBotTarget, FormatLocalBotLabel(initialBotTarget)));
                }
                defaultIndex = 1;
            }
            AppendLocalBotOptions(options);
            return options;
        }

        List<EditBotOption> BuildOnlineOptions(AvailableBot[] rawOnline, out int defaultIndex, out string? statusHint)
        {
            var deduped = DeduplicateOnlineBots(rawOnline);
            var options = new List<EditBotOption> { EditBotOption.None };
            defaultIndex = 0;
            statusHint = null;
            int matchedIndex = -1;
            foreach (var entry in deduped)
            {
                options.Add(new EditBotOption(entry.Bot, FormatOnlineBotLabel(entry)));
                if (matchedIndex < 0 && initialBotTarget != null && MatchesBotRef(entry.Bot, initialBotTarget))
                    matchedIndex = options.Count - 1;
            }
            if (initialBotTarget != null)
            {
                if (matchedIndex >= 0)
                {
                    if (hasSavedOriginalBot)
                        options[matchedIndex] = options[matchedIndex] with { RepresentsOriginal = true };
                    defaultIndex = matchedIndex;
                }
                else if (hasSavedOriginalBot)
                {
                    options.Insert(1, new EditBotOption(
                        item!.Bot,
                        FormatPreservedBotLabel(item.Bot!, listResolved: true),
                        IsPreserved: true,
                        RepresentsOriginal: true));
                    defaultIndex = 1;
                    statusHint = "已保存的 Bot 不在当前 Orca 列表中，未改选将保留原绑定";
                }
                else
                {
                    options.Insert(1, new EditBotOption(initialBotTarget, FormatLocalBotLabel(initialBotTarget)));
                    defaultIndex = 1;
                }
            }
            AppendLocalBotOptions(options);
            return options;
        }

        int ResolveSelectionIndex(List<EditBotOption> options, EditBotOption? userSelection, int defaultIndex)
        {
            if (userSelection == null) return defaultIndex;
            if (userSelection.Bot == null) return 0;
            if (userSelection.IsPreserved)
            {
                int preservedIdx = options.FindIndex(o => o.IsPreserved);
                if (preservedIdx >= 0) return preservedIdx;
            }
            int matchedIdx = options.FindIndex(o =>
                o.Bot != null &&
                (userSelection.IsPreserved || !o.IsPreserved) &&
                MatchesBotRef(o.Bot, userSelection.Bot));
            if (matchedIdx >= 0) return matchedIdx;
            options.Add(userSelection);
            return options.Count - 1;
        }

        Task<AvailableBot[]>? pendingBotsLoad = null;
        if (vm.Bridge == null)
        {
            var fallback = BuildFallbackOptions(listResolved: true, out var fallbackIdx);
            ApplyBotOptions(fallback.ToArray(), fallbackIdx, "离线模式，显示已有候选");
        }
        else
        {
            var loadTask = vm.Bridge.Catalog.BotsAsync();
            if (loadTask.IsCompletedSuccessfully)
            {
                var online = BuildOnlineOptions(loadTask.Result, out var onlineIdx, out var onlineHint);
                ApplyBotOptions(online.ToArray(), onlineIdx, onlineHint);
            }
            else
            {
                var initial = BuildFallbackOptions(listResolved: false, out var initialIdx);
                ApplyBotOptions(initial.ToArray(), initialIdx, "正在刷新 Orca Bot 列表…");
                pendingBotsLoad = loadTask;
            }
        }

        var today = vm.TodayDate;
        var tomorrow = today.AddDays(1);
        var nextMonday = NextMonday(today);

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

        dueField = CreateDatePicker("Due", item?.Due, "选择或输入 YYYY-MM-DD", UpdateDuePresetStates);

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
        var botField = LabeledField("绑定 Bot", new StackPanel { Spacing = 4, Children = { botCombo, botStatusHint } });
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
            item == null ? AppIconKind.Plus : AppIconKind.Pencil,
            form,
            "保存",
            async () =>
            {
                if (string.IsNullOrWhiteSpace(input.Text)) throw new ArgumentException("请输入待办内容");
                var resolvedDue = dueField.ResolveRawDue();
                var resolvedBot = ResolveEditedBot(item, userChangedBot, botCombo.SelectedItem as EditBotOption);

                var edited = (item ?? new Todo(Guid.NewGuid().ToString("N"), "", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) with
                {
                    Text = input.Text == item?.Text ? item.Text : input.Text.Trim(),
                    List = lists[list.SelectedIndex].Id,
                    Tags = tags.Text == originalTags ? item?.Tags : SplitTags(tags.Text),
                    Due = resolvedDue == item?.Due ? item?.Due : resolvedDue,
                    Priority = (priority.SelectedItem as PriorityOption)?.Value is string pVal && pVal != "none" ? pVal : null,
                    Bot = resolvedBot
                };
                if (item == null)
                {
                    await vm.AddAsync(edited);
                    OnInteractiveTodoAdded(edited.Id);
                }
                else await vm.UpdateAsync(item, edited);
            },
            focus: input,
            wide: true,
            footerLeft: shortcutHint);
        editor = input;

        if (pendingBotsLoad != null)
        {
            var version = dialogVersion;
            _ = Run(async () =>
            {
                try
                {
                    var loaded = await pendingBotsLoad;
                    if (version != dialogVersion) return;
                    var currentSelection = botCombo.SelectedItem as EditBotOption;
                    var onlineOptions = BuildOnlineOptions(loaded, out var defaultIdx, out var onlineHint);
                    var finalIdx = ResolveSelectionIndex(onlineOptions, userChangedBot ? currentSelection : null, defaultIdx);
                    ApplyBotOptions(onlineOptions.ToArray(), finalIdx, onlineHint);
                }
                catch (OperationCanceledException) when (vm.Shutdown.IsCancellationRequested) { }
                catch
                {
                    if (version != dialogVersion) return;
                    var currentSelection = botCombo.SelectedItem as EditBotOption;
                    var fallbackOptions = BuildFallbackOptions(listResolved: true, out var defaultIdx);
                    var finalIdx = ResolveSelectionIndex(fallbackOptions, userChangedBot ? currentSelection : null, defaultIdx);
                    ApplyBotOptions(fallbackOptions.ToArray(), finalIdx, "未能刷新 Orca Bot 列表，显示已有候选");
                }
            });
        }
    }
}
