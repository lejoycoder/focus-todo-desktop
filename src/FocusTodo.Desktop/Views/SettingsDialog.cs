using Avalonia.Controls;
using Avalonia.Layout;
using FocusTodo.Desktop.Platform;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    public IStartup? Startup { get; set; }
    public string HotkeyStatus { get; set; } = "未启用";

    public void ShowSettings()
    {
        var settings = vm.Settings;
        var days = new NumericUpDown
        {
            Name = "ArchiveDays", Minimum = 0, Maximum = 3650, Increment = 1,
            FormatString = "0", Value = settings.ArchiveAfterDays, Width = 125
        };
        var theme = new ComboBox
        {
            Name = "ThemeChoice", ItemsSource = new[] { "深色", "浅色" },
            SelectedIndex = settings.Theme == "dark" ? 0 : 1, Width = 125
        };
        var reminders = new CheckBox { Name = "Reminders", Content = "到期和 Needs you 提醒", IsChecked = settings.DueReminders };
        var auto = new CheckBox { Name = "AutoTick", Content = "Bot 事项完成时勾选待办", IsChecked = settings.AutoTickOnItemDone };
        var login = new CheckBox { Name = "Login", Content = "Windows 开机自启", IsEnabled = Startup != null };
        try { login.IsChecked = Startup?.Enabled ?? settings.StartAtLogin; }
        catch (Exception ex) { Report(ex); login.IsEnabled = false; }
        var form = new StackPanel
        {
            Spacing = 9,
            Children =
            {
                Between(Label("默认主题"), theme),
                Between(Label("完成后自动归档（天）"), days),
                Label("0 关闭归档，最多 3650 天", "Muted", 12),
                reminders, auto, login,
                new Separator { HorizontalAlignment = HorizontalAlignment.Stretch },
                Label("全局热键", "Muted", 12), Label(HotkeyStatus)
            }
        };
        ShowDialog("应用设置", form, "保存", async () =>
        {
            if (days.Value is not decimal n || n != decimal.Truncate(n)) throw new ArgumentException("请输入整数天数");
            bool enabled = login.IsEnabled ? login.IsChecked == true : vm.Settings.StartAtLogin;
            if (login.IsEnabled && Startup!.Enabled != enabled) Startup.Enabled = enabled;
            await vm.SaveSettingsAsync(vm.Settings with
            {
                Theme = theme.SelectedIndex == 0 ? "dark" : "light", StartAtLogin = enabled,
                DueReminders = reminders.IsChecked == true, AutoTickOnItemDone = auto.IsChecked == true,
                ArchiveAfterDays = (int)n
            });
        });
    }
}
