using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Radios;
using Windows.Networking.Sockets;

namespace QingDi;

sealed class Duplex(StreamSocket socket) : Stream {
    readonly Stream input=socket.InputStream.AsStreamForRead(32768),output=socket.OutputStream.AsStreamForWrite(0);
    public override bool CanRead=>true;
    public override bool CanWrite=>true;
    public override bool CanSeek=>false;
    public override long Length=>throw new NotSupportedException();
    public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override int Read(byte[] b,int offset,int count)=>input.Read(b,offset,count);
    public override void Write(byte[] b,int offset,int count)=>output.Write(b,offset,count);
    public override void Flush()=>output.Flush();
    public override ValueTask<int> ReadAsync(Memory<byte> b,CancellationToken stop=default)=>input.ReadAsync(b,stop);
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> b,CancellationToken stop=default) {
        await output.WriteAsync(b,stop);
        await output.FlushAsync(stop);
    }
    public override Task FlushAsync(CancellationToken stop)=>output.FlushAsync(stop);
    protected override void Dispose(bool disposing){if(disposing)socket.Dispose();}
}

static class Bluetooth {
    static readonly RfcommServiceId Service=RfcommServiceId.FromUuid(Guid.Parse("7a1c5b52-6d0e-4d5e-9b1a-51d1c0de4182"));

    static async Task<string> Name(StreamSocket socket) {
        try {
            using var device=await BluetoothDevice.FromHostNameAsync(socket.Information.RemoteHostName);
            return device.Name;
        } catch{return "";}
    }

    public static async Task Serve(Func<Stream,string,Task> session,Func<bool> discoverable,Action<string> problem,CancellationToken stop) {
        while(!stop.IsCancellationRequested) {
            var changed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Resumed(object s,PowerModeChangedEventArgs e){if(e.Mode==PowerModes.Resume)changed.TrySetResult();}
            void Switched(Radio r,object _)=>changed.TrySetResult();
            Radio? radio=null;
            RfcommServiceProvider? provider=null;
            SystemEvents.PowerModeChanged+=Resumed;
            try {
                var adapter=await BluetoothAdapter.GetDefaultAsync();
                radio=adapter==null?null:await adapter.GetRadioAsync();
                if(radio==null)problem("这台电脑没有可用的蓝牙");
                else {
                    radio.StateChanged+=Switched;
                    if(radio.State!=RadioState.On)problem("请打开电脑蓝牙");
                    else {
                        provider=await RfcommServiceProvider.CreateAsync(Service);
                        using var listener=new StreamSocketListener();
                        listener.ConnectionReceived+=async(_,e)=>{
                            try {
                                using var stream=new Duplex(e.Socket);
                                await session(stream,await Name(e.Socket));
                            } catch(Exception){changed.TrySetResult();}
                        };
                        await listener.BindServiceNameAsync(provider.ServiceId.AsString(),SocketProtectionLevel.PlainSocket);
                        provider.StartAdvertising(listener,discoverable());
                        problem("");
                        await changed.Task.WaitAsync(stop);
                    }
                }
            } catch(OperationCanceledException) {}
            catch(Exception) {problem("蓝牙暂时不可用，正在重试");}
            finally {
                SystemEvents.PowerModeChanged-=Resumed;
                if(radio!=null)radio.StateChanged-=Switched;
                try{provider?.StopAdvertising();}catch{}
            }
            await Task.WhenAny(changed.Task,Task.Delay(5000,stop));
        }
    }
}
