using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;

sealed class PhoneMicDevice : IDisposable
{
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
    static extern uint CM_Get_Device_Interface_List_SizeW(out uint len,ref Guid cls,string? instance,uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
    static extern uint CM_Get_Device_Interface_ListW(ref Guid cls,string? instance,[Out] char[] list,uint len,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr sa,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle handle,uint ioctl,ref Property property,uint size,[In,Out] short[] pcm,uint bytes,out uint returned,IntPtr overlapped);
    [StructLayout(LayoutKind.Sequential)]
    struct Property { public Guid Set; public uint Id,Flags; }
    readonly SafeFileHandle handle;
    readonly Converter convert;
    public static string? Find(){
        Guid cls=new("65e8773d-8f56-11d0-a3b9-00a0c9223196");
        if(CM_Get_Device_Interface_List_SizeW(out uint n,ref cls,null,0)!=0||n<2)return null;
        char[] paths=new char[n];
        if(CM_Get_Device_Interface_ListW(ref cls,null,paths,n,0)!=0)return null;
        return new string(paths).Split('\0').FirstOrDefault(p=>p.EndsWith(@"\WavePhoneMic",StringComparison.OrdinalIgnoreCase));
    }
    public PhoneMicDevice(int rate){
        var path=Find()??throw new IOException("PhoneMic driver missing");
        handle=CreateFileW(path,0xc0000000,3,IntPtr.Zero,3,0,IntPtr.Zero);
        if(handle.IsInvalid)throw new Win32Exception();
        convert=new Converter(rate);
        try{Send(2,new short[1]);}catch{handle.Dispose();throw;}
    }
    void Send(uint id,short[] values){
        Property p=new(){Set=new Guid("9217bb42-613b-4aa4-91b1-17f45ce945a0"),Id=id,Flags=2};
        if(!DeviceIoControl(handle,0x2F0003,ref p,24,values,(uint)values.Length*2,out _,IntPtr.Zero))
            throw new Win32Exception();
    }
    public void Write(byte[] data,int length)=>convert.Push(MemoryMarshal.Cast<byte,short>(data.AsSpan(0,length)),b=>Send(1,b));
    public void Dispose(){
        try{Send(2,new short[1]);}catch(Win32Exception){}finally{handle.Dispose();}
    }
    internal sealed class Converter(int rate)
    {
        readonly short[] block=new short[480];
        int phase,index;
        short previous;
        bool first=true;
        public void Push(ReadOnlySpan<short> input,Action<short[]> emit){
            foreach(short value in input){
                if(first){previous=value;first=false;}
                while(phase<48000){
                    block[index++]=(short)(previous+((long)value-previous)*phase/48000);
                    phase+=rate;
                    if(index==block.Length){index=0;emit(block);}
                }
                phase-=48000; previous=value;
            }
        }
    }
}
