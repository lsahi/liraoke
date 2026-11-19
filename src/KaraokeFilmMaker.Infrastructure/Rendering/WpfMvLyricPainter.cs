using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using KaraokeFilmMaker.Application.Rendering;
using KaraokeFilmMaker.Domain.Lyrics;
using KaraokeFilmMaker.Domain.Projects;
using KaraokeFilmMaker.Domain.Time;

namespace KaraokeFilmMaker.Infrastructure.Rendering;

internal sealed class WpfMvLyricPainter
{
    private readonly Dictionary<LyricVisualStyle, ConditionalWeakTable<LyricLine, WpfMvLettering>> _layouts = [];
    private readonly WpfTypePosterPainter _poster = new();
    private static readonly Pen Outline = PenFor(Color.FromArgb(220, 31, 42, 67), 2.4);
    private static readonly Pen Glow = PenFor(Color.FromArgb(83, 153, 194, 253), 8);
    private static readonly Pen Guide = PenFor(Color.FromArgb(165, 161, 208, 214), 1.4);
    private static readonly Pen WarmGlow = PenFor(Color.FromArgb(105, 255, 183, 58), 8);
    private static readonly RadialGradientBrush Halo = MakeHalo();

    public void Draw(DrawingContext dc, SubtitleScene scene, ProjectTime time, double width, double height,
        LyricVisualStyle style, bool ruby)
    {
        if (width <= 0 || height <= 0) return;
        if (!_layouts.TryGetValue(style, out var cache)) _layouts.Add(style, cache = new());
        if (style == LyricVisualStyle.TypePoster)
        {
            _poster.Draw(dc, scene, time, width, height, ruby, cache);
            return;
        }
        double size = Math.Min(width, height);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
        if (style == LyricVisualStyle.Diorama) DrawRings(dc, time.TotalSeconds, width, height);
        foreach (var entry in scene.Lines)
        {
            var layout = WpfMvLettering.For(cache, entry, style);
            var pose = entry.VisualPose!;
            double fraction = Math.Clamp((time - entry.Line.Timing.Start).TotalSeconds / entry.Line.Timing.Duration.TotalSeconds, 0, 1);
            double centerY = height * (pose.CenterY + layout.ShiftY * (scene.Lines.Count > 1 ? .018 : .08));
            dc.PushOpacity(pose.Opacity);
            if (style == LyricVisualStyle.Diorama)
            {
                double rowHeight = size * (scene.Lines.Count > 1 ? .19 : .37) / Math.Max(1, layout.Rows);
                for (int i = 0; i < layout.Pieces.Length; i++)
                {
                    var piece = layout.Pieces[i];
                    var glyphs = ruby ? piece.WithRuby : piece.Body;
                    if (glyphs.Bounds.IsEmpty) continue;
                    double pan = layout.Direction * .025 * Math.Sin(fraction * Math.PI * 2);
                    double x = width * (.5 + layout.ShiftX * .10 + (piece.Anchor - .5) * .16 + pan);
                    double y = centerY + rowHeight * (i - (layout.Rows - 1) * .5 + piece.Lift * .08);
                    dc.PushTransform(new RotateTransform(layout.Direction * (2 - 4 * fraction), x, y));
                    Place(dc, glyphs.Bounds, x, y, 1.86 * Math.Min(x, width - x),
                        Math.Min(size * .11 * pose.Scale, rowHeight * .79));
                    dc.DrawGeometry(null, Glow, glyphs);
                    dc.DrawGeometry(Brushes.AliceBlue, Outline, glyphs);
                    DrawHighlights(dc, entry, piece, glyphs);
                    dc.Pop();
                    dc.Pop();
                }
            }
            else
            {
                var pieces = layout.Pieces;
                for (int i = 0; i < pieces.Length; i++)
                {
                    var piece = pieces[i];
                    var glyphs = ruby ? piece.WithRuby : piece.Body;
                    if (glyphs.Bounds.IsEmpty) continue;
                    double offset = pieces.Length == 1 ? .5 : i / (double)(pieces.Length - 1);
                    double sung = PhraseProgress(entry, piece.Range, fraction);
                    if (style == LyricVisualStyle.Partita)
                    {
                        double x = width * (.5 + layout.ShiftX * .13 + layout.Direction * .17 * (offset - .5) + (piece.Anchor - .5) * .10);
                        double step = size * .42 / layout.Rows;
                        double y = centerY + step * (i - (layout.Rows - 1) * .5 + piece.Lift * .08 + .08 * (1 - sung));
                        double pulse = Math.Sin(Math.PI * sung);
                        double h = Math.Min(step * .78, size * (.088 + i * .012 + .025 * pulse));
                        double maxWidth = Math.Min(width * .68, 1.8 * Math.Min(x, width - x));
                        double fit = Math.Min(maxWidth / glyphs.Bounds.Width, h / glyphs.Bounds.Height);
                        double right = x + glyphs.Bounds.Width * fit / 2 + size * .04;
                        double baseY = y + glyphs.Bounds.Height * fit / 2 + size * .009;
                        dc.DrawLine(Guide, new Point(2 * x - right, baseY), new Point(right, baseY));
                        dc.DrawLine(Guide, new Point(right, baseY - size * .013), new Point(right, baseY + size * .008));
                        Place(dc, glyphs.Bounds, x, y, maxWidth, h);
                        if (pulse > .05) dc.DrawGeometry(null, WarmGlow, glyphs);
                        dc.DrawGeometry(pulse > .05 ? Brushes.Gold : Brushes.WhiteSmoke, Outline, glyphs);
                        dc.Pop();
                    }
                    else
                    {
                        int columns = (pieces.Length + layout.Rows - 1) / layout.Rows;
                        int column = i / layout.Rows, row = i % layout.Rows;
                        double slide = layout.Direction * Math.Sin(column * 1.7 + layout.ShiftX);
                        double x = width * (.14 + .08 * layout.ShiftX + .72 * (column + .38 + piece.Anchor * .24) / columns);
                        double y = centerY + size * ((row - (layout.Rows - 1) * .5) * .15 +
                            .023 * slide + piece.Lift * .016 + .014 * (1 - sung));
                        double pulse = Math.Sin(Math.PI * sung);
                        double h = size * (.083 + .019 * (1 + slide) + .020 * pulse);
                        if (pulse > .04) dc.DrawEllipse(Halo, null, new Point(x, y), h * .94, h * .82);
                        dc.PushTransform(new RotateTransform(slide * 6 * (1 - sung), x, y));
                        Place(dc, glyphs.Bounds, x, y, width * .55 / columns, h);
                        if (pulse > .04) dc.DrawGeometry(null, WarmGlow, glyphs);
                        dc.DrawGeometry(pulse > .04 ? Brushes.Gold : Brushes.WhiteSmoke, Outline, glyphs);
                        dc.Pop();
                        dc.Pop();
                    }
                }
            }
            dc.Pop();
        }
        dc.Pop();
    }

    private static double PhraseProgress(SubtitleLineScene entry, TextRange phrase, double fraction)
    {
        double sum = 0;
        int count = 0;
        foreach (var highlight in entry.Highlights)
        {
            if (!highlight.DisplayRanges.Any(r => r.Start < phrase.EndExclusive && phrase.Start < r.EndExclusive)) continue;
            sum += highlight.Progress;
            count++;
        }
        if (count > 0) return sum / count;
        return Math.Clamp((fraction * entry.Line.PrimaryText.Length - phrase.Start) / phrase.Length, 0, 1);
    }

    private static void DrawHighlights(DrawingContext dc, SubtitleLineScene entry, WpfMvGlyphs piece, Geometry glyphs)
    {
        var clip = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var highlight in entry.Highlights)
        foreach (var range in highlight.DisplayRanges)
        {
            if (highlight.Progress <= 0 || !piece.HighlightBounds!.TryGetValue(range, out var rect)) continue;
            int start = Math.Max(range.Start, piece.Range.Start), end = Math.Min(range.EndExclusive, piece.Range.EndExclusive);
            double progress = Math.Clamp((range.Length * highlight.Progress - (start - range.Start)) / (end - start), 0, 1);
            if (progress <= 0) continue;
            clip.Children.Add(new RectangleGeometry(new Rect(rect.X, glyphs.Bounds.Top,
                rect.Width * progress, glyphs.Bounds.Height)));
        }
        if (clip.Children.Count == 0) return;
        dc.PushClip(clip);
        dc.DrawGeometry(Brushes.PaleTurquoise, null, glyphs);
        dc.Pop();
    }

    private static void Place(DrawingContext dc, Rect box, double x, double y, double maxWidth, double maxHeight)
    {
        double scale = Math.Min(maxWidth / Math.Max(1, box.Width), maxHeight / Math.Max(1, box.Height));
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale,
            x - scale * (box.X + box.Width / 2), y - scale * (box.Y + box.Height / 2)));
    }

    private static void DrawRings(DrawingContext dc, double seconds, double width, double height)
    {
        double size = Math.Min(width, height);
        double yaw = Math.Sin(seconds * .32) * .22;
        for (int ring = 0; ring < 8; ring++)
        {
            double depth = (ring + 8 - seconds * .48 % 8) % 8;
            double radius = size * 1.35 / (1.3 + depth);
            dc.PushOpacity(.50 * Math.Min(1, depth) * Math.Min(1, 8 - depth));
            for (int dot = 0; dot < 40; dot++)
            {
                double angle = dot * Math.Tau / 40 + ring * .14 + seconds * .09;
                double x = width * .5 + radius * (1.42 * Math.Cos(angle) + yaw);
                double y = height * .48 + radius * (.74 * Math.Sin(angle) + yaw * Math.Cos(angle));
                double r = Math.Max(.6, radius * .007);
                if (dot % 13 == 0 && ring % 2 == 0)
                {
                    // Fold a small lattice in depth so the near and far faces drift past the lyric plane.
                    double tilt = angle + seconds * .18;
                    for (int col = -2; col <= 2; col++)
                    for (int row = -2; row <= 2; row++)
                    {
                        double dx = col * Math.Cos(tilt) - Math.Abs(row) * .55 * Math.Sin(tilt);
                        double dy = row * .8 + col * Math.Sin(tilt) * .35;
                        dc.DrawEllipse(Brushes.AliceBlue, null, new Point(x + dx * r * 4, y + dy * r * 4), r, r);
                    }
                }
                else dc.DrawEllipse(dot % 4 == 0 ? Brushes.WhiteSmoke : Brushes.LightSkyBlue, null, new Point(x, y), r, r);
            }
            dc.Pop();
        }
    }

    private static Pen PenFor(Color color, double width)
    {
        var pen = new Pen(new SolidColorBrush(color), width) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static RadialGradientBrush MakeHalo()
    {
        var brush = new RadialGradientBrush(Color.FromArgb(150, 255, 200, 81), Colors.Transparent);
        brush.Freeze();
        return brush;
    }
}
