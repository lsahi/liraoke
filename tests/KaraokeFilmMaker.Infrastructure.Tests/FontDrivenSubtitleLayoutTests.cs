using System.Windows.Media;
using System.Windows.Media.Imaging;
using KaraokeFilmMaker.Application.Abstractions;
using KaraokeFilmMaker.Application.Languages;
using KaraokeFilmMaker.Domain.Lyrics;
using KaraokeFilmMaker.Domain.Projects;
using KaraokeFilmMaker.Domain.Time;
using KaraokeFilmMaker.Infrastructure.Rendering;
using KaraokeFilmMaker.Domain.Media;
using KaraokeFilmMaker.Infrastructure.Media;
using KaraokeFilmMaker.Infrastructure.Export;
using KaraokeFilmMaker.Infrastructure.Persistence;
using KaraokeFilmMaker.Infrastructure.Workspaces;

namespace KaraokeFilmMaker.Infrastructure.Tests;

public sealed class FontDrivenSubtitleLayoutTests
{
    [Theory]
    [InlineData(LyricVisualStyle.None)]
    [InlineData(LyricVisualStyle.FocusScroll)]
    [InlineData(LyricVisualStyle.CinemaFade)]
    [InlineData(LyricVisualStyle.SideDuet)]
    [InlineData(LyricVisualStyle.WipeReveal)]
    [InlineData(LyricVisualStyle.TypePoster)]
    [InlineData(LyricVisualStyle.Cadenza)]
    [InlineData(LyricVisualStyle.Partita)]
    [InlineData(LyricVisualStyle.Diorama)]
    public async Task RealMp4KeepsBothLargeRowsAndMatchesSharedRenderBounds(LyricVisualStyle visualStyle)
    {
        string root = Path.Combine(Path.GetTempPath(), "Liraoke.FontExport", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var tools = MediaToolchain.Find();
            string song = Path.Combine(root, "song.wav");
            await MediaProcess.RunAsync(tools.FfmpegPath,
                ["-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=2", song]);
            var service = new WorkspaceService(new JsonProjectRepository(), new FfprobeMediaReader(tools));
            var session = await service.CreateAsync(Path.Combine(root, "workspace"), "large fonts");
            session = await service.ImportMediaAsync(session, song, MediaKind.Audio);
            LyricLine Line(int start) => new(Guid.NewGuid(), "Sing", AnnotationType.None, null, null,
                new(ProjectTime.FromSeconds(start), ProjectTime.FromSeconds(start + 1)),
                [new(Guid.NewGuid(), [new(0, 4)], "Sing", null,
                    new(ProjectTime.FromSeconds(start), ProjectTime.FromSeconds(start + 1)), null, true)],
                ReviewState.Confirmed, null);
            var project = session.Project with
            {
                Lyrics = new(LyricLanguage.English, [Line(0), Line(1)]),
                LyricVisualStyle = visualStyle,
                ShowMvFurigana = true,
                ShowKaraokeSubtitles = visualStyle == LyricVisualStyle.None,
                SubtitleStyle = session.Project.SubtitleStyle with
                { PrimaryFontSize = 240, AnnotationFontSize = 80, OutlineWidth = 0, ShadowOffset = 0 },
                ExportPreset = new(320, 180, 24, 2000, 192),
            };
            var repository = new JsonProjectRepository();
            await repository.SaveAsync(session.RootPath, project);
            project = await repository.LoadAsync(session.RootPath);
            Assert.Equal(visualStyle, project.LyricVisualStyle);
            Assert.True(project.ShowMvFurigana);
            Assert.Equal(visualStyle == LyricVisualStyle.None, project.ShowKaraokeSubtitles);
            string output = Path.Combine(root, "large.mp4");
            await new VideoExportService(tools).ExportAsync(session.RootPath, project, output);
            var details = await new FfprobeMediaReader(tools).ReadDetailsAsync(output);
            Assert.Equal(320, details.Width); Assert.Equal(180, details.Height);
            Assert.True(details.HasAudio); Assert.InRange(details.Duration.TotalSeconds, 1.95, 2.1);
            string image = Path.Combine(root, "frame.png");
            await MediaProcess.RunAsync(tools.FfmpegPath,
                ["-nostdin", "-v", "error", "-y", "-ss", "0.25", "-i", output, "-frames:v", "1", "-update", "1", image]);
            using var stream = File.OpenRead(image);
            var decoded = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var bitmap = new FormatConvertedBitmap(decoded.Frames[0], PixelFormats.Bgra32, null, 0);
            byte[] pixels = new byte[320 * 180 * 4]; bitmap.CopyPixels(pixels, 320 * 4, 0);
            // Convert the black background into transparent pixels to compare glyph bounds.
            for (int i = 0; i < pixels.Length; i += 4)
                pixels[i + 3] = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2]));
            var actual = new RenderedFrame(320, 180, 320 * 4, pixels);
            await using var renderer = new WpfSubtitleFrameRenderer(project);
            var expected = await renderer.RenderAsync(ProjectTime.FromSeconds(.25), 320, 180);
            var expectedBounds = Bounds(expected); var actualBounds = Bounds(actual);
            Assert.InRange(Math.Abs(expectedBounds.Top - actualBounds.Top), 0, 2);
            Assert.InRange(Math.Abs(expectedBounds.Bottom - actualBounds.Bottom), 0, 2);
            if (visualStyle == LyricVisualStyle.None)
            { Assert.True(actualBounds.Top < 180 * .7); Assert.True(actualBounds.Bottom > 180 * .85); }
            else
            {
                double centerY = (actualBounds.Top + actualBounds.Bottom) / 360d;
                (double low, double high) = visualStyle switch
                {
                    LyricVisualStyle.FocusScroll => (.53, .68),
                    LyricVisualStyle.CinemaFade => (.74, .86),
                    LyricVisualStyle.SideDuet => (.29, .41),
                    LyricVisualStyle.TypePoster => (.22, .40),
                    LyricVisualStyle.Partita or LyricVisualStyle.Cadenza => (.25, .53),
                    LyricVisualStyle.Diorama => (.42, .57),
                    _ => (.37, .49),
                };
                Assert.InRange(centerY, low, high);
            }
            string snapshotPrefix = visualStyle switch
            {
                LyricVisualStyle.None => "two-large-rows",
                LyricVisualStyle.FocusScroll => "focus-scroll",
                _ => visualStyle.ToString(),
            };
            Save(expected, $"{snapshotPrefix}-shared-render.png");
            string? snapshots = Environment.GetEnvironmentVariable("KFM_RENDER_SNAPSHOT_DIR");
            if (snapshots is not null) File.Copy(image, Path.Combine(snapshots, $"{snapshotPrefix}-real-mp4.png"), true);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(1920, 1080, "Sing", false)]
    [InlineData(1440, 1080, "歌声", false)]
    [InlineData(1080, 1080, "歌", true)]
    [InlineData(1080, 1920, "歌", true)]
    [InlineData(1920, 1080, "歌", true)]
    public async Task LargeFontsGrowAboveRetiredRegionAndLegacyRatioHasNoEffect(int width, int height, string text, bool japanese)
    {
        var unit = new LyricUnit(Guid.NewGuid(), [new(0, text.Length)], japanese ? "うた" : text, null,
            new(ProjectTime.FromSeconds(1), ProjectTime.FromSeconds(4)), null, true);
        var line = new LyricLine(Guid.NewGuid(), text, AnnotationType.None, null, null,
            unit.Timing, [unit], ReviewState.Confirmed, null);
        if (japanese) line = line with { Presentation = LanguagePresentation.BuildJapanese(line) };
        var project = KaraokeProject.Create("font-driven", DateTimeOffset.UnixEpoch) with
        {
            Lyrics = new(japanese ? LyricLanguage.Japanese : LyricLanguage.Auto, [line]),
        };
        var style = project.SubtitleStyle with { PrimaryFontSize = 96, AnnotationFontSize = 42, OutlineWidth = 0, ShadowOffset = 0 };
        await using var smallRenderer = new WpfSubtitleFrameRenderer(project with { SubtitleStyle = style });
        var large = style with { PrimaryFontSize = 256, AnnotationFontSize = 112 };
        await using var largeRenderer = new WpfSubtitleFrameRenderer(project with { SubtitleStyle = large });
        await using var legacyRenderer = new WpfSubtitleFrameRenderer(project with { SubtitleStyle = large with { SafeAreaRatio = .05 } });
        var smallFrame = await smallRenderer.RenderAsync(ProjectTime.FromSeconds(1), width, height);
        var largeFrame = await largeRenderer.RenderAsync(ProjectTime.FromSeconds(1), width, height);
        var legacyFrame = await legacyRenderer.RenderAsync(ProjectTime.FromSeconds(1), width, height);
        var smallBounds = Bounds(smallFrame);
        var largeBounds = Bounds(largeFrame);
        Assert.True(largeBounds.Height > smallBounds.Height * 1.7);
        Assert.True(largeBounds.Top < height * .7, "Font growth must extend above the retired bottom 30% clip.");
        Assert.InRange(largeBounds.Top, 1, height - 1);
        Assert.True(largeBounds.Bottom < height - 1);
        Assert.Equal(largeFrame.BgraPixels.ToArray(), legacyFrame.BgraPixels.ToArray());
        Save(largeFrame, $"font-driven-{width}-{height}-{japanese}.png");
    }

    private static (int Top, int Bottom, int Height) Bounds(RenderedFrame frame)
    {
        int top = frame.Height, bottom = -1;
        var pixels = frame.BgraPixels.Span;
        for (int y = 0; y < frame.Height; y++)
        for (int x = 0; x < frame.Width; x++)
            if (pixels[y * frame.Stride + x * 4 + 3] > 64) { top = Math.Min(top, y); bottom = y; }
        Assert.True(bottom > top);
        return (top, bottom, bottom - top + 1);
    }

    [Theory]
    [InlineData(640, 360)]
    [InlineData(480, 360)]
    [InlineData(360, 360)]
    [InlineData(360, 640)]
    public async Task PhrasePresetsAnimateTheSameAnnotatedLineAfterSeeking(int width, int height)
    {
        var lyrics = new KaraokeFilmMaker.Application.Lyrics.LyricImportService().Parse(
            "[00:00]夜を越えて\n[00:02]{光||ひかり}がほどける", ".lrc", LyricLanguage.Japanese);
        foreach (var style in new[] { LyricVisualStyle.CinemaFade, LyricVisualStyle.SideDuet,
            LyricVisualStyle.WipeReveal, LyricVisualStyle.TypePoster })
        {
            var project = KaraokeProject.Create("画幅", DateTimeOffset.UnixEpoch) with
                { Lyrics = lyrics, LyricVisualStyle = style, ShowKaraokeSubtitles = false };
            await using var renderer = new WpfSubtitleFrameRenderer(project);
            var entering = await renderer.RenderAsync(ProjectTime.FromSeconds(2.18), width, height);
            var hold = await renderer.RenderAsync(ProjectTime.FromSeconds(2.8), width, height);
            var seek = await renderer.RenderAsync(ProjectTime.FromSeconds(2.18), width, height);
            Assert.Equal(entering.BgraPixels.ToArray(), seek.BgraPixels.ToArray());
            Assert.NotEqual(entering.BgraPixels.ToArray(), hold.BgraPixels.ToArray());
            var bounds = Bounds(hold);
            Assert.InRange(bounds.Top, 1, height - 1);
            Assert.True(bounds.Bottom < height - 1);
            Save(entering, $"lyric-{style}-{width}x{height}-entry.png");
            Save(hold, $"lyric-{style}-{width}x{height}.png");
        }
    }

    private static void Save(RenderedFrame frame, string name)
    {
        string? directory = Environment.GetEnvironmentVariable("KFM_RENDER_SNAPSHOT_DIR");
        if (directory is null) return;
        Directory.CreateDirectory(directory);
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.BgraPixels.ToArray(), frame.Stride);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, name)); encoder.Save(stream);
    }

    [Theory]
    [InlineData(LyricVisualStyle.TypePoster)]
    [InlineData(LyricVisualStyle.Cadenza)]
    [InlineData(LyricVisualStyle.Partita)]
    [InlineData(LyricVisualStyle.Diorama)]
    public async Task JapaneseRubyFollowsMvPresetAndSeeking(LyricVisualStyle style)
    {
        var lyrics = new KaraokeFilmMaker.Application.Lyrics.LyricImportService().Parse(
            "[00:00]{僕||ぼく}らが残した 砂の城は波に溶けて\n[00:04]Sing with me", ".lrc", LyricLanguage.Japanese);
        var project = KaraokeProject.Create("ふりがな", DateTimeOffset.UnixEpoch) with
            { Lyrics = lyrics, LyricVisualStyle = style, ShowKaraokeSubtitles = false };
        await using var plain = new WpfSubtitleFrameRenderer(project);
        await using var marked = new WpfSubtitleFrameRenderer(project with { ShowMvFurigana = true });
        var time = ProjectTime.FromSeconds(1.4);
        var frame = await marked.RenderAsync(time, 960, 540);
        var without = await plain.RenderAsync(time, 960, 540);
        Assert.False(without.BgraPixels.Span.SequenceEqual(frame.BgraPixels.Span));
        var next = ProjectTime.FromSeconds(4.5);
        var english = await plain.RenderAsync(next, 960, 540);
        var englishWithRuby = await marked.RenderAsync(next, 960, 540);
        Assert.True(english.BgraPixels.Span.SequenceEqual(englishWithRuby.BgraPixels.Span));
        var afterSeek = await marked.RenderAsync(time, 960, 540);
        Assert.True(frame.BgraPixels.Span.SequenceEqual(afterSeek.BgraPixels.Span));
        Save(frame, $"mv-ruby-{style}.png");
    }

    [Theory]
    [InlineData(LyricVisualStyle.TypePoster, 640, 360)]
    [InlineData(LyricVisualStyle.Cadenza, 360, 640)]
    [InlineData(LyricVisualStyle.Partita, 400, 400)]
    [InlineData(LyricVisualStyle.Diorama, 480, 360)]
    public async Task ShortRepeatedLineChangesPositionAndReopensIdentically(LyricVisualStyle style, int width, int height)
    {
        var document = new KaraokeFilmMaker.Application.Lyrics.LyricImportService().Parse("[00:00]{光||ひかり}", ".lrc", LyricLanguage.Japanese);
        var project = KaraokeProject.Create("重复歌词", DateTimeOffset.UnixEpoch) with
            { LyricVisualStyle = style, ShowMvFurigana = true, ShowKaraokeSubtitles = false };
        async Task<RenderedFrame> Render(int occurrence)
        {
            var line = document.Lines[0] with { Id = new Guid(occurrence, 0, 0, new byte[8]) };
            await using var renderer = new WpfSubtitleFrameRenderer(project with { Lyrics = document with { Lines = [line] } });
            return await renderer.RenderAsync(ProjectTime.FromSeconds(.6), width, height);
        }
        var first = await Render(1);
        var repeated = await Render(2);
        var reopened = await Render(1);
        Assert.False(first.BgraPixels.Span.SequenceEqual(repeated.BgraPixels.Span));
        Assert.True(first.BgraPixels.Span.SequenceEqual(reopened.BgraPixels.Span));
        Save(repeated, $"repeat-{style}-{width}x{height}.png");
    }

    [Fact]
    public async Task OpaqueKaraokeGlyphsCoverIntersectingPosterText()
    {
        var lyrics = new KaraokeFilmMaker.Application.Lyrics.LyricImportService().Parse(
            "1\n00:00:00,000 --> 00:00:03,000\nInto the night\n\n2\n00:00:01,000 --> 00:00:04,000\nAcross the stars", ".srt", LyricLanguage.English);
        var project = KaraokeProject.Create("层序", DateTimeOffset.UnixEpoch);
        lyrics = lyrics with { Lines = lyrics.Lines.Select((l, i) => l with
            { Id = new Guid(i + 1, 0, 0, new byte[8]) }).ToArray() };
        project = project with { Lyrics = lyrics, SubtitleStyle = project.SubtitleStyle with
            { PrimaryFontSize = 240, AnnotationFontSize = 24, InactiveColor = "#FFFF00FF", ActiveColor = "#FFFF00FF" } };
        async Task<byte[]> Pixels(LyricVisualStyle mv, bool karaoke)
        {
            await using var renderer = new WpfSubtitleFrameRenderer(project with
                { LyricVisualStyle = mv, ShowKaraokeSubtitles = karaoke });
            var frame = await renderer.RenderAsync(ProjectTime.FromSeconds(1.65), 640, 360);
            return frame.BgraPixels.ToArray();
        }
        var mv = await Pixels(LyricVisualStyle.TypePoster, false);
        var karaoke = await Pixels(LyricVisualStyle.None, true);
        var both = await Pixels(LyricVisualStyle.TypePoster, true);
        int intersections = 0;
        for (int i = 0; i < mv.Length; i += 4)
        {
            if (mv[i + 3] < 180 || karaoke[i + 3] != 255 || karaoke[i + 1] != 0 || karaoke[i + 2] != 255) { continue; }
            Assert.Equal(karaoke.AsSpan(i, 4).ToArray(), both.AsSpan(i, 4).ToArray());
            intersections++;
        }
        Assert.True(intersections > 30, $"Expected overlapping opaque glyphs, got {intersections} pixels.");
    }
}
