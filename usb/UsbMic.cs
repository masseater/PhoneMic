using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

// Full-speed USB Audio Class 1.0. One synchronous isochronous IN packet per ms.
// Local prototype IDs, not assigned for hardware distribution.
sealed class UsbMic : IDisposable {
    static readonly byte[] Device=[18,1,0x10,1,0,0,0,64,0xfe,0xff,0x4d,0x50,0,1,1,2,3,1];
    static readonly byte[] Config=[
        9,2,100,0,2,1,0,0x80,25,
        9,4,0,0,0,1,1,0,0,
        9,0x24,1,0,1,30,0,1,1,
        12,0x24,2,1,1,2,0,1,0,0,0,2,
        9,0x24,3,2,1,1,0,1,0,
        9,4,1,0,0,1,2,0,0,
        9,4,1,1,1,1,2,0,0,
        7,0x24,1,2,1,1,0,
        11,0x24,2,1,1,2,16,1,0x80,0xbb,0,
        9,5,0x81,0x0d,96,0,1,0,0,
        7,0x25,1,0,0,0,0];
    static byte[] Str(string s)=>[(byte)(s.Length*2+2),3,..Encoding.Unicode.GetBytes(s)];
    static byte[]? Descriptor(int key)=>key switch {
        0x100=>Device,0x200=>Config,0x300=>[4,3,9,4],
        0x301=>Str("PhoneMic"),0x302=>Str("PhoneMic"),0x303=>Str("PMIC0001"),_=>null};
    readonly TcpListener server=new(IPAddress.Loopback,0);
    readonly CancellationTokenSource stop=new();
    readonly Queue<byte> pcm=new(9600);
    readonly string bus="1-"+Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(10));
    public string Bus=>bus;
    public int Port=>((IPEndPoint)server.LocalEndpoint).Port;
    long last;
    bool playing;
    public void Push(short[] samples){
        lock(pcm){
            if(Environment.TickCount64-last>160){pcm.Clear();playing=false;}
            last=Environment.TickCount64;
            foreach(byte x in MemoryMarshal.AsBytes(samples.AsSpan()))pcm.Enqueue(x);
            while(pcm.Count>9600)pcm.Dequeue();
            if(pcm.Count>=3840)playing=true;
        }
    }
    public void Flush(){lock(pcm){pcm.Clear();playing=false;}}
    void Fill(Span<byte> data){
        lock(pcm){
            if(Environment.TickCount64-last>160){playing=false;pcm.Clear();}
            for(int i=0;playing&&i<data.Length;i++){
                data[i]=pcm.Dequeue();
                if(pcm.Count==0)playing=false;
            }
        }
    }
    public void Dispose(){stop.Cancel();server.Stop();Flush();}
    public Task Listen(){
        server.Start(1);
        return Task.Run(()=>Serve(stop.Token));
    }
    public static string Exe=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"USBip","usbip.exe");
    public async Task Connect(Action disconnected){
        string exe=Exe;
        if(!File.Exists(exe))throw new Exception("仮想 USB 接続用の USBip が未導入です。");
        var service=Listen();
        using var p=Process.Start(new ProcessStartInfo(exe,"--tcp-port "+Port+" attach --once -r 127.0.0.1 -b "+Bus){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true})!;
        var err=p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(25));
        if(p.ExitCode!=0)throw new Exception("USB 接続失敗 "+await err);
        _=Monitor(service,disconnected);
    }
    async Task Monitor(Task t,Action lost){
        try{await t;}catch(Exception){}
        if(!stop.IsCancellationRequested)lost();
    }
    static void Put(byte[] b,int offset,int v)=>WriteInt32BigEndian(b.AsSpan(offset),v);
    static int Get(byte[] b,int offset)=>ReadInt32BigEndian(b.AsSpan(offset));
    byte[] Import(){
        byte[] r=new byte[320];
        Put(r,0,0x01110003);
        Encoding.ASCII.GetBytes("/local/PhoneMic").CopyTo(r,8);
        Encoding.ASCII.GetBytes(bus).CopyTo(r,264);
        Put(r,296,1);Put(r,300,1);Put(r,304,2);
        Put(r,308,unchecked((int)0xfffe504d));Put(r,312,0x01000000);
        Put(r,316,0x00010102);
        return r;
    }
    byte alt;
    byte[]? Control(byte[] h){
        int type=h[40],request=h[41],value=h[42]+256*h[43],index=h[44]+256*h[45];
        if(type==0x80 && request==6)return Descriptor(value);
        if(type==0x80 && request==8)return [1];
        if(type==0x81 && request==10)return [index==1?alt:(byte)0];
        if(type==1 && request==11 && index==1 && value<=1){alt=(byte)value;return [];}
        if(type==0xa2 && request==0x81 && value==0x100)return [0x80,0xbb,0];
        if(type>=128 && request==0)return [0,0];
        if(type<128 && request is 1 or 3 or 5 or 9)return [];
        return null;
    }
    async Task Serve(CancellationToken token){
        using var client=await server.AcceptTcpClientAsync(token);
        server.Stop();client.NoDelay=true;
        using var stream=client.GetStream();
        byte[] hello=new byte[40];
        await stream.ReadExactlyAsync(hello,token);
        if(Get(hello,0)!=0x01118003||Encoding.ASCII.GetString(hello,8,32).TrimEnd('\0')!=bus)return;
        await stream.WriteAsync(Import(),token);
        var clock=Stopwatch.StartNew();
        long due=0;
        byte[] h=new byte[48];
        while(true){
            await stream.ReadExactlyAsync(h,token);
            int cmd=Get(h,0),seq=Get(h,4),dir=Get(h,12),ep=Get(h,16);
            if(cmd==2){
                var unlink=new byte[48];Put(unlink,0,4);Put(unlink,4,seq);
                await stream.WriteAsync(unlink,token);continue;
            }
            int length=Get(h,24),n=Get(h,32);
            if(cmd!=1||dir is <0 or >1||length is <0 or >65536||n is <-1 or >256)return;
            if(dir==0&&length>0)await stream.ReadExactlyAsync(new byte[length],token);
            int size=0,status=0;
            byte[] response;
            if(n>0){
                if(ep!=1||dir!=1)return;
                byte[] iso=new byte[16*n];
                await stream.ReadExactlyAsync(iso,token);
                for(int i=0;i<iso.Length;i+=16){
                    int offset=Get(iso,i),len=Get(iso,i+4);
                    if(offset<0||len<96||offset>length-len)return;
                    Put(iso,i+8,96);Put(iso,i+12,0);
                }
                size=n*96;
                response=new byte[48+size+iso.Length];
                iso.CopyTo(response,48+size);
                long now=clock.ElapsedMilliseconds;
                if(due==0||due<now-40)due=now;
                due+=n;
                if(due>now)await Task.Delay((int)(due-now),token);
                Fill(response.AsSpan(48,size));
                Put(response,28,Get(h,28));
            }else{
                var value=ep==0?Control(h):null;
                if(value==null)status=-32;
                else size=dir==1?Math.Min(length,Math.Min(value.Length,h[46]+h[47]*256)):length;
                response=new byte[48+(dir==1?size:0)];
                if(dir==1&&size>0)value!.AsSpan(0,size).CopyTo(response.AsSpan(48));
            }
            Put(response,0,3);Put(response,4,seq);Put(response,20,status);
            Put(response,24,size);Put(response,32,n>0?n:-1);
            await stream.WriteAsync(response,token);
        }
    }
}
