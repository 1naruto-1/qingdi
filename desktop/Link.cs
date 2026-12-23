using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace QingDi;

record Identity(string Address,string Fingerprint,string Token);
record Item(long Id,bool Image,string Name,byte[] Thumb);
record Request(Item Item,bool Copy,uint Clipboard);

static class Local {
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"QingDi");
    static string FileName => Path.Combine(Dir,"peer.dat");
    public static Identity? Load() {
        if(!File.Exists(FileName)) return null;
        var bytes=ProtectedData.Unprotect(File.ReadAllBytes(FileName),null,DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<Identity>(bytes) ?? throw new InvalidDataException();
    }
    public static void Save(Identity id) {
        Directory.CreateDirectory(Dir);
        var data=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(id),null,DataProtectionScope.CurrentUser);
        File.WriteAllBytes(FileName+".tmp",data);
        File.Move(FileName+".tmp",FileName,true);
    }
    public static void Forget() => File.Delete(FileName);
    public static bool IsPrivate(IPAddress ip) {
        var b=ip.GetAddressBytes();
        return IPAddress.IsLoopback(ip) || (b.Length==4 && (b[0]==10 || b[0]==192&&b[1]==168 || b[0]==172&&b[1]>=16&&b[1]<32));
    }
    public static string FileLabel(string name,bool image) {
        foreach(char c in Path.GetInvalidFileNameChars()) name=name.Replace(c,'_');
        name=name.Replace("\u202e","").Replace("\u202d","").Trim(' ','.');
        if(string.IsNullOrWhiteSpace(name)) name="file";
        if(name.Length>148) name=name[..104]+name[^40..];
        string ext=Path.GetExtension(name).ToLowerInvariant();
        if(ext is not (".png" or ".jpg" or ".jpeg" or ".heif" or ".heic" or ".webp" or ".gif" or ".bmp" or ".avif")
             && (image || ext is not (".pdf" or ".txt" or ".xlsx" or ".docx" or ".pptx" or ".zip" or ".7z" or ".mp4" or ".webm" or ".mp3" or ".wav" or ".m4a"))) name+=".download";
        return name;
    }
    public static string Finish(string temp,string name,bool image) {
        string dir=Path.GetDirectoryName(temp)!;
        name=FileLabel(name,image);
        string stem=Path.GetFileNameWithoutExtension(name), ext=Path.GetExtension(name);
        if(System.Text.RegularExpressions.Regex.IsMatch(stem,@"^(CON|NUL|AUX|PRN|COM[0-9]|LPT[0-9])($|[. ])",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            stem="_"+stem;
        for(int i=0;i<10000;i++){
            string dest=Path.Combine(dir,stem+(i==0?"":$" ({i})")+ext);
            try { File.Move(temp,dest);return dest; } catch(IOException) when(File.Exists(dest)) {}
        }
        throw new IOException();
    }
}

sealed class Link : IDisposable {
    readonly Action<string,bool> state;
    readonly Action<Item> arrived;
    readonly Action<Request,byte[]?,string> finished;
    readonly Action<string> progress;
    readonly CancellationTokenSource stop = new();
    readonly IPAddress ip;
    readonly object gate = new();
    Identity? peer;
    Request? request;
    volatile TcpClient? connection;
    TcpListener? listener;
    readonly bool passive;
    long cursor;
    readonly int port;
    readonly Action<Identity> save;
    readonly string directory;
    public Link(IPAddress ip,Identity? peer,Action<string,bool> state,Action<Item> arrived,
        Action<Request,byte[]?,string> finished,Action<string> progress,long cursor=0,
        int port=41826,Action<Identity>? save=null,string? directory=null,bool passive=false) {
        this.ip=ip;this.peer=peer;this.state=state;this.arrived=arrived;
        this.finished=finished;this.progress=progress;this.cursor=cursor;this.port=port;this.save=save??Local.Save;
        this.directory=directory??Downloads;this.passive=passive;
    }
    public void Start() => Task.Run(Run);
    public void Fetch(Request req) {
        lock(gate) request=req;
    }
    public void Dispose() {
        lock(gate) stop.Cancel();
        connection?.Dispose();
        try { listener?.Stop(); } catch {}
    }
    void End(Request req,byte[]? image,string message) {
        lock(gate) request=null;
        finished(req,image,message);
    }

    void Run() {
        if (passive) { RunListener(); return; }
        while(!stop.IsCancellationRequested) {
            string reason;
            bool retry=peer!=null;
            try { ConnectOnce(); return; }
            catch(AuthenticationException) {reason="证书不匹配或握手失败，请核对手机地址";retry=false;}
            catch(UnauthorizedAccessException) {reason="手机未授权，请在手机上开启配对";retry=false;}
            catch(CryptographicException) {reason="配对信息保存失败";retry=false;}
            catch(Exception) {reason="暂时连不上，请检查地址和手机服务";}
            if(stop.IsCancellationRequested) break;
            Request? req;
            lock(gate) req=request;
            if(req!=null)End(req,null,"传输中断，请重试");
            state(reason+(retry?" · 正在重连":""),false);
            if(!retry || stop.Token.WaitHandle.WaitOne(3000)) return;
        }
    }

    void ConnectOnce() {
        using var tcp=new TcpClient {NoDelay=true,ReceiveTimeout=12000,SendTimeout=6000};
        connection=tcp;
        try {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            deadline.CancelAfter(5500);
            tcp.ConnectAsync(ip,port,deadline.Token).AsTask().GetAwaiter().GetResult();
            Session(tcp);
        } finally {
            if(ReferenceEquals(connection,tcp))connection=null;
        }
    }

    void RunListener() {
        var host=new TcpListener(IPAddress.Any,port);
        listener=host;
        try {
            host.Start(4);
            state("监听已开启 · 请在手机点「手机主动连电脑」",false);
            while(!stop.IsCancellationRequested) {
                TcpClient tcp;
                try { tcp=host.AcceptTcpClient(); }
                catch when(stop.IsCancellationRequested || !host.Server.IsBound) { break; }
                tcp.NoDelay=true;tcp.ReceiveTimeout=12000;tcp.SendTimeout=6000;
                if(tcp.Client.RemoteEndPoint is IPEndPoint remote && !Local.IsPrivate(remote.Address)) {
                    tcp.Dispose();continue;
                }
                connection=tcp;
                string why="与手机的连接已断开 · 等待手机重连";
                try { Session(tcp); }
                catch(AuthenticationException) {why="证书不匹配或握手失败，请核对手机地址";}
                catch(UnauthorizedAccessException) {why="手机未授权或配对未完成 · 等待重试";}
                catch(CryptographicException) {why="配对记录保存失败";}
                catch(Exception ex) {why="连接中断 · "+ex.GetType().Name;}
                finally {
                    if(ReferenceEquals(connection,tcp))connection=null;
                    try{tcp.Dispose();}catch{}
                }
                Request? req;
                lock(gate) req=request;
                if(req!=null)End(req,null,"传输中断，请重试");
                if(!stop.IsCancellationRequested)state(why,false);
            }
        } catch(Exception ex) {
            if(!stop.IsCancellationRequested)state("监听启动失败："+ex.Message,false);
        }
    }

    static string Read(Stream stream) {
        var b=new StringBuilder();
        while(b.Length<1024) {
            int n=stream.ReadByte();
            if(n==10)return b.ToString();
            if(n<32 || n>126)throw new InvalidDataException();
            b.Append((char)n);
        }
        throw new InvalidDataException();
    }
    static void Write(Stream stream,string msg) {
        stream.Write(Encoding.ASCII.GetBytes(msg+"\n"));
        stream.Flush();
    }
    void Session(TcpClient tcp) {
        string peerLabel=(tcp.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString()??ip.ToString();
        byte[] cert=[];
        using var tls=new SslStream(tcp.GetStream(),false,(_,remote,_,_)=>{
            if(remote==null)return false;
            cert=remote.GetRawCertData();
            return peer==null || peer.Fingerprint==Convert.ToHexString(SHA256.HashData(cert));
        });
        tls.AuthenticateAsClient(new SslClientAuthenticationOptions {
            TargetHost=ip.ToString(),EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
            AllowTlsResume=false,AllowRenegotiation=false
        });
        if(cert.Length==0)throw new AuthenticationException();
        var key=peer?.Token??Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        if(peer==null) {
            byte[] data=[..cert,..Encoding.ASCII.GetBytes(key)];
            string code=Convert.ToHexString(SHA256.HashData(data))[..12];
            state($"请在手机核对并同意   {code[..4]}  {code[4..8]}  {code[8..]}",false);
            tls.ReadTimeout=70000;
            Write(tls,"PAIR "+key);
        } else Write(tls,"AUTH "+key);
        if(Read(tls)!="OK") throw new UnauthorizedAccessException();
        var updated=new Identity(ip.ToString(),Convert.ToHexString(SHA256.HashData(cert)),key);
        lock(gate) {
            if(stop.IsCancellationRequested)return;
            if(updated!=peer)save(updated);
            peer=updated;
        }
        tls.ReadTimeout=22000;
        state("已连接  ·  "+peerLabel+"  ·  加密直传",true);
        while(!stop.IsCancellationRequested) {
            Request? req;
            lock(gate) req=request;
            if(req!=null) { Download(tls,req);continue; }
            Write(tls,"NEXT "+cursor);
            string msg=Read(tls);
            if(msg=="NONE")continue;
            var p=msg.Split(' ');
            if(p.Length!=5 || p[0]!="ITEM" || !long.TryParse(p[1],out long id) || id<=cursor ||
                !int.TryParse(p[4],out int len) || len<0 || len>262144)throw new InvalidDataException();
            var thumb=new byte[len];
            tls.ReadExactly(thumb);
            var item=new Item(id,p[2]=="I",Encoding.UTF8.GetString(Convert.FromBase64String(p[3])),thumb);
            cursor=id;
            arrived(item);
        }
    }

    public static string Downloads => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads","轻递");

    void Download(Stream tls,Request req) {
        Write(tls,(req.Copy?"COPY ":"SAVE ")+req.Item.Id);
        string header=Read(tls);
        if(header.StartsWith("ERR ")) {
            End(req,null,header switch {"ERR IMAGE"=>"无法转换，请下载原图","ERR SIZE"=>"大小未知或文件过大",_=>"文件已过期或无法访问"});
            return;
        }
        if(!header.StartsWith("DATA ") || !long.TryParse(header[5..],out long total) ||
            total<0 || total>(req.Copy?67108864L:2147483648L))throw new InvalidDataException();
        string? temp=null;
        byte[]? image=null;
        try {
            if(req.Copy)image=new byte[(int)total];
            else {
                Directory.CreateDirectory(directory);
                temp=Path.Combine(directory,Guid.NewGuid().ToString("N")+".part");
            }
            using(var file=temp==null?null:new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                byte[] buf=new byte[65536];
                long n=0;
                var watch=Stopwatch.StartNew();
                while(n<total) {
                    int got=tls.Read(buf,0,(int)Math.Min(buf.Length,total-n));
                    if(got==0) throw new EndOfStreamException();
                    if(image!=null)Buffer.BlockCopy(buf,0,image,(int)n,got);else file!.Write(buf,0,got);
                    n+=got;
                    if(watch.ElapsedMilliseconds>=200) {
                        progress($"{(req.Copy?"接收图片":"下载中")}  {n*100/total}%  ·  {total/1048576.0:F1} MB");
                        watch.Restart();
                    }
                }
            }
            if(temp!=null){
                if(!req.Item.Image && OperatingSystem.IsWindows()) File.WriteAllText(temp+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");
                Local.Finish(temp,req.Item.Name,req.Item.Image);
                temp=null;
            }
            End(req,image,"已保存到 下载 / 轻递");
        } finally { if(temp!=null)File.Delete(temp); }
    }
}
