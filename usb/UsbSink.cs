using System.Runtime.InteropServices;
sealed class UsbSink(UsbMic device,int rate):IDisposable{
    readonly PhoneMicDevice.Converter converter=new(rate);
    public void Write(byte[] packet,int size)=>converter.Push(MemoryMarshal.Cast<byte,short>(packet.AsSpan(0,size)),device.Push);
    public void Dispose()=>device.Flush();
}
