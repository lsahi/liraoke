using System.Windows.Media;
using System.Windows.Media.Imaging;
using KaraokeFilmMaker.Application.Lyrics;
using KaraokeFilmMaker.Domain.Lyrics;
using KaraokeFilmMaker.Domain.Media;
using KaraokeFilmMaker.Domain.Projects;
using KaraokeFilmMaker.Infrastructure.Export;
using KaraokeFilmMaker.Infrastructure.Media;
using KaraokeFilmMaker.Infrastructure.Persistence;
using KaraokeFilmMaker.Infrastructure.Workspaces;

namespace KaraokeFilmMaker.Infrastructure.Tests;

public sealed class MvLayerExportTests
{
    [Fact]
    public async Task OneImageAndOneLyricDocumentExportAllFourLayerCombinations()
    {
        const int width = 640, height = 360;
        var tools = MediaToolchain.Find();
        var root = Directory.CreateTempSubdirectory("Liraoke-MvLayers-");
        try
        {
            string song = Path.Combine(root.FullName, "song.wav"), image = Path.Combine(root.FullName, "image.png");
            await MediaProcess.RunAsync(tools.FfmpegPath, ["-v", "error", "-f", "lavfi", "-i",
                "anullsrc=r=24000:cl=mono", "-t", "3", song]);
            await MediaProcess.RunAsync(tools.FfmpegPath, ["-v", "error", "-f", "lavfi", "-i",
                "gradients=s=640x360:c0=0x10253d:c1=0x285462:x0=0:y0=0:x1=640:y1=360:seed=1", "-frames:v", "1", "-update", "1", image]);
            var workspaces = new WorkspaceService(new JsonProjectRepository(), new FfprobeMediaReader(tools));
            var session = await workspaces.CreateAsync(Path.Combine(root.FullName, "work"), "一张图");
            session = await workspaces.ImportMediaAsync(session, song, MediaKind.Audio);
            session = await workspaces.ImportMediaAsync(session, image, MediaKind.Image);
            var lyrics = new LyricImportService().Parse("[00:00]{夜||よる}をこえて　{朝||あさ}の{光||ひかり}へ\n[00:01.60]{空||そら}にひびく　このメロディー",
                ".lrc", LyricLanguage.Japanese);
            var project = session.Project with { Lyrics = lyrics, ExportPreset = new(width, height, 24, 2500, 128) };
            var captures = new Dictionary<(bool Mv, bool Karaoke), byte[]>();
            foreach (bool mv in new[] { false, true })
            foreach (bool karaoke in new[] { false, true })
            {
                string name = $"mv-{mv}-karaoke-{karaoke}";
                string output = Path.Combine(root.FullName, name + ".mp4"), capture = Path.Combine(root.FullName, name + ".png");
                await new VideoExportService(tools).ExportAsync(session.RootPath, project with
                    { LyricVisualStyle = mv ? LyricVisualStyle.TypePoster : LyricVisualStyle.None, ShowKaraokeSubtitles = karaoke }, output);
                await MediaProcess.RunAsync(tools.FfmpegPath, ["-v", "error", "-ss", "0.75", "-i", output,
                    "-frames:v", "1", "-update", "1", capture]);
                using var stream = File.OpenRead(capture);
                var decoded = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var frame = new FormatConvertedBitmap(decoded.Frames[0], PixelFormats.Bgra32, null, 0);
                var pixels = new byte[width * height * 4];
                frame.CopyPixels(pixels, width * 4, 0);
                captures.Add((mv, karaoke), pixels);
                if (Environment.GetEnvironmentVariable("KFM_RENDER_SNAPSHOT_DIR") is { } snapshots)
                {
                    Directory.CreateDirectory(snapshots);
                    File.Copy(capture, Path.Combine(snapshots, name + ".png"), true);
                    if (mv && karaoke) { File.Copy(output, Path.Combine(snapshots, "mv-and-karaoke.mp4"), true); }
                }
            }
            // Compare decoded pixels with tolerance for H.264. Toggling either layer must change
            // its own region, while the other region of the image stays perceptually identical.
            var both = captures[(true, true)]; var neither = captures[(false, false)];
            var mvOnly = captures[(true, false)]; var karaokeOnly = captures[(false, true)];
            Assert.True(Differences(both, mvOnly, 0, 180) < 50);
            Assert.True(Differences(both, karaokeOnly, 215, height) < 50);
            Assert.True(Differences(mvOnly, neither, 0, 180) > 500);
            Assert.True(Differences(karaokeOnly, neither, 215, height) > 500);
        }
        finally { root.Delete(true); }

        static int Differences(byte[] left, byte[] right, int firstRow, int lastRow)
        {
            int different = 0;
            for (int i = firstRow * width * 4; i < lastRow * width * 4; i += 4)
                if (Math.Abs(left[i + 1] - right[i + 1]) > 32) { different++; }
            return different;
        }
    }
}
