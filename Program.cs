using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Drawing;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DiskRescue {
    internal sealed partial class RescueForm {
        static string FileType(string name){int dot=name.LastIndexOf('.');return dot>=0&&dot<name.Length-1?name.Substring(dot+1).ToUpperInvariant()+" file":"File";}
        static string FileSize(long size){if(size<1024)return size.ToString("N0")+" B";if(size<1024*1024)return (size/1024.0).ToString("0.#")+" KB";return DeviceChoice.FormatSize(size);}
        static string ParentPath(string path){int i=path.LastIndexOf('\\');return i<0?"\\":@"\"+path.Substring(0,i);}
        static string AuditLabel(Entry e){if(!e.Eligible)return "Metadata issue";switch(e.Audit){case AuditStatus.Readable:return "Read OK";case AuditStatus.FormatWarning:return "Format warning";case AuditStatus.Failed:return "Read/chain error";default:return "Not checked";}}
        void AppendReport(string heading,string text){
            reportText.AppendLine("["+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"] "+heading);
            if(!string.IsNullOrEmpty(text))reportText.AppendLine(text.TrimEnd());reportText.AppendLine();
            reportBox.Text=reportText.ToString();reportBox.SelectionStart=reportBox.TextLength;reportBox.ScrollToCaret();deepReport.Text=reportBox.Text;deepReport.SelectionStart=deepReport.TextLength;deepReport.ScrollToCaret();
        }
        void ClearReport(){reportText.Clear();reportBox.Clear();deepReport.Clear();deepInfo.Text="Read all addressable bytes of the opened disk, volume or image.";map.Cells=new int[100];map.Invalidate();diagnosticInfo.Text="File checks read logical file data. Surface reads cover the opened source, including unused bytes. No repair or write is performed.";}
        DeviceChoice ChosenDevice(){var d=disks.SelectedItem as DeviceChoice;return d!=null&&disks.Text==d.ToString()?d:DeviceChoice.Manual(disks.Text);}
        void ChooseImage(){using(var dlg=new OpenFileDialog{Title="Choose a raw disk or partition image",Filter="Raw images (*.img;*.dd;*.raw;*.bin)|*.img;*.dd;*.raw;*.bin|All files (*.*)|*.*",CheckFileExists=true})if(dlg.ShowDialog(this)==DialogResult.OK){image.Text=dlg.FileName;file.Checked=true;}EnableControls();}
        void EnableControls(){
            physical.Enabled=file.Enabled=!busy;disks.Enabled=refresh.Enabled=!busy&&physical.Checked;browse.Enabled=offset.Enabled=!busy;
            inspect.Enabled=!busy&&(physical.Checked?ChosenDevice()!=null:File.Exists(image.Text));scan.Enabled=!busy&&source!=null&&volumes.SelectedItem!=null;volumes.Enabled=!busy&&parts.Count>0;cancel.Enabled=busy;
            tree.Enabled=grid.Enabled=search.Enabled=allFolders.Enabled=issues.Enabled=breadcrumb.Enabled=!busy&&loaded!=null;
            back.Enabled=!busy&&history.Count>0;up.Enabled=!busy&&currentFolder!=null&&currentFolder.Parent!=null;
            recover.Enabled=!busy&&loaded!=null&&grid.SelectedRows.Count>0;
            bool filtered=search.Text.Trim().Length>0||issues.Checked;
            recoverAll.Text=filtered?"Recover shown":"Recover folder";
            recoverAll.Enabled=!busy&&loaded!=null&&currentFolder!=null&&(filtered?shown.Any(x=>x.IsFolder?x.Folder.EligibleFiles>0:x.File.Eligible):currentFolder.EligibleFiles>0);
            checkFiles.Enabled=!busy&&source!=null&&parts.Count>0;surface.Enabled=!busy&&source!=null;health.Enabled=!busy&&source!=null&&source.IsDevice&&!source.IsVolume;saveReport.Enabled=deepSave.Enabled=!busy&&source!=null&&reportText.Length>0;UpdateCloneControls();
        }
        void BeginWork(string msg){busy=true;cts=new CancellationTokenSource();bar.Value=0;status.Text=msg;EnableControls();}
        void EndWork(){busy=false;cts.Dispose();cts=null;EnableControls();if(closing)Close();}
        void Report(int percent,string message){if(IsDisposed||!IsHandleCreated)return;BeginInvoke((Action)(()=>{if(!busy)return;bar.Value=Math.Max(0,Math.Min(100,percent));status.Text=message;}));}
        void ReportMap(int[] cells){if(IsDisposed||!IsHandleCreated)return;BeginInvoke((Action)(()=>{if(!busy)return;map.Cells=cells;map.Invalidate();}));}
        async Task RefreshDisks(){
            if(busy)return;string old=disks.Text;BeginWork("Discovering disk devices...");
            try{
                var inventory=await Task.Run(()=>Devices.Inventory());cts.Token.ThrowIfCancellationRequested();disks.Items.Clear();foreach(var d in inventory.Devices)disks.Items.Add(d);
                var match=inventory.Devices.FirstOrDefault(d=>d.ToString()==old);if(match!=null)disks.SelectedItem=match;else if(DeviceChoice.Manual(old)!=null)disks.Text=old;else disks.Text="";
                status.Text="Detected "+inventory.Devices.Count(d=>!d.Volume)+" physical entries and "+inventory.Devices.Count(d=>d.Volume)+" drive-letter entries.";
                AppendReport("Device discovery",status.Text+"\r\n"+string.Join("\r\n",inventory.Notes));bar.Value=100;
            }catch(OperationCanceledException){status.Text="Discovery cancelled.";}catch(Exception ex){status.Text="Discovery error. Type a disk number or letter.";AppendReport("Discovery error",ex.Message);}finally{EndWork();}
        }
        void ClearBrowser(){
            selected=null;loaded=null;currentFolder=null;shown=new List<BrowserRow>();history.Clear();treeNodes.Clear();syncTree=true;tree.Nodes.Clear();syncTree=false;
            suppressFilter=true;searchDelay.Stop();search.Clear();issues.Checked=false;suppressFilter=false;grid.RowCount=0;grid.ClearSelection();summary.Text="";address.Text="Scan a partition to browse files.";SetBreadcrumb(null);browserInfo.Text="No file index loaded.";EnableControls();
        }
        void ShowVolume(IRecoveryVolume v){
            ClearBrowser();selected=v;VolumeState state;
            if(v!=null&&states.TryGetValue(v,out state)){
                loaded=state;var root=MakeTreeNode(state.Index.Root,v.FileSystem+" partition");syncTree=true;tree.BeginUpdate();tree.Nodes.Add(root);PopulateTree(root);root.Expand();tree.SelectedNode=root;tree.EndUpdate();syncTree=false;
                Navigate(state.Index.Root,false);browserInfo.Text=state.Scan.Warnings.Count==0?"No metadata scan warnings. File data is not verified until checked.":state.Scan.Warnings.Count+" metadata warning(s); see Lazarus Pulse.";
            }else if(v!=null)browserInfo.Text="Click Scan folders to build this partition's file index.";
            EnableControls();
        }
        TreeNode MakeTreeNode(FolderNode folder,string label=null){var n=new TreeNode(label??folder.Name){Tag=folder,ToolTipText=folder.Path,ImageKey="folder",SelectedImageKey="folder"};treeNodes[folder]=n;if(folder.Children.Count>0)n.Nodes.Add(new TreeNode("…"));return n;}
        void PopulateTree(TreeNode node){
            var folder=node.Tag as FolderNode;if(folder==null||node.Nodes.Count==0||node.Nodes[0].Tag!=null)return;
            node.Nodes.Clear();foreach(var f in folder.OrderedChildren().Take(5000))node.Nodes.Add(MakeTreeNode(f));
        }
        TreeNode EnsureTree(FolderNode folder){TreeNode n;if(treeNodes.TryGetValue(folder,out n))return n;if(folder.Parent==null)return null;TreeNode parent=EnsureTree(folder.Parent);if(parent==null)return null;PopulateTree(parent);if(!treeNodes.TryGetValue(folder,out n)){n=MakeTreeNode(folder);parent.Nodes.Add(n);}parent.Expand();return n;}
        void Navigate(FolderNode target,bool push){
            if(target==null||loaded==null)return;if(push&&currentFolder!=null&&currentFolder!=target)history.Push(currentFolder);currentFolder=target;
            suppressFilter=true;searchDelay.Stop();search.Clear();issues.Checked=false;suppressFilter=false;address.Text=selected.FileSystem+":\\"+target.Path;SetBreadcrumb(target);
            syncTree=true;var n=EnsureTree(target);if(n!=null){tree.SelectedNode=n;n.EnsureVisible();}syncTree=false;Filter();
        }
        void SetBreadcrumb(FolderNode folder){
            var old=breadcrumb.Items.Cast<ToolStripItem>().ToArray();breadcrumb.Items.Clear();foreach(var item in old)item.Dispose();
            if(folder==null){breadcrumb.Items.Add(new ToolStripLabel("Scan a partition to browse files."){ForeColor=Brand.Muted});return;}
            var ancestors=new Stack<FolderNode>();for(var p=folder;p!=null;p=p.Parent)ancestors.Push(p);
            while(ancestors.Count>0){
                var node=ancestors.Pop();string label=node.Parent==null?selected.FileSystem+":":node.Name;
                if(label.Length>45)label=label.Substring(0,42)+"...";
                var link=new ToolStripButton(label){DisplayStyle=ToolStripItemDisplayStyle.Text,ToolTipText=node.Path,AutoToolTip=true,ForeColor=Brand.Text};
                link.Click+=(s,e)=>Navigate(node,true);breadcrumb.Items.Add(link);
                if(ancestors.Count>0)breadcrumb.Items.Add(new ToolStripLabel("›"));
            }
        }
        void Filter(){
            if(loaded==null||currentFolder==null){shown=new List<BrowserRow>();grid.RowCount=0;EnableControls();return;}
            bool filtered=search.Text.Trim().Length>0||issues.Checked;
            shown=loaded.Index.View(currentFolder,search.Text,allFolders.Checked,issues.Checked);
            grid.Columns[5].Visible=filtered;grid.RowCount=shown.Count;grid.ClearSelection();grid.Invalidate();
            summary.Text=shown.Count.ToString("N0")+" items  |  "+currentFolder.TotalFiles.ToString("N0")+" files in subtree";
            browserInfo.Text=filtered?"Search results • Double-click a folder to browse it.":"Lazarus Resurrection: select files or folders to recover their entire subtree.";EnableControls();
        }
        void UpdateSelection(){
            if(grid.SelectedRows.Count!=1)return;var row=grid.SelectedRows[0];if(row.Index<0||row.Index>=shown.Count)return;var item=shown[row.Index];
            browserInfo.Text=item.IsFolder?item.Folder.Path+"  |  "+item.Folder.TotalFiles.ToString("N0")+" files, including subfolders":item.Path+"  |  "+(item.File.Reason??item.File.AuditDetail??"File data not checked.");
        }
        async Task OpenSource(){
            long? manual=null;long val;if(offset.Text.Trim().Length>0){if(!long.TryParse(offset.Text.Trim(),out val)||val<0){MessageBox.Show(this,"Enter a non-negative byte offset or leave it blank.");return;}manual=val;}
            bool disk=physical.Checked;var choice=disk?ChosenDevice():null;string path=image.Text;
            if(disk&&choice==null){MessageBox.Show(this,"Select a device, or enter its disk number or drive letter.");return;}
            if(disk&&MessageBox.Show(this,"Open "+choice+" for read-only inspection? Confirm this is the intended device. If it has mechanical failure symptoms, cancel.","Confirm source",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)!=DialogResult.OK)return;
            if(source!=null){source.Dispose();source=null;}parts.Clear();states.Clear();volumes.Items.Clear();ClearBrowser();ClearReport();BeginWork("Reading source geometry and partition metadata...");
            try{
                var result=await Task.Run(()=>{
                    Source s=disk?(Source)new DiskSource(choice):new FileSource(path);
                    try {cts.Token.ThrowIfCancellationRequested();var notes=new List<string>();List<IRecoveryVolume> p;try{p=Partitions.Find(s,manual,d=>{cts.Token.ThrowIfCancellationRequested();if(notes.Count<100)notes.Add(d);});}catch(OperationCanceledException){throw;}catch(Exception ex){notes.Add("Partition probing failed: "+ex.Message);p=new List<IRecoveryVolume>();}cts.Token.ThrowIfCancellationRequested();return Tuple.Create(s,p,notes);}catch{s.Dispose();throw;}
                });
                source=result.Item1;parts=result.Item2;foreach(var v in parts)volumes.Items.Add(v);if(parts.Count>0)volumes.SelectedIndex=0;ShowVolume((IRecoveryVolume)volumes.SelectedItem);
                sourceInfo.Text=DeviceChoice.FormatSize(source.Length)+" | "+source.Sector+"-byte sectors | "+(source.DiskNumber.HasValue?"Disk "+source.DiskNumber.Value:source.IsDevice?"Unknown disk ID":"Image");
                string msg=parts.Count>0?"Found "+parts.Count+" supported partition(s).":"Source opened, but no supported filesystem recognized.";
                AppendReport("Source inspection",source.Label+"\r\n"+msg+"\r\n"+string.Join("\r\n",result.Item3));
                status.Text=msg;browserInfo.Text=parts.Count>0?"Select the partition, then click Scan folders.":"See Lazarus Pulse for partition errors. Surface read is available.";bar.Value=100;if(parts.Count==0)tabs.SelectedTab=diagTab;
            }catch(OperationCanceledException){status.Text="Open cancelled.";}catch(Exception ex){AppendReport("Open failed",ex.Message);tabs.SelectedTab=diagTab;status.Text="Unable to open source.";}finally{EndWork();}
        }
        async Task Scan(){
            var v=volumes.SelectedItem as IRecoveryVolume;if(v==null)return;BeginWork("Reading "+v.FileSystem+" directory metadata...");
            try{
                var state=await Task.Run(()=>VolumeState.Build(v.Scan(cts.Token,Report),cts.Token));states[v]=state;ShowVolume(v);tabs.SelectedTab=browserTab;
                AppendReport("Metadata scan: "+v,state.Scan.Files.Count.ToString("N0")+" files; "+state.Index.Folders.Count.ToString("N0")+" folders.\r\n"+(state.Scan.Warnings.Count==0?"No scan warnings.":string.Join("\r\n",state.Scan.Warnings)));
                status.Text="Folder index ready. "+state.Scan.Warnings.Count+" metadata warning(s).";bar.Value=100;
            }catch(OperationCanceledException){status.Text="Metadata scan cancelled.";}catch(Exception ex){AppendReport("Metadata scan failed",ex.Message);tabs.SelectedTab=diagTab;status.Text="Scan failed.";}finally{EndWork();}
        }
        async Task RecoverSelected(bool all){
            if(loaded==null||currentFolder==null)return;if(searchDelay.Enabled){searchDelay.Stop();Filter();}
            bool filtered=search.Text.Trim().Length>0||issues.Checked;
            List<Entry> chosen=all&&!filtered?currentFolder.RecursiveFiles().Where(x=>x.Eligible).OrderBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).ToList():BrowserIndex.Resolve(all?shown:grid.SelectedRows.Cast<DataGridViewRow>().Where(x=>x.Index>=0&&x.Index<shown.Count).Select(x=>shown[x.Index]));
            if(chosen.Count==0){MessageBox.Show(this,"No eligible files selected. Unsupported entries cannot be copied.");return;}
            string destination;using(var dlg=new FolderBrowserDialog{Description="Choose an existing folder on a HEALTHY, different physical disk.",ShowNewFolderButton=false}){if(dlg.ShowDialog(this)!=DialogResult.OK)return;destination=dlg.SelectedPath;}
            try{source.ValidateDestination(destination);}catch(Exception ex){MessageBox.Show(this,ex.Message,"Destination blocked",MessageBoxButtons.OK,MessageBoxIcon.Warning);return;}
            if(MessageBox.Show(this,"Recover "+chosen.Count.ToString("N0")+" file(s), including selected folders' subfolders, into a new folder within:\r\n"+destination+"\r\n\r\nThe source is read-only.","Confirm recovery",MessageBoxButtons.OKCancel,MessageBoxIcon.Information)!=DialogResult.OK)return;
            BeginWork("Preparing recovery...");
            try{
                var result=await Task.Run(()=>Recovery.Run(source,selected,chosen,destination,cts.Token,Report));
                string msg="Copied: "+result.Complete+" | Failed: "+result.Failed+" | Skipped: "+result.Skipped+"\r\n"+result.Folder+"\r\nSee Recovery-log.txt. "+(result.Cancelled?"Cancelled. ":result.Stopped?"Stopped early. ":"")+"Incomplete files remain in Partial.";
                AppendReport("Recovery",msg);status.Text=result.Cancelled?"Recovery cancelled.":result.Stopped?"Recovery stopped early.":"Recovery finished.";if(!result.Cancelled&&!result.Stopped)bar.Value=100;
                MessageBox.Show(this,msg,"Recovery results",MessageBoxButtons.OK,result.Failed>0?MessageBoxIcon.Warning:MessageBoxIcon.Information);
            }catch(Exception ex){AppendReport("Recovery failed",ex.Message);tabs.SelectedTab=diagTab;status.Text="Recovery failed.";}finally{EndWork();}
        }
        async Task CheckAllFiles(bool confirm=true){
            if(source==null||parts.Count==0)return;
            if(confirm&&MessageBox.Show(this,"Read all eligible files across every recognized partition? This can take hours and may stress failing media. Recover important files first. Prefer a complete image, or a healthy device. The check stops after repeated read failures. No files are written.","Confirm full file check",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)!=DialogResult.OK)return;
            tabs.SelectedTab=diagTab;BeginWork("Preparing all-partition file check...");
            try{
                var work=new Dictionary<IRecoveryVolume,VolumeState>(states);
                var audit=await Task.Run(()=>{
                    var text=new StringBuilder();int failed=0,readable=0,warnings=0,skipped=0,uncheckedCount=0,checkedParts=0,finishedParts=0;
                    foreach(var st in work.Values)foreach(var e in st.Scan.Files){e.Audit=AuditStatus.Unchecked;e.AuditDetail=null;}
                    for(int i=0;i<parts.Count;i++){
                        if(cts.Token.IsCancellationRequested){text.AppendLine("Cancelled before next partition.");break;}
                        var v=parts[i];int pi=i;VolumeState state;Action<int,string> report=(p,m)=>Report((int)((100.0*pi+p)/parts.Count),"Partition "+(pi+1)+"/"+parts.Count+" | "+m);
                        text.AppendLine("=== "+v+" ===");
                        try{
                            if(!work.TryGetValue(v,out state)){state=VolumeState.Build(v.Scan(cts.Token,report),cts.Token);work[v]=state;}
                            foreach(string w in state.Scan.Warnings)text.AppendLine("METADATA | "+w);
                            if(state.Scan.Unreadable>0){text.AppendLine("Metadata read errors were detected. Stopping file audit to limit further source reads.");break;}
                            var r=Diagnostics.CheckFiles(v,state.Scan.Files,cts.Token,report,line=>text.AppendLine(line),Math.Max(1,Diagnostics.ErrorLimit-failed));
                            text.AppendLine(r.Describe());text.AppendLine();checkedParts++;failed+=r.Failed;readable+=r.Readable;warnings+=r.Warnings;skipped+=r.Skipped;uncheckedCount+=r.Unchecked;if(r.Unchecked==0&&r.StopReason==null)finishedParts++;
                            if(r.StopReason!=null||failed>=Diagnostics.ErrorLimit)break;
                        }catch(OperationCanceledException){text.AppendLine("Cancelled.");break;}
                        catch(Exception ex){text.AppendLine("Partition check failed: "+ex.Message);break;}
                    }
                    string summary="Partitions attempted: "+checkedParts+" / "+parts.Count+" | Readable: "+readable.ToString("N0")+" | Format warnings: "+warnings+" | Read/chain failures: "+failed+" | Metadata skipped: "+skipped+" | Unchecked in attempted partitions: "+uncheckedCount;
                    return Tuple.Create(work,summary,text.ToString(),finishedParts==parts.Count);
                });
                states=audit.Item1;ShowVolume((IRecoveryVolume)volumes.SelectedItem);AppendReport("File data audit",audit.Item2+"\r\n"+audit.Item3+"\r\nReadable means the logical stream could be read/reconstructed. Format checks are limited; they do not decode or verify every file.");
                diagnosticInfo.Text=audit.Item2+"\r\nSwitch to Lazarus Explorer and select Issues only to find flagged files in each partition.";status.Text=audit.Item4?"File check finished. See diagnostic report.":"File check incomplete or stopped. See diagnostic report.";if(audit.Item4)bar.Value=100;
            }catch(Exception ex){AppendReport("File audit failed",ex.Message);status.Text="File audit failed.";}finally{EndWork();}
        }
        async Task ScanSurface(bool confirm=true){
            if(source==null)return;string scope=source.IsVolume?"the opened raw volume only (choose its physical disk for a whole-drive scan)":source.IsDevice?"the entire opened physical disk":"the entire opened image file";
            if(confirm&&MessageBox.Show(this,"Read every addressable byte of "+scope+"?\r\n\r\nThis may take hours and stress failing media. Recover important files first; an image is safest. No writes or automatic bad-block retries. Stops after repeated errors or slow physical reads.","Confirm full surface read",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)!=DialogResult.OK)return;
            tabs.SelectedTab=deepTab;map.Cells=new int[100];map.Invalidate();BeginWork("Starting full-source surface read...");
            try{
                var r=await Task.Run(()=>Diagnostics.Surface(source,cts.Token,Report,ReportMap));map.Cells=r.Cells;map.Invalidate();AppendReport("Surface read: "+scope,r.Describe());
                deepInfo.Text=(r.Complete?"Full source attempted.":"Partial surface read.")+" "+DeviceChoice.FormatSize(r.Attempted)+" / "+DeviceChoice.FormatSize(r.Total)+" | "+r.ErrorBlocks+" failed block ranges | "+r.SlowBlocks+" slow reads. See report for offsets.";status.Text=r.Complete?"Surface read finished.":"Surface read stopped early.";bar.Value=Math.Max(0,Math.Min(100,(int)(100.0*r.Attempted/Math.Max(1,r.Total))));
            }catch(Exception ex){AppendReport("Surface read failed",ex.Message);status.Text="Surface read failed.";}finally{EndWork();}
        }
        async Task QueryHealth(){
            if(source==null)return;tabs.SelectedTab=diagTab;BeginWork("Querying device failure prediction...");
            try{string result=await Task.Run(()=>source.HealthPrediction());AppendReport("Device health",result);diagnosticInfo.Text=result;status.Text="Health query finished.";bar.Value=100;}catch(Exception ex){AppendReport("Health query failed",ex.Message);status.Text="Health query failed.";}finally{EndWork();}
        }
        void SaveReport(){
            if(source==null||reportText.Length==0)return;string destination;
            using(var dlg=new FolderBrowserDialog{Description="Save diagnostic report to a healthy, different physical disk."}){if(dlg.ShowDialog(this)!=DialogResult.OK)return;destination=dlg.SelectedPath;}
            try{source.ValidateDestination(destination);string path=Path.Combine(destination,"Lazarus_Diagnostics_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+"_"+Guid.NewGuid().ToString("N").Substring(0,6)+".txt");
                using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))using(var w=new StreamWriter(f,new UTF8Encoding(true)))w.Write(reportText.ToString());MessageBox.Show(this,"Saved report to:\r\n"+path);
            }catch(Exception ex){MessageBox.Show(this,ex.Message,"Report destination blocked",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        }
    }
}


