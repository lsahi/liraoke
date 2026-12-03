using System.Windows;
using System.Windows.Media;
using KaraokeFilmMaker.Domain.Projects;
using KaraokeFilmMaker.Domain.Time;
using KaraokeFilmMaker.Infrastructure.Rendering;

namespace KaraokeFilmMaker.App.Controls;

public sealed class SubtitleOverlay : FrameworkElement
{
    private readonly WpfProjectOverlayPainter _overlays = new();
    private KaraokeProject? _project;
    private ProjectTime _time;
    public bool UseProjectLyricVisuals { get; set; } = true;


    public void Update(KaraokeProject? project, ProjectTime time)
    {
        if (ReferenceEquals(_project, project) && _time == time)
        {
            return;
        }

        _project = project;

        _time = time;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (_project is not null)
        {
            _overlays.Draw(drawingContext, _project, _time, ActualWidth, ActualHeight, practiceRoom: !UseProjectLyricVisuals);
        }
    }
}
