using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Globalization;

namespace DiskRescue {
    internal class FatVolume : IRecoveryVolume {
        protected readonly Source source;
        public long Offset {get;private set;}
        public long Length {get;protected set;}
        public string FileSystem {get;protected set;}
        protected long fatStart, fatBytes, heapStart, clusterCount, rootCluster, rootStart, rootBytes;
        protected int clusterSize, sectorSize, fatBits;
        protected bool exfat; ushort volumeFlags; bool backupBoot;
        byte[] fatCache; long cacheAt=-1; const int chunkSize=65536;
        const int fileLimit=1000000, directoryLimit=100000, maxDepth=64;
        protected static ushort U16(byte[] b,int at){return BitConverter.ToUInt16(b,at);}
        protected static uint U32(byte[] b,int at){return BitConverter.ToUInt32(b,at);}
        protected static ulong U64(byte[] b,int at){return BitConverter.ToUInt64(b,at);}
        protected static long Positive(ulong v){if(v>long.MaxValue)throw new IOException("Invalid unsigned length.");return (long)v;}
        protected static bool Power(int n){return n>0&&(n&(n-1))==0;}
        public FatVolume(Source src,long offset,bool ex,long? alternativeBoot=null) {
            source=src;Offset=offset;exfat=ex;backupBoot=alternativeBoot.HasValue;
            var b=src.ReadAt(alternativeBoot??offset,512);
            if(b[510]!=0x55||b[511]!=0xaa)throw new IOException("Missing volume boot signature.");
            if(ex)ReadExFat(b);else ReadFat(b);
            if(Length<=0||Offset>src.Length-Length||fatStart<0||fatBytes<=0||fatStart>Length-fatBytes||heapStart<0||heapStart>Length-clusterCount*clusterSize)throw new IOException("Volume geometry exceeds source bounds.");
            long needed=fatBits==12?(checked((clusterCount+2)*3)+1)/2:checked((clusterCount+2)*(fatBits/8));
            if(fatBytes<needed)throw new IOException("Allocation table is too small for cluster heap.");
            if(rootCluster!=0&&!Valid(rootCluster))throw new IOException("Invalid root directory cluster.");
        }
        void ReadFat(byte[] b){
            if(!(b[0]==0xE9||(b[0]==0xEB&&b[2]==0x90))||Encoding.ASCII.GetString(b,3,8)=="NTFS    "||Encoding.ASCII.GetString(b,3,8)=="EXFAT   "||Encoding.ASCII.GetString(b,3,8)=="-FVE-FS-")throw new IOException("Not a FAT boot record.");
            sectorSize=U16(b,11);int spc=b[13],reserved=U16(b,14),fats=b[16],roots=U16(b,17);
            if((sectorSize!=512&&sectorSize!=1024&&sectorSize!=2048&&sectorSize!=4096)||!Power(spc)||spc>128||reserved==0||fats==0||fats>4||b[21]<0xF0)throw new IOException("Invalid FAT BPB.");
            clusterSize=checked(sectorSize*spc);
            long sectors=U16(b,19);if(sectors==0)sectors=U32(b,32);
            long fatSectors=U16(b,22);if(fatSectors==0)fatSectors=U32(b,36);
            long rootSectors=((long)roots*32+sectorSize-1)/sectorSize;
            long first=checked(reserved+fats*fatSectors+rootSectors);
            if(sectors<=first||fatSectors<=0)throw new IOException("Invalid FAT volume geometry.");
            clusterCount=(sectors-first)/spc;
            if(clusterCount<=0||clusterCount>=0x0FFFFFF5L)throw new IOException("Invalid FAT cluster count.");
            fatBits=clusterCount<4085?12:clusterCount<65525?16:32;
            FileSystem="FAT"+fatBits;
            if(fatBits==32){
                if(roots!=0||U16(b,22)!=0||U16(b,42)!=0)throw new IOException("Invalid FAT32 BPB.");
                rootCluster=U32(b,44)&0x0FFFFFFF;
            }else{if(roots==0||U16(b,22)==0)throw new IOException("Invalid FAT12/16 root geometry.");rootCluster=0;}
            int active=0;if(fatBits==32&&(U16(b,40)&0x80)!=0){active=U16(b,40)&15;if(active>=fats)throw new IOException("Invalid active FAT index.");}
            Length=checked(sectors*sectorSize);fatStart=checked((reserved+active*fatSectors)*sectorSize);
            fatBytes=checked(fatSectors*sectorSize);heapStart=checked(first*sectorSize);
            rootStart=checked((reserved+fats*fatSectors)*sectorSize);rootBytes=(long)roots*32;
        }
        void ReadExFat(byte[] b){
            if(Encoding.ASCII.GetString(b,3,8)!="EXFAT   "||b.Skip(11).Take(53).Any(x=>x!=0))throw new IOException("Not an exFAT boot record.");
            int shift=b[108],spc=b[109],fats=b[110];
            if(shift<9||shift>12||spc>25-shift||(fats!=1&&fats!=2)||U16(b,104)>>8!=1)throw new IOException("Unsupported exFAT geometry/revision.");
            sectorSize=1<<shift;clusterSize=1<<(shift+spc);fatBits=32;FileSystem="exFAT";
            Length=checked(Positive(U64(b,72))*sectorSize);
            long fatOffset=U32(b,80),fatLength=U32(b,84),heapOffset=U32(b,88);
            clusterCount=U32(b,92);rootCluster=U32(b,96);
            if(fatOffset<24||fatLength==0||clusterCount<=0||clusterCount>0xFFFFFFF5L||heapOffset<fatOffset+fatLength*fats)throw new IOException("Invalid exFAT allocation layout.");
            volumeFlags=U16(b,106);int active=volumeFlags&1;if(active>=fats)throw new IOException("Invalid active exFAT FAT.");
            fatStart=checked((fatOffset+active*fatLength)*sectorSize);fatBytes=checked(fatLength*sectorSize);heapStart=checked(heapOffset*sectorSize);
        }
        public override string ToString(){return FileSystem+" at byte "+Offset.ToString("N0")+" | "+DeviceChoice.FormatSize(Length);}
        protected bool Valid(long c){return c>=2&&c<clusterCount+2;}
        long ClusterOffset(long c){if(!Valid(c))throw new IOException("Invalid cluster "+c);return checked(Offset+heapStart+(c-2)*clusterSize);}
        byte FatByte(long pos){
            if(pos<0||pos>=fatBytes)throw new IOException("Allocation table read outside bounds.");
            if(fatCache==null||pos<cacheAt||pos>=cacheAt+fatCache.Length){
                long newAt=pos-pos%chunkSize;var data=source.ReadAt(checked(Offset+fatStart+newAt),(int)Math.Min(chunkSize,fatBytes-newAt));fatCache=data;cacheAt=newAt;
            }
            return fatCache[(int)(pos-cacheAt)];
        }
        long Next(long c){
            if(!Valid(c))throw new IOException("Invalid chain cluster.");
            long p;uint n;
            if(fatBits==12){p=c+c/2;n=(uint)(FatByte(p)|(FatByte(p+1)<<8));n=(c&1)==0?n&0xFFF:n>>4;if(n>=0xFF8)return -1;if(n>=0xFF0)throw new IOException("Reserved or bad FAT12 cluster.");}
            else if(fatBits==16){p=c*2;n=(uint)(FatByte(p)|(FatByte(p+1)<<8));if(n>=0xFFF8)return -1;if(n>=0xFFF0)throw new IOException("Reserved or bad FAT16 cluster.");}
            else{p=c*4;n=(uint)(FatByte(p)|(FatByte(p+1)<<8)|(FatByte(p+2)<<16)|(FatByte(p+3)<<24));if(!exfat){n&=0x0FFFFFFF;if(n>=0x0FFFFFF8)return -1;if(n>=0x0FFFFFF0)throw new IOException("Reserved or bad FAT32 cluster.");}else if(n==0xFFFFFFFF)return -1;}
            if(!Valid(n))throw new IOException("Broken or unallocated FAT chain at cluster "+c+".");return n;
        }
        IEnumerable<long> Chain(long first,bool contiguous,long expected,CancellationToken ct){
            if(expected==0)yield break;
            if(!Valid(first))throw new IOException("Invalid first cluster.");
            var seen=contiguous?null:new HashSet<long>();
            long c=first;long count=0;
            while(true){
                ct.ThrowIfCancellationRequested();
                if(!Valid(c)||(!contiguous&&!seen.Add(c)))throw new IOException("Invalid or cyclic cluster chain.");
                yield return c;count++;
                if(expected>=0&&count>=expected)yield break;
                if(count>=Math.Min(clusterCount,8000000L))throw new IOException("Cluster-chain safety limit reached.");
                c=contiguous?c+1:Next(c);
                if(c==-1){if(expected>=0&&count<expected)throw new IOException("Allocation chain ends before stated file length.");yield break;}
            }
        }
        sealed class DirJob {public long Start,Length;public bool Contiguous,FixedRoot;public string Path,BrowsePath;public int Depth;}
        IEnumerable<byte[]> DirEntries(DirJob job,CancellationToken ct){
            long remain=job.Length>=0?Math.Min(job.Length,268435456L):268435456L;
            if(job.FixedRoot){
                for(long i=0;i<rootBytes;){
                    ct.ThrowIfCancellationRequested();int n=(int)Math.Min(chunkSize,rootBytes-i);var b=source.ReadAt(Offset+rootStart+i,n);
                    for(int p=0;p<=n-32;p+=32){var e=new byte[32];Buffer.BlockCopy(b,p,e,0,32);yield return e;}i+=n;
                }
                yield break;
            }
            long expected=job.Length<0?-1:(job.Length+clusterSize-1)/clusterSize;
            foreach(long c in Chain(job.Start,job.Contiguous,expected,ct)){
                for(int within=0;within<clusterSize&&remain>=32;){
                    ct.ThrowIfCancellationRequested();int n=(int)Math.Min(Math.Min(chunkSize,clusterSize-within),remain);
                    var b=source.ReadAt(ClusterOffset(c)+within,n);
                    for(int p=0;p<=n-32;p+=32){var e=new byte[32];Buffer.BlockCopy(b,p,e,0,32);yield return e;}
                    remain-=n;within+=n;
                }
                if(remain<32)yield break;
            }
        }
        static byte ShortChecksum(byte[] d){byte sum=0;for(int i=0;i<11;i++)sum=unchecked((byte)(((sum&1)<<7)+(sum>>1)+d[i]));return sum;}
        static string ShortName(byte[] d){
            byte[] name=d.Take(11).ToArray();if(name[0]==5)name[0]=0xE5;
            Encoding enc;try{enc=Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);}catch{enc=Encoding.ASCII;}
            string a=enc.GetString(name,0,8).TrimEnd(' '),b=enc.GetString(name,8,3).TrimEnd(' ');
            if((d[12]&8)!=0)a=a.ToLowerInvariant();if((d[12]&16)!=0)b=b.ToLowerInvariant();
            return a+(b.Length>0?"."+b:"");
        }
        static string LfnPart(byte[] e){
            int[] offsets={1,3,5,7,9,14,16,18,20,22,24,28,30};
            return new string(offsets.Select(x=>(char)U16(e,x)).ToArray());
        }
        static string SafePath(string parent,string name,long id){
            string path=parent.Length==0?Ntfs.SafeName(name):parent+"\\"+Ntfs.SafeName(name);
            return path.Length>175?"_Long paths\\"+id+"_"+Ntfs.SafeName(name):path;
        }
        void Warn(ScanResult r,string text){if(r.Warnings.Count<100)r.Warnings.Add(text);}
        void Add(ScanResult r,Queue<DirJob> jobs,DirJob parent,string name,bool dir,long cluster,long size,long init,bool contiguous){
            if(name.Length==0||name=="."||name=="..")return;
            long id=++r.Records;string path=SafePath(parent.Path,name,id);string display=BrowserIndex.Join(parent.BrowsePath,BrowserIndex.DisplayComponent(name));
            if(dir){
                r.Directories.Add(new Entry{Id=id,Name=name,Path=path,BrowsePath=display,Directory=true});
                if(parent.Depth>=maxDepth){Warn(r,"Directory depth limit at "+path);return;}
                if(!Valid(cluster)){Warn(r,"Invalid first cluster for directory "+path);return;}
                if(jobs.Count>=directoryLimit){Warn(r,"Directory queue limit reached.");return;}
                jobs.Enqueue(new DirJob{Start=cluster,Length=exfat?size:-1,Contiguous=contiguous,Path=path,BrowsePath=display,Depth=parent.Depth+1});
            }else{
                var e=new Entry{Id=id,Name=name,Path=path,BrowsePath=display,ClusterStart=cluster,Contiguous=contiguous,Data=new DataStream{Size=size,Initialized=init}};
                if(size<0||init<0||init>size||size>checked(clusterCount*clusterSize)||(size>0&&!Valid(cluster))||(contiguous&&size>0&&(size+clusterSize-1)/clusterSize>clusterCount+2-cluster))e.Reason="Invalid file allocation metadata";
                r.Files.Add(e);
            }
        }
        void ScanFatDir(DirJob job,Queue<DirJob> jobs,ScanResult r,CancellationToken ct){
            string[] lfn=null;int expect=0;byte checksum=0;
            foreach(var d in DirEntries(job,ct)){
                ct.ThrowIfCancellationRequested();
                if(d[0]==0)break;
                if(d[0]==0xE5){lfn=null;expect=0;continue;}
                if(d[11]==15){
                    int ord=d[0]&31;
                    if((d[0]&0x40)!=0){lfn=ord>=1&&ord<=20?new string[ord]:null;expect=ord;checksum=d[13];}
                    if(lfn==null||ord!=expect||ord<1||ord>lfn.Length||d[12]!=0||U16(d,26)!=0||d[13]!=checksum){lfn=null;expect=0;continue;}
                    lfn[ord-1]=LfnPart(d);expect--;continue;
                }
                string name=ShortName(d);
                if(lfn!=null&&expect==0&&ShortChecksum(d)==checksum&&lfn.All(x=>x!=null)){
                    string n=string.Concat(lfn);int end=n.IndexOf('\0');if(end>=0)n=n.Substring(0,end);n=n.TrimEnd('\uFFFF');
                    if(n.Length>0&&n.Length<=255)name=n;
                }
                lfn=null;expect=0;
                if((d[11]&8)!=0||name=="."||name=="..")continue;
                long c=U16(d,26);if(fatBits==32)c|=(long)(U16(d,20)&0x0FFF)<<16;
                long size=U32(d,28);bool dir=(d[11]&16)!=0;
                Add(r,jobs,job,name,dir,c,size,size,false);
                if(r.Files.Count>=fileLimit)break;
            }
        }
        static ushort SetChecksum(List<byte[]> set){
            ushort sum=0;for(int i=0;i<set.Count;i++)for(int j=0;j<32;j++){if(i==0&&(j==2||j==3))continue;sum=unchecked((ushort)(((sum&1)<<15)+(sum>>1)+set[i][j]));}return sum;
        }
        void ScanExDir(DirJob job,Queue<DirJob> jobs,ScanResult r,CancellationToken ct){
            using(var it=DirEntries(job,ct).GetEnumerator()){
                while(it.MoveNext()){
                    ct.ThrowIfCancellationRequested();var first=it.Current;if(first[0]==0)break;if(first[0]!=0x85)continue;
                    int count=first[1];if(count<2||count>64){r.Invalid++;continue;}
                    var set=new List<byte[]>{first};for(int i=0;i<count;i++){if(!it.MoveNext())break;set.Add(it.Current);}
                    if(set.Count!=count+1||SetChecksum(set)!=U16(first,2)||set[1][0]!=0xC0){r.Invalid++;continue;}
                    var stream=set[1];int nameLen=stream[3];int required=(nameLen+14)/15;
                    if(nameLen==0||required>count-1||(stream[1]&1)==0){r.Invalid++;continue;}
                    var name=new StringBuilder();bool valid=true;
                    for(int n=0;n<required;n++){
                        var d=set[n+2];if(d[0]!=0xC1){valid=false;break;}
                        for(int p=2;p<32&&name.Length<nameLen;p+=2)name.Append((char)U16(d,p));
                    }
                    if(!valid||name.Length!=nameLen||name.ToString().IndexOf('\0')>=0){r.Invalid++;continue;}
                    try {
                        long size=Positive(U64(stream,24)),init=Positive(U64(stream,8));long c=U32(stream,20);
                        bool cont=(stream[1]&2)!=0,dir=(U16(first,4)&16)!=0;
                        if(dir&&(size<=0||size>268435456||size%clusterSize!=0||init!=size)){r.Invalid++;continue;}
                        Add(r,jobs,job,name.ToString(),dir,c,size,init,cont);
                    }catch(IOException){r.Invalid++;}catch(OverflowException){r.Invalid++;}
                    if(r.Files.Count>=fileLimit)break;
                }
            }
        }
        public ScanResult Scan(CancellationToken ct,Action<int,string> progress){
            var r=new ScanResult();var dirs=new Queue<DirJob>();var visited=new HashSet<long>();
            dirs.Enqueue(new DirJob{Start=rootCluster,Length=-1,FixedRoot=!exfat&&fatBits!=32,Path="",BrowsePath="",Depth=0});
            int done=0;fatCache=null;
            if(exfat){
                if(backupBoot)Warn(r,"exFAT is using the backup boot sector; its volume flags may be stale.");
                else{
                    if((volumeFlags&2)!=0)Warn(r,"exFAT dirty flag is set (possible unclean shutdown or metadata inconsistency).");
                    if((volumeFlags&4)!=0)Warn(r,"exFAT media-failure flag is set; the volume recorded a storage problem.");
                }
            }else if(fatBits!=12)try{
                long t=fatBits/8;uint flag=(uint)(FatByte(t)|(FatByte(t+1)<<8));
                if(fatBits==32)flag|=(uint)(FatByte(t+2)<<16)|(uint)(FatByte(t+3)<<24);
                if((flag&(fatBits==16?0x8000u:0x08000000u))==0)Warn(r,FileSystem+" clean-shutdown flag is clear (volume may be dirty).");
                if((flag&(fatBits==16?0x4000u:0x04000000u))==0)Warn(r,FileSystem+" hard-error flag indicates recorded filesystem I/O errors.");
            }catch(IOException ex){Warn(r,"Cannot read "+FileSystem+" status flags: "+ex.Message);}
            while(dirs.Count>0&&done<directoryLimit&&r.Files.Count<fileLimit){
                ct.ThrowIfCancellationRequested();var job=dirs.Dequeue();
                if(!job.FixedRoot&&!visited.Add(job.Start)){Warn(r,"Duplicate or cyclic directory at "+job.Path);continue;}
                try{if(exfat)ScanExDir(job,dirs,r,ct);else ScanFatDir(job,dirs,r,ct);}
                catch(IOException ex){r.Unreadable++;Warn(r,"Directory read failed: "+job.Path+" | "+ex.Message);if(r.Unreadable>=8){Warn(r,"Stopped after eight directory read failures.");break;}}
                catch(OverflowException){r.Invalid++;Warn(r,"Invalid directory geometry: "+job.Path);}
                done++;
                if(done%16==0||done==1)progress(Math.Min(94,done*100/Math.Max(1,done+dirs.Count)),"Reading "+FileSystem+" directories: "+done+" checked, "+r.Files.Count+" files");
            }
            if(dirs.Count>0||r.Files.Count>=fileLimit)Warn(r,"Scan stopped early or reached a safety limit.");
            if(r.Invalid>0)Warn(r,r.Invalid+" invalid directory entry sets skipped.");
            r.Files.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Path,b.Path));progress(100,"Directory scan finished.");
            return r;
        }
        public void Copy(Entry e,Stream target,CancellationToken ct,Action<long> advance){
            if(!e.Eligible)throw new IOException(e.Reason??"Unsupported file.");
            long total=e.Size;if(total==0)return;
            long expected=(total+clusterSize-1)/clusterSize, at=0;
            byte[] zeros=new byte[chunkSize];var buf=new byte[Math.Min(1024*1024,Math.Max(clusterSize,chunkSize))];
            // Merge contiguous clusters into reads up to 1 MiB instead of issuing a
            // separate raw I/O per FAT cluster. Keep chain checks for fragmented files.
            using(var chain=Chain(e.ClusterStart,e.Contiguous,expected,ct).GetEnumerator()){
                bool more=chain.MoveNext();int maxClusters=Math.Max(1,1024*1024/clusterSize);
                while(more){
                    long first=chain.Current,prev=first;int count=1;
                    more=chain.MoveNext();
                    while(more&&count<maxClusters&&chain.Current==prev+1){prev=chain.Current;count++;more=chain.MoveNext();}
                    long left=Math.Min((long)clusterSize*count,total-at),off=ClusterOffset(first);
                    for(long within=0;within<left;){
                        ct.ThrowIfCancellationRequested();int n=(int)Math.Min(buf.Length,left-within);int valid=(int)Math.Min(n,Math.Max(0,e.Data.Initialized-at));
                        if(valid>0){source.ReadAt(off+within,buf,0,valid);target.Write(buf,0,valid);}
                        for(int z=n-valid;z>0;){int k=Math.Min(z,zeros.Length);target.Write(zeros,0,k);z-=k;}
                        at+=n;within+=n;advance(n);
                    }
                }
            }
            if(at!=total)throw new IOException("File chain ended early.");
        }
    }
}




