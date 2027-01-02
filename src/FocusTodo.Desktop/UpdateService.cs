using System.Diagnostics;
using FocusTodo.Core;

namespace FocusTodo.Desktop;

internal sealed class UpdateService(MainViewModel vm, Action exit) : IDisposable
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "FocusTodoUpdate");
    private readonly UpdateClient client = new();
    private Task<StableUpdate?>? checking;
    public static readonly Version Current = Version.Parse(typeof(App).Assembly.GetName().Version!.ToString(3));

    public void Dispose() => client.Dispose();

    public async Task PollAsync(DrawerShell shell)
    {
        var token = vm.Shutdown.Token;
        StableUpdate? pending = null;
        void OnVisibility(bool visible)
        {
            if (!visible || pending == null || !vm.Settings.AutoCheckUpdates) return;
            shell.View.OfferUpdate(pending);
            pending = null;
        }

        shell.VisibilityChanged += OnVisibility;
        try
        {
            await Task.Run(() => UpdateClient.Clean(Root, DateTime.UtcNow), token);
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
            do
            {
                if (!vm.Settings.AutoCheckUpdates) continue;
                try
                {
                    pending = await CheckAsync();
                    OnVisibility(shell.IsEffectivelyVisible);
                }
                catch (Exception e) { Trace.WriteLine(e.Message); }
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { shell.VisibilityChanged -= OnVisibility; }
    }

    public Task<StableUpdate?> CheckAsync() =>
        checking is { IsCompleted: false } ? checking : checking = FetchAsync();

    private async Task<StableUpdate?> FetchAsync()
    {
        var update = await client.CheckAsync(vm.Shutdown.Token);
        vm.Shutdown.Token.ThrowIfCancellationRequested();
        await vm.SaveSettingsAsync(vm.Settings with { LastUpdateCheckUtc = DateTimeOffset.UtcNow });
        return update.Version > Current ? update : null;
    }

    public async Task InstallAsync(StableUpdate update, IProgress<int> progress, CancellationToken token)
    {
        if (!UpdateInstallation.IsInstalled()) throw new InvalidDataException("当前不是安装版，不会自动覆盖");
        var file = await client.DownloadAsync(update, Root, progress, token);
        try
        {
            token.ThrowIfCancellationRequested();
            using var installer = Process.Start(new ProcessStartInfo(file,
                "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1")
                { UseShellExecute = false });
            if (installer == null) throw new InvalidDataException("安装程序无法启动");
        }
        catch
        {
            UpdateClient.Remove(new DirectoryInfo(Path.GetDirectoryName(file)!));
            throw;
        }
        exit();
    }
}
