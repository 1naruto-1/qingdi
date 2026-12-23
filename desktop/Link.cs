using System;
using System.IO;
using System.Linq;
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

record Identity(string Fingerprint,string Token);
record Item(long Id,char Kind,string Name,long Size,IPEndPoint[] Lan,byte[] Thumb) {
    public bool Image=>Kind=='I';
}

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
    public static string FileLabel(string name) {
        foreach(char c in Path.GetInvalidFileNameChars()) name=name.Replace(c,'_');
        name=name.Replace("\u202e","").Replace("\u202d","").Trim(' ','.');
        if(string.IsNullOrWhiteSpace(name)) name="file";
        if(name.Length>148) name=name[..104]+name[^40..];
        return name;
    }
    public static string Finish(string temp,string name) {
        string dir=Path.GetDirectoryName(temp)!;
        name=FileLabel(name);
        string stem=Path.GetFileNameWithoutExtension(name), ext=Path.GetExtension(name);
        if(System.Text.RegularExpressions.Regex.IsMatch(stem,@"^(CON|NUL|AUX|PRN|COM[0-9]|LPT[0-9])($|[. ])",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            stem="_"+stem;
        for(int i=0;i<10000;i++){
            string dest=Path.Combine(dir,stem+(i==0?"":$" ({i})")+ext);
            try { File.Move(temp,dest);return dest; } catch(IOException) when(File.Exists(dest)) {}
        }
        throw new IOException();
    }
    public static string Size(long bytes)=>bytes<1048576?$"{Math.Max(1,bytes/1024)} KB":$"{bytes/1048576.0:F1} MB";
}

sealed class Download {
    readonly Stream file;
    readonly Action<long,long> progress;
    readonly TaskCompletionSource done=new(TaskCreationOptions.RunContinuationsAsynchronously);
    long total=-1,got,shown;
    public Download(Stream file,Action<long,long> progress){this.file=file;this.progress=progress;}
    public Task Done=>done.Task;
    public long Got=>got;
    public void Begin(long size){total=size;if(size==0)done.TrySetResult();}
    public void Add(byte[] part) {
        if(done.Task.IsCompleted)return;
        if(got+part.Length>total){Fail("传输数据异常");return;}
        file.Write(part);
        got+=part.Length;
        if(Environment.TickCount64-shown>=100||got==total){shown=Environment.TickCount64;progress(got,total);}
        if(got==total)done.TrySetResult();
    }
    public void Fail(string reason)=>Fail(new IOException(reason));
    public void Fail(IOException reason)=>done.TrySetException(reason);
}

sealed class Link(Identity? peer,Action<Identity> save,Action<string,bool> state,Func<string,Task<bool>> confirm,Action<Item> arrived) {
    readonly SemaphoreSlim fetching=new(1,1);
    volatile SslStream? channel;
    volatile Download? current;
    long cursor;
    Identity? peer=peer;
    public bool Paired=>peer!=null;
    public void Forget(){peer=null;cursor=0;channel?.Dispose();}

    static async Task<string> Read(Stream s,CancellationToken stop) {
        var b=new StringBuilder();
        var one=new byte[1];
        while(b.Length<2048) {
            await s.ReadExactlyAsync(one,stop);
            if(one[0]==10)return b.ToString();
            if(one[0]<32||one[0]>126)break;
            b.Append((char)one[0]);
        }
        throw new InvalidDataException();
    }
    static async Task<byte[]> Bytes(Stream s,int length,int limit,CancellationToken stop) {
        if(length<0||length>limit)throw new InvalidDataException();
        var data=new byte[length];
        await s.ReadExactlyAsync(data,stop);
        return data;
    }
    static ValueTask Write(Stream s,string line,CancellationToken stop)=>s.WriteAsync(Encoding.ASCII.GetBytes(line+"\n"),stop);

    async Task<(SslStream,byte[])> Secure(Stream raw,CancellationToken stop) {
        byte[] cert=[];
        var known=peer;
        var tls=new SslStream(raw,false,(_,remote,_,_)=>{
            cert=remote?.GetRawCertData()??[];
            return cert.Length>0&&(known==null||known.Fingerprint==Convert.ToHexString(SHA256.HashData(cert)));
        });
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(15000);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
            TargetHost="QingDi",EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,AllowRenegotiation=false
        },limit.Token);
        return (tls,cert);
    }

    public async Task Run(Stream raw,string phone,CancellationToken stop) {
        SslStream? tls=null;
        try {
            (tls,var cert)=await Secure(raw,stop);
            if(peer!=null) {
                await Write(tls,"AUTH "+peer.Token,stop);
                if(await Read(tls,stop)!="OK")await Pair(tls,cert,stop);
            } else await Pair(tls,cert,stop);
            channel?.Dispose();
            channel=tls;
            state(phone,true);
            await Write(tls,"FROM "+cursor,stop);
            await Pump(tls,()=>current,stop);
        } catch(AuthenticationException) {state("拒绝了一台未配对的手机",channel!=null);}
        catch(UnauthorizedAccessException) {state("配对未完成",channel!=null);}
        catch(Exception) {}
        finally {
            tls?.Dispose();
            if(channel==tls) {
                channel=null;
                current?.Fail("连接中断，请重试");
                if(tls!=null)state("",false);
            }
        }
    }

    async Task Pair(SslStream tls,byte[] cert,CancellationToken stop) {
        string token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        byte[] proof=[..cert,..Encoding.ASCII.GetBytes(token)];
        string code=Convert.ToHexString(SHA256.HashData(proof))[..12];
        await Write(tls,"PAIR "+token,stop);
        var reply=Read(tls,stop);
        var accepted=confirm($"{code[..4]}  {code[4..8]}  {code[8..]}");
        if(await Task.WhenAny(reply,accepted)==reply&&(!reply.IsCompletedSuccessfully||reply.Result!="OK")
            ||!await accepted||await reply!="OK")throw new UnauthorizedAccessException();
        peer=new Identity(Convert.ToHexString(SHA256.HashData(cert)),token);
        save(peer);
    }

    async Task Pump(Stream tls,Func<Download?> target,CancellationToken stop) {
        while(true) {
            var p=(await Read(tls,stop)).Split(' ');
            switch(p[0]) {
                case "ITEM":
                    long id=long.Parse(p[1]);
                    var lan=p[5].Split(',').Select(x=>IPEndPoint.TryParse(x,out var ip)&&Local.IsPrivate(ip.Address)?ip:null).OfType<IPEndPoint>().ToArray();
                    var thumb=await Bytes(tls,int.Parse(p[6]),262144,stop);
                    if(id<=cursor)break;
                    cursor=id;
                    arrived(new Item(id,p[2][0],Encoding.UTF8.GetString(Convert.FromBase64String(p[3])),long.Parse(p[4]),lan,thumb));
                    break;
                case "DATA":target()?.Begin(long.Parse(p[1]));break;
                case "PART":
                    var part=await Bytes(tls,int.Parse(p[1]),16384,stop);
                    target()?.Add(part);
                    break;
                case "ERR":target()?.Fail(p[1] switch {"GONE"=>new FileNotFoundException("文件已不在手机上"),"SIZE"=>new IOException("无法读取文件大小"),_=>new IOException("手机读取文件失败")});break;
                default:throw new InvalidDataException();
            }
            if(target() is {Done.IsCompleted:true}&&tls!=channel)return;
        }
    }

    public async Task Fetch(Item item,string mode,Stream file,Action<long,long> progress,CancellationToken stop) {
        await fetching.WaitAsync(stop);
        try {
            string request=mode+" "+item.Id;
            foreach(var ip in item.Lan)
                if(await Direct(ip,request,file,progress,stop))return;
            for(int i=0;channel==null&&i<100;i++)await Task.Delay(100,stop);
            var tls=channel??throw new IOException("手机未连接");
            var job=current=new Download(file,progress);
            await Write(tls,request,stop);
            for(long before=-1;!job.Done.IsCompleted;) {
                await Task.WhenAny(job.Done,Task.Delay(20000,stop));
                if(stop.IsCancellationRequested){tls.Dispose();stop.ThrowIfCancellationRequested();}
                if(!job.Done.IsCompleted&&job.Got==before){job.Fail("传输超时，请重试");tls.Dispose();}
                before=job.Got;
            }
            await job.Done;
        } finally {current=null;fetching.Release();}
    }

    async Task<bool> Direct(IPEndPoint ip,string request,Stream file,Action<long,long> progress,CancellationToken stop) {
        var known=peer;
        if(known==null)return false;
        using var tcp=new TcpClient{NoDelay=true};
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        try {
            limit.CancelAfter(500);
            await tcp.ConnectAsync(ip,limit.Token);
            limit.CancelAfter(20000);
            var (tls,_)=await Secure(tcp.GetStream(),limit.Token);
            using(tls) {
                await Write(tls,"AUTH "+known.Token,limit.Token);
                if(await Read(tls,limit.Token)!="OK")return false;
                var job=new Download(file,(got,total)=>{limit.CancelAfter(20000);progress(got,total);});
                await Write(tls,request,limit.Token);
                await Pump(tls,()=>job,limit.Token);
                await job.Done;
                return true;
            }
        } catch(Exception) when(!stop.IsCancellationRequested) {
            file.SetLength(0);
            return false;
        }
    }
}
