using System.IO;
using System.Net;
using System.Windows.Media.Imaging;
using QingDi;

static void Check(bool ok,string reason) { if(!ok)throw new Exception(reason); }
static int Width(byte[] b){
    using var mem=new MemoryStream(b);
    return BitmapDecoder.Create(mem,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0].PixelWidth;
}
var port=int.Parse(File.ReadAllText("port"));
var original=File.ReadAllBytes("source.png");
var target=Path.GetFullPath("downloads");
Identity? peer=null;
foreach(int round in new[]{0,1,2}){
    using var ready=new ManualResetEventSlim();
    using var done=new ManualResetEventSlim();
    bool connected=false;
    Item? received=null;
    byte[]? copy=null;
    string state="",sas="";
    using var link=new Link(IPAddress.Loopback,round==1?peer! with { Fingerprint=new string('F',64)}:peer,
        (s,ok)=>{state=s;if(s.Contains("核对"))sas=s.Replace(" ","");if(ok)connected=true;if(round==1)ready.Set();},
        item=>{received=item;ready.Set();},(job,img,msg)=>{copy=img;done.Set();},_=>{},port:port,save:id=>peer=id,directory:target);
    link.Start();
    Check(ready.Wait(9000),"failed: "+state);
    if(round==1){
        Check(!connected && state.Contains("证书"),"certificate mismatch ignored");
        Console.WriteLine("PASS mismatched certificate rejected before AUTH"); continue;
    }
    Check(connected && received!=null,"missing preview");
    if(round==0)Check(sas.EndsWith(File.ReadAllText("code")),"codes differ");
    Check(Width(received!.Thumb)==64 && received.Name=="合成图片.png","preview");
    Thread.Sleep(150);
    Check(!Directory.Exists(target) && !done.IsSet,"unsolicited transfer");
    link.Fetch(new Request(received,round==0,0));
    Check(done.Wait(6000),"transfer failed: "+state);
    if(round==0) {
        Check(copy!=null&&Width(copy)==850&&copy.SequenceEqual(original),"copy data");
        Console.WriteLine($"PASS pair code, thumbnail only, on-demand image, full PNG decoded, {copy!.Length} bytes");
    }else{
        string path=Path.Combine(target,"合成图片.png");
        Check(File.ReadAllBytes(path).SequenceEqual(original),"saved bytes");
        string temp=Path.Combine(target,"second.part");
        File.WriteAllText(temp,"new");
        string saved=Local.Finish(temp,"合成图片.png",true);
        Check(saved!=path&&File.ReadAllBytes(path).SequenceEqual(original),"overwrite");
        Check(!Directory.EnumerateFiles(target,"*.part").Any(),"temporary files");
        Console.WriteLine("PASS reconnect, original saved byte-for-byte, duplicate name and temp cleanup");
    }
}
Check(!Local.FileLabel(@"..\a.exe",false).Contains('\\')&&Local.FileLabel("x.exe",false).EndsWith(".download"),"path");
Check(!Local.IsPrivate(IPAddress.Parse("1.1.1.1"))&&Local.IsPrivate(IPAddress.Parse("192.168.137.3")),"LAN only");
Console.WriteLine("PASS filename and IP validation");

// Passive (phone-dials-PC) session test
{
    Item? item=null; string lastState=""; byte[]? got=null;
    using var done=new ManualResetEventSlim();
    using var link=new Link(IPAddress.Any,null,
        (s,ok)=>{lastState=s;}, it=>{item=it;},
        (req,img,msg)=>{got=img;done.Set();}, _=>{},port:41987,save:_=>{},directory:Path.GetFullPath("downloads"),passive:true);
    link.Start();
    Thread.Sleep(500);
    var ps=System.Diagnostics.Process.Start("java",new[]{"-cp",".","local.qingdi.app.PeerDial","41987"})!;
    try {
        var sw=System.Diagnostics.Stopwatch.StartNew();
        while(item==null&&sw.ElapsedMilliseconds<8000)Thread.Sleep(30);
        Check(item!=null&&item.Name=="反向连接.png","passive preview missing: "+lastState);
        link.Fetch(new Request(item!,true,0));
        Check(done.Wait(6000)&&got!=null&&got.Length==180000,"passive fetch failed: "+lastState);
        Check(ps.WaitForExit(6000)&&ps.ExitCode==0,"PeerDial exit failed; PC state="+lastState);
        Console.WriteLine("PASS passive phone->PC TCP connect with PC TLS client auth, preview and on-demand download");
    } finally { if(!ps.HasExited) ps.Kill(); }
}
