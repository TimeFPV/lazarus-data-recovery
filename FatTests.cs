using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace DiskRescue {
 internal static class FatTests {
    static void U16(byte[] b,int p,ushort n){Buffer.BlockCopy(BitConverter.GetBytes(n),0,b,p,2);}
    static void U32(byte[] b,int p,uint n){Buffer.BlockCopy(BitConverter.GetBytes(n),0,b,p,4);}
    static void U64(byte[] b,int p,ulong n){Buffer.BlockCopy(BitConverter.GetBytes(n),0,b,p,8);}
    static void W(byte[] b,int p,byte[] v){Buffer.BlockCopy(v,0,b,p,v.Length);}
    static void Require(bool ok,string msg){if(!ok)throw new Exception("FAIL: "+msg);Console.WriteLine("PASS: "+msg);}
    static byte[] Short(string name,string ext,byte attr,int c,uint len){
        var d=new byte[32];W(d,0,Encoding.ASCII.GetBytes(name.PadRight(8).Substring(0,8)+ext.PadRight(3).Substring(0,3)));
        d[11]=attr;U16(d,20,(ushort)(c>>16));U16(d,26,(ushort)c);U32(d,28,len);return d;
    }
    static byte Check(byte[] d){byte s=0;for(int i=0;i<11;i++)s=unchecked((byte)(((s&1)<<7)+(s>>1)+d[i]));return s;}
    static byte[][] LongName(string name,byte[] shortName){
        int n=(name.Length+12)/13;var output=new List<byte[]>();
        int[] offs={1,3,5,7,9,14,16,18,20,22,24,28,30};
        for(int i=n;i>=1;i--){
            var d=new byte[32];d[0]=(byte)(i|(i==n?0x40:0));d[11]=15;d[13]=Check(shortName);
            for(int j=0;j<13;j++){int at=(i-1)*13+j;U16(d,offs[j],at<name.Length?(ushort)name[at]:at==name.Length?(ushort)0:(ushort)0xFFFF);}
            output.Add(d);
        }
        return output.ToArray();
    }
    static void SetFat(byte[] b,int at,int bits,int c,uint value){
        if(bits==12){
            int p=at+c+c/2;ushort old=BitConverter.ToUInt16(b,p);
            U16(b,p,(ushort)((c&1)==0?((uint)old&0xF000u)|(value&0xFFFu):((uint)old&0xFu)|(value<<4)));
        }else if(bits==16)U16(b,at+2*c,(ushort)value);else U32(b,at+4*c,value);
    }
    static byte[] FixtureFat(int bits,bool mbr){
        int sectors=bits==12?2880:bits==16?16000:70000, fatSectors=bits==12?9:bits==16?64:600;
        int reserved=bits==32?32:1,roots=bits==32?0:224, rootSectors=(roots*32+511)/512, baseAt=mbr?2048*512:0;
        var b=new byte[baseAt+sectors*512];
        if(mbr){b[510]=0x55;b[511]=0xAA;b[450]=bits==32?(byte)0x0C:(byte)6;U32(b,454,2048);U32(b,458,(uint)sectors);}
        b[baseAt]=0xEB;b[baseAt+1]=0x58;b[baseAt+2]=0x90;W(b,baseAt+3,Encoding.ASCII.GetBytes("MSDOS5.0"));
        U16(b,baseAt+11,512);b[baseAt+13]=1;U16(b,baseAt+14,(ushort)reserved);b[baseAt+16]=1;U16(b,baseAt+17,(ushort)roots);b[baseAt+21]=0xF8;
        if(sectors<65536)U16(b,baseAt+19,(ushort)sectors);else U32(b,baseAt+32,(uint)sectors);
        if(bits==32){U32(b,baseAt+36,(uint)fatSectors);U32(b,baseAt+44,2);U16(b,baseAt+50,6);W(b,baseAt+82,Encoding.ASCII.GetBytes("FAT32   "));}else U16(b,baseAt+22,(ushort)fatSectors);
        b[baseAt+510]=0x55;b[baseAt+511]=0xAA;if(bits==32)Buffer.BlockCopy(b,baseAt,b,baseAt+6*512,512);
        int fat=baseAt+reserved*512, fixedRoot=baseAt+(reserved+fatSectors)*512,heap=fixedRoot+rootSectors*512;
        Func<int,int> loc=c=>heap+(c-2)*512;
        uint end=bits==12?0xFFFu:bits==16?0xFFFFu:0x0FFFFFFFu;
        SetFat(b,fat,bits,0,end-7);SetFat(b,fat,bits,1,end);
        SetFat(b,fat,bits,2,end);SetFat(b,fat,bits,3,end);SetFat(b,fat,bits,4,6);SetFat(b,fat,bits,6,end);
        int root=bits==32?loc(2):fixedRoot;
        W(b,root,Short("PHOTOS","",16,3,0));W(b,root+32,Short("EMPTY","TXT",32,0,0));b[root+64]=0xE5;b[root+96]=0;
        int dir=loc(3);var sh=Short("HOLIDA~1","BIN",32,4,900);
        var entries=LongName("Holiday memory.bin",sh);int pos=dir;foreach(var e in entries){W(b,pos,e);pos+=32;}W(b,pos,sh);
        for(int i=0;i<512;i++){b[loc(4)+i]=(byte)(i%251);b[loc(6)+i]=(byte)(255-i%251);}
        return b;
    }
    static ushort Sum(List<byte[]> entries){
        ushort s=0;for(int i=0;i<entries.Count;i++)for(int j=0;j<32;j++){if(i==0&&(j==2||j==3))continue;s=unchecked((ushort)(((s&1)<<15)+(s>>1)+entries[i][j]));}return s;
    }
    static List<byte[]> ExEntry(string name,bool dir,int c,ulong size,ulong init,bool contiguous){
        var first=new byte[32];first[0]=0x85;U16(first,4,(ushort)(dir?16:32));
        var stream=new byte[32];stream[0]=0xC0;stream[1]=(byte)(contiguous?3:1);stream[3]=(byte)name.Length;
        U64(stream,8,init);U32(stream,20,(uint)c);U64(stream,24,size);
        var es=new List<byte[]>{first,stream};
        for(int i=0;i<name.Length;){
            var d=new byte[32];d[0]=0xC1;for(int j=2;j<32&&i<name.Length;j+=2)U16(d,j,name[i++]);es.Add(d);
        }
        first[1]=(byte)(es.Count-1);U16(first,2,Sum(es));return es;
    }
    static byte[] FixtureEx(){
        const int sectors=1048,heap=32,fat=24*512;
        var b=new byte[sectors*512];b[0]=0xEB;b[1]=0x76;b[2]=0x90;W(b,3,Encoding.ASCII.GetBytes("EXFAT   "));
        U64(b,72,sectors);U32(b,80,24);U32(b,84,8);U32(b,88,heap);U32(b,92,sectors-heap);U32(b,96,2);
        U16(b,104,0x0100);b[108]=9;b[109]=0;b[110]=1;b[510]=0x55;b[511]=0xAA;Buffer.BlockCopy(b,0,b,12*512,512);
        U32(b,fat,0xFFFFFFF8);U32(b,fat+4,0xFFFFFFFF);U32(b,fat+8,0xFFFFFFFF);
        U32(b,fat+8*4,10);U32(b,fat+10*4,0xFFFFFFFF);
        Func<int,int> loc=c=>(heap+c-2)*512;
        int pos=loc(2);
        foreach(var set in new[]{ExEntry("Camera photos",true,6,512,512,true),ExEntry("Contiguous data.bin",false,3,800,600,true),ExEntry("Empty.txt",false,0,0,0,false)}){
            foreach(var d in set){W(b,pos,d);pos+=32;}
        }
        var invalid=ExEntry("Invalid.txt",false,3,1,1,true);invalid[0][2]^=0xFF;foreach(var d in invalid){W(b,pos,d);pos+=32;}
        pos=loc(6);foreach(var d in ExEntry("Fragmented.bin",false,8,900,900,false)){W(b,pos,d);pos+=32;}
        for(int i=0;i<512;i++){b[loc(3)+i]=(byte)(i%251);b[loc(4)+i]=(byte)(100+i%151);b[loc(8)+i]=(byte)(i%251);b[loc(10)+i]=(byte)(255-i%251);}
        return b;
    }
    static string Hash(string path){using(var h=SHA256.Create())using(var f=File.OpenRead(path))return Convert.ToBase64String(h.ComputeHash(f));}
    internal static void Demo(string folder){
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder,"FAT32-demo.img"),FixtureFat(32,true));
        File.WriteAllBytes(Path.Combine(folder,"exFAT-demo.img"),FixtureEx());
    }
    internal static void Run(string root){
        foreach(int bits in new[]{12,16,32}){
            string label="FAT"+bits;string image=Path.Combine(root,label+".img");File.WriteAllBytes(image,FixtureFat(bits,bits==32));string before=Hash(image);
            using(var source=new FileSource(image)){
                var p=Partitions.Find(source,null);Require(p.Count==1&&p[0].FileSystem==label,label+" automatic boot and geometry detection");
                var s=p[0].Scan(CancellationToken.None,(a,b)=>{});Require(s.Files.Count==2,label+" directory walk excludes deleted entries");
                var e=s.Files.Single(x=>x.Name=="Holiday memory.bin");Require(e.Path==@"PHOTOS\Holiday memory.bin",label+" validated long filename and folder");
                var r=Recovery.Run(source,p[0],s.Files,root,CancellationToken.None,(a,b)=>{});Require(r.Complete==2&&r.Failed==0,label+" recover files");
                var data=File.ReadAllBytes(Path.Combine(r.Folder,@"Files\PHOTOS\Holiday memory.bin"));
                Require(data.Length==900&&Enumerable.Range(0,512).All(i=>data[i]==i%251)&&Enumerable.Range(512,388).All(i=>data[i]==255-(i-512)%251),label+" fragmented chain exact bytes");
                Require(new FileInfo(Path.Combine(r.Folder,@"Files\EMPTY.TXT")).Length==0,label+" empty file restored");
            }
            Require(Hash(image)==before,label+" source image unchanged");
        }
        string ex=Path.Combine(root,"exfat.img");File.WriteAllBytes(ex,FixtureEx());string exBefore=Hash(ex);
        using(var source=new FileSource(ex)){
            var p=Partitions.Find(source,null);Require(p.Count==1&&p[0].FileSystem=="exFAT","exFAT automatic boot and geometry detection");
            var s=p[0].Scan(CancellationToken.None,(a,b)=>{});Require(s.Files.Count==3&&s.Invalid==1,"exFAT entry-set checksum and directory parsing");
            Require(s.Files.Any(x=>x.Path==@"Camera photos\Fragmented.bin"),"exFAT subdirectory paths");
            var r=Recovery.Run(source,p[0],s.Files,root,CancellationToken.None,(a,b)=>{});Require(r.Complete==3&&r.Failed==0,"exFAT recover files");
            var contiguous=File.ReadAllBytes(Path.Combine(r.Folder,@"Files\Contiguous data.bin"));
            Require(contiguous.Length==800&&Enumerable.Range(0,512).All(i=>contiguous[i]==i%251)&&Enumerable.Range(512,88).All(i=>contiguous[i]==100+i-512)&&contiguous.Skip(600).All(x=>x==0),"exFAT contiguous NoFatChain and valid-data tail exact bytes");
            var frag=File.ReadAllBytes(Path.Combine(r.Folder,@"Files\Camera photos\Fragmented.bin"));
            Require(frag.Length==900&&Enumerable.Range(0,512).All(i=>frag[i]==i%251)&&Enumerable.Range(512,388).All(i=>frag[i]==255-(i-512)%251),"exFAT fragmented chain exact bytes");
            Require(new FileInfo(Path.Combine(r.Folder,@"Files\Empty.txt")).Length==0,"exFAT empty file restored");
        }
        Require(Hash(ex)==exBefore,"exFAT source image unchanged");
        string backup=Path.Combine(root,"backup-exfat.img");var bootDamaged=FixtureEx();bootDamaged[3]=0;File.WriteAllBytes(backup,bootDamaged);
        using(var source=new FileSource(backup)){var p=Partitions.Find(source,null);Require(p.Count==1&&p[0].FileSystem=="exFAT"&&p[0].Offset==0,"exFAT backup boot-sector recovery");}
        string backup32=Path.Combine(root,"backup-fat32.img");var boot32=FixtureFat(32,true);boot32[2048*512+510]=0;File.WriteAllBytes(backup32,boot32);
        using(var source=new FileSource(backup32)){var p=Partitions.Find(source,null);Require(p.Count==1&&p[0].FileSystem=="FAT32"&&p[0].Offset==2048*512,"FAT32 backup boot-sector recovery");}
        Require(DeviceChoice.Manual("Disk 12").Number==12&&DeviceChoice.Manual("E:").Volume&&DeviceChoice.Manual("garbage")==null,"manual disk number and drive-letter input validation");
    }
 }
}

