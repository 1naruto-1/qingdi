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
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
            var notice=new Notice(main);
            main.Measure(new Size(500,640));
            foreach(string name in new[]{"test.png","test.pdf"}) {
                var entry=new Entry(new Item(1,'F',name,1,[],[]),(_,_)=>Task.CompletedTask,_=>Task.CompletedTask);
                notice.Add(entry,12);
                new Viewer(main,entry).Measure(new Size(800,600));
                notice.Measure(new Size(420,600));
            }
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

sealed class Act(Action run) : ICommand {
    public event EventHandler? CanExecuteChanged{add{}remove{}}
    public bool CanExecute(object? _)=>true;
    public void Execute(object? _)=>run();
}

abstract class Work : INotifyPropertyChanged {
    public event PropertyChangedEventHandler? PropertyChanged;
    long started;
    CancellationTokenSource? job;
    public string Note {get;protected set;}="";
    public bool Busy=>job!=null;
    public bool Idle=>job==null;
    public double Progress {get;private set;}
    public ICommand Cancel {get;}
    protected Work()=>Cancel=new Act(()=>job?.Cancel());
    protected void Refresh()=>PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(null));
    public CancellationToken Begin(CancellationToken stop) {
        job=CancellationTokenSource.CreateLinkedTokenSource(stop);
        Progress=0;started=0;Note="等待传输…";
        Refresh();
        return job.Token;
    }
    public void Advance(long got,long total) {
        if(job==null)return;
        if(started==0)started=Environment.TickCount64;
        long spent=Environment.TickCount64-started,left=spent*(total-got)/Math.Max(got,1)/1000;
        Progress=(double)got/total;
        Note=$"{got*100/total}%"+(spent<800?"":left>=60?$"  ·  约 {left/60+1} 分钟":$"  ·  约 {left+1} 秒");
        Refresh();
    }
    public void End(string note){job?.Dispose();job=null;Note=note;Refresh();}
}

sealed class Batch : Work {
    public List<Entry> Parts {get;}=[];
    public string? Path {get;set;}
    public string? Pdf {get;set;}
    public bool Open=>Idle&&Path==null&&Pdf==null&&Parts.Count<50;
    public string SaveText=>File.Exists(Path)?"打开位置":"全部下载";
    public string PdfText=>File.Exists(Pdf)?"打开 PDF":"合成 PDF";
    public ICommand Save {get;}
    public ICommand Merge {get;}
    public Batch(Func<Batch,bool,Task> gather) {
        Save=new Act(()=>gather(this,false));
        Merge=new Act(()=>gather(this,true));
    }
    public void Add(Entry entry) {
        if(Parts.Count>0)Parts[^1].Batch=null;
        Parts.Add(entry);
        entry.Batch=this;
        Note=$"这组 {Parts.Count} 张";
        Refresh();
    }
}

sealed class Entry : Work {
    Batch? batch;
    public Batch? Batch {get=>batch;set{batch=value;Refresh();}}
    public Item Item {get;}
    public string Name=>Item.Name;
    public string Kind {get;}
    public string? Scan=>Name.StartsWith("扫描 ")&&Name.LastIndexOf('-') is >0 and var end?Name[..end]:null;
    public ImageSource? Thumb {get;}
    public ImageSource? Icon {get;}
    public long Due {get;set;}
    public string? Path {get;set;}
    public byte[]? Data {get;set;}
    public byte[]? View {get;set;}
    public bool Tall=>Thumb!=null&&Thumb.Height>Thumb.Width*2.5;
    public string LookText=>Item.Image?"预览":File.Exists(Path)?"打开":"下载并打开";
    public string SaveText=>File.Exists(Path)?"打开位置":Item.Image?"下载原图":"下载";
    public string SaveShort=>File.Exists(Path)?"位置":"下载";
    public ICommand Look {get;}
    public ICommand Copy {get;}
    public ICommand Save {get;}
    public Entry(Item item,Func<Entry,bool,Task> fetch,Func<Entry,Task> look) {
        Item=item;
        Kind=item.Image?"图片":item.Kind=='V'?"视频":System.IO.Path.GetExtension(item.Name).TrimStart('.').ToUpperInvariant() is {Length:>0 and <6} ext?ext:"文件";
        Note=$"{DateTimeOffset.FromUnixTimeMilliseconds(item.Id).LocalDateTime:HH:mm}  ·  {Local.Size(item.Size)}";
        try{Thumb=Images.Decode(item.Thumb,2000000);}catch{}
        if(Thumb==null)try{Icon=Images.Icon(item.Name);}catch{}
        if(Thumb!=null||Icon!=null)Kind="";
        Look=new Act(()=>look(this));
        Copy=new Act(()=>fetch(this,true));
        Save=new Act(()=>fetch(this,false));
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
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct FileInfo {
        public IntPtr Icon;public int Index;public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] public string Type;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string path,uint attributes,ref FileInfo info,int size,uint flags);
    [DllImport("shell32.dll",EntryPoint="#727",PreserveSig=false)] static extern void SHGetImageList(int size,in Guid id,out IntPtr list);
    [DllImport("comctl32.dll")] static extern IntPtr ImageList_GetIcon(IntPtr list,int index,uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    public static BitmapSource Icon(string name) {
        const uint normal=0x80,index=0x4000,byName=0x10;
        const int jumbo=4;
        var info=new FileInfo();
        SHGetFileInfo("x"+Path.GetExtension(name),normal,ref info,Marshal.SizeOf<FileInfo>(),index|byName);
        SHGetImageList(jumbo,new("46EB5926-582E-4017-9FDF-E8998DAA0950"),out var list);
        IntPtr icon=ImageList_GetIcon(list,info.Index,1);
        try {
            var bmp=System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            return bmp;
        } finally{DestroyIcon(icon);Marshal.Release(list);}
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
    readonly CancellationTokenSource stop=new();
    readonly Drawing.Icon on=Images.Tray(true),off=Images.Tray(false);
    Forms.NotifyIcon? tray;
    Link link=null!;
    TaskCompletionSource<bool>? answer;
    readonly Settings settings=Settings.Load();
    bool online,told,paused;
    Entry? latest;
    Notice? notice;
    Viewer? viewer;
    string problem="",phone="";

    public Main() {
        InitializeComponent();
        List.ItemsSource=entries;
        entries.CollectionChanged+=(_,_)=>{
            Empty.Visibility=entries.Count==0?Visibility.Visible:Visibility.Collapsed;
            ClearButton.Visibility=entries.Count==0||Options.IsVisible?Visibility.Collapsed:Visibility.Visible;
        };
        Options.DataContext=settings;
        Where.ToolTip=Where.Text=settings.Folder;
        foreach(RadioButton b in Durations.Children)b.IsChecked=(string)b.Tag==settings.Seconds.ToString();
        Version.Text="轻递 "+GetType().Assembly.GetName().Version!.ToString(3);
    }

    internal void Begin() {
        Identity? peer=null;
        try{peer=Local.Load();}catch{}
        link=new Link(peer,Local.Save,(s,ok)=>Ui(()=>Status(s,ok)),Confirm,item=>Ui(()=>Add(item)));
        if(Startup.Enabled)Startup.Enabled=true;
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("打开轻递",null,(_,_)=>Open());
        menu.Items.Add("打开保存位置",null,(_,_)=>Reveal());
        var pause=new Forms.ToolStripMenuItem("暂停弹窗"){CheckOnClick=true};
        pause.Click+=(_,_)=>{paused=pause.Checked;Status("",online);};
        menu.Items.Add(pause);
        menu.Items.Add(new Forms.ToolStripSeparator());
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
        Helper.Watch(()=>Ui(()=>tray.ShowBalloonTip(3000,"轻递","QQ 文件和扫描件提醒已开启，可以拔掉数据线",Forms.ToolTipIcon.None)));
        _=Bluetooth.Serve((s,name)=>link.Run(s,name,stop.Token),()=>!link.Paired,s=>Ui(()=>{problem=s;Status("",online);}),stop.Token);
    }

    void Ui(Action action)=>Dispatcher.InvokeAsync(()=>{if(!stop.IsCancellationRequested)action();});
    internal void Open(){Show();WindowState=WindowState.Normal;Activate();}

    void Status(string text,bool connected) {
        online=connected;
        if(connected&&text!=""){phone=text;text="";}
        if(answer!=null&&(connected||text!="")){answer.TrySetResult(connected);answer=null;CodeBox.Visibility=Visibility.Collapsed;}
        State.Text=problem!=""?problem:text!=""?text:connected?"已连接":link.Paired?"等待手机":"连接手机";
        Tip.Text=paused?"弹窗已暂停，可在托盘图标恢复":connected?phone:link.Paired?"手机靠近并开启蓝牙后会自动连接":"在手机「轻递」里点「连接电脑」，选择 "+Environment.MachineName;
        Dot.Fill=new SolidColorBrush(connected?Color.FromRgb(8,155,118):Color.FromRgb(170,186,182));
        PhoneRow.Visibility=link.Paired?Visibility.Visible:Visibility.Collapsed;
        tray!.Icon=connected&&!paused?on:off;
        tray.Text="轻递 · "+(paused?"弹窗已暂停":State.Text);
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
        if(ok){State.Text="等待手机确认";Autostart.IsChecked=true;}
    }
    void Accept(object sender,RoutedEventArgs e)=>Answer(true);
    void Reject(object sender,RoutedEventArgs e)=>Answer(false);

    void Forget(object sender,RoutedEventArgs e) {
        if(MessageBox.Show(this,"忘记这台手机？之后需要重新配对。","轻递",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Local.Forget();link.Forget();
        Clear(sender,e);
        Status("",false);
        Flip(sender,e);
    }

    void Clear(object sender,RoutedEventArgs e) {
        foreach(var entry in entries.Where(x=>x.Idle&&x.Batch is not {Busy:true}).ToArray())entries.Remove(entry);
        latest=null;
    }
    void Flip(object sender,RoutedEventArgs e) {
        bool options=!Options.IsVisible;
        Options.Visibility=options?Visibility.Visible:Visibility.Collapsed;
        Recent.Visibility=options?Visibility.Collapsed:Visibility.Visible;
        ClearButton.Visibility=options||entries.Count==0?Visibility.Collapsed:Visibility.Visible;
        Gear.Content=options?"\uE72B":"\uE713";
        Gear.ToolTip=options?"返回":"设置";
    }
    void Changed(object sender,RoutedEventArgs e) {
        if(e.OriginalSource is RadioButton {Tag:string seconds})settings.Seconds=int.Parse(seconds);
        settings.Save();
    }
    void Browse(object sender,RoutedEventArgs e) {
        var dialog=new OpenFolderDialog{Title="选择保存位置",InitialDirectory=settings.Folder};
        if(dialog.ShowDialog(this)==true)Where.Text=settings.Folder=dialog.FolderName;
        Where.ToolTip=Where.Text;
    }

    void Add(Item item) {
        var entry=new Entry(item,Fetch,Look);
        if(item.Image) {
            if(latest!=null&&item.Id-latest.Item.Id<=180000&&latest.Scan==entry.Scan&&latest.Batch is null or {Open:true}) {
                if(latest!.Batch==null)new Batch(Gather).Add(latest);
                latest.Batch!.Add(entry);
            }
            else if(entry.Scan!=null)new Batch(Gather).Add(entry);
            latest=entry;
        }
        entries.Insert(0,entry);
        if(entries.Count>60)entries.RemoveAt(60);
        if(paused||!settings.Wants(item)||DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-item.Id>120000)return;
        if(notice==null) {
            notice=new Notice(this);
            notice.Closed+=(_,_)=>notice=null;
        }
        notice.Add(entry,settings.Seconds);
        notice.Show();
    }

    async Task Perform(Work work,string failed,Func<Action<long,long>,CancellationToken,Task<string>> run) {
        if(work.Busy)return;
        var token=work.Begin(stop.Token);
        try{work.End(await run((got,total)=>Ui(()=>work.Advance(got,total)),token));}
        catch(OperationCanceledException){work.End("已取消");}
        catch(IOException x){work.End(x.Message);}
        catch(Exception){work.End(failed);}
    }
    static void Locate(string path)=>Process.Start("explorer.exe",$"/select,\"{path}\"");
    static void Launch(string path) {
        try{Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}
        catch(Win32Exception x){if(x.NativeErrorCode!=1223)Locate(path);}
    }
    static string Saved(string path)=>"已保存到 "+Path.GetFileName(Path.GetDirectoryName(path));

    async Task Fetch(Entry entry,bool copy) {
        if(!copy&&File.Exists(entry.Path)){Locate(entry.Path);return;}
        uint before=GetClipboardSequenceNumber();
        await Perform(entry,copy?"复制失败，请重试":"下载失败，请重试",async(progress,token)=>{
            if(copy&&entry.Item.Image) {
                bool fetched=entry.Data==null;
                if(fetched)entry.Data=await Load(entry.Item,"COPY",progress,token);
                var picture=await Task.Run(()=>Images.Decode(entry.Data!,52000000))??throw new IOException("图片过大，请下载原图");
                if(fetched&&GetClipboardSequenceNumber()!=before)throw new IOException("剪贴板有新内容，再点一次即可复制");
                await ToClipboard(()=>Clipboard.SetImage(picture));
            } else {
                if(!File.Exists(entry.Path))entry.Path=await Save(entry.Item,progress,token);
                if(copy)await ToClipboard(()=>Clipboard.SetFileDropList(new StringCollection{entry.Path!}));
            }
            return copy?"已复制，可直接粘贴":Saved(entry.Path!);
        });
    }

    async Task Look(Entry entry) {
        if(!entry.Item.Image) {
            if(!File.Exists(entry.Path))await Fetch(entry,false);
            if(File.Exists(entry.Path))Launch(entry.Path);
            return;
        }
        if(viewer?.DataContext==entry){viewer.Activate();return;}
        viewer?.Close();
        var open=viewer=new Viewer(this,entry);
        open.Closed+=(_,_)=>{if(viewer==open)viewer=null;};
        open.Show();
        while(entry.Busy)await Task.Delay(150);
        string note=entry.Note;
        await Perform(entry,"预览失败，请重试",async(progress,token)=>{
            byte[] bytes=entry.Data??entry.View??await Load(entry.Item,entry.Tall?"COPY":"PAGE",progress,token);
            if(entry.Tall)entry.Data=bytes;else entry.View=bytes;
            open.Picture.Source=await Task.Run(()=>Images.Decode(bytes,52000000))??throw new IOException("图片过大，请下载原图");
            return note;
        });
    }

    async Task Gather(Batch batch,bool pdf) {
        if(pdf&&File.Exists(batch.Pdf)){Launch(batch.Pdf);return;}
        if(!pdf&&File.Exists(batch.Path)){Locate(batch.Path);return;}
        await Perform(batch,pdf?"合成失败，请重试":"下载失败，请重试",async(progress,token)=>{
            int count=batch.Parts.Count,step=0,lost=0;
            void Part(long got,long total)=>progress(step*1000L+got*1000/total,count*1000L);
            async Task Each(Func<Entry,Task> run) {
                foreach(var part in batch.Parts) {
                    try{await run(part);}catch(FileNotFoundException){lost++;}
                    step++;
                }
                if(lost==count)throw new IOException("图片已不在手机上");
            }
            if(pdf) {
                var first=batch.Parts[0];
                batch.Pdf=await Store((first.Scan??$"图片 {DateTimeOffset.FromUnixTimeMilliseconds(first.Item.Id).LocalDateTime:yyyy-MM-dd HHmm}")+".pdf",async file=>{
                    var book=new Pdf(file);
                    await Each(async part=>book.Add(await Load(part.Item,"PAGE",Part,token)));
                    book.Finish();
                });
            } else {
                string? last=null;
                await Each(async part=>{
                    if(!File.Exists(part.Path))part.Path=await Save(part.Item,Part,token);
                    last=part.Path;
                    if(part.Idle)part.End(Saved(part.Path));
                });
                batch.Path=last;
            }
            return (pdf?"已合成 ":"已保存 ")+$"{count-lost} 张"+(lost>0?$"，{lost} 张已不在手机上":"");
        });
    }

    async Task<byte[]> Load(Item item,string mode,Action<long,long> progress,CancellationToken token) {
        using var data=new MemoryStream();
        await link.Fetch(item,mode,data,progress,token);
        return data.ToArray();
    }

    async Task<string> Save(Item item,Action<long,long> progress,CancellationToken token) {
        string path=await Store(item.Name,file=>link.Fetch(item,"SAVE",file,progress,token));
        if(!item.Image)try{File.WriteAllText(path+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");}catch(IOException){}
        return path;
    }

    async Task<string> Store(string name,Func<Stream,Task> write) {
        string temp=Path.Combine(settings.Folder,Guid.NewGuid().ToString("N")+".part");
        FileStream file;
        try{Directory.CreateDirectory(settings.Folder);file=new FileStream(temp,FileMode.CreateNew);}
        catch(Exception){throw new IOException("保存位置无法写入，请在设置里更改");}
        try {
            using(file)await write(file);
            return Local.Finish(temp,name);
        } finally{File.Delete(temp);}
    }

    static async Task ToClipboard(Action write) {
        for(int i=0;;i++) {
            try{write();return;}
            catch(COMException) when(i<8){await Task.Delay(90);}
        }
    }

    void Reveal() {
        try{Process.Start(new ProcessStartInfo(settings.Folder){UseShellExecute=true});}
        catch(Exception){Open();if(!Options.IsVisible)Flip(this,new RoutedEventArgs());}
    }
    void OpenFolder(object sender,RoutedEventArgs e)=>Reveal();
}

partial class Notice : Window {
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(250)};
    readonly ObservableCollection<Entry> items=[];
    readonly Main main;
    int seconds;
    internal Notice(Main main) {
        this.main=main;
        InitializeComponent();
        Resources.MergedDictionaries.Add(main.Resources);
        List.ItemsSource=items;
        List.ItemTemplate=(DataTemplate)main.FindResource("Card");
        timer.Tick+=(_,_)=>Expire();
        timer.Start();
        Closed+=(_,_)=>timer.Stop();
        SizeChanged+=(_,_)=>{
            var area=SystemParameters.WorkArea;
            Left=area.Right-ActualWidth-10;
            Top=area.Bottom-ActualHeight-8;
        };
        Opacity=0;
        Loaded+=(_,_)=>BeginAnimation(OpacityProperty,new DoubleAnimation(1,TimeSpan.FromMilliseconds(160)));
    }
    static bool Busy(Entry entry)=>entry.Busy||entry.Batch is {Busy:true};
    internal void Add(Entry entry,int seconds) {
        this.seconds=seconds;
        entry.Due=Environment.TickCount64+seconds*1000;
        if(items.Count==5)items.Remove(items.FirstOrDefault(x=>!Busy(x))??items[0]);
        items.Add(entry);
        if(items.Count==2) {
            List.ItemTemplate=(DataTemplate)main.FindResource("Row");
            List.Margin=new Thickness(0,4,0,-5);
            Head.Visibility=Visibility.Visible;
            Width=420;
        }
        Head.Text=$"{items.Count} 个新文件";
    }
    void Expire() {
        long now=Environment.TickCount64;
        foreach(var entry in items.ToArray()) {
            if(Busy(entry))entry.Due=now+Math.Min(seconds,5)*1000;
            else if(IsMouseOver)entry.Due=Math.Max(entry.Due,now+3000);
            else if(now>=entry.Due)items.Remove(entry);
        }
        Head.Text=$"{items.Count} 个新文件";
        if(items.Count==0)Close();
    }
    void Hide(object sender,RoutedEventArgs e)=>Close();
}

partial class Viewer : Window {
    readonly long opened=Environment.TickCount64;
    internal Viewer(Main main,Entry entry) {
        Resources.MergedDictionaries.Add(main.Resources);
        InitializeComponent();
        DataContext=entry;
        if(entry.Tall){Pane.VerticalScrollBarVisibility=ScrollBarVisibility.Hidden;Picture.MaxWidth=720;}
        KeyDown+=(_,e)=>{if(e.Key==Key.Escape)Close();};
        Pane.MouseLeftButtonUp+=(_,_)=>{if(Environment.TickCount64-opened>Forms.SystemInformation.DoubleClickTime)Close();};
    }
}
