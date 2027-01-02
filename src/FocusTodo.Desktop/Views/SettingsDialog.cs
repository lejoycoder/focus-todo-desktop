using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FocusTodo.Desktop.Platform;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    public IStartup? Startup { get; set; }
    public GlobalHotkeys? Hotkeys { get; set; }
    public string HotkeyStatus => Hotkeys?.Status ?? "未启用";

    public void ShowSettings()
    {
        var settings = vm.Settings;
        double controlWidth = IsDrawerMode ? 142 : 172;

        static TextBlock SectionHeader(string text)
        {
            var tb = Label(text, "AccentInk", 12);
            tb.FontWeight = FontWeight.SemiBold;
            tb.Margin = new Thickness(0, 4, 0, 2);
            return tb;
        }

        static Grid SettingRow(string title, Control right)
        {
            var grid = new Grid { ColumnDefinitions = new("*,Auto"), MinHeight = 36 };
            var lbl = Label(title, "InkPrimary", 13);
            lbl.TextWrapping = TextWrapping.Wrap;
            lbl.Margin = new Thickness(0, 0, 12, 0);
            grid.Children.Add(lbl);
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            return grid;
        }

        static Border DividerLine() => new()
        {
            Height = 1,
            Background = Paint("BorderLine"),
            Margin = new Thickness(0, 2)
        };

        static ToggleSwitch Switch(string name, bool isChecked, bool enabled = true) => new()
        {
            Name = name,
            IsChecked = isChecked,
            IsEnabled = enabled,
            OnContent = "",
            OffContent = "",
            MinWidth = 42
        };

        static Border KeyCap(string text) => new()
        {
            Classes = { "kbd" },
            Child = Label(text, "InkSecondary", 12)
        };

        // Section 1: 窗口与启动
        var defaultMode = new ComboBox
        {
            Name = "DefaultModeChoice",
            ItemsSource = new[] { "标准桌面窗口", "右侧抽屉" },
            SelectedIndex = settings.DefaultWindowMode == "drawer" ? 1 : 0,
            Width = controlWidth
        };
        var closeBehavior = new ComboBox
        {
            Name = "CloseBehaviorChoice",
            ItemsSource = new[] { "最小化到托盘", "直接退出" },
            SelectedIndex = settings.CloseToTray ? 0 : 1,
            Width = controlWidth
        };
        var theme = new ComboBox
        {
            Name = "ThemeChoice",
            ItemsSource = new[] { "深色", "浅色" },
            SelectedIndex = settings.Theme == "light" ? 1 : 0,
            Width = controlWidth
        };
        var collapseDelay = new NumericUpDown
        {
            Name = "CollapseDelay",
            Minimum = 0,
            Maximum = 10000,
            Increment = 50,
            FormatString = "0",
            Value = settings.DrawerCollapseDelayMs,
            Width = controlWidth
        };
        var login = Switch("Login", settings.StartAtLogin, Startup != null);
        try { login.IsChecked = Startup?.Enabled ?? settings.StartAtLogin; }
        catch (Exception ex) { Report(ex); login.IsEnabled = false; }

        // Section 2: 完成动效与音效
        var sliceAnimation = Switch("CompleteSliceAnimation", settings.CompleteSliceAnimationEnabled);
        ToolTip.SetTip(sliceAnimation, "勾选或按住鼠标右键横划待办时播放居合斜切动画（自动遵循系统减少动画偏好）");
        var sliceSound = Switch("CompleteSliceSound", settings.CompleteSliceSoundEnabled);
        ToolTip.SetTip(sliceSound, "完成待办时播放内置轻脆切割音效，可与视觉动画独立开关");

        // Section 3: 提醒与归档
        var reminders = Switch("Reminders", settings.DueReminders);
        var autoTick = Switch("AutoTick", settings.AutoTickOnItemDone);
        var days = new NumericUpDown
        {
            Name = "ArchiveDays",
            Minimum = 0,
            Maximum = 3650,
            Increment = 1,
            FormatString = "0",
            Value = settings.ArchiveAfterDays,
            Width = controlWidth
        };
        ToolTip.SetTip(days, "0 天表示关闭自动归档，最多 3650 天");

        // Section 4: 全局热键
        var hotkeysToggle = Switch("GlobalHotkeys", settings.GlobalHotkeysEnabled);
        var toggleKeyRow = Row(8);
        if (Hotkeys != null) toggleKeyRow.Children.Add(Label(Hotkeys.ToggleStatus, Hotkeys.ToggleRegistered ? "GreenInk" : "InkMuted", 11.5));
        toggleKeyRow.Children.Add(KeyCap("Ctrl + Alt + ."));

        var quickKeyRow = Row(8);
        if (Hotkeys != null) quickKeyRow.Children.Add(Label(Hotkeys.QuickAddStatus, Hotkeys.QuickAddRegistered ? "GreenInk" : "InkMuted", 11.5));
        quickKeyRow.Children.Add(KeyCap("Ctrl + Alt + Shift + ."));

        var autoCheck = Switch("AutoCheckUpdates", settings.AutoCheckUpdates);
        string LastCheck() => vm.Settings.LastUpdateCheckUtc is { } time
            ? $"上次检查  {time.ToLocalTime():yyyy-MM-dd HH:mm}" : "尚未检查更新";
        var lastCheck = Label(LastCheck(), "InkMuted", 12);
        var result = Label("", "AccentInk", 12);
        result.TextWrapping = TextWrapping.Wrap;
        result.IsVisible = false;
        var check = new Button { Classes = { "toolbar" }, Content = "检查更新" };
        Core.StableUpdate? available = null;
        check.Click += async (_, _) =>
        {
            if (available != null) { ShowUpdate(available); return; }
            result.IsVisible = true;
            if (Updates == null) { result.Text = "隔离模式下不检查更新"; return; }
            check.IsEnabled = false;
            result.Text = "正在检查更新…";
            try
            {
                available = await Updates.CheckAsync();
                lastCheck.Text = LastCheck();
                result.Text = available == null ? "已是最新版本" : $"发现新版本 v{available.Version}";
                if (available != null) check.Content = "查看详情";
            }
            catch (Exception e) { result.Text = UpdateError(e); }
            finally { check.IsEnabled = true; }
        };
        var skipped = new StackPanel { IsVisible = settings.SkippedVersion != null };
        skipped.Children.Add(SettingRow($"已跳过 v{settings.SkippedVersion}", ActionButton("恢复提醒", () =>
            _ = Run(async () =>
            {
                await vm.SaveSettingsAsync(vm.Settings with { SkippedVersion = null });
                skipped.IsVisible = false;
            }), "toolbar")));

        var form = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                SectionHeader("窗口与启动"),
                SettingRow("默认启动形态", defaultMode),
                SettingRow("关闭窗口时", closeBehavior),
                SettingRow("默认主题", theme),
                SettingRow("抽屉收起延迟（毫秒）", collapseDelay),
                SettingRow("Windows 开机自启", login),
                DividerLine(),
                SectionHeader("完成动效与音效"),
                SettingRow("完成待办斜切动画", sliceAnimation),
                SettingRow("完成待办切割音效", sliceSound),
                DividerLine(),
                SectionHeader("提醒与归档"),
                SettingRow("到期和 Needs you 提醒", reminders),
                SettingRow("Bot 事项完成时自动勾选待办", autoTick),
                SettingRow("完成后自动归档（天）", days),
                DividerLine(),
                SettingRow("全局热键", hotkeysToggle),
                SettingRow("切换显隐", toggleKeyRow),
                SettingRow("快速新建", quickKeyRow),
                DividerLine(),
                SectionHeader("更新"),
                SettingRow($"当前版本  v{UpdateService.Current}", check),
                lastCheck,
                result,
                SettingRow("自动检查更新", autoCheck),
                skipped
            }
        };

        ShowDialog(
            "应用设置",
            AppIconKind.Settings,
            form,
            "保存",
            async () =>
            {
                if (days.Value is not decimal d || d != decimal.Truncate(d))
                    throw new ArgumentException("请输入整数归档天数（0–3650）");
                if (collapseDelay.Value is not decimal delay || delay != decimal.Truncate(delay))
                    throw new ArgumentException("请输入整数收起延迟（毫秒）");
                bool enabled = login.IsEnabled ? login.IsChecked == true : vm.Settings.StartAtLogin;
                if (login.IsEnabled && Startup!.Enabled != enabled) Startup.Enabled = enabled;
                await vm.SaveSettingsAsync(vm.Settings with
                {
                    DefaultWindowMode = defaultMode.SelectedIndex == 1 ? "drawer" : "desktop",
                    CloseToTray = closeBehavior.SelectedIndex == 0,
                    Theme = theme.SelectedIndex == 0 ? "dark" : "light",
                    DrawerCollapseDelayMs = (int)delay,
                    StartAtLogin = enabled,
                    CompleteSliceAnimationEnabled = sliceAnimation.IsChecked == true,
                    CompleteSliceSoundEnabled = sliceSound.IsChecked == true,
                    DueReminders = reminders.IsChecked == true,
                    AutoTickOnItemDone = autoTick.IsChecked == true,
                    ArchiveAfterDays = (int)d,
                    AutoCheckUpdates = autoCheck.IsChecked == true,
                    GlobalHotkeysEnabled = hotkeysToggle.IsChecked == true
                });
            },
            wide: true);
    }
}
