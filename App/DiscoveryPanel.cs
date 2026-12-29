using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace GlideDesk;

public partial class MainWindow
{
    bool manual;
    long nextSearch;
    CancellationTokenSource? scan;
    Window? badge;
    Peer? lastBadge;
    void CancelSearch() { scan?.Cancel(); scan = null; }
    async void Search()
    {
        if (host || manual || session != null || closing) return;
        CancelSearch();
        using var current = new CancellationTokenSource();
        scan = current;
        nextSearch = Environment.TickCount64 + 6000;
        Rescan.IsEnabled = false;
        var previous = (Machines.SelectedItem as Nearby)?.Address;
        Machines.IsVisible = false; Machines.ItemsSource = null;
        Searching.Text = "Looking for shared computers…"; Searching.IsVisible = true;
        try
        {
            Nearby[] hosts;
            hosts = await Task.Run(() => Discovery.Find(current.Token));
            if (scan != current) return;
            Machines.ItemsSource = hosts;
            Machines.IsVisible = hosts.Length > 0;
            Searching.IsVisible = hosts.Length == 0;
            Searching.Text = "No hosts found. Start sharing on another computer, then refresh.";
            Machines.SelectedItem = hosts.FirstOrDefault(p => p.Address == previous) ?? (hosts.Length == 1 ? hosts[0] : null);
            Refresh();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { Searching.Text = "Discovery is unavailable. You can still enter the host address."; }
        finally { if (current == scan) { scan = null; Rescan.IsEnabled = true; } }
    }
    void UpdateBadge(Peer? focused)
    {
        if (lastBadge == focused) return;
        lastBadge = focused;
        badge?.Close(); badge = null;
        if (focused == null || closing || (Screens.Primary ?? Screens.All.FirstOrDefault()) is not { } screen) return;
        var label = new TextBlock
        {
            Text = "Controlling  " + focused.Name + "     ·     " + (OperatingSystem.IsMacOS() ? "Control + Option" : "Ctrl + Alt") + " + Esc to return",
            Foreground = ColorOf("#86F4D7"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            FontWeight = FontWeight.SemiBold,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(10, 0)
        };
        var area = screen.WorkingArea.Width > 0 ? screen.WorkingArea : screen.Bounds;
        var at = new PixelPoint(area.X + (area.Width - (int)(460 * screen.Scaling)) / 2, area.Y + (int)(12 * screen.Scaling));
        badge = new Window
        {
            Title = "GlideDesk • " + focused.Name,
            ShowActivated = false,
            ShowInTaskbar = false,
            Topmost = true,
            SystemDecorations = SystemDecorations.None,
            CanResize = false,
            Width = 460,
            Height = 42,
            Position = at,
            Background = ColorOf("#102B29"),
            Content = label
        };
        badge.Show();
        badge.Position = at;
    }
}
