using KaraokeFilmMaker.Application.Lyrics;
using KaraokeFilmMaker.Application.Rendering;
using KaraokeFilmMaker.Domain.Lyrics;
using KaraokeFilmMaker.Domain.Projects;
using KaraokeFilmMaker.Domain.Time;

namespace KaraokeFilmMaker.Application.Tests;

public sealed class FocusScrollTests
{
    private readonly SubtitleSceneBuilder _builder = new();

    [Fact]
    public void ImportedSentenceTimesDriveMotionWithoutInventingSungUnits()
    {
        var lyrics = new LyricImportService().Parse("[00:04]薄明\n[00:06]夜を越えて\n[00:16]光", ".lrc", LyricLanguage.Japanese);
        var project = KaraokeProject.Create("stage", DateTimeOffset.UnixEpoch) with
            { Lyrics = lyrics, LyricVisualStyle = LyricVisualStyle.FocusScroll };
        SubtitleScene Frame(double seconds) => _builder.BuildMvScene(project, ProjectTime.FromSeconds(seconds));
        Assert.Empty(Frame(0).Lines);
        var middle = Frame(5.8).Lines;
        Assert.Equal(2, middle.Count);
        Assert.InRange(middle[0].VisualPose!.CenterY, .28, .49);
        Assert.InRange(middle[1].VisualPose!.CenterY, .51, .72);
        Assert.All(middle, item => Assert.Empty(item.Highlights));
        Assert.Equal(.5, Frame(6).Lines.Single(item => item.IsActive).VisualPose!.CenterY);
        Assert.Equal(middle[0].VisualPose, Frame(5.8).Lines[0].VisualPose);
        var untimed = new LyricImportService().Parse("untimed", ".txt", LyricLanguage.English);
        Assert.Empty(_builder.BuildMvScene(project with { Lyrics = untimed }, ProjectTime.Zero).Lines);
    }

    [Theory]
    [InlineData(LyricVisualStyle.FocusScroll)]
    [InlineData(LyricVisualStyle.CinemaFade)]
    [InlineData(LyricVisualStyle.SideDuet)]
    [InlineData(LyricVisualStyle.WipeReveal)]
    public void OverlappingSingersRemainVisibleAndOnlyFullyTimedLinesGetSungColour(LyricVisualStyle style)
    {
        var lyrics = new LyricImportService().Parse("1\n00:00:01,000 --> 00:00:04,000\nHello\n\n2\n00:00:03,000 --> 00:00:06,000\n世界", ".srt", LyricLanguage.Auto);
        var line = lyrics.Lines[0];
        line = line with { Units = line.Units.Select(unit => unit with { IsAutoTimed = true }).ToArray() };
        var project = KaraokeProject.Create("duet", DateTimeOffset.UnixEpoch) with {
            LyricVisualStyle = style, Lyrics = lyrics with { Lines = [line, lyrics.Lines[1]] } };
        var active = _builder.BuildMvScene(project, ProjectTime.FromSeconds(3.3)).Lines.Where(item => item.IsActive).ToArray();
        Assert.Equal(2, active.Length);
        Assert.True(Math.Abs(active[0].VisualPose!.CenterY - active[1].VisualPose!.CenterY) >= .2);
        Assert.Contains(active[0].Highlights, h => h.Progress > 0);
        Assert.Empty(active[1].Highlights);
    }
}
