using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FocusTodo.Desktop;
using FocusTodo.Desktop.Views;
using FocusTodo.Orca;

namespace FocusTodo.Tests;

public class UiSlimmingTests
{
    [AvaloniaFact]
    public void AllAppIconKindsHaveValidNonEmptyVectorGeometry()
    {
        Assert.Null(typeof(AppIconCatalog).GetMethod("GetGeometry", BindingFlags.Public | BindingFlags.Static));

        var kinds = Enum.GetValues<AppIconKind>();
        Assert.Equal(47, kinds.Length);
        Assert.Contains(AppIconKind.CircleAlert, kinds);

        foreach (var kind in kinds)
        {
            var data = AppIconCatalog.GetPathData(kind);
            Assert.False(string.IsNullOrWhiteSpace(data), $"Empty SVG path data for {kind}");

            var geometry = AppIconCatalog.GetGeometry(kind);
            Assert.NotNull(geometry);
            Assert.True(geometry.Bounds.Width > 0 || geometry.Bounds.Height > 0,
                $"Expected non-degenerate bounds for {kind}, got {geometry.Bounds}");
            Assert.Same(geometry, AppIconCatalog.GetGeometry(kind));
        }
    }

    [AvaloniaFact]
    public void AppIconRendersWithInheritedForegroundAndDynamicKindSwitch()
    {
        var icon = new AppIcon
        {
            Kind = AppIconKind.PanelLeftClose,
            Size = 16,
            StrokeWidth = 1.75
        };
        var host = new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Foreground = Brushes.White,
            Content = icon
        };
        var window = new Window
        {
            Width = 64,
            Height = 64,
            Background = Brushes.Black,
            Content = host
        };
        window.Show();
        try
        {
            byte[] RenderPixels()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                using var bitmap = new RenderTargetBitmap(new PixelSize(64, 64), new Vector(96, 96));
                bitmap.Render(window);
                return ReadPixels(bitmap);
            }

            var initialPixels = RenderPixels();
            Assert.Equal(new Size(16, 16), icon.Bounds.Size);
            Assert.Equal(Brushes.White, icon.Foreground);
            Assert.True(HasAnyBrightPixel(initialPixels), "Expected AppIcon to draw visible stroke pixels.");
            var initialDigest = ComputeDigest(initialPixels);

            // Switch Kind -> rendered pixel digest must change while still drawing visible stroke pixels.
            icon.Kind = AppIconKind.PanelLeftOpen;
            var switchedKindPixels = RenderPixels();
            Assert.True(HasAnyBrightPixel(switchedKindPixels), "Expected switched AppIcon to draw visible stroke pixels.");
            var switchedKindDigest = ComputeDigest(switchedKindPixels);
            Assert.NotEqual(initialDigest, switchedKindDigest);

            // Switch Kind back -> rendered pixel digest must restore identically.
            icon.Kind = AppIconKind.PanelLeftClose;
            Assert.Equal(initialDigest, ComputeDigest(RenderPixels()));

            // Switch inherited Foreground on host -> icon updates and pixel digest changes.
            var accentBrush = new SolidColorBrush(Color.FromRgb(0x4E, 0x8C, 0xFF));
            host.Foreground = accentBrush;
            var switchedForegroundPixels = RenderPixels();
            Assert.Equal(accentBrush, icon.Foreground);
            Assert.True(HasAnyVisiblePixel(switchedForegroundPixels), "Expected recolored AppIcon to draw visible pixels.");
            var switchedForegroundDigest = ComputeDigest(switchedForegroundPixels);
            Assert.NotEqual(initialDigest, switchedForegroundDigest);
            Assert.NotEqual(switchedKindDigest, switchedForegroundDigest);

            // Switch inherited Foreground back -> rendered pixel digest must restore identically.
            host.Foreground = Brushes.White;
            Assert.Equal(Brushes.White, icon.Foreground);
            Assert.Equal(initialDigest, ComputeDigest(RenderPixels()));
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void DesktopAssemblyDoesNotReferenceUrsaOrLucide()
    {
        var referenced = typeof(MainView).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name)
            .OfType<string>()
            .ToArray();

        Assert.DoesNotContain("Lucide.Avalonia", referenced, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ursa", referenced, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ursa.Themes.Semi", referenced, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(referenced, name => name.StartsWith("Irihi.Ursa", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class StubOrcaRunner(Func<string, string> respond) : IProcessRunner
    {
        public Task<string> RunAsync(ProcessStartInfo info, CancellationToken token) =>
            Task.FromResult(respond(string.Join(' ', info.ArgumentList)));
    }

    [AvaloniaFact]
    public async Task SendDialogAcceptButtonUsesNativeButtonWithIconAndSubmitsWithoutLoadingUrsa()
    {
        var temp = Directory.CreateTempSubdirectory("focus-ui-slim-send-");
        try
        {
            var sent = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var runner = new StubOrcaRunner(cmd =>
            {
                if (cmd.StartsWith("bot list "))
                    return """{"ok":true,"result":{"bots":[{"name":"Sam","id":"bot-sam"}]}}""";
                if (cmd.StartsWith("orchestration send "))
                {
                    sent.TrySetResult(cmd);
                    return """{"ok":true,"result":{"messageId":"msg-1"}}""";
                }
                if (cmd.StartsWith("bot chats "))
                    return """{"ok":true,"result":{"chats":[]}}""";
                return """{"ok":true,"result":{"items":[]}}""";
            });

            var vm = new MainViewModel(new StorePaths(temp.FullName), TimeProvider.System);
            vm.Connect(new(runner), () => Task.CompletedTask);
            var todo = new Todo("send-1", "验证发送弹窗原生按钮", 1) { Bot = new("Sam", "bot-sam") };
            await vm.AddAsync(todo);

            using var drawer = new DrawerStateMachine(TimeProvider.System);
            drawer.ShowDesktop();
            var view = new MainView(vm, drawer);
            var window = new Window { Content = view, Width = 1140, Height = 740 };
            window.Show();
            try
            {
                window.UpdateLayout();
                view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Send").RaiseEvent(new(Button.ClickEvent));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var bots = view.GetVisualDescendants().OfType<ComboBox>().Single();
                var deadline = Environment.TickCount64 + 3000;
                while (!bots.IsEnabled && Environment.TickCount64 < deadline)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }
                Assert.True(bots.IsEnabled);

                var footerButtons = view.FindControl<StackPanel>("DialogFooterButtons")!;
                var acceptButton = footerButtons.Children.OfType<Button>()
                    .Single(b => Equals(b.Content, "确认发送"));

                Assert.Equal(typeof(Button), acceptButton.GetType());
                Assert.Contains("primary", acceptButton.Classes);

                var row = Assert.Single(acceptButton.GetVisualDescendants().OfType<StackPanel>(),
                    p => p.Orientation == Orientation.Horizontal);
                var icon = Assert.Single(row.Children.OfType<AppIcon>());
                Assert.Equal(AppIconKind.Send, icon.Kind);
                Assert.Equal(Brushes.White, icon.Foreground);
                var label = Assert.Single(row.Children.OfType<TextBlock>());
                Assert.Equal("确认发送", label.Text);

                acceptButton.RaiseEvent(new(Button.ClickEvent));
                var cmd = await sent.Task.WaitAsync(TimeSpan.FromSeconds(4));
                Assert.Contains("orchestration send", cmd);
                await view.DrainAsync();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.False(view.FindControl<Border>("Overlay")!.IsVisible);

                var loaded = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetName().Name)
                    .OfType<string>()
                    .ToArray();
                Assert.DoesNotContain(loaded, n =>
                    n.Equals("Ursa", StringComparison.OrdinalIgnoreCase) ||
                    n.StartsWith("Ursa.", StringComparison.OrdinalIgnoreCase) ||
                    n.StartsWith("Irihi.Ursa", StringComparison.OrdinalIgnoreCase) ||
                    n.Equals("Lucide.Avalonia", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task ItemTooltipIsLazilyBuiltOnFirstOpenAndPreservesRichContent()
    {
        var temp = Directory.CreateTempSubdirectory("focus-ui-slim-tooltip-");
        try
        {
            var vm = new MainViewModel(new StorePaths(temp.FullName), TimeProvider.System);
            await vm.AddAsync(new Todo("needs-1", "决策待办", 1)
            {
                BotItem = new("Shirley", 408)
                {
                    Status = "needs_you",
                    Summary = "请选择方案",
                    Detail = "请选择最终方案：\n\nA 方案一（推荐）\nB 方案二\nC 方案三"
                }
            });
            await vm.AddAsync(new Todo("prog-1", "进行中待办", 2)
            {
                BotItem = new("小星", 304)
                {
                    Status = "in_progress",
                    Summary = "正在执行回归验证"
                }
            });

            using var drawer = new DrawerStateMachine(TimeProvider.System);
            drawer.ShowDesktop();
            var view = new MainView(vm, drawer);
            var window = new Window { Content = view, Width = 1140, Height = 740 };
            window.Show();
            try
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var cards = view.FindControl<StackPanel>("Cards")!;
                var needsBtn = cards.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Classes.Contains("needs-you-strip"));
                var progBtn = cards.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Classes.Contains("orca-strip") && !b.Classes.Contains("needs-you-strip"));

                // Before hover/open: lightweight non-Control placeholder only (no prebuilt rich visual tree).
                Assert.NotNull(ToolTip.GetTip(needsBtn));
                Assert.IsNotAssignableFrom<Control>(ToolTip.GetTip(needsBtn));
                Assert.NotNull(ToolTip.GetTip(progBtn));
                Assert.IsNotAssignableFrom<Control>(ToolTip.GetTip(progBtn));

                // First open materializes rich tooltip control on demand.
                ToolTip.SetIsOpen(needsBtn, true);
                Control materializedNeeds;
                try
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Assert.True(ToolTip.GetIsOpen(needsBtn));
                    materializedNeeds = Assert.IsAssignableFrom<Control>(ToolTip.GetTip(needsBtn));
                    var texts = materializedNeeds.GetLogicalDescendants().OfType<TextBlock>()
                        .Select(t => t.Text).ToList();
                    Assert.Contains(texts, t => t?.Contains("Shirley #408") == true);
                    Assert.Contains("Needs you", texts);
                    Assert.Contains(texts, t => t?.Contains("A 方案一") == true);
                    Assert.Contains("推荐", texts);
                    Assert.Contains(texts, t => t?.Contains("C 方案三") == true);
                }
                finally
                {
                    ToolTip.SetIsOpen(needsBtn, false);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                }

                // Unhovered sibling card still has not built its rich tooltip tree.
                Assert.IsNotAssignableFrom<Control>(ToolTip.GetTip(progBtn));

                // Reopening reuses the already built tooltip control cleanly.
                ToolTip.SetIsOpen(needsBtn, true);
                try
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    Assert.True(ToolTip.GetIsOpen(needsBtn));
                    Assert.Same(materializedNeeds, ToolTip.GetTip(needsBtn));
                }
                finally
                {
                    ToolTip.SetIsOpen(needsBtn, false);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                }

                // Opening the second card builds its tooltip on demand as well.
                ToolTip.SetIsOpen(progBtn, true);
                try
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    Assert.True(ToolTip.GetIsOpen(progBtn));
                    var progTip = Assert.IsAssignableFrom<Control>(ToolTip.GetTip(progBtn));
                    var progTexts = progTip.GetLogicalDescendants().OfType<TextBlock>()
                        .Select(t => t.Text).ToList();
                    Assert.Contains(progTexts, t => t?.Contains("小星 #304") == true);
                    Assert.Contains(progTexts, t => t?.Contains("正在执行回归验证") == true);
                }
                finally
                {
                    ToolTip.SetIsOpen(progBtn, false);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                }
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task CardTextOverflowUpdatesDynamicallyOnWidthChangeWithoutLayoutUpdated()
    {
        var temp = Directory.CreateTempSubdirectory("focus-ui-slim-overflow-");
        try
        {
            var vm = new MainViewModel(new StorePaths(temp.FullName), TimeProvider.System);
            await vm.SaveSettingsAsync(vm.Settings with { SidebarCollapsed = true });
            // ~95 CJK chars: fits within 3 lines at 1140px desktop width, overflows 3 lines at 420px width.
            var singleLine = string.Concat(Enumerable.Repeat("动态宽度文本换行折叠检测", 8));
            // Body prose ~70 CJK chars + 1 subtask: fits within 2 lines at 1140px, overflows 2 lines at 420px.
            var bodyWithSubtask = "正文动态折行标题\n" + string.Concat(Enumerable.Repeat("正文段落在窄窗折行截断测试", 6)) + "\n- [ ] 单条子任务";
            await vm.AddAsync(new Todo("single", singleLine, 1));
            await vm.AddAsync(new Todo("multi", bodyWithSubtask, 2));

            using var drawer = new DrawerStateMachine(TimeProvider.System);
            drawer.ShowDesktop();
            var view = new MainView(vm, drawer);
            var window = new Window { Content = view, Width = 1140, Height = 740 };
            window.Show();
            try
            {
                void Pump()
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }

                Button ExpandOf(string id) => view.FindControl<StackPanel>("Cards")!
                    .GetVisualDescendants().OfType<Border>()
                    .Single(b => b.Tag is Todo t && t.Id == id)
                    .GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Name == "ExpandText");

                Pump();
                Assert.False(ExpandOf("single").IsVisible);
                Assert.False(ExpandOf("multi").IsVisible);

                // Narrow window dynamically (no card rebuild) -> both cards detect truncation and show ExpandText.
                window.Width = 420;
                Pump();
                Assert.True(ExpandOf("single").IsVisible);
                Assert.True(ExpandOf("multi").IsVisible);

                // Toggle expand and collapse while narrow.
                var singleBefore = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants().OfType<Border>()
                    .Single(b => b.Tag is Todo t && t.Id == "single").Bounds.Height;
                ExpandOf("single").RaiseEvent(new(Button.ClickEvent));
                Pump();
                var singleExpanded = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants().OfType<Border>()
                    .Single(b => b.Tag is Todo t && t.Id == "single").Bounds.Height;
                Assert.True(singleExpanded > singleBefore);

                ExpandOf("single").RaiseEvent(new(Button.ClickEvent));
                Pump();
                Assert.True(ExpandOf("single").IsVisible);

                // Widen window back dynamically -> both cards hide ExpandText cleanly.
                window.Width = 1140;
                Pump();
                Assert.False(ExpandOf("single").IsVisible);
                Assert.False(ExpandOf("multi").IsVisible);

                // Switch to narrow drawer mode -> truncation detected cleanly too.
                drawer.ShowDrawer();
                window.Width = 360;
                Pump();
                Assert.True(ExpandOf("single").IsVisible);
                Assert.True(ExpandOf("multi").IsVisible);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static byte[] ReadPixels(RenderTargetBitmap bitmap)
    {
        int width = bitmap.PixelSize.Width;
        int height = bitmap.PixelSize.Height;
        int stride = width * 4;
        var buffer = new byte[stride * height];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(0, 0, width, height), handle.AddrOfPinnedObject(), buffer.Length, stride);
        }
        finally
        {
            handle.Free();
        }
        return buffer;
    }

    private static string ComputeDigest(byte[] pixels) =>
        Convert.ToHexString(SHA256.HashData(pixels));

    private static bool HasAnyBrightPixel(byte[] buffer)
    {
        for (int i = 0; i < buffer.Length; i += 4)
        {
            if (buffer[i] > 180 && buffer[i + 1] > 180 && buffer[i + 2] > 180)
                return true;
        }
        return false;
    }

    private static bool HasAnyVisiblePixel(byte[] buffer)
    {
        for (int i = 0; i < buffer.Length; i += 4)
        {
            if (buffer[i] > 120 || buffer[i + 1] > 120 || buffer[i + 2] > 120)
                return true;
        }
        return false;
    }
}
