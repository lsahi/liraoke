using System.IO.Compression;
using KaraokeFilmMaker.Application.Abstractions;
using KaraokeFilmMaker.Domain.Media;

namespace KaraokeFilmMaker.Infrastructure.Storyboard;

public static class OsuImport
{
    public static string Asset(string folder, string relative)
    {
        var parts = relative.Replace('\\', '/').Split('/');
        if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.EndsWith('.') || p.EndsWith(' ')))
            throw new InvalidDataException("无效的谱面素材路径：" + relative);
        var path = folder;
        foreach (var part in parts)
        {
            path = Path.Combine(path, part);
            if ((Directory.Exists(path) || File.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("谱面素材不能通过链接访问。");
        }
        return path;
    }

    public static async Task<(string ProjectFile, string Summary)> CreateAsync(IWorkspaceService service, string source, string parent, CancellationToken token)
    {
        using var temp = new TemporaryFolder(Path.GetTempPath());
        string folder = source;
        if (File.Exists(source) && Path.GetExtension(source).Equals(".osz", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(source);
            if (zip.Entries.Count > 30000 || zip.Entries.Sum(e => (decimal)e.Length) > 4_000_000_000)
                throw new InvalidDataException("谱面包超过导入容量限制。");
            foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
            {
                token.ThrowIfCancellationRequested();
                var path = Asset(temp.PathName, entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var input = entry.Open();
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                await input.CopyToAsync(output, token);
            }
            folder = temp.PathName;
            if (!Directory.EnumerateFiles(folder, "*.osu").Any())
                folder = Directory.EnumerateDirectories(folder).Single(d => Directory.EnumerateFiles(d, "*.osu").Any());
        }
        string map = File.Exists(source) && Path.GetExtension(source).Equals(".osu", StringComparison.OrdinalIgnoreCase) ? source :
            Directory.EnumerateFiles(folder, "*.osu").Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? throw new InvalidDataException("找不到 .osu 难度文件。");
        folder = Path.GetDirectoryName(Path.GetFullPath(map))!;
        var lines = await File.ReadAllLinesAsync(map, token);
        string audio = Asset(folder, lines.FirstOrDefault(l => l.StartsWith("AudioFilename:", StringComparison.OrdinalIgnoreCase))?.Split(':', 2)[1].Trim() ?? "");
        string title = lines.FirstOrDefault(l => l.StartsWith("Title:", StringComparison.Ordinal))?.Split(':', 2)[1].Trim() ?? Path.GetFileNameWithoutExtension(map);
        string Events(IEnumerable<string> input)
        {
            bool keep = false;
            return string.Join("\n", input.Where(l => { if (l.StartsWith('[')) keep = l.Trim() is "[Events]" or "[Variables]"; return keep; }));
        }
        bool widescreen = lines.Any(line => line.Replace(" ", "").Trim().Equals("WidescreenStoryboard:1", StringComparison.OrdinalIgnoreCase));
        string script = (widescreen ? "[General]\nWidescreenStoryboard:1\n" : "") + Events(lines);
        foreach (var osb in Directory.EnumerateFiles(folder, "*.osb").Order(StringComparer.OrdinalIgnoreCase))
            script += "\n" + Events(await File.ReadAllLinesAsync(osb, token));
        script = OsuScene.NormalizeSections(script);
        var scene = OsuScene.Parse(script);
        using var stage = new TemporaryFolder(parent);
        var session = await service.CreateAsync(stage.PathName, title, token);
        session = await service.ImportMediaAsync(session, audio, MediaKind.Audio, token);
        string? background = lines.Select(l => l.Split(',')).FirstOrDefault(f => f.Length >= 3 && f[0] is "0" or "Background")?[2].Trim().Trim('"');
        if (background != null)
        {
            session = await service.ImportMediaAsync(session, Asset(folder, background), MediaKind.Image, token);
        }
        string assets = Path.Combine(stage.PathName, "storyboard");
        Directory.CreateDirectory(assets);
        foreach (var name in scene.Sprites.SelectMany(s => Enumerable.Range(0, Math.Max(1, s.Frames)).Select(s.Texture)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            string path = Asset(assets, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Asset(folder, name), path, true);
        }
        var difficulties = new List<KaraokeFilmMaker.Domain.Projects.OsuDifficulty>();
        int chosen=0;
        string hitRoot=Directory.CreateDirectory(Path.Combine(stage.PathName,"hitsounds")).FullName;
        foreach(var file in Directory.EnumerateFiles(folder,"*.osu").Order(StringComparer.OrdinalIgnoreCase))
        {
            var data=await File.ReadAllLinesAsync(file,token);
            string relative=$"difficulty-{difficulties.Count}.osu";
            if(Path.GetFullPath(file).Equals(Path.GetFullPath(map),StringComparison.OrdinalIgnoreCase))chosen=difficulties.Count;
            File.Copy(file,Asset(hitRoot,relative));
            difficulties.Add(new(data.FirstOrDefault(l=>l.StartsWith("Version:"))?.Split(':',2)[1].Trim()??Path.GetFileNameWithoutExtension(file),relative));
            foreach(var sample in OsuHitsounds.Read(data,folder).Select(h=>h.Custom).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)){
                token.ThrowIfCancellationRequested();
                var samplePath=Asset(hitRoot,sample);
                if(File.Exists(samplePath))continue;
                Directory.CreateDirectory(Path.GetDirectoryName(samplePath)!);
                File.Copy(Asset(folder,sample),samplePath);
            }
        }
        session = await service.SaveAsync(session with { Project = session.Project with { StoryboardScript = script, OsuDifficulties=difficulties, HitsoundDifficulty=chosen } }, token);
        var filename = Path.GetFileName(session.ProjectFilePath!);
        string dest = Path.Combine(parent, Path.GetFileNameWithoutExtension(filename));
        string final = dest;
        for (int i = 2; Directory.Exists(final) || File.Exists(final); i++) final = dest + " (" + i + ")";
        Directory.Move(stage.PathName, final);
        string summary = $"{Path.GetFileName(map)} · {scene.Sprites.Count} 个精灵";
        if (scene.Unsupported.Count > 0) summary += " · 基础版略过或简化：" + string.Join("、", scene.Unsupported);
        return (Path.Combine(final, filename), summary);
    }

    public static async Task<WorkspaceSession> SaveDraftAsync(IWorkspaceService service, WorkspaceSession draft, string parent, CancellationToken token)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(draft.RootPath));
        parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        if (parent.Equals(root, StringComparison.OrdinalIgnoreCase) || parent.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请选择临时工程以外的位置。");
        using var stage = new TemporaryFolder(parent);
        var filename = Path.GetFileName(draft.ProjectFilePath!);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var dir in Directory.EnumerateDirectories(root, "*", options))
            Directory.CreateDirectory(Path.Combine(stage.PathName, Path.GetRelativePath(root, dir)));
        foreach (var file in Directory.EnumerateFiles(root, "*", options))
        {
            var relative = Path.GetRelativePath(root, file);
            if (relative == filename || relative == "project.recovery.kfp") continue;
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var output = File.Create(Path.Combine(stage.PathName, relative));
            await input.CopyToAsync(output, token).ConfigureAwait(false);
        }
        if (!draft.Project.MediaAssets.Any(a => a.Id == draft.Project.MasterAudioAssetId))
            throw new InvalidDataException("导入的工程缺少主歌曲，未保存。");
        var required = draft.Project.MediaAssets.Select(a => a.RelativePath)
            .Concat(OsuScene.Parse(draft.Project.StoryboardScript ?? "").Sprites
                .SelectMany(s => Enumerable.Range(0, Math.Max(1, s.Frames)).Select(i => Path.Combine("storyboard", s.Texture(i)))))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string relative in required)
        {
            token.ThrowIfCancellationRequested();
            var path = Asset(stage.PathName, relative);
            string original = Asset(root, relative);
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var input = File.OpenRead(original);
                using var output = File.Create(path);
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            }
            if (new FileInfo(path).Length == 0 || new FileInfo(path).Length != new FileInfo(original).Length)
                throw new InvalidDataException("素材未完整复制，未保存工程：" + relative);
        }
        await service.SaveAsync(draft with { RootPath = stage.PathName, ProjectFilePath = Path.Combine(stage.PathName, filename) }, token).ConfigureAwait(false);
        string dest = Path.Combine(parent, Path.GetFileNameWithoutExtension(filename));
        string final = dest;
        for (int i = 2; Directory.Exists(final) || File.Exists(final); i++) final = dest + " (" + i + ")";
        token.ThrowIfCancellationRequested();
        Directory.Move(stage.PathName, final);
        return await service.OpenAsync(Path.Combine(final, filename), CancellationToken.None).ConfigureAwait(false);
    }

    private sealed class TemporaryFolder(string parent) : IDisposable
    {
        public string PathName { get; } = Directory.CreateDirectory(Path.Combine(parent, ".lira-import-" + Guid.NewGuid().ToString("N"))).FullName;
        public void Dispose() { if (Directory.Exists(PathName)) Directory.Delete(PathName, true); }
    }
}
