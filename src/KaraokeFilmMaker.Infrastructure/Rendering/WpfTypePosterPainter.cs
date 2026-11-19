using System.Runtime.CompilerServices;
using KaraokeFilmMaker.Domain.Lyrics;
using System.Windows;
using System.Windows.Media;
using KaraokeFilmMaker.Application.Rendering;
using KaraokeFilmMaker.Domain.Time;

namespace KaraokeFilmMaker.Infrastructure.Rendering;

internal sealed class WpfTypePosterPainter
{
    private static readonly Pen Outline = MakePen(Color.FromArgb(175, 20, 43, 69), 2.4);
    private static readonly Pen Echo = MakePen(Color.FromArgb(128, 161, 231, 247), 1.1);

    public void Draw(DrawingContext dc, SubtitleScene scene, ProjectTime time, double width, double height, bool ruby,
        ConditionalWeakTable<LyricLine, WpfMvLettering> cache)
    {
        if (width <= 0 || height <= 0) { return; }
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
        foreach (var item in scene.Lines)
        {
            var pose = item.VisualPose!;
            var layout = WpfMvLettering.For(cache, item, KaraokeFilmMaker.Domain.Projects.LyricVisualStyle.TypePoster);
            var pieces = layout.Pieces;
            double duration = item.Line.Timing.Duration.TotalSeconds;
            double elapsed = (time - item.Line.Timing.Start).TotalSeconds;
            double entrance = Math.Min(.54, duration * .28);
            bool right = pose.HorizontalAnchor > .5;
            for (int i = 0; i < pieces.Length; i++)
            {
                var glyphs = ruby ? pieces[i].WithRuby : pieces[i].Body;
                var bounds = glyphs.Bounds;
                if (bounds.IsEmpty || bounds.Height <= 0) { continue; }
                double enter = Math.Clamp((elapsed / entrance - i * .12) / .76, 0, 1);
                double drift = (1 - enter) * (1 - enter);
                double maxHeight = Math.Min(width, height) * (i == 0 ? .145 : .084);
                if (pieces.Length >= 4) maxHeight *= .85;
                double scale = Math.Min(maxHeight / bounds.Height, width * .76 / Math.Max(1, bounds.Width));
                double anchor = .04 + .92 * pieces[i].Anchor;
                if (right) { anchor = 1 - anchor; }
                double x = width * .05 + (width * .9 - bounds.Width * scale) * anchor;
                double spacing = pieces.Length >= 4 ? .103 : .135;
                double y = height * (pose.CenterY + .060 * layout.ShiftY) + Math.Min(width, height) *
                    ((i - (pieces.Length - 1) * .5) * spacing + pieces[i].Lift * .014 + drift * .025);
                dc.PushOpacity(pose.Opacity * enter);
                dc.PushTransform(new TranslateTransform(x, y - bounds.Height * scale / 2));
                dc.PushTransform(new ScaleTransform(scale, scale));
                dc.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
                if (i == 0)
                {
                    dc.PushTransform(new TranslateTransform(right ? -7 : 7, -5));
                    dc.DrawGeometry(null, Echo, glyphs);
                    dc.Pop();
                }
                dc.DrawGeometry(i == 1 ? Brushes.LightCyan : Brushes.WhiteSmoke, Outline, glyphs);
                dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
            }
        }
        dc.Pop();
    }

    private static Pen MakePen(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }
}
