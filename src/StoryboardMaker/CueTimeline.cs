using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace StoryboardMaker;

public sealed class CueTimeline : FrameworkElement
{
    private const double Ruler = 24, Row = 25;
    private readonly List<(Item Item, int Lane)> bars = [];
    private static readonly Typeface Face = new("Microsoft YaHei UI");
    private static readonly Pen GridPen = new(Brushes.LightGray, .5);
    private static readonly Pen SelectedBar = new(Brushes.RoyalBlue, 1.5);
    private static readonly Pen Head = new(Brushes.DarkGoldenrod, 2);
    private double position, left, span = 10;
    private Guid? selection;
    private bool dirty = true;

    public event Action<double, Item?>? Picked;
    public void MarkLayoutDirty() => dirty = true;

    public void Update(IEnumerable<Item> items, double time, double duration, double window, Guid? selected)
    {
        if (dirty)
        {
            bars.Clear();
            var ends = new List<double>();
            foreach (var item in items.OrderBy(i => i.Start).ThenByDescending(i => i.End))
            {
                int lane = ends.FindIndex(end => end <= item.Start);
                if (lane < 0) { lane = ends.Count; ends.Add(item.End); }
                else ends[lane] = item.End;
                bars.Add((item, lane));
            }
            Height = Ruler + Math.Max(3, ends.Count) * Row;
            dirty = false;
        }
        span = Math.Max(.001, Math.Min(duration, window));
        left = Math.Min(Math.Floor(time / span) * span, Math.Max(0, duration - span));
        position = time;
        selection = selected;
        InvalidateVisual();
    }

    private double X(double t) => (t - left) * ActualWidth / span;
    private void Label(DrawingContext dc, string value, double x, double y, double width)
    {
        if (width < 7) return;
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11,
            Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        dc.DrawText(text, new Point(x, y));
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        int ticks = Math.Max(1, (int)(ActualWidth / 95));
        for (int i = 0; i < ticks; i++)
        {
            double t = left + i * span / ticks, x = X(t);
            dc.DrawLine(GridPen, new Point(x, Ruler - 4), new Point(x, ActualHeight));
            Label(dc, TimeSpan.FromSeconds(t).ToString(@"mm\:ss\.ff"), x + 3, 2, ActualWidth / ticks - 3);
        }
        foreach (var (item, lane) in bars)
        {
            if (item.End <= left || item.Start >= left + span) continue;
            double x = Math.Max(0, X(item.Start)), end = Math.Min(ActualWidth, X(item.End));
            var rect = new Rect(x, Ruler + lane * Row + 1, end - x, Row - 3);
            var fill = item.Kind switch { "osu" => Brushes.LightSteelBlue, "text" => Brushes.PaleTurquoise, _ => Brushes.Lavender };
            dc.DrawRoundedRectangle(fill, item.Id == selection ? SelectedBar : null, rect, 3, 3);
            Label(dc, Path.GetFileName(item.Name), x + 4, rect.Y + 3, rect.Width - 7);
        }
        dc.DrawLine(Head, new Point(X(position), 0), new Point(X(position), ActualHeight));
    }

    private (double Time, Item? Item) Hit(Point p)
    {
        double time = left + Math.Clamp(p.X / Math.Max(1, ActualWidth), 0, 1) * span;
        int lane = (int)Math.Floor((p.Y - Ruler) / Row);
        return (time, bars.FirstOrDefault(b => b.Lane == lane && b.Item.Start <= time && time < b.Item.End).Item);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var (time, item) = Hit(e.GetPosition(this));
        Picked?.Invoke(time, item);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var (_, item) = Hit(e.GetPosition(this));
        string? value = item == null ? null : $"{item.Name}\n{item.TimeLabel}";
        if (!Equals(ToolTip, value)) ToolTip = value;
    }
}
