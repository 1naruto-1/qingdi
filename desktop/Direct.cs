using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Windows.Devices.Enumeration;
using Windows.Devices.WiFiDirect;

namespace QingDi;

sealed class Direct : IDisposable {
    readonly Window host;
    readonly Action<string> status;
    readonly Action<string,string> ready;
    readonly WiFiDirectAdvertisementPublisher publisher = new();
    readonly WiFiDirectConnectionListener listener = new();
    readonly DispatcherTimer timer = new(){Interval=TimeSpan.FromSeconds(2)};
    readonly DateTime expiry=DateTime.UtcNow.AddMinutes(5);
    readonly string? wlan=Uplink();
    WiFiDirectDevice? device;
    bool busy, closed;
    int changed;
    public bool Active=>!closed;
    public Direct(Window host,Action<string> status,Action<string,string> ready) {
        this.host=host;this.status=status;this.ready=ready;
        publisher.StatusChanged+=OnStatus;
        listener.ConnectionRequested+=OnRequest;
        publisher.Advertisement.IsAutonomousGroupOwnerEnabled=false;
        publisher.Advertisement.LegacySettings.IsEnabled=false;
        publisher.Advertisement.ListenStateDiscoverability=WiFiDirectAdvertisementListenStateDiscoverability.Normal;
        timer.Tick+=(_,_)=>{
            if(closed)return;
            changed=wlan==Uplink()?0:changed+1;
            if(changed>=2)Stop("WLAN 已变化，直连已停止");
            else if(device==null && !busy && DateTime.UtcNow>expiry)Stop("发现已到期，可再开启");
        };
    }
    public void Start() {
        if(wlan==null){Stop("请先连接 WLAN");return;}
        if(NetworkInterface.GetAllNetworkInterfaces().Any(n=>n.OperationalStatus==OperationalStatus.Up && n.Description.Contains("Wi-Fi Direct"))){
            Stop("已有直连网络，请填手机地址或先关闭其他直连工具");return;
        }
        publisher.Start();
        timer.Start();
    }
    static string? Uplink()=>NetworkInterface.GetAllNetworkInterfaces()
        .Where(n=>n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211 && n.OperationalStatus==OperationalStatus.Up &&
               !n.Description.Contains("Wi-Fi Direct"))
        .SelectMany(n=>n.GetIPProperties().UnicastAddresses)
        .FirstOrDefault(a=>a.Address.AddressFamily==AddressFamily.InterNetwork)?.Address.ToString();
    void OnStatus(WiFiDirectAdvertisementPublisher sender,WiFiDirectAdvertisementPublisherStatusChangedEventArgs e) {
        var s=e.Status;
        host.Dispatcher.InvokeAsync(()=>{
            if(closed)return;
            if(s==WiFiDirectAdvertisementPublisherStatus.Aborted)Stop("Windows 无法开启直连，可能已有其他应用占用");
            if(s==WiFiDirectAdvertisementPublisherStatus.Started && !busy && device==null)
                status("手机 WLAN 直连 → "+Environment.MachineName+"  ·  5 分钟内有效");
        });
    }
    void OnRequest(WiFiDirectConnectionListener sender,WiFiDirectConnectionRequestedEventArgs e) {
        var req=e.GetConnectionRequest();
        if(req!=null)host.Dispatcher.InvokeAsync(()=>Offer(req));
    }
    async void Offer(WiFiDirectConnectionRequest req) {
        using(req) {
            if(closed||busy||device!=null)return;
            busy=true;
            try {
                var info=req.DeviceInformation;
                string name=Regex.Replace(info.Name,@"[^\p{L}\p{Nd} ._-]","").Trim();
                if(name.Length>36)name=name[..36];
                if(host.WindowState==WindowState.Minimized)host.WindowState=WindowState.Normal;
                host.Show();host.Activate();
                var time=DateTime.UtcNow;
                if(MessageBox.Show(host,"设备："+name+"\n只在你刚从手机发起邀请时允许。是否建立 WLAN 直连？",
                    "轻递 · 直连请求",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes || closed)return;
                if((DateTime.UtcNow-time).TotalSeconds>50) {status("邀请已过期，请重新邀请");return;}
                status("正在协商直连，请保持校园网连接");
                var paired=!closed && (info.Pairing.IsPaired || await AepPaired(info.Id));
                if(!closed && !paired) {
                    var args=new WiFiDirectConnectionParameters();
                    var kinds=DevicePairingKinds.ConfirmOnly|DevicePairingKinds.DisplayPin|DevicePairingKinds.ProvidePin;
                    var custom=info.Pairing.Custom;
                    void Accept(DeviceInformationCustomPairing _,DevicePairingRequestedEventArgs ev) {
                        using(ev.GetDeferral()){
                            if(closed)return;
                            var kind=ev.PairingKind;
                            if(kind==DevicePairingKinds.ConfirmOnly || kind==DevicePairingKinds.DisplayPin){
                                host.Dispatcher.InvokeAsync(()=>{if(!closed)status("配对协商通过："+kind);});
                                ev.Accept();
                            } else host.Dispatcher.InvokeAsync(()=>{if(!closed)status("手机请求了暂不支持的配对方式："+kind);});
                        }
                    }
                    custom.PairingRequested+=Accept;
                    try {
                        var result=await custom.PairAsync(kinds,DevicePairingProtectionLevel.Default,args);
                        if(result.Status is not (DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired)) {
                            if(!closed)status("未完成直连配对："+result.Status);return;
                        }
                    } finally {custom.PairingRequested-=Accept;}
                }
                if(closed)return;
                var link=await WiFiDirectDevice.FromIdAsync(info.Id);
                if(closed){link?.Dispose();return;}
                if(link==null){status("Windows 未返回直连设备");return;}
                device=link;
                link.ConnectionStatusChanged+=OnChanged;
                status("直连建立中 · 正在获取手机地址");
                for(int i=0;i<14&&!closed&&device!=null;i++){
                    await Task.Delay(550);
                    if(closed||device==null)return;
                    string? addr=device.GetConnectionEndpointPairs().Select(p=>p.RemoteHostName?.CanonicalName)
                        .FirstOrDefault(s=>IPAddress.TryParse(s,out var ip)&&Local.IsPrivate(ip));
                    if(addr!=null) {
                        string? local=device.GetConnectionEndpointPairs().Select(p=>p.LocalHostName?.CanonicalName)
                            .FirstOrDefault(x=>IPAddress.TryParse(x,out var ip)&&Local.IsPrivate(ip));
                        status("WLAN 直连已建立  ·  本机 "+(local??"192.168.137.1"));
                        ready(local??"192.168.137.1",addr);return;
                    }
                }
                if(!closed&&device!=null)status("请在手机打开轻递，填写显示的直连地址");
            } catch(Exception ex) {if(!closed)status($"直连失败 · 0x{ex.HResult:X8}");}
            finally {busy=false;}
        }
    }
    static async Task<bool> AepPaired(string id) {
        try {
            const string addrKey="System.Devices.Aep.DeviceAddress";
            var info=await DeviceInformation.CreateFromIdAsync(id,new[]{addrKey});
            if(info==null || !info.Properties.TryGetValue(addrKey,out object? raw) || raw is not string addr || string.IsNullOrWhiteSpace(addr))return false;
            var devices=await DeviceInformation.FindAllAsync("System.Devices.Aep.DeviceAddress:=\""+addr+"\"",null,DeviceInformationKind.Device);
            return devices.Count>0;
        } catch {return false;}
    }
    void OnChanged(WiFiDirectDevice d,object e) {
        host.Dispatcher.InvokeAsync(()=>{
            if(!closed && device!=null && device.ConnectionStatus!=WiFiDirectConnectionStatus.Connected)
                Stop("WLAN 直连已结束");
        });
    }
    void Stop(string why){Dispose();status(why);}
    public void Dispose(){
        if(closed)return;
        closed=true;timer.Stop();
        publisher.StatusChanged-=OnStatus;
        listener.ConnectionRequested-=OnRequest;
        if(device!=null){device.ConnectionStatusChanged-=OnChanged;device.Dispose();device=null;}
        if(publisher.Status==WiFiDirectAdvertisementPublisherStatus.Started)publisher.Stop();
    }
}
