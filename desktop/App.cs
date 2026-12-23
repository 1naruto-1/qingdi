using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing=System.Drawing;
using Forms=System.Windows.Forms;

namespace QingDi;

static class Program {
    [STAThread]
    public static int Main(string[] args) {
        if(args is ["--check-ui"]) {
            _=new Application();
            var main=new Main();
            var notice=new Notice(main,new Entry(new Item(1,true,"test.png",1,[],[]),(_,_)=>Task.CompletedTask));
            main.Measure(new Size(520,620));notice.Measure(new Size(381,300));
            return 0;
        }
        using var show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\QingDi.Show",out bool first);
        if(!first){show.Set();return 0;}
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var window=new Main();
        window.Begin();
        ThreadPool.RegisterWaitForSingleObject(show,(_,_)=>window.Dispatcher.InvokeAsync(window.Open),null,-1,false);
        if(!args.Contains("--tray"))window.Open();
        return app.Run();
    }
}

static class Startup {
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run",Name="QingDi";
    public static bool Enabled {
        get{using var k=Registry.CurrentUser.OpenSubKey(Key);return k?.GetValue(Name)!=null;}
        set{
            using var k=Registry.CurrentUser.CreateSubKey(Key);
            if(value)k.SetValue(Name,$"\"{Environment.ProcessPath}\" --tray");else k.DeleteValue(Name,false);
        }
    }
}

sealed class Act(Action run) : ICommand {
    public event EventHandler? CanExecuteChanged{add{}remove{}}
    public bool CanExecute(object? _)=>true;
    public void Execute(object? _)=>run();
}

sealed class Entry : INotifyPropertyChanged {
    public event PropertyChangedEventHandler? PropertyChanged;
    public Item Item {get;}
    public string Name=>Item.Name;
    public string Kind {get;}
    public ImageSource? Thumb {get;}
    public string Note {get;private set;}
    public bool Idle {get;private set;}=true;
    public string? Path {get;set;}
    public BitmapSource? Picture {get;set;}
    public string SaveText=>Path!=null?"打开位置":Item.Image?"下载原图":"下载";
    public ICommand Copy {get;}
    public ICommand Save {get;}
    public Entry(Item item,Func<Entry,bool,Task> fetch) {
        Item=item;
        Kind=item.Image?"图片":System.IO.Path.GetExtension(item.Name).TrimStart('.').ToUpperInvariant() is {Length:>0 and <6} ext?ext:"文件";
        Note=$"{DateTimeOffset.FromUnixTimeMilliseconds(item.Id).LocalDateTime:HH:mm}  ·  {Local.Size(item.Size)}";
        try{Thumb=Images.Decode(item.Thumb,2000000);}catch{}
        Copy=new Act(()=>fetch(this,true));
        Save=new Act(()=>fetch(this,false));
    }
    public void Show(string note,bool idle) {
        Note=note;Idle=idle;
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(null));
    }
}

static class Images {
    public static BitmapSource? Decode(byte[] bytes,long limit) {
        if(bytes.Length==0)return null;
        using var stream=new MemoryStream(bytes);
        var source=BitmapDecoder.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None).Frames[0];
        if((long)source.PixelHeight*source.PixelWidth>limit)return null;
        var bmp=new WriteableBitmap(new FormatConvertedBitmap(source,PixelFormats.Bgr32,null,0));
        bmp.Freeze();
        return bmp;
    }
    public static Drawing.Icon Tray(bool online) {
        using var bmp=new Drawing.Bitmap(32,32);
        using(var g=Drawing.Graphics.FromImage(bmp)) {
            g.SmoothingMode=Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var back=new Drawing.SolidBrush(online?Drawing.Color.FromArgb(8,121,102):Drawing.Color.FromArgb(125,140,137));
            g.FillEllipse(back,1,1,30,30);
            g.FillPolygon(Drawing.Brushes.White,new Drawing.Point[]{new(13,7),new(19,7),new(19,15),new(24,15),new(16,24),new(8,15),new(13,15)});
        }
        return Drawing.Icon.FromHandle(bmp.GetHicon());
    }
}

partial class Main : Window {
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    readonly ObservableCollection<Entry> entries=[];
    readonly List<Notice> notices=[];
    readonly CancellationTokenSource stop=new();
    readonly Drawing.Icon on=Images.Tray(true),off=Images.Tray(false);
    Forms.NotifyIcon? tray;
    Link link=null!;
    TaskCompletionSource<bool>? answer;
    bool online,told;
    string problem="";

    public Main(){InitializeComponent();List.ItemsSource=entries;}

    internal void Begin() {
        Identity? peer=null;
        try{peer=Local.Load();}catch{}
        link=new Link(peer,Local.Save,(s,ok)=>Ui(()=>Status(s,ok)),Confirm,item=>Ui(()=>Add(item)));
        if(Startup.Enabled)Startup.Enabled=true;
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("打开",null,(_,_)=>Open());
        var auto=new Forms.ToolStripMenuItem("开机自启"){CheckOnClick=true};
        auto.Click+=(_,_)=>Startup.Enabled=auto.Checked;
        menu.Opening+=(_,_)=>auto.Checked=Startup.Enabled;
        menu.Items.Add(auto);
        menu.Items.Add("退出",null,(_,_)=>{stop.Cancel();tray!.Dispose();Application.Current.Shutdown();});
        tray=new Forms.NotifyIcon{ContextMenuStrip=menu,Visible=true};
        tray.MouseClick+=(_,e)=>{if(e.Button==Forms.MouseButtons.Left)Open();};
        Closing+=(_,e)=>{
            if(stop.IsCancellationRequested)return;
            e.Cancel=true;Hide();
            if(!told)tray.ShowBalloonTip(3000,"轻递","仍在托盘运行，右键图标可退出",Forms.ToolTipIcon.None);
            told=true;
        };
        Status("",false);
        _=Bluetooth.Serve(s=>link.Run(s,stop.Token),()=>!link.Paired,s=>Ui(()=>{problem=s;Status("",online);}),stop.Token);
    }

    void Ui(Action action)=>Dispatcher.InvokeAsync(()=>{if(!stop.IsCancellationRequested)action();});
    internal void Open(){Show();WindowState=WindowState.Normal;Activate();}

    void Status(string text,bool connected) {
        online=connected;
        if(answer!=null&&(connected||text!="")){answer.TrySetResult(connected);answer=null;CodeBox.Visibility=Visibility.Collapsed;}
        State.Text=problem!=""?problem:text!=""?text:connected?"已连接":link.Paired?"等待手机":"连接手机";
        Tip.Visibility=link.Paired?Visibility.Collapsed:Visibility.Visible;
        Tip.Text="保持此窗口打开，在手机「轻递」里点「连接电脑」，选择 "+Environment.MachineName;
        Reset.Visibility=link.Paired?Visibility.Visible:Visibility.Collapsed;
        tray!.Icon=connected?on:off;
        tray.Text="轻递 · "+State.Text;
    }

    Task<bool> Confirm(string code) {
        var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Ui(()=>{answer?.TrySetResult(false);answer=result;Code.Text=code;CodeBox.Visibility=Visibility.Visible;Open();});
        return result.Task;
    }
    void Answer(bool ok) {
        answer?.TrySetResult(ok);
        answer=null;
        CodeBox.Visibility=Visibility.Collapsed;
        if(ok){State.Text="等待手机确认";Startup.Enabled=true;}
    }
    void Accept(object sender,RoutedEventArgs e)=>Answer(true);
    void Reject(object sender,RoutedEventArgs e)=>Answer(false);

    void Forget(object sender,RoutedEventArgs e) {
        if(MessageBox.Show(this,"忘记这台手机？之后需要重新配对。","轻递",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Local.Forget();link.Forget();entries.Clear();Empty.Visibility=Visibility.Visible;
        Status("",false);
    }

    void Add(Item item) {
        var entry=new Entry(item,Fetch);
        entries.Insert(0,entry);
        if(entries.Count>24)entries.RemoveAt(24);
        Empty.Visibility=Visibility.Collapsed;
        if(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-item.Id>120000)return;
        while(notices.Count>=3)notices[0].Close();
        var n=new Notice(this,entry);
        n.Closed+=(_,_)=>{notices.Remove(n);Arrange();};
        n.SizeChanged+=(_,_)=>Arrange();
        notices.Add(n);
        n.Show();
    }
    void Arrange() {
        var area=SystemParameters.WorkArea;
        double bottom=area.Bottom-8;
        foreach(var n in Enumerable.Reverse(notices)){n.Left=area.Right-n.ActualWidth-10;n.Top=bottom-=n.ActualHeight;}
    }

    async Task Fetch(Entry entry,bool copy) {
        if(!copy&&File.Exists(entry.Path)){Process.Start("explorer.exe",$"/select,\"{entry.Path}\"");return;}
        uint before=GetClipboardSequenceNumber();
        entry.Show(copy?"正在复制…":"正在下载…",false);
        void Progress(string s)=>Ui(()=>{if(!entry.Idle)entry.Show(s,false);});
        try {
            if(copy&&entry.Item.Image) {
                if(entry.Picture==null) {
                    using var data=new MemoryStream();
                    await link.Fetch(entry.Item,true,data,Progress,stop.Token);
                    entry.Picture=await Task.Run(()=>Images.Decode(data.ToArray(),52000000))??throw new IOException("图片过大，请下载原图");
                    if(GetClipboardSequenceNumber()!=before)throw new IOException("剪贴板有新内容，再点一次即可复制");
                }
                await ToClipboard(()=>Clipboard.SetImage(entry.Picture));
                entry.Picture=null;
            } else {
                if(!File.Exists(entry.Path))entry.Path=await Save(entry.Item,Progress);
                if(copy)await ToClipboard(()=>Clipboard.SetFileDropList(new StringCollection{entry.Path!}));
            }
            entry.Show(copy?"已复制，可直接粘贴":"已下载",true);
        } catch(IOException x){entry.Show(x.Message,true);}
        catch(Exception){entry.Show(copy?"复制失败，请重试":"下载失败，请重试",true);}
    }

    async Task<string> Save(Item item,Action<string> progress) {
        Directory.CreateDirectory(Local.Downloads);
        string temp=Path.Combine(Local.Downloads,Guid.NewGuid().ToString("N")+".part");
        try {
            using(var file=new FileStream(temp,FileMode.CreateNew))await link.Fetch(item,false,file,progress,stop.Token);
            if(!item.Image)File.WriteAllText(temp+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");
            return Local.Finish(temp,item.Name);
        } finally{File.Delete(temp);}
    }

    static async Task ToClipboard(Action write) {
        for(int i=0;;i++) {
            try{write();return;}
            catch(COMException) when(i<8){await Task.Delay(90);}
        }
    }

    void Folder(object sender,RoutedEventArgs e) {
        Directory.CreateDirectory(Local.Downloads);
        Process.Start(new ProcessStartInfo(Local.Downloads){UseShellExecute=true});
    }
}

partial class Notice : Window {
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(12)};
    internal Notice(Main main,Entry entry) {
        InitializeComponent();
        Dismiss.Style=(Style)main.FindResource(typeof(System.Windows.Controls.Button));
        Resources.MergedDictionaries.Add(main.Resources);
        Card.ContentTemplate=(DataTemplate)main.FindResource("Card");
        DataContext=entry;
        timer.Tick+=(_,_)=>{if(!IsMouseOver&&entry.Idle)Close();};
        void Changed(object? s,PropertyChangedEventArgs e){timer.Stop();timer.Interval=TimeSpan.FromSeconds(5);timer.Start();}
        entry.PropertyChanged+=Changed;
        Closed+=(_,_)=>{timer.Stop();entry.PropertyChanged-=Changed;};
        timer.Start();
    }
    void Hide(object sender,RoutedEventArgs e)=>Close();
}
