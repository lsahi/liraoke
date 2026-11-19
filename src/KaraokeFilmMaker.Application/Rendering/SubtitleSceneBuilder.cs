using KaraokeFilmMaker.Domain.Lyrics;
using KaraokeFilmMaker.Domain.Projects;
using KaraokeFilmMaker.Domain.Time;
using System.Runtime.CompilerServices;
using System.Text;

namespace KaraokeFilmMaker.Application.Rendering;

public enum SubtitleSlot
{
    TopLeft,
    BottomRight,
}

public sealed record SubtitleHighlight(IReadOnlyList<TextRange> DisplayRanges, double Progress);

public sealed record LyricVisualPose(double CenterY, double Scale, double Opacity,
    double HorizontalAnchor = .5, double Reveal = 1);

public sealed record SubtitleLineScene(
    LyricLine Line,
    SubtitleSlot Slot,
    bool IsActive,
    IReadOnlyList<SubtitleHighlight> Highlights,
    double AuxiliaryProgress,
    LyricLanguage Language = LyricLanguage.Chinese,
    IReadOnlyDictionary<Guid, double>? UnitProgress = null,
    double? EntranceProgress = null,
    LyricVisualPose? VisualPose = null,
    int RepeatIndex = 0);

public sealed record SubtitleScene(IReadOnlyList<SubtitleLineScene> Lines);

public sealed class SubtitleSceneBuilder
{
    public const double PreviewLeadSeconds = 6;
    private LyricDocument? _visualDocument;
    private LyricLine[] _visualLines = [];
    private bool[] _alternateLane = [];
    private int[] _repeatIndices = [];

    public SubtitleScene BuildMvScene(KaraokeProject project, ProjectTime time) =>
        project.LyricVisualStyle == LyricVisualStyle.None ? new([])
            : BuildVisual(project.Lyrics, time, project.LyricVisualStyle);

    public static bool HasDisplayTime(LyricLine line) => !line.IsInstrumental
        && !string.IsNullOrWhiteSpace(line.PrimaryText) && line.Timing.Duration.Microseconds > 0;

    private SubtitleScene BuildVisual(LyricDocument document, ProjectTime time, LyricVisualStyle style)
    {
        if (!ReferenceEquals(_visualDocument, document))
        {
            _visualLines = document.Lines.Where(HasDisplayTime).OrderBy(line => line.Timing.Start).ToArray();
            _alternateLane = new bool[_visualLines.Length];
            _repeatIndices = new int[_visualLines.Length];
            var repeats = new Dictionary<string, int>(StringComparer.Ordinal);
            ProjectTime mainLaneEnd = ProjectTime.Zero;
            for (int i = 0; i < _visualLines.Length; i++)
            {
                string lyric = _visualLines[i].PrimaryText.Trim();
                _repeatIndices[i] = repeats.GetValueOrDefault(lyric);
                repeats[lyric] = _repeatIndices[i] + 1;
                _alternateLane[i] = _visualLines[i].Timing.Start < mainLaneEnd;
                if (!_alternateLane[i]) { mainLaneEnd = _visualLines[i].Timing.End; }
            }
            _visualDocument = document;
        }
        if (_visualLines.Length == 0) { return new([]); }

        // Find the last started line. The transition is sampled from song time, including after a seek.
        int lo = 0, hi = _visualLines.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_visualLines[mid].Timing.Start <= time) { lo = mid + 1; }
            else { hi = mid; }
        }
        int current = Math.Max(0, lo - 1);
        double seconds = time.TotalSeconds;
        double cursor = current;
        if (style == LyricVisualStyle.FocusScroll && current + 1 < _visualLines.Length)
        {
            double nextStart = _visualLines[current + 1].Timing.Start.TotalSeconds;
            double sweep = Math.Min(.45, nextStart - _visualLines[current].Timing.Start.TotalSeconds);
            if (sweep > 0) { cursor += Smooth(1 - (nextStart - seconds) / sweep); }
        }
        List<SubtitleLineScene> visible = [];
        for (int index = Math.Max(current - 1, 0); index <= Math.Min(current + 2, _visualLines.Length - 1); index++)
        {
            var line = _visualLines[index];
            double before = line.Timing.Start.TotalSeconds - seconds;
            double after = seconds - line.Timing.End.TotalSeconds;
            bool active = before <= 0 && after < 0;
            var pose = style == LyricVisualStyle.FocusScroll ? FocusPose(index - cursor, before, after)
                : active ? PhrasePose(style, index, _alternateLane[index], -before, -after) : null;
            if (pose is null || pose.Opacity <= 0 || pose.Reveal <= 0) { continue; }
            // Imported LRC units may have evenly estimated durations. Only colour actual applied timings.
            bool timedUnits = style != LyricVisualStyle.TypePoster && active && line.IsHighlightEnabled && line.Units.Count > 0
                && line.Units.All(unit => unit.IsConfirmed || unit.IsAutoTimed);
            visible.Add(new(line, SubtitleSlot.TopLeft, active, timedUnits ? BuildHighlights(line, time) : [],
                timedUnits ? AuxiliaryProgress(line, time) : 0, document.Language, VisualPose: pose, RepeatIndex: _repeatIndices[index]));
        }
        return new(visible);

    }

    private static LyricVisualPose FocusPose(double offset, double before, double after)
    {
        double visibility = Smooth((1.4 - before) / .4) * Smooth((.5 - after) / .5) * Smooth(2 - Math.Abs(offset));
        double focus = Math.Max(0, 1 - Math.Abs(offset));
        return new(.5 + .22 * offset, .82 + .18 * focus, visibility * (.48 + .52 * focus));
    }

    private static LyricVisualPose PhrasePose(LyricVisualStyle style, int index, bool alternateLane,
        double elapsed, double remaining)
    {
        // Short syllabic phrases still have a fully legible hold between entrance and exit.
        double quarter = (elapsed + remaining) * .25;
        double enter = Smooth(elapsed / Math.Min(.42, quarter));
        double exit = Smooth(remaining / Math.Min(.28, quarter));
        bool left = index % 2 == 0;
        return style switch
        {
            LyricVisualStyle.CinemaFade => new((alternateLane ? .56 : .80) + .035 * (1 - enter),
                1, enter * exit),
            LyricVisualStyle.SideDuet => new(left ? .35 : .66, .94 + .06 * enter,
                enter * exit, left ? .12 * enter : 1 - .12 * enter),
            LyricVisualStyle.WipeReveal => new(alternateLane ? .69 : .43, 1, exit, .08, enter),
            LyricVisualStyle.TypePoster => new(alternateLane ? .72 : .31, 1, exit, left ? .1 : .9),
            LyricVisualStyle.Cadenza => new(alternateLane ? .73 : .39, .94 + .06 * enter, enter * exit, left ? .4 : .6),
            LyricVisualStyle.Partita => new(alternateLane ? .73 : .38, 1, exit, left ? .10 : .16),
            LyricVisualStyle.Diorama => new(alternateLane ? .68 : .48, .92 + .08 * enter, enter * exit),
            _ => throw new ArgumentOutOfRangeException(nameof(style)),
        };
    }

    private static double Smooth(double value)
    {
        double x = Math.Clamp(value, 0, 1);
        return x * x * (3 - 2 * x);
    }

    public SubtitleScene Build(LyricDocument document, ProjectTime time)
    {
        var timed = document.Lines.Select((line, index) => (Line: line, Index: index))
            .Where(item => HasDisplayTime(item.Line))
            .OrderBy(item => item.Line.Timing.Start).ThenBy(item => item.Index).ToArray();
        List<SubtitleLineScene> visible = [];
        var active = Enumerable.Range(0, timed.Length)
            .Where(index => timed[index].Line.Timing.Start <= time && time < timed[index].Line.Timing.End)
            .Take(2).ToArray();
        if (active.Length > 0)
        {
            foreach (int index in active) Add(timed[index].Line, index, isActive: true);
            int next = active[^1] + 1;
            if (active.Length == 1 && next < timed.Length && timed[next].Line.Timing.Start > time)
            {
                Add(timed[next].Line, next, isActive: false);
            }
        }
        else
        {
            int upcoming = Array.FindIndex(timed, item => item.Line.Timing.Start > time);
            if (upcoming >= 0)
            {
                Add(timed[upcoming].Line, upcoming, isActive: false);
                if (upcoming + 1 < timed.Length)
                {
                    Add(timed[upcoming + 1].Line, upcoming + 1, isActive: false);
                }
            }
        }

        return new SubtitleScene(visible);

        void Add(LyricLine line, int ordinal, bool isActive)
        {
            double untilStart = line.Timing.Start.TotalSeconds - time.TotalSeconds;
            if (!isActive && untilStart > PreviewLeadSeconds) { return; }
            // Use the latest preceding end, not just the previous row: overlapping lines are not silence.
            double precedingEnd = timed.Take(ordinal).Select(item => item.Line.Timing.End.TotalSeconds).DefaultIfEmpty(0).Max();
            bool hasEntrance = line.Timing.Start.TotalSeconds - precedingEnd >= PreviewLeadSeconds;
            visible.Add(new SubtitleLineScene(
            line,
            ordinal % 2 == 0 ? SubtitleSlot.TopLeft : SubtitleSlot.BottomRight,
            isActive,
            isActive ? BuildHighlights(line, time) : [],
            isActive && line.IsHighlightEnabled ? AuxiliaryProgress(line, time) : 0,
            document.Language,
            isActive && line.IsHighlightEnabled && LyricPresentationLayout.HasCurrentSnapshot(line)
                ? line.Units.ToDictionary(unit => unit.Id, unit => Progress(unit.Timing, time)) : null,
            hasEntrance ? Math.Clamp(1 - untilStart / PreviewLeadSeconds, 0, 1) : null));
        }
    }

    public IReadOnlyList<SubtitleHighlight> BuildHighlights(LyricLine line, ProjectTime time)
    {
        if (!line.IsHighlightEnabled || line.IsInstrumental || line.PrimaryText.Length == 0)
        {
            return [];
        }

        if (line.Units.Count == 0)
        {
            if (line.PrimaryText.EnumerateRunes().All(rune => Rune.IsPunctuation(rune) || Rune.IsWhiteSpace(rune)))
            {
                return [];
            }
            return [new SubtitleHighlight([new TextRange(0, line.PrimaryText.Length)], Progress(line.Timing, time))];
        }

        // A shared mapping is a single display group, regardless of its number of singing mora.
        // Each mora advances its share of the group's width using its own timing.
        var highlights = line.Units.Where(unit => unit.DisplayRanges.Count > 0)
            .GroupBy(unit => string.Join(";", unit.DisplayRanges.Distinct().OrderBy(range => range.Start)
                .ThenBy(range => range.Length).Select(range => $"{range.Start}:{range.Length}")))
            .Select(group => new SubtitleHighlight(
                group.First().DisplayRanges.Distinct().OrderBy(range => range.Start).ThenBy(range => range.Length).ToArray(),
                group.Average(unit => Progress(unit.Timing, time))))
            .ToList();
        return LyricPunctuationHighlights.Attach(line, highlights);
    }

    private static double Progress(TimeRange timing, ProjectTime time)
    {
        if (time < timing.Start)
        {
            return 0;
        }

        if (time >= timing.End)
        {
            return 1;
        }

        return (double)(time.Microseconds - timing.Start.Microseconds) / timing.Duration.Microseconds;
    }

    private static double AuxiliaryProgress(LyricLine line, ProjectTime time)
    {
        if (line.Units.Count == 0)
        {
            return Progress(line.Timing, time);
        }

        double total = line.Units.Sum(unit => Math.Max(1, unit.Reading.Length));
        return line.Units.Sum(unit => Progress(unit.Timing, time) * Math.Max(1, unit.Reading.Length)) / total;
    }
}

/// <summary>Consumes persisted display instructions only; never invokes a language plugin during playback.</summary>
public static class LyricPresentationLayout
{
    private static readonly ConditionalWeakTable<LyricLine, SnapshotValidity> SnapshotValidation = new();

    public static bool HasCurrentSnapshot(LyricLine line) => line.Presentation is { FormatVersion: 1 } snapshot
        && string.Equals(snapshot.SourceText, line.PrimaryText, StringComparison.Ordinal)
        && SnapshotValidation.GetValue(line, static value =>
        {
            // Lines are immutable records. Validate unit references once per edited line, not per frame.
            var ids = value.Units.Select(unit => unit.Id).ToHashSet();
            var presentation = value.Presentation!;
            return new(presentation.RecordingCells.All(cell => ids.Contains(cell.UnitId))
                && presentation.SubtitleRuns.Concat(presentation.RomanizedSubtitleRuns ?? [])
                    .All(run => run.UnitIds.All(ids.Contains)));
        }).IsValid;

    public static IReadOnlyList<RubyGroup> BuildSubtitleGroups(LyricLine line, bool showRomanization)
    {
        if (!HasCurrentSnapshot(line)) { return []; }
        var snapshot = line.Presentation!;
        var runs = showRomanization ? snapshot.RomanizedSubtitleRuns ?? snapshot.SubtitleRuns : snapshot.SubtitleRuns;
        var indexes = line.Units.Select((unit, index) => (unit.Id, Index: index)).ToDictionary(item => item.Id, item => item.Index);
        List<RubyGroup> groups = [];
        int cursor = 0;
        foreach (var run in runs.OrderBy(run => run.Range.Start))
        {
            // A malformed or unsupported plugin snapshot must not erase text or break rendering.
            if (run.Range.Start < cursor || run.Range.EndExclusive > line.PrimaryText.Length) { continue; }
            if (run.Range.Start > cursor) { AddPlain(cursor, run.Range.Start); }
            string annotation = showRomanization ? run.Romanization ?? run.Annotation : run.Annotation;
            groups.Add(new(run.Range, line.PrimaryText.Substring(run.Range.Start, run.Range.Length), annotation,
                run.UnitIds.Where(indexes.ContainsKey).Distinct().Select(id => indexes[id]).ToArray()));
            cursor = run.Range.EndExclusive;
        }
        if (cursor < line.PrimaryText.Length) { AddPlain(cursor, line.PrimaryText.Length); }
        return groups;

        void AddPlain(int start, int end) => groups.Add(new(new TextRange(start, end - start),
            line.PrimaryText[start..end], "", []));
    }

    private sealed record SnapshotValidity(bool IsValid);
}
