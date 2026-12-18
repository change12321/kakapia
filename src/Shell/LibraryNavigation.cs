using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Text.Json;

namespace Kakapia;

internal partial class Dashboard
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Windows.Media.ImageBrush,string> VideoLabels = new();
    private static async System.Threading.Tasks.Task<System.Windows.Media.ImageBrush?> VideoCover(FileInfo file)
    {
        try
        {
            var input=await Windows.Storage.StorageFile.GetFileFromPathAsync(file.FullName);
            using var thumb=await input.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.VideosView, 320);
            if (thumb == null || thumb.Type != Windows.Storage.FileProperties.ThumbnailType.Image) return null;
            using var stream=thumb.AsStreamForRead();
            var frame=System.Windows.Media.Imaging.BitmapFrame.Create(stream,System.Windows.Media.Imaging.BitmapCreateOptions.None,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            frame.Freeze();
            var brush=new System.Windows.Media.ImageBrush(frame) { Stretch=System.Windows.Media.Stretch.UniformToFill };
            brush.Freeze();
            var properties=await input.Properties.GetVideoPropertiesAsync();
            var time=properties.Duration;
            VideoLabels.Add(brush,$"▶ {(int)time.TotalMinutes}:{time.Seconds:00}");
            return brush;
        }
        catch (Exception) { return null; }
    }

    private FileInfo[] currentFiles = [];
    private readonly HashSet<string> selectedPaths = new(StringComparer.OrdinalIgnoreCase);
    private string? selectionScope, anchorPath;
    private bool favoritesMode, deletingFiles;
    private static string FavoritesFile => Path.Combine(UserData.Root, "favorites.json");
    private readonly HashSet<string> favorites = ReadFavorites();
    private static HashSet<string> ReadFavorites()
    {
        try { if(File.Exists(FavoritesFile)) return new(JsonSerializer.Deserialize<string[]>(File.ReadAllText(FavoritesFile)) ?? [],StringComparer.OrdinalIgnoreCase); }
        catch (Exception ex) { DiagnosticsLog.Record("favorites",ex); }
        return new(StringComparer.OrdinalIgnoreCase);
    }
    private void FilterStars(object sender, RoutedEventArgs e)
    {
        favoritesMode = !favoritesMode;
        libraryPage = 0;
        LoadLibrary();
    }
    private void AddFavorite(Button b, FileInfo f)
    {
        var item = new MenuItem { Header = favorites.Contains(f.FullName) ? "取消收藏" : "收藏",
            Style = (Style)FindResource("CaptureMenuItem") };
        item.Click += (_,_)=>Safely(() =>
        {
            var next = new HashSet<string>(favorites,StringComparer.OrdinalIgnoreCase);
            if (!next.Add(f.FullName)) next.Remove(f.FullName);
            Directory.CreateDirectory(UserData.Root);
            File.WriteAllText(FavoritesFile+".tmp", JsonSerializer.Serialize(next));
            File.Move(FavoritesFile+".tmp",FavoritesFile,true);
            favorites.Clear(); favorites.UnionWith(next);
            libraryViewKey=null; LoadLibrary();
        });
        b.ContextMenu.Items.Insert(0,item);
        if (favorites.Contains(f.FullName) && b.Content is Grid g)
            g.Children.Add(new TextBlock { Text="★", Foreground=System.Windows.Media.Brushes.Gold,
                Background=System.Windows.Media.Brushes.Black, Padding=new Thickness(4,1,4,1),
                HorizontalAlignment=HorizontalAlignment.Right, VerticalAlignment=VerticalAlignment.Top, IsHitTestVisible=false });
    }
    private void FitCard(Button b)
    {
        var grid = (Grid)b.Content;
        var frame = (Border)grid.Children[0];
        double width = ThumbScale.Value, height = Math.Round(width*.56);
        b.Width = width+18; b.Height = height+57;
        grid.RowDefinitions[0].Height = new GridLength(height);
        frame.Width=width; frame.Height=height;
    }
    private void ResizeThumbs(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LibraryGrid != null) foreach(var b in Cards()) FitCard(b);
    }
    private void ZoomThumbs(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        ThumbScale.Value += Math.Sign(e.Delta)*12;
        e.Handled=true;
    }
    private void UnselectFiles(object sender, RoutedEventArgs e) => ClearPicked();
    private void SelectCard(Button b, bool select)
    {
        string path = ((FileInfo)b.Tag).FullName;
        int start = Array.FindIndex(currentFiles,f=>f.FullName==anchorPath);
        int end = Array.FindIndex(currentFiles,f=>f.FullName==path);
        if (start>=0 && end>=0 && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            for(int i=Math.Min(start,end);i<=Math.Max(start,end);i++) selectedPaths.Add(currentFiles[i].FullName);
            foreach(var card in Cards()) Mark(card,selectedPaths.Contains(((FileInfo)card.Tag).FullName));
        }
        else { anchorPath=path; Mark(b,select); }
    }
}
