using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Automation;

namespace GlideDesk;

public sealed class DotField : Control
{
    public override void Render(DrawingContext c)
    {
        var ink = new SolidColorBrush(Color.Parse("#303B43"));
        for (double x = Bounds.Width / 2 % 21; x < Bounds.Width; x += 21)
            for (double y = Bounds.Height / 2 % 21; y < Bounds.Height; y += 21)
                c.DrawEllipse(ink, null, new(x, y), 1, 1);
    }
}
public sealed class ScreenTile(bool empty, bool local, bool selected, bool active) : Control
{
    static SolidColorBrush Ink(string hex) => new(Color.Parse(hex));
    public override void Render(DrawingContext c)
    {
        bool lit = IsPointerOver || selected || active;
        var outline = Ink(lit ? "#69EDD0" : empty ? "#4B5D6B" : "#5A7881");
        if (empty)
        {
            c.DrawRectangle(Ink(lit ? "#1B3735" : "#191F26"),
                new Pen(outline, 1.6, new DashStyle([4, 4], 0)), new(16, 8, 132, 78), 11, 11);
            var ink = Ink(lit ? "#78F3D6" : "#9FB0BD");
            c.DrawEllipse(Ink(lit ? "#27544D" : "#29333E"), null, new(82, 47), 15, 15);
            c.DrawLine(new Pen(ink, 1.9), new(75.5, 47), new(88.5, 47));
            c.DrawLine(new Pen(ink, 1.9), new(82, 40.5), new(82, 53.5));
            return;
        }
        if (lit) c.DrawRectangle(Ink("#153F3A"), null, new Rect(0, 1, 164, 100), 13, 13);
        c.DrawRectangle(Ink("#0B1217"), new Pen(outline, 2), new Rect(5, 6, 154, 90), 9, 9);
        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = [new(Color.Parse(local?"#103F45":"#333662"),0),
                new(Color.Parse(local?"#178477":"#525FB8"),0.62),new(Color.Parse(local?"#71DDAB":"#96A8EF"),1)]
        };
        c.DrawRectangle(fill, null, new Rect(10, 11, 144, 80), 5, 5);
        using (c.PushClip(new RoundedRect(new Rect(10, 11, 144, 80), 5)))
        {
            c.DrawGeometry(Ink(local ? "#31B49C" : "#798DED"), null, Geometry.Parse("M10 87 C45 75 57 40 101 49 C122 53 137 35 154 19 L154 92 L10 92Z"));
            c.DrawGeometry(Ink(local ? "#56D8AD" : "#AFBBFF"), null, Geometry.Parse("M10 90 C48 84 68 60 103 61 C138 62 138 53 154 40 L154 93 L10 93Z"));
            c.DrawGeometry(Ink(local ? "#11675E" : "#393F86"), null, Geometry.Parse("M10 82 Q58 65 81 76 T154 66 L154 95 L10 95Z"));
            for (int i = 0; i < 9; i++)
            {
                using var shift = c.PushTransform(Matrix.CreateTranslation(0, 3 * i));
                c.DrawGeometry(null, new Pen(Ink("#45E9FFF7"), 0.8), Geometry.Parse("M10 38 Q43 4 83 27 T154 10"));
            }
        }
        c.DrawRectangle(Ink("#111A21"), new Pen(Brushes.White, 1.8), new Rect(66, 38, 32, 21), 3, 3);
        c.DrawLine(new Pen(Brushes.White, 2), new(82, 59), new(82, 64));
        c.DrawLine(new Pen(Brushes.White, 2), new(75, 64), new(89, 64));
    }
}
public partial class MainWindow
{
    static SolidColorBrush ColorOf(string s) => new(Color.Parse(s));
    string? signature;
    Peer? picked;
    Edge? preferred;
    HashSet<Peer> known = [];
    void DrawLayout(Dictionary<Edge, Peer> peers)
    {
        if (picked != null && !peers.ContainsValue(picked)) picked = null;
        if (host && preferred != null && session != null && peers.Values.Any(p => !known.Contains(p)))
        {
            preferred = null;
        }
        known = [.. peers.Values];
        var focus = session?.Focus;
        var stamp = $"{host}/{session != null}/{picked?.GetHashCode()}/{preferred}/{focus?.GetHashCode()}/" +
            string.Join("/", peers.Select(kv => $"{kv.Key}{kv.Value.GetHashCode()}"));
        if (signature != stamp)
        {
            signature = stamp;
            Map.Children.Clear();
            if (host)
            {
                foreach (Edge edge in Enum.GetValues<Edge>())
                {
                    var peer = peers.GetValueOrDefault(edge);
                    bool selected = peer != null ? picked == peer : edge == preferred;
                    int dx = edge == Edge.Left ? -203 : edge == Edge.Right ? 203 : 0;
                    int dy = edge == Edge.Top ? -129 : edge == Edge.Bottom ? 129 : 0;
                    Tile(216 + dx, 130 + dy, peer?.Name ?? edge.ToString(), peer == null, false, selected,
                        peer != null && peer == focus, () => SelectTile(peer, edge));
                }
            }
            else if (peers.Values.FirstOrDefault() is { } main)
                Tile(318, 130, main.Name, false, false, false, focus != null, null);
            Tile(!host && peers.Count > 0 ? 112 : 216, 130, Wire.Name(Environment.MachineName),
                false, true, false, focus == null, null);
        }
        CountLabel.Text = $"{peers.Count} connected";
        RemovePeer.IsVisible = host && picked != null;
        LayoutTitle.Text = host ? "Computer layout" : "This computer";
        Subtitle.Text = host ? "Place each computer on the edge where its screen sits." :
            "The host controls switching and screen positions.";
        if (!host)
        {
            HintTitle.Text = focus != null ? "Receiving input" : session?.Status ?? "Join a host";
            Hint.Text = focus != null ? (WaylandDevice.IsWayland ? "Click Disconnect or stop sharing in your desktop controls." : "Press Ctrl + Alt + Esc here to disconnect.") :
                peers.Count > 0 ? "Move the host’s pointer across the assigned edge." : "Select a nearby computer by name, then click Connect.";
        }
        else if (picked != null)
        {
            HintTitle.Text = picked.Name + "   ·   " + picked.Address + (picked.Latency >= 0 ? $"   ·   {picked.Latency} ms" : "");
            Hint.Text = "Select an edge to move this computer, or another computer to swap.";
        }
        else if (focus != null)
        {
            HintTitle.Text = "Controlling " + focus.Name;
            Hint.Text = "Move back through the same edge to return.";
        }
        else if (options.Paused) { HintTitle.Text = "Switching paused"; Hint.Text = "Resume to move between computers."; }
        else if (preferred != null)
        {
            HintTitle.Text = "Next computer · " + preferred;
            Hint.Text = session == null ? "Start sharing, then join from the other computer." : "Join from the other computer to place it here.";
        }
        else if (peers.Count > 0)
        {
            HintTitle.Text = "Ready to switch";
            Hint.Text = "Hold the pointer at a connected edge. Select a computer to reposition it.";
        }
        else
        {
            HintTitle.Text = "Add a computer"; Hint.Text = session == null ? "Choose an edge, then start sharing to pair another computer." :
                "On the other computer, choose Join and select this computer by name.";
        }
    }
    void SelectTile(Peer? peer, Edge edge)
    {
        if (picked != null)
        {
            session?.Reposition(picked, edge);
            picked = null; preferred = null;
        }
        else if (peer != null) { picked = peer; preferred = null; }
        else preferred = preferred == edge ? null : edge;
        if (session != null) session.NextEdge = preferred;
        Refresh();
    }
    void Tile(int x, int y, string name, bool empty, bool local, bool selected, bool active, Action? onClick)
    {
        var pic = new ScreenTile(empty, local, selected, active) { Width = 164, Height = empty ? 91 : 101 };
        var label = new TextBlock
        {
            Text = name,
            Width = 160,
            TextAlignment = TextAlignment.Center,
            FontSize = empty ? 13 : 14,
            FontWeight = empty ? FontWeight.Medium : FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = ColorOf(selected ? "#73F2D0" : empty ? "#A2B2C0" : "#F1F6F9")
        };
        var panel = new StackPanel { Children = { pic, label }, Spacing = 2 };
        if (local)
        {
            label.Text = "This computer";
            ToolTip.SetTip(panel, name);
        }
        Control tile = panel;
        if (onClick != null)
        {
            var button = new Button
            {
                Content = panel,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                BorderThickness = new Thickness(0)
            };
            button.Click += (_, _) => onClick();
            button.PointerEntered += (_, _) => pic.InvalidateVisual();
            button.PointerExited += (_, _) => pic.InvalidateVisual();
            AutomationProperties.SetName(button, name);
            if (session?.Focus == null) ToolTip.SetTip(button, empty ? "Place the next computer here" : "Move or disconnect " + name);
            tile = button;
        }
        Canvas.SetLeft(tile, x); Canvas.SetTop(tile, y + (empty ? 4 : 0));
        Map.Children.Add(tile);
    }
}
