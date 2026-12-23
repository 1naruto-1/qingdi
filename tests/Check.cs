using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using QingDi;

static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}
static async Task Until(Func<bool> ready,string reason) {
    for(int i=0;i<400&&!ready();i++)await Task.Delay(20);
    Check(ready(),reason);
}

int port=int.Parse(File.ReadAllText("port"));
var stop=CancellationToken.None;
Identity? saved=null;
bool agree=true;
string shown="",last="";
int asked=0;
var items=new ConcurrentQueue<Item>();
Link Create(Identity? peer)=>new(peer,x=>saved=x,(s,_)=>last=s,async code=>{
    asked++;
    shown=code.Replace(" ","");
    if(agree)await Until(()=>File.Exists("code"),"code missing");
    return agree;
},items.Enqueue);
async Task<Task> Open(Link link) {
    var tcp=new TcpClient();
    await tcp.ConnectAsync(IPAddress.Loopback,port);
    return link.Run(tcp.GetStream(),"手机",stop);
}
async Task<byte[]> Get(Link link,int id,string mode="SAVE") {
    using var data=new MemoryStream();
    await link.Fetch(items.First(x=>x.Id==id),mode,data,(_,_)=>{},stop);
    return data.ToArray();
}

agree=false;
var link=Create(null);
await await Open(link);
Check(saved==null&&!link.Paired&&last=="配对未完成","rejected code still paired");
Console.WriteLine("PASS rejecting the code on the PC leaves it unpaired");

agree=true;
File.Delete("code");
await Open(link);
await Until(()=>items.Count==6,"previews missing: "+last);
Check(saved!=null&&shown==File.ReadAllText("code"),"codes differ");
var first=items.First();
Check(first.Name=="合成图片.png"&&first.Image&&first.Thumb.Length>0&&first.Lan.Length==0,"preview fields");
Console.WriteLine("PASS matching codes, previews only");

var image=File.ReadAllBytes("image");
var archive=File.ReadAllBytes("archive");
Check((await Get(link,42,"COPY")).SequenceEqual(image),"image bytes");
await Until(()=>items.Any(x=>x.Id==48),"push during transfer lost");
Console.WriteLine("PASS original image intact while a new preview arrives");
Check((await Get(link,44)).SequenceEqual(archive),"fallback bytes");
Console.WriteLine("PASS unreachable LAN falls back to the main channel");
Check((await Get(link,42,"PAGE")).SequenceEqual(File.ReadAllBytes("preview")),"page bytes");
Console.WriteLine("PASS reduced page for PDF");
try{await Get(link,45);Check(false,"missing file accepted");}catch(FileNotFoundException e){Check(e.Message.Contains("不在"),e.Message);}
Console.WriteLine("PASS deleted file reported");

try{await Get(link,47);Check(false,"broken transfer accepted");}catch(IOException e){Check(e.Message.Contains("中断"),e.Message);}
await Until(()=>last=="","disconnect not shown: "+last);
Check((await Get(link,43)).SequenceEqual(archive),"LAN bytes");
Console.WriteLine("PASS interrupted transfer reported, LAN works without the main channel");

await Open(link);
await Until(()=>last=="手机","reconnect before cancel");
using(var cancel=new CancellationTokenSource(400)) {
    var clock=System.Diagnostics.Stopwatch.StartNew();
    try{await link.Fetch(items.First(x=>x.Kind=='V'),"SAVE",Stream.Null,(_,_)=>{},cancel.Token);Check(false,"cancel ignored");}
    catch(OperationCanceledException){}
    Check(clock.ElapsedMilliseconds<1500,"cancel too slow");
}
await Until(()=>last=="","cancel keeps the stale channel");
var retry=Get(link,42,"COPY");
await Open(link);
Check((await retry).SequenceEqual(image),"fetch did not wait for the phone to return");
Console.WriteLine("PASS cancelled transfer, next one waits for reconnect");

int count=items.Count;
await Open(link);
await Until(()=>last=="手机","reconnect");
await Task.Delay(200);
Check(items.Count==count&&asked==2,"reconnect repeated previews or pairing");
Console.WriteLine("PASS silent reconnect");

await await Open(Create(saved! with{Fingerprint=new string('F',64)}));
Check(last.Contains("未配对"),"foreign phone accepted: "+last);
Console.WriteLine("PASS foreign phone rejected");

File.Delete("code");
await Open(Create(saved with{Token=new string('A',64)}));
await Until(()=>asked==3&&last=="手机","repair after phone reset: "+last);
Console.WriteLine("PASS pairing again after the phone was reset");

string dir=Directory.CreateDirectory("downloads").FullName;
string Save(string text,string name){string t=Path.Combine(dir,Guid.NewGuid()+".part");File.WriteAllText(t,text);return Local.Finish(t,name);}
string one=Save("1","a.pdf"),two=Save("2","a.pdf");
Check(one!=two&&File.ReadAllText(one)=="1"&&Path.GetExtension(two)==".pdf","overwrite");
Check(Path.GetDirectoryName(Save("3",@"..\..\x.txt"))==dir&&Path.GetFileName(Save("4","CON.txt"))=="_CON.txt","unsafe name");
Check(!Local.IsPrivate(IPAddress.Parse("1.1.1.1"))&&Local.IsPrivate(IPAddress.Parse("192.168.137.3")),"LAN only");
Console.WriteLine("PASS file names and address checks");

byte[] Photo(int w,int h) {
    var jpeg=new System.Windows.Media.Imaging.JpegBitmapEncoder();
    jpeg.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(w,h,96,96,System.Windows.Media.PixelFormats.Bgr24,null,Enumerable.Range(0,w*h*3).Select(n=>(byte)(n/w)).ToArray(),w*3)));
    using var data=new MemoryStream();
    jpeg.Save(data);
    return data.ToArray();
}
using(var data=new MemoryStream()) {
    var pdf=new Pdf(data);
    pdf.Add(Photo(300,400));pdf.Add(Photo(640,320));
    pdf.Finish();
    File.WriteAllBytes(Path.Combine(dir,"check.pdf"),data.ToArray());
    string text=System.Text.Encoding.Latin1.GetString(data.ToArray());
    var lines=text[int.Parse(text.Split("startxref\n")[1].Split('\n')[0])..].Split('\n');
    Check(lines[0]=="xref"&&lines[1]=="0 9","xref position");
    for(int i=1;i<9;i++)Check(text[int.Parse(lines[2+i][..10])..].StartsWith($"{i} 0 obj\n"),"xref entry "+i);
    Check(text.Contains("/Count 2/Kids[3 0 R 6 0 R]")&&text.Contains("/MediaBox[0 0 631.50 842.00]")&&text.Contains("/MediaBox[0 0 842.00 421.00]"),"pdf pages");
}
Console.WriteLine("PASS photos merged into a PDF");
