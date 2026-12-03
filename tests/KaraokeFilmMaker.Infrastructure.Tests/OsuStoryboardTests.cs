using System.IO.Compression;
using KaraokeFilmMaker.Domain.Time;
using KaraokeFilmMaker.Infrastructure.Export;
using KaraokeFilmMaker.Infrastructure.Media;
using KaraokeFilmMaker.Infrastructure.Persistence;
using KaraokeFilmMaker.Infrastructure.Rendering;
using KaraokeFilmMaker.Infrastructure.Storyboard;
using KaraokeFilmMaker.Infrastructure.Workspaces;

namespace KaraokeFilmMaker.Infrastructure.Tests;

public class OsuStoryboardTests
{
    [Fact]
    public void DuplicatedImportedSectionRetainsIntentionalInstancesAndLaterCues()
    {
        const string sprite = "Sprite,Foreground,Centre,\"SB/watasiha.png\",320,240\n";
        const string first = sprite + " M,0,21734,22202,464,326\n";
        const string section = "[Events]\n" + first + first + sprite + " M,0,69734,70202,464,326\n";
        var scene = OsuScene.Parse("[Events]\n0,0,\"bg.jpg\"\n" + section + "\n" + section);
        Assert.Equal(new double[] { 21734, 21734, 69734 }, scene.Sprites.Select(s => s.Commands[0].Start));
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("osz")]
    [InlineData("osu")]
    public async Task ImportedSceneReopensSeeksAndExports(string kind)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var maps = root.CreateSubdirectory("maps").FullName;
            var dest = root.CreateSubdirectory("projects").FullName;
            var tools = MediaToolchain.Find();
            await MediaProcess.RunAsync(tools.FfmpegPath, ["-v", "error", "-f", "lavfi", "-i", "sine=duration=1", Path.Combine(maps, "song.wav")]);
            await MediaProcess.RunAsync(tools.FfmpegPath, ["-v", "error", "-f", "lavfi", "-i", "color=red:s=32x32", "-frames:v", "1", "-update", "1", Path.Combine(maps, "red.png")]);
            var map = Path.Combine(maps, "normal.osu");
            await MediaProcess.RunAsync(tools.FfmpegPath, ["-v", "error", "-f", "lavfi", "-i", "color=blue:s=32x32", "-frames:v", "1", "-update", "1", Path.Combine(maps,"background.png")]);
            await File.WriteAllTextAsync(map, "osu file format v14\n[General]\nAudioFilename: song.wav\n[Metadata]\nTitle: Test\n[Events]\n0,0,\"background.png\",0,0\n");
            await File.WriteAllTextAsync(Path.Combine(maps, "scene.osb"), "[Events]\nSprite,Foreground,Centre,\"red.png\",320,240\n L,0,2\n  M,0,0,500,100,240,500,240");
            string source = kind == "osu" ? map : maps;
            if (kind == "osz") { source = Path.Combine(root.FullName, "test.osz"); ZipFile.CreateFromDirectory(maps, source); }
            var service = new WorkspaceService(new JsonProjectRepository(), new FfprobeMediaReader(tools));
            var imported = await OsuImport.CreateAsync(service, source, dest, default);
            var session = await service.OpenAsync(imported.ProjectFile);
            var target = root.CreateSubdirectory("chosen-destination").FullName;
            session = await OsuImport.SaveDraftAsync(service, session, target, default);
            Assert.Equal(target, Path.GetDirectoryName(session.RootPath));
            Directory.Move(dest, dest + "-offline");
            Directory.Move(maps, maps + "-offline");
            session = await service.OpenAsync(session.ProjectFilePath!);
            Assert.All(session.Project.MediaAssets, asset => Assert.Equal(asset.ContentHash,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(WorkspacePaths.AssetPath(session.RootPath, asset)))), ignoreCase: true));
            var clip = Assert.Single(session.Project.VideoClips);
            Assert.Equal(ProjectTime.Zero, clip.TimelineStart);
            Assert.Equal(session.Project.MediaAssets.Single(a => a.Id == session.Project.MasterAudioAssetId).Duration, clip.Duration);
            Assert.True(File.Exists(Path.Combine(session.RootPath, "storyboard", "red.png")));
            Assert.Contains("1 个精灵", imported.Summary);
            await using var renderer = new WpfSubtitleFrameRenderer(session.Project, workspacePath: session.RootPath);
            var t = ProjectTime.FromSeconds(.25);
            var first = await renderer.RenderAsync(t, 640, 480);
            int center = 240 * first.Stride + 300 * 4;
            Assert.True(first.BgraPixels.Span[center + 2] > 200);
            var wideFrame = await renderer.RenderAsync(t, 1280, 480);
            // At 250 ms the sprite is centred at authored x=300. Covering a wide
            // output doubles its size and moves its left edge to x=568.
            Assert.True(wideFrame.BgraPixels.Span[240 * wideFrame.Stride + 575 * 4 + 2] > 200);
            var repeat = await renderer.RenderAsync(ProjectTime.FromSeconds(.75), 640, 480);
            Assert.True(first.BgraPixels.Span.SequenceEqual(repeat.BgraPixels.Span));
            if (kind == "osz")
            {
                string movie = Path.Combine(root.FullName, "test.mp4"), raw = Path.Combine(root.FullName, "frame.rgb");
                await new VideoExportService(tools).ExportAsync(session.RootPath, session.Project with { ExportPreset = new(640, 480, 24, 2000, 128) }, movie);
                await MediaProcess.RunAsync(tools.FfmpegPath, ["-v", "error", "-ss", "0.25", "-i", movie, "-frames:v", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", raw]);
                Assert.True((await File.ReadAllBytesAsync(raw))[(240 * 640 + 300) * 3] > 180);
                if (Environment.GetEnvironmentVariable("KFM_RENDER_SNAPSHOT_DIR") is { } snapshots)
                {
                    Directory.CreateDirectory(snapshots);
                    await MediaProcess.RunAsync(tools.FfmpegPath, ["-v", "error", "-y", "-ss", "0.25", "-i", movie, "-frames:v", "1", "-update", "1", Path.Combine(snapshots, "osu-export.png")]);
                }
            }
        }
        finally { root.Delete(true); }
    }
}
