using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;

namespace DiskRescue{
    internal sealed class DiskPatch {
        public long Offset;public byte[] Bytes;public string Name;
    }
    internal sealed class DirectPlan{
        public long SourceBytes,TargetBytes;
        public int Sector;
        public string Layout;
        public List<DiskPatch> Patches=new List<DiskPatch>();
        public string Describe(){
            return Layout+" | "+SourceBytes.ToString("N0")+" source bytes -> "+TargetBytes.ToString("N0")+" target bytes. "+(TargetBytes==SourceBytes?"Exact whole-device copy.":"Extra space stays unallocated; partition and file sizes are unchanged. Existing data outside the copied area is not securely erased.");
        }
    }
    internal static class GptCloneLayout {
        internal static uint CRC(byte[] data,int length){
            uint crc=0xffffffff;
            for(int i=0;i<length;i++){crc^=data[i];for(int bit=0;bit<8;bit++)crc=(crc&1)!=0?(crc>>1)^0xedb88320u:crc>>1;}
            return ~crc;
        }
        static ulong U64(byte[] b,int p){return BitConverter.ToUInt64(b,p);}
        static uint U32(byte[] b,int p){return BitConverter.ToUInt32(b,p);}
        static void W64(byte[] b,int p,ulong v){Buffer.BlockCopy(BitConverter.GetBytes(v),0,b,p,8);}
        static void W32(byte[] b,int p,uint v){Buffer.BlockCopy(BitConverter.GetBytes(v),0,b,p,4);}
        static bool Signature(byte[] b){return b.Length>=92&&Encoding.ASCII.GetString(b,0,8)=="EFI PART";}
        static void HeaderCrc(byte[] b){int len=checked((int)U32(b,12));W32(b,16,0);W32(b,16,CRC(b,len));}
        static bool ValidHeader(byte[] b,ulong here,ulong alt){
            if(!Signature(b)||U32(b,8)!=0x00010000||U32(b,12)<92||U32(b,12)>b.Length||U32(b,20)!=0||U64(b,24)!=here||U64(b,32)!=alt)return false;
            byte[] copy=(byte[])b.Clone();uint actual=U32(copy,16);W32(copy,16,0);return actual==CRC(copy,(int)U32(copy,12));
        }
        static bool AllZero(byte[] b,int at,int len){for(int i=at;i<at+len;i++)if(b[i]!=0)return false;return true;}
        static long At(ulong lba,int s){if(lba>(ulong)(long.MaxValue/s))throw new IOException("GPT offset overflow.");return (long)lba*s;}
        static void Add(DirectPlan p,long at,byte[] data,string name){if(at<0||at%p.Sector!=0||data.Length%p.Sector!=0||at>p.TargetBytes-data.Length)throw new IOException("Invalid GPT patch bounds.");p.Patches.Add(new DiskPatch{Offset=at,Bytes=data,Name=name});}
        static IOException Invalid(){return new IOException("Larger-destination clone requires a valid conventional MBR or GPT layout. GPT metadata is invalid, hybrid, or unsupported. Use an exactly equal-size disk or create a recovery image instead.");}
        internal static DirectPlan Plan(Source source,long targetLength,int sector){
            if(source.Length<sector||source.Length%sector!=0||targetLength<source.Length||targetLength%sector!=0||sector!=source.Sector||(sector!=512&&sector!=4096))throw new IOException("Invalid clone geometry.");
            var p=new DirectPlan{SourceBytes=source.Length,TargetBytes=targetLength,Sector=sector,Layout="Exact sector-for-sector"};
            if(targetLength==source.Length)return p;
            ulong oldLast=(ulong)(source.Length/sector-1),newLast=(ulong)(targetLength/sector-1);
            if(oldLast<3)throw Invalid();
            byte[] mbr=source.ReadAt(0,sector),primary=source.ReadAt(sector,sector),backup=source.ReadAt(At(oldLast,sector),sector);
            int protective=-1,other=0;bool validMbr=mbr[510]==0x55&&mbr[511]==0xaa;
            if(validMbr)for(int i=0;i<4;i++){int pos=446+16*i; if(mbr[pos+4]==0xee){if(protective>=0)throw Invalid();protective=pos;}else if(!AllZero(mbr,pos,16))other++;}
            if(protective<0&&!Signature(primary)&&!Signature(backup)){
                if(!validMbr||other==0)throw new IOException("Larger-destination clone supports MBR or valid GPT only. Use an exactly equal-size disk for an unrecognized layout.");
                if(newLast>uint.MaxValue)throw new IOException("MBR clone to a disk beyond the MBR address limit is not supported; use a suitably sized target or a GPT source.");
                for(int i=0;i<4;i++){
                    int pos=446+16*i;byte type=mbr[pos+4];uint start=U32(mbr,pos+8),count=U32(mbr,pos+12);
                    if(type!=0&&(start==0||count==0||(ulong)start+count-1>oldLast))throw Invalid();
                }
                p.Layout="MBR whole-disk clone";
                // Remove a possible stale target backup GPT header beyond the copied source.
                Add(p,At(newLast,sector),new byte[sector],"Clear stale destination tail header");
                return p;
            }
            // Only conventional protective MBR and consistent primary/secondary GPT are resized.
            if(!validMbr||protective<0||other!=0||U32(mbr,protective+8)!=1||!ValidHeader(primary,1,oldLast)||!ValidHeader(backup,oldLast,1))throw Invalid();
            uint entries=U32(primary,80),entrySize=U32(primary,84);
            if(entries==0||entrySize<128||entrySize>4096||(entrySize&(entrySize-1))!=0||entries>32768)throw Invalid();
            long tableBytes=(long)entries*entrySize;
            if(tableBytes>4*1024*1024||tableBytes<16384)throw Invalid();
            int rounded=checked((int)((tableBytes+sector-1)/sector*sector));ulong tableSectors=(ulong)(rounded/sector);
            ulong first=U64(primary,40),last=U64(primary,48),primaryLba=U64(primary,72),oldTable=U64(backup,72);
            if(oldLast<=tableSectors+2||primaryLba<2||primaryLba>oldLast-tableSectors||primaryLba+tableSectors>first||first>last||last>=oldLast-tableSectors||oldTable!=oldLast-tableSectors||U64(backup,40)!=first||U64(backup,48)!=last||U32(backup,80)!=entries||U32(backup,84)!=entrySize||U32(backup,88)!=U32(primary,88)||!primary.Skip(56).Take(16).SequenceEqual(backup.Skip(56).Take(16)))throw Invalid();
            byte[] list=source.ReadAt(At(primaryLba,sector),rounded),backupList=source.ReadAt(At(oldTable,sector),rounded);
            if(CRC(list,(int)tableBytes)!=U32(primary,88)||CRC(backupList,(int)tableBytes)!=U32(primary,88)||!list.Take((int)tableBytes).SequenceEqual(backupList.Take((int)tableBytes)))throw Invalid();
            var extents=new List<Tuple<ulong,ulong>>();
            for(int i=0;i<(int)entries;i++){
                int at=checked(i*(int)entrySize);if(AllZero(list,at,16))continue;
                ulong a=U64(list,at+32),b=U64(list,at+40);
                if(a<first||b>last||b<a)throw Invalid();extents.Add(Tuple.Create(a,b));
            }
            extents.Sort((a,b)=>a.Item1.CompareTo(b.Item1));
            for(int i=1;i<extents.Count;i++)if(extents[i].Item1<=extents[i-1].Item2)throw Invalid();
            ulong newTable=newLast-tableSectors,newUsable=newTable-1;
            if(newUsable<last)throw Invalid();
            // Clear the old secondary structures before writing relocated copies (ranges may overlap).
            Add(p,At(oldTable,sector),new byte[rounded],"Clear old backup GPT array");
            Add(p,At(oldLast,sector),new byte[sector],"Clear old backup GPT header");
            W64(primary,32,newLast);W64(primary,48,newUsable);HeaderCrc(primary);
            W64(backup,24,newLast);W64(backup,32,1);W64(backup,48,newUsable);W64(backup,72,newTable);HeaderCrc(backup);
            W32(mbr,protective+12,(uint)Math.Min((ulong)uint.MaxValue,newLast));
            Add(p,At(newTable,sector),list,"Write relocated backup GPT array");
            Add(p,At(newLast,sector),backup,"Write relocated backup GPT header");
            Add(p,sector,primary,"Update primary GPT header and CRC");
            Add(p,0,mbr,"Extend protective MBR");
            p.Layout="GPT whole-disk clone (backup GPT relocated; disk/partition GUIDs retained)";
            return p;
        }
    }
    internal sealed class DirectResult{
        public long Copied,Total;
        public bool Complete,Verified,Cancelled,Wrote;
        public int Patches;
        public string Failure,Layout;
        public TimeSpan Elapsed;
        public int[] Cells=new int[100];
        public string Describe(){
            return (Complete?"CLONE COMPLETED.":(Wrote?"INCOMPLETE - DO NOT BOOT OR USE DESTINATION.":"CLONE NOT COMPLETED; no confirmed writes."))+"\r\n"+Layout+"\r\nCopied: "+Copied.ToString("N0")+" / "+Total.ToString("N0")+" bytes\r\nRead-back verification: "+(Verified?"each write read back and matched before flush":Complete?"not requested":"not completed")+"\r\nLayout patches: "+Patches+"\r\nDuration: "+Elapsed+"\r\n"+(Failure==null?"":Failure+"\r\n")+"Source was read-only. Destination remains offline. "+(Complete?"Disconnect the original before the first boot test; identical disk identifiers can conflict. Bootability still depends on firmware, encryption and original boot layout.":"Restart a full clone to replace an incomplete destination. Do not bring it online.");
        }
    }
    internal static class DirectClone{
        const int Chunk=4*1024*1024;
        internal static DirectResult Run(Source source,ICloneTarget target,DirectPlan plan,bool verify,CancellationToken ct,Action<int,string> progress,Action<int[]> map,Action ensureSourceOffline=null){
            if(plan.SourceBytes!=source.Length||plan.TargetBytes!=target.Length||plan.Sector!=source.Sector||target.Sector!=source.Sector)throw new IOException("Clone plan and devices no longer match.");
            var r=new DirectResult{Total=source.Length,Layout=plan.Describe()};
            var clock=Stopwatch.StartNew();var last=Stopwatch.StartNew();
            byte[] b=new byte[Chunk],check=verify?new byte[Chunk]:null;
            Action<long,byte[],int> write=(at,buf,count)=>{
                ct.ThrowIfCancellationRequested();if(ensureSourceOffline!=null)ensureSourceOffline();
                r.Wrote=true;target.WriteAt(at,buf,count);
                if(verify){target.ReadAt(at,check,count);for(int i=0;i<count;i++)if(check[i]!=buf[i])throw new IOException("Destination verification mismatch at byte "+(at+i));}
            };
            try{
                // Write the first block last, avoiding a new boot/partition header before the main data is copied.
                int head=(int)Math.Min(Chunk,source.Length);
                Action<long,int> block=(at,count)=>{
                    ct.ThrowIfCancellationRequested();if(ensureSourceOffline!=null)ensureSourceOffline();
                    try{source.ReadAt(at,b,0,count);}catch(IOException ex){int cell=Math.Min(99,(int)(100.0*at/source.Length));r.Cells[cell]=3;throw new IOException("Source read failed at byte "+at+". No replacement zeros were written. "+ex.Message,ex);}
                    write(at,b,count);r.Copied+=count;
                    int a=Math.Min(99,(int)(100.0*at/source.Length)),z=Math.Min(99,(int)(100.0*(at+count-1)/source.Length));for(int i=a;i<=z;i++)r.Cells[i]=1;
                    if(last.ElapsedMilliseconds>=350||r.Copied==source.Length){last.Restart();if(progress!=null)progress(Math.Min(98,(int)(98.0*r.Copied/r.Total)),"Disk clone "+DeviceChoice.FormatSize(r.Copied)+" / "+DeviceChoice.FormatSize(r.Total));if(map!=null)map((int[])r.Cells.Clone());}
                };
                for(long at=head;at<source.Length;){int n=(int)Math.Min(Chunk,source.Length-at);block(at,n);at+=n;}
                block(0,head);
                foreach(var patch in plan.Patches){write(patch.Offset,patch.Bytes,patch.Bytes.Length);r.Patches++;}
                ct.ThrowIfCancellationRequested();target.Flush();
                r.Complete=true;r.Verified=verify;if(progress!=null)progress(100,"Whole-disk clone finished.");if(map!=null)map((int[])r.Cells.Clone());
            }catch(OperationCanceledException){r.Cancelled=true;r.Failure="Cancelled by user; destination may have partial data.";}
            catch(Exception ex){r.Failure=ex.Message;}
            finally{r.Elapsed=clock.Elapsed;if(!r.Complete&&r.Wrote){try{target.Flush();}catch(Exception ex){r.Failure+="\r\nFinal flush failed: "+ex.Message;}}}
            return r;
        }
    }
}
