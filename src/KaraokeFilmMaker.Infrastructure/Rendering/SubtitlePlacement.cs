using System.Globalization;
using System.Windows;
using System.Windows.Media;
using KaraokeFilmMaker.Application.Rendering;
using KaraokeFilmMaker.Domain.Projects;

namespace KaraokeFilmMaker.Infrastructure.Rendering;

// Font-driven, bottom-anchored rows. SafeAreaRatio is retained only in project files for compatibility.
internal sealed record SubtitlePlacement(double Margin, double BottomPadding, double RowHeight, double RowGap, double MaxTextHeight)
{
    public void PushLine(DrawingContext context, SubtitleLineScene line, double width, double height,
        double textWidth, double textHeight, double cue)
    {
        if (line.VisualPose is { } pose)
        {
            double scale = pose.Scale * Math.Min(1, height * .19 / Math.Max(1, textHeight));
            double x = Margin + (width - 2 * Margin - textWidth * scale) * pose.HorizontalAnchor;
            double y = height * pose.CenterY - textHeight * scale / 2;
            context.PushOpacity(pose.Opacity);
            context.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
            // Clip the entire painted lyric (including ruby and role bands) at one moving edge.
            if (pose.Reveal < 1)
                context.PushClip(new RectangleGeometry(new Rect(-width, -height, width + textWidth * pose.Reveal, height * 3)));
        }
        else
        {
            double x = line.Slot == SubtitleSlot.TopLeft ? Margin + cue : width - Margin - textWidth;
            context.PushTransform(new TranslateTransform(x, Y(line.Slot, textHeight, height)));
        }
    }

    public static void PopLine(DrawingContext context, SubtitleLineScene line)
    {
        context.Pop();
        if (line.VisualPose is { Reveal: < 1 }) { context.Pop(); }
        if (line.VisualPose is not null) { context.Pop(); }
    }

    public double Y(SubtitleSlot slot, double textHeight, double canvasHeight) =>
        canvasHeight - BottomPadding - textHeight - (slot == SubtitleSlot.TopLeft ? RowHeight + RowGap : 0);

    public static SubtitlePlacement Create(SubtitleStyle style, double width, double height)
    {
        double scale = Math.Min(width, height) / 1080;
        double margin = Math.Max(12 * scale, width * style.MarginRatio);
        double padding = Math.Max(margin * 0.25, (style.OutlineWidth + style.ShadowOffset + 2) * scale);
        double gap = Math.Max(8 * scale, Math.Max(margin * 0.25, (2 * style.OutlineWidth + style.ShadowOffset) * scale));
        double maxHeight = Math.Max(1, (height - padding * 2 - gap) / 2);
        var face = new Typeface(new FontFamily(SystemFontCatalog.Resolve(style.FontFamily)), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        double Measure(double size) => new FormattedText("国Agあ", CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, face, Math.Max(1, size * scale), Brushes.White, 1).Height;
        // Reserve the auxiliary row consistently, including Japanese lines without kanji.
        double rowHeight = Math.Min(maxHeight, Measure(style.PrimaryFontSize) + Measure(style.AnnotationFontSize) + style.LineGap * scale);
        return new(margin, padding, rowHeight, gap, maxHeight);
    }
}
