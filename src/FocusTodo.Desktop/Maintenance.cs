using CommunityToolkit.Mvvm.ComponentModel;
using FocusTodo.Core;
using FocusTodo.Orca;

namespace FocusTodo.Desktop;

public sealed partial class MainViewModel
{
    public OrcaBridge? Bridge { get; private set; }
    [ObservableProperty] private bool orcaOnline;
    public string OrcaStatusText => Bridge == null ? "Orca 未启用" : OrcaOnline ? "Orca 已连接" : "Orca 同步中";
    internal CancellationTokenSource Shutdown { get; } = new();
    public void Connect(OrcaCliClient cli, Func<Task> focus)
    {
        Bridge = new(repository, cli.WithCancellation(Shutdown.Token), clock, focus);
        OrcaOnline = true;
    }

    public async Task SyncAsync()
    {
        if (Bridge == null) return;
        try
        {
            var changed = await Bridge.SyncAsync(Settings.AutoTickOnItemDone);
            OrcaOnline = true;
            if (changed) await RefreshAsync();
        }
        catch
        {
            OrcaOnline = false;
            throw;
        }
    }

    public event Action<string>? Reminder;
    readonly HashSet<(string, string)> reminded = [];

    private void Alert(string label, IEnumerable<Todo> batch)
    {
        var titles = batch.Select(t => t.Text.Split('\n')[0]).ToArray();
        if (titles.Length > 0) Reminder?.Invoke(label + " · " + string.Join("、", titles));
    }

    public ITimer StartMaintenance(Action<Func<Task>> dispatch)
    {
        dispatch(MaintainAsync);
        return clock.CreateTimer(_ => dispatch(MaintainAsync), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    private async Task MaintainAsync()
    {
        var now = Now;
        var days = Settings.ArchiveAfterDays;
        bool Eligible(Todo t) => TodoQuery.ShouldArchive(t, days, now);
        if (Store.Todos.Any(Eligible))
        {
            await Task.Run(() => repository.UpdateAsync(s => s with
            {
                Todos = s.Todos.Select(t => Eligible(t) ? t with { ArchivedAt = now } : t).ToList()
            }, Shutdown.Token), Shutdown.Token);
            await RefreshAsync();
        }
        var today = Today;
        if (today != lastObservedDate)
        {
            lastObservedDate = today;
            OnPropertyChanged(nameof(TodayDate));
        }
        if (Settings.DueReminders && Reminder != null)
        {
            Alert("待办到期", Store.Todos.Where(t => !t.Done && t.ArchivedAt == null && t.Due is string due &&
                DateOnly.TryParseExact(due, "yyyy-MM-dd", out var date) && date <= today && reminded.Add((t.Id, due))));
        }
    }
}
