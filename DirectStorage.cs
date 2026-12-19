using System;
using System.IO;
using System.Linq;
using System.Management;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskRescue {
    // Native writing exists only behind the explicitly confirmed whole-disk clone path.
    internal sealed class DirectDiskInfo {
        public int Number,Sector;
        public long Length;
        public string Identity,Model,Serial;
        public bool Offline,ReadOnly,Boot,System,Clustered,BootFrom;
        public string Describe(){
            return "Disk "+Number+" | "+Model+" | "+DeviceChoice.FormatSize(Length)+" ("+Length.ToString("N0")+" bytes) | "+Sector+"-byte sectors\r\nSerial: "+Serial+" | "+(Offline?"OFFLINE":"ONLINE")+(ReadOnly?" / read-only":"")+(Boot||System||BootFrom?" / BOOT OR SYSTEM":"")+(Clustered?" / clustered":"");
        }
        public string Fingerprint(){return Number+"|"+Sector+"|"+Length+"|"+Identity;}
    }
    internal static class DirectSafety {
        static object Required(ManagementBaseObject m,string name){var v=m[name];if(v==null)throw new IOException("Windows did not provide disk property "+name+".");return v;}
        static bool Flag(ManagementBaseObject m,string name){return Convert.ToBoolean(Required(m,name));}
        internal static ulong Attributes(SafeFileHandle h){
            // IOCTL_DISK_GET_DISK_ATTRIBUTES, CTL_CODE(IOCTL_DISK_BASE,0x003c,METHOD_BUFFERED,FILE_ANY_ACCESS)
            var b=Native.Ioctl(h,0x000700f0,16);
            if(b.Length<16||BitConverter.ToUInt32(b,0)<16)throw new IOException("Disk attributes unavailable or incomplete; cannot prove the drive is offline.");
            return BitConverter.ToUInt64(b,8);
        }
        internal static DirectDiskInfo Inspect(SafeFileHandle h,int expected){
            int? number=Devices.Number(h);
            if(!number.HasValue||number.Value!=expected)throw new IOException("Physical disk identity changed or could not be verified.");
            int sector;long length;Devices.Geometry(h,out sector,out length);
            var id=Devices.CloneDeviceIdentity(h);
            if(string.IsNullOrEmpty(id))throw new IOException("Device did not expose a usable serial identity. Direct clone is blocked; use image-file recovery instead.");
            ulong attrs=Attributes(h);
            var opt=new EnumerationOptions{ReturnImmediately=true,Rewindable=false,Timeout=TimeSpan.FromSeconds(8)};
            try{
                using(var q=new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage","SELECT Number,FriendlyName,SerialNumber,Size,LogicalSectorSize,IsOffline,IsReadOnly,IsBoot,IsSystem,IsClustered,BootFromDisk FROM MSFT_Disk WHERE Number = "+expected,opt))
                using(var rows=q.Get()){
                    DirectDiskInfo info=null;
                    foreach(ManagementObject row in rows)using(row){
                        if(info!=null)throw new IOException("More than one Windows storage record matched the disk.");
                        if(Convert.ToInt32(Required(row,"Number"))!=expected||Convert.ToUInt64(Required(row,"Size"))!=(ulong)length||Convert.ToUInt32(Required(row,"LogicalSectorSize"))!=(uint)sector)throw new IOException("Disk geometry differs between device and Windows inventory.");
                        info=new DirectDiskInfo{Number=expected,Sector=sector,Length=length,Identity=id,
                            Model=Convert.ToString(row["FriendlyName"]),Serial=id.Split('|').Last(),
                            Offline=Flag(row,"IsOffline")&&(attrs&1)!=0,
                            ReadOnly=Flag(row,"IsReadOnly")||(attrs&2)!=0,
                            Boot=Flag(row,"IsBoot"),System=Flag(row,"IsSystem"),Clustered=Flag(row,"IsClustered"),BootFrom=Flag(row,"BootFromDisk")};
                    }
                    if(info==null)throw new IOException("Windows storage API could not identify this physical disk.");
                    return info;
                }
            }catch(ManagementException ex){throw new IOException("Windows storage safety checks unavailable: "+ex.Message,ex);}
            catch(UnauthorizedAccessException ex){throw new IOException("Windows storage safety checks denied: "+ex.Message,ex);}
        }
        internal static DirectDiskInfo InspectTarget(int number){
            if(number<0)throw new IOException("Invalid disk number.");
            using(var h=Native.OpenRead(@"\\.\PhysicalDrive"+number))return Inspect(h,number);
        }
        internal static void Validate(DirectDiskInfo source,DirectDiskInfo target){
            if(source==null||target==null||source.Number<0||target.Number<0||string.IsNullOrEmpty(source.Identity)||string.IsNullOrEmpty(target.Identity))throw new IOException("Disk identities must be verified.");
            if(source.Number==target.Number||source.Identity==target.Identity)throw new IOException("BLOCKED: source and destination may be the same physical device.");
            if(source.Boot||source.System||source.BootFrom||source.Clustered)throw new IOException("Direct cloning the currently booted/system/clustered source is blocked. Shut down and connect that Windows disk as secondary storage on another Windows PC.");
            if(target.Boot||target.System||target.BootFrom||target.Clustered)throw new IOException("BLOCKED: target is a boot, system, configured boot, or clustered disk.");
            if(!source.Offline)throw new IOException("Source must be OFFLINE in Windows to ensure a consistent clone. Close programs, open Disk Management, and take only the non-system source disk offline, then re-open the source in Lazarus.");
            if(!target.Offline)throw new IOException("Destination must be OFFLINE in Windows. In Disk Management, right-click the correct destination disk label and choose Offline. Lazarus will not automatically unmount or offline a disk.");
            if(target.ReadOnly)throw new IOException("Destination is read-only; Lazarus will not clear write protection.");
            if((source.Sector!=512&&source.Sector!=4096)||target.Sector!=source.Sector)throw new IOException("The logical sector sizes must match (512 or 4096 bytes).");
            if(source.Length<=0||target.Length<source.Length||source.Length%source.Sector!=0||target.Length%target.Sector!=0)throw new IOException("The destination must have at least the exact byte capacity of the source. Smaller disks are not supported.");
        }
        internal static void RequireSame(DirectDiskInfo old,DirectDiskInfo current){
            if(old.Fingerprint()!=current.Fingerprint())throw new IOException("Disk identity or geometry changed after inspection. Nothing further will be written; inspect again.");
        }
    }
    internal interface ICloneTarget:IDisposable {
        long Length{get;} int Sector{get;}
        void WriteAt(long at,byte[] b,int count);
        void ReadAt(long at,byte[] b,int count);
        void Flush();
    }
    internal sealed class PhysicalCloneTarget:ICloneTarget {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr sa,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool WriteFile(SafeFileHandle handle,IntPtr buffer,int count,out int written,IntPtr overlapped);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool FlushFileBuffers(SafeFileHandle handle);
        SafeFileHandle handle; IntPtr allocation=IntPtr.Zero,buffer; readonly DirectDiskInfo expected;
        const int MaxBlock=4*1024*1024;
        public long Length{get{return expected.Length;}}public int Sector{get{return expected.Sector;}}
        // This constructor is called only after typed confirmation and fresh read-only safety checks.
        internal PhysicalCloneTarget(DirectDiskInfo source,DirectDiskInfo target){
            DirectSafety.Validate(source,target);expected=target;
            // OPEN_EXISTING + GENERIC_READ|GENERIC_WRITE, share read/write, write-through.
            var h=CreateFile(@"\\.\PhysicalDrive"+target.Number,0xC0000000,3,IntPtr.Zero,3,0x80000000,IntPtr.Zero);
            if(h.IsInvalid){var e=Native.Error("Windows refused write access to the offline destination disk");h.Dispose();throw e;}
            handle=h;
            try{
                var now=DirectSafety.Inspect(handle,target.Number);DirectSafety.RequireSame(target,now);DirectSafety.Validate(source,now);
                allocation=Marshal.AllocHGlobal(MaxBlock+65535);buffer=new IntPtr((allocation.ToInt64()+65535)&~65535L);
            }catch{Dispose();throw;}
        }
        void Check(long at,byte[] b,int count){
            if(count<=0||count>b.Length||count>MaxBlock||at<0||at>Length-count||at%Sector!=0||count%Sector!=0)throw new IOException("Unaligned or out-of-range destination access.");
        }
        void Seek(long at){
            long actual;if(!Native.SetFilePointerEx(handle,at,out actual,0)||actual!=at)throw Native.Error("Destination seek failed at "+at);
        }
        public void WriteAt(long at,byte[] b,int count){
            Check(at,b,count);
            ulong attrs=DirectSafety.Attributes(handle);
            if((attrs&1)==0||(attrs&2)!=0)throw new IOException("Target is no longer offline and writable; clone stopped before the next write.");
            Seek(at);Marshal.Copy(b,0,buffer,count);int n;
            if(!WriteFile(handle,buffer,count,out n,IntPtr.Zero)||n!=count)throw Native.Error("Destination write failed or was short at byte "+at);
        }
        public void ReadAt(long at,byte[] b,int count){
            Check(at,b,count);Seek(at);int n;
            if(!Native.ReadFile(handle,buffer,count,out n,IntPtr.Zero)||n!=count)throw Native.Error("Destination verification read failed at byte "+at);
            Marshal.Copy(buffer,b,0,count);
        }
        public void Flush(){if(!FlushFileBuffers(handle))throw Native.Error("Destination flush failed; clone not confirmed durable");}
        public void Dispose(){if(allocation!=IntPtr.Zero){Marshal.FreeHGlobal(allocation);allocation=IntPtr.Zero;}if(handle!=null){handle.Dispose();handle=null;}}
    }
}
