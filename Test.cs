using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Security.Cryptography;
using System.Collections.Generic;

namespace DiskRescue {
    internal sealed class FaultSource : Source {
        readonly FileSource inner;readonly long bad,len;
        public FaultSource(string path,long bad,long len){inner=new FileSource(path);Length=inner.Length;Sector=inner.Sector;Label=path;this.bad=bad;this.len=len;}
        public override void ReadAt(long at,byte[] dest,int start,int count){if(at<bad+len&&at+count>bad)throw new IOException("Simulated unreadable region");inner.ReadAt(at,dest,start,count);}
        public override void Dispose(){inner.Dispose();}
    }
    internal static class Test {
        static void U16(byte[] b,int p,ushort n){Buffer.BlockCopy(BitConverter.GetBytes(n),0,b,p,2);}
        static void U32(byte[] b,int p,uint n){Buffer.BlockCopy(BitConverter.GetBytes(n),0,b,p,4);}
        static void U64(byte[] b,int p,ulong n){Buffer.BlockCopy(BitConverter.GetBytes(n),0,b,p,8);}
        static void W(byte[] b,int p,byte[] v){Buffer.BlockCopy(v,0,b,p,v.Length);}
        static void Require(bool ok,string message){if(!ok)throw new Exception("FAIL: "+message);Console.WriteLine("PASS: "+message);}
        static byte[] Resident(uint type,byte[] value,ushort flags=0){
            int len=(24+value.Length+7)/8*8;var b=new byte[len];U32(b,0,type);U32(b,4,(uint)len);U16(b,12,flags);U32(b,16,(uint)value.Length);U16(b,20,24);W(b,24,value);return b;
        }
        static byte[] Name(string name,int parent=5,ushort seq=1){
            var n=Encoding.Unicode.GetBytes(name);var b=new byte[66+n.Length];U64(b,0,((ulong)seq<<48)|(ulong)(uint)parent);b[64]=(byte)name.Length;b[65]=3;W(b,66,n);return Resident(0x30,b);
        }
        static byte[] Nonresident(byte[] runs,ulong clusters,ulong size,ulong initialized,ushort flags=0){
            int length=(64+runs.Length+7)/8*8;var b=new byte[length];U32(b,0,0x80);U32(b,4,(uint)length);b[8]=1;U16(b,12,flags);U64(b,24,clusters-1);U16(b,32,64);U64(b,40,clusters*512);U64(b,48,size);U64(b,56,initialized);W(b,64,runs);return b;
        }
        static byte[] Record(bool active,bool dir,params byte[][] attrs){
            var b=new byte[1024];W(b,0,Encoding.ASCII.GetBytes("FILE"));U16(b,4,48);U16(b,6,3);U16(b,16,1);U16(b,20,56);U16(b,22,(ushort)((active?1:0)|(dir?2:0)));U32(b,28,1024);
            int at=56;foreach(var a in attrs){W(b,at,a);at+=a.Length;}U32(b,at,0xffffffff);U32(b,24,(uint)(at+4));
            U16(b,48,0xa55a);U16(b,50,BitConverter.ToUInt16(b,510));U16(b,52,BitConverter.ToUInt16(b,1022));U16(b,510,0xa55a);U16(b,1022,0xa55a);
            return b;
        }
        static byte[] Fixture(bool gpt,bool mirror){
            var b=new byte[512*512];int start=16*512;
            b[510]=0x55;b[511]=0xaa;
            if(gpt){
                b[450]=0xee;U32(b,454,1);U32(b,458,511);
                W(b,512,Encoding.ASCII.GetBytes("EFI PART"));U64(b,512+72,2);U32(b,512+80,1);U32(b,512+84,128);
                b[1024]=1;U64(b,1024+32,16);U64(b,1024+40,511);
            }else{b[450]=7;U32(b,454,16);U32(b,458,496);}
            W(b,start+3,Encoding.ASCII.GetBytes("NTFS    "));U16(b,start+11,512);b[start+13]=1;U64(b,start+40,496);U64(b,start+48,4);U64(b,start+56,100);b[start+64]=unchecked((byte)-10);b[start+510]=0x55;b[start+511]=0xaa;
            var mft=Record(true,false,Name("$MFT"),Nonresident(new byte[]{0x11,64,4,0},64,32768,32768));
            W(b,start+4*512,mft);W(b,start+100*512,mft);
            if(mirror)b[start+4*512]=0;
            Action<int,byte[]> put=(id,r)=>W(b,start+4*512+id*1024,r);
            put(5,Record(true,true,Name(".")));
            byte[] info=new byte[12];info[8]=3;info[9]=1;U16(info,10,1);put(3,Record(true,false,Name("$Volume"),Resident(0x70,info)));
            put(16,Record(true,true,Name("Music")));
            put(26,Record(true,true,Name("Empty folder")));
            put(27,Record(true,true,Name("Albums",16)));
            put(17,Record(true,false,Name("tiny.txt",16),Resident(0x80,Encoding.UTF8.GetBytes("Recovered text!"))));
            put(18,Record(true,false,Name("fragmented.bin",16),Nonresident(new byte[]{0x21,1,200,0,0x11,1,unchecked((byte)-10),0},2,900,900)));
            for(int i=0;i<512;i++){b[start+200*512+i]=(byte)(i%251);b[start+190*512+i]=(byte)(255-i%251);}
            put(19,Record(true,false,Name("zero.bin"),Nonresident(new byte[]{0x01,2,0},2,800,800,0x8000)));
            put(20,Record(true,false,Name("secret.bin"),Resident(0x80,new byte[]{1,2,3},0x4000)));
            put(21,Record(true,false,Name("external.txt"),Resident(0x20,new byte[1]),Resident(0x80,new byte[]{1})));
            put(22,Record(false,false,Name("deleted.txt"),Resident(0x80,new byte[]{1})));
            var torn=Record(true,false,Name("torn.txt"),Resident(0x80,new byte[]{1}));torn[510]=0;put(23,torn);
            put(24,Record(true,false,Name("..\\CON.txt",99),Resident(0x80,new byte[]{7,8})));
            put(25,Record(true,false,Name("uninitialized.bin"),Nonresident(new byte[]{0x21,1,200,0,0},1,512,10)));
            return b;
        }
        static string Hash(string path){using(var h=SHA256.Create())using(var f=File.OpenRead(path))return Convert.ToBase64String(h.ComputeHash(f));}
        static int Main(string[] args){
            if(args.Length==2&&args[0]=="--demo"){Directory.CreateDirectory(args[1]);File.WriteAllBytes(Path.Combine(args[1],"NTFS-demo.img"),Fixture(false,false));FatTests.Demo(args[1]);return 0;}
            string root=Path.Combine(Path.GetTempPath(),"DiskRescueTest_"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try{
                var f=Path.Combine(root,"test.img");File.WriteAllBytes(f,Fixture(false,false));string before=Hash(f);
                using(var src=new FileSource(f)){
                    var p=Partitions.Find(src,null);Require(p.Count==1&&p[0].Offset==8192,"MBR partition detection");
                    var v=p[0];var s=v.Scan(CancellationToken.None,(a,b)=>{});
                    Require(s.Files.Count==7,"Seven active valid file entries; deleted and torn excluded");
                    Require(s.Invalid==1,"Torn MFT record detected");
                    var text=s.Files.Single(x=>x.Name=="tiny.txt");
                    Require(text.Path==@"Music\tiny.txt"&&text.Eligible,"Original folder and filename reconstructed");
                    Require(!s.Files.Single(x=>x.Name=="secret.bin").Eligible,"Encrypted stream blocked");
                    Require(!s.Files.Single(x=>x.Name=="external.txt").Eligible,"Extension-record file blocked");
                    var res=Recovery.Run(src,v,s.Files,root,CancellationToken.None,(a,b)=>{});
                    if(res.Complete!=5||res.Failed!=0||res.Skipped!=2)Console.WriteLine(File.ReadAllText(Path.Combine(res.Folder,"Recovery-log.txt")));Require(res.Complete==5&&res.Failed==0&&res.Skipped==2,"Bulk copy five supported files, skip two unsupported");
                    Require(File.ReadAllText(Path.Combine(res.Folder,@"Files\Music\tiny.txt"))=="Recovered text!","Resident file byte content");
                    var frag=File.ReadAllBytes(Path.Combine(res.Folder,@"Files\Music\fragmented.bin"));
                    Require(frag.Length==900&&Enumerable.Range(0,512).All(i=>frag[i]==i%251)&&Enumerable.Range(512,388).All(i=>frag[i]==255-(i-512)%251),"Fragmented file with signed negative LCN delta byte content");
                    var zero=File.ReadAllBytes(Path.Combine(res.Folder,@"Files\zero.bin"));
                    Require(zero.Length==800&&zero.All(x=>x==0),"Sparse file zero ranges");
                    var init=File.ReadAllBytes(Path.Combine(res.Folder,@"Files\uninitialized.bin"));
                    Require(init.Length==512&&Enumerable.Range(0,10).All(i=>init[i]==i)&&init.Skip(10).All(x=>x==0),"Uninitialized tail zeroed");
                    Require(Directory.GetFiles(Path.Combine(res.Folder,"Files"),"*",SearchOption.AllDirectories).Length==5,"Only intended files created in recovery tree");
                    Require(File.Exists(Path.Combine(res.Folder,"Recovery-log.txt")),"Recovery report written");
                }
                Require(Hash(f)==before,"Source image SHA-256 unchanged");
                string g=Path.Combine(root,"gpt.img");File.WriteAllBytes(g,Fixture(true,true));
                using(var src=new FileSource(g)){
                    var p=Partitions.Find(src,null);Require(p.Count==1&&p[0].Offset==8192,"GPT partition detection");
                    var s=p[0].Scan(CancellationToken.None,(a,b)=>{});
                    Require(s.Warnings.Any(w=>w.Contains("mirror"))&&s.Files.Count==7,"MFT mirror fallback");
                    Require(Partitions.Find(src,8192).Count==1&&Partitions.Find(src,512).Count==0,"Manual byte offset validation");
                }
                var extents=new byte[56];U32(extents,0,2);U32(extents,8,3);U32(extents,32,5);
                Native.CheckExtents(extents,2);Require(true,"Different physical disks pass extent check");
                bool blocked=false;try{Native.CheckExtents(extents,5);}catch(IOException){blocked=true;}Require(blocked,"Destination spanning source disk is blocked");
                blocked=false;try{Native.CheckExtents(new byte[32],5);}catch(IOException){blocked=true;}Require(blocked,"Invalid extent response fails closed");
                using(var fail=new FaultSource(f,8192+190*512,512)){
                    var v=Partitions.Find(fail,null)[0];var sc=v.Scan(CancellationToken.None,(a,b)=>{});
                    var r=Recovery.Run(fail,v,sc.Files.Where(x=>x.Name=="fragmented.bin").ToList(),root,CancellationToken.None,(a,b)=>{});
                    Require(r.Complete==0&&r.Failed==1,"Unreadable file data not reported as copied");
                    Require(Directory.GetFiles(Path.Combine(r.Folder,"Files"),"*",SearchOption.AllDirectories).Length==0,"Unreadable file not presented as complete");
                    Require(Directory.GetFiles(Path.Combine(r.Folder,"Partial"),"*.partial").Length==1,"Incomplete data explicitly marked partial");
                }
                FatTests.Run(root);
                V3Tests.Run(root,f);CloneTests.Run(root);DirectTests.Run(root);
                Console.WriteLine("All synthetic image regression tests passed. No physical disk was opened.");
                Console.WriteLine("Test output: "+root);
                return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}



