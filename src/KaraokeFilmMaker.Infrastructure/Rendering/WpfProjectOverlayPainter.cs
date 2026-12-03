using System.Windows.Media;
using KaraokeFilmMaker.Application.Rendering;
using KaraokeFilmMaker.Domain.Projects;
using KaraokeFilmMaker.Domain.Time;

namespace KaraokeFilmMaker.Infrastructure.Rendering;

/// <summary>Composites the project's transparent overlays in export order above the media and spectrum.</summary>
public sealed class WpfProjectOverlayPainter
{
    private readonly SubtitleSceneBuilder _scenes = new();
    private readonly WpfSubtitlePainter _subtitles = new();
    private readonly WpfSongTitlePainter _title = new();
    private readonly WpfMvLyricPainter _mv = new();


    public void Draw(DrawingContext context, KaraokeProject project, ProjectTime time,
        double width, double height, bool practiceRoom = false)
    {

        if (!practiceRoom && project.LyricVisualStyle != LyricVisualStyle.None)
        {
            var scene = _scenes.BuildMvScene(project, time);
            if (project.LyricVisualStyle is LyricVisualStyle.TypePoster or LyricVisualStyle.Cadenza or LyricVisualStyle.Partita or LyricVisualStyle.Diorama)
                _mv.Draw(context, scene, time, width, height, project.LyricVisualStyle, project.ShowMvFurigana);
            else
                _subtitles.Draw(context, scene, project.SubtitleStyle, width, height, project.Roles);
        }
        if (!practiceRoom) { _title.Draw(context, project, width, height); }
        if (practiceRoom || project.ShowKaraokeSubtitles)
            _subtitles.Draw(context, _scenes.Build(project.Lyrics, time), project.SubtitleStyle, width, height, project.Roles);
        if (practiceRoom) { _title.Draw(context, project, width, height); }
    }
}
