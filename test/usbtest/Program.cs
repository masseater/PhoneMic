using System.Net.Sockets;
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;
using System.Runtime.InteropServices;
static void Test(bool b){if(!b)throw new Exception("failed");}
using var u=new UsbMic();
var task=u.Listen();
using var c=new TcpClient("127.0.0.1",u.Port){NoDelay=true};
using var s=c.GetStream();
void Put(byte[] a,int off,int val)=>WriteInt32BigEndian(a.AsSpan(off),val);
byte[] Read(int n){var b=new byte[n];s.ReadExactly(b);return b;}
var hello=new byte[40];Put(hello,0,0x1118003);Encoding.ASCII.GetBytes(u.Bus).CopyTo(hello,8);
s.Write(hello);var response=Read(320);Test(ReadInt32BigEndian(response)==0x1110003);
int seq=0;
byte[] Submit(byte[] setup,int size,int n=0){
 byte[] cmd=new byte[48+n*16];
 Put(cmd,0,1);Put(cmd,4,++seq);Put(cmd,8,65537);Put(cmd,12,size>0?1:0);
 Put(cmd,16,n>0?1:0);Put(cmd,24,size);Put(cmd,32,n==0?-1:n);
 setup.CopyTo(cmd,40);
 for(int i=0;i<n;i++){Put(cmd,48+i*16,96*i);Put(cmd,52+i*16,96);}
 s.Write(cmd);var h=Read(48);
 Test(ReadInt32BigEndian(h)==3&&ReadInt32BigEndian(h.AsSpan(4))==seq&&ReadInt32BigEndian(h.AsSpan(20))==0);
 var a=Read(ReadInt32BigEndian(h.AsSpan(24)));
 for(int i=0;i<n;i++)Test(ReadInt32BigEndian(Read(16).AsSpan(8))==96);
 return a;
}
byte[] Desc(int type,int id=0)=>Submit([128,6,(byte)id,(byte)type,0,0,255,0],255);
Test(Desc(1).Length==18);
var config=Desc(2);Test(config.Length==config[2]);
for(int i=0;i<config.Length;i+=config[i])Test(config[i]>1&&i+config[i]<=config.Length);
Test(Encoding.Unicode.GetString(Desc(3,2)[2..])=="PhoneMic");
Submit([1,11,1,0,1,0,0,0],0);
using var sink=new UsbSink(u,44100);
int peaks=0;
for(int k=0;k<20;k++){
 var pcm=Enumerable.Range(0,882).Select(i=>(short)(15000*Math.Sin(2*Math.PI*1000*i/44100))).ToArray();
 sink.Write(MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray(),1764);
 var x=MemoryMarshal.Cast<byte,short>(Submit([],1920,20)).ToArray();
 for(int j=1;j<x.Length;j++)if(x[j]>0&&x[j-1]<=0)peaks++;
}
Test(peaks==380);
sink.Dispose();Test(Submit([],960,10).All(x=>x==0));
Console.WriteLine($"PASS PhoneMic descriptors, 44.1->48 kHz, {peaks} cycles at 1kHz, stop = silence");
