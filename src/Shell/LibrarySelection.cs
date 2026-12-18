using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.VisualBasic.FileIO;

namespace Kakapia;

internal partial class Dashboard
{
    private Point? pickOrigin;
    private Button[] pickBase = [];
    private Button[] Cards() => LibraryGrid.Children.OfType<Button>().ToArray();
    private static bool IsPicked(Button b) => Selector.GetIsSelected(b);
    private Button[] Picked() => Cards().Where(IsPicked).ToArray();
    private void CountPicked()
    {
        int n=selectedPaths.Count;
        PickCount.Text = n>0 ? $"已选 {n} 项" : "拖动框选";
        BatchActions.Visibility = n>0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Mark(Button b, bool selected)
    {
        if(b.Tag is FileInfo file)
        {
            if(selected) selectedPaths.Add(file.FullName); else selectedPaths.Remove(file.FullName);
        }
        Selector.SetIsSelected(b, selected);
        b.SetResourceReference(BackgroundProperty, selected ? "SegActive" : "SurfacePanel");
        if (b.Content is Grid grid && grid.Children.OfType<CheckBox>().FirstOrDefault() is { } check)
            check.IsChecked = selected;
    }
    private void PickStart(object sender, MouseButtonEventArgs e)
    {
        pickOrigin = e.GetPosition(LibraryGrid);
        pickBase = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? Picked() : [];
    }
    private void PickMove(object sender, MouseEventArgs e)
    {
        if (pickOrigin is not Point p || e.LeftButton != MouseButtonState.Pressed) return;
        var host = (Grid)sender;
        var box = new Rect(p,e.GetPosition(LibraryGrid));
        if (Keyboard.Modifiers == ModifierKeys.Alt && box.Width+box.Height >= 6)
        {
            pickOrigin=null;
            var source=Cards().FirstOrDefault(b=>new Rect(b.TranslatePoint(new Point(),LibraryGrid),b.RenderSize).Contains(p));
            if (source?.Tag is FileInfo file)
            {
                string[] paths = IsPicked(source) ? PickFiles().Select(f=>f.FullName).ToArray() : [file.FullName];
                Safely(()=>DragDrop.DoDragDrop(source,new DataObject(DataFormats.FileDrop,paths),DragDropEffects.Copy));
            }
            return;
        }
        if (!host.IsMouseCaptured && (box.Width + box.Height < 6 || !host.CaptureMouse())) return;
        Canvas.SetLeft(PickBox, box.Left);
        Canvas.SetTop(PickBox, box.Top);
        PickBox.Width = box.Width;
        PickBox.Height = box.Height;
        PickBox.Visibility = Visibility.Visible;
        foreach (var b in Cards())
            Mark(b, pickBase.Contains(b) || box.IntersectsWith(new Rect(b.TranslatePoint(new Point(),LibraryGrid),b.RenderSize)));
        CountPicked();
    }
    private void PickEnd(object sender, MouseButtonEventArgs e)
    {
        var host = (Grid)sender;
        if (host.IsMouseCaptured) { e.Handled = true; host.ReleaseMouseCapture(); }
        else if (e.OriginalSource == host) ClearPicked();
        pickOrigin = null;
        pickBase = [];
    }
    private void PickLost(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource != sender) return;
        PickBox.Visibility = Visibility.Collapsed;
        pickOrigin = null;
        pickBase = [];
    }
    private void ClearPicked()
    {
        selectedPaths.Clear(); anchorPath=null;
        foreach (var b in Picked()) Mark(b,false);
        CountPicked();
    }
    private void SelectPage(object sender, RoutedEventArgs e)
    {
        bool select = Cards().Any(b => !IsPicked(b));
        foreach (var b in Cards()) Mark(b,select);
        CountPicked();
    }
    private FileInfo[] PickFiles() => currentFiles.Length==0 ? Picked().Select(b => (FileInfo)b.Tag).ToArray()
        : currentFiles.Where(f=>selectedPaths.Contains(f.FullName)).ToArray();
    private void CopyPicked(object sender, RoutedEventArgs e) => Safely(() =>
    {
        var files = new System.Collections.Specialized.StringCollection();
        foreach (var f in PickFiles()) files.Add(f.FullName);
        if (files.Count == 0) { PickCount.Text = "请先框选"; return; }
        Clipboard.SetFileDropList(files);
        PickCount.Text = $"已复制 {files.Count} 项";
    });
    private async void DeletePicked(object sender, RoutedEventArgs e)
    {
        if(deletingFiles) return;
        var files = PickFiles();
        if (files.Length == 0) { PickCount.Text = "请先框选"; return; }
        if (MessageBox.Show(this,$"将选中的 {files.Length} 项移到回收站？（含其他页 {files.Length-Picked().Length} 项）","删除素材",
            MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            deletingFiles=true;
            BatchActions.IsEnabled=false;
            await System.Threading.Tasks.Task.Run(() => {
            foreach (var f in files)
            {
                f.Refresh();
                if (f.Exists) FileSystem.DeleteFile(f.FullName, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
            }
            });
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"删除已停止"); }
        finally { deletingFiles=false; BatchActions.IsEnabled=true; ClearPicked(); LoadLibrary(); }
    }
    private void PreviewLibrary(FileInfo file) => Safely(() =>
    {
        if (file.Extension.ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif")) { Open(file); return; }
        var source = CaptureWindow.ReadImageFile(file.FullName);
        var image = new Image { Source = source, Stretch = System.Windows.Media.Stretch.Uniform, Margin = new Thickness(12) };
        var preview = new Window
        {
            Owner = this, Title = $"{file.Name}   ·   {source.PixelWidth} × {source.PixelHeight}    ·    空格关闭",
            Background = Background, Width = Math.Max(320,ActualWidth*.84), Height = Math.Max(220,ActualHeight*.84),
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = image
        };
        int position=Array.FindIndex(currentFiles,f=>f.FullName==file.FullName);
        var sequence=currentFiles;
        preview.PreviewKeyDown += (_,key) =>
        {
            if(key.Key is Key.Left or Key.Right && position>=0)
            {
                key.Handled=true;
                int step=key.Key==Key.Left ? -1 : 1;
                for(int i=position+step;i>=0 && i<sequence.Length;i+=step)
                {
                    var next=sequence[i];
                    if(next.Extension.ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif")) continue;
                    Safely(()=>{
                        var bitmap=CaptureWindow.ReadImageFile(next.FullName);
                        image.Source=bitmap;
                        position=i;
                        preview.Title=$"{next.Name} · {bitmap.PixelWidth} × {bitmap.PixelHeight} · {Size(FileSize(next))} · ← → 切换 · 空格关闭";
                    });
                    break;
                }
            }
            if (key.Key is Key.Space or Key.Escape) { key.Handled = true; preview.Close(); }
        };
        preview.Closed += (_,_) => image.Source = null;
        preview.Show();
    });

    private async void ExportPicked(object sender, RoutedEventArgs e)
    {
        var files = PickFiles();
        if (files.Length == 0) { PickCount.Text = "请先框选"; return; }
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = "导出选中素材 · 同名文件跳过" };
        if (picker.ShowDialog(this) != true) return;
        string folder = picker.FolderName;
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            int copied = await System.Threading.Tasks.Task.Run(() =>
            {
                int done = 0;
                foreach (var file in files)
                {
                    try { File.Copy(file.FullName,Path.Combine(folder,file.Name),false); done++; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                return done;
            });
            PickCount.Text = $"导出 {copied}/{files.Length}";
            if (copied < files.Length) MessageBox.Show(this,$"{files.Length-copied} 项同名、不可读或无法写入。已有文件保持不变。","导出素材");
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"导出素材"); }
        finally { button.IsEnabled = true; }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (page != Page.Library || Keyboard.FocusedElement is TextBoxBase || e.Handled) return;
        if (e.Key == Key.Space && Keyboard.FocusedElement is not CheckBox && !e.IsRepeat &&
            (Picked().FirstOrDefault() ?? Cards().FirstOrDefault(b => b.IsMouseOver || b.IsKeyboardFocused))?.Tag is FileInfo file)
            PreviewLibrary(file);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A) SelectPage(this,e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) CopyPicked(this,e);
        else if (e.Key == Key.Delete) DeletePicked(this,e);
        else if (e.Key == Key.Escape && selectedPaths.Count>0) ClearPicked();
        else return;
        e.Handled = true;
    }
}
