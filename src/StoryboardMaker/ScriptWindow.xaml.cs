using KaraokeFilmMaker.Infrastructure.Storyboard;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace StoryboardMaker;

public partial class ScriptWindow : Window
{
    private readonly bool js;
    private readonly string root;
    private readonly OsuPainter painter = new();
    private readonly CancellationTokenSource closed = new();
    public string Script { get; private set; } = "";
    public bool AppendInstances { get; private set; }
    private readonly bool editingInstance;
    public ScriptWindow(bool js, string root, string source, bool editingInstance = false)
    {
        InitializeComponent();
        this.js = js;
        this.editingInstance = editingInstance;
        Commit.Content = !js || editingInstance ? "替换所选实例" : "新增到场景";
        Append.Visibility = js && editingInstance ? Visibility.Visible : Visibility.Collapsed;
        this.root = root;
        Title = js ? "JS 动画生成预览" : "编辑 osu! 原生脚本";
        Source.Text = source;
        Status.Text = js ? "预览会在本机执行输入的 JavaScript，请先审阅代码。素材目录：" + root : "编辑单个精灵及其命令，拖动时间滑块检查效果。";
        Source.TextChanged += (_, _) => { Append.IsEnabled = Commit.IsEnabled = false; Script = ""; Frame.Source = null; Output.Clear(); };
        Closed += (_, _) => closed.Cancel();
    }

    private async void Preview(object sender, RoutedEventArgs e)
    {
        PreviewButton.IsEnabled = Source.IsEnabled = Append.IsEnabled = Commit.IsEnabled = false;
        try
        {
            string script = js ? await Generate(Source.Text, closed.Token) : Source.Text;
            var scene = OsuScene.Parse(script);
            if (scene.Sprites.Count == 0 || (!js && scene.Sprites.Count != 1))
                throw new InvalidDataException("原生对象编辑需要一个精灵，生成场景至少需要一个精灵。");
            if (scene.Unsupported.Count > 0) throw new InvalidDataException("当前预览不支持：" + string.Join("、", scene.Unsupported));
            foreach (var sprite in scene.Sprites)
            {
                if (!double.IsFinite(sprite.LastTime) || sprite.LastTime <= 0) throw new InvalidDataException("请设置有效的结束时间。");
                for (int i = 0; i < Math.Max(1, sprite.Frames); i++)
                    if (!File.Exists(OsuImport.Asset(root, sprite.Texture(i)))) throw new FileNotFoundException("缺少图片：" + sprite.Texture(i));
            }
            Output.Text = Script = script;
            Time.Minimum = Math.Max(0, scene.Sprites.Min(s => s.Commands.First().Start));
            Time.Maximum = scene.Sprites.Max(s => s.LastTime);
            Time.Value = Math.Min(Time.Minimum + 200, (Time.Minimum + Time.Maximum) / 2);
            Render();
            Commit.IsEnabled = !editingInstance || scene.Sprites.Count == 1;
            Append.IsEnabled = true;
        }
        catch (Exception ex) { Script = ""; Frame.Source = null; Output.Clear(); Status.Text = ex.Message; }
        finally { PreviewButton.IsEnabled = Source.IsEnabled = true; }
    }

    private void Render()
    {
        if (string.IsNullOrEmpty(Script)) return;
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0,0,1280,720));
            painter.Draw(dc, Script, root, Time.Value, 1280, 720, true);
        }
        Frame.Source = new DrawingImage(drawing);
        Status.Text = $"预览时间 {Time.Value:0} ms · {root}";
    }
    private void TimeChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => Render();
    private void AddInstance(object sender, RoutedEventArgs e) { AppendInstances = true; DialogResult = true; }
    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;

    private static async Task<string> Generate(string source, CancellationToken cancel)
    {
        var temp = Directory.CreateTempSubdirectory("StoryboardJS-");
        try
        {
            string module = Path.Combine(temp.FullName, "design.mjs"), result = Path.Combine(temp.FullName, "draft.osb");
            await File.WriteAllTextAsync(module, source, cancel);
            string bin = Path.Combine(AppContext.BaseDirectory, "generator");
            var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "tools", "ai-runtime", "node.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, WorkingDirectory = temp.FullName };
            info.Environment.Remove("NODE_OPTIONS");
            foreach (string arg in new[] { "--permission", "--max-old-space-size=96", "--allow-fs-read=" + bin, "--allow-fs-read=" + module, "--allow-fs-write=" + result, Path.Combine(bin,"generate.mjs"), module, result })
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info)!;
            var errors = process.StandardError.ReadToEndAsync();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            try { await process.WaitForExitAsync(deadline.Token); }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync(); throw new InvalidOperationException("JS 预览已取消或超过 10 秒。"); }
            var error = await errors;
            if (process.ExitCode != 0) throw new InvalidOperationException(error.Trim());
            if (new FileInfo(result).Length > 4_000_000) throw new InvalidDataException("生成脚本超过 4 MB。");
            return await File.ReadAllTextAsync(result, cancel);
        }
        finally { temp.Delete(true); }
    }
}

public partial class Editor
{
    private void NativeScript(object sender, RoutedEventArgs e)
    {
        if (Current is not { Kind: "osu", File: not null, Script: not null } item)
        { MessageBox.Show(this, "请先选择一个 osu! 精灵。"); return; }
        Stop();
        var editor = new ScriptWindow(false, item.File, item.Script) { Owner = this };
        if (editor.ShowDialog() != true) return;
        var sprite = OsuScene.Parse(editor.Script).Sprites.Single();
        double start = Math.Max(0, sprite.Commands.First().Start / 1000);
        double offset = item.Start - item.SourceStart;
        double timelineStart = Math.Max(0, start + offset);
        Replace(item, item with { Script = editor.Script, SourceStart = start, Start = timelineStart,
            End = timelineStart + Math.Max(.001, sprite.LastTime / 1000 - start) });
        Seek.Value = timelineStart;
    }

    private void JsScript(object sender, RoutedEventArgs e)
    {
        Stop();
        var reference = Current?.Kind == "osu" ? Current : items.FirstOrDefault(i => i.Kind == "osu");
        string? root = reference?.File;
        string texture;
        if (root != null) texture = OsuScene.Parse(reference!.Script!).Sprites.First().Texture(0);
        else
        {
            string? image = Current?.Kind == "image" ? Current.File : Pick("示例素材图片|*.png;*.jpg;*.jpeg");
            if (image == null) return;
            root = Path.GetDirectoryName(image)!;
            texture = Path.GetFileName(image);
        }
        int start = (int)Math.Round(Seek.Value * 1000);
        string code = "export default function ({ sprite }) {\n  sprite(" + System.Text.Json.JsonSerializer.Serialize(texture) + ")\n" +
            $"    .move({start}, {start+500}, [400, 240], [320, 240], 2)\n    .fade({start}, {start+500}, 0, 1)\n    .fade({start+1500}, {start+2000}, 1, 0);\n}}";
        var target = Current?.Kind == "osu" ? Current : null;
        var editor = new ScriptWindow(true, root, code, target != null) { Owner = this };
        if (editor.ShowDialog() != true) return;
        ApplyGenerated(editor.Script, root, editor.AppendInstances ? null : target);
    }

    private void ApplyGenerated(string script, string root, Item? target)
    {
        var sprites = OsuScene.Parse(script).Sprites.OrderBy(s => s.Layer).ToArray();
        if (target != null && sprites.Length != 1) throw new InvalidOperationException("替换一个实例需要生成一个精灵。");
        foreach (var sprite in sprites)
        {
            double begin = Math.Max(0, sprite.Commands.First().Start / 1000);
            if (target == null)
                Insert(new Item(sprite.Path, "osu", root, Encode(sprite), Start: begin, End: sprite.LastTime / 1000, SourceStart: begin));
            else
                Replace(target, target with { Script = script, File = root, Name = sprite.Path, Start = begin,
                    End = sprite.LastTime / 1000, SourceStart = begin });
        }
        Seek.Value = sprites.Min(s => Math.Max(0,s.Commands.First().Start / 1000));
    }
}
