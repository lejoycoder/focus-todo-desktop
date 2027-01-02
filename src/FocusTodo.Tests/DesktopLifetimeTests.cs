using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FocusTodo.Desktop;
using FocusTodo.Orca;

namespace FocusTodo.Tests;

public class DesktopLifetimeTests
{
    [Fact]
    public async Task NativeEdgeHandleRealignsAfterWmDpiChangedOnHiddenDesktopAndDisposesCleanly()
    {
        if (!OperatingSystem.IsWindows()) return;
        var temp = Directory.CreateTempSubdirectory("focus-native-dpi-");
        try
        {
            using var process = Process.Start(new ProcessStartInfo("dotnet")
            {
                ArgumentList = { typeof(DesktopLifetimeTests).Assembly.Location, "--native-edge-dpi", temp.FullName },
                Environment = { ["ORCA_FOCUS_TODO_DIR"] = temp.FullName, ["TEMP"] = temp.FullName,
                    ["TMP"] = temp.FullName, ["TMPDIR"] = temp.FullName },
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
            })!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)); }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                    await process.WaitForExitAsync();
                }
            }
            Assert.True(process.ExitCode == 0, $"Exit={process.ExitCode}\nSTDOUT:\n{await stdout}\nSTDERR:\n{await stderr}");
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task NativeDrawerHostSwitchesTransparencyCleanlyBetweenDesktopAndDrawerOnHiddenDesktop()
    {
        if (!OperatingSystem.IsWindows()) return;
        var temp = Directory.CreateTempSubdirectory("focus-native-drawer-alpha-");
        try
        {
            using var process = Process.Start(new ProcessStartInfo("dotnet")
            {
                ArgumentList = { typeof(DesktopLifetimeTests).Assembly.Location, "--native-drawer-transparency", temp.FullName },
                Environment = { ["ORCA_FOCUS_TODO_DIR"] = temp.FullName, ["TEMP"] = temp.FullName,
                    ["TMP"] = temp.FullName, ["TMPDIR"] = temp.FullName },
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
            })!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)); }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                    await process.WaitForExitAsync();
                }
            }
            Assert.True(process.ExitCode == 0, $"Exit={process.ExitCode}\nSTDOUT:\n{await stdout}\nSTDERR:\n{await stderr}");
        }
        finally { temp.Delete(true); }
    }

    private const uint WmDpiChanged = 0x02E0u;
    private const uint GenericAll = 0x10000000u;

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktopW(string lpszDesktop, nint lpszDevice, nint pDevmode, uint dwFlags, uint dwDesiredAccess, nint lpsa);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetThreadDesktop(nint hDesktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetThreadDesktop(uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(nint hDesktop);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(nint hwnd, out Win32Rect rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    private static int RunNativeDrawerTransparencyChild(string dataDir)
    {
        if (!OperatingSystem.IsWindows()) return 0;

        Exception? workerError = null;
        var thread = new Thread(() =>
        {
            nint originalDesktop = GetThreadDesktop(GetCurrentThreadId());
            nint hiddenDesktop = CreateDesktopW($"FocusTodoAlpha_{Guid.NewGuid():N}", 0, 0, 0, GenericAll, 0);
            if (hiddenDesktop == 0)
                throw new InvalidOperationException($"CreateDesktopW failed: {Marshal.GetLastWin32Error()}");
            try
            {
                if (!SetThreadDesktop(hiddenDesktop))
                    throw new InvalidOperationException($"SetThreadDesktop failed: {Marshal.GetLastWin32Error()}");

                var paths = new StorePaths(dataDir);
                var vm = new MainViewModel(paths, TimeProvider.System);
                vm.LoadAsync().GetAwaiter().GetResult();

                AppBuilder.Configure<App>()
                    .UseWin32()
                    .UseSkia()
                    .SetupWithoutStarting();

                var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
                    new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
                using var drawer = new DrawerStateMachine(clock);
                using var shell = new DrawerShell(vm, drawer, clock,
                    new FocusTodo.Desktop.Platform.FixedMotionPreference(false));

                void DrainUi()
                {
                    var frame = new DispatcherFrame();
                    Dispatcher.UIThread.Post(() => frame.Continue = false, DispatcherPriority.SystemIdle);
                    Dispatcher.UIThread.PushFrame(frame);
                }

                void AssertDesktopUnwrapped(string stage)
                {
                    if (shell.Main.Content is not Grid root || root.Name == "DrawerHost" || root.ClipToBounds)
                        throw new InvalidOperationException(
                            $"{stage}: expected unwrapped Desktop Grid with ClipToBounds=false, got Content={shell.Main.Content?.GetType().Name}(Name={((shell.Main.Content as Control)?.Name ?? "<null>")}, ClipToBounds={(shell.Main.Content as Visual)?.ClipToBounds}).");
                    if (!root.Children.Contains(shell.View))
                        throw new InvalidOperationException($"{stage}: expected MainView directly inside Desktop root Grid.");
                    var residual = shell.Main.GetVisualDescendants().OfType<Control>()
                        .FirstOrDefault(c => c.Name is "DrawerHost" or "DrawerEdgeHotZone" or "DrawerSurface");
                    if (residual != null)
                        throw new InvalidOperationException(
                            $"{stage}: found residual drawer wrapper '{residual.Name}' in Desktop visual tree.");
                }

                void AssertDrawerWrapped(string stage)
                {
                    if (shell.Main.Content is not Grid root || root.Name != "DrawerHost" || !root.ClipToBounds)
                        throw new InvalidOperationException(
                            $"{stage}: expected DrawerHost Grid with ClipToBounds=true, got Content={shell.Main.Content?.GetType().Name}(Name={((shell.Main.Content as Control)?.Name ?? "<null>")}, ClipToBounds={(shell.Main.Content as Visual)?.ClipToBounds}).");
                    var controls = shell.Main.GetVisualDescendants().OfType<Control>().ToList();
                    if (!controls.Any(c => c.Name == "DrawerEdgeHotZone") ||
                        !controls.Any(c => c.Name == "DrawerSurface") ||
                        !controls.Contains(shell.View))
                        throw new InvalidOperationException(
                            $"{stage}: Drawer visual tree missing DrawerEdgeHotZone, DrawerSurface, or MainView.");
                }

                // 1. Start in Standard Desktop mode -> opaque window surface and unwrapped visual tree.
                var initialView = shell.View;
                shell.Start("desktop");
                DrainUi();
                AssertDesktopUnwrapped("Initial desktop");
                if (Equals(shell.Main.Background, Avalonia.Media.Brushes.Transparent) ||
                    shell.DrawerSurface.BorderThickness != default)
                    throw new InvalidOperationException(
                        $"Expected opaque Desktop window without drawer border, got Bg={shell.Main.Background}, Border={shell.DrawerSurface.BorderThickness}");

                // 2. Switch to Right Drawer mode -> real Win32 transparent host window + drawer wrapper + 1px left border.
                drawer.ShowDrawer();
                DrainUi();
                AssertDrawerWrapped("First drawer");
                if (!ReferenceEquals(shell.View, initialView) ||
                    shell.Main.ActualTransparencyLevel != WindowTransparencyLevel.Transparent ||
                    !Equals(shell.Main.Background, Avalonia.Media.Brushes.Transparent) ||
                    shell.DrawerSurface.BorderThickness != new Thickness(1, 0, 0, 0))
                    throw new InvalidOperationException(
                        $"Expected transparent Drawer host, got Alpha={shell.Main.ActualTransparencyLevel}, Bg={shell.Main.Background}, Border={shell.DrawerSurface.BorderThickness}");

                // 3. Collapse drawer -> stays visible during 200ms slide, hides cleanly at 200ms and shows Edge.
                drawer.ToggleVisibility();
                DrainUi();
                if (!shell.Main.IsVisible || shell.Edge.IsVisible)
                    throw new InvalidOperationException("Drawer should remain visible while collapsing.");
                clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.CollapseDurationMs));
                shell.StepSlideAnimation();
                DrainUi();
                if (shell.Main.IsVisible || !shell.Edge.IsVisible)
                    throw new InvalidOperationException("Drawer should hide and show Edge once collapse finishes.");

                // 4. Re-expand from Collapsed -> transparent host window, wrapped drawer visual tree, slides cleanly.
                drawer.Enter();
                DrainUi();
                AssertDrawerWrapped("Re-expanded drawer");
                if (!shell.Main.IsVisible || shell.Main.ActualTransparencyLevel != WindowTransparencyLevel.Transparent)
                    throw new InvalidOperationException(
                        $"Expected re-expanded Drawer visible & Transparent, got Visible={shell.Main.IsVisible}, Alpha={shell.Main.ActualTransparencyLevel}");

                // 5. Switch back to Standard Desktop mode -> cleanly unwraps visual tree and restores opaque surface.
                drawer.ShowDesktop();
                DrainUi();
                AssertDesktopUnwrapped("Returned desktop");
                if (!ReferenceEquals(shell.View, initialView) ||
                    !shell.Main.IsVisible ||
                    Equals(shell.Main.Background, Avalonia.Media.Brushes.Transparent) ||
                    shell.DrawerSurface.BorderThickness != default)
                    throw new InvalidOperationException(
                        $"Expected returned opaque Desktop window, got Visible={shell.Main.IsVisible}, Bg={shell.Main.Background}, Border={shell.DrawerSurface.BorderThickness}");

                // 6. Second Desktop -> Drawer -> Desktop round-trip preserves MainView and wraps/unwraps cleanly.
                drawer.ShowDrawer();
                DrainUi();
                AssertDrawerWrapped("Second drawer");
                if (!ReferenceEquals(shell.View, initialView) ||
                    shell.Main.ActualTransparencyLevel != WindowTransparencyLevel.Transparent)
                    throw new InvalidOperationException(
                        $"Expected second Drawer round-trip Transparent, got Alpha={shell.Main.ActualTransparencyLevel}");

                drawer.ShowDesktop();
                DrainUi();
                AssertDesktopUnwrapped("Second returned desktop");
                if (!ReferenceEquals(shell.View, initialView) || !shell.Main.IsVisible)
                    throw new InvalidOperationException("Expected second returned Desktop window visible with preserved MainView.");

                shell.Dispose();
                DrainUi();
            }
            catch (Exception ex)
            {
                workerError = ex;
            }
            finally
            {
                if (originalDesktop != 0) SetThreadDesktop(originalDesktop);
                CloseDesktop(hiddenDesktop);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (workerError != null)
        {
            Console.Error.WriteLine(workerError);
            return 1;
        }
        return 0;
    }

    private static int RunNativeEdgeDpiChild(string dataDir)
    {
        if (!OperatingSystem.IsWindows()) return 0;

        Exception? workerError = null;
        var thread = new Thread(() =>
        {
            nint originalDesktop = GetThreadDesktop(GetCurrentThreadId());
            nint hiddenDesktop = CreateDesktopW($"FocusTodoDpi_{Guid.NewGuid():N}", 0, 0, 0, GenericAll, 0);
            if (hiddenDesktop == 0)
                throw new InvalidOperationException($"CreateDesktopW failed: {Marshal.GetLastWin32Error()}");
            try
            {
                if (!SetThreadDesktop(hiddenDesktop))
                    throw new InvalidOperationException($"SetThreadDesktop failed: {Marshal.GetLastWin32Error()}");
                if (GetThreadDesktop(GetCurrentThreadId()) != hiddenDesktop)
                    throw new InvalidOperationException("Thread did not switch to isolated hidden desktop.");

                var paths = new StorePaths(dataDir);
                var vm = new MainViewModel(paths, TimeProvider.System);
                vm.LoadAsync().GetAwaiter().GetResult();

                AppBuilder.Configure<App>()
                    .UseWin32()
                    .UseSkia()
                    .SetupWithoutStarting();

                using var drawer = new DrawerStateMachine(TimeProvider.System);
                using var shell = new DrawerShell(vm, drawer);
                shell.Start("drawer");

                void DrainUi()
                {
                    var frame = new DispatcherFrame();
                    Dispatcher.UIThread.Post(() => frame.Continue = false, DispatcherPriority.SystemIdle);
                    Dispatcher.UIThread.PushFrame(frame);
                }

                DrainUi();

                var handle = shell.Edge.TryGetPlatformHandle();
                if (handle is not { HandleDescriptor: "HWND", Handle: var hwnd } || hwnd == 0)
                    throw new InvalidOperationException("Expected native Win32 HWND for Edge window.");

                var screen = shell.Main.Screens.Primary ?? shell.Main.Screens.All.First();
                var area = screen.WorkingArea;
                var baseScale = shell.Edge.RenderScaling > 0 && double.IsFinite(shell.Edge.RenderScaling)
                    ? shell.Edge.RenderScaling
                    : screen.Scaling;
                int baseDpi = (int)Math.Round(baseScale * 96.0);
                int altDpi = baseDpi == 144 ? 192 : 144;
                double altScale = altDpi / 96.0;

                var baseGeo = DrawerShell.ComputeEdgeHandleGeometry(false, area, baseScale);
                var altGeo = DrawerShell.ComputeEdgeHandleGeometry(false, area, altScale);

                void SendDpiChanged(int dpi, Win32Rect suggested)
                {
                    nint wParam = (nint)((dpi << 16) | (dpi & 0xFFFF));
                    nint ptr = Marshal.AllocHGlobal(Marshal.SizeOf<Win32Rect>());
                    try
                    {
                        Marshal.StructureToPtr(suggested, ptr, fDeleteOld: false);
                        SendMessageW(hwnd, WmDpiChanged, wParam, ptr);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(ptr);
                    }
                }

                // Verify initial right-edge alignment.
                if (!GetWindowRect(hwnd, out var initialRect))
                    throw new InvalidOperationException("GetWindowRect failed initially.");
                if (initialRect.Right != area.Right)
                    throw new InvalidOperationException(
                        $"Initial Edge rect drifted: left={initialRect.Left}, right={initialRect.Right}, expectedRight={area.Right}");

                // Transition 1: baseDpi -> altDpi with suggested rect shifted left 25 px.
                var suggestedAlt = new Win32Rect
                {
                    Left = area.Right - altGeo.PhysicalWidth - 25,
                    Top = altGeo.Position.Y,
                    Right = area.Right - 25,
                    Bottom = altGeo.Position.Y + altGeo.PhysicalHeight
                };
                SendDpiChanged(altDpi, suggestedAlt);
                DrainUi();

                if (!GetWindowRect(hwnd, out var rectAlt))
                    throw new InvalidOperationException("GetWindowRect failed after first WM_DPICHANGED.");
                if (rectAlt.Right != area.Right ||
                    rectAlt.Right - rectAlt.Left != altGeo.PhysicalWidth ||
                    rectAlt.Bottom - rectAlt.Top != altGeo.PhysicalHeight)
                {
                    throw new InvalidOperationException(
                        $"After {baseDpi}->{altDpi} WM_DPICHANGED: got [{rectAlt.Left},{rectAlt.Top},{rectAlt.Right},{rectAlt.Bottom}] " +
                        $"({rectAlt.Right - rectAlt.Left}x{rectAlt.Bottom - rectAlt.Top}), expected right={area.Right} ({altGeo.PhysicalWidth}x{altGeo.PhysicalHeight}).");
                }

                // On high-DPI hosts a downscale can leave the HWND correct but shrink its DIP content.
                if (shell.Edge.ClientSize != new Size(altGeo.Width, altGeo.Height))
                    throw new InvalidOperationException(
                        $"After {baseDpi}->{altDpi} WM_DPICHANGED: Edge client size {shell.Edge.ClientSize}, expected {altGeo.Width}x{altGeo.Height} DIP.");

                // Transition 2: altDpi -> baseDpi with exact slim physical size (unchanged DIP 6x68) shifted left 25 px.
                var suggestedBack = new Win32Rect
                {
                    Left = area.Right - baseGeo.PhysicalWidth - 25,
                    Top = baseGeo.Position.Y,
                    Right = area.Right - 25,
                    Bottom = baseGeo.Position.Y + baseGeo.PhysicalHeight
                };
                SendDpiChanged(baseDpi, suggestedBack);
                DrainUi();

                if (!GetWindowRect(hwnd, out var rectBack))
                    throw new InvalidOperationException("GetWindowRect failed after return WM_DPICHANGED.");
                if (rectBack.Right != area.Right ||
                    rectBack.Left != area.Right - baseGeo.PhysicalWidth ||
                    rectBack.Right - rectBack.Left != baseGeo.PhysicalWidth ||
                    rectBack.Bottom - rectBack.Top != baseGeo.PhysicalHeight)
                {
                    throw new InvalidOperationException(
                        $"After {altDpi}->{baseDpi} WM_DPICHANGED: got [{rectBack.Left},{rectBack.Top},{rectBack.Right},{rectBack.Bottom}] " +
                        $"({rectBack.Right - rectBack.Left}x{rectBack.Bottom - rectBack.Top}), expected right={area.Right} ({baseGeo.PhysicalWidth}x{baseGeo.PhysicalHeight}).");
                }

                // Transition 3: Trigger WM_DPICHANGED then dispose immediately before draining -> must not throw.
                SendDpiChanged(altDpi, suggestedAlt);
                shell.Dispose();
                DrainUi();
            }
            catch (Exception ex)
            {
                workerError = ex;
            }
            finally
            {
                if (originalDesktop != 0) SetThreadDesktop(originalDesktop);
                CloseDesktop(hiddenDesktop);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (workerError != null)
        {
            Console.Error.WriteLine(workerError);
            return 1;
        }
        return 0;
    }

    private static int RunEmitOrcaStreamChild(string mode)
    {
        using var stdout = Console.OpenStandardOutput();
        using var stderr = Console.OpenStandardError();
        static void WriteUtf8(Stream stream, string text)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }
        switch (mode)
        {
            case "large-utf8":
            {
                // Place 4-byte supplementary-plane CJK characters across 4KB and 8KB boundaries.
                var sb = new System.Text.StringBuilder(300_000);
                sb.Append("""{"ok":true,"result":{"items":[""");
                const string supplementary = "测试𠀀𠮷𪚥😀边界";
                for (int i = 0; i < 600; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append("{\"uid\":\"u-").Append(i).Append("\",\"number\":").Append(i + 1)
                      .Append(",\"owner\":{\"name\":\"A\"},\"status\":\"in_progress\",\"title\":\"")
                      .Append(supplementary).Append('-').Append(new string('x', 420)).Append('-').Append(i)
                      .Append("\"}");
                }
                sb.Append("]}}");
                var payload = System.Text.Encoding.UTF8.GetBytes(sb.ToString());
                // Write in odd chunk sizes (4093 bytes) so 4-byte UTF-8 sequences split across pipe reads.
                for (int offset = 0; offset < payload.Length;)
                {
                    int chunk = Math.Min(4093, payload.Length - offset);
                    stdout.Write(payload, offset, chunk);
                    stdout.Flush();
                    offset += chunk;
                }
                return 0;
            }
            case "empty-ok":
                WriteUtf8(stdout, "   \n");
                return 0;
            case "empty-err":
                WriteUtf8(stderr, "daemon unavailable");
                return 2;
            case "bad-json-ok":
                WriteUtf8(stdout, "not-json-payload");
                return 0;
            case "bad-json-err":
                WriteUtf8(stdout, "crash dump");
                WriteUtf8(stderr, "segfault");
                return 3;
            case "orca-error-exit1":
                WriteUtf8(stdout, """{"ok":false,"error":{"code":"NOT_FOUND","message":"missing item"}}""");
                return 1;
            case "nonzero-unexpected-json":
                WriteUtf8(stdout, """{"ok":true,"result":{"partial":1}}""");
                WriteUtf8(stderr, "aborted");
                return 4;
            case "overflow":
            {
                var block = new byte[65536];
                Array.Fill(block, (byte)'a');
                WriteUtf8(stdout, """{"ok":true,"result":""");
                stdout.WriteByte((byte)'"');
                for (int i = 0; i < 270; i++) // > 16 MB
                {
                    try { stdout.Write(block, 0, block.Length); }
                    catch (IOException) { break; }
                }
                return 0;
            }
            default:
                return 99;
        }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true, true)]
    public async Task WindowCloseOrTrayExitFlushesSettingsAndCleansPendingSend(bool tray, bool sending, bool closeToTray, bool upgrade = false)
    {
        if (upgrade && !OperatingSystem.IsWindows()) return;
        var temp = Directory.CreateTempSubdirectory("focus-lifetime-");
        try
        {
            using var process = Process.Start(new ProcessStartInfo("dotnet")
            {
                ArgumentList = { typeof(DesktopLifetimeTests).Assembly.Location, temp.FullName, tray.ToString(), sending.ToString(), closeToTray.ToString(), upgrade.ToString() },
                Environment = { ["ORCA_FOCUS_TODO_DIR"] = temp.FullName, ["TEMP"] = temp.FullName,
                    ["TMP"] = temp.FullName, ["TMPDIR"] = temp.FullName },
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            })!;
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                if (upgrade && OperatingSystem.IsWindows())
                {
                    while (!File.Exists(Path.Combine(temp.FullName, "tray-hidden")) && !process.HasExited)
                        await Task.Delay(20, timeout.Token);

                    // Mirror Setup's cross-process request after the tray window has been hidden.
                    var directory = temp.FullName.ToUpperInvariant();
                    var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.UTF8.GetBytes(directory)))[..16];
                    using var request = EventWaitHandle.OpenExisting($@"Local\FocusTodoDesktop_{key}_Shutdown");
                    request.Set();
                }
                await process.WaitForExitAsync(timeout.Token);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                    await process.WaitForExitAsync();
                }
            }
            Assert.True(process.ExitCode == 0, await errors);
            Assert.True(File.Exists(new StorePaths(temp.FullName).SettingsFile));
            if (sending)
            {
                var file = await File.ReadAllTextAsync(Path.Combine(temp.FullName, "body-path"));
                Assert.False(File.Exists(file), $"Plaintext body left behind: {file}");
                var pid = int.Parse(await File.ReadAllTextAsync(Path.Combine(temp.FullName, "started")));
                try
                {
                    using var cli = Process.GetProcessById(pid);
                    Assert.True(cli.HasExited, "CLI still running after shutdown");
                }
                catch (ArgumentException) { /* PID no longer present. */ }
                Assert.False(File.Exists(Path.Combine(temp.FullName, "sent")));
            }
        }
        finally { temp.Delete(true); }
    }

    sealed class SlowSend(string directory) : IProcessRunner
    {
        public async Task<string> RunAsync(ProcessStartInfo info, CancellationToken token)
        {
            var args = info.ArgumentList;
            if (args[1] == "list") return """{"ok":true,"result":{"bots":[{"name":"Sam","id":"s"}]}}""";
            if (args[1] != "send") return """{"ok":true,"result":{"items":[]}}""";
            info.FileName = "dotnet";
            args.Insert(0, directory);
            args.Insert(0, "--slow-cli");
            args.Insert(0, typeof(DesktopLifetimeTests).Assembly.Location);
            return await new ProcessRunner().RunAsync(info, token);
        }
    }

    // A separate process owns the real dispatcher loop so a deadlocked Exit cannot hang xUnit.
    [STAThread]
    private static int Main(string[] args)
    {
        if (args[0] == "--native-edge-dpi")
            return RunNativeEdgeDpiChild(args[1]);
        if (args[0] == "--native-drawer-transparency")
            return RunNativeDrawerTransparencyChild(args[1]);
        if (args[0] == "--emit-orca-stream")
            return RunEmitOrcaStreamChild(args[1]);
        if (args[0] == "--slow-cli")
        {
            var file = args[Array.IndexOf(args, "--body-file") + 1];
            using var body = File.OpenText(file);
            Assert.Equal("private body", body.ReadToEnd());
            File.WriteAllText(Path.Combine(args[1], "body-path"), file);
            var pid = Path.Combine(args[1], "pid");
            File.WriteAllText(pid, Environment.ProcessId.ToString());
            File.Move(pid, Path.Combine(args[1], "started"));
            Thread.Sleep(TimeSpan.FromSeconds(5));
            File.WriteAllText(Path.Combine(args[1], "sent"), "");
            Console.WriteLine("""{"ok":true,"result":{"messageId":"sent"}}""");
            return 0;
        }
        var options = new LaunchOptions(new StorePaths(args[0]), "desktop", null, bool.Parse(args[1]), false, null);
        var closeToTray = args.Length > 3 ? bool.Parse(args[3]) : true;
        var vm = new MainViewModel(options.Paths, TimeProvider.System);
        vm.LoadAsync().GetAwaiter().GetResult();
        if (!closeToTray) vm.SaveSettingsAsync(vm.Settings with { CloseToTray = false }).GetAwaiter().GetResult();
        var runner = bool.Parse(args[2]) ? new SlowSend(args[0]) : null;
        if (runner != null)
        {
            vm.Connect(new(runner), () => Task.CompletedTask);
            vm.AddAsync(new Todo("t", "review\nprivate body") { BotChat = new("Sam", 1) { ChatId = "chat:1" } })
                .GetAwaiter().GetResult();
        }
        bool upgrade = args.Length > 4 && bool.Parse(args[4]);
        using var instance = upgrade
            ? FocusTodo.Desktop.Platform.SingleInstanceGuard.TryAcquire(args[0], () => throw new Exception("Unexpected wake"))
            : null;
        NativeMenu? menu = null;
        return AppBuilder.Configure(() => new App { Options = options, Model = vm, Instance = instance }).UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .AfterSetup(_ => TrayIcon.MenuProperty.Changed.AddClassHandler<TrayIcon>((icon, _) => menu = icon.Menu))
            .AfterSetup(builder => Dispatcher.UIThread.Post(async () =>
            {
                var lifetime = (IClassicDesktopStyleApplicationLifetime)builder.Instance!.ApplicationLifetime!;
                var window = lifetime.Windows.Single(w => w.IsVisible);
                if (runner != null)
                {
                    window.UpdateLayout();
                    var buttons = window.GetVisualDescendants().OfType<Button>();
                    buttons.Single(b => b.Name == "Send").RaiseEvent(new(Button.ClickEvent));
                    window.UpdateLayout();
                    var bots = window.GetVisualDescendants().OfType<ComboBox>().Single();
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    bots.PropertyChanged += (_, e) =>
                    {
                        if (e.Property == Control.IsEnabledProperty && bots.IsEnabled) ready.TrySetResult();
                    };
                    if (!bots.IsEnabled) await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    buttons.Single(b => Equals(b.Content, "确认发送")).RaiseEvent(new(Button.ClickEvent));
                    while (!File.Exists(Path.Combine(args[0], "started"))) await Task.Delay(20);
                }
                window.Close();
                if (!options.Tray || !closeToTray) return;

                Assert.False(window.IsVisible);
                if (upgrade)
                {
                    File.WriteAllText(Path.Combine(args[0], "tray-hidden"), "");
                    return;
                }
                var exit = menu!.Items.OfType<NativeMenuItem>().Single(item => item.Header == "退出");
                ((INativeMenuItemExporterEventsImplBridge)exit).RaiseClicked();
            }, DispatcherPriority.Background))
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }
}
