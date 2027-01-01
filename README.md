# PhoneMic

iPhone のブラウザーで拾った音を、Windows の通話・録音アプリで使える独立した USB マイクに送ります。Windows 上で確認した録音デバイス名は **PhoneMic (PhoneMic)** です。

## 動作環境

- Windows 11 x64、[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8)
- Windows と iPhone で同じ [Tailscale](https://tailscale.com/download) ネットワークに参加。PC では Tailscale Serve と HTTPS を使用できること。ポート 8443 を使用します。
- Windows に [USBip 0.9.8.1 x64](https://github.com/vadimgrn/usbip-win2/releases/tag/v.0.9.8.1) を標準のインストール先に導入。セットアップで再起動を求められたら、作業を保存して再起動してください。
- iPhone ではマイクと AudioWorklet を使えるブラウザーを使用します。

## ビルドと起動

リポジトリのルートで PowerShell を開いて実行します。

~~~powershell
dotnet publish .\usb\PhoneMic.USB.csproj -c Release -o .\USB-App
.\USB-App\PhoneMic.USB.exe
~~~

1. Windows で PhoneMic を起動したまま、表示された QR コードを iPhone で開きます。
2. 「マイクを使う」をタップし、マイクの使用を許可して「送信開始」を押します。
3. Windows の通話アプリで、入力デバイスに PhoneMic を選びます。
4. 送信中はブラウザーを前面に保ちます。中央のボタンでミュート、下のボタンで接続を終了できます。

QR コードと接続リンクは起動ごとに変わります。接続用の鍵を含むため、スクリーンショットやリンクを公開しないでください。同時に送信できるのは 1 台です。

## 仕組み

iPhone から Tailscale 経由で WebSocket に PCM 音声を送り、PC で 48 kHz、16 bit、モノラルに変換します。PhoneMic がエミュレートする USB Audio Class 1.0 のマイクを、USBip が同じ PC のループバック接続で Windows に接続します。音声ファイルは保存しません。VAC と Steam は不要です。

USB の識別子はローカル試作用です。物理製品向けに割り当てられたものではありません。

## テスト

~~~powershell
dotnet run --project .\test\usbtest\Test.csproj
~~~

ローカルのテストクライアントで USB 記述子、44.1 kHz からの変換、テスト音の転送、停止後の無音を確認します。このテストには USBip や実機の iPhone は不要です。
