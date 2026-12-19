using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Security.Cryptography;

namespace DiskRescue{
    internal sealed class MemoryTarget:ICloneTarget{
        public byte[] Bytes;public bool Corrupt,FailWrite,FailFlush;public int Writes;public long FirstWrite=-1;
        public long Length{get{return Bytes.Length;}}public int Sector{get;private set;}
        public MemoryTarget(int length,int sector=512){Bytes=Enumerable.Repeat((byte)0xA5,length).ToArray();Sector=sector;}
        public void WriteAt(long at,byte[] b,int count){if(FailWrite)throw new IOException("Injected write error");if(Writes==0)FirstWrite=at;Writes++;Buffer.BlockCopy(b,0,Bytes,checked((int)at),count);}
        public void ReadAt(long at,byte[] b,int count){Buffer.BlockCopy(Bytes,checked((int)at),b,0,count);if(Corrupt)b[0]^=1;}
        public void Flush(){if(FailFlush)throw new IOException("Injected final flush failure");}
        public void Dispose(){}
    }
    internal static class DirectTests{
        const int S=512,MB=1024*1024;
        static void Require(bool yes,string msg){if(!yes)throw new Exception("FAIL: "+msg);Console.WriteLine("PASS: "+msg);}
        static bool Blocked(Action run){try{run();return false;}catch(IOException){return true;}}
        static void W32(byte[] b,int at,uint x){Buffer.BlockCopy(BitConverter.GetBytes(x),0,b,at,4);}
        static void W64(byte[] b,int at,ulong x){Buffer.BlockCopy(BitConverter.GetBytes(x),0,b,at,8);}
        static uint U32(byte[] b,int at){return BitConverter.ToUInt32(b,at);}
        static ulong U64(byte[] b,int at){return BitConverter.ToUInt64(b,at);}
        static byte[] Digest(byte[] b){using(var h=SHA256.Create())return h.ComputeHash(b);}
        static DirectDiskInfo Info(int disk,string id,long length=8*MB,int sector=512){return new DirectDiskInfo{Number=disk,Identity=id,Length=length,Sector=sector,Offline=true};}
        static byte[] Header(ulong my,ulong alt,ulong last,ulong array,byte[] guid,uint crc,int sector){
            var h=new byte[sector];Buffer.BlockCopy(Encoding.ASCII.GetBytes("EFI PART"),0,h,0,8);W32(h,8,0x10000);W32(h,12,92);W64(h,24,my);W64(h,32,alt);W64(h,40,34);W64(h,48,last);Buffer.BlockCopy(guid,0,h,56,16);W64(h,72,array);W32(h,80,128);W32(h,84,128);W32(h,88,crc);W32(h,16,GptCloneLayout.CRC(h,92));return h;
        }
        static byte[] Gpt(int length){
            byte[] bytes=new byte[length];ulong last=(ulong)(length/S-1),backup=last-32;
            bytes[510]=0x55;bytes[511]=0xaa;bytes[450]=0xee;W32(bytes,454,1);W32(bytes,458,(uint)last);
            var guid=Guid.NewGuid().ToByteArray();var part=new byte[16384];
            Buffer.BlockCopy(new Guid("C12A7328-F81F-11D2-BA4B-00A0C93EC93B").ToByteArray(),0,part,0,16);
            Buffer.BlockCopy(Guid.NewGuid().ToByteArray(),0,part,16,16);W64(part,32,2048);W64(part,40,4095);
            Buffer.BlockCopy(new Guid("EBD0A0A2-B9E5-4433-87C0-68B6B72699C7").ToByteArray(),0,part,128,16);Buffer.BlockCopy(Guid.NewGuid().ToByteArray(),0,part,144,16);W64(part,160,4096);W64(part,168,last-33);
            uint crc=GptCloneLayout.CRC(part,part.Length);
            Buffer.BlockCopy(Header(1,last,backup-1,2,guid,crc,S),0,bytes,S,S);
            Buffer.BlockCopy(part,0,bytes,2*S,part.Length);
            Buffer.BlockCopy(part,0,bytes,(int)backup*S,part.Length);
            Buffer.BlockCopy(Header(last,1,backup-1,backup,guid,crc,S),0,bytes,(int)last*S,S);
            for(int i=2048*S;i<4096*S;i++)bytes[i]=(byte)(i%251);
            for(int i=4096*S;i<(int)backup*S;i++)bytes[i]=(byte)(i%197);
            return bytes;
        }
        static bool CheckHeader(byte[] bytes,int lba,int other,int expectedLast){
            var h=bytes.Skip(lba*S).Take(S).ToArray();uint crc=U32(h,16);W32(h,16,0);return Encoding.ASCII.GetString(h,0,8)=="EFI PART"&&U64(h,24)==(ulong)lba&&U64(h,32)==(ulong)other&&U64(h,48)==(ulong)expectedLast&&crc==GptCloneLayout.CRC(h,92);
        }
        public static void Run(string root){
            var source=Info(1,"source");var target=Info(2,"target");DirectSafety.Validate(source,target);Require(true,"Direct safety accepts two separately identified offline disks");
            Require(Blocked(()=>DirectSafety.Validate(source,Info(1,"other"))),"Direct clone blocks identical disk number");
            Require(Blocked(()=>DirectSafety.Validate(source,Info(2,"source"))),"Direct clone blocks identical hardware identity");
            var t=Info(2,"target");t.Boot=true;Require(Blocked(()=>DirectSafety.Validate(source,t)),"Direct clone blocks boot destination");
            t=Info(2,"target");t.System=true;Require(Blocked(()=>DirectSafety.Validate(source,t)),"Direct clone blocks system destination");
            t=Info(2,"target");t.Offline=false;Require(Blocked(()=>DirectSafety.Validate(source,t)),"Direct clone blocks online destination");
            t=Info(2,"target");t.ReadOnly=true;Require(Blocked(()=>DirectSafety.Validate(source,t)),"Direct clone blocks write-protected target");
            var a=Info(1,"source");a.Offline=false;Require(Blocked(()=>DirectSafety.Validate(a,target)),"Direct clone blocks mounted/online source");
            a=Info(1,"source");a.Boot=true;Require(Blocked(()=>DirectSafety.Validate(a,target)),"Direct clone blocks active Windows source");
            Require(Blocked(()=>DirectSafety.Validate(source,Info(2,"target",8*MB-512))),"Direct clone rejects a smaller target");
            Require(Blocked(()=>DirectSafety.Validate(source,Info(2,"target",8*MB,4096))),"Direct clone rejects sector-size mismatch");
            Require(Blocked(()=>DirectSafety.RequireSame(target,Info(2,"different"))),"Direct clone rejects swapped destination after inspection");
            Require(GptCloneLayout.CRC(Encoding.ASCII.GetBytes("123456789"),9)==0xcbf43926,"GPT CRC32 reference vector");
            byte[] src=Gpt(8*MB);string path=Path.Combine(root,"valid-gpt-clone.img");File.WriteAllBytes(path,src);
            using(var f=new FileSource(path)){
                var plan=GptCloneLayout.Plan(f,src.Length,S);
                using(var m=new MemoryTarget(src.Length)){
                    var r=DirectClone.Run(f,m,plan,true,CancellationToken.None,null,null);
                    Require(r.Complete&&r.Verified&&r.Copied==src.Length&&plan.Patches.Count==0&&Digest(m.Bytes).SequenceEqual(Digest(src)),"Direct same-size full-device clone copies every byte and verifies");
                    Require(m.FirstWrite==4*MB,"Direct clone writes beginning/boot sectors last");
                }
                plan=GptCloneLayout.Plan(f,12*MB,S);int last=12*MB/S-1,old=src.Length/S-1;
                using(var m=new MemoryTarget(12*MB)){
                    var r=DirectClone.Run(f,m,plan,true,CancellationToken.None,null,null);
                    Require(r.Complete&&r.Patches==6&&r.Verified,"Direct larger GPT clone completes relocated layout");
                    Require(CheckHeader(m.Bytes,1,last,last-33)&&CheckHeader(m.Bytes,last,1,last-33),"Both relocated GPT headers have valid CRCs and correct LBAs");
                    Require(U64(m.Bytes,last*S+72)==(ulong)(last-32)&&m.Bytes.Skip((last-32)*S).Take(16384).SequenceEqual(src.Skip(2*S).Take(16384)),"Relocated backup partition array preserves entries and identifiers");
                    Require(m.Bytes.Skip(2048*S).Take((old-32-2048)*S).SequenceEqual(src.Skip(2048*S).Take((old-32-2048)*S)),"Larger GPT clone leaves EFI/data partition bytes unchanged");
                    Require(U32(m.Bytes,458)==(uint)last&&m.Bytes.Skip(old*S).Take(S).All(x=>x==0),"Protective MBR capacity updated and old backup header removed");
                }
                using(var m=new MemoryTarget(src.Length)){int calls=0;var r=DirectClone.Run(f,m,GptCloneLayout.Plan(f,src.Length,S),true,CancellationToken.None,null,null,()=>{if(++calls>=3)throw new IOException("Source became online");});Require(!r.Complete&&r.Wrote&&m.Writes==1&&r.Failure.Contains("became online"),"Direct clone stops if source offline condition changes mid-copy");}
                using(var m=new MemoryTarget(src.Length)){var r=DirectClone.Run(f,m,GptCloneLayout.Plan(f,src.Length,S),false,CancellationToken.None,null,null);Require(r.Complete&&!r.Verified,"Direct clone does not claim verification if disabled");}
                using(var m=new MemoryTarget(src.Length){Corrupt=true}){var r=DirectClone.Run(f,m,GptCloneLayout.Plan(f,src.Length,S),true,CancellationToken.None,null,null);Require(!r.Complete&&r.Wrote&&r.Failure.Contains("verification mismatch"),"Direct clone stops on target readback mismatch");}
                using(var m=new MemoryTarget(src.Length){FailWrite=true}){var r=DirectClone.Run(f,m,GptCloneLayout.Plan(f,src.Length,S),true,CancellationToken.None,null,null);Require(!r.Complete&&r.Wrote&&r.Failure.Contains("write error"),"Direct clone reports destination write failure");}
                using(var m=new MemoryTarget(src.Length){FailFlush=true}){var r=DirectClone.Run(f,m,GptCloneLayout.Plan(f,src.Length,S),true,CancellationToken.None,null,null);Require(!r.Complete&&r.Failure.Contains("flush failure"),"Direct clone never reports success if flush fails");}
                using(var c=new CancellationTokenSource())using(var m=new MemoryTarget(src.Length)){c.Cancel();var r=DirectClone.Run(f,m,GptCloneLayout.Plan(f,src.Length,S),true,c.Token,null,null);Require(!r.Complete&&r.Cancelled&&!r.Wrote&&m.Writes==0,"Precancelled direct clone does not write destination");}
            }
            using(var f=new FaultSource(path,4*MB,512))using(var m=new MemoryTarget(src.Length)){var r=DirectClone.Run(f,m,GptCloneLayout.Plan(f,src.Length,S),true,CancellationToken.None,null,null);Require(!r.Complete&&r.Failure.Contains("Source read failed")&&m.Writes==0,"Direct clone stops on unreadable source instead of inserting zero data");}
            var invalid=(byte[])src.Clone();invalid[S+16]^=1;string invalidPath=Path.Combine(root,"invalid-gpt.img");File.WriteAllBytes(invalidPath,invalid);
            using(var f=new FileSource(invalidPath))Require(Blocked(()=>GptCloneLayout.Plan(f,12*MB,S)),"Larger GPT clone rejects corrupt partition metadata before writing");
            byte[] mbr=new byte[8*MB];mbr[510]=0x55;mbr[511]=0xaa;mbr[450]=7;W32(mbr,454,2048);W32(mbr,458,4096);string mbrPath=Path.Combine(root,"direct-mbr.img");File.WriteAllBytes(mbrPath,mbr);
            using(var f=new FileSource(mbrPath))using(var m=new MemoryTarget(12*MB)){var p=GptCloneLayout.Plan(f,m.Length,S);var r=DirectClone.Run(f,m,p,true,CancellationToken.None,null,null);Require(r.Complete&&m.Bytes.Take(mbr.Length).SequenceEqual(mbr)&&m.Bytes.Skip(m.Bytes.Length-S).All(x=>x==0),"Larger MBR clone preserves original layout and removes stale target GPT header");}
            Require(File.ReadAllBytes(path).SequenceEqual(src),"Direct clone operations leave source bytes unchanged");
        }
    }
}
