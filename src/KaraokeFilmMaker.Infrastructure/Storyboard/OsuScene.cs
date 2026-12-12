// Adapted from ppy/osu LegacyStoryboardDecoder. See Upstream/LICENCE.txt.
using System.Globalization;

namespace KaraokeFilmMaker.Infrastructure.Storyboard;

public sealed record OsuCommand(string Kind, int Easing, double Start, double End, double[] From, double[] To);
public sealed record OsuSprite(int Layer, string Origin, string Path, double X, double Y, List<OsuCommand> Commands)
{
    public int Frames { get; init; }
    public double FrameDelay { get; init; }
    public bool LoopOnce { get; init; }
    public string Texture(int index) => Frames == 0 ? Path :
        System.IO.Path.ChangeExtension(Path, null) + index + System.IO.Path.GetExtension(Path);
    public double LastTime { get; set; }
}

public sealed class OsuScene
{
    public List<OsuSprite> Sprites { get; } = [];
    public HashSet<string> Unsupported { get; } = [];
    // Older imports may contain two consecutive copies of an entire .osb Events section.
    // Compare complete sections so deliberate repeated sprites inside one section survive.
    internal static string NormalizeSections(string script)
    {
        var sections = System.Text.RegularExpressions.Regex.Split(script.ReplaceLineEndings("\n"),
            @"(?m)(?=^\[[^\]\n]+\][ \t]*$)");
        string? previous = null;
        var kept = new List<string>(sections.Length);
        foreach (var section in sections)
        {
            string key = section.TrimEnd();
            if (key.StartsWith("[Events]\n", StringComparison.Ordinal) && key == previous) continue;
            kept.Add(section);
            previous = key;
        }
        return string.Concat(kept);
    }

    public static OsuScene Parse(string script)
    {
        var scene = new OsuScene();
        OsuSprite? sprite = null;
        Dictionary<string, string> variables = [];
        string section = "Events";
        List<OsuCommand>? loop = null;
        double loopStart = 0;
        int repeats = 0;
        void FinishLoop()
        {
            if (sprite != null && loop is { Count: > 0 })
            {
                double duration = loop.Max(c => c.End);
                if ((long)loop.Count * repeats + sprite.Commands.Count > 100000)
                    throw new InvalidDataException("Storyboard 循环超过基础版容量。");
                for (int i = 0; i < repeats; i++)
                    foreach (var c in loop)
                        sprite.Commands.Add(c with { Start = c.Start + loopStart + duration * i, End = c.End + loopStart + duration * i });
            }
            loop = null;
        }
        foreach (string source in NormalizeSections(script).Split('\n'))
        {
            var line = source.TrimEnd();
            if (line.Length == 0 || line.TrimStart().StartsWith("//")) continue;
            if (line.StartsWith('[')) { FinishLoop(); section = line.Trim('[', ']'); sprite = null; continue; }
            if (section == "Variables")
            {
                var pair = line.Split('=', 2);
                if (pair.Length == 2 && pair[0].StartsWith('$')) variables[pair[0]] = pair[1];
                continue;
            }
            if (section != "Events") continue;
            if (line.Contains('$')) foreach (var v in variables)
            {
                line = line.Replace(v.Key, v.Value);
                if (line.Length > 65536) throw new InvalidDataException("Storyboard 变量展开过长。");
            }
            int depth = line.Length - line.TrimStart(' ', '_').Length;
            var fields = line[depth..].Split(',').Select(f => f.Trim().Trim('"')).ToArray();
            string kind = fields[0];
            if (depth < 2) FinishLoop();
            if (depth == 0)
            {
                sprite = null;
                if (kind is "Sprite" or "4" or "Animation" or "6" && fields.Length >= 6)
                {
                    int layer = Array.IndexOf(new[] { "Background", "Fail", "Pass", "Foreground", "Overlay" }, fields[1]);
                    if (layer < 0 && !int.TryParse(fields[1], out layer)) throw new InvalidDataException("未知 Storyboard 图层。");
                    if (layer == 1) continue;
                    sprite = new(layer, fields[2], fields[3], Number(fields[4]), Number(fields[5]), []);
                    if (kind is "Animation" or "6")
                    {
                        if (fields.Length < 8 || !int.TryParse(fields[6], out int frames) || frames is < 1 or > 10000 || Number(fields[7]) <= 0)
                            throw new InvalidDataException("无效的 Storyboard 动画帧参数。");
                        sprite = sprite with { Frames = frames, FrameDelay = Number(fields[7]), LoopOnce = fields.ElementAtOrDefault(8) is "LoopOnce" or "1" };
                    }
                    scene.Sprites.Add(sprite);
                }
                else if (kind is not ("0" or "Background" or "2" or "Break")) scene.Unsupported.Add(kind);
            }
            else if (sprite != null && (depth == 1 || depth == 2 && loop != null))
            {
                if (kind == "L" && depth == 1 && fields.Length >= 3)
                {
                    loopStart = Number(fields[1]);
                    if (!int.TryParse(fields[2], out repeats) || repeats < 1) throw new InvalidDataException("无效的循环次数。");
                    loop = [];
                    continue;
                }
                if (kind == "P" && fields.Length == 5 && fields[4] == "A")
                {
                    double begin = Number(fields[2]);
                    double finish = fields[3] == "" ? begin : Number(fields[3]);
                    (loop ?? sprite.Commands).Add(new("Add", 0, begin, Math.Max(begin, finish), [], []));
                    continue;
                }
                int n = kind switch { "C" => 3, "M" or "V" => 2, "F" or "S" or "R" or "MX" or "MY" => 1, _ => 0 };
                if (n == 0) { scene.Unsupported.Add(kind); continue; }
                if (fields.Length < 4 + n) throw new InvalidDataException($"Storyboard 指令缺少参数：{line}");
                int ease = int.Parse(fields[1], CultureInfo.InvariantCulture);
                if (!Enum.IsDefined((osu.Framework.Graphics.Easing)ease)) scene.Unsupported.Add($"缓动 {ease}（线性替代）");
                double start = Number(fields[2]), end = fields[3] == "" ? start : Number(fields[3]);
                var values = fields.Skip(4).Select(Number).ToArray();
                // Legacy maps sometimes encode an instantaneous command with a stale or zero end time.
                end = Math.Max(start, end);
                if (values.Length % n != 0) throw new InvalidDataException($"无效指令：{line}");
                for (int i = 0; i < Math.Max(1, values.Length / n - 1); i++)
                {
                    int next = Math.Min(i + 1, values.Length / n - 1);
                    (loop ?? sprite.Commands).Add(new(kind, ease, start + i * (end - start), end + i * (end - start), values[(i * n)..((i + 1) * n)], values[(next * n)..((next + 1) * n)]));
                }
            }
        }
        FinishLoop();
        foreach (var s in scene.Sprites)
        {
            var sorted = s.Commands.OrderBy(c => c.Start).ToArray();
            s.Commands.Clear(); s.Commands.AddRange(sorted);
            s.LastTime = sorted.Length == 0 ? double.PositiveInfinity : sorted.Max(c => c.End);
        }
        return scene;
    }
    private static double Number(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && Math.Abs(n) < 1e10 ? n : throw new InvalidDataException("无效的 Storyboard 数值：" + value);
}
