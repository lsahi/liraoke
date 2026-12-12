using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace KaraokeFilmMaker.Infrastructure.Storyboard;

public static class OsuSetPicker
{
    public static string? Pick(Window owner)
    {
        var dialog = new Window { Owner = owner, Title = "导入 osu 项目", Width = 520,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            AllowDrop = true };
        var panel = new StackPanel { Margin = new Thickness(16) };
        dialog.Content = panel;
        panel.Children.Add(new TextBlock { Text = "拖入歌曲文件夹或 .osz，也可以粘贴路径。" });
        var path = new TextBox { Margin = new Thickness(0,8,0,8) };
        panel.Children.Add(path);
        var actions = new WrapPanel();
        panel.Children.Add(actions);
        string? selected = null;
        void Accept(string value)
        {
            value = value.Trim().Trim('"');
            if (!(Directory.Exists(value) || File.Exists(value) &&
                (Path.GetExtension(value).Equals(".osz", StringComparison.OrdinalIgnoreCase) ||
                 Path.GetExtension(value).Equals(".osu", StringComparison.OrdinalIgnoreCase))))
            {
                MessageBox.Show(dialog, "请选择存在的歌曲文件夹、.osz 或 .osu 文件。");
                return;
            }
            selected = Path.GetFullPath(value);
            dialog.DialogResult = true;
        }
        Button Add(string label, Action click)
        {
            var button = new Button { Content = label, Margin = new Thickness(0,0,8,0), Padding = new Thickness(8,4,8,4) };
            button.Click += (_, _) => click();
            actions.Children.Add(button);
            return button;
        }
        Add("选择歌曲文件夹…", () => {
            var picker = new OpenFolderDialog { Title = "选择包含 .osu 文件的歌曲文件夹" };
            if (picker.ShowDialog(dialog) == true) Accept(picker.FolderName);
        });
        Add("选择歌曲包或谱面…", () => {
            var picker = new OpenFileDialog { Filter = "osu! 歌曲包或谱面|*.osz;*.osu" };
            if (picker.ShowDialog(dialog) == true) Accept(picker.FileName);
        });
        Add("导入路径", () => Accept(path.Text)).IsDefault = true;
        dialog.PreviewDragOver += (_, e) => {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        dialog.PreviewDrop += (_, e) => {
            e.Handled = true;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files) Accept(files[0]);
        };
        return dialog.ShowDialog() == true ? selected : null;
    }
}
