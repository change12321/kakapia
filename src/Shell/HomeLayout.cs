using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Threading.Tasks;

namespace Kakapia;

internal partial class Dashboard
{
    private sealed record Appearance(int[] Order,int[] Hidden,bool Recent,double Width,double Height,double Left,double Top,double Thumbnail,string Tab);
    private static string LayoutPath => Path.Combine(UserData.Root,"dashboard-layout.json");
    private static bool Testing => Environment.GetCommandLineArgs().Contains("--verify");
    private readonly string[] tileNames = ["长截图","录屏","文字识别","打开翻译","划词翻译","替换翻译"];
    private int tipIndex = DateTime.Today.DayOfYear;
    private static readonly string[] QuickTips = [
        "直接拖动首页卡片调整顺序，点击「自定义首页」隐藏不常用的功能。",
        "素材库里按空格预览，左右键切换图片。按住 Alt 可把图片拖到其他应用。",
        "在素材库按住 Ctrl 滚动鼠标滚轮，即可调整缩略图大小。",
        "截图时按 M 测量距离和角度，按 Z 切换放大镜。",
        "在设置页搜索「术语」或「录屏」，按回车进入对应分类。",
        "用表格识别导出 TSV，直接粘贴到电子表格。"
    ];
    private void RotateTip(object sender,RoutedEventArgs e) => HomeTip.Text = QuickTips[++tipIndex%QuickTips.Length];
    private Button[] tiles=[];
    private int[] orderTiles=[0,1,2,3,4,5];
    private int[] hiddenTiles=[];
    private bool showRecent;
    private string lastSectionId="Regular";
    private int recentVersion;
    private void InitLayout()
    {
        HomeTip.Text=QuickTips[tipIndex%QuickTips.Length];
        tiles=TranslationActionHost.Children.OfType<Button>().ToArray();
        if(!Testing && File.Exists(LayoutPath))
        {
            try
            {
                var p=JsonSerializer.Deserialize<Appearance>(File.ReadAllText(LayoutPath));
                if(p!=null && p.Order!=null && p.Hidden!=null && p.Order.Order().SequenceEqual(Enumerable.Range(0,tiles.Length)))
                {
                    orderTiles=p.Order; hiddenTiles=p.Hidden; showRecent=p.Recent;
                    ThumbScale.Value=Math.Clamp(p.Thumbnail,120,252);
                    if (p.Tab!=null && OptionIndex.ContainsKey(p.Tab)) lastSectionId=p.Tab;
                    var area=SystemParameters.VirtualScreenWidth;
                    if (p.Width>=MinWidth && p.Height>=MinHeight && p.Width<=area && p.Height<=SystemParameters.VirtualScreenHeight)
                    {
                        Width=p.Width; Height=p.Height;
                        if (System.Windows.Forms.Screen.AllScreens.Any(screen =>
                            screen.WorkingArea.Contains((int)(p.Left+80),(int)(p.Top+24))))
                        {
                            WindowStartupLocation=WindowStartupLocation.Manual;
                            Left=p.Left;Top=p.Top;
                        }
                    }
                }
            }
            catch(Exception ex){ DiagnosticsLog.Record("home-layout",ex); }
        }
        foreach(var tile in tiles)
        {
            Point? origin=null;
            tile.AllowDrop=true;
            tile.PreviewMouseLeftButtonDown+=(_,e)=>origin=e.GetPosition(this);
            tile.PreviewMouseLeftButtonUp+=(_,_)=>origin=null;
            tile.PreviewMouseMove+=(_,e)=>{
                if(origin is not Point p || e.LeftButton!=MouseButtonState.Pressed || (p-e.GetPosition(this)).Length<10)return;
                origin=null;
                tile.ReleaseMouseCapture();
                DragDrop.DoDragDrop(tile,new DataObject("Kakapia.Tile",Array.IndexOf(tiles,tile)),DragDropEffects.Move);
            };
            tile.Drop+=(_,e)=>{
                if(e.Data.GetData("Kakapia.Tile") is not int id || !orderTiles.Contains(id))return;
                var list=orderTiles.ToList();
                int index=list.IndexOf(Array.IndexOf(tiles,tile));
                list.Remove(id); list.Insert(index,id);
                orderTiles=list.ToArray(); ArrangeHome(); SaveLayout();
            };
        }
        ArrangeHome();
        IsVisibleChanged+=(_,_)=> { if(!IsVisible && IsLoaded) SaveLayout(); };
        Closing+=(_,_)=>SaveLayout();
    }
    private void SaveLayout()
    {
        if(Testing || !IsLoaded || tiles.Length==0)return;
        try
        {
            var r=RestoreBounds;
            if(r.IsEmpty)return;
            var layout=new Appearance(orderTiles,hiddenTiles,showRecent,r.Width,r.Height,r.Left,r.Top,ThumbScale.Value,lastSectionId);
            Directory.CreateDirectory(UserData.Root);
            File.WriteAllText(LayoutPath+".tmp",JsonSerializer.Serialize(layout));
            File.Move(LayoutPath+".tmp",LayoutPath,true);
        }
        catch(Exception ex){DiagnosticsLog.Record("save-layout",ex);}
    }
    private void ArrangeHome()
    {
        TranslationActionHost.Children.Clear();
        foreach(int id in orderTiles)
            if(!hiddenTiles.Contains(id)) TranslationActionHost.Children.Add(tiles[id]);
    }
    private void EditTiles(object sender,RoutedEventArgs e)
    {
        var menu=new ContextMenu { Style=(Style)FindResource("CaptureMenu"), PlacementTarget=(Button)sender };
        foreach(int id in orderTiles)
        {
            bool shown=!hiddenTiles.Contains(id);
            menu.Items.Add(HomeItem((shown?"✓  ":"　 ")+tileNames[id],()=>{
                hiddenTiles=shown?hiddenTiles.Append(id).ToArray():hiddenTiles.Where(i=>i!=id).ToArray();
                ArrangeHome();SaveLayout();
            }));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(HomeItem((showRecent?"✓  ":"　 ")+"显示最近保存",()=>{showRecent=!showRecent;ReloadRecent();SaveLayout();}));
        menu.Items.Add(HomeItem("恢复默认布局",()=>{orderTiles=Enumerable.Range(0,tiles.Length).ToArray();hiddenTiles=[];showRecent=false;ArrangeHome();ReloadRecent();SaveLayout();}));
        menu.IsOpen=true;
        MenuItem HomeItem(string title,Action action){
            var item=new MenuItem{Header=title,Style=(Style)FindResource("CaptureMenuItem")};
            item.Click+=(_,_)=>action();return item;
        }
    }
    private async void ReloadRecent()
    {
        int token=++recentVersion;
        Recents.Children.Clear();
        RecentLabel.Visibility=Visibility.Collapsed;
        if(!showRecent || page!=Page.Home)return;
        string path=app.Settings.SaveDirectory;
        try
        {
            var items=await Task.Run(()=>Files(path).Where(f=>f.Extension.ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif")
                .OrderByDescending(f=>f.LastWriteTimeUtc).Take(4).Select(f=>(file:f,brush:Preview(f))).ToArray());
            if(token!=recentVersion || !IsLoaded || page!=Page.Home)return;
            if(items.Length>0)RecentLabel.Visibility=Visibility.Visible;
            foreach(var item in items)
            {
                var b=new Button{Content=Thumbnail(item.file,item.brush,136,75,7),Style=(Style)FindResource("Ghost"),ToolTip=item.file.Name};
                b.Click+=(_,_)=>PreviewLibrary(item.file);
                Recents.Children.Add(b);
            }
        }
        catch(Exception ex){DiagnosticsLog.Record("recent-images",ex);}
    }
}
