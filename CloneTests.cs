using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace DiskRescue {
    internal sealed class CloneFaultSource:Source {
        readonly FileSource inner;readonly int failStart,failCount;readonly CancellationTokenSource pause;
        int calls;
        public CloneFaultSource(string path,int failStart=0,int failCount=0,CancellationTokenSource pause=null,int sector=512){
            inner=new FileSource(path);Label=inner.Label;Length=inner.Length;Sector=sector;this.failStart=failStart;this.failCount=failCount;this.pause=pause;
        }
        public override string CloneIdentity {get{return inner.CloneIdentity;}}
        public override void ReadAt(long at,byte[] dest,int start,int count){
            calls++;if(pause!=null&&calls==2)pause.Cancel();
            if(at/1048576>=failStart&&at/1048576<failStart+failCount)throw new IOException("Injected read error.");
            inner.ReadAt(at,dest,start,count);
        }
        public override void Dispose(){inner.Dispose();}
    }
    internal static class CloneTests {
        static void Require(bool b,string msg){if(!b)throw new Exception("FAIL: "+msg);Console.WriteLine("PASS: "+msg);}
        static string Hash(string p){using(var s=SHA256.Create())using(var f=File.OpenRead(p))return Convert.ToBase64String(s.ComputeHash(f));}
        static bool Throws(Action a){try{a();return false;}catch(IOException){return true;}}
        public static void Run(string root){
            string raw=Path.Combine(root,"clone-source.img");byte[] bytes=new byte[10*1048576];new Random(741).NextBytes(bytes);File.WriteAllBytes(raw,bytes);string original=Hash(raw);
            CloneInfo full;
            using(var s=new FileSource(raw))full=CloneEngine.Start(s,root,CancellationToken.None,null,null);
            Require(full.Complete&&full.GapBlocks==0&&full.Cells.All(x=>x==1),"Clone full source and complete map");
            Require(Hash(full.ImagePath)==original,"Completed image matches source SHA-256 exactly");
            Require(File.Exists(full.MapPath)&&!File.Exists(Path.Combine(full.Folder,CloneEngine.PartialName)),"Finalized clone, map and partial naming");
            using(var s=new FileSource(full.ImagePath))Require(s.Length==bytes.Length&&s.Sector==512,"Open completed clone as raw image");
            CloneInfo withGap;
            using(var s=new CloneFaultSource(raw,3,1))withGap=CloneEngine.Start(s,root,CancellationToken.None,null,null);
            Require(withGap.Complete&&withGap.GapBlocks==1&&withGap.GapBytes==1048576&&withGap.Cells.Any(x=>x==3),"Failed source block retained as distinct mapped gap");
            using(var s=new FileSource(withGap.ImagePath)){
                Require(Throws(()=>s.ReadAt(3*1048576-1,new byte[2],0,2)),"Gap-overlapping reads are rejected, never silently zero-filled");
                Require(s.ReadAt(4*1048576,512).SequenceEqual(bytes.Skip(4*1048576).Take(512)),"Mapped clone valid ranges remain readable");
            }
            using(var f=File.OpenRead(withGap.ImagePath)){f.Position=3*1048576;Require(f.ReadByte()==0,"Raw placeholder is zero and map preserves unreadability");}
            CloneInfo paused;using(var c=new CancellationTokenSource())using(var s=new CloneFaultSource(raw,pause:c))paused=CloneEngine.Start(s,root,c.Token,null,null);
            Require(!paused.Complete&&paused.Copied==2*1048576&&File.Exists(paused.ImagePath),"Cancel checkpoints partial image");
            Require(Throws(()=>{using(var s=new FileSource(paused.ImagePath)){} }),"Incomplete image cannot be opened as a complete source");
            string other=Path.Combine(root,"other.img");File.WriteAllBytes(other,bytes);
            using(var s=new FileSource(other))Require(Throws(()=>CloneEngine.Resume(s,paused.MapPath,CancellationToken.None,null,null)),"Resume refuses wrong source identity");
            using(var f=File.Open(paused.ImagePath,FileMode.Open,FileAccess.ReadWrite)){f.Position=paused.Copied-1;f.WriteByte((byte)(bytes[paused.Copied-1]^1));}
            using(var s=new FileSource(raw))Require(Throws(()=>CloneEngine.Resume(s,paused.MapPath,CancellationToken.None,null,null)),"Resume refuses damaged last checkpoint block");
            using(var f=File.Open(paused.ImagePath,FileMode.Open,FileAccess.ReadWrite)){f.Position=paused.Copied-1;f.WriteByte(bytes[paused.Copied-1]);f.WriteByte(9);}
            using(var f=File.Open(paused.MapPath,FileMode.Append))f.WriteByte(7);
            CloneInfo resumed;
            using(var s=new FileSource(raw))resumed=CloneEngine.Resume(s,paused.MapPath,CancellationToken.None,null,null);
            Require(resumed.Complete&&Hash(resumed.ImagePath)==original,"Resume trims uncommitted tail and produces identical complete image");
            CloneInfo stopped;
            using(var s=new CloneFaultSource(raw,0,9))stopped=CloneEngine.Start(s,root,CancellationToken.None,null,null);
            Require(!stopped.Complete&&stopped.GapBlocks==8&&stopped.Stop.Contains("Eight"),"Imaging stops after repeated failed blocks");
            CloneInfo fourK;
            using(var s=new CloneFaultSource(raw,sector:4096))fourK=CloneEngine.Start(s,root,CancellationToken.None,null,null);
            using(var s=new FileSource(fourK.ImagePath))Require(s.Sector==4096&&s.Length==bytes.Length,"Clone preserves 4096-byte logical-sector geometry");
            Require(Hash(raw)==original,"Clone, resume and gap operations leave original SHA-256 unchanged");
        }
    }
}
