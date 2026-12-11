using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private sealed record Project(int Version, byte[] Png, ProjectMark[] Marks);
    private sealed record ProjectMark(string Kind, double[] Points, string Color, double Thickness, double Radius,
        bool Filled, string Text, string Font, double FontSize, bool Bold, bool Italic, double[] Dash, double DashOffset,
        string Arrow, bool BrushMask);

    private void SaveMarkProject()
    {
        var dialog = ExportDialog("kakapia 可编辑项目|*.kakapia", "截图标注.kakapia");
        dialog.Title = "保存可编辑项目（包含原图，请勿作为脱敏成品分享）";
        if (dialog.ShowDialog(this) != true) return;
        var image = ProjectBase();
        using var memory = new MemoryStream();
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        png.Save(memory);
        var project = new Project(1, memory.ToArray(), marks.Select(ToProjectMark).ToArray());
        string temporary = dialog.FileName + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = File.Create(temporary)) JsonSerializer.Serialize(stream, project);
            File.Move(temporary, dialog.FileName, overwrite: true);
        }
        finally { File.Delete(temporary); }
        Toast("已保存可编辑项目", closeCapture: false);
    }

    private BitmapSource ProjectBase()
    {
        double sx = frame.Image.PixelWidth / ImageBounds.Width, sy = frame.Image.PixelHeight / ImageBounds.Height;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-selection.Left, -selection.Top));
            dc.DrawImage(frame.Image, ImageBounds);
            if (translatedOverlay != null) dc.DrawImage(translatedOverlay, selection);
            dc.Pop();
        }
        var result = new RenderTargetBitmap(Math.Max(1, (int)Math.Round(selection.Width * sx)),
            Math.Max(1, (int)Math.Round(selection.Height * sy)), 96 * sx, 96 * sy, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }

    private ProjectMark ToProjectMark(Mark mark) => new(mark.Tool.ToString(),
        mark.Points.SelectMany(point => new[] { (point.X - selection.Left) / selection.Width,
            (point.Y - selection.Top) / selection.Height }).ToArray(), mark.Color.ToString(),
        mark.Thickness / selection.Width, mark.Radius / selection.Width, mark.Filled, mark.Text,
        mark.Typeface.FontFamily.Source, mark.FontSize / selection.Width,
        mark.Typeface.Weight == FontWeights.Bold, mark.Typeface.Style == FontStyles.Italic,
        mark.Dash.Dashes.ToArray(), mark.Dash.Offset, mark.ArrowStyle.ToString(), mark.BrushMask);

    private void LoadProjectMarks(Project project)
    {
        foreach (var mark in project.Marks)
        {
            if (!Enum.TryParse<Tool>(mark.Kind, out var tool) || !Enum.IsDefined(tool)
                || mark.Points.Length < 2 || mark.Points.Length % 2 != 0
                || mark.Points.Any(value => !double.IsFinite(value)))
                continue;
            var points = mark.Points.Chunk(2).Select(point =>
                new Point(selection.Left + point[0] * selection.Width, selection.Top + point[1] * selection.Height)).ToList();
            var color = (Color)ColorConverter.ConvertFromString(mark.Color);
            Enum.TryParse<ArrowStyle>(mark.Arrow, out var arrow);
            marks.Add(new Mark(tool, points, color, mark.Thickness * selection.Width,
                new DashStyle(mark.Dash, mark.DashOffset), mark.Filled, mark.Radius * selection.Width,
                mark.Text, new Typeface(new FontFamily(mark.Font),
                    mark.Italic ? FontStyles.Italic : FontStyles.Normal,
                    mark.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
                mark.FontSize * selection.Width, arrow, mark.BrushMask));
        }
        Refresh();
    }

    private static void OpenMarkProject(Window owner, string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 150_000_000) throw new InvalidOperationException("可编辑项目过大。");
        var project = JsonSerializer.Deserialize<Project>(file);
        if (project == null || project.Version != 1 || project.Marks == null || project.Png == null)
            throw new InvalidOperationException("无法读取这个可编辑项目。");
        using var imageStream = new MemoryStream(project.Png, writable: false);
        var image = BitmapFrame.Create(imageStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        image.Freeze();
        EditImageCopy(owner, image, Path.GetFileNameWithoutExtension(path) + ".png", changed: true,
            loadMarks: editor => editor.LoadProjectMarks(project));
    }
}
