using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Management;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskRescue {
    internal sealed class DeviceChoice {
        public int? Number; public string Path, Alternative, Model, Bus, Letters; public long Size; public bool Volume;
        public override string ToString() {
            string kind=Volume?Model:(Number.HasValue?"Disk "+Number.Value:"Disk interface");
            string desc=Volume?"Raw volume":Model;
            return kind+(string.IsNullOrWhiteSpace(desc)?"":" | "+desc)+(Size>0?" | "+FormatSize(Size):"")+
                (string.IsNullOrWhiteSpace(Bus)?"":" | "+Bus)+(Volume||string.IsNullOrWhiteSpace(Letters)?"":" | "+Letters);
        }
        public static string FormatSize(long size){return size>=1000000000000L?(size/1e12).ToString("0.##")+" TB":size>=1000000000L?(size/1e9).ToString("0.##")+" GB":(size/1e6).ToString("0.##")+" MB";}
        public static DeviceChoice Manual(string s) {
            s=(s??"").Trim();int n;
            if(s.StartsWith("Disk ",StringComparison.OrdinalIgnoreCase))s=s.Substring(5).Trim();
            if(int.TryParse(s,out n)&&n>=0)return new DeviceChoice{Number=n,Path=@"\\.\PhysicalDrive"+n};
            if(s.Length==2&&char.IsLetter(s[0])&&s[1]==':')return new DeviceChoice{Volume=true,Path=@"\\.\"+s.ToUpperInvariant(),Model=s.ToUpperInvariant(),Letters=s.ToUpperInvariant()};
            return null;
        }
    }
    internal sealed class DeviceInventory {
        public List<DeviceChoice> Devices=new List<DeviceChoice>();
        public List<string> Notes=new List<string>();
    }
    internal static class Devices {
        static Guid diskGuid=new Guid("53F56307-B6BF-11D0-94F2-00A0C91EFB8B");
        [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_Device_Interface_List_SizeW",CharSet=CharSet.Unicode)]
        static extern uint CMSize(out uint chars,ref Guid kind,string device,uint flags);
        [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_Device_Interface_ListW",CharSet=CharSet.Unicode)]
        static extern uint CMList(ref Guid kind,string device,IntPtr buffer,uint chars,uint flags);
        [DllImport("kernel32.dll")] static extern uint GetLogicalDrives();
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern uint GetDriveType(string root);
        internal static string[] Interfaces(){
            for(int attempt=0;attempt<3;attempt++){
                uint count;uint code=CMSize(out count,ref diskGuid,null,0);
                if(code!=0)throw new IOException("PnP disk list query returned CONFIGRET 0x"+code.ToString("X"));
                if(count<=1)return new string[0];if(count>2000000)throw new IOException("Invalid PnP list length.");
                var ptr=Marshal.AllocHGlobal(checked((int)count*2));
                try{
                    code=CMList(ref diskGuid,null,ptr,count,0);
                    if(code==0)return Marshal.PtrToStringUni(ptr,(int)count).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
                    if(code!=0x1A)throw new IOException("PnP disk enumeration returned CONFIGRET 0x"+code.ToString("X"));
                }finally{Marshal.FreeHGlobal(ptr);}
            }
            throw new IOException("Device list changed during enumeration; refresh again.");
        }
        internal static int? Number(SafeFileHandle h) {
            try{
                byte[] b=Native.Ioctl(h,0x002D1080,32);
                uint n=b.Length>=12?BitConverter.ToUInt32(b,4):uint.MaxValue;
                return n<=int.MaxValue?(int?)n:null;
            }catch(IOException){return null;}
        }
        internal static int? VolumeDiskNumber(SafeFileHandle h){
            try {
                var b=Native.Ioctl(h,0x00560000,65536);
                if(b.Length<32||BitConverter.ToUInt32(b,0)!=1)return null;
                uint n=BitConverter.ToUInt32(b,8);
                return n<=int.MaxValue?(int?)n:null;
            }catch(IOException){return null;}
        }
        static string CString(byte[] b,int offset){
            if(offset<36||offset>=b.Length)return "";
            int end=offset;while(end<b.Length&&b[end]!=0&&end-offset<160)end++;
            return Encoding.ASCII.GetString(b,offset,end-offset).Trim();
        }
        static string BusName(uint n) {
            string[] names={"","SCSI","ATAPI","ATA","IEEE 1394","SSA","Fibre","USB","RAID","iSCSI","SAS","SATA","SD","MMC","Virtual","File-backed","Storage Spaces","NVMe","SCM","UFS"};
            return n<names.Length?names[n]:"";
        }
        internal static string CloneDeviceIdentity(SafeFileHandle h) {
            try{
                var b=Native.Property(h,0,4096);if(b.Length<36)return null;
                string serial=CString(b,BitConverter.ToInt32(b,24)).ToUpperInvariant();
                if(serial.Length<5||serial.Distinct().Count()<2||serial=="UNKNOWN"||serial=="NONE"||serial=="123456789"||serial=="0123456789")return null;
                return "disk|"+CString(b,BitConverter.ToInt32(b,12))+"|"+CString(b,BitConverter.ToInt32(b,16))+"|"+serial;
            }catch(IOException){return null;}
        }
        internal static void Descriptor(SafeFileHandle h,DeviceChoice d) {
            try {
                var b=Native.Property(h,0,4096);
                if(b.Length<36)return;
                string model=(CString(b,BitConverter.ToInt32(b,12))+" "+CString(b,BitConverter.ToInt32(b,16))).Trim();
                if(model.Length>0)d.Model=model;
                string bus=BusName(BitConverter.ToUInt32(b,28));if(bus.Length>0)d.Bus=bus;
            }catch(IOException){}
        }
        internal static void Geometry(SafeFileHandle h,out int sector,out long length) {
            sector=0;length=0;
            var issues=new List<string>();
            try{
                var b=Native.Ioctl(h,0x000700A0,4096);
                if(b.Length>=32){sector=BitConverter.ToInt32(b,20);length=BitConverter.ToInt64(b,24);}
            }catch(IOException ex){issues.Add("Geometry EX: "+ex.Message);}
            if(sector<512)try{
                var b=Native.Ioctl(h,0x00070000,64);if(b.Length>=24)sector=BitConverter.ToInt32(b,20);
            }catch(IOException ex){issues.Add("Geometry: "+ex.Message);}
            if(sector<512)try{
                var b=Native.Property(h,6,128);if(b.Length>=28)sector=BitConverter.ToInt32(b,16);
            }catch(IOException ex){issues.Add("Sector alignment: "+ex.Message);}
            try{
                var b=Native.Ioctl(h,0x0007405c,8);if(b.Length>=8&&BitConverter.ToInt64(b,0)>0)length=BitConverter.ToInt64(b,0);
            }catch(IOException ex){issues.Add("Length: "+ex.Message);}
            if((sector!=512&&sector!=4096)||length<=0||length%sector!=0)throw new IOException("Could not determine usable disk geometry (sector "+sector+", length "+length+"). "+string.Join(" | ",issues));
        }
        static string ModelFromPath(string path){
            string[] p=path.Split('#');return p.Length>1?p[1].Replace('&',' ').Replace('_',' '):"PnP storage device";
        }
        internal static DeviceInventory Inventory(){
            var inv=new DeviceInventory();var byNum=new Dictionary<int,DeviceChoice>();var unknown=new List<DeviceChoice>();
            try{
                foreach(string path in Interfaces()){
                    var d=new DeviceChoice{Path=path,Model=ModelFromPath(path)};
                    try{
                        using(var h=Native.OpenQuery(path)){
                            d.Number=Number(h);Descriptor(h,d);
                            try {int s;long len;Geometry(h,out s,out len);d.Size=len;} catch(IOException){}
                        }
                    }catch(IOException ex){inv.Notes.Add("PnP interface identified but query unavailable: "+d.Model+" ("+ex.Message.Replace(path,"device interface")+")");}
                    if(d.Number.HasValue){
                        d.Alternative=@"\\.\PhysicalDrive"+d.Number.Value;
                        byNum[d.Number.Value]=d;
                    }else unknown.Add(d);
                }
                inv.Notes.Add("PnP disk interfaces: "+(byNum.Count+unknown.Count));
            }catch(Exception ex){inv.Notes.Add("PnP enumeration: "+ex.Message);}
            try{
                var options=new EnumerationOptions{ReturnImmediately=true,Timeout=TimeSpan.FromSeconds(5),Rewindable=false};
                using(var search=new ManagementObjectSearcher(@"root\cimv2","SELECT Index,Model,Size,InterfaceType,DeviceID FROM Win32_DiskDrive",options))
                using(var items=search.Get()){
                    int count=0;
                    foreach(ManagementObject item in items)using(item){
                        if(item["Index"]==null)continue;
                        uint id=Convert.ToUInt32(item["Index"]);if(id>int.MaxValue)continue;
                        int n=(int)id;DeviceChoice d;
                        if(!byNum.TryGetValue(n,out d)){d=new DeviceChoice{Number=n,Path=@"\\.\PhysicalDrive"+n};byNum[n]=d;}
                        string model=Convert.ToString(item["Model"]);if(!string.IsNullOrWhiteSpace(model))d.Model=model;
                        if(string.IsNullOrWhiteSpace(d.Bus))d.Bus=Convert.ToString(item["InterfaceType"]);
                        if(d.Size<=0&&item["Size"]!=null){ulong sz=Convert.ToUInt64(item["Size"]);if(sz<=long.MaxValue)d.Size=(long)sz;}
                        count++;
                    }
                    inv.Notes.Add("WMI physical disks: "+count);
                }
            }catch(Exception ex){inv.Notes.Add("WMI enumeration: "+ex.Message);}
            try{
                var nums=Native.PhysicalNumbers();foreach(int n in nums)if(!byNum.ContainsKey(n))byNum[n]=new DeviceChoice{Number=n,Path=@"\\.\PhysicalDrive"+n};
                inv.Notes.Add("PhysicalDrive aliases: "+nums.Length);
            }catch(Exception ex){inv.Notes.Add("Alias enumeration: "+ex.Message);}
            // Query drive-letter device metadata, never directory contents or mounted filesystem labels.
            uint mask=GetLogicalDrives();
            for(int i=0;i<26;i++)if((mask&(1u<<i))!=0){
                string letter=((char)('A'+i))+":";
                uint type=GetDriveType(letter+"\\");
                if(type!=2&&type!=3)continue;
                var d=DeviceChoice.Manual(letter);
                try{using(var h=Native.OpenQuery(d.Path)){
                    d.Number=VolumeDiskNumber(h);
                    try{int s;long len;Geometry(h,out s,out len);d.Size=len;}catch(IOException){}
                }}catch(IOException){}
                if(d.Number.HasValue){
                    DeviceChoice disk;
                    if(!byNum.TryGetValue(d.Number.Value,out disk)){
                        disk=new DeviceChoice{Number=d.Number,Path=@"\\.\PhysicalDrive"+d.Number.Value};byNum[d.Number.Value]=disk;
                    }
                    disk.Letters=string.IsNullOrEmpty(disk.Letters)?letter:disk.Letters+", "+letter;
                }
                inv.Devices.Add(d);
            }
            inv.Devices.InsertRange(0,byNum.Values.OrderBy(x=>x.Number).Concat(unknown));
            return inv;
        }
    }
}


