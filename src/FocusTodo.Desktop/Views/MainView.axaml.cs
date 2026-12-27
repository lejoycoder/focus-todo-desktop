using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace FocusTodo.Desktop.Views;

public partial class MainView : UserControl
{
    private MainViewModel vm => (MainViewModel)DataContext!;
    private DrawerStateMachine drawer = null!;
    // UI actions and scheduled work both enter here on the dispatcher thread.
    private readonly HashSet<Task> pending = [];
    internal Task DrainAsync() => Task.WhenAll(pending);

    internal async Task Run(Func<Task> operation)
    {
        if (vm.Shutdown.IsCancellationRequested) return;
        async Task ExecuteAsync()
        {
            try { await operation(); }
            catch (OperationCanceledException) when (vm.Shutdown.IsCancellationRequested) { }
            catch (Exception e) { Report(e); }
        }
        var task = ExecuteAsync();
        pending.Add(task);
        try { await task; }
        finally { pending.Remove(task); }
    }

    public void Report(Exception e) => Notify(e.Message);

    internal void Notify(string text)
    {
        Notice.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        Notice.IsVisible = true;
    }

    public MainView() => InitializeComponent();

    public MainView(MainViewModel model, DrawerStateMachine machine) : this()
    {
        DataContext = model;
        drawer = machine;
        var appearance = (vm.Settings.Theme, vm.Settings.IncludeArchived);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(vm.NeedsCount) or nameof(vm.UndoLabel)) return;
            if (e.PropertyName == nameof(vm.Settings))
            {
                var next = (vm.Settings.Theme, vm.Settings.IncludeArchived);
                if (next == appearance) return;
                appearance = next;
            }
            Render();
        };
        ThemeButton.Click += async (_, _) => await Run(ToggleThemeAsync);
        SetupToolbar();
        AddButton.Click += (_, _) => QuickAdd();
        Notice.Click += (_, _) => Notice.IsVisible = false;
        AddHandler(KeyDownEvent, HandleKey, RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, e) => Interaction(e.Source is TextBox), RoutingStrategies.Bubble, true);
        AddHandler(LostFocusEvent, (_, _) => Interaction(false), RoutingStrategies.Bubble, true);
        Render();
    }

    public Task ToggleThemeAsync() =>
        vm.SaveSettingsAsync(vm.Settings with { Theme = vm.Settings.Theme == "dark" ? "light" : "dark" });

    private void Render()
    {
        Application.Current!.RequestedThemeVariant = vm.Settings.Theme == "light" ? ThemeVariant.Light : ThemeVariant.Dark;
        ThemeButton.Content = vm.Settings.Theme == "light" ? "\uE708" : "\uE706";
        RenderToolbar();
        Cards.Children.Clear();
        foreach (var item in vm.Open) Cards.Children.Add(Card(item));
        RenderCompleted();
    }

    private static IBrush Paint(string key) =>
        (IBrush)Application.Current!.FindResource(Application.Current!.ActualThemeVariant, key)!;

    private static TextBlock Label(string text, string color = "Ink", double size = 13) =>
        new() { Text = text, FontSize = size, Foreground = Paint(color), VerticalAlignment = VerticalAlignment.Center };

    private static StackPanel Row(double spacing = 6) => new() { Orientation = Orientation.Horizontal, Spacing = spacing };

    private static Button ActionButton(string text, Action action, string? style = null, string? tip = null)
    {
        var button = new Button { Content = text };
        if (style != null) button.Classes.Add(style);
        if (tip != null) ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    private static Grid Between(Control left, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto") };
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }
}
