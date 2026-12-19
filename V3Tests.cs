using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Security.Cryptography;
namespace DiskRescue {
 internal static class V3Tests {
    static void Require(bool ok,string msg){if(!ok)throw new Exception("FAIL: "+msg);Console.WriteLine("PASS: "+msg);}
    static string Hash(string p){using(var h=SHA256.Create())using(var f=File.OpenRead(p))return Convert.ToBase64String(h.ComputeHash(f));}
    static byte[] BE(uint n){return new byte[]{(byte)(n>>24),(byte)(n>>16),(byte)(n>>8),(byte)n};}
    static void Chunk(Stream s,string type,byte[] bytes){
        var name=Encoding.ASCII.GetBytes(type);s.Write(BE((uint)bytes.Length),0,4);s.Write(name,0,4);s.Write(bytes,0,bytes.Length);
        uint crc=0xffffffff;foreach(byte b in name.Concat(bytes)){crc^=b;for(int i=0;i<8;i++)crc=(crc&1)!=0?0xEDB88320u^(crc>>1):crc>>1;}s.Write(BE(crc^0xffffffff),0,4);
    }
    static byte[] Png(){using(var m=new MemoryStream()){
        byte[] sig={137,80,78,71,13,10,26,10};m.Write(sig,0,8);var h=new byte[13];h[3]=h[7]=1;h[8]=8;h[9]=2;Chunk(m,"IHDR",h);Chunk(m,"IDAT",new byte[]{0x78,0x9c,0x63,0x60,0x60,0x60,0x00,0x00,0x00,0x04,0x00,0x01});Chunk(m,"IEND",new byte[0]);return m.ToArray();
    }}
    static bool Warning(string name,byte[] data,out string detail){using(var p=new FormatProbe(name,data.Length)){for(int i=0;i<data.Length;i+=3)p.Write(data,i,Math.Min(3,data.Length-i));bool warn;detail=p.Finish(out warn);return warn;}}
    internal static void Run(string root,string ntfs){
        string before=Hash(ntfs);
        using(var src=new FileSource(ntfs)){
            var v=Partitions.Find(src,null)[0];var scan=v.Scan(CancellationToken.None,(a,b)=>{});var idx=BrowserIndex.Build(scan,CancellationToken.None);
            Require(scan.Warnings.Any(x=>x.Contains("dirty flag")),"NTFS $Volume dirty flag diagnostic");
            Require(idx.Root.Children.ContainsKey("Music")&&idx.Root.Children.ContainsKey("Empty folder"),"NTFS actual and empty directories indexed");
            var music=idx.Root.Children["Music"];Require(music.Children.ContainsKey("Albums")&&music.Files.Count==2,"Nested empty folder and direct files separated");
            var rootRows=idx.View(idx.Root,"",true,false);Require(rootRows.All(x=>x.IsFolder||!x.Path.StartsWith(@"Music\")),"Root list contains only immediate children");
            var inside=idx.View(music,"",true,false);Require(inside.Count==3&&inside.Count(x=>x.IsFolder)==1,"Double-click folder model returns only its contents");
            var resolved=BrowserIndex.Resolve(new[]{new BrowserRow{Folder=music},new BrowserRow{File=music.Files[0]}});
            Require(resolved.Count==2,"Recursive folder recovery deduplicates selected descendant");
            Require(idx.View(idx.Root,"tiny",true,false).Count==1,"Whole-partition file search");
            Require(idx.View(music,"zero",false,false).Count==0,"Current-subtree search excludes root files");
            var audit=Diagnostics.CheckFiles(v,scan.Files,CancellationToken.None,(a,b)=>{},x=>{});
            Require(audit.Readable==5&&audit.Failed==0&&audit.Skipped==2&&audit.Unchecked==0,"All indexed eligible file data audit and skipped accounting");
            Require(idx.View(idx.Root,"",true,true).Count==2,"Issues filter shows unsupported metadata");
            var surface=Diagnostics.Surface(src,CancellationToken.None,(a,b)=>{},null,4096);
            Require(surface.Complete&&surface.Attempted==src.Length&&surface.Readable==src.Length&&surface.ErrorBlocks==0&&surface.Cells.All(x=>x==1),"Complete source surface read with all map cells read");
            var cancelled=new CancellationTokenSource();cancelled.Cancel();var c=Diagnostics.Surface(src,cancelled.Token,(a,b)=>{},null,4096);
            Require(!c.Complete&&c.Attempted==0&&c.Cells.All(x=>x==0),"Pre-cancelled surface scan does not read source");
        }
        using(var bad=new FaultSource(ntfs,8192+190*512,512)){
            var v=Partitions.Find(bad,null)[0];var s=v.Scan(CancellationToken.None,(a,b)=>{});var index=BrowserIndex.Build(s,CancellationToken.None);
            var audit2=Diagnostics.CheckFiles(v,s.Files,CancellationToken.None,(x,y)=>{},x=>{});
            Require(audit2.Failed==1&&s.Files.Single(e=>e.Name=="fragmented.bin").Audit==AuditStatus.Failed,"File-level unreadable region identifies specific file");
            Require(index.View(index.Root,"",true,true).Any(x=>!x.IsFolder&&x.File.Audit==AuditStatus.Failed),"Issue filter exposes failed file");
            var surface=Diagnostics.Surface(bad,CancellationToken.None,(x,y)=>{},null,4096);
            Require(surface.Complete&&surface.ErrorBlocks==1&&surface.Failed==4096&&surface.Cells.Contains(3)&&surface.Readable+surface.Failed==surface.Total,"Surface scan reports failed range, coverage and map");
            var early=Diagnostics.Surface(bad,CancellationToken.None,(x,y)=>{},null,4096,1);
            Require(!early.Complete&&early.ErrorBlocks==1&&early.Attempted<early.Total,"Surface read stops at configured error threshold");
        }
        Require(Hash(ntfs)==before,"File/surface diagnostics left source SHA-256 unchanged");
        foreach(var name in new[]{"FAT32.img","exfat.img"}){
            using(var f=new FileSource(Path.Combine(root,name))){
                var v=Partitions.Find(f,null)[0];var s=v.Scan(CancellationToken.None,(a,b)=>{});var idx=BrowserIndex.Build(s,CancellationToken.None);
                Require(idx.Root.Children.Count==1&&idx.Root.Children.Values.Single().Files.Count==1,v.FileSystem+" directory browsing");
                var audit2=Diagnostics.CheckFiles(v,s.Files,CancellationToken.None,(x,y)=>{},x=>{});
                Require(audit2.Readable==s.Files.Count&&audit2.Failed==0,v.FileSystem+" file data audit");
            }
        }
        string detail;var png=Png();Require(!Warning("ok.png",png,out detail)&&detail.Contains("CRC checks"),"Streaming valid PNG chunk CRC checks");
        png[42]^=1;Require(Warning("damaged.png",png,out detail)&&detail.Contains("CRC mismatch"),"PNG CRC corruption distinguished from successful byte reads");
        byte[] vid=new byte[16];vid[3]=16;Buffer.BlockCopy(Encoding.ASCII.GetBytes("ftyp"),0,vid,4,4);
        Require(!Warning("test.mp4",vid,out detail),"MP4 first-box bounds check");
        vid[3]=100;Require(Warning("truncated.mp4",vid,out detail),"MP4 declared box exceeds readable file size");
        byte[] zip=new byte[22];zip[0]=80;zip[1]=75;zip[2]=5;zip[3]=6;
        Require(!Warning("empty.zip",zip,out detail),"ZIP container end/signature check");
        zip[0]=0;Require(Warning("damaged.zip",zip,out detail),"ZIP signature corruption warning");
    }
 }
}

