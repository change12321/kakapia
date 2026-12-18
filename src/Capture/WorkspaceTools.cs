using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Kakapia;
internal sealed partial class CaptureWindow
{
    private bool measuring, zoomPointer;
    private Point? measureStart,measureEnd;
    private double unitsPerPixel=1;
    private string measureUnit="px";
    private void ToggleMeasure()
    {
        measuring=!measuring;measureStart=measureEnd=null;
        Toast(measuring?"依次点击两个端点 · M 退出测量":"已结束测量",false);
    }
    private void MeasureClick(Point p)
    {
        if(measureStart==null || measureEnd!=null){measureStart=p;measureEnd=null;}
        else measureEnd=p;
        surface.InvalidateVisual();
    }
    private void SetMeasureScale()
    {
        string value=Microsoft.VisualBasic.Interaction.InputBox("每个原图像素代表多少实际长度？例如 0.5 mm。未校准时结果仅代表像素。","设置比例尺",$"{unitsPerPixel} {measureUnit}");
        if(value.Length==0)return;
        var parts=value.Trim().Split(' ',2,StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length!=2 || !double.TryParse(parts[0],out var n)||!double.IsFinite(n)||n<=0||parts[1].Length>12)
        {Toast("请输入正数和单位，例如 0.5 mm",false);return;}
        unitsPerPixel=n;measureUnit=parts[1];if(!measuring)ToggleMeasure();surface.InvalidateVisual();
    }
    private void DrawAssists(DrawingContext dc)
    {
        if(translatedOverlay!=null && editable is {} model && selection.Contains(pointer) && !dragging && active==null)
        {
            double sx0=selection.Width/model.Image.PixelWidth,sy0=selection.Height/model.Image.PixelHeight;
            var original=new Point((pointer.X-selection.Left)/sx0,(pointer.Y-selection.Top)/sy0);
            for(int i=0;i<model.Rows.Length && i<model.Sources.Length;i++)
            {
                if(!model.Rows[i].Any(b=>new Rect(b.X,b.Y,b.Width,b.Height).Contains(original)))continue;
                var tip=Text(model.Sources[i],new Typeface("Microsoft YaHei"),13,Brushes.White);
                tip.MaxTextWidth=Math.Max(1,Math.Min(420,ActualWidth-20));tip.MaxTextHeight=100;
                var box0=new Rect(Math.Clamp(pointer.X,0,Math.Max(0,ActualWidth-tip.Width-20)),pointer.Y>tip.Height+28?pointer.Y-tip.Height-22:pointer.Y+22,tip.Width+14,tip.Height+10);
                dc.DrawRoundedRectangle(Brushes.Black,null,box0,6,6);
                dc.DrawText(tip,new Point(box0.X+7,box0.Y+5));break;
            }
        }
        if(!measuring&&!zoomPointer)return;
        var image=frame.Image;var rect=ImageBounds;
        if(rect.IsEmpty||rect.Width<=0||rect.Height<=0)return;
        double sx=image.PixelWidth/rect.Width,sy=image.PixelHeight/rect.Height;
        var pen=new Pen(Brushes.DeepSkyBlue,2);
        if(zoomPointer && applyPin==null)
        {
            int x=Math.Clamp((int)(pointer.X*sx),0,image.PixelWidth-1),y=Math.Clamp((int)(pointer.Y*sy),0,image.PixelHeight-1);
            var dest=new Rect(pointer.X+(pointer.X+160<ActualWidth?20:-150),pointer.Y+(pointer.Y+160<ActualHeight?20:-150),130,130);
            dc.PushClip(new RectangleGeometry(dest));
            dc.DrawImage(image,new Rect(dest.X+65-(x+.5)*6,dest.Y+65-(y+.5)*6,image.PixelWidth*6,image.PixelHeight*6));
            dc.Pop();
            dc.DrawRectangle(null,pen,dest);dc.DrawRectangle(null,pen,new Rect(dest.X+62,dest.Y+62,6,6));
        }
        if(!measuring||measureStart is not Point start)return;
        Point end=measureEnd??pointer;
        var diff=end-start;double dx=diff.X*sx,dy=-diff.Y*sy;
        dc.DrawLine(pen,start,end);
        var label=Text($"{Math.Sqrt(dx*dx+dy*dy)*unitsPerPixel:0.##} {measureUnit}   {Math.Atan2(dy,dx)*180/Math.PI:0.##}°",new Typeface("Microsoft YaHei"),14,Brushes.White);
        var box=new Rect(Math.Clamp(end.X,0,Math.Max(0,ActualWidth-label.Width-18)),Math.Max(0,end.Y-36),label.Width+16,30);
        dc.DrawRoundedRectangle(Brushes.Black,null,box,6,6);dc.DrawText(label,new Point(box.X+8,box.Y+4));
    }
    private void ArrangeMarks(string op)
    {
        bool horizontal=op=="水平等距"||op=="左对齐", space=op.EndsWith("等距");
        var items=marks.Where(m=>m.Points.Count>0).Select(m=>(mark:m,box:MarkBounds(m)))
            .OrderBy(i=>horizontal?i.box.Left:i.box.Top).ToArray();
        if(items.Length<(space?3:2)){Toast("对齐需两项，等距需三项标注",false);return;}
        double pos=horizontal?items[0].box.Left:items[0].box.Top;
        double gap=((horizontal?items[^1].box.Right:items[^1].box.Bottom)-pos-items.Sum(i=>horizontal?i.box.Width:i.box.Height))/(items.Length-1);
        Remember();
        foreach(var (mark,box) in items){
            var delta=horizontal?new Vector(pos-box.Left,0):new Vector(0,pos-box.Top);
            for(int i=0;i<mark.Points.Count;i++)mark.Points[i]+=delta;
            if(space)pos+=gap+(horizontal?box.Width:box.Height);
        }
        Refresh();
    }

    private (BitmapSource Image,TextBoxResult[][] Rows,string[] Sources,string[] Parts)? editable;
    private void EditOverlay()
    {
        if(editable is not {} model || cachedTranslation==null || selection!=overlayArea)
        {Toast("请先使用覆盖翻译",false);return;}
        var card=CreateCard("编辑覆盖译文","逐项修改，应用后仍可切换原文");
        var rows=new StackPanel();
        var edits=new List<TextBox>();
        for(int i=0;i<model.Parts.Length;i++){
            rows.Children.Add(new TextBlock{Text=model.Sources[i],Foreground=FloatMuted,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,3)});
            var edit=new TextBox{Text=model.Parts[i],Foreground=FloatInk,Style=Theme("FloatInput"),TextWrapping=TextWrapping.Wrap,MinHeight=32};
            edits.Add(edit);rows.Children.Add(edit);
        }
        card.Body.Children.Add(new ScrollViewer{Width=480,Height=340,Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        card.Actions.Children.Add(ResultAction("应用修改",()=>Run(()=>{
            var values=edits.Select(e=>e.Text).ToArray();
            if(values.Any(string.IsNullOrWhiteSpace)){card.Status.Text="译文不能为空";return;}
            var image=ComposeTranslation(model.Image,model.Rows,values);
            editable=(model.Image,model.Rows,model.Sources,values);
            ApplyTranslatedOverlay(image,"已更新译文");card.Window.Close();
        }),true));
        card.Window.Owner=this;card.Window.WindowStartupLocation=WindowStartupLocation.CenterOwner;card.Window.ShowDialog();
    }


}
