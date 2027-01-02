using FocusTodo.Desktop;
using System.Net;
using System.Text.Json;

namespace FocusTodo.Tests;

public class UpdateTests
{
    [Fact]
    public void StableVersionsCompareNumericallyAndRejectNonCanonicalForms()
    {
        Assert.True(StableUpdate.ParseVersion("1.10.0") > StableUpdate.ParseVersion("1.9.99"));
        foreach (var invalid in new[] { "1.2", "1.2.0.0", "v1.2.3", "01.2.3", "1.2.3-beta", "1.2.3\n" })
            Assert.Throws<InvalidDataException>(() => StableUpdate.ParseVersion(invalid));
    }

    const string Hash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
    static string Manifest(string asset = "FocusTodoSetup.exe", string hash = Hash, long? size = 3,
        string url = "https://github.com/lejoycoder/focus-todo-desktop/releases/download/v1.2.3/FocusTodoSetup.exe") =>
        JsonSerializer.Serialize(new { version = "1.2.3", tag = "v1.2.3", assetName = asset,
            downloadUrl = url, sha256 = hash, size, releaseUrl = "https://github.com/lejoycoder/focus-todo-desktop/releases/tag/v1.2.3" });

    [Fact]
    public void ManifestRejectsUnsafeOrInconsistentDescriptors()
    {
        Assert.Equal(new Version(1,2,3), StableUpdate.Parse(Manifest(size: null)).Version);
        foreach (var bad in new[] { Manifest("../evil.exe"), Manifest(@"C:\evil.exe"), Manifest(hash: new string('z',64)),
            Manifest(size: 0), Manifest(size: 15000000), Manifest(url: "https://github.com.evil.org/x"),
            Manifest(url: "http://github.com/x"), Manifest().Replace("v1.2.3", "v1.2.4") })
            Assert.Throws<InvalidDataException>(() => StableUpdate.Parse(bad));
    }

    sealed class FakeHttp(Func<Uri, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(send(request.RequestUri!));
    }

    [Theory]
    [InlineData("http://github.com/file", 1)]
    [InlineData("https://github.com.evil.test/file", 1)]
    [InlineData("https://release-assets.githubusercontent.com/file", 6)]
    public async Task RedirectsAreBoundedAndCheckedBeforeSending(string location, int expected)
    {
        int calls = 0;
        using var client = new UpdateClient(new FakeHttp(_ =>
        {
            calls++;
            return new(HttpStatusCode.Redirect) { Headers = { Location = new(location) } };
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.CheckAsync(default));
        Assert.Equal(expected, calls);
    }

    [Fact]
    public async Task OnlyVerifiedDownloadsSurviveAndStaleInstallersAreRemoved()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var client = new UpdateClient(new FakeHttp(uri => uri.Host == "github.com"
                ? new(HttpStatusCode.Redirect) { Headers = { Location = new("https://objects.githubusercontent.com/file") } }
                : new(HttpStatusCode.OK) { Content = new StringContent("abc") }));
            Task<string> Download(string json, CancellationToken token = default) =>
                client.DownloadAsync(StableUpdate.Parse(json), root.FullName, null, token);
            await Assert.ThrowsAsync<InvalidDataException>(() => Download(Manifest(size: 4)));
            await Assert.ThrowsAsync<InvalidDataException>(() => Download(Manifest(hash: new string('0',64))));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Download(Manifest(), new(true)));
            Assert.Empty(root.GetDirectories());
            var path = await Download(Manifest());
            Assert.Equal("abc", File.ReadAllText(path));
            var other = root.CreateSubdirectory("unrelated");
            UpdateClient.Clean(root.FullName, DateTime.UtcNow);
            Assert.True(File.Exists(path));
            UpdateClient.Clean(root.FullName, DateTime.UtcNow.AddDays(3));
            Assert.False(File.Exists(path));
            Assert.True(other.Exists);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task SkipSurvivesRestartWhileLaterOnlySuppressesOneSession()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new StorePaths(root.FullName);
            File.WriteAllText(paths.SettingsFile, """{"future":42}""");
            var store = new DesktopSettingsStore(paths);
            var initial = await store.ReadAsync();
            Assert.True(initial.AutoCheckUpdates);
            var session = new UpdateSession();
            var version = new Version(1,2,3);
            Assert.True(session.TryPrompt(version, initial));
            Assert.False(session.TryPrompt(version, initial));
            var now = DateTimeOffset.UtcNow;
            await store.SaveAsync(initial with { SkippedVersion = "1.2.3", LastUpdateCheckUtc = now });
            var next = await store.ReadAsync();
            Assert.Equal(now, next.LastUpdateCheckUtc);
            Assert.Contains("future", File.ReadAllText(paths.SettingsFile));
            Assert.False(File.Exists(paths.StoreFile));
            Assert.False(new UpdateSession().TryPrompt(version, next));
            Assert.True(session.TryPrompt(new(1,2,4), next));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void PortableCopiesCannotLaunchSetupEvenWithCopiedUninstaller()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "FocusTodo.Desktop.exe");
            Assert.False(UpdateInstallation.Matches(path, root.FullName));
            File.WriteAllText(Path.Combine(root.FullName, "unins000.exe"), "");
            Assert.False(UpdateInstallation.Matches(path, null));
            Assert.False(UpdateInstallation.Matches(path, Path.Combine(root.FullName, "other")));
            Assert.True(UpdateInstallation.Matches(path, root.FullName));
            Assert.False(UpdateInstallation.Matches(Path.Combine(root.FullName, "dotnet.exe"), root.FullName));
        }
        finally { root.Delete(true); }
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void PersistentPromptSurvivesOrdinaryFeedbackAndPortableModeOffersOnlyWebDownload()
    {
        var root = Directory.CreateTempSubdirectory();
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var vm = new MainViewModel(new StorePaths(root.FullName), TimeProvider.System);
        var view = new FocusTodo.Desktop.Views.MainView(vm, drawer);
        var window = new Avalonia.Controls.Window { Content = view, Width = 1140, Height = 740 };
        try
        {
            window.Show();
            var update = StableUpdate.Parse(Manifest());
            view.OfferUpdate(update);
            Assert.True(view.UpdateToastBar.IsVisible);
            Assert.False(view.IsToastTimerRunning);
            view.Notify("反馈");
            Assert.False(view.UpdateToastBar.IsVisible);
            view.Notify("");
            Assert.True(view.UpdateToastBar.IsVisible);
            view.ShowUpdate(update);
            Assert.False(view.UpdateToastBar.IsVisible);
            Assert.Equal("打开下载页", ((Avalonia.Controls.Button)view.DialogFooterButtons.Children.Last()).Content);
        }
        finally { window.Close(); root.Delete(true); }
    }

    [Fact]
    public void ExplicitAndEnvironmentDataOverridesDisableBackgroundUpdates()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            Assert.False(LaunchOptions.Parse(["--data-dir", root.FullName]).AllowsBackgroundUpdates);
            Assert.False(LaunchOptions.Parse([], root.FullName).AllowsBackgroundUpdates);
            Assert.False(LaunchOptions.Parse(["--data-dir", root.FullName, "--capture-dir", root.FullName]).AllowsBackgroundUpdates);
            Assert.True(LaunchOptions.Parse([], "").AllowsBackgroundUpdates);
        }
        finally { root.Delete(true); }
    }
}
