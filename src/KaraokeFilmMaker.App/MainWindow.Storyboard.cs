using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using KaraokeFilmMaker.Infrastructure.Storyboard;

namespace KaraokeFilmMaker.App;

public partial class MainWindow
{
    private async void StoryboardMaker_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _aiTaskRunning) return;
        try
        {
            if (IsOsuDraft && !await SaveCurrentWorkspaceAsync()) return;
            OpenStoryboardMaker();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "故事板制作"); }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void OpenStoryboardMaker()
    {
        var editor = new StoryboardMaker.Editor { Owner = this };
        if (_workspace is { } session)
            editor.Loaded += (_, _) => editor.LoadWorkspace(session.Project, session.RootPath, _playback.Position.TotalSeconds);
        editor.ShowDialog();
    }

    private void OpenButtonMenu_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    private async void OsuFile_Click(object sender, RoutedEventArgs e)
    {
        if (OsuSetPicker.Pick(this) is not { } source) return;
        await ImportOsuAsync(source);
    }

    private async void StoryDifficultyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingHits || _isBusy || _aiTaskRunning || _workspace is not { } session || StoryDifficulty.SelectedIndex < 0) return;
        int selected = StoryDifficulty.SelectedIndex;
        if (session.Project.StoryboardDifficulty == selected) return;
        try
        {
            await RunUiOperationAsync(async () => {
                var project = await Task.Run(() => OsuImport.SelectDifficultyAsync(session.RootPath, session.Project, selected, _operationCancellation!.Token));
                _workspace = session with { Project = project };
                RefreshLyricPreview(_playback.Position);
            });
        }
        finally { RefreshAudioVisualizationFields(); }
    }

    private async Task ImportOsuAsync(string source)
    {
        if (_isBusy || _aiTaskRunning || !CanLeaveQuickEdit() || !CanLeaveSourceLyricEdit()) return;
        if (_workspace is { ProjectFilePath: not null } current && !IsOsuDraft)
        {
            if (!string.IsNullOrEmpty(current.Project.StoryboardScript) && MessageBox.Show(this, "将使用新谱面集替换当前故事板和难度配置。继续导入？", "导入 osu! 项目", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            await RunUiOperationAsync(async () => {
                if (!await ApplySourceLyricDraftAsync()) return;
                ApplyLyricRowsToProject(); ApplyVideoRowsToProject(); ApplySubtitleStyleFields(); ApplyExportPreset();
                var before = _workspace!;
                _workspace = await Task.Run(() => OsuImport.ImportIntoAsync(_workspaceService, before, source, _operationCancellation!.Token));
                RecordHistory(before);
                _awaitingFirstSave = null;
                _lastExplicitContent = KaraokeFilmMaker.Infrastructure.Persistence.ProjectRecoveryStore.Content(_workspace.Project);
                RefreshWorkspaceDisplay(); RefreshVideoRows(); RefreshAudioVisualizationFields();
                await PrepareProjectPlaybackAsync();
                RefreshLyricPreview(_playback.Position);
                StatusText.Text = "osu! 谱面集已导入并保存到当前工程。";
            });
            return;
        }
        if (_workspace != null && (_markers.Count > 0 || _undoneMarkers.Count > 0 ||
            KaraokeFilmMaker.Infrastructure.Persistence.ProjectRecoveryStore.Content(_workspace.Project) != _lastExplicitContent) &&
            MessageBox.Show(this, "打开导入的新工程会离开当前尚未保存的编辑。继续吗？", "导入 osu! 谱面", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        string? projectFile = null, summary = null;
        await RunUiOperationAsync(async () =>
        {
            var token = _operationCancellation!.Token;
            string parent = Directory.CreateTempSubdirectory("LiraOK-OsuDraft-").FullName;
            _osuDraftDirectories.Add(parent);
            (projectFile, summary) = await Task.Run(() => OsuImport.CreateAsync(_workspaceService, source, parent, token), token);
        });
        if (projectFile != null)
        {
            await OpenWorkspaceEntryAsync(projectFile);
            if (_workspace?.ProjectFilePath == projectFile)
            {
                _awaitingFirstSave = _workspace.Project.Id;
                _osuDraftId = _workspace.Project.Id;
                StatusText.Text = "Storyboard 已导入，首次保存时选择工程位置：" + summary;
            }
        }
    }

    private Guid? _awaitingFirstSave;
    private readonly List<string> _osuDraftDirectories = [];
    private Guid? _osuDraftId;
    private bool IsOsuDraft => _workspace != null && (_workspace.Project.Id == _osuDraftId ||
        _osuDraftDirectories.Contains(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(_workspace.RootPath))!, StringComparer.OrdinalIgnoreCase));

    private async Task<bool> SaveCurrentWorkspaceAsync(bool closing = false)
    {
        if (_workspace == null) return false;
        if (IsOsuDraft)
        {
            var dialog = new OpenFolderDialog { Title = "保存 osu! 工程：选择上级目录，将在其中创建独立工程文件夹",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) };
            if (dialog.ShowDialog(this) != true) return false;
            var draft = _workspace;
            var parent = dialog.FolderName;
            if (_osuDraftDirectories.Any(path => parent.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                parent.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("请选择应用临时目录以外的位置。");
            var token = _operationCancellation?.Token ?? CancellationToken.None;
            if (closing) token = CancellationToken.None;
            _workspace = await Task.Run(() => OsuImport.SaveDraftAsync(_workspaceService, draft, parent, token), token);
            _osuDraftId = null;
            _dialogLocations.Remember(Dialogs.DialogLocation.OpenWorkspace, _workspace.RootPath);
            if (!closing)
            {
                await ResetPlaybackAsync();
                await PreparePreviewsAsync();
                await LoadMasterAudioIfAvailableAsync();
                RefreshMediaLibrary();
            }
        }
        else _workspace = await _workspaceService.SaveAsync(_workspace);
        _awaitingFirstSave = null;
        return true;
    }

    private async void StoryboardEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace == null || _isBusy || _aiTaskRunning) return;
        var editor = new TextBox
        {
            Text = _workspace.Project.StoryboardScript ?? "[Events]\n",
            AcceptsReturn = true,
            AcceptsTab = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Consolas")
        };
        var panel = new DockPanel { Margin = new Thickness(12) };
        Dictionary<string, string> pending = new(StringComparer.OrdinalIgnoreCase);
        var add = new Button { Content = "添加精灵图片…", HorizontalAlignment = HorizontalAlignment.Left };
        DockPanel.SetDock(add, Dock.Top); panel.Children.Add(add);
        add.Click += (_, _) =>
        {
            var file = new OpenFileDialog { Filter = "精灵图片|*.png;*.jpg;*.jpeg;*.bmp" };
            if (file.ShowDialog(Window.GetWindow(add)) != true) return;
            string name = Guid.NewGuid().ToString("N") + Path.GetExtension(file.FileName);
            pending.Add(name, file.FileName);
            long start = (long)_playback.Position.TotalMilliseconds;
            editor.AppendText($"\n[Events]\nSprite,Foreground,Centre,\"{name}\",320,240\n F,0,{start},{start + 3000},1\n");
            editor.ScrollToEnd();
        };
        var apply = new Button { Content = "应用脚本", Padding = new Thickness(10, 5, 10, 5), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(apply, Dock.Bottom); panel.Children.Add(apply);
        var help = new TextBlock { Text = "精灵图片路径相对于工程的 storyboard 文件夹。", Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(help, Dock.Top); panel.Children.Add(help); panel.Children.Add(editor);
        var dialog = new Window { Title = "Storyboard 脚本", Owner = this, Width = 780, Height = 540, Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        string warnings = "";
        apply.Click += (_, _) =>
        {
            try
            {
                var scene = OsuScene.Parse(editor.Text);
                foreach (var name in scene.Sprites.SelectMany(s => Enumerable.Range(0, Math.Max(1, s.Frames)).Select(s.Texture)).Distinct())
                    if (!pending.ContainsKey(name) && !File.Exists(OsuImport.Asset(OsuImport.Asset(OsuImport.SetRoot(_workspace.RootPath,_workspace.Project), "storyboard"), name))) throw new FileNotFoundException("缺少图片：" + name);
                warnings = string.Join("、", scene.Unsupported);
                dialog.DialogResult = true;
            }
            catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "脚本无法应用"); }
        };
        if (dialog.ShowDialog() != true) return;
        await RunUiOperationAsync(() =>
        {
            if (pending.Count > 0)
            {
                var directory = Directory.CreateDirectory(OsuImport.Asset(OsuImport.SetRoot(_workspace.RootPath,_workspace.Project), "storyboard"));
                foreach (var (name, source) in pending)
                    File.Copy(source, OsuImport.Asset(directory.FullName, name));
            }
            _workspace = _workspace with { Project = _workspace.Project with { StoryboardScript = editor.Text, ModifiedAtUtc = DateTimeOffset.UtcNow } };
            RefreshLyricPreview(_playback.Position);
            StatusText.Text = warnings.Length == 0 ? "Storyboard 已应用。" : "已应用，部分指令略过或简化：" + warnings;
            return Task.CompletedTask;
        });
    }
}
