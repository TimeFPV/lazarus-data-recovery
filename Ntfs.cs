using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace DiskRescue {
    internal sealed class Run {
        public long At, Count, Lcn;
    }
    internal sealed class DataStream {
        public long Size, Initialized;
        public byte[] Resident;
        public List<Run> Runs;
        public string Unsupported;
        public long Coverage(int cluster) {
            if(Resident!=null)return Resident.Length;
            if(Runs==null||Runs.Count==0)return 0;
            var last=Runs[Runs.Count-1];
            return checked((last.At+last.Count)*cluster);
        }
    }
    internal sealed class Entry {
        public long Id, Parent, ClusterStart; public bool Contiguous;
        public ushort Seq, ParentSeq;
        public string Name, Path, BrowsePath, Reason, AuditDetail; public AuditStatus Audit; public ushort? VolumeFlags;
        public bool Directory, HasList, Reparse;
        public DataStream Data;
        public long Size {get{return Data==null?0:Data.Size;}}
        public bool Eligible {get{return !Directory && Reason==null && Data!=null;}}
    }
    internal sealed class ScanResult {
        public List<Entry> Files = new List<Entry>();
        public List<Entry> Directories = new List<Entry>();
        public List<string> Warnings = new List<string>();
        public long Records, Unreadable, Invalid;
    }
    internal interface IRecoveryVolume {
        long Offset {get;}
        long Length {get;}
        string FileSystem {get;}
        ScanResult Scan(CancellationToken ct,Action<int,string> progress);
        void Copy(Entry e,Stream target,CancellationToken ct,Action<long> advance);
    }
    internal sealed class Ntfs : IRecoveryVolume {
        readonly Source source;
        public string FileSystem {get{return "NTFS";}}
        public long Offset {get;private set;}
        public long Length {get;private set;}
        public int Cluster {get;private set;}
        public int RecordSize {get;private set;}
        readonly int sector;
        readonly long mftLcn, mirrorLcn;
        static ushort U16(byte[] b,int p){return BitConverter.ToUInt16(b,p);}
        static uint U32(byte[] b,int p){return BitConverter.ToUInt32(b,p);}
        static ulong U64(byte[] b,int p){return BitConverter.ToUInt64(b,p);}
        static long Positive(ulong v){if(v>long.MaxValue)throw new IOException("Invalid large NTFS value.");return (long)v;}
        static bool Power(int n){return n>0&&(n&(n-1))==0;}
        public Ntfs(Source src,long offset) {
            source=src; Offset=offset;
            var b=src.ReadAt(offset,512);
            if(Encoding.ASCII.GetString(b,3,8)!="NTFS    "||b[510]!=0x55||b[511]!=0xAA)throw new IOException("No NTFS boot record.");
            sector=U16(b,11);
            int spc=b[13]; if(spc>=0x80){int exp=-(sbyte)spc;if(exp<0||exp>12)throw new IOException("Invalid cluster encoding.");spc=1<<exp;}
            if((sector!=512&&sector!=4096)||!Power(spc)||spc>4096)throw new IOException("Unsupported NTFS geometry.");
            Cluster=checked(sector*spc);
            if(Cluster>2*1024*1024)throw new IOException("Unsupported NTFS cluster size.");
            Length=checked(Positive(U64(b,40))*sector);
            if(Length<Cluster||offset>src.Length-Length)throw new IOException("NTFS partition extends outside the source.");
            mftLcn=Positive(U64(b,48)); mirrorLcn=Positive(U64(b,56));
            int units=(sbyte)b[64];
            if(units==0||units<-16)throw new IOException("Invalid MFT record size.");
            RecordSize=units<0?1<<-units:checked(units*Cluster);
            if(!Power(RecordSize)||RecordSize<512||RecordSize>65536)throw new IOException("Unsupported MFT record size.");
            if(mftLcn>=Length/Cluster||mirrorLcn>=Length/Cluster)throw new IOException("Invalid MFT location.");
        }
        public override string ToString(){return "NTFS at byte "+Offset.ToString("N0")+"  |  "+DeviceChoice.FormatSize(Length);}
        byte[] Fixup(byte[] raw) {
            if(raw.Length!=RecordSize||Encoding.ASCII.GetString(raw,0,4)!="FILE")throw new IOException("Not an MFT file record.");
            var b=(byte[])raw.Clone();
            int pos=U16(b,4), count=U16(b,6);
            if(count<2||pos<8||pos>RecordSize-count*2||RecordSize%(count-1)!=0)throw new IOException("Invalid MFT update sequence.");
            int stride=RecordSize/(count-1);
            if(stride!=512&&stride!=sector)throw new IOException("Invalid MFT update stride.");
            ushort marker=U16(b,pos);
            for(int i=1;i<count;i++) {
                int end=i*stride-2;
                if(U16(b,end)!=marker)throw new IOException("Torn MFT record.");
                Buffer.BlockCopy(b,pos+2*i,b,end,2);
            }
            return b;
        }
        static ulong Unsigned(byte[] b,int p,int n) { ulong v=0; for(int i=0;i<n;i++) v|=(ulong)b[p+i]<<(i*8); return v; }
        static long Signed(byte[] b,int p,int n) {
            ulong v=Unsigned(b,p,n);
            if(n<8&&(b[p+n-1]&128)!=0)v|=ulong.MaxValue<<(n*8);
            return unchecked((long)v);
        }
        DataStream ParseData(byte[] b,int p,int len,ushort flags) {
            var d=new DataStream();
            if((flags&0x4001)!=0)d.Unsupported="Compressed or encrypted NTFS data";
            if(b[p+8]==0) {
                if(len<24)throw new IOException("Invalid resident data.");
                int size=checked((int)U32(b,p+16)), at=U16(b,p+20);
                if(at<24||size<0||at>len-size)throw new IOException("Invalid resident data bounds.");
                d.Resident=new byte[size]; Buffer.BlockCopy(b,p+at,d.Resident,0,size); d.Size=d.Initialized=size;return d;
            }
            if(b[p+8]!=1||len<64)throw new IOException("Invalid nonresident attribute.");
            long first=Positive(U64(b,p+16)), last=Positive(U64(b,p+24));
            int off=U16(b,p+32);
            d.Size=Positive(U64(b,p+48)); d.Initialized=Positive(U64(b,p+56));
            if(d.Initialized>d.Size||d.Size>Length||off<64||off>=len)throw new IOException("Invalid stream length.");
            if(first!=0){d.Unsupported="Data starts in an extension record";return d;}
            if(U16(b,p+34)!=0)d.Unsupported="Compressed NTFS data";
            d.Runs=new List<Run>(); long vcn=first,lcn=0; int a=p+off; bool ended=false;
            while(a<p+len) {
                int h=b[a++]; if(h==0){ended=true;break;}
                int nl=h&15, no=h>>4;
                if(nl<1||nl>8||no>8||a>p+len-nl-no)throw new IOException("Invalid NTFS runlist.");
                long count=Positive(Unsigned(b,a,nl));a+=nl;
                if(count<=0)throw new IOException("Invalid NTFS run length.");
                long disk=-1;
                if(no!=0) {
                    lcn=checked(lcn+Signed(b,a,no));a+=no;disk=lcn;
                    if(lcn<0||count>Length/Cluster||lcn>Length/Cluster-count)throw new IOException("NTFS run outside volume.");
                } else if((flags&0x8001)==0) d.Unsupported="Unexpected sparse run";
                d.Runs.Add(new Run{At=vcn,Count=count,Lcn=disk});vcn=checked(vcn+count);
                if(vcn>Length/Cluster)throw new IOException("NTFS logical run outside volume.");
            }
            if(!ended||d.Runs.Count==0||last!=vcn-1)throw new IOException("Incomplete NTFS runlist.");
            return d;
        }
        Entry ParseRecord(byte[] raw,long id) {
            var b=Fixup(raw);
            ushort flags=U16(b,22); if((flags&1)==0)return null; // Never assume deleted clusters still belong to a deleted file.
            if(U64(b,32)!=0)return null; // extension record, not a standalone file
            int used=checked((int)U32(b,24)), p=U16(b,20);
            if(used>RecordSize||p<42||p>used-4)throw new IOException("Invalid MFT attributes.");
            var e=new Entry{Id=id,Seq=U16(b,16),Directory=(flags&2)!=0};
            int best=-1,streams=0; bool ended=false;
            while(p<=used-4) {
                uint type=U32(b,p); if(type==0xFFFFFFFF){ended=true;break;}
                if(p>used-16)throw new IOException("Truncated attribute.");
                int len=checked((int)U32(b,p+4));if(len<24||len%8!=0||len>used-p)throw new IOException("Invalid attribute length.");
                if(type==0x20)e.HasList=true;
                if(type==0xC0)e.Reparse=true;
                if(id==3&&type==0x70&&b[p+8]==0){
                    int size=checked((int)U32(b,p+16)),at=U16(b,p+20);
                    if(at>=24&&size>=12&&at<=len-size)e.VolumeFlags=U16(b,p+at+10);
                }
                if(type==0x30&&b[p+8]==0) {
                    int size=checked((int)U32(b,p+16)), at=U16(b,p+20);
                    if(at<24||size<66||at>len-size)throw new IOException("Invalid filename attribute.");
                    int x=p+at, n=b[x+64], ns=b[x+65];
                    if(n==0||66+n*2>size||ns>3)throw new IOException("Invalid filename.");
                    int rank=ns==3?4:ns==1?3:ns==0?2:1;
                    if(rank>best){
                        best=rank; ulong parent=U64(b,x);
                        e.Parent=(long)(parent&0x0000FFFFFFFFFFFFUL);e.ParentSeq=(ushort)(parent>>48);
                        e.Name=Encoding.Unicode.GetString(b,x+66,n*2);
                    }
                }
                if(type==0x80&&b[p+9]==0) {
                    streams++;
                    try {if(streams==1)e.Data=ParseData(b,p,len,U16(b,p+12));}
                    catch(IOException ex){e.Reason=ex.Message;}catch(OverflowException){e.Reason="Invalid stream arithmetic";}
                }
                p+=len;
            }
            if(!ended)throw new IOException("Missing attribute-list terminator.");
            if(!e.Directory) {
                if(e.HasList)e.Reason="Extended attribute list is not supported";
                else if(e.Reparse)e.Reason="Reparse point (link or special file)";
                else if(streams!=1||e.Data==null)e.Reason=e.Reason??"Missing or multiple unnamed data streams";
                else if(e.Data.Unsupported!=null)e.Reason=e.Data.Unsupported;
                else if(e.Data.Coverage(Cluster)<e.Data.Size)e.Reason="Incomplete data runlist";
            }
            return e;
        }
        void ReadStream(DataStream d,long at,byte[] output,int start,int count,bool mft) {
            if(at<0||count<0||at>d.Size-count||start<0||start>output.Length-count)throw new IOException("Invalid stream read.");
            if(d.Resident!=null) {Buffer.BlockCopy(d.Resident,(int)at,output,start,count);return;}
            if(d.Runs==null)throw new IOException("Missing data runs.");
            while(count>0) {
                if(at>=d.Initialized) {
                    if(mft)throw new IOException("Uninitialized MFT extent.");
                    Array.Clear(output,start,count);return;
                }
                long vcn=at/Cluster; int lo=0,hi=d.Runs.Count-1;Run r=null;
                while(lo<=hi) {
                    int mid=(lo+hi)/2; Run test=d.Runs[mid];
                    if(vcn<test.At)hi=mid-1;else if(vcn>=test.At+test.Count)lo=mid+1;else{r=test;break;}
                }
                if(r==null)throw new IOException("Unmapped data run.");
                long rel=at-r.At*Cluster;
                int n=(int)Math.Min(count,Math.Min(checked(r.Count*Cluster-rel),d.Initialized-at));
                if(n<=0)throw new IOException("Invalid data range.");
                if(r.Lcn<0){if(mft)throw new IOException("Sparse MFT extent.");Array.Clear(output,start,n);}
                else source.ReadAt(checked(Offset+r.Lcn*Cluster+rel),output,start,n);
                at+=n;start+=n;count-=n;
            }
        }
        DataStream GetMft(ScanResult result) {
            foreach(long location in new[]{mftLcn,mirrorLcn}) {
                try {
                    var record=ParseRecord(source.ReadAt(checked(Offset+location*Cluster),RecordSize),0);
                    if(record==null||record.Data==null||record.Data.Resident!=null||record.Data.Unsupported!=null||record.Data.Runs==null)continue;
                    if(record.HasList)result.Warnings.Add("MFT has an extended attribute list. Only its first mapped extent can be scanned.");
                    if(location!=mftLcn)result.Warnings.Add("Used the MFT mirror to read the MFT data mapping.");
                    return record.Data;
                }catch(IOException){}catch(OverflowException){}
            }
            throw new IOException("Cannot read the MFT or its mirror. This version cannot recover by file signatures.");
        }
        public ScanResult Scan(CancellationToken ct,Action<int,string> progress) {
            var result=new ScanResult(); var mft=GetMft(result);
            long mapped=Math.Min(mft.Initialized,Math.Min(mft.Size,mft.Coverage(Cluster)));
            if(mapped<mft.Size)result.Warnings.Add("Only the mapped, initialized part of the MFT is scanned.");
            long records=mapped/RecordSize;
            const int limit=1000000;
            if(records>limit){result.Warnings.Add("MFT scan limited to the first "+limit.ToString("N0")+" records.");records=limit;}
            var all=new Dictionary<long,Entry>();
            int chunk=Math.Max(1,65536/RecordSize);
            var block=new byte[chunk*RecordSize];
            int errorBlocks=0;
            for(long i=0;i<records;) {
                ct.ThrowIfCancellationRequested();
                int n=(int)Math.Min(chunk,records-i);
                try{ReadStream(mft,i*RecordSize,block,0,n*RecordSize,true);}
                catch(IOException){
                    result.Unreadable+=n;errorBlocks++;
                    if(errorBlocks>=8){result.Warnings.Add("Stopped after 8 unreadable MFT blocks to avoid repeatedly stressing the disk.");break;}
                    i+=n;continue;
                }
                for(int j=0;j<n;j++) {
                    if(block[j*RecordSize]!=70||block[j*RecordSize+1]!=73||block[j*RecordSize+2]!=76||block[j*RecordSize+3]!=69)continue;
                    var b=new byte[RecordSize];Buffer.BlockCopy(block,j*RecordSize,b,0,RecordSize);
                    try{
                        var e=ParseRecord(b,i+j);
                        if(e!=null&&(e.Name!=null||e.Id==3))all[e.Id]=e;
                    }catch(IOException){result.Invalid++;}catch(OverflowException){result.Invalid++;}
                }
                i+=n;result.Records+=n;
                if(i% (chunk*16)==0||i==records)progress((int)(100*i/Math.Max(1,records)),"Reading MFT: "+i.ToString("N0")+" / "+records.ToString("N0")+" records");
            }
            ct.ThrowIfCancellationRequested();
            progress(100,"Rebuilding folder paths...");
            foreach(var e in all.Values) {
                if(e.Id<16)continue;
                e.Path=BuildPath(e,all,false);
                e.BrowsePath=BuildPath(e,all,true);
                if(e.Directory)result.Directories.Add(e);else result.Files.Add(e);
            }
            Entry volumeEntry;
            if(all.TryGetValue(3,out volumeEntry)&&volumeEntry.VolumeFlags.HasValue&&(volumeEntry.VolumeFlags.Value&1)!=0)result.Warnings.Add("NTFS volume dirty flag is set (may indicate an unclean shutdown or inconsistent filesystem metadata).");
            result.Files.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Path,b.Path));
            if(result.Unreadable>0)result.Warnings.Add(result.Unreadable.ToString("N0")+" MFT records skipped in unreadable blocks.");
            if(result.Invalid>0)result.Warnings.Add(result.Invalid.ToString("N0")+" torn or malformed MFT records excluded.");
            return result;
        }
        static string BuildPath(Entry e,Dictionary<long,Entry> all,bool browse) {
            var parts=new List<string>{browse?BrowserIndex.DisplayComponent(e.Name):SafeName(e.Name)};
            var visited=new HashSet<long>{e.Id};
            Entry p=e;bool orphan=false;
            while(p.Parent!=5) {
                Entry parent;
                if(parts.Count>=64||!visited.Add(p.Parent)||!all.TryGetValue(p.Parent,out parent)||!parent.Directory||parent.Seq!=p.ParentSeq){orphan=true;break;}
                parts.Add(browse?BrowserIndex.DisplayComponent(parent.Name):SafeName(parent.Name));p=parent;
            }
            if(orphan)parts.Add("_Unresolved parent "+p.Parent);
            parts.Reverse();
            string relative=string.Join(@"\",parts.ToArray());
            if(!browse&&relative.Length>180)relative=@"_Long paths\"+e.Id+"_"+SafeName(e.Name);
            return relative;
        }
        internal static string SafeName(string name) {
            var invalid=Path.GetInvalidFileNameChars();
            var safe=new string((name??"_").Select(c=>invalid.Contains(c)||char.IsControl(c)?'_':c).ToArray()).TrimEnd(' ','.');
            if(safe.Length==0)safe="_";
            string first=safe.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            if(first=="CON"||first=="PRN"||first=="AUX"||first=="NUL"||first=="CONIN$"||first=="CONOUT$"||
               (first.Length==4&&(first.StartsWith("COM")||first.StartsWith("LPT"))&&"0123456789¹²³".Contains(first[3])))safe="_"+safe;
            if(safe.Length>120)safe=safe.Substring(0,120).TrimEnd(' ','.');
            return safe;
        }
        public void Copy(Entry e,Stream target,CancellationToken ct,Action<long> advance) {
            if(!e.Eligible)throw new IOException(e.Reason??"Not supported.");
            var b=new byte[1024*1024]; long at=0;
            while(at<e.Size) {
                ct.ThrowIfCancellationRequested();
                int n=(int)Math.Min(b.Length,e.Size-at);
                ReadStream(e.Data,at,b,0,n,false);
                target.Write(b,0,n); at+=n;advance(n);
            }
        }
    }
}



