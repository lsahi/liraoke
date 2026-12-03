using KaraokeFilmMaker.Application.Rendering;

namespace KaraokeFilmMaker.Application.Tests;

public class MvPhraseLayoutTests
{
    [Theory]
    [InlineData("僕らが残した 砂の城は波に溶けて")]
    [InlineData("笑顔をくれた君が泣いてるとき")]
    public void RepeatedLyricsVaryBothCutCountAndCutBoundaries(string source)
    {
        var layouts = Enumerable.Range(0, 32).Select(seed =>
        {
            var pieces = MvPhraseLayout.Split(source, [new(new(0, source.Length), source, "かな", [])], new Random(seed), seed);
            var chunks = pieces.Select(r => source.Substring(r.Start, r.Length)).ToArray();
            Assert.Equal(source.Replace(" ", ""), string.Concat(chunks).Replace(" ", ""));
            return string.Join("|", chunks);
        }).ToArray();
        for (int i = 1; i < layouts.Length; i++)
            Assert.NotEqual(layouts[i - 1].Count(c => c == '|'), layouts[i].Count(c => c == '|'));
        Assert.True(layouts.Select(s => s.Count(c => c == '|')).Distinct().Count() >= 2);
        Assert.Contains(layouts.Distinct().GroupBy(s => s.Count(c => c == '|')), group => group.Count() > 1);
    }

    [Fact]
    public void SeekingDirectlyToChorusUsesSongOrderForRepetitions()
    {
        var lyrics = new KaraokeFilmMaker.Application.Lyrics.LyricImportService().Parse(
            "[00:00]笑顔をくれた君が泣いてるとき\n[00:04]光\n[00:08]笑顔をくれた君が泣いてるとき",
            ".lrc", KaraokeFilmMaker.Domain.Lyrics.LyricLanguage.Japanese);
        var project = KaraokeFilmMaker.Domain.Projects.KaraokeProject.Create("副歌", DateTimeOffset.UnixEpoch) with
            { Lyrics = lyrics, LyricVisualStyle = KaraokeFilmMaker.Domain.Projects.LyricVisualStyle.TypePoster };
        var scenes = new SubtitleSceneBuilder();
        foreach (var (second, repeat) in new[] { (9, 1), (1, 0), (5, 0), (9, 1) })
            Assert.Equal(repeat, Assert.Single(scenes.BuildMvScene(project, KaraokeFilmMaker.Domain.Time.ProjectTime.FromSeconds(second)).Lines).RepeatIndex);
    }

    [Fact]
    public void KeepMappedRubyWordsLatinWordsAndGraphemesIntact()
    {
        const string text = "星空から Don't stop 🌅 向前走";
        var boundaries = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        for (int seed = 0; seed < 32; seed++)
        {
            var ranges = MvPhraseLayout.Split(text, [new(new(0, 2), "星空", "なさ", [])], new Random(seed), seed);
            foreach (var range in ranges) Assert.Contains(range.Start, boundaries);
            var pieces = ranges.Select(r => text.Substring(r.Start, r.Length)).ToList();
            Assert.Contains(pieces, s => s.Contains("星空"));
            Assert.Contains(pieces, s => s.Contains("Don't"));
            Assert.Contains(pieces, s => s.Contains("stop"));
        }
    }
}
