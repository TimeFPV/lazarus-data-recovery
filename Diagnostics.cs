using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;

namespace DiskRescue {
    internal sealed class SurfaceIssue {public long Offset, Length; public string Detail; public bool Slow;}
    internal sealed class SurfaceResult {
        public long Total, Attempted, Readable, Failed, SlowBytes;
        public int ErrorBlocks, SlowBlocks;
        public int[] Cells=new int[100];
        public List<SurfaceIssue> Issues=new List<SurfaceIssue>();
        public string StopReason;
        public TimeSpan Elapsed;
        public bool Complete{get{return Attempted==Total&&StopReason==null;}}
        public string Describe(){
            var b=new StringBuilder();
            b.AppendLine(Complete?"Surface read completed.": "Surface read stopped before full coverage: "+StopReason);
            b.AppendLine("Attempted: "+DeviceChoice.FormatSize(Attempted)+" / "+DeviceChoice.FormatSize(Total)+" ("+(Total==0?"0":(100.0*Attempted/Total).ToString("0.00"))+"%)");
            b.AppendLine("Blocks read successfully: "+DeviceChoice.FormatSize(Readable));
            b.AppendLine("Failed block ranges: "+ErrorBlocks+" | "+DeviceChoice.FormatSize(Failed)+" in failed read blocks");
            b.AppendLine("Slow successful reads: "+SlowBlocks+" | "+DeviceChoice.FormatSize(SlowBytes));
            b.AppendLine("Duration: "+Elapsed.ToString(@"hh\:mm\:ss"));
            b.AppendLine("A failed block identifies a suspect range, not every bad sector within it. No automatic retries. Slow reads may also reflect a cable, adapter, OS, or link.");
            if(ErrorBlocks>0)b.AppendLine("Storage I/O errors detected. Prioritize recovery; do not repair or repeatedly surface-scan the original.");
            else if(Complete)b.AppendLine("No read errors reported in this pass. This does not establish file integrity or future disk reliability.");
            foreach(var x in Issues)b.AppendLine((x.Slow?"SLOW":"ERROR")+" | byte "+x.Offset.ToString("N0")+" - "+(x.Offset+x.Length-1).ToString("N0")+" | "+x.Detail);
            return b.ToString();
        }
    }
    internal sealed class FileAuditResult {
        public int Total, Readable, Warnings, Failed, Skipped, Unchecked;
        public long LogicalBytes;
        public string StopReason;
        public TimeSpan Elapsed;
        public string Describe(){
            return "Files indexed: "+Total.ToString("N0")+" | Readable: "+Readable.ToString("N0")+" | Format warnings: "+Warnings.ToString("N0")+" | Read/chain failures: "+Failed.ToString("N0")+" | Metadata unsupported: "+Skipped.ToString("N0")+" | Not checked: "+Unchecked.ToString("N0")+"\r\nLogical data processed: "+DeviceChoice.FormatSize(LogicalBytes)+" | Duration: "+Elapsed.ToString(@"hh\:mm\:ss")+(StopReason==null?"":"\r\nStopped: "+StopReason);
        }
    }
    internal static class Diagnostics {
        public const int ErrorLimit=8;
        public static SurfaceResult Surface(Source source,CancellationToken ct,Action<int,string> progress,Action<int[]> map=null,int blockSize=4*1024*1024,int maxErrors=ErrorLimit){
            if(blockSize<source.Sector||blockSize%source.Sector!=0)throw new ArgumentException("Surface block size must be sector-aligned.");
            var r=new SurfaceResult{Total=source.Length};var buffer=new byte[blockSize];var wall=Stopwatch.StartNew();long last=-1000;
            for(long at=0;at<source.Length;){
                if(ct.IsCancellationRequested){r.StopReason="Cancelled by user.";break;}
                int n=(int)Math.Min(blockSize,source.Length-at);
                var block=Stopwatch.StartNew();int result=1;
                try{source.ReadAt(at,buffer,0,n);r.Readable+=n;}
                catch(IOException ex){r.ErrorBlocks++;r.Failed+=n;result=3;r.Issues.Add(new SurfaceIssue{Offset=at,Length=n,Detail=ex.Message});}
                block.Stop();
                if(result==1&&block.Elapsed.TotalSeconds>=3){
                    r.SlowBlocks++;r.SlowBytes+=n;result=2;
                    if(r.Issues.Count<1000)r.Issues.Add(new SurfaceIssue{Offset=at,Length=n,Detail=block.Elapsed.TotalSeconds.ToString("0.0")+"s for "+DeviceChoice.FormatSize(n),Slow=true});
                }
                r.Attempted+=n;
                int first=(int)Math.Min(99,(100.0*at/source.Length)),end=(int)Math.Min(99,(100.0*(at+n-1)/source.Length));
                for(int i=first;i<=end;i++)r.Cells[i]=Math.Max(r.Cells[i],result);
                at+=n;
                if(wall.ElapsedMilliseconds-last>=450||at==source.Length||result>1){
                    last=wall.ElapsedMilliseconds;
                    progress((int)(100.0*r.Attempted/Math.Max(1,r.Total)),"Surface scan: "+DeviceChoice.FormatSize(r.Attempted)+" / "+DeviceChoice.FormatSize(r.Total)+" | "+r.ErrorBlocks+" failed blocks");
                    if(map!=null)map((int[])r.Cells.Clone());
                }
                if(r.ErrorBlocks>=maxErrors&&at<source.Length){r.StopReason="Reached "+maxErrors+" failed read blocks; stopped to limit stress on the source.";break;}
                if(source.IsDevice&&r.SlowBlocks>=3&&at<source.Length){r.StopReason="Repeated unusually slow reads; stopped to limit stress on a potentially failing device.";break;}
            }
            r.Elapsed=wall.Elapsed;
            if(map!=null)map((int[])r.Cells.Clone());
            return r;
        }
        static long Sum(long a,long b){return b>long.MaxValue-a?long.MaxValue:a+b;}
        public static FileAuditResult CheckFiles(IRecoveryVolume volume,IList<Entry> files,CancellationToken ct,Action<int,string> progress,Action<string> log,int maxErrors=ErrorLimit){
            var r=new FileAuditResult{Total=files.Count};var time=Stopwatch.StartNew();
            foreach(var f in files){f.Audit=AuditStatus.Unchecked;f.AuditDetail=null;}
            long last=-1000;int notices=0;
            for(int i=0;i<files.Count;i++){
                if(ct.IsCancellationRequested){r.StopReason="Cancelled by user.";break;}
                var e=files[i];string display=e.BrowsePath??e.Path;
                if(!e.Eligible){
                    r.Skipped++;
                    if(notices++<200)log("METADATA SKIP | "+display+" | "+e.Reason);
                    continue;
                }
                using(var probe=new FormatProbe(e.Name,e.Size)){
                    try{
                        volume.Copy(e,probe,ct,n=>{
                            if(time.ElapsedMilliseconds-last>=450){last=time.ElapsedMilliseconds;progress((int)(100.0*i/Math.Max(1,files.Count)),"Checking "+(i+1).ToString("N0")+" / "+files.Count.ToString("N0")+": "+e.Name);}
                        });
                        if(probe.Length!=e.Size)throw new IOException("Read length differs from metadata size.");
                        bool warning;string detail=probe.Finish(out warning);
                        e.AuditDetail=detail;
                        if(warning){e.Audit=AuditStatus.FormatWarning;r.Warnings++;if(notices++<200)log("FORMAT WARNING | "+display+" | "+detail);}
                        else{e.Audit=AuditStatus.Readable;r.Readable++;}
                    }catch(OperationCanceledException){r.StopReason="Cancelled by user.";}
                    catch(IOException ex){e.Audit=AuditStatus.Failed;e.AuditDetail=ex.Message;r.Failed++;log("READ / CHAIN ERROR | "+display+" | "+ex.Message);}
                    catch(OverflowException ex){e.Audit=AuditStatus.Failed;e.AuditDetail="Invalid file allocation arithmetic: "+ex.Message;r.Failed++;log("READ / CHAIN ERROR | "+display+" | "+e.AuditDetail);}
                    finally{r.LogicalBytes=Sum(r.LogicalBytes,probe.Length);}
                }
                if(r.StopReason!=null)break;
                if(r.Failed>=maxErrors&&i+1<files.Count){r.StopReason="Reached "+maxErrors+" file read/chain failures; stopped to limit source reads.";break;}
                if(time.ElapsedMilliseconds-last>=450||i==files.Count-1){last=time.ElapsedMilliseconds;progress((int)(100.0*(i+1)/Math.Max(1,files.Count)),"Checked "+(i+1).ToString("N0")+" / "+files.Count.ToString("N0")+" files | "+r.Failed+" read errors | "+r.Warnings+" format warnings");}
            }
            r.Unchecked=r.Total-r.Readable-r.Warnings-r.Failed-r.Skipped;r.Elapsed=time.Elapsed;
            if(notices>200)log("Additional metadata/format warnings are visible in the browser's Issues filter.");
            return r;
        }
    }
    // Non-writing sink. Collect small header/tail samples, or validate PNG chunk CRCs
    // incrementally while logical file bytes are read. These are NOT full media decoders.
    internal sealed class FormatProbe : Stream {
        readonly string ext;readonly long expected;
        readonly byte[] head=new byte[1024],tail;
        int headCount,tailCount,tailPos;
        long total;
        string pngError;bool pngEnd;int pngChunks,pngHeaderCount,pngCrcCount;
        readonly byte[] pngHeader=new byte[8],pngCrc=new byte[4];
        long pngRemaining;uint crc=0xffffffff;string chunkType;bool pngInChunk;
        static readonly uint[] crcTable=MakeCrcTable();
        static uint[] MakeCrcTable(){var t=new uint[256];for(uint i=0;i<256;i++){uint c=i;for(int j=0;j<8;j++)c=(c&1)!=0?0xEDB88320u^(c>>1):c>>1;t[i]=c;}return t;}
        public FormatProbe(string name,long length){
            int dot=name==null?-1:name.LastIndexOf('.');ext=dot<0?"":name.Substring(dot).ToLowerInvariant();expected=length;
            if(IsZip()||ext==".pdf")tail=new byte[65557];
            else if(ext==".jpg"||ext==".jpeg"||ext==".gif")tail=new byte[4096];
        }
        bool IsZip(){return ext==".zip"||ext==".docx"||ext==".xlsx"||ext==".pptx"||ext==".odt"||ext==".jar"||ext==".apk"||ext==".epub";}
        public override bool CanRead{get{return false;}}public override bool CanSeek{get{return false;}}public override bool CanWrite{get{return true;}}
        public override long Length{get{return total;}}public override long Position{get{return total;}set{throw new NotSupportedException();}}
        public override void Flush(){} public override int Read(byte[] b,int o,int n){throw new NotSupportedException();}
        public override long Seek(long o,SeekOrigin s){throw new NotSupportedException();}public override void SetLength(long l){throw new NotSupportedException();}
        public override void Write(byte[] b,int o,int n){
            int h=Math.Min(n,head.Length-headCount);if(h>0){Buffer.BlockCopy(b,o,head,headCount,h);headCount+=h;}
            if(tail!=null&&n>0){
                if(n>=tail.Length){Buffer.BlockCopy(b,o+n-tail.Length,tail,0,tail.Length);tailCount=tail.Length;tailPos=0;}
                else{int part=Math.Min(n,tail.Length-tailPos);Buffer.BlockCopy(b,o,tail,tailPos,part);if(part<n)Buffer.BlockCopy(b,o+part,tail,0,n-part);tailPos=(tailPos+n)%tail.Length;tailCount=Math.Min(tail.Length,tailCount+n);}
            }
            if(ext==".png"&&pngError==null)Png(b,o,n);
            total+=n;
        }
        static uint BE(byte[] b,int p){return (uint)(b[p]<<24|b[p+1]<<16|b[p+2]<<8|b[p+3]);}
        void Png(byte[] b,int o,int n){
            if(total<8){int skip=(int)Math.Min(n,8-total);o+=skip;n-=skip;}
            while(n>0&&pngError==null){
                if(pngEnd){pngError="Bytes remain after PNG IEND.";return;}
                if(!pngInChunk){
                    int take=Math.Min(n,8-pngHeaderCount);Buffer.BlockCopy(b,o,pngHeader,pngHeaderCount,take);pngHeaderCount+=take;o+=take;n-=take;
                    if(pngHeaderCount<8)continue;
                    pngRemaining=BE(pngHeader,0);chunkType=Encoding.ASCII.GetString(pngHeader,4,4);
                    if(pngRemaining>int.MaxValue||(pngChunks==0&&(chunkType!="IHDR"||pngRemaining!=13))||(chunkType=="IEND"&&pngRemaining!=0)){
                        pngError="Invalid PNG chunk length/order.";return;
                    }
                    crc=0xffffffff;for(int i=4;i<8;i++)crc=crcTable[(crc^pngHeader[i])&255]^(crc>>8);
                    pngInChunk=true;pngCrcCount=0;
                }
                if(pngRemaining>0&&n>0){
                    int take=(int)Math.Min(n,pngRemaining);for(int i=0;i<take;i++)crc=crcTable[(crc^b[o+i])&255]^(crc>>8);
                    n-=take;o+=take;pngRemaining-=take;
                }
                if(pngRemaining==0&&n>0){
                    int take=Math.Min(n,4-pngCrcCount);Buffer.BlockCopy(b,o,pngCrc,pngCrcCount,take);pngCrcCount+=take;o+=take;n-=take;
                    if(pngCrcCount==4){
                        if((crc^0xffffffff)!=BE(pngCrc,0)){pngError="PNG "+chunkType+" chunk CRC mismatch.";return;}
                        pngChunks++;pngEnd=chunkType=="IEND";pngHeaderCount=0;pngInChunk=false;
                    }
                }
            }
        }
        bool At(int offset,params byte[] x){if(offset<0||offset>headCount-x.Length)return false;for(int i=0;i<x.Length;i++)if(head[offset+i]!=x[i])return false;return true;}
        bool Ascii(int offset,string s){return At(offset,Encoding.ASCII.GetBytes(s));}
        static bool Contains(byte[] hay,int length,byte[] needle){for(int i=0;i<=length-needle.Length;i++){bool ok=true;for(int j=0;j<needle.Length;j++)if(hay[i+j]!=needle[j]){ok=false;break;}if(ok)return true;}return false;}
        byte[] Tail(){
            var b=new byte[tailCount];if(tailCount==0)return b;int start=(tailPos-tailCount+tail.Length)%tail.Length;
            int first=Math.Min(tailCount,tail.Length-start);Buffer.BlockCopy(tail,start,b,0,first);if(first<tailCount)Buffer.BlockCopy(tail,0,b,first,tailCount-first);return b;
        }
        public string Finish(out bool warning){
            string error=null,check=null;
            if(ext==".png"){check="PNG chunk CRC checks";if(!At(0,137,80,78,71,13,10,26,10))error="PNG signature not found.";else if(pngError!=null)error=pngError;else if(!pngEnd)error="PNG IEND missing or incomplete chunk.";}
            else if(ext==".jpg"||ext==".jpeg"){check="JPEG header/end marker";var t=Tail();if(!At(0,255,216,255)||!Contains(t,t.Length,new byte[]{255,217}))error="JPEG start or end marker missing.";}
            else if(ext==".gif"){check="GIF header/trailer";var t=Tail();if(!(Ascii(0,"GIF87a")||Ascii(0,"GIF89a"))||t.Length==0||t[t.Length-1]!=0x3B)error="GIF header or trailer unexpected.";}
            else if(ext==".pdf"){check="PDF header/EOF marker";var t=Tail();if(!Contains(head,headCount,Encoding.ASCII.GetBytes("%PDF-"))||!Contains(t,t.Length,Encoding.ASCII.GetBytes("%%EOF")))error="PDF header or end-of-file marker missing.";}
            else if(IsZip()){
                check="ZIP container signatures";var t=Tail();
                if(!(At(0,80,75,3,4)||At(0,80,75,5,6)||At(0,80,75,7,8))||!Contains(t,t.Length,new byte[]{80,75,5,6}))error="ZIP/container opening or end-of-central-directory signature missing.";
            }else if(ext==".wav"){
                check="WAV header/declared RIFF size";
                if(!((Ascii(0,"RIFF")||Ascii(0,"RF64")||Ascii(0,"RIFX"))&&Ascii(8,"WAVE")))error="Unexpected WAV container header.";
                else if(Ascii(0,"RIFF")&&(long)BitConverter.ToUInt32(head,4)+8>expected)error="WAV declares more data than file length.";
            }else if(ext==".mp4"||ext==".mov"||ext==".m4v"){
                check="ISO/QuickTime first box";
                if(headCount<8)error="Video container header too short.";
                else{
                    uint size=BE(head,0);
                    if(size!=0&&size!=1&&(size<8||size>expected))error="First video box size exceeds file bounds.";
                    else if(size==1&&(headCount<16||((ulong)BE(head,8)<<32|BE(head,12))>(ulong)expected||((ulong)BE(head,8)<<32|BE(head,12))<16))error="Invalid extended video box size.";
                    else if(!(Ascii(4,"ftyp")||Ascii(4,"moov")||Ascii(4,"mdat")||Ascii(4,"free")||Ascii(4,"skip")||Ascii(4,"wide")||Ascii(4,"moof")||Ascii(4,"styp")||Ascii(4,"uuid")))error="Unexpected first video container box.";
                }
            }
            warning=error!=null;
            return warning?"Logical bytes read; format warning: "+error+" (not proof of corruption).":check!=null?"Logical bytes read; "+check+" passed (not full content validation).":"Logical bytes read; no format-specific check for this type.";
        }
    }
}

