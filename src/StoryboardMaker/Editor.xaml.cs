using KaraokeFilmMaker.Infrastructure.Workspaces;
using KaraokeFilmMaker.Infrastructure.Media;
using KaraokeFilmMaker.Domain.Media;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KaraokeFilmMaker.Infrastructure.Storyboard;
using Microsoft.Win32;

namespace StoryboardMaker;

public sealed record Item(string Name, string Kind, string? File = null, string? Script = null,
    double X = 640, double Y = 360, double Start = 0, double End = 5, double Size = 100, bool Fade = false, double SourceStart = 0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string TimeLabel => $"{TimeSpan.FromSeconds(Start):mm\\:ss\\.fff} – {TimeSpan.FromSeconds(End):mm\\:ss\\.fff}";

    [System.Text.Json.Serialization.JsonIgnore]
    public BitmapSource? Thumbnail
    {
        get
        {
            try
            {
                string? path = File;
                if (Kind == "osu" && Script != null && File != null)
                {
                    var sprite = OsuScene.Parse(Script).Sprites.FirstOrDefault();
                    if (sprite == null) return null;
                    path = OsuImport.Asset(File, sprite.Texture(0));
                }
                if (path == null || !System.IO.File.Exists(path)) return null;
                var preview = new BitmapImage();
                preview.BeginInit();
                preview.DecodePixelWidth = 156;
                preview.CacheOption = BitmapCacheOption.OnLoad;
                preview.UriSource = new Uri(path);
                preview.EndInit();
                preview.Freeze();
                return preview;
            }
            catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException or FormatException) { return null; }
        }
    }
    public Guid Id { get; init; } = Guid.NewGuid();
}
public sealed record Scene(List<Item> Objects, string? Audio);

public partial class Editor : Window
{
    private readonly ObservableCollection<Item> items = [];
    private readonly MediaPlayer player = new();
    private readonly Stopwatch watch = new();
    private readonly Dictionary<string, BitmapImage> images = [];
    private readonly Dictionary<string, OsuPainter> painters = [];
    private string? audio, filename;
    private bool dirty, ticking;
    private double origin;
    private Point? anchor;
    private Item? dragged;
    private Item? Current => Layers.SelectedItem as Item;

    public Editor()
    {
        InitializeComponent();
        items.CollectionChanged += (_, _) => Timeline.MarkLayoutDirty();
        Timeline.Picked += (time, item) =>
        {
            Stop();
            if (item != null)
            {
                Layers.SelectedItem = item;
                Layers.ScrollIntoView(item);
            }
            Seek.Value = time;
            Draw();
        };
        Layers.ItemsSource = items;
        var ordered = new System.Windows.Data.ListCollectionView(items);
        ordered.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(Item.Start), System.ComponentModel.ListSortDirection.Ascending));
        Cues.ItemsSource = ordered;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) => Tick();
        timer.Start();
        player.MediaOpened += (_, _) => RefreshDuration();
        player.MediaFailed += (_, e) => MessageBox.Show(this, e.ErrorException.Message, "歌曲播放失败");
        Closing += (_, e) => e.Cancel = !MayLeave();
        Closed += (_, _) => { timer.Stop(); player.Close(); };
        Draw();
    }

    private bool MayLeave()
    {
        if (!dirty) return true;
        return MessageBox.Show(this, "保存当前场景的修改？", "Storyboard Maker", MessageBoxButton.YesNoCancel) switch
        {
            MessageBoxResult.Yes => SaveFile(),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    private string? Pick(string filter)
    {
        var dialog = new OpenFileDialog { Filter = filter };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void Insert(Item item)
    {
        items.Insert(0, item);
        Layers.SelectedItem = item;
        dirty = true;
        RefreshDuration();
        Draw();
    }

    private void AddText(object sender, RoutedEventArgs e) =>
        Insert(new Item("歌词", "text", Start: Seek.Value, End: Seek.Value + 5));

    private BitmapImage ImageFile(string path)
    {
        if (images.TryGetValue(path, out var bitmap)) return bitmap;
        bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(path);
        bitmap.EndInit();
        bitmap.Freeze();
        return images[path] = bitmap;
    }

    private void AddImage(object sender, RoutedEventArgs e)
    {
        if (Pick("图片|*.png;*.jpg;*.jpeg;*.bmp") is not string path) return;
        try
        {
            var bitmap = ImageFile(path);
            Insert(new Item(Path.GetFileName(path), "image", path, Start: Seek.Value, End: Seek.Value + 5,
                Size: 100 * Math.Min(1, Math.Min(1280d / bitmap.PixelWidth, 720d / bitmap.PixelHeight))));
        }
        catch (Exception ex) { Error(ex); }
    }

    private void AddAudio(object sender, RoutedEventArgs e)
    {
        if (Pick("音频|*.mp3;*.wav;*.m4a;*.wma") is not string path) return;
        Stop();
        audio = path;
        player.Open(new Uri(path));
        dirty = true;
    }

    private async void ImportProject(object sender, RoutedEventArgs e)
    {
        if (Pick("LiraOK 工程|*.lrn") is string path)
            await ImportAsync(path);
    }

    private async void ImportFolder(object sender, RoutedEventArgs e)
    {
        if (OsuSetPicker.Pick(this) is { } source) await ImportAsync(source);
    }

    private async Task ImportAsync(string source)
    {
        if (!MayLeave()) return;
        IsEnabled = false;
        Stop();
        try
        {
            var repository = new KaraokeFilmMaker.Infrastructure.Persistence.JsonProjectRepository();
            string projectFile = source;
            if (Directory.Exists(source) || Path.GetExtension(source).Equals(".osu", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(source).Equals(".osz", StringComparison.OrdinalIgnoreCase))
            {
                // Imported assets must outlive the editor: saved scenes reference these files.
                var parent = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "StoryboardMaker", "Imports"));
                var service = new WorkspaceService(repository, new FfprobeMediaReader(MediaToolchain.Find()));
                projectFile = (await OsuImport.CreateAsync(service, source, parent.FullName, default)).ProjectFile;
            }

            var project = await repository.LoadAsync(projectFile, default);
            string root = Path.GetDirectoryName(projectFile)!;
            LoadWorkspace(project, root);
        }
        catch (Exception ex) { Error(ex); }
        finally { IsEnabled = true; }
    }
    public void LoadWorkspace(KaraokeFilmMaker.Domain.Projects.KaraokeProject project, string root, double position = 0)
    {
        var song = project.MediaAssets.FirstOrDefault(a => a.Id == project.MasterAudioAssetId);
        string? songPath = song == null ? null : WorkspacePaths.AssetPath(root, song);
        var imported = new List<Item>();
        int skippedVideos = 0;
        foreach (var clip in project.VideoClips.OrderBy(c => c.TrackIndex))
        {
            var asset = project.MediaAssets.First(a => a.Id == clip.MediaAssetId);
            if (asset.Kind != MediaKind.Image) { skippedVideos++; continue; }
            string path = WorkspacePaths.AssetPath(root, asset);
            var bitmap = ImageFile(path);
            imported.Add(new Item(asset.DisplayName, "image", path, Start: clip.TimelineStart.TotalSeconds,
                End: clip.TimelineEnd.TotalSeconds, Size: 100 * Math.Max(1280d / bitmap.PixelWidth, 720d / bitmap.PixelHeight)));
        }

        var script = project.StoryboardScript ?? "";
        var scene = OsuScene.Parse(script);
        var prefix = script.Split('\n').Any(l => l.Trim() == "WidescreenStoryboard:1")
            ? "[General]\nWidescreenStoryboard:1\n" : "";
        foreach (var sprite in scene.Sprites.OrderBy(s => s.Layer))
        {
            double start = Math.Max(0, sprite.Commands.FirstOrDefault()?.Start / 1000 ?? 0);
            imported.Add(new Item(sprite.Path, "osu", Path.Combine(OsuImport.SetRoot(root, project), "storyboard"), prefix + Encode(sprite),
                Start: start, End: Math.Max(start + .001, sprite.LastTime / 1000), SourceStart: start));
        }

        items.Clear();
        painters.Clear();
        foreach (var item in imported.AsEnumerable().Reverse()) items.Add(item);
        player.Close();
        audio = songPath;
        if (audio != null) player.Open(new Uri(audio));
        filename = null;
        dirty = true;
        RefreshDuration();
        Seek.Value = position;
        Layers.SelectedIndex = items.Count > 0 ? 0 : -1;
        Draw();
        Title = $"Storyboard Maker · {project.Title}";
        var notes = scene.Unsupported.ToList();
        if (skippedVideos > 0) notes.Add($"已跳过 {skippedVideos} 个视频片段");
        if (notes.Count > 0) MessageBox.Show(this, string.Join("、", notes), "导入说明");
    }

    private static string Encode(OsuSprite s)
    {
        var lines = new List<string> { "[Events]" };
        var header = FormattableString.Invariant($"{(s.Frames > 0 ? "Animation" : "Sprite")},{s.Layer},{s.Origin},\"{s.Path}\",{s.X},{s.Y}");
        if (s.Frames > 0) header += FormattableString.Invariant($",{s.Frames},{s.FrameDelay},{(s.LoopOnce ? "LoopOnce" : "LoopForever")}");
        lines.Add(header);
        foreach (var c in s.Commands)
        {
            if (c.Kind == "Add")
            {
                lines.Add(FormattableString.Invariant($" P,{c.Easing},{c.Start},{c.End},A"));
                continue;
            }
            var values = c.From.Concat(c.To).Select(n => n.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            lines.Add(FormattableString.Invariant($" {c.Kind},{c.Easing},{c.Start},{c.End},{string.Join(",", values)}"));
        }
        return string.Join("\n", lines);
    }

    private bool syncingSelection;

    private void CueSelected(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSelection || Cues.SelectedItem is not Item item) return;
        Stop();
        Layers.SelectedItem = item;
        Layers.ScrollIntoView(item);
        Seek.Value = item.Start + Math.Min(.25, (item.End - item.Start) / 2);
        Draw();
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        var item = Current;
        syncingSelection = true;
        Cues.SelectedItem = item;
        if (item != null) Cues.ScrollIntoView(item);
        syncingSelection = false;
        Draw();
        Caption.Text = item?.Name ?? "";
        Start.Text = item?.Start.ToString() ?? "";
        End.Text = item?.End.ToString() ?? "";
        Scale.Text = item?.Size.ToString("0.##") ?? "";
        Fade.IsChecked = item?.Fade ?? false;
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        if (Current is not { } item) return;
        if (!double.TryParse(Start.Text, out double start) || !double.TryParse(End.Text, out double end)
            || !double.TryParse(Scale.Text, out double size) || !double.IsFinite(start + end + size)
            || start < 0 || end <= start || size <= 0 || size > 2000 || string.IsNullOrWhiteSpace(Caption.Text))
        { MessageBox.Show(this, "请输入对象名、有效起止时间和 0 到 2000 之间的缩放值。"); return; }
        Replace(item, item with { Name = Caption.Text, Start = start, End = end, Size = size, Fade = Fade.IsChecked == true });
    }

    private void Replace(Item before, Item after)
    {
        items[items.IndexOf(before)] = after;
        Layers.SelectedItem = after;
        dirty = true;
        RefreshDuration();
        Draw();
    }

    private void Reorder(int delta)
    {
        int index = Layers.SelectedIndex;
        if (index < 0 || index + delta < 0 || index + delta >= items.Count) return;
        items.Move(index, index + delta);
        dirty = true;
        Draw();
    }
    private void Forward(object sender, RoutedEventArgs e) => Reorder(-1);
    private void Backward(object sender, RoutedEventArgs e) => Reorder(1);
    private void Remove(object sender, RoutedEventArgs e)
    {
        if (Current is not { } item) return;
        items.Remove(item);
        dirty = true;
        RefreshDuration();
        Draw();
    }

    private void RefreshDuration() => Seek.Maximum = Math.Max(player.NaturalDuration.HasTimeSpan ? player.NaturalDuration.TimeSpan.TotalSeconds : 0,
        Math.Max(10, items.Select(i => i.End).DefaultIfEmpty().Max()));

    private void RangeChanged(object sender, SelectionChangedEventArgs e) => Draw();

    private void Draw()
    {
        if (Stage == null || Clock == null) return;
        Stage.Children.Clear();
        double time = Seek.Value;
        double span = TimeRange.SelectedIndex switch { 0 => 2, 1 => 10, 2 => 30, _ => Seek.Maximum };
        Timeline.Update(items, time, Seek.Maximum, span, Current?.Id);
        string names = string.Join("、", items.Where(i => i.Start <= time && time < i.End).Select(i => Path.GetFileName(i.Name)));
        ActiveNames.Text = names.Length == 0 ? "当前无素材" : "当前出场  " + names;
        ActiveNames.ToolTip = ActiveNames.Text;
        Clock.Text = $"{time:0.00} / {Seek.Maximum:0.00} s";
        foreach (var item in items.Reverse())
        {
            if (time < item.Start || time >= item.End) continue;
            FrameworkElement element;
            double centerX = item.X, centerY = item.Y;
            if (item.Kind == "image")
            {
                var bitmap = ImageFile(item.File!);
                element = new Image { Source = bitmap, Width = bitmap.PixelWidth, Height = bitmap.PixelHeight };
            }
            else if (item.Kind == "osu")
            {
                if (!painters.TryGetValue(item.Script!, out var painter)) painters[item.Script!] = painter = new OsuPainter();
                var drawing = new DrawingGroup();
                using (var dc = drawing.Open()) painter.Draw(dc, item.Script, item.File, (time - item.Start + item.SourceStart) * 1000, 1280, 720, true);
                var bounds = drawing.Bounds;
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) continue;
                centerX += (bounds.X + bounds.Width / 2 - 640) * item.Size / 100;
                centerY += (bounds.Y + bounds.Height / 2 - 360) * item.Size / 100;
                element = new System.Windows.Shapes.Rectangle { Width = bounds.Width, Height = bounds.Height,
                    Fill = new DrawingBrush(drawing) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds } };
            }
            else element = new TextBlock { Text = item.Name, Foreground = Brushes.White, FontSize = 58, FontWeight = FontWeights.Bold };
            double fraction = item.Fade ? Math.Clamp((time - item.Start) / .45, 0, 1) : 1;
            element.Tag = item;
            element.Opacity = fraction;
            element.LayoutTransform = new ScaleTransform(item.Size / 100, item.Size / 100);
            element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(element, centerX - element.DesiredSize.Width / 2);
            Canvas.SetTop(element, centerY - element.DesiredSize.Height / 2 + (1 - fraction) * 42);
            Stage.Children.Add(element);
            if (item.Id == Current?.Id)
            {
                var outline = new System.Windows.Shapes.Rectangle { Width = element.DesiredSize.Width, Height = element.DesiredSize.Height,
                    Stroke = Brushes.DeepSkyBlue, StrokeThickness = 2, IsHitTestVisible = false };
                Canvas.SetLeft(outline, Canvas.GetLeft(element));
                Canvas.SetTop(outline, Canvas.GetTop(element));
                Stage.Children.Add(outline);
                Panel.SetZIndex(outline, 1);
            }
        }
    }

    private void Down(object sender, MouseButtonEventArgs e)
    {
        dragged = (e.OriginalSource as FrameworkElement)?.Tag as Item;
        if (dragged == null) return;
        Stop();
        Layers.SelectedItem = dragged;
        anchor = e.GetPosition(Stage);
        Stage.CaptureMouse();
    }
    private void Move(object sender, MouseEventArgs e)
    {
        if (anchor is not Point from || dragged is null) return;
        var to = e.GetPosition(Stage);
        var updated = dragged with { X = dragged.X + to.X - from.X, Y = dragged.Y + to.Y - from.Y };
        Replace(dragged, updated);
        dragged = updated;
        anchor = to;
    }
    private void Up(object sender, MouseButtonEventArgs e) { anchor = null; dragged = null; Stage.ReleaseMouseCapture(); }

    private void Stop() { watch.Reset(); player.Pause(); PlayButton.Content = "播放"; }
    private void Play(object sender, RoutedEventArgs e)
    {
        if (watch.IsRunning) { Stop(); return; }
        if (Loop.IsChecked == true && Current is { } item) Seek.Value = item.Start;
        else if (Seek.Value >= Seek.Maximum) Seek.Value = 0;
        origin = Seek.Value;
        player.Position = TimeSpan.FromSeconds(origin);
        player.Play();
        watch.Restart();
        PlayButton.Content = "暂停";
    }
    private void Tick()
    {
        if (!watch.IsRunning) return;
        double next = origin + watch.Elapsed.TotalSeconds;
        if (Loop.IsChecked == true && Current is { } item && next >= item.End)
        {
            Seek.Value = item.Start;
            origin = item.Start;
            player.Position = TimeSpan.FromSeconds(origin);
            player.Play();
            watch.Restart();
            return;
        }
        ticking = true;
        Seek.Value = Math.Min(next, Seek.Maximum);
        ticking = false;
        if (next >= Seek.Maximum) Stop();
    }
    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ticking && watch.IsRunning)
        {
            origin = Seek.Value;
            player.Position = TimeSpan.FromSeconds(origin);
            watch.Restart();
        }
        Draw();
    }

    private void Save(object sender, RoutedEventArgs e) => SaveFile();
    private bool SaveFile()
    {
        var dialog = new SaveFileDialog { Filter = "Storyboard Maker 场景|*.sbscene", FileName = filename ?? "新场景.sbscene" };
        if (dialog.ShowDialog(this) != true) return false;
        string tmp = dialog.FileName + "." + Guid.NewGuid() + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Scene(items.ToList(), audio)));
            File.Move(tmp, dialog.FileName, true);
            filename = dialog.FileName;
            dirty = false;
            return true;
        }
        catch (Exception ex) { Error(ex); return false; }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    private void Open(object sender, RoutedEventArgs e)
    {
        if (Pick("Storyboard Maker 场景|*.sbscene") is not string path || !MayLeave()) return;
        try
        {
            var scene = JsonSerializer.Deserialize<Scene>(File.ReadAllText(path)) ?? throw new InvalidDataException();
            foreach (var item in scene.Objects)
            {
                if (!double.IsFinite(item.X + item.Y + item.Start + item.End + item.Size) || item.Start < 0 ||
                    item.End <= item.Start || item.Size <= 0) throw new InvalidDataException("对象参数无效。");
                if (item.Kind == "image") ImageFile(item.File!);
                else if (item.Kind == "osu") OsuScene.Parse(item.Script!);
                else if (item.Kind != "text") throw new InvalidDataException("未知对象类型。");
            }
            Stop();
            player.Close();
            audio = scene.Audio;
            if (audio != null) player.Open(new Uri(audio));
            items.Clear();
            painters.Clear();
            foreach (var item in scene.Objects) items.Add(item);
            filename = path;
            RefreshDuration();
            Seek.Value = 0;
            Layers.SelectedIndex = items.Count > 0 ? 0 : -1;
            Draw();
            dirty = false;
        }
        catch (Exception ex) { Error(ex); }
    }
    private void Error(Exception ex) => MessageBox.Show(this, ex.Message, "Storyboard Maker");
}
