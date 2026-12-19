using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace DiskRescue {
    internal sealed partial class RescueForm{
        readonly TabControl cloneModes=new TabControl();
        readonly TabPage directCloneTab=new TabPage("Disk to disk"),imageCloneTab=new TabPage("Image file");
        readonly ComboBox directTargets=new ComboBox();
        readonly Button directRefresh=new Button(),directInspect=new Button(),directStart=new Button(),diskMgmt=new Button();
        readonly CheckBox verifyDirect=new CheckBox();
        readonly Label directSourceLabel=new Label(),directHint=new Label();
        readonly SurfaceMap directMap=new SurfaceMap();
        readonly TextBox directReport=new TextBox();
        DirectDiskInfo confirmedSource,confirmedTarget;DirectPlan confirmedPlan;
        Source directSourceRef;bool updatingTargets;string inventoryKey="";
        void BuildDirectClone(){
            directCloneTab.BackColor=Brand.Panel;
            var t=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new Padding(8)};
            t.RowStyles.Add(new RowStyle(SizeType.Absolute,30));t.RowStyles.Add(new RowStyle(SizeType.Absolute,30));t.RowStyles.Add(new RowStyle(SizeType.Absolute,40));t.RowStyles.Add(new RowStyle(SizeType.Absolute,46));t.RowStyles.Add(new RowStyle(SizeType.Absolute,40));t.RowStyles.Add(new RowStyle(SizeType.Absolute,22));t.RowStyles.Add(new RowStyle(SizeType.Absolute,47));t.RowStyles.Add(new RowStyle(SizeType.Percent,100));directCloneTab.Controls.Add(t);
            var title=new Label{Dock=DockStyle.Fill,ForeColor=Brand.Teal,Text="Lazarus Clone  |  Whole physical disk to disk",Font=new Font("Segoe UI",13,FontStyle.Bold),TextAlign=ContentAlignment.MiddleLeft};t.Controls.Add(title,0,0);
            directSourceLabel.Dock=DockStyle.Fill;directSourceLabel.ForeColor=Brand.Text;directSourceLabel.TextAlign=ContentAlignment.MiddleLeft;directSourceLabel.AutoEllipsis=true;directSourceLabel.Text="Source: Open a physical disk using the selector above.";t.Controls.Add(directSourceLabel,0,1);
            var row=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,RowCount=1,Margin=new Padding(0)};row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,100));row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,110));row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,155));
            row.Controls.Add(LabelFor("Destination"),0,0);directTargets.Dock=DockStyle.Fill;directTargets.DropDownStyle=ComboBoxStyle.DropDownList;row.Controls.Add(directTargets,1,0);ButtonStyle(directRefresh,"Refresh",false);ButtonStyle(diskMgmt,"Disk Management",false);row.Controls.Add(directRefresh,2,0);row.Controls.Add(diskMgmt,3,0);t.Controls.Add(row,0,2);
            directHint.Dock=DockStyle.Fill;directHint.ForeColor=Color.FromArgb(244,206,139);directHint.BackColor=Color.FromArgb(52,43,27);directHint.Padding=new Padding(6,2,6,2);directHint.TextAlign=ContentAlignment.MiddleLeft;directHint.Text="ERASE WARNING: every source byte will replace destination data. Both physical disks must be offline; never select your running Windows disk. Use Disk Management to check disk numbers.";t.Controls.Add(directHint,0,3);
            var cmds=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=1,ColumnCount=4,Margin=new Padding(0)};cmds.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,166));cmds.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,165));cmds.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,220));cmds.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            ButtonStyle(directInspect,"Inspect both disks",false);ButtonStyle(directStart,"Clone disk",true);verifyDirect.Text="Verify written blocks";verifyDirect.Checked=true;verifyDirect.Dock=DockStyle.Fill;cmds.Controls.Add(directInspect,0,0);cmds.Controls.Add(directStart,1,0);cmds.Controls.Add(verifyDirect,2,0);t.Controls.Add(cmds,0,4);
            var legend=LabelFor("Copy map  |  Teal: copied   Red: source read failure   Gray: not yet copied");legend.ForeColor=Brand.Muted;t.Controls.Add(legend,0,5);directMap.Dock=DockStyle.Fill;t.Controls.Add(directMap,0,6);ReportStyle(directReport);directReport.Text="Choose the destination, take both non-system disks offline in Windows, and inspect both devices. The destination is not opened for writing until you type an explicit erasure confirmation.";t.Controls.Add(directReport,0,7);
            directTargets.SelectedIndexChanged+=(s,e)=>{if(!updatingTargets){InvalidateDirect();UpdateDirectControls();}};
            directRefresh.Click+=async(s,e)=>{InvalidateDirect();inventoryKey="";await RefreshDisks();};
            diskMgmt.Click+=(s,e)=>{try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("diskmgmt.msc"){UseShellExecute=true});}catch(Exception ex){MessageBox.Show(this,"Open Disk Management using Win+X. "+ex.Message);}};
            directInspect.Click+=async(s,e)=>await InspectDirect();
            directStart.Click+=async(s,e)=>await StartDirect();
        }
        void InvalidateDirect(){confirmedSource=null;confirmedTarget=null;confirmedPlan=null;}
        void UpdateDirectControls(){
            bool ready=!busy&&source is DiskSource&&!source.IsVolume&&source.DiskNumber.HasValue;
            bool sourceChanged=directSourceRef!=source;if(sourceChanged){directSourceRef=source;InvalidateDirect();inventoryKey="";directMap.Cells=new int[100];directMap.Invalidate();directReport.Text="Select a different physical destination disk, then inspect both disks. Direct cloning requires an offline, non-system source and offline destination.";}
            directSourceLabel.Text=source==null?"Source: Open a physical disk using the selector above.":source.IsDevice&&!source.IsVolume?"Source: "+source.Label+" | "+source.Length.ToString("N0")+" bytes":"Source: "+source.Label+" (direct clone requires a physical disk, not a volume or image)";
            var current=sourceChanged?null:directTargets.SelectedItem as DeviceChoice;
            var list=disks.Items.OfType<DeviceChoice>().Where(d=>!d.Volume&&d.Number.HasValue&&(source==null||!source.DiskNumber.HasValue||d.Number.Value!=source.DiskNumber.Value)).GroupBy(d=>d.Number.Value).Select(g=>g.First()).OrderBy(d=>d.Number).ToArray();
            string key=string.Join(";",list.Select(d=>d.Number+":"+d.ToString()));
            // No automatic destination selection.
            if(key!=inventoryKey&&!updatingTargets){
                inventoryKey=key;updatingTargets=true;try{directTargets.Items.Clear();directTargets.Items.AddRange(list.Cast<object>().ToArray());directTargets.SelectedIndex=-1;if(current!=null){var found=list.FirstOrDefault(d=>d.Number==current.Number&&d.ToString()==current.ToString());if(found!=null)directTargets.SelectedItem=found;}InvalidateDirect();}finally{updatingTargets=false;}
            }
            directTargets.Enabled=!busy;directRefresh.Enabled=!busy;diskMgmt.Enabled=!busy;verifyDirect.Enabled=!busy;
            directInspect.Enabled=ready&&directTargets.SelectedItem is DeviceChoice;
            directStart.Enabled=ready&&confirmedPlan!=null&&confirmedTarget!=null&&directTargets.SelectedItem is DeviceChoice&&((DeviceChoice)directTargets.SelectedItem).Number==confirmedTarget.Number;
        }
        sealed class Inspection {
            public DirectDiskInfo Source,Target;public DirectPlan Plan;public string Error;
            public string Describe(){return "SOURCE (read only)\r\n"+(Source==null?"Not verified":Source.Describe())+"\r\n\r\nDESTINATION (will be overwritten)\r\n"+(Target==null?"Not verified":Target.Describe())+"\r\n\r\n"+(Plan!=null?Plan.Describe()+"\r\nREADY: type erasure confirmation to start.":("BLOCKED: "+Error));}
        }
        async Task InspectDirect(){
            var disk=source as DiskSource;var choice=directTargets.SelectedItem as DeviceChoice;
            if(disk==null||choice==null||!choice.Number.HasValue)return;
            InvalidateDirect();directMap.Cells=new int[100];directMap.Invalidate();
            BeginWork("Inspecting source and destination (read-only)...");
            try{
                var result=await Task.Run(()=>InspectPair(disk,choice.Number.Value));
                directReport.Text=result.Describe();status.Text=result.Plan==null?"Direct clone blocked. Read the report.":"Direct clone preflight passed. No destination data has been written.";
                if(result.Plan!=null){confirmedSource=result.Source;confirmedTarget=result.Target;confirmedPlan=result.Plan;}bar.Value=100;
            }catch(Exception ex){directReport.Text="Inspection failed: "+ex.Message;status.Text="Direct clone blocked.";}
            finally{EndWork();}
        }
        static Inspection InspectPair(DiskSource disk,int target){
            var r=new Inspection();
            try{r.Source=disk.DirectInfo();r.Target=DirectSafety.InspectTarget(target);DirectSafety.Validate(r.Source,r.Target);r.Plan=GptCloneLayout.Plan(disk,r.Target.Length,r.Target.Sector);}
            catch(Exception ex){r.Error=ex.Message;}
            return r;
        }
        bool TypeEraseConfirmation(DirectDiskInfo s,DirectDiskInfo d,DirectPlan p,bool verify){
            string phrase="ERASE DISK "+d.Number;
            using(var f=new Form{Text="Irreversible destination overwrite",Width=690,Height=535,MinimumSize=new Size(650,500),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,BackColor=Brand.Canvas,ForeColor=Brand.Text,Font=Font}){
                var t=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(13),ColumnCount=1,RowCount=4};
                t.RowStyles.Add(new RowStyle(SizeType.Absolute,41));t.RowStyles.Add(new RowStyle(SizeType.Percent,100));t.RowStyles.Add(new RowStyle(SizeType.Absolute,32));t.RowStyles.Add(new RowStyle(SizeType.Absolute,43));f.Controls.Add(t);
                t.Controls.Add(new Label{Text="DESTINATION DISK "+d.Number+" WILL BE OVERWRITTEN",Dock=DockStyle.Fill,ForeColor=Color.FromArgb(244,143,132),Font=new Font("Segoe UI",13,FontStyle.Bold),TextAlign=ContentAlignment.MiddleLeft},0,0);
                var description=new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,BackColor=Brand.Panel,ForeColor=Brand.Text,Text="SOURCE - READ ONLY\r\n"+s.Describe()+"\r\n\r\nDESTINATION - ALL EXISTING PARTITIONS AND DATA WILL BE OVERWRITTEN OR MADE INACCESSIBLE\r\n"+d.Describe()+"\r\n\r\n"+p.Describe()+"\r\nVerification: "+(verify?"read back each written block":"OFF")+"\r\nBoth disks stay offline. If cancelled or failed, the destination may be unbootable. Keep the original disconnected for the first clone boot test. Type "+phrase+" below to confirm."};
                t.Controls.Add(description,0,1);
                var entry=new TextBox{Dock=DockStyle.Fill,BackColor=Brand.Elevated,ForeColor=Brand.Text};t.Controls.Add(entry,0,2);
                var buttons=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1};buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,142));buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,190));
                var cancelBtn=new Button{DialogResult=DialogResult.Cancel};ButtonStyle(cancelBtn,"Cancel",false);var erase=new Button{DialogResult=DialogResult.OK};ButtonStyle(erase,"Overwrite and clone",true);erase.Enabled=false;entry.TextChanged+=(o,e)=>erase.Enabled=entry.Text.Trim().Equals(phrase,StringComparison.Ordinal);
                buttons.Controls.Add(cancelBtn,1,0);buttons.Controls.Add(erase,2,0);t.Controls.Add(buttons,0,3);f.CancelButton=cancelBtn;f.AcceptButton=erase;f.Shown+=(o,e)=>entry.Focus();
                return f.ShowDialog(this)==DialogResult.OK&&entry.Text.Trim().Equals(phrase,StringComparison.Ordinal);
            }
        }
        void ReportDirectMap(int[] cells){if(IsDisposed||!IsHandleCreated)return;BeginInvoke((Action)(()=>{if(!busy)return;directMap.Cells=cells;directMap.Invalidate();}));}
        async Task StartDirect(){
            var disk=source as DiskSource;var s=confirmedSource;var d=confirmedTarget;var p=confirmedPlan;
            if(disk==null||s==null||d==null||p==null)return;
            bool verify=verifyDirect.Checked;if(!TypeEraseConfirmation(s,d,p,verify))return;
            InvalidateDirect();directMap.Cells=new int[100];directMap.Invalidate();directReport.Text="Revalidating both offline disks before opening destination for writes...";
            BeginWork("Revalidating disk identities and layout...");
            try{
                var result=await Task.Run(()=>{
                    cts.Token.ThrowIfCancellationRequested();
                    var si=disk.DirectInfo();var di=DirectSafety.InspectTarget(d.Number);DirectSafety.RequireSame(s,si);DirectSafety.RequireSame(d,di);DirectSafety.Validate(si,di);
                    var newPlan=GptCloneLayout.Plan(disk,di.Length,di.Sector);
                    if(p.Layout!=newPlan.Layout||p.Patches.Count!=newPlan.Patches.Count||!p.Patches.Zip(newPlan.Patches,(a,b)=>a.Offset==b.Offset&&a.Bytes.SequenceEqual(b.Bytes)).All(x=>x))throw new IOException("Source layout changed since confirmation. Inspect again.");
                    cts.Token.ThrowIfCancellationRequested();disk.RequireDirectOffline();
                    using(var target=new PhysicalCloneTarget(si,di))return DirectClone.Run(disk,target,newPlan,verify,cts.Token,Report,ReportDirectMap,disk.RequireDirectOffline);
                });
                directReport.Text=result.Describe();directMap.Cells=result.Cells;directMap.Invalidate();status.Text=result.Complete?"Direct disk clone completed. Destination stays offline.":"INCOMPLETE: destination must not be booted or used.";bar.Value=result.Complete?100:Math.Min(98,(int)(98.0*result.Copied/Math.Max(1,result.Total)));
                AppendReport("Lazarus Clone - direct physical disk",result.Describe());
            }catch(Exception ex){directReport.Text="Direct clone stopped: "+ex.Message+"\r\nDestination remains offline. Inspect again before attempting any other action.";status.Text="Direct clone stopped.";AppendReport("Direct clone stopped",ex.Message);}
            finally{EndWork();}
        }
    }
}
