using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FocusTodo.Core;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    internal UpdateService? Updates { get; set; }
    private readonly UpdateSession updateSession = new();
    private bool updatePending;
    private CancellationTokenSource? download;

    private static string UpdateError(Exception error) => error switch
    {
        InvalidDataException => error.Message,
        OperationCanceledException => "连接超时，请稍后重试",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } => "GitHub 暂无可用的更新文件",
        HttpRequestException { StatusCode: { } code } => $"GitHub 返回错误 {(int)code}，请稍后重试",
        HttpRequestException => "无法连接 GitHub，请检查网络",
        System.Text.Json.JsonException => "更新清单格式不正确",
        System.ComponentModel.Win32Exception => "无法启动安装程序，请检查系统权限",
        UnauthorizedAccessException or IOException => "无法读写文件，请检查权限和磁盘空间",
        _ => "更新失败，请稍后重试"
    };

    internal async Task CheckFromTrayAsync()
    {
        if (Updates == null) { Notify("隔离模式下不检查更新"); return; }
        Notify("正在检查更新…");
        try
        {
            var result = await Updates.CheckAsync();
            if (result == null) Notify("已是最新版本");
            else if (Overlay.IsVisible) Notify($"发现新版本 v{result.Version}，请在设置中查看");
            else { DismissToast(); ShowUpdate(result); }
        }
        catch (Exception e) { Notify(UpdateError(e), ToastKind.Error); }
    }

    private void DeferUpdate()
    {
        updatePending = false;
        SyncToastCardsMargin();
    }

    internal void OfferUpdate(StableUpdate update)
    {
        if (!updateSession.TryPrompt(update.Version, vm.Settings)) return;
        updatePending = true;
        UpdateActions.Children.Clear();
        var title = Label($"发现新版本  v{update.Version}", "InkToast", 13);
        title.Margin = new Thickness(6, 6, 14, 6);
        title.FontWeight = FontWeight.SemiBold;
        UpdateActions.Children.Add(title);
        void Add(string text, Action action, bool primary = false)
        {
            var button = ActionButton(text, action, primary ? "primary" : "ghost");
            button.FontSize = 12;
            button.Padding = new Thickness(9, 4);
            button.Margin = new Thickness(2);
            if (!primary) button.Foreground = Paint("InkToast");
            UpdateActions.Children.Add(button);
        }
        Add("立即更新", () => ShowUpdate(update, true), true);
        Add("查看详情", () => ShowUpdate(update));
        Add("稍后", DeferUpdate);
        Add("跳过此版本", () =>
        {
            DeferUpdate();
            _ = Run(() => vm.SaveSettingsAsync(vm.Settings with { SkippedVersion = update.Version.ToString() }));
        });
        SyncToastCardsMargin();
    }

    internal void ShowUpdate(StableUpdate update, bool start = false)
    {
        updateSession.TryPrompt(update.Version, vm.Settings);
        DeferUpdate();
        bool installed = Updates != null && UpdateInstallation.IsInstalled();
        var size = update.Size is long bytes ? $"  ·  {bytes / 1_000_000d:0.0} MB" : "";
        var version = Label($"v{UpdateService.Current}  →  v{update.Version}{size}", "AccentInk", 16);
        version.FontWeight = FontWeight.SemiBold;
        var notes = Label(update.Notes.Length > 500 ? update.Notes[..500] + "…" : update.Notes, "InkSecondary");
        notes.TextWrapping = TextWrapping.Wrap;
        notes.IsVisible = update.Notes.Length > 0;
        var status = Label(installed ? "下载并校验后将退出应用，安装完成后自动重启。" :
            "当前不是安装版，不会自动覆盖", "InkSecondary");
        status.TextWrapping = TextWrapping.Wrap;
        var bar = new ProgressBar { IsVisible = false, Height = 5, Maximum = 100 };
        void OpenPage() => Process.Start(new ProcessStartInfo(update.ReleaseUrl) { UseShellExecute = true });
        var link = ActionButton("查看 GitHub 发布说明 ↗", () => _ = Run(() =>
        {
            OpenPage();
            return Task.CompletedTask;
        }), "toolbar");
        link.HorizontalAlignment = HorizontalAlignment.Left;
        link.IsVisible = installed;
        var body = new StackPanel { Spacing = 14, Children = { version, notes, link, bar, status } };
        ShowDialog("发现新版本", AppIconKind.Download, body, installed ? "立即更新" : "打开下载页",
            Install, showCancel: installed);
        if (start && installed) _ = Run(SubmitAsync);

        async Task Install()
        {
            if (!installed) { OpenPage(); return; }
            var accept = (Button)DialogFooterButtons.Children.Last();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(vm.Shutdown.Token);
            download = cancel;
            accept.IsVisible = false;
            bar.IsVisible = true;
            bar.Value = 0;
            bar.IsIndeterminate = update.Size == null;
            status.Text = "正在下载安装包…";
            var progress = new Progress<int>(value =>
            {
                if (download != cancel) return;
                bar.IsIndeterminate = false;
                bar.Value = value;
                status.Text = $"正在下载  {value}%";
            });
            try { await Updates!.InstallAsync(update, progress, cancel.Token); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception e)
            {
                bar.IsVisible = false;
                status.Text = UpdateError(e);
                link.Content = "前往 GitHub 下载 ↗";
                accept.Content = "重试";
                accept.IsVisible = true;
                throw new InvalidOperationException(status.Text, e);
            }
            finally { if (download == cancel) download = null; }
        }
    }
}
