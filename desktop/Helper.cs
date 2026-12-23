using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;

namespace QingDi;

static class Helper {
    const string Start="cd /data/local/tmp;apk=$(pm path local.qingdi.app|cut -d: -f2);[ -n \"$apk\" ]||exit;"
        +"grep -qs qingdi /proc/$(cat qingdi.pid 2>/dev/null)/cmdline||echo new;"
        +"unzip -p $apk assets/inbox.sh>qingdi.sh;setsid sh qingdi.sh </dev/null >/dev/null 2>&1 &";
    static DeviceWatcher? watcher;

    public static void Watch(Action started) {
        string adb=Path.Combine(AppContext.BaseDirectory,"adb","adb.exe");
        if(!File.Exists(adb))return;
        watcher=DeviceInformation.CreateWatcher("System.Devices.InterfaceClassGuid:=\"{F72FE0D4-CBCB-407D-8814-9ED673D0DD6B}\" AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True");
        watcher.Added+=async(_,_)=>{try{if(await Run(adb))started();}catch(Exception){}};
        watcher.Updated+=(_,_)=>{};
        watcher.Removed+=(_,_)=>{};
        watcher.Start();
    }

    static async Task<bool> Run(string adb) {
        using var p=Process.Start(new ProcessStartInfo(adb,["-d","wait-for-device","shell",Start]){CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true})!;
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(1));
        try{return (await p.StandardOutput.ReadLineAsync(limit.Token))?.Trim()=="new";}
        catch(OperationCanceledException){p.Kill();return false;}
    }
}
