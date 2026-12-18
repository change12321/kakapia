using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Kakapia;

internal partial class Dashboard
{
    private (Window Window,StackPanel Items) Utility(string title)
    {
        var list = new StackPanel { Margin = new Thickness(18) };
        var w = new Window { Owner=this, Title="kakapia · "+title, Width=530, Height=530, MinWidth=410, MinHeight=280,
            WindowStartupLocation=WindowStartupLocation.CenterOwner, Background=Theme.Named("SurfacePanel"),Foreground=Ink,
            Content=new ScrollViewer { Content=list, VerticalScrollBarVisibility=ScrollBarVisibility.Auto } };
        w.PreviewKeyDown += (_,e)=>{if(e.Key==System.Windows.Input.Key.Escape)w.Close();};
        return (w,list);
    }

    private Button ToolButton(Panel list,string name,Action action)
    {
        var b = new Button { Content=name, Style=(Style)FindResource("Ghost"), Height=34, Margin=new Thickness(2,3,2,3), Padding=new Thickness(10,0,10,0) };
        b.Click+=(_,_)=>Safely(action);
        list.Children.Add(b);
        return b;
    }

    private void ProcessPicked(object sender,RoutedEventArgs e)
    {
        var files=PickFiles();
        if(files.Length==0 || files.Any(f=>f.Extension.ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp")))
        {PickCount.Text="请选择静态图片";return;}
        var (w,list)=Utility("拼接与压缩");
        var mode=new ComboBox{ItemsSource=new[]{"纵向拼接","横向拼接","网格拼接","逐张导出"},SelectedIndex=files.Length==1?3:0};
        var format=new ComboBox{ItemsSource=new[]{"PNG","JPEG","BMP"},SelectedIndex=0};
        var scale=new Slider{Minimum=10,Maximum=100,Value=100,TickFrequency=5,IsSnapToTickEnabled=true};
        var quality=new Slider{Minimum=20,Maximum=100,Value=85,TickFrequency=5,IsSnapToTickEnabled=true};
        var info=new TextBlock{Margin=new Thickness(0,12,0,10),TextWrapping=TextWrapping.Wrap};
        void Update()=>info.Text=$"{files.Length} 张 · 按素材库顺序 · 缩放 {scale.Value:0}% · JPEG 质量 {quality.Value:0}%";
        Update();scale.ValueChanged+=(_,_)=>Update();quality.ValueChanged+=(_,_)=>Update();
        list.Children.Add(info);
        foreach(var (label,item) in new (string,Control)[]{("排列",mode),("格式",format),("缩放比例",scale),("JPEG 质量",quality)})
        {list.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,12,0,6)});list.Children.Add(item);}
        var run=ToolButton(list,"导出到新文件夹",()=>{});
        run.Click+=async (_,_)=>{
            var picker=new OpenFolderDialog();
            if(picker.ShowDialog(w)!=true)return;
            string folder=Path.Combine(picker.FolderName,"kakapia-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            int layout=mode.SelectedIndex,kind=format.SelectedIndex,q=(int)quality.Value;
            double factor=scale.Value/100;
            run.IsEnabled=false;info.Text="正在处理…";
            try{
                await System.Threading.Tasks.Task.Run(()=>ExportImages(files,folder,layout,kind,q,factor));
                info.Text="已保存到 "+folder;
            }catch(Exception ex){info.Text=ex.Message;}
            finally{run.IsEnabled=true;}
        };
        w.Show();
    }

    internal static void ExportImages(FileInfo[] files,string folder,int layout,int kind,int quality,double factor)
    {
        Directory.CreateDirectory(folder);
        void Save(BitmapSource source,string name)
        {
            BitmapEncoder encoder=kind switch{1=>new JpegBitmapEncoder{QualityLevel=quality},2=>new BmpBitmapEncoder(),_=>new PngBitmapEncoder()};
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var output=new FileStream(Path.Combine(folder,name+new[]{".png",".jpg",".bmp"}[kind]),FileMode.CreateNew);
            encoder.Save(output);
        }
        BitmapSource Decode(FileInfo file,int target)
        {
            using var input=file.OpenRead();
            var img=new BitmapImage();
            img.BeginInit();
            img.CacheOption=BitmapCacheOption.OnLoad;
            img.StreamSource=input;
            img.DecodePixelWidth=target;
            img.EndInit();
            img.Freeze();
            return img;
        }
        var dimensions=new System.Collections.Generic.List<(FileInfo file,int width,int height)>();
        var names=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long pixels=0;
        foreach(var file in files)
        {
            using var stream=file.OpenRead();
            var meta=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
            int w=Math.Max(1,(int)Math.Round(meta.PixelWidth*factor));
            int h=Math.Max(1,(int)Math.Ceiling((double)meta.PixelHeight*w/meta.PixelWidth));
            if ((long)w*h>40000000 || (layout!=3 && (pixels+=(long)w*h)>40000000))
                throw new InvalidOperationException("图片过大，请减小缩放比例");
            if(layout==3)
            {
                string stem=Path.GetFileNameWithoutExtension(file.Name);
                string name=stem;
                for(int i=2;!names.Add(name);i++) name=$"{stem} ({i})";
                Save(Decode(file,w),name);
            }
            else dimensions.Add((file,w,h));
        }
        if(layout==3)return;
        int cols=layout==0?1:layout==1?files.Length:(int)Math.Ceiling(Math.Sqrt(files.Length));
        int cw=dimensions.Max(d=>d.width),ch=dimensions.Max(d=>d.height);
        int width=layout==1?dimensions.Sum(d=>d.width):cw*cols;
        int height=layout==0?dimensions.Sum(d=>d.height):ch*((files.Length+cols-1)/cols);
        if((long)width*height>40000000 || Math.Max(width,height)>32760)throw new InvalidOperationException("拼接尺寸过大，请减小比例");
        var result=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen()) dc.DrawRectangle(Brushes.White,null,new Rect(0,0,width,height));
        result.Render(visual);
        int x=0,y=0,index=0;
        foreach(var (file,w,h) in dimensions)
        {
            var img=Decode(file,w);
            if(layout==2){x=index%cols*cw;y=index/cols*ch;}
            using(var dc=visual.RenderOpen()) dc.DrawImage(img,new Rect(x,y,w,h));
            result.Render(visual);
            if(layout==0)y+=h;else if(layout==1)x+=w;
            index++;
        }
        Save(result,"拼接");
    }
}