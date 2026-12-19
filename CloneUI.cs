using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;

namespace DiskRescue {
    internal sealed partial class RescueForm {
        readonly TabPage cloneTab=new TabPage("Lazarus Clone");
        readonly Button newClone=new Button(),resumeClone=new Button(),openClone=new Button();
        readonly Label cloneInfo=new Label(),cloneTarget=new Label();
        readonly TextBox cloneReport=new TextBox();
        readonly SurfaceMap cloneMap=new SurfaceMap();
        string lastCloneImage;
        void BuildClone(){
            cloneTab.BackColor=Brand.Panel;cloneModes.Dock=DockStyle.Fill;cloneModes.TabPages.Add(directCloneTab);cloneModes.TabPages.Add(imageCloneTab);cloneTab.Controls.Add(cloneModes);BuildDirectClone();imageCloneTab.BackColor=Brand.Panel;
            var t=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(9)};
            t.RowStyles.Add(new RowStyle(SizeType.Absolute,35));t.RowStyles.Add(new RowStyle(SizeType.Absolute,47));t.RowStyles.Add(new RowStyle(SizeType.Absolute,44));t.RowStyles.Add(new RowStyle(SizeType.Absolute,45));t.RowStyles.Add(new RowStyle(SizeType.Absolute,24));t.RowStyles.Add(new RowStyle(SizeType.Absolute,75));t.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var title=new Label{Dock=DockStyle.Fill,ForeColor=Brand.Teal,Text="Lazarus Clone  |  Sector-by-sector imaging",Font=new Font("Segoe UI",13,FontStyle.Bold),TextAlign=ContentAlignment.MiddleLeft};
            cloneInfo.Text="Open a physical disk or raw image. Clone writes only to new image files on a verified separate destination for physical media.";
            cloneInfo.Dock=DockStyle.Fill;cloneInfo.ForeColor=Brand.Muted;cloneInfo.TextAlign=ContentAlignment.MiddleLeft;
            cloneTarget.Text="Choose a healthy destination with free space at least the size of the source. Resume uses the original .lazmap file.";
            cloneTarget.Dock=DockStyle.Fill;cloneTarget.ForeColor=Brand.Muted;cloneTarget.TextAlign=ContentAlignment.MiddleLeft;
            var commands=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,RowCount=1};commands.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,185));commands.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,185));commands.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,190));commands.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            ButtonStyle(newClone,"Create disk image",true);ButtonStyle(resumeClone,"Resume saved image",false);ButtonStyle(openClone,"Open finished image",false);commands.Controls.Add(newClone,0,0);commands.Controls.Add(resumeClone,1,0);commands.Controls.Add(openClone,2,0);
            var legend=LabelFor("Image progress   |   Teal: copied    Red: unreadable range    Gray: not yet processed");legend.ForeColor=Brand.Muted;
            cloneMap.Dock=DockStyle.Fill;cloneReport.Dock=DockStyle.Fill;cloneReport.Multiline=true;cloneReport.ReadOnly=true;cloneReport.WordWrap=false;cloneReport.ScrollBars=ScrollBars.Both;cloneReport.Font=new Font("Consolas",9.5f);cloneReport.Text="Image status, byte coverage and error ranges appear here. Use Cancel to pause safely at the next I/O boundary.";
            t.Controls.Add(title,0,0);t.Controls.Add(cloneInfo,0,1);t.Controls.Add(cloneTarget,0,2);t.Controls.Add(commands,0,3);t.Controls.Add(legend,0,4);t.Controls.Add(cloneMap,0,5);t.Controls.Add(cloneReport,0,6);imageCloneTab.Controls.Add(t);
            newClone.Click+=async(s,e)=>await RunClone(false);resumeClone.Click+=async(s,e)=>await RunClone(true);
            openClone.Click+=async(s,e)=>{if(string.IsNullOrEmpty(lastCloneImage)||!File.Exists(lastCloneImage))return;file.Checked=true;image.Text=lastCloneImage;await OpenSource();};
        }
        void UpdateCloneControls(){
            UpdateDirectControls();bool ready=!busy&&source!=null&&!source.IsVolume;
            newClone.Enabled=resumeClone.Enabled=ready;
            openClone.Enabled=!busy&&!string.IsNullOrEmpty(lastCloneImage)&&File.Exists(lastCloneImage);
            if(source!=null&&source.IsVolume)cloneInfo.Text="Clone images whole physical disks, not drive-letter volumes. Open the corresponding physical disk, or a complete raw image.";
        }
        void ReportCloneMap(int[] cells){if(IsDisposed||!IsHandleCreated)return;BeginInvoke((Action)(()=>{if(!busy)return;cloneMap.Cells=cells;cloneMap.Invalidate();}));}
        async Task RunClone(bool resume){
            if(source==null||source.IsVolume)return;
            string target;
            if(resume){using(var dlg=new OpenFileDialog{Title="Select the original Lazarus Clone map",Filter="Lazarus map (Lazarus.lazmap)|Lazarus.lazmap",CheckFileExists=true}){if(dlg.ShowDialog(this)!=DialogResult.OK)return;target=dlg.FileName;}}
            else{using(var dlg=new FolderBrowserDialog{Description="Select an existing destination on a separate healthy physical disk."}){if(dlg.ShowDialog(this)!=DialogResult.OK)return;target=dlg.SelectedPath;}}
            string scope=source.IsDevice?"entire physical disk":"entire opened image";
            if(MessageBox.Show(this,(resume?"Resume the saved disk image from the same source?":"Create a read-only sector-by-sector image of the "+scope+"?")+"\r\n\r\nSource: "+source.Label+"\r\nDestination: "+target+"\r\n\r\nThis can take hours. Unreadable blocks are mapped and zero-filled; there are no automatic application retries. Recover priority files first if possible and stop if the device clicks or disconnects. No source writes.",resume?"Confirm resume":"Confirm disk imaging",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)!=DialogResult.OK)return;
            await CloneTo(target,resume);
        }
        async Task CloneTo(string target,bool resume){
            if(source==null||source.IsVolume)return;
            tabs.SelectedTab=cloneTab;cloneModes.SelectedTab=imageCloneTab;lastCloneImage=null;cloneMap.Cells=new int[100];cloneMap.Invalidate();cloneReport.Text="Preparing destination and checking disk identity...";
            BeginWork(resume?"Checking saved clone and resuming...":"Preparing disk image...");
            try{
                var r=await Task.Run(()=>resume?CloneEngine.Resume(source,target,cts.Token,Report,ReportCloneMap):CloneEngine.Start(source,target,cts.Token,Report,ReportCloneMap));
                cloneMap.Cells=r.Cells;cloneMap.Invalidate();cloneReport.Text=r.Describe();cloneTarget.Text="Saved: "+Path.GetFileName(r.Folder)+"   |   Full destination path is in the report.";
                cloneInfo.Text=r.Complete?(r.GapBlocks==0?"Image complete. Open it in Lazarus Explorer.":"Image complete with mapped gaps. Keep image and map together."):"Imaging paused or stopped early. Reopen the original source and resume using its map only if safe.";
                if(r.Complete)lastCloneImage=r.ImagePath;
                status.Text=r.Complete?"Clone finished.":"Clone paused/stopped early.";
                bar.Value=Math.Max(0,Math.Min(100,(int)(100.0*r.Copied/Math.Max(1,r.Total))));
                AppendReport("Lazarus Clone",r.Describe());
            }catch(Exception ex){cloneReport.Text="Imaging stopped: "+ex.Message+"\r\nIf a partial image and map were created, retain both. Resume only with the same source.";status.Text="Clone stopped.";AppendReport("Clone stopped",ex.Message);}
            finally{EndWork();}
        }
    }
}
