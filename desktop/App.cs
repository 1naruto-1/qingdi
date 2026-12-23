using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace QingDi;

static class Program {
    [STAThread]
    public static int Main(string[] args) {
        if(args is ["--check-ui"]) {
            var a=new Application();
            var main=new Main(true);
            var n=new Notice(main,new Item(1,true,"test.png",[]),null);
            main.Measure(new Size(558,671)); n.Measure(new Size(381,300));
            n.Close();main.Close();return 0;
        }
        using var guard=new Mutex(true,@"Local\QingDi.PhoneDesktop",out bool first);
        if(!first){MessageBox.Show("轻递已在运行，请双击任务栏托盘图标。","轻递");return 0;}
        var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        return app.Run(new Main(false));
    }
}

partial class Main : Window {
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    readonly Forms.NotifyIcon? tray;
    Link? link;
    Notice? notice;
    Direct? direct;
    bool online, busy, exiting;
    long last;
    int epoch;
    public Main(bool check=false) {
        InitializeComponent();
        if(check)return;
        tray=new Forms.NotifyIcon{Icon=System.Drawing.SystemIcons.Application,Text="轻递 · 双击打开",Visible=true};
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("打开轻递",null,(_,_)=>ShowMain());
        menu.Items.Add("退出",null,(_,_)=>Close());
        tray.ContextMenuStrip=menu;
        tray.DoubleClick+=(_,_)=>ShowMain();
        StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized)Hide();};
        Closed+=(_,_)=>{
            exiting=true;Cancel();direct?.Dispose();notice?.Close();
            tray.Dispose();menu.Dispose();
        };
        try {
            var peer=Local.Load();
            if(peer!=null){Address.Text=peer.Address;State.Text="已配对 · 确认地址后连接手机";}
        } catch {State.Text="配对记录不可用，请忘记配对后重连";}
    }
    void ShowMain(){Show();WindowState=WindowState.Normal;Activate();}
    void Changed(object sender,TextChangedEventArgs e)=>Hint.Visibility=Address.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
    void Hotspot(object sender,RoutedEventArgs e) {
        var addr=NetworkInterface.GetAllNetworkInterfaces()
            .Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211 && !n.Description.Contains("Wi-Fi Direct"))
            .SelectMany(n=>n.GetIPProperties().GatewayAddresses).Select(a=>a.Address).FirstOrDefault(Local.IsPrivate);
        if(addr==null) {Tip.Text="没有找到热点地址，请手动填入手机地址";return;}
        Address.Text=addr.ToString();
        Tip.Text="仅当电脑连着手机热点时使用此地址。请确认后再点「连接手机」。";
    }
    void ToggleDirect(object sender,RoutedEventArgs e) {
        try {
            if(direct?.Active==true) {
                direct.Dispose();Wfd.Content="开启直连";Tip.Text="直连已关闭";Cancel();return;
            }
            var existing=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>
                n.OperationalStatus==OperationalStatus.Up && n.Description.Contains("Wi-Fi Direct") &&
                n.GetIPProperties().UnicastAddresses.Any(a=>Local.IsPrivate(a.Address)));
            if(existing!=null) {
                var ip=existing.GetIPProperties().UnicastAddresses.First(a=>Local.IsPrivate(a.Address)).Address.ToString();
                Wfd.Content="结束直连";
                StartListener(ip);
                return;
            }
            direct=new Direct(this,s=>{Tip.Text=s;Wfd.Content=direct?.Active==true?"结束直连":"开启直连";},
                (local,remote)=>{Address.Text=remote;StartListener(local);});
            direct.Start();
        } catch(Exception ex) {
            direct?.Dispose();Wfd.Content="开启直连";Tip.Text=$"Windows 暂时无法开启直连 · 0x{ex.HResult:X8}";
        }
    }
    void Forget(object sender,RoutedEventArgs e) {
        if(MessageBox.Show(this,"删除本机的配对记录和列表？手机端也需要解除配对。","轻递",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Cancel();
        try {Local.Forget();} catch {State.Text="无法删除配对记录";return;}
        notice?.Close(); List.Children.Clear();Empty.Visibility=Visibility.Visible; last=0;Address.Clear();State.Text="配对已清除";
    }
    void Cancel(){
        epoch++;link?.Dispose();link=null;online=busy=false;
        State.Text="未连接";notice?.Progress("连接已断开",false);
    }
    void Disconnect(object sender,RoutedEventArgs e){Cancel();Wfd.Content="开启直连";}
    void Connect(object sender,RoutedEventArgs e)=>StartLink();
    void StartListener(string local){
        Identity? peer;try{peer=Local.Load();}catch{peer=null;}
        Cancel();
        State.Text="监听已开启 · 等待手机连接电脑…";
        Tip.Text=$"直连已通 · 在手机轻递点「手机主动连电脑」，地址填 {local}（默认已填好）";
        int attempt=epoch;
        void Ui(Action action)=>Dispatcher.InvokeAsync(()=>{if(!exiting&&attempt==epoch)action();});
        link=new Link(IPAddress.Any,peer,
            (s,ok)=>Ui(()=>{State.Text=s;online=ok;}),
            item=>Ui(()=>Add(item)),
            (req,data,msg)=>Ui(()=>Complete(req,data,msg,attempt)),
            s=>Ui(()=>Feedback(s,true)),last,passive:true);
        link.Start();
    }
    void StartLink(){
        if(!IPAddress.TryParse(Address.Text.Trim(),out var ip) || !Local.IsPrivate(ip) || ip.ToString()!=Address.Text.Trim()) {
            Tip.Text="请填写手机上的内网 IPv4 地址，例如 192.168.137.247";return;
        }
        Identity? peer;
        try {peer=Local.Load();}catch {State.Text="无法读取配对，请先忘记配对";return;}
        Cancel();State.Text="正在连接  ·  "+ip;
        int attempt=epoch;
        void Ui(Action action) => Dispatcher.InvokeAsync(()=>{if(!exiting && attempt==epoch)action();});
        link=new Link(ip,peer,
            (s,ok)=>Ui(()=>{State.Text=s;online=ok;}),
            item=>Ui(()=>Add(item)),
            (req,data,msg)=>Ui(()=>Complete(req,data,msg,attempt)),
            s=>Ui(()=>Feedback(s,true)),last);
        link.Start();
    }
    internal static BitmapSource? Picture(byte[] bytes,bool thumb) {
        if(bytes.Length==0)return null;
        using var stream=new MemoryStream(bytes);
        var source=BitmapDecoder.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None).Frames[0];
        if((long)source.PixelHeight*source.PixelWidth>(thumb?2000000:48000000))return null;
        var bmp=new WriteableBitmap(new FormatConvertedBitmap(source,PixelFormats.Bgr32,null,0));
        bmp.Freeze();return bmp;
    }
    void Add(Item item){
        last=item.Id;
        Empty.Visibility=Visibility.Collapsed;
        BitmapSource? thumb=null;
        try{thumb=Picture(item.Thumb,true);}catch{}
        var row=new DockPanel{LastChildFill=true};
        var card=new Border{CornerRadius=new CornerRadius(13),Background=Brushes.White,Padding=new Thickness(11),Margin=new Thickness(0,0,0,7),Child=row};
        var pic=new Border{Width=54,Height=54,Margin=new Thickness(0,0,10,0),CornerRadius=new CornerRadius(7),
            Background=new SolidColorBrush(Color.FromRgb(232,242,240))};
        pic.Child=thumb==null?new TextBlock{Text=item.Image?"图片":"文件",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}
            :new Image{Source=thumb,Stretch=Stretch.Uniform};
        row.Children.Add(pic);
        void ActionButton(string text,bool copy){
            var b=new Button{Content=text,Margin=new Thickness(6,0,0,0),Padding=new Thickness(12,8,12,8),VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(b,Dock.Right);b.Click+=(_,_)=>Fetch(item,copy);row.Children.Add(b);
        }
        ActionButton(item.Image?"下载原图":"下载文件",false);
        if(item.Image)ActionButton("复制",true);
        var label=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        label.Children.Add(new TextBlock{Text=item.Name,ToolTip=item.Name,TextTrimming=TextTrimming.CharacterEllipsis});
        label.Children.Add(new TextBlock{Text=DateTime.Now.ToString("HH:mm:ss"),Foreground=Brushes.SlateGray,FontSize=12,Margin=new Thickness(0,3,0,0)});
        row.Children.Add(label);List.Children.Insert(0,card);
        if(List.Children.Count>24)List.Children.RemoveAt(24);
        if(!busy) ShowNotice(item,thumb);
    }
    void ShowNotice(Item item,BitmapSource? thumb) {
        notice?.Close();
        var n=new Notice(this,item,thumb);
        n.Closed+=(_,_)=>{if(notice==n)notice=null;};
        notice=n;n.Show();
    }
    internal void Fetch(Item item,bool copy){
        if(busy){Info.Text="请等待当前传输完成";return;}
        if(!online||link==null){Feedback("请先连接手机",false);return;}
        if(notice!=null && notice.Item!=item)notice.Close();
        busy=true;Feedback(copy?"正在接收高清图片…":"正在下载原文件…",true);
        link.Fetch(new Request(item,copy,GetClipboardSequenceNumber()));
    }
    void Feedback(string msg,bool running){Info.Text=msg;notice?.Progress(msg,running);}
    async void Complete(Request req,byte[]? data,string msg,int attempt){
        try {
            if(data!=null){
                var bmp=await Task.Run(()=>Picture(data,false));
                if(attempt!=epoch)return;
                if(bmp==null)msg="图片过大，请下载原图";
                else {
                    for(int i=0;i<5;i++) {
                        if(attempt!=epoch)return;
                        if(GetClipboardSequenceNumber()!=req.Clipboard){msg="剪贴板已变化，请重新复制";break;}
                        try {Clipboard.SetImage(bmp);msg="已复制高清图片";break;}
                        catch(COMException) when(i<4){await Task.Delay(90);}
                    }
                }
            }
        } catch {msg="复制失败，可下载原图";}
        if(attempt==epoch){busy=false;Feedback(msg,false);}
    }
    void Folder(object sender,RoutedEventArgs e) {
        try{Directory.CreateDirectory(Link.Downloads);Process.Start(new ProcessStartInfo(Link.Downloads){UseShellExecute=true});}
        catch{Info.Text="无法打开下载目录";}
    }
}

partial class Notice : Window {
    readonly Main host;
    internal Item Item {get;}
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(13)};
    internal Notice(Main main,Item item,BitmapSource? thumb) {
        host=main; Item=item;
        InitializeComponent();
        Resources.MergedDictionaries.Add(main.Resources);
        if(thumb!=null){Preview.Source=thumb; Type.Visibility=Visibility.Collapsed;}
        if(!item.Image){Copy.Visibility=Visibility.Collapsed;Save.Content="下载文件";Header.Text="轻递   /   新文件";}
        else Type.Text="图片";
        Label.Text=item.Name;
        Loaded+=(_,_)=>{
            var area=SystemParameters.WorkArea;Left=area.Right-ActualWidth-10;Top=area.Bottom-ActualHeight-8;
            timer.Start();
        };
        timer.Tick+=(_,_)=>{if(!IsMouseOver)Close();};
        Closed+=(_,_)=>timer.Stop();
    }
    public void Progress(string text,bool running){
        Sub.Text=text; Copy.IsEnabled=Save.IsEnabled=!running;
        timer.Stop();
        if(!running){timer.Interval=TimeSpan.FromSeconds(5);timer.Start();}
    }
    void CopyClicked(object sender,RoutedEventArgs e)=>host.Fetch(Item,true);
    void SaveClicked(object sender,RoutedEventArgs e)=>host.Fetch(Item,false);
    void Dismiss(object sender,RoutedEventArgs e)=>Close();
}
