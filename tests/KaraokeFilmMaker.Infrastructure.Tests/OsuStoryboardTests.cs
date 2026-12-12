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
    public async Task FollowLightLeavesSilentIntervalEmptyEvenWhenSpriteKeepsMoving()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string assets = root.CreateSubdirectory("storyboard").FullName;
            int[] times = [100, 300, 500, 4100, 4300, 4500];
            int[] xs = [60, 160, 260, 80, 180, 280];
            var notes = times.Select((t,i) => $"{xs[i]},150,{t},1,0,0:0:0:0:");
            await File.WriteAllLinesAsync(Path.Combine(assets,"map.osu"), new[]{"[HitObjects]"}.Concat(notes));
            var moves = times.Select((t,i) => $" M,0,{t},,{xs[i]+64},198");
            var project = KaraokeFilmMaker.Domain.Projects.KaraokeProject.Create("test",DateTimeOffset.UtcNow) with {
                StoryboardScript = "[Events]\nSprite,Foreground,Centre,\"marker.png\",124,198\n"+string.Join("\n",moves),
                ShowFollowLight = true, StoryboardDifficulty = 0, OsuDifficulties = [new("test","map.osu")]
            };
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            await File.WriteAllBytesAsync(Path.Combine(assets,"marker.png"),png);
            await using var on = new WpfSubtitleFrameRenderer(project,workspacePath:root.FullName);
            await using var off = new WpfSubtitleFrameRenderer(project with {ShowFollowLight=false},workspacePath:root.FullName);
            foreach(int ms in new[]{200,300,340,2000,4300})
            {
                var time = ProjectTime.FromSeconds(ms/1000d);
                var a = await on.RenderAsync(time,640,480);
                var b = await off.RenderAsync(time,640,480);
                if (ms==200)
                {
                    // Midway between two instantaneous sprite jumps: cursor at x=174, trail behind it.
                    Assert.True(a.BgraPixels.Span[198*a.Stride+174*4+3]>100);
                    Assert.True(a.BgraPixels.Span[198*a.Stride+150*4+3]>0);
                }
                if (ms==340)
                {
                    // A rotating spark below the previous hit stays anchored after the head moves away.
                    Assert.True(a.BgraPixels.Span[207*a.Stride+217*4+3]>0);
                }
                Assert.Equal(ms==2000,a.BgraPixels.Span.SequenceEqual(b.BgraPixels.Span));
            }
        }
        finally { root.Delete(true); }
    }
    [Fact]
    public void ClapTriggerFadesAtAuthoredHitsInsideItsWindow()
    {
        string[] map = ["[HitObjects]", "443,197,33950,1,8,0:0:0:0:", "301,297,34543,1,4,0:0:0:0:", "300,200,36000,1,8,0:0:0:0:"];
        const string script = "[Events]\nSprite,Foreground,Centre,\"mask.png\",320,240\n F,0,0,,0\n T,HitSoundClap,33611,35000\n  F,0,0,320,1,0.4";
        var scene = OsuScene.Parse(OsuImport.ExpandHitTriggers(script,map,Path.GetTempPath()));
        var commands = Assert.Single(scene.Sprites).Commands;
        Assert.Equal(2,commands.Count);
        Assert.Equal((33950d,34270d),(commands[1].Start,commands[1].End));
    }

    [Theory]
    [InlineData("M,0,55221,0,345,107,64,56", 55221)]
    [InlineData("F,0,13783,13229,1,0", 13783)]
    public void ReversedCommandEndBecomesInstantaneous(string command, int time)
    {
        var scene = OsuScene.Parse($"[Events]\nSprite,Foreground,Centre,\"light.png\",0,0\n {command}");
        var parsed = Assert.Single(Assert.Single(scene.Sprites).Commands);
        Assert.Equal(time, parsed.Start);
        Assert.Equal(parsed.Start, parsed.End);
    }

    [Fact]
    public void DuplicatedImportedSectionRetainsIntentionalInstancesAndLaterCues()
    {
        const string sprite = "Sprite,Foreground,Centre,\"SB/watasiha.png\",320,240\n";
        const string first = sprite + " M,0,21734,22202,464,326\n";
        const string section = "[Events]\n" + first + first + sprite + " M,0,69734,70202,464,326\n";
        var scene = OsuScene.Parse("[Events]\n0,0,\"bg.jpg\"\n" + section + "\n" + section);
        Assert.Equal(new double[] { 21734, 21734, 69734 }, scene.Sprites.Select(s => s.Commands[0].Start));
    }

    [Fact]
    public async Task ManiaDifficultyChangesRenderedHitTimeAndHoldOnlySoundsAtHead()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            string folder=root.CreateSubdirectory("maps").FullName;
            var tools=MediaToolchain.Find();
            await MediaProcess.RunAsync(tools.FfmpegPath,["-v","error","-f","lavfi","-i","anullsrc=r=48000:cl=stereo","-t","1",Path.Combine(folder,"song.wav")]);
            await MediaProcess.RunAsync(tools.FfmpegPath,["-v","error","-f","lavfi","-i","sine=duration=0.05",Path.Combine(folder,"tap.wav")]);
            foreach(string kind in new[]{"normal","whistle","finish","clap"})
                File.Copy(Path.Combine(folder,"tap.wav"),Path.Combine(folder,$"normal-hit{kind}.wav"));
            foreach(var (name,start) in new[]{("Easy",100),("Hard",500)})
                await File.WriteAllTextAsync(Path.Combine(folder,name+".osu"),$"osu file format v14\n[General]\nMode:3\nAudioFilename:song.wav\n[Metadata]\nTitle:Test\nVersion:{name}\n[HitObjects]\n64,192,{start},128,0,800:0:0:0:100:tap.wav\n64,192,600,1,0,1:1:1:100:\n64,192,700,1,14,1:1:1:100:");

            var service=new WorkspaceService(new JsonProjectRepository(),new FfprobeMediaReader(tools));
            var imported=await OsuImport.CreateAsync(service,folder,root.CreateSubdirectory("dest").FullName,default);
            var session=await service.OpenAsync(imported.ProjectFile);
            Assert.Equal(2,session.Project.OsuDifficulties.Count);
            foreach(bool ignore in new[]{false,true})
            for(int i=0;i<2;i++){
                var project=session.Project with { HitsoundEnabled=true, HitsoundDifficulty=i, IgnoreHitnormal=ignore };
                string wave=await new KaraokeFilmMaker.Infrastructure.Audio.ProjectAudioComposer(tools).PrepareAsync(session.RootPath,project);
                string raw=Path.Combine(root.FullName,$"{i}-{ignore}.pcm");
                await MediaProcess.RunAsync(tools.FfmpegPath,["-v","error","-i",wave,"-ac","1","-ar","48000","-f","s16le",raw]);
                var samples=await File.ReadAllBytesAsync(raw);
                bool Audible(int ms)=>samples.Skip(ms*96).Take(30*96).Any(b=>b!=0);
                Assert.Equal(i==0,Audible(110));
                Assert.Equal(i==1,Audible(510));
                Assert.Equal(!ignore,Audible(610));
                Assert.True(Audible(710));
                Assert.False(Audible(810));
            }
        }
        finally {root.Delete(true);}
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
            string extras = Directory.CreateDirectory(Path.Combine(maps, "extras")).FullName;
            await File.WriteAllTextAsync(Path.Combine(extras, "credits.txt"), "artist credits");
            await File.WriteAllTextAsync(Path.Combine(maps, "z-hard.osu"), (await File.ReadAllTextAsync(map)) + "Sprite,Foreground,Centre,\"red.png\",10,20\n");
            string source = kind == "osu" ? map : maps;
            if (kind == "osz") { source = Path.Combine(root.FullName, "test.osz"); ZipFile.CreateFromDirectory(maps, source); }
            var service = new WorkspaceService(new JsonProjectRepository(), new FfprobeMediaReader(tools));
            var imported = await OsuImport.CreateAsync(service, source, dest, default);
            var session = await service.OpenAsync(imported.ProjectFile);
            var target = root.CreateSubdirectory("chosen-destination").FullName;
            session = await OsuImport.SaveDraftAsync(service, session, target, default);
            Assert.Equal(target, Path.GetDirectoryName(session.RootPath));
            var existing = await service.CreateAsync(root.CreateSubdirectory("existing").FullName, "existing");
            var merged = await OsuImport.ImportIntoAsync(service, existing, source, default);
            Assert.Equal(existing.ProjectFilePath, merged.ProjectFilePath);
            Assert.Equal(existing.Project.Id, merged.Project.Id);
            var set = OsuImport.SetRoot(merged.RootPath, merged.Project);
            Assert.Equal("artist credits", await File.ReadAllTextAsync(Path.Combine(set, "storyboard", "extras", "credits.txt")));
            const string custom = "[Events]\n// custom edit";
            var selected = await OsuImport.SelectDifficultyAsync(merged.RootPath, merged.Project with { StoryboardScript = custom }, 1, default);
            Assert.Contains("10,20", selected.StoryboardScript);
            Assert.Equal(0, selected.HitsoundDifficulty);
            await service.SaveAsync(merged with { Project = selected });
            var reopened = await service.OpenAsync(merged.ProjectFilePath!);
            var restored = await OsuImport.SelectDifficultyAsync(reopened.RootPath, reopened.Project, 0, default);
            Assert.Equal(custom, restored.StoryboardScript);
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
