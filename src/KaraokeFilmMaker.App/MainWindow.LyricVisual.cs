using System.Windows;
using System.Windows.Controls;
using KaraokeFilmMaker.Application.Rendering;
using KaraokeFilmMaker.Domain.Projects;

namespace KaraokeFilmMaker.App;

public partial class MainWindow
{
    private bool _syncingLyricVisual;
    private ComboBoxItem? _legacyVisual;

    private void RefreshLyricVisualFields()
    {
        if (LyricVisualTimingActions is null) { return; }
        var project = _workspace?.Project;
        int count = project?.Lyrics.Lines.Count(SubtitleSceneBuilder.HasDisplayTime) ?? 0;
        var selected = project?.LyricVisualStyle ?? LyricVisualStyle.None;
        _syncingLyricVisual = true;
        try
        {
            if (_legacyVisual is not null && !Equals(_legacyVisual.Tag, selected.ToString()))
            {
                LyricVisualCombo.Items.Remove(_legacyVisual);
                _legacyVisual = null;
            }
            if ((selected is LyricVisualStyle.FocusScroll or LyricVisualStyle.CinemaFade or LyricVisualStyle.SideDuet or LyricVisualStyle.WipeReveal) && _legacyVisual is null)
            {
                _legacyVisual = new ComboBoxItem { Tag = selected.ToString(), Content = "旧版 MV 样式 · " + selected };
                LyricVisualCombo.Items.Add(_legacyVisual);
            }
            foreach (ComboBoxItem item in LyricVisualCombo.Items)
            {
                item.IsEnabled = Equals(item.Tag, nameof(LyricVisualStyle.None)) || count > 0;
                item.IsSelected = Equals(item.Tag, selected.ToString());
            }
            LyricVisualCombo.IsEnabled = project is not null;
            KaraokeOverlayCheck.IsChecked = project?.ShowKaraokeSubtitles ?? true;
            KaraokeOverlayCheck.IsEnabled = project is not null;
            MvFuriganaCheck.IsChecked = project?.ShowMvFurigana == true;
            MvFuriganaCheck.IsEnabled = project is not null && selected != LyricVisualStyle.None && _legacyVisual is null;
            LyricVisualTimingActions.Visibility = project is not null && count == 0 ? Visibility.Visible : Visibility.Collapsed;
            LyricVisualHint.Text = project is null ? "打开工作区后可选择 MV 风格。"
                : count == 0 ? "MV 歌词需要句级时间。可导入 LRC / SRT，或给已有歌词打点。"
                : selected switch
                {
                    LyricVisualStyle.CinemaFade => "歌词在画面下方轻轻浮起，句尾淡出。",
                    LyricVisualStyle.SideDuet => "相邻两句轮流从左上、右下滑入。",
                    LyricVisualStyle.WipeReveal => "从左到右揭开整句文字和注音，再在句尾收暗。",
                    LyricVisualStyle.FocusScroll => "当前句居中突出，前后句随歌曲平滑上移。",
                    LyricVisualStyle.TypePoster => "歌词以大小字分组浮现在背景素材上，副行保留独立位置。",
                    LyricVisualStyle.Cadenza => "词组依次靠近、倾转，在唱到时亮起。",
                    LyricVisualStyle.Partita => "词组居中逐级错开，唱到的词组放大并亮起。",
                    LyricVisualStyle.Diorama => "歌词置于旋转的透视粒子环中，已打轴的字随演唱点亮。",
                    _ => $"已有 {count} 句带时间标记，可选择 MV 风格。",
                };
        }
        finally { _syncingLyricVisual = false; }
    }

    private async void LyricVisual_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLyricVisual || _workspace is null || LyricVisualCombo.SelectedItem is not ComboBoxItem item
            || !Enum.TryParse<LyricVisualStyle>(item.Tag?.ToString(), out var style)
            || _workspace.Project.LyricVisualStyle == style) { return; }
        if (!item.IsEnabled) { RefreshLyricVisualFields(); return; }
        await SetLyricLayersAsync(style, _workspace.Project.ShowKaraokeSubtitles);
    }

    private async void KaraokeOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingLyricVisual || _workspace is null) { return; }
        await SetLyricLayersAsync(_workspace.Project.LyricVisualStyle, KaraokeOverlayCheck.IsChecked == true);
    }

    private async void MvFurigana_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingLyricVisual || _workspace is null) { return; }
        await SetLyricLayersAsync(_workspace.Project.LyricVisualStyle, _workspace.Project.ShowKaraokeSubtitles, MvFuriganaCheck.IsChecked == true);
    }

    private async Task SetLyricLayersAsync(LyricVisualStyle style, bool showKaraoke, bool? showFurigana = null)
    {
        if (_workspace is null || _isBusy || _aiTaskRunning || !CanLeaveQuickEdit() || !CanLeaveSourceLyricEdit())
        { RefreshLyricVisualFields(); return; }
        await RunUiOperationAsync(() =>
        {
            _workspace = _workspace with { Project = _workspace.Project with
                { LyricVisualStyle = style, ShowKaraokeSubtitles = showKaraoke,
                  ShowMvFurigana = showFurigana ?? _workspace.Project.ShowMvFurigana, ModifiedAtUtc = DateTimeOffset.UtcNow } };
            RefreshLyricPreview(_playback.Position);
            return Task.CompletedTask;
        });
        RefreshLyricVisualFields();
    }
}
