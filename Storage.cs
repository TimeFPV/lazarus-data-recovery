using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskRescue {
    internal static class Native {
        const uint Read = 0x80000000, Share = 3;
        const uint OpenExisting = 3;
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError=true)]
        internal static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input, int inputBytes, [Out] byte[] output, int outputBytes, out int result, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError=true)]
        internal static extern bool SetFilePointerEx(SafeFileHandle handle, long offset, out long position, uint method);
        [DllImport("kernel32.dll", SetLastError=true)]
        internal static extern bool ReadFile(SafeFileHandle handle, IntPtr buffer, int count, out int read, IntPtr overlapped);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern uint QueryDosDevice(string name, [Out] char[] result, int size);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool GetVolumePathName(string path, StringBuilder result, int size);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder result, int size);
        internal static IOException Error(string message) { int n=Marshal.GetLastWin32Error(); return new IOException(message + " [Win32 "+n+"]: " + new Win32Exception(n).Message); }
        internal static SafeFileHandle OpenRead(string path){return OpenAccess(path,Read);}
        internal static SafeFileHandle OpenQuery(string path){return OpenAccess(path,0);}
        static SafeFileHandle OpenAccess(string path,uint access) {
            var h = CreateFile(path, access, Share, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if(h.IsInvalid) { var e = Error("Cannot open " + path + " read-only (physical drives usually require administrator rights)"); h.Dispose(); throw e; }
            return h;
        }
        internal static byte[] Ioctl(SafeFileHandle h, uint code, int size) {
            var b = new byte[size]; int returned;
            if(!DeviceIoControl(h,code,IntPtr.Zero,0,b,b.Length,out returned,IntPtr.Zero)) throw Error("Disk information unavailable (0x"+code.ToString("X")+")");
            if(returned < 0 || returned > size) throw new IOException("Invalid disk information.");
            Array.Resize(ref b,returned); return b;
        }
        internal static byte[] Property(SafeFileHandle h,uint property,int size) {
            var input=new byte[12];Buffer.BlockCopy(BitConverter.GetBytes(property),0,input,0,4);
            var p=Marshal.AllocHGlobal(input.Length);
            try{
                Marshal.Copy(input,0,p,input.Length);var b=new byte[size];int n;
                if(!DeviceIoControl(h,0x002D1400,p,input.Length,b,b.Length,out n,IntPtr.Zero))throw Error("Storage property "+property+" unavailable");
                if(n<0||n>b.Length)throw new IOException("Invalid storage property size.");Array.Resize(ref b,n);return b;
            }finally{Marshal.FreeHGlobal(p);}
        }
        internal static int[] PhysicalNumbers() {
            var names = new char[65536]; uint n = QueryDosDevice(null,names,names.Length);
            if(n == 0) throw Error("Unable to list disk devices");
            var list = new List<int>();
            foreach(var entry in new string(names,0,(int)n).Split('\0')) {
                int i;
                if(entry.StartsWith("PhysicalDrive",StringComparison.OrdinalIgnoreCase) && int.TryParse(entry.Substring(13),out i) && i>=0) list.Add(i);
            }
            return list.Distinct().OrderBy(x=>x).ToArray();
        }
        internal static void ValidateDestination(string folder, int? sourceDisk) {
            folder = Path.GetFullPath(folder);
            if(!Directory.Exists(folder)) throw new IOException("Select an existing destination folder.");
            if(folder.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException("Network and device paths are not supported as destinations.");
            for(var d = new DirectoryInfo(folder); d != null; d = d.Parent) {
                if((d.Attributes & FileAttributes.ReparsePoint)!=0) throw new IOException("Choose a destination without junctions, symlinks or mounted-volume folders.");
            }
            if(!sourceDisk.HasValue) return;
            var root = new StringBuilder(1024); var volume = new StringBuilder(1024);
            if(!GetVolumePathName(folder, root, root.Capacity) || !GetVolumeNameForVolumeMountPoint(root.ToString(),volume,volume.Capacity))
                throw Error("Cannot verify destination is on a different physical disk");
            // Open the destination VOLUME read-only, only to ask Windows for its physical extents.
            string target=volume.ToString().TrimEnd('\\');
            byte[] extents;
            try{using(var handle=OpenQuery(target)){extents=Ioctl(handle,0x00560000,65536);}}
            catch(IOException){using(var handle=OpenRead(target)){extents=Ioctl(handle,0x00560000,65536);}}
            CheckExtents(extents,sourceDisk.Value);
        }
        internal static void CheckExtents(byte[] extents,int sourceDisk) {
            if(extents.Length<32) throw new IOException("Cannot verify destination disk extents.");
            uint count=BitConverter.ToUInt32(extents,0);
            if(count==0 || count>(extents.Length-8)/24) throw new IOException("Cannot verify every destination disk extent.");
            for(int i=0;i<count;i++) if(BitConverter.ToUInt32(extents,8+i*24)==(uint)sourceDisk) throw new IOException("Blocked: the destination is on the SAME physical disk as the source.");
        }
    }
    internal abstract class Source : IDisposable {
        public long Length {get;protected set;}
        public int Sector {get;protected set;}
        public int? DiskNumber {get;protected set;}
        public bool IsDevice {get;protected set;}
        public bool IsVolume {get;protected set;}
        public void ValidateDestination(string folder){
            if(IsDevice&&!DiskNumber.HasValue)throw new IOException("Cannot prove which physical disk contains the source; recover from a complete raw image instead.");
            Native.ValidateDestination(folder,DiskNumber);
        }
        public virtual IEnumerable<long> WindowsOffsets(){return new long[0];}
        public virtual string CloneIdentity {get{return null;}}
        public virtual string HealthPrediction(){return "Failure prediction applies to physical devices, not image files.";}
        public string Label {get;protected set;}
        public abstract void ReadAt(long offset,byte[] dest,int start,int count);
        public byte[] ReadAt(long offset,int count) { var b = new byte[count]; ReadAt(offset,b,0,count); return b; }
        protected void Check(long offset,byte[] dest,int start,int count) {
            if(offset<0 || count<0 || offset>Length-count || start<0 || start>dest.Length-count) throw new IOException("Read outside source bounds.");
        }
        public abstract void Dispose();
    }
    internal sealed class FileSource : Source {
        readonly FileStream stream; readonly CloneInfo cloneInfo; readonly string identity;
        public override string CloneIdentity {get{return identity;}}
        public FileSource(string path) {
            path=Path.GetFullPath(path);cloneInfo=CloneEngine.ImageInfo(path); stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read); Length=stream.Length; Sector=cloneInfo==null?512:cloneInfo.Sector; Label=path; identity="file|"+path.ToUpperInvariant()+"|"+File.GetLastWriteTimeUtc(path).Ticks+"|"+File.GetCreationTimeUtc(path).Ticks; if(cloneInfo!=null&&cloneInfo.GapBlocks>0)Label+=" (Clone has "+cloneInfo.GapBlocks+" mapped unreadable ranges)";
        }
        public override void ReadAt(long offset,byte[] dest,int start,int count) {
            Check(offset,dest,start,count);
            if(cloneInfo!=null&&count>0&&cloneInfo.Gaps.Count>0){int low=0,high=cloneInfo.Gaps.Count;while(low<high){int mid=low+(high-low)/2;var g=cloneInfo.Gaps[mid];if(g.Start+g.Length<=offset)low=mid+1;else high=mid;}if(low<cloneInfo.Gaps.Count&&cloneInfo.Gaps[low].Start<offset+count)throw new IOException("Read intersects an unreadable range recorded in the Lazarus Clone map.");}
            stream.Position=offset;
            while(count>0) { int n=stream.Read(dest,start,count); if(n==0) throw new EndOfStreamException(); count-=n; start+=n; }
        }
        public override void Dispose(){stream.Dispose();}
    }
    internal sealed class DiskSource : Source {
        readonly SafeFileHandle handle;
        public DiskSource(int disk):this(DeviceChoice.Manual(disk.ToString())){}
        public DiskSource(DeviceChoice choice) {
            IsDevice=true; IsVolume=choice.Volume;
            var options=new[]{choice.Path,choice.Alternative}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase);
            var errors=new List<string>();
            foreach(string path in options){
                SafeFileHandle h=null;
                try{
                    h=Native.OpenRead(path);
                    int? actual=IsVolume?Devices.VolumeDiskNumber(h):Devices.Number(h);
                    if(choice.Number.HasValue&&actual.HasValue&&actual.Value!=choice.Number.Value)throw new IOException("Device number changed; refresh the device list.");
                    // Never treat a multi-extent/unknown source volume as an image.
                    if(!actual.HasValue&&!IsVolume&&choice.Number.HasValue&&path.Equals(@"\\.\PhysicalDrive"+choice.Number.Value,StringComparison.OrdinalIgnoreCase))actual=choice.Number;
                    if(!actual.HasValue&&IsVolume)throw new IOException("Cannot verify a single physical disk for this volume. Choose the physical disk instead.");
                    int sector;long len;Devices.Geometry(h,out sector,out len);
                    Sector=sector;Length=len;DiskNumber=actual;Label=choice.ToString();
                    handle=h;h=null;return;
                }catch(IOException ex){errors.Add(path+": "+ex.Message);}
                finally{if(h!=null)h.Dispose();}
            }
            throw new IOException("All read-only device-open attempts failed. "+string.Join("\r\n",errors));
        }
        public override string CloneIdentity {get{return IsVolume?null:Devices.CloneDeviceIdentity(handle);}}
        internal void RequireDirectOffline(){if((DirectSafety.Attributes(handle)&1)==0)throw new IOException("Source became online; clone stopped to avoid inconsistent data.");}
        internal DirectDiskInfo DirectInfo(){if(IsVolume||!DiskNumber.HasValue)throw new IOException("Select an identifiable physical disk, not a raw volume.");return DirectSafety.Inspect(handle,DiskNumber.Value);}
        public override string HealthPrediction(){
            if(IsVolume)return "Select the physical disk, not a raw drive letter, to query failure prediction.";
            try{
                var b=Native.Ioctl(handle,0x002D1100,516);
                if(b.Length<516)return "Failure-prediction response incomplete. Health unknown.";
                return BitConverter.ToUInt32(b,0)!=0?"WARNING: Device reports a failure prediction. Stop further scans and prioritize recovery.":"Device reports no current failure prediction. This does not establish that the disk is healthy.";
            }catch(IOException ex){return "Failure prediction unavailable (often unsupported by the device/USB bridge). Health unknown. "+ex.Message;}
        }
        public override IEnumerable<long> WindowsOffsets(){
            if(IsVolume)return new long[0];
            try{
                // DRIVE_LAYOUT_INFORMATION_EX: 48-byte header, 144-byte PARTITION_INFORMATION_EX.
                var b=Native.Ioctl(handle,0x00070050,65536);
                if(b.Length<48)return new long[0];uint count=BitConverter.ToUInt32(b,4);
                if(count>(b.Length-48)/144)return new long[0];
                var found=new List<long>();
                for(int i=0;i<count;i++){
                    int at=48+i*144;long offset=BitConverter.ToInt64(b,at+8),len=BitConverter.ToInt64(b,at+16);
                    if(offset>=0&&len>0&&offset<=Length-len)found.Add(offset);
                }
                return found;
            }catch(IOException){return new long[0];}
        }
        public override void ReadAt(long offset,byte[] dest,int start,int count) {
            Check(offset,dest,start,count); if(count==0)return;
            long aligned=offset-offset%Sector;
            int lead=(int)(offset-aligned);
            int bytes=checked(((lead+count+Sector-1)/Sector)*Sector);
            long actual; int n;
            // Align the address as well as the file offset and size for noncached storage drivers.
            IntPtr allocation=Marshal.AllocHGlobal(checked(bytes+65535));
            try {
                IntPtr buffer=new IntPtr((allocation.ToInt64()+65535)&~65535L);
                if(!Native.SetFilePointerEx(handle,aligned,out actual,0) || actual!=aligned) throw Native.Error("Seek failed at "+offset);
                if(!Native.ReadFile(handle,buffer,bytes,out n,IntPtr.Zero)) throw Native.Error("Unreadable disk region at byte "+offset);
                if(n!=bytes)throw new IOException("Short disk read at byte "+offset);
                Marshal.Copy(IntPtr.Add(buffer,lead),dest,start,count);
            } finally { Marshal.FreeHGlobal(allocation); }
        }
        public override void Dispose(){handle.Dispose();}
    }
    internal static class Partitions {
        public static List<IRecoveryVolume> Find(Source src,long? manual,Action<string> diagnostic=null) {
            var found = new List<IRecoveryVolume>(); var seen = new HashSet<long>();
            Action<string> note=diagnostic??(x=>{});
            Action<long> add = offset => {
                if(offset<0 || offset>src.Length-512 || seen.Count>=256 || !seen.Add(offset))return;
                try {
                    byte[] boot=src.ReadAt(offset,512);
                    string sig=Encoding.ASCII.GetString(boot,3,8);
                    IRecoveryVolume volume;
                    if(sig=="NTFS    ")volume=new Ntfs(src,offset);
                    else if(sig=="EXFAT   ")volume=new FatVolume(src,offset,true);
                    else if(sig=="-FVE-FS-"){note("Byte "+offset+": BitLocker-encrypted volume (not supported).");return;}
                    else volume=new FatVolume(src,offset,false);
                    found.Add(volume);note("Byte "+offset+": "+volume.FileSystem+" boot record recognized.");
                }catch(IOException ex){note("Byte "+offset+": "+ex.Message);}
                catch(OverflowException){note("Byte "+offset+": invalid volume geometry.");}
            };
            Action<long> backup=offset=>{
                if(offset<0||offset>src.Length-512||found.Any(v=>v.Offset==offset))return;
                foreach(int sec in src.IsDevice?new[]{src.Sector}:new[]{512,4096}){
                    foreach(bool ex in new[]{true,false}){
                        try{
                            long at=checked(offset+(ex?12L:6L)*sec);
                            if(at>src.Length-512)continue;
                            var boot=src.ReadAt(at,512);
                            if(ex&&Encoding.ASCII.GetString(boot,3,8)!="EXFAT   ")continue;
                            if(!ex&&Encoding.ASCII.GetString(boot,82,8)!="FAT32   ")continue;
                            var volume=new FatVolume(src,offset,ex,at);
                            if(!ex&&volume.FileSystem!="FAT32")continue;
                            found.Add(volume);note("Byte "+offset+": "+volume.FileSystem+" recognized using backup boot sector.");return;
                        }catch(IOException){}catch(OverflowException){}
                    }
                }
            };
            if(manual.HasValue){add(manual.Value);if(found.Count==0)backup(manual.Value);return found;}
            add(0);
            if(src.IsVolume){if(found.Count==0)backup(0);return found;}
            foreach(long start in src.WindowsOffsets())add(start);
            // Disk geometry is definitive for a physical source; raw image may use either sector size.
            var sizes=src.IsDevice?new[]{src.Sector}:new[]{512,4096};
            foreach(int sector in sizes) {
                byte[] mbr;
                try{mbr=src.ReadAt(0,512);}catch(IOException){continue;}
                if(mbr[510]==0x55 && mbr[511]==0xAA) {
                    for(int i=0;i<4;i++) {
                        int p=446+i*16; byte type=mbr[p+4]; uint start=BitConverter.ToUInt32(mbr,p+8);
                        if(type!=0 && type!=0xEE && start>0) {
                            if(type==5||type==0xF||type==0x85) {
                                long ebase=(long)start*sector, next=ebase; var visited=new HashSet<long>();
                                for(int j=0;j<128 && next>=0 && next<=src.Length-512 && visited.Add(next);j++) {
                                    try {
                                        var e=src.ReadAt(next,512);
                                        if(e[510]!=0x55||e[511]!=0xAA)break;
                                        uint rel=BitConverter.ToUInt32(e,454);
                                        if(e[450]!=0&&rel>0)add(checked(next+(long)rel*sector));
                                        uint link=BitConverter.ToUInt32(e,470);
                                        if(e[466]==0||link==0)break;
                                        next=checked(ebase+(long)link*sector);
                                    } catch(IOException){break;}catch(OverflowException){break;}
                                }
                            } else add((long)start*sector);
                        }
                    }
                }
                // Primary and backup GPT. Bound the entry array before reading it.
                foreach(long header in new[]{(long)sector,src.Length-sector}) {
                    try {
                        if(header<0||header>src.Length-sector)continue;
                        var g=src.ReadAt(header,sector);
                        if(Encoding.ASCII.GetString(g,0,8)!="EFI PART")continue;
                        ulong lba=BitConverter.ToUInt64(g,72);
                        uint total=BitConverter.ToUInt32(g,80), entry=BitConverter.ToUInt32(g,84);
                        if(total==0||total>4096||entry<128||entry>4096||lba>(ulong)(src.Length/sector))continue;
                        long start=checked((long)lba*sector); int len=checked((int)(total*entry));
                        if(start>src.Length-len)continue;
                        var table=src.ReadAt(start,len);
                        for(int i=0;i<total;i++){
                            int p=checked((int)(i*entry));
                            bool used=false; for(int j=0;j<16;j++)used|=table[p+j]!=0;
                            if(!used)continue;
                            ulong first=BitConverter.ToUInt64(table,p+32),last=BitConverter.ToUInt64(table,p+40);
                            if(first>0&&first<=last&&last<(ulong)(src.Length/sector)) add(checked((long)first*sector));
                        }
                    }catch(IOException){}catch(OverflowException){}
                }
            }
            if(found.Count==0){
                foreach(long candidate in new[]{1048576L,2097152L,63L*512,2048L*src.Sector})add(candidate);
                if(found.Count==0)foreach(long candidate in seen.Take(12).ToArray())backup(candidate);
            }
            return found.OrderBy(x=>x.Offset).ToList();
        }
    }
}





