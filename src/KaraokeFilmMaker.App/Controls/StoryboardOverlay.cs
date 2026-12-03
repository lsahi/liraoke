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

    public void Update(string? script, string? root, ProjectTime time)
    {
        if (_script == script && _root == root && (_time == time || string.IsNullOrEmpty(script)))
            return;

        _script = script;
        _root = root;
        _time = time;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        _painter.Draw(context, _script, _root, _time.TotalMilliseconds, ActualWidth, ActualHeight);
    }
}
