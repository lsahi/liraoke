using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KaraokeFilmMaker.Infrastructure.Storyboard;

public sealed class OsuPainter
{
    private string? _script, _root;
    private OsuScene? _scene;
    private bool _widescreen;
    private readonly Dictionary<string, BitmapSource?> _textures = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<(string, int, bool), BitmapSource> _variants = new();
    private long _variantBytes;

    private BitmapSource TextureVariant(string path, BitmapSource image, int tint, bool additive)
    {
        if (tint == 0xffffff && !additive) return image;
        var key = (path, tint, additive);
        if (_variants.TryGetValue(key, out var cached)) return cached;
        var source = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
        int stride = checked(source.PixelWidth * 4);
        var data = new byte[checked(stride * source.PixelHeight)];
        source.CopyPixels(data, stride, 0);
        for (int i = 0; i < data.Length; i += 4)
        {
            for (int c = 0; c < 3; c++)
                data[i+c] = (byte)((data[i+c] * ((tint >> (8*c)) & 255) + 127) / 255);
            // Source-over with zero attenuation adds the premultiplied light to the destination.
            if (additive) data[i+3] = 0;
        }
        var result = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, data, stride);
        result.Freeze();
        if (_variantBytes + data.Length > 96L * 1024 * 1024) { _variants.Clear(); _variantBytes = 0; }
        _variantBytes += data.Length;
        return _variants[key] = result;
    }

    public void Draw(DrawingContext dc, string? script, string? root, double ms, double width, double height, bool rootIsAssetDirectory = false, FollowLight? followLight = null)
    {
        if (script != _script || root != _root)
        {
            _scene = string.IsNullOrWhiteSpace(script) ? null : OsuScene.Parse(script);
            _scene?.Sprites.SortByLayer();
            _widescreen = script?.Split('\n').Any(line => line.Trim().Equals("WidescreenStoryboard:1", StringComparison.OrdinalIgnoreCase)) == true;
            _variants.Clear(); _variantBytes = 0; _textures.Clear(); _script = script; _root = root;
        }
        if (_scene == null || root == null || width <= 0 || height <= 0) return;
        // The imported background covers the output. Crop the same authored canvas for every layer.
        double fit = Math.Max(width / (_widescreen ? 854d : 640d), height / 480);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
        dc.PushTransform(new MatrixTransform(fit, 0, 0, fit, (width - 640 * fit) / 2, (height - 480 * fit) / 2));
        foreach (var s in _scene.Sprites)
        {
            double start = s.Commands.Count > 0 ? s.Commands[0].Start : 0;
            if (ms < start || ms > s.LastTime) continue;
            double frame = s.Frames == 0 ? 0 : Math.Floor((ms - start) / s.FrameDelay);
            string texture = s.Texture(s.Frames == 0 ? 0 : (int)(s.LoopOnce ? Math.Min(frame, s.Frames - 1) : frame % s.Frames));
            if (!_textures.TryGetValue(texture, out var image))
            {
                string path = OsuImport.Asset(rootIsAssetDirectory ? root : OsuImport.Asset(root, "storyboard"), texture);
                if (File.Exists(path))
                {
                    using var stream = File.OpenRead(path);
                    image = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad).Frames[0];
                    image.Freeze();
                }
                _textures[texture] = image;
            }
            if (image == null) continue;
            double x = s.X, y = s.Y, sx = 1, sy = 1, angle = 0, alpha = 1;
            int tint = 0xffffff;
            bool additive = false, hasTint = false;
            bool hasX = false, hasY = false, hasScale = false, hasRotation = false, hasFade = false;
            foreach (var c in s.Commands)
            {
                double t = c.End <= c.Start ? (ms < c.Start ? 0 : 1) : Math.Clamp((ms - c.Start) / (c.End - c.Start), 0, 1);
                t = new osu.Framework.Graphics.Transforms.DefaultEasingFunction((osu.Framework.Graphics.Easing)c.Easing).ApplyEasing(t);
                double Value(int i) => c.From[i] + (c.To[i] - c.From[i]) * t;
                bool started = c.Start <= ms;
                if (c.Kind == "C" && (started || !hasTint))
                {
                    int Channel(int i) => (int)Math.Clamp(Math.Round(Value(i)), 0, 255);
                    tint = Channel(0) << 16 | Channel(1) << 8 | Channel(2);
                    hasTint = true;
                }
                if (c.Kind == "Add" && started && (c.Start == c.End || ms <= c.End)) additive = true;
                if ((c.Kind is "MX" or "M") && (started || !hasX)) { x = Value(0); hasX = true; }
                if ((c.Kind is "MY" or "M") && (started || !hasY)) { y = Value(c.Kind == "M" ? 1 : 0); hasY = true; }
                if ((c.Kind is "S" or "V") && (started || !hasScale)) { sx = Value(0); sy = Value(c.Kind == "V" ? 1 : 0); hasScale = true; }
                if (c.Kind == "F" && (started || !hasFade)) { alpha = Value(0); hasFade = true; }
                if (c.Kind == "R" && (started || !hasRotation)) { angle = Value(0); hasRotation = true; }
            }
            string origin = s.Origin switch { "0" => "TopLeft", "1" => "Centre", "2" => "CentreLeft", "3" => "TopRight", "4" => "BottomCentre", "5" => "TopCentre", "6" => "CentreRight", "7" => "BottomLeft", "8" => "BottomRight", _ => s.Origin };
            double ox = origin.EndsWith("Left") ? 0 : origin.EndsWith("Right") ? 1 : .5;
            double oy = origin.StartsWith("Top") ? 0 : origin.StartsWith("Bottom") ? 1 : .5;
            var matrix = Matrix.Identity; matrix.Scale(sx, sy); matrix.Rotate(angle * 180 / Math.PI); matrix.Translate(x, y);
            dc.PushTransform(new MatrixTransform(matrix)); dc.PushOpacity(Math.Clamp(alpha, 0, 1));
            dc.DrawImage(TextureVariant(texture, image, tint, additive), new Rect(-ox * image.PixelWidth, -oy * image.PixelHeight, image.PixelWidth, image.PixelHeight));
            dc.Pop(); dc.Pop();
        }
        followLight?.Draw(dc, ms);
        dc.Pop(); dc.Pop();
    }
}

internal static class OsuLayerOrder
{
    internal static void SortByLayer(this List<OsuSprite> sprites)
    {
        var sorted = sprites.OrderBy(s => s.Layer).ToArray();
        sprites.Clear(); sprites.AddRange(sorted);
    }
}
