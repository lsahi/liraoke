using System.Windows;
using System.Windows.Media;
using KaraokeFilmMaker.Domain.Time;
using KaraokeFilmMaker.Infrastructure.Storyboard;

namespace KaraokeFilmMaker.App.Controls;

public sealed class StoryboardOverlay : FrameworkElement
{
    private readonly OsuPainter _painter = new();
    private string? _script;
    private string? _root;
    private ProjectTime _time;

    private Task<FollowLight>? _light;
    private async Task RefreshLightAsync(Task<FollowLight> light)
    {
        try { await light; }
        catch (Exception ex) { if (_light == light) ToolTip = "跟随光点分析失败：" + ex.Message; }
        if (_light == light) InvalidateVisual();
    }

    public void Update(string? script, string? root, ProjectTime time, Task<FollowLight>? light = null)
    {
        if (_light != light) { _light = light; ToolTip = null; if (light != null) _ = RefreshLightAsync(light); InvalidateVisual(); }
        if (_script == script && _root == root && (_time == time || string.IsNullOrEmpty(script)))
            return;

        _script = script;
        _root = root;
        _time = time;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        _painter.Draw(context, _script, _root, _time.TotalMilliseconds, ActualWidth, ActualHeight, followLight: _light?.IsCompletedSuccessfully == true ? _light.Result : null);
    }
}
