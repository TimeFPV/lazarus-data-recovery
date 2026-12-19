using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;
using System.Security.Cryptography;

namespace DiskRescue {
    internal sealed class CloneRange {
        public long Start; public int Length; public bool Gap;
    }
    internal sealed class CloneInfo {
        public long Total, Copied, GapBytes;
        public int Sector, Block, GapBlocks;
        public string Identity, Label, Folder, Stop;
        public byte[] LastHash; public int LastCount;
        public long HeaderEnd, JournalEnd;
        public List<CloneRange> Gaps=new List<CloneRange>();
        public int[] Cells=new int[100];
        public bool Complete {get{return Copied==Total;}}
        public string MapPath {get{return Path.Combine(Folder,CloneEngine.MapName);}}
        public string ImagePath {get{return Path.Combine(Folder,Complete?(GapBlocks==0?CloneEngine.GoodName:CloneEngine.GapName):CloneEngine.PartialName);}}
        public string Describe(){
            var b=new StringBuilder();
            b.AppendLine(Complete?(GapBlocks==0?"Imaging complete; all blocks read.":"Imaging complete WITH UNREADABLE RANGES. Keep the map with the image."):"Imaging incomplete; continue only if safe.");
            b.AppendLine("Source: "+Label);
            b.AppendLine("Processed: "+Copied.ToString("N0")+" / "+Total.ToString("N0")+" bytes ("+(100.0*Copied/Math.Max(1,Total)).ToString("0.00")+"%)");
            b.AppendLine("Read successfully: "+(Copied-GapBytes).ToString("N0")+" bytes");
            b.AppendLine("Unrecoverable read ranges (zero placeholders): "+GapBlocks.ToString("N0")+" | "+GapBytes.ToString("N0")+" bytes");
            b.AppendLine("Image: "+ImagePath);b.AppendLine("Resume map: "+MapPath);
            b.AppendLine(Identity.Length==0?"Source did not expose a verifiable identity; restart required if stopped.":"Resume requires the same source, matching identity, geometry and intact map.");
            if(Stop!=null)b.AppendLine("Stopped: "+Stop);
            foreach(var g in Gaps.Take(200))b.AppendLine("GAP | byte "+g.Start.ToString("N0")+" | "+g.Length.ToString("N0")+" bytes");
            if(Gaps.Count>200)b.AppendLine("Additional gap ranges retained in the map.");
            return b.ToString();
        }
    }
    internal static class CloneEngine {
        internal const string MapName="Lazarus.lazmap",PartialName="Lazarus-partial.img",GoodName="Lazarus.img",GapName="Lazarus-with-gaps.img";
        const string Magic="LAZARUS-CLONE-1";
        const int RecordSize=48, BlockSize=1024*1024, Batch=16, ErrorLimit=8;
        static void PlainFile(string path) {
            if(!File.Exists(path)||(File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)throw new IOException("Expected an ordinary file: "+Path.GetFileName(path));
        }
        static int Cell(long at,long total){return Math.Min(99,Math.Max(0,(int)(100.0*at/Math.Max(total,1))));}
        static void Add(CloneInfo info,long at,int count,bool gap,byte[] hash){
            if(at!=info.Copied||count<=0||count!=Math.Min(info.Block,info.Total-at)||hash.Length!=32)throw new IOException("Invalid or out-of-order map record.");
            info.Copied=checked(at+count);info.LastCount=count;info.LastHash=hash;
            if(gap){info.GapBytes+=count;info.GapBlocks++;info.Gaps.Add(new CloneRange{Start=at,Length=count,Gap=true});}
            int first=Cell(at,info.Total),last=Cell(at+count-1,info.Total);
            for(int i=first;i<=last;i++)info.Cells[i]=Math.Max(info.Cells[i],gap?3:1);
        }
        static CloneInfo Parse(Stream map,string folder) {
            if(map.Length<25)throw new IOException("Clone map header is incomplete.");
            var r=new BinaryReader(map,Encoding.UTF8,true);
            if(r.ReadString()!=Magic)throw new IOException("Not a supported Lazarus Clone map.");
            var info=new CloneInfo{Folder=folder,Total=r.ReadInt64(),Sector=r.ReadInt32(),Block=r.ReadInt32(),Identity=r.ReadString(),Label=r.ReadString()};
            if(info.Total<=0||(info.Sector!=512&&info.Sector!=4096)||info.Block!=BlockSize||info.Identity.Length>4096||info.Label.Length>4096)throw new IOException("Invalid clone map geometry or identity.");
            info.HeaderEnd=map.Position; info.JournalEnd=info.HeaderEnd;
            while(map.Length-map.Position>=RecordSize){
                long at=r.ReadInt64();int count=r.ReadInt32(),flag=r.ReadInt32();var hash=r.ReadBytes(32);
                if(flag<0||flag>1)throw new IOException("Unrecognized clone map record.");
                Add(info,at,count,flag==1,hash);info.JournalEnd=map.Position;
            }
            return info;
        }
        internal static CloneInfo ReadMap(string path){
            path=Path.GetFullPath(path);if(!Path.GetFileName(path).Equals(MapName,StringComparison.OrdinalIgnoreCase))throw new IOException("Select the Lazarus.lazmap file.");
            PlainFile(path);using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))return Parse(f,Path.GetDirectoryName(path));
        }
        internal static CloneInfo ImageInfo(string path){
            string name=Path.GetFileName(path);string folder=Path.GetDirectoryName(Path.GetFullPath(path));
            bool partial=name.Equals(PartialName,StringComparison.OrdinalIgnoreCase),gap=name.Equals(GapName,StringComparison.OrdinalIgnoreCase),good=name.Equals(GoodName,StringComparison.OrdinalIgnoreCase);
            if(!partial&&!gap&&!good)return null;
            string p=Path.Combine(folder,MapName);
            if(partial)throw new IOException("This is a partial Lazarus image. Resume Clone first; do not use it as a complete disk.");
            if(!File.Exists(p))throw new IOException("A named Lazarus Clone image requires its original Lazarus.lazmap for geometry and gap information.");
            var info=ReadMap(p);
            if(!info.Complete||gap!=(info.GapBlocks>0)||new FileInfo(path).Length!=info.Total)throw new IOException("Image and Lazarus Clone map do not match.");
            return info;
        }
        static string SourceIdentity(Source s){return s.CloneIdentity??"";}
        static void CheckSource(Source s){
            if(s.Length<=0||s.IsVolume)throw new IOException("Clone requires an opened physical disk (not a drive letter) or a complete raw image.");
        }
        static void Space(string folder,long remaining){
            // Do not intentionally begin an image that cannot fit; this is a conservative check.
            var d=new DriveInfo(Path.GetPathRoot(folder));
            long reserve=64L*1024*1024+remaining/BlockSize*RecordSize;
            if(d.AvailableFreeSpace<remaining||d.AvailableFreeSpace-remaining<reserve)throw new IOException("Destination needs enough free space for the remaining image, map and safety reserve.");
            if(d.DriveFormat.Equals("FAT32",StringComparison.OrdinalIgnoreCase)&&remaining>=4294967295L)throw new IOException("FAT32 cannot store an image this large. Select NTFS or exFAT.");
        }
        public static CloneInfo Start(Source source,string destination,CancellationToken ct,Action<int,string> progress,Action<int[]> mapProgress){
            CheckSource(source);ct.ThrowIfCancellationRequested();destination=Path.GetFullPath(destination);source.ValidateDestination(destination);Space(destination,source.Length);
            var folder=Path.Combine(destination,"Lazarus_Clone_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+"_"+Guid.NewGuid().ToString("N").Substring(0,10));
            Directory.CreateDirectory(folder);source.ValidateDestination(folder);
            var info=new CloneInfo{Folder=folder,Total=source.Length,Sector=source.Sector,Block=BlockSize,Identity=SourceIdentity(source),Label=source.Label};
            using(var image=new FileStream(Path.Combine(folder,PartialName),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var map=new FileStream(info.MapPath,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                using(var w=new BinaryWriter(map,Encoding.UTF8,true)){w.Write(Magic);w.Write(info.Total);w.Write(info.Sector);w.Write(info.Block);w.Write(info.Identity);w.Write(info.Label);}
                map.Flush(true); image.Flush(true); info.HeaderEnd=info.JournalEnd=map.Position;
                Copy(source,info,image,map,ct,progress,mapProgress);
            }
            return Finish(info);
        }
        public static CloneInfo Resume(Source source,string mapPath,CancellationToken ct,Action<int,string> progress,Action<int[]> mapProgress){
            CheckSource(source);ct.ThrowIfCancellationRequested();mapPath=Path.GetFullPath(mapPath);
            if(!Path.GetFileName(mapPath).Equals(MapName,StringComparison.OrdinalIgnoreCase))throw new IOException("Choose the original Lazarus.lazmap.");
            string folder=Path.GetDirectoryName(mapPath);source.ValidateDestination(folder);PlainFile(mapPath);
            string img=Path.Combine(folder,PartialName);PlainFile(img);
            CloneInfo info;
            using(var map=new FileStream(mapPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
                info=Parse(map,folder);
                if(info.Identity.Length==0||SourceIdentity(source)!=info.Identity||source.Length!=info.Total||source.Sector!=info.Sector)throw new IOException("Source identity or geometry does not match the saved image. Resume refused.");
                if(File.Exists(Path.Combine(folder,GoodName))||File.Exists(Path.Combine(folder,GapName)))throw new IOException("A finalized image already exists. Resume refused.");
                Space(folder,info.Total-info.Copied);
                using(var image=new FileStream(img,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
                    if(image.Length<info.Copied)throw new IOException("Image is shorter than the saved progress map. Resume refused.");
                    if(info.LastCount>0){
                        var last=new byte[info.LastCount];image.Position=info.Copied-info.LastCount;int pos=0;
                        while(pos<last.Length){int n=image.Read(last,pos,last.Length-pos);if(n==0)throw new IOException("Saved last block is incomplete.");pos+=n;}
                        using(var sha=SHA256.Create())if(!sha.ComputeHash(last).SequenceEqual(info.LastHash))throw new IOException("Saved last image block failed verification. Resume refused.");
                    }
                    // Only unjournaled bytes after the last durable checkpoint are discarded.
                    image.SetLength(info.Copied);image.Position=info.Copied;map.SetLength(info.JournalEnd);map.Position=info.JournalEnd;map.Flush(true);image.Flush(true);
                    Copy(source,info,image,map,ct,progress,mapProgress);
                }
            }
            return Finish(info);
        }
        static CloneInfo Finish(CloneInfo info){
            if(info.Complete)File.Move(Path.Combine(info.Folder,PartialName),info.ImagePath);
            string sum=Path.Combine(info.Folder,"Clone-summary_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+"_"+Guid.NewGuid().ToString("N").Substring(0,6)+".txt");
            using(var f=new FileStream(sum,FileMode.CreateNew,FileAccess.Write,FileShare.None))using(var w=new StreamWriter(f))w.Write(info.Describe());
            return info;
        }
        static void Copy(Source source,CloneInfo info,FileStream image,FileStream map,CancellationToken ct,Action<int,string> progress,Action<int[]> mapProgress){
            var buf=new byte[info.Block];int failures=0,slow=0,pending=0;var journal=new MemoryStream();var w=new BinaryWriter(journal);
            var since=Stopwatch.StartNew();
            Action checkpoint=()=>{
                if(pending==0)return;
                image.Flush(true);w.Flush();journal.Position=0;journal.CopyTo(map);map.Flush(true);
                journal.SetLength(0);journal.Position=0;pending=0;
            };
            using(var sha=SHA256.Create()){
                while(info.Copied<info.Total){
                    if(ct.IsCancellationRequested){info.Stop="Paused/cancelled by user.";break;}
                    long at=info.Copied;int count=(int)Math.Min(info.Block,info.Total-at);bool gap=false;var sw=Stopwatch.StartNew();
                    try{source.ReadAt(at,buf,0,count);}
                    catch(IOException){gap=true;failures++;Array.Clear(buf,0,count);}
                    sw.Stop();if(!gap&&source.IsDevice&&sw.Elapsed.TotalSeconds>=3)slow++;
                    var hash=sha.ComputeHash(buf,0,count);image.Write(buf,0,count);w.Write(at);w.Write(count);w.Write(gap?1:0);w.Write(hash);
                    Add(info,at,count,gap,hash);pending++;
                    if(pending>=Batch||gap||info.Complete)checkpoint();
                    if(since.ElapsedMilliseconds>=400||gap||info.Complete){
                        since.Restart();if(progress!=null)progress((int)(100.0*info.Copied/info.Total),"Clone: "+DeviceChoice.FormatSize(info.Copied)+" / "+DeviceChoice.FormatSize(info.Total)+" | "+info.GapBlocks+" gap(s)");
                        if(mapProgress!=null)mapProgress((int[])info.Cells.Clone());
                    }
                    if(failures>=ErrorLimit){info.Stop="Eight unreadable blocks in this session; stopped to protect the source.";break;}
                    if(slow>=3){info.Stop="Three slow physical reads in this session; stopped to protect the source.";break;}
                }
                checkpoint();
            }
            w.Dispose();journal.Dispose();
        }
    }
}
