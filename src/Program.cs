using QRCoder;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;

class Receiver : Form
{
    readonly string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
    readonly Label status = new(), hint = new();
    readonly PictureBox qr = new();
    readonly ProgressBar meter = new();
    readonly Button copy = new();
    readonly System.Windows.Forms.Timer tick = new(){ Interval=75 };
    Process? tunnel;
    WebApplication? app;
    string url="";
    volatile string state="接続を準備中…";
    volatile int level;
    int busy;
#if USB_MIC
    readonly UsbMic usb=new();
#endif

    [STAThread] static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var mutex=new Mutex(true,@"Local\PhoneMicReceiver",out bool first);
        if(!first){MessageBox.Show("PhoneMic は起動中です。");return;}
        Application.Run(new Receiver());
    }
    Receiver()
    {
        Text="PhoneMic  /  Windows";
        AutoScaleMode=AutoScaleMode.Dpi;
        AutoScaleDimensions=new SizeF(96,96);
        ClientSize=new Size(416,575);
        StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedSingle;
        MaximizeBox=false;
        BackColor=Color.FromArgb(17,26,41);
        ForeColor=Color.White;
        void Add(Control c,int y,int h,string title,float size){
            c.SetBounds(24,y,368,h);
            c.Text=title;
            c.Font=new Font("Yu Gothic UI",size,FontStyle.Bold);
            if(c is Label l)l.TextAlign=ContentAlignment.MiddleCenter;
            Controls.Add(c);
        }
        Add(new Label(),14,42,"PhoneMic",21);
        Add(status,58,32,state,12);
        status.ForeColor=Color.Aquamarine;
        Add(meter,98,8,"",9);
        Add(qr,120,232,"",9);
        qr.SizeMode=PictureBoxSizeMode.Zoom;
        Add(hint,360,59,"iPhone の Tailscale をオンにして\nQR を開き「マイクを使う」をタップ",11);
        Add(copy,428,40,"接続リンクをコピー",11);
        copy.BackColor=Color.FromArgb(40,58,81);
        copy.FlatStyle=FlatStyle.Flat;
        copy.FlatAppearance.BorderSize=0;
        copy.Enabled=false;
        copy.Click+=(_,_)=>{try{Clipboard.SetText(url);copy.Text="コピーしました";}catch{copy.Text="もう一度コピー";}};
        Add(new Label(){ForeColor=Color.LightSteelBlue},481,28,"通話アプリのマイクに指定",10);
        Add(new Label(),509,39,"マイク (PhoneMic)",15);
        tick.Tick+=(_,_)=>{status.Text=state;meter.Value=level;};
        tick.Start();
        Shown+=async (_,_)=>{
            try{await StartReceiver();}
            catch(Exception e){state="起動できませんでした";hint.Text=e.Message;Shutdown();}
        };
        FormClosed+=(_,_)=>Shutdown();
    }
    void Shutdown(){
        try{if(tunnel is {HasExited:false})tunnel.Kill();}catch{}
#if USB_MIC
        usb.Dispose();
#endif
        app?.Lifetime.StopApplication();
    }
    static string Asset(string name){
        using var reader=new StreamReader(typeof(Receiver).Assembly.GetManifestResourceStream("PhoneMic."+name)!);
        return reader.ReadToEnd();
    }
    static Process Run(string args){
        return Process.Start(new ProcessStartInfo("tailscale.exe",args){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
        })!;
    }
    async Task StartReceiver(){
#if USB_MIC
        if(!File.Exists(UsbMic.Exe)){
            state="USBip のセットアップ待ち";
            hint.Text="セットアップ完了後に自動で接続します";
            while(!File.Exists(UsbMic.Exe)){
                await Task.Delay(1500);
                if(IsDisposed)return;
            }
            for(int i=0;i<60 && !File.Exists(Path.Combine(Environment.SystemDirectory,"drivers","usbip2_ude.sys"));i++){
                if(IsDisposed)return;
                if(!Process.GetProcessesByName("USBip-0.9.8.1-x64").Any())break;
                await Task.Delay(1000);
            }
            await Task.Delay(3000);
            if(IsDisposed)return;
            hint.Text="iPhone の Tailscale をオンにして\nQR を開き「マイクを使う」をタップ";
        }
        state="USB マイク接続中…";
        await usb.Connect(()=>{state="USB マイク切断";hint.Text="PhoneMic を開き直してください";Shutdown();});
        if(IsDisposed)return;
        state="接続を準備中…";
#else
        if(PhoneMicDevice.Find()==null)throw new Exception("PhoneMic ドライバーが未導入です。");
#endif
        using var check=Run("status --json");
        var json=await check.StandardOutput.ReadToEndAsync();
        using var doc=JsonDocument.Parse(json);
        var root=doc.RootElement;
        if(root.GetProperty("BackendState").GetString()!="Running")throw new Exception("PC の Tailscale をオンにして再起動してください");
        var name=root.GetProperty("CertDomains")[0].GetString();
        string origin=$"https://{name}:8443";
        url=origin+"/#"+key;
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ContentRootPath=AppContext.BaseDirectory});
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        app=builder.Build();
        app.UseWebSockets();
        app.Use(async (ctx,next)=>{ctx.Response.Headers.CacheControl="no-store";await next();});
        string html=Asset("phone.html"),js=Asset("processor.js");
        app.MapGet("/",()=>Results.Content(html,"text/html; charset=utf-8"));
        app.MapGet("/processor.js",()=>Results.Content(js,"text/javascript"));
        app.MapPost("/mic-status/{code}",(HttpContext ctx,string code)=>{
            if(ctx.Request.Headers["X-PhoneMic"].ToString()!=key || ctx.Request.Headers.Origin.ToString()!=origin)return Results.StatusCode(403);
            if(Volatile.Read(ref busy)==0)state=code switch{
                "open"=>"接続済み • マイク操作待ち",
                "requested"=>"マイク許可を要求中",
                "waiting"=>"ブラウザーの応答待ち",
                "granted"=>"マイク取得済み • 送信待ち",
                "unsupported"=>"この画面ではマイク非対応",
                "NotAllowedError"=>"マイク拒否 • NotAllowedError",
                "NotFoundError"=>"マイク未検出",
                "NotReadableError"=>"マイクを使用できません",
                "SecurityError"=>"マイク制限 • SecurityError",
                "AbortError"=>"マイク要求が中断されました",
                "error"=>"マイク取得エラー",
                _=>state
            };
            return Results.NoContent();
        });
        app.MapGet("/audio",async (HttpContext ctx)=>{
            if(!ctx.WebSockets.IsWebSocketRequest || ctx.Request.Headers.Origin.ToString()!=origin ||
               !ctx.WebSockets.WebSocketRequestedProtocols.Contains(key)){
                ctx.Response.StatusCode=403;return;
            }
            using var ws=await ctx.WebSockets.AcceptWebSocketAsync(key);
            if(Interlocked.Exchange(ref busy,1)!=0){
                await ws.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation,"busy",CancellationToken.None);return;
            }
            try{
                int rate=int.Parse(ctx.Request.Query["rate"].ToString());
                if(rate<8000||rate>96000)throw new Exception();
#if USB_MIC
                using var output=new UsbSink(usb,rate);
#else
                using var output=new PhoneMicDevice(rate);
#endif
                state="接続中  •  音声待ち";
                await ws.SendAsync("ready"u8.ToArray(),WebSocketMessageType.Text,true,ctx.RequestAborted);
                byte[] data=new byte[8192];

                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                while(ws.State==WebSocketState.Open){
                    timeout.CancelAfter(8000);
                    var msg=await ws.ReceiveAsync(new ArraySegment<byte>(data),timeout.Token);
                    if(msg.MessageType==WebSocketMessageType.Close){
                        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"",timeout.Token);break;
                    }
                    if(!msg.EndOfMessage||msg.Count%2!=0||msg.MessageType!=WebSocketMessageType.Binary)break;
                    int peak=0;
                    for(int i=0;i<msg.Count;i+=2)peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(data,i)));
                    level=Math.Min(100,peak/160);
                    output.Write(data,msg.Count);
                    state="受信中  •  PhoneMic";
                }
            }catch(Exception e) when(e is OperationCanceledException or WebSocketException){}
            catch{state="PhoneMic ドライバー接続エラー";}
            finally{
                if(!state.StartsWith("PhoneMic"))state="iPhone の接続待ち";
                level=0;Interlocked.Exchange(ref busy,0);
            }
        });
        await app.StartAsync();
        if(IsDisposed || Disposing)return;
        tunnel=Run("serve --https=8443 "+app.Urls.Single());
        tunnel.BeginOutputReadLine();tunnel.BeginErrorReadLine();
        using var client=new HttpClient(){Timeout=TimeSpan.FromSeconds(5)};
        for(int i=0;i<16;i++){
            if(IsDisposed || Disposing)return;
            if(tunnel.HasExited)break;
            if(i==3)state="HTTPS 接続を確認中…";
            try{if(await client.GetStringAsync(origin+"/")==html){
                using var code=QRCodeGenerator.GenerateQrCode(url,QRCodeGenerator.ECCLevel.M);
                using var png=new PngByteQRCode(code);
                using var stream=new MemoryStream(png.GetGraphic(10));
                qr.Image=new Bitmap(stream);
                copy.Enabled=true;state="iPhone の接続待ち";
                await tunnel.WaitForExitAsync();
                if(!IsDisposed){state="接続が切れました";hint.Text="PhoneMic を再起動してください";}
                return;
            }}catch(HttpRequestException){}catch(TaskCanceledException){}
            await Task.Delay(800);
        }
        throw new Exception("Tailscale Serve と HTTPS、ポート 8443 を確認してください");
    }
}
