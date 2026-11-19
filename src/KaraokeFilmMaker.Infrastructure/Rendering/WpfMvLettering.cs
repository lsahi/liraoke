using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using KaraokeFilmMaker.Application.Rendering;
using KaraokeFilmMaker.Domain.Lyrics;
using KaraokeFilmMaker.Domain.Projects;

namespace KaraokeFilmMaker.Infrastructure.Rendering;

internal sealed record WpfMvGlyphs(TextRange Range, Geometry Body, Geometry WithRuby,
    double Anchor, double Lift, IReadOnlyDictionary<TextRange, Rect>? HighlightBounds);

internal sealed class WpfMvLettering
{
    private static readonly Typeface Face = new(new FontFamily("Yu Gothic UI, Microsoft YaHei UI, Segoe UI"),
        FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface Serif = new(new FontFamily("Yu Mincho, MS PMincho, SimSun, Georgia"),
        FontStyles.Normal, FontWeights.DemiBold, FontStretches.Normal);
    private static readonly Typeface Light = new(new FontFamily("Yu Gothic UI Light, Microsoft YaHei UI Light, Segoe UI Light"),
        FontStyles.Normal, FontWeights.Light, FontStretches.Normal);

    public static WpfMvLettering For(ConditionalWeakTable<LyricLine, WpfMvLettering> cache,
        SubtitleLineScene entry, LyricVisualStyle style)
    {
        if (cache.TryGetValue(entry.Line, out var previous))
        {
            if (previous.RepeatIndex == entry.RepeatIndex) return previous;
            cache.Remove(entry.Line);
        }
        var layout = new WpfMvLettering(entry.Line, style, entry.RepeatIndex);
        cache.Add(entry.Line, layout);
        return layout;
    }

    private WpfMvLettering(LyricLine line, LyricVisualStyle style, int repeatIndex)
    {
        RepeatIndex = repeatIndex;
        // A line ID survives save/reopen and identifies one occurrence of a repeated lyric.
        uint seed = 2166136261u ^ (uint)style;
        foreach (byte value in line.Id.ToByteArray()) seed = unchecked((seed ^ value) * 16777619u);
        var random = new Random(unchecked((int)seed));
        // Repeats share the initial row-count phase, then rotate through the available counts.
        uint textSeed = 2166136261u ^ (uint)style;
        foreach (char c in line.PrimaryText.Trim()) textSeed = unchecked((textSeed ^ c) * 16777619u);
        int variation = (int)(textSeed % 12) + repeatIndex;
        var face = style switch { LyricVisualStyle.TypePoster => Face, LyricVisualStyle.Diorama => Light, _ => Serif };
        FormattedText Format(string text, double size) =>
            new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.White, 1);
        var groups = LyricPresentationLayout.HasCurrentSnapshot(line)
            ? LyricPresentationLayout.BuildSubtitleGroups(line, false) : JapaneseRubyBuilder.Build(line, false);
        var ruby = groups.Where(g => JapaneseRubyBuilder.ContainsKanji(g.Text) && g.Annotation.Length > 0 &&
            g.Annotation.All(c => c is >= 'ぁ' and <= 'ヿ' || char.IsWhiteSpace(c))).ToArray();
        var phrases = MvPhraseLayout.Split(line.PrimaryText, ruby, random, variation);
        var ranges = style == LyricVisualStyle.Cadenza && random.Next(4) != 0
            ? WordClusters(line.PrimaryText, phrases, ruby) : phrases;
        int minRows = ranges.Count > 6 ? 2 : 1;
        Rows = style == LyricVisualStyle.Cadenza && ranges.Count > 0
            ? minRows + variation % (Math.Min(ranges.Count, 3) - minRows + 1) : ranges.Count;
        ShiftX = random.NextDouble() * 2 - 1;
        ShiftY = random.NextDouble() * 2 - 1;
        Direction = random.Next(2) == 0 ? -1 : 1;
        Pieces = ranges.Select(Build).ToArray();

        WpfMvGlyphs Build(TextRange range)
        {
            var text = Format(line.PrimaryText.Substring(range.Start, range.Length), 96);
            var body = text.BuildGeometry(new Point());
            body.Freeze();
            GeometryGroup? combined = null;
            foreach (var group in ruby)
            {
                if (group.Range.Start < range.Start || group.Range.EndExclusive > range.EndExclusive) continue;
                var slot = text.BuildHighlightGeometry(new Point(), group.Range.Start - range.Start, group.Range.Length)?.Bounds;
                if (slot is not { Width: > 0 } box) continue;
                var label = Format(group.Annotation, 30).BuildGeometry(new Point());
                var bounds = label.Bounds;
                if (bounds.IsEmpty) continue;
                double fit = Math.Min(1, box.Width / Math.Max(1, bounds.Width));
                var matrix = new Matrix(fit, 0, 0, 1, box.X + (box.Width - bounds.Width * fit) / 2 - bounds.X * fit,
                    body.Bounds.Top - 5 - bounds.Bottom);
                label.Transform = new MatrixTransform(matrix);
                if (combined is null) { combined = new(); combined.Children.Add(body); }
                combined.Children.Add(label);
            }
            combined?.Freeze();
            Dictionary<TextRange, Rect>? highlights = null;
            if (style == LyricVisualStyle.Diorama)
            {
                highlights = [];
                foreach (var unit in line.Units.SelectMany(u => u.DisplayRanges).Distinct())
                {
                    int start = Math.Max(range.Start, unit.Start), end = Math.Min(range.EndExclusive, unit.EndExclusive);
                    if (end > start && text.BuildHighlightGeometry(new Point(), start - range.Start, end - start) is { } hit)
                        highlights[unit] = hit.Bounds;
                }
            }
            return new(range, body, combined is null ? body : combined, random.NextDouble(), random.NextDouble() - .5, highlights);
        }
    }

    public WpfMvGlyphs[] Pieces { get; }
    private int RepeatIndex { get; }
    public int Rows { get; }
    public double ShiftX { get; }
    public double ShiftY { get; }
    public int Direction { get; }

    // Give a corrected kanji compound one visual accent, and keep Latin words and punctuation attached.
    private static IReadOnlyList<TextRange> WordClusters(string text, IReadOnlyList<TextRange> phrases, RubyGroup[] ruby)
    {
        var boundaries = StringInfo.ParseCombiningCharacters(text);
        List<TextRange> result = [];
        foreach (var phrase in phrases)
        {
            int cursor = phrase.Start;
            foreach (int end in boundaries.Append(text.Length))
            {
                if (end <= cursor || end > phrase.EndExclusive) continue;
                if (end < phrase.EndExclusive)
                {
                    if (ruby.Any(g => g.Range.Start < end && end < g.Range.EndExclusive)) continue;
                    char left = text[end - 1], right = text[end];
                    if (char.IsPunctuation(right) || (left < 256 && right < 256 && !char.IsWhiteSpace(left) && !char.IsWhiteSpace(right))) continue;
                    if (end - cursor < 2 && left is >= 'ぁ' and <= 'ヿ' && right is >= 'ぁ' and <= 'ヿ') continue;
                }
                if (!string.IsNullOrWhiteSpace(text[cursor..end])) result.Add(new(cursor, end - cursor));
                cursor = end;
            }
        }
        return result.Count is > 0 and <= 14 ? result : phrases;
    }
}
