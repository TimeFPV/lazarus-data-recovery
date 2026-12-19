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
    static class Program {
        [STAThread] static void Main(){
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            using(var form=new RescueForm()){
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                Application.Run(form);
            }
        }
    }
    internal sealed class SurfaceMap:Control{
        public int[] Cells=new int[100];
        public SurfaceMap(){DoubleBuffered=true;BackColor=Brand.Panel;}
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);const int cols=20,rows=5,gap=3,pad=3;
            float w=(ClientSize.Width-2*pad-(cols-1)*gap)/(float)cols,h=(ClientSize.Height-2*pad-(rows-1)*gap)/(float)rows;if(w<=0||h<=0)return;
            Color[] colors={Brand.Border,Brand.DeepTeal,Color.FromArgb(218,158,64),Color.FromArgb(188,65,61)};
            for(int i=0;i<100;i++){var c=colors[Math.Max(0,Math.Min(3,Cells[i]))];using(var brush=new SolidBrush(c))e.Graphics.FillRectangle(brush,pad+i%cols*(w+gap),pad+i/cols*(h+gap),w,h);}
        }
    }
    internal sealed partial class RescueForm:Form{
        readonly Color ink=Brand.Text,teal=Brand.DeepTeal,muted=Brand.Muted,bg=Brand.Canvas;
        readonly ComboBox disks=new ComboBox(),volumes=new ComboBox();
        readonly TextBox image=new TextBox(),offset=new TextBox(),search=new TextBox(),address=new TextBox(),reportBox=new TextBox();
        readonly RadioButton physical=new RadioButton(),file=new RadioButton();
        readonly Button refresh=new Button(),browse=new Button(),inspect=new Button(),scan=new Button(),cancel=new Button(),recover=new Button(),recoverAll=new Button(),back=new Button(),up=new Button(),checkFiles=new Button(),surface=new Button(),health=new Button(),saveReport=new Button();
        readonly Label status=new Label(),summary=new Label(),sourceInfo=new Label(),browserInfo=new Label(),diagnosticInfo=new Label();
        readonly ProgressBar bar=new ProgressBar();readonly DataGridView grid=new DataGridView();readonly TreeView tree=new TreeView();
        readonly TabControl tabs=new TabControl();readonly TabPage browserTab=new TabPage("Lazarus Explorer"),diagTab=new TabPage("Lazarus Pulse"),deepTab=new TabPage("Lazarus DeepScan");
        readonly CheckBox allFolders=new CheckBox(),issues=new CheckBox(); readonly ToolStrip breadcrumb=new ToolStrip();
        readonly SurfaceMap map=new SurfaceMap();readonly Label deepInfo=new Label();readonly Button deepSave=new Button();readonly TextBox deepReport=new TextBox();readonly System.Windows.Forms.Timer searchDelay=new System.Windows.Forms.Timer();
        readonly ImageList icons=new ImageList();readonly Dictionary<FolderNode,TreeNode> treeNodes=new Dictionary<FolderNode,TreeNode>();
        readonly Stack<FolderNode> history=new Stack<FolderNode>();
        Source source;List<IRecoveryVolume> parts=new List<IRecoveryVolume>();Dictionary<IRecoveryVolume,VolumeState> states=new Dictionary<IRecoveryVolume,VolumeState>();
        IRecoveryVolume selected;VolumeState loaded;FolderNode currentFolder;List<BrowserRow> shown=new List<BrowserRow>();
        CancellationTokenSource cts;bool busy,closing,syncTree,suppressFilter;
        readonly StringBuilder reportText=new StringBuilder();
        public RescueForm(){
            Text="LAZARUS 0.5  |  Advanced Data Recovery";Width=1260;Height=850;MinimumSize=new Size(1000,790);try{Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);}catch{}
            StartPosition=FormStartPosition.CenterScreen;Font=new Font("Segoe UI",10);BackColor=bg;ForeColor=ink;
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(12)};
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,92));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,140));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,46));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,48));Controls.Add(layout);
            var header=new Panel{Dock=DockStyle.Fill,BackColor=Brand.Canvas};
            var mark=new PictureBox{Size=new Size(86,86),Location=new Point(4,0),Image=Brand.Mark(256),SizeMode=PictureBoxSizeMode.Zoom};header.Controls.Add(mark);
            header.Controls.Add(new Label{Text="L A Z A R U S",ForeColor=Brand.Text,Font=new Font("Segoe UI",25,FontStyle.Bold),AutoSize=true,Location=new Point(104,1)});
            header.Controls.Add(new Label{Text="ADVANCED DATA RECOVERY",ForeColor=Brand.Teal,Font=new Font("Segoe UI",10,FontStyle.Bold),AutoSize=true,Location=new Point(109,45)});
            header.Controls.Add(new Label{Text="Not everything lost is gone.",ForeColor=Brand.Muted,Font=new Font("Segoe UI",10,FontStyle.Italic),AutoSize=true,Location=new Point(109,67)});
            var family=new Label{Text="NTFS  /  exFAT  /  FAT32  /  FAT16  /  FAT12\r\nRead-only source access",ForeColor=Brand.Muted,TextAlign=ContentAlignment.MiddleRight,Dock=DockStyle.Right,Width=400,Padding=new Padding(0,0,12,0)};header.Controls.Add(family);family.SendToBack();
            layout.Controls.Add(header,0,0);
            var card=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Brand.Panel,ColumnCount=5,RowCount=4,Padding=new Padding(8,4,8,2)};
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,125));card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,105));card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,136));card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,110));
            for(int i=0;i<4;i++)card.RowStyles.Add(new RowStyle(SizeType.Absolute,31));
            physical.Text="Disk or drive";physical.Checked=true;physical.Dock=DockStyle.Fill;file.Text="Disk image";file.Dock=DockStyle.Fill;
            disks.DropDownStyle=ComboBoxStyle.DropDown;disks.Dock=DockStyle.Fill;disks.MaxLength=256;image.Dock=DockStyle.Fill;image.ReadOnly=true;
            ButtonStyle(refresh,"Refresh",false);ButtonStyle(browse,"Browse...",false);ButtonStyle(inspect,"Open source",true);ButtonStyle(scan,"Scan folders",true);ButtonStyle(cancel,"Cancel",false);
            card.Controls.Add(physical,0,0);card.Controls.Add(disks,1,0);card.Controls.Add(refresh,2,0);card.Controls.Add(inspect,3,0);card.Controls.Add(cancel,4,0);
            card.Controls.Add(file,0,1);card.Controls.Add(image,1,1);card.Controls.Add(browse,2,1);
            card.Controls.Add(LabelFor("Partition"),0,2);volumes.DropDownStyle=ComboBoxStyle.DropDownList;volumes.Dock=DockStyle.Fill;card.Controls.Add(volumes,1,2);card.SetColumnSpan(volumes,2);card.Controls.Add(scan,3,2);
            card.Controls.Add(LabelFor("Byte offset"),0,3);offset.Dock=DockStyle.Fill;card.Controls.Add(offset,1,3);sourceInfo.Dock=DockStyle.Fill;sourceInfo.TextAlign=ContentAlignment.MiddleLeft;sourceInfo.ForeColor=muted;sourceInfo.AutoEllipsis=true;sourceInfo.Text="Select a device or type a disk number / drive letter.";card.Controls.Add(sourceInfo,2,3);card.SetColumnSpan(sourceInfo,3);layout.Controls.Add(card,0,1);
            var alert=new Label{Dock=DockStyle.Fill,Text="Protect failing media: recover priority files first. An image is safest for long checks. Stop if a drive clicks, disconnects, or stalls; never repair or format the original.",ForeColor=Color.FromArgb(244,206,139),BackColor=Color.FromArgb(52,43,27),TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(9,3,9,3)};layout.Controls.Add(alert,0,2);
            tabs.Dock=DockStyle.Fill;tabs.TabPages.Add(browserTab);tabs.TabPages.Add(deepTab);tabs.TabPages.Add(diagTab);tabs.TabPages.Add(cloneTab);layout.Controls.Add(tabs,0,3);
            BuildBrowser();BuildDiagnostics();BuildDeepScan();BuildClone();StyleControls(this);
            var foot=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=2,ColumnCount=1};foot.RowStyles.Add(new RowStyle(SizeType.Absolute,25));foot.RowStyles.Add(new RowStyle(SizeType.Absolute,17));
            status.Dock=DockStyle.Fill;status.Text="Ready";status.AutoEllipsis=true;bar.Dock=DockStyle.Fill;foot.Controls.Add(status,0,0);foot.Controls.Add(bar,0,1);layout.Controls.Add(foot,0,4);
            disks.TextChanged+=(s,e)=>EnableControls();disks.SelectedIndexChanged+=(s,e)=>EnableControls();
            physical.CheckedChanged+=(s,e)=>EnableControls();file.CheckedChanged+=(s,e)=>EnableControls();refresh.Click+=async(s,e)=>await RefreshDisks();browse.Click+=(s,e)=>ChooseImage();inspect.Click+=async(s,e)=>await OpenSource();scan.Click+=async(s,e)=>await Scan();
            volumes.SelectedIndexChanged+=(s,e)=>{if(!busy)ShowVolume((IRecoveryVolume)volumes.SelectedItem);EnableControls();};
            cancel.Click+=(s,e)=>{if(cts!=null){cts.Cancel();status.Text="Cancellation requested; waiting for the current I/O operation...";}};
            recover.Click+=async(s,e)=>await RecoverSelected(false);recoverAll.Click+=async(s,e)=>await RecoverSelected(true);
            checkFiles.Click+=async(s,e)=>await CheckAllFiles();surface.Click+=async(s,e)=>await ScanSurface();health.Click+=async(s,e)=>await QueryHealth();saveReport.Click+=(s,e)=>SaveReport();deepSave.Click+=(s,e)=>SaveReport();
            back.Click+=(s,e)=>{if(history.Count>0)Navigate(history.Pop(),false);};up.Click+=(s,e)=>{if(currentFolder!=null&&currentFolder.Parent!=null)Navigate(currentFolder.Parent,true);};
            searchDelay.Interval=270;searchDelay.Tick+=(s,e)=>{searchDelay.Stop();Filter();};
            search.TextChanged+=(s,e)=>{if(!suppressFilter){searchDelay.Stop();searchDelay.Start();}};
            issues.CheckedChanged+=(s,e)=>{if(!suppressFilter)Filter();};allFolders.CheckedChanged+=(s,e)=>{if(!suppressFilter)Filter();};
            tree.BeforeExpand+=(s,e)=>PopulateTree(e.Node);tree.AfterSelect+=(s,e)=>{if(!syncTree&&e.Node.Tag is FolderNode)Navigate((FolderNode)e.Node.Tag,true);};
            grid.CellDoubleClick+=(s,e)=>{if(e.RowIndex>=0&&e.RowIndex<shown.Count&&shown[e.RowIndex].IsFolder)Navigate(shown[e.RowIndex].Folder,true);};
            grid.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter&&grid.CurrentRow!=null&&grid.CurrentRow.Index<shown.Count&&shown[grid.CurrentRow.Index].IsFolder){Navigate(shown[grid.CurrentRow.Index].Folder,true);e.Handled=true;e.SuppressKeyPress=true;}};
            grid.SelectionChanged+=(s,e)=>{UpdateSelection();EnableControls();};
            FormClosing+=(s,e)=>{if(busy){e.Cancel=true;closing=true;cts.Cancel();status.Text="Waiting for current disk operation to finish...";}else if(source!=null)source.Dispose();};
            Shown+=async(s,e)=>await RefreshDisks();EnableControls();
        }
        Label LabelFor(string text){return new Label{Text=text,TextAlign=ContentAlignment.MiddleLeft,Dock=DockStyle.Fill,AutoEllipsis=true};}
        void ButtonStyle(Button b,string text,bool strong){b.Text=text;b.Dock=DockStyle.Fill;b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderColor=Brand.Border;b.FlatAppearance.MouseOverBackColor=strong?Brand.DeepTeal:Brand.Border;b.BackColor=strong?Brand.DeepTeal:Brand.Elevated;b.ForeColor=Brand.Text;b.Cursor=Cursors.Hand;b.EnabledChanged+=(s,e)=>{b.BackColor=b.Enabled?(strong?Brand.DeepTeal:Brand.Elevated):Color.FromArgb(100,114,121);b.ForeColor=b.Enabled?Brand.Text:Brand.Muted;};}
        void StyleControls(Control parent){
            foreach(Control c in parent.Controls){
                if(c is TextBox||c is ComboBox){c.BackColor=Brand.Elevated;c.ForeColor=Brand.Text;if(c is ComboBox)((ComboBox)c).FlatStyle=FlatStyle.Flat;}
                if(c is RadioButton||c is CheckBox){c.BackColor=Brand.Panel;c.ForeColor=Brand.Text;}
                if(c is TabControl){var tab=(TabControl)c;tab.DrawMode=TabDrawMode.OwnerDrawFixed;tab.SizeMode=TabSizeMode.Fixed;tab.ItemSize=new Size(174,32);bool resizing=false;Action resize=()=>{if(resizing||tab.TabPages.Count==0)return;int width=Math.Max(135,(tab.ClientSize.Width-14)/tab.TabPages.Count);if(width==tab.ItemSize.Width)return;resizing=true;try{tab.ItemSize=new Size(width,32);}finally{resizing=false;}};tab.Resize+=(s,e)=>resize();resize();tab.DrawItem+=(s,e)=>{bool selected=e.Index==tab.SelectedIndex;using(var fill=new SolidBrush(selected?Brand.Panel:Brand.Canvas))e.Graphics.FillRectangle(fill,e.Bounds);TextRenderer.DrawText(e.Graphics,tab.TabPages[e.Index].Text,Font,e.Bounds,selected?Brand.Teal:Brand.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);if(selected)using(var p=new Pen(Brand.Teal,2))e.Graphics.DrawLine(p,e.Bounds.Left,e.Bounds.Bottom-2,e.Bounds.Right,e.Bounds.Bottom-2);};}
                StyleControls(c);
            }
        }
        Bitmap FileIcon(bool folder){
            var bmp=new Bitmap(18,18);using(var g=Graphics.FromImage(bmp)){g.Clear(Color.Transparent);if(folder){using(var brush=new SolidBrush(Color.FromArgb(222,165,61)))g.FillRectangle(brush,1,3,8,4);using(var brush=new SolidBrush(Color.FromArgb(239,190,89)))g.FillRectangle(brush,1,6,16,10);using(var pen=new Pen(Color.FromArgb(175,124,38)))g.DrawRectangle(pen,1,6,15,9);}else{using(var brush=new SolidBrush(Color.FromArgb(227,237,243)))g.FillRectangle(brush,4,1,10,15);using(var pen=new Pen(Color.FromArgb(104,139,157))){g.DrawRectangle(pen,4,1,10,15);g.DrawLine(pen,6,8,12,8);g.DrawLine(pen,6,11,12,11);}}}return bmp;
        }
        void BuildBrowser(){
            browserTab.BackColor=Brand.Panel;
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(5)};
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,38));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,39));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,42));browserTab.Controls.Add(layout);
            var nav=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=5,RowCount=1};
            nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,70));nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,62));nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,56));nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,235));
            ButtonStyle(back,"Back",false);ButtonStyle(up,"Up",false);address.Dock=DockStyle.Fill;address.ReadOnly=true;address.BackColor=Brand.Panel;address.Text="Open a source and scan a partition.";
            breadcrumb.Dock=DockStyle.Fill;breadcrumb.AutoSize=false;breadcrumb.GripStyle=ToolStripGripStyle.Hidden;breadcrumb.BackColor=Brand.Elevated;breadcrumb.ForeColor=Brand.Text;breadcrumb.LayoutStyle=ToolStripLayoutStyle.HorizontalStackWithOverflow;breadcrumb.RenderMode=ToolStripRenderMode.System;breadcrumb.Items.Add(new ToolStripLabel("Scan a partition to browse files."));nav.Controls.Add(back,0,0);nav.Controls.Add(up,1,0);nav.Controls.Add(breadcrumb,2,0);nav.Controls.Add(LabelFor("Search"),3,0);search.Dock=DockStyle.Fill;nav.Controls.Add(search,4,0);layout.Controls.Add(nav,0,0);
            var commands=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=5,RowCount=1};
            commands.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,166));commands.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,120));commands.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));commands.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,162));commands.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,170));
            allFolders.Text="Search all folders";allFolders.Dock=DockStyle.Fill;allFolders.Checked=true;issues.Text="Issues only";issues.Dock=DockStyle.Fill;
            summary.Dock=DockStyle.Fill;summary.TextAlign=ContentAlignment.MiddleRight;summary.ForeColor=muted;summary.AutoEllipsis=true;
            ButtonStyle(recover,"Recover selected",true);ButtonStyle(recoverAll,"Recover folder",false);
            commands.Controls.Add(allFolders,0,0);commands.Controls.Add(issues,1,0);commands.Controls.Add(summary,2,0);commands.Controls.Add(recover,3,0);commands.Controls.Add(recoverAll,4,0);layout.Controls.Add(commands,0,1);
            var split=new SplitContainer{Dock=DockStyle.Fill,SplitterWidth=5,Orientation=Orientation.Vertical,FixedPanel=FixedPanel.Panel1,Width=950,SplitterDistance=240,Panel1MinSize=155,Panel2MinSize=300};
            var pane=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,BackColor=Brand.Elevated};pane.RowStyles.Add(new RowStyle(SizeType.Absolute,27));pane.RowStyles.Add(new RowStyle(SizeType.Percent,100));var title=LabelFor("  Folders");title.Font=new Font("Segoe UI",10,FontStyle.Bold);pane.Controls.Add(title,0,0);
            icons.ImageSize=new Size(18,18);icons.ColorDepth=ColorDepth.Depth32Bit;icons.Images.Add("folder",FileIcon(true));icons.Images.Add("file",FileIcon(false));tree.ImageList=icons;tree.ImageKey="folder";tree.SelectedImageKey="folder";
            tree.Dock=DockStyle.Fill;tree.HideSelection=false;tree.BorderStyle=BorderStyle.None;tree.ShowNodeToolTips=true;tree.BackColor=Brand.Elevated;tree.ForeColor=Brand.Text;pane.Controls.Add(tree,0,1);split.Panel1.Controls.Add(pane);
            grid.Dock=DockStyle.Fill;grid.BackgroundColor=Brand.Panel;grid.BorderStyle=BorderStyle.FixedSingle;grid.VirtualMode=true;grid.ReadOnly=true;grid.AllowUserToAddRows=false;grid.AllowUserToDeleteRows=false;grid.AllowUserToResizeRows=false;grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;grid.MultiSelect=true;grid.RowHeadersVisible=false;grid.AutoGenerateColumns=false;grid.RowTemplate.Height=27;
            grid.ColumnHeadersDefaultCellStyle.BackColor=Brand.Canvas;grid.ColumnHeadersDefaultCellStyle.ForeColor=Brand.Teal;grid.EnableHeadersVisualStyles=false;grid.ColumnHeadersHeight=31;grid.DefaultCellStyle.BackColor=Brand.Panel;grid.DefaultCellStyle.ForeColor=Brand.Text;grid.GridColor=Brand.Border;grid.DefaultCellStyle.SelectionBackColor=teal;grid.DefaultCellStyle.SelectionForeColor=Color.White;grid.AlternatingRowsDefaultCellStyle.BackColor=Brand.Elevated;
            grid.Columns.Add(new DataGridViewImageColumn{HeaderText="",Width=32,ImageLayout=DataGridViewImageCellLayout.Normal,SortMode=DataGridViewColumnSortMode.NotSortable});
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Name",AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill,MinimumWidth=140,SortMode=DataGridViewColumnSortMode.NotSortable});
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Type",Width=95,SortMode=DataGridViewColumnSortMode.NotSortable});
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Size",Width=96,SortMode=DataGridViewColumnSortMode.NotSortable});
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Data check",Width=150,SortMode=DataGridViewColumnSortMode.NotSortable});
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Location",Width=185,Visible=false,SortMode=DataGridViewColumnSortMode.NotSortable});
            grid.CellValueNeeded+=(s,e)=>{if(e.RowIndex<0||e.RowIndex>=shown.Count)return;var r=shown[e.RowIndex];switch(e.ColumnIndex){case 0:e.Value=icons.Images[r.IsFolder?"folder":"file"];break;case 1:e.Value=r.Name;break;case 2:e.Value=r.IsFolder?"Folder":FileType(r.Name);break;case 3:e.Value=r.IsFolder?"":r.File.Data==null?"—":FileSize(r.File.Size);break;case 4:e.Value=r.IsFolder?r.Folder.TotalFiles.ToString("N0")+" files":AuditLabel(r.File);break;case 5:e.Value=ParentPath(r.Path);break;}};
            grid.CellFormatting+=(s,e)=>{if(e.RowIndex<0||e.RowIndex>=shown.Count||e.ColumnIndex!=4)return;var r=shown[e.RowIndex];if(!r.IsFolder){if(r.File.Audit==AuditStatus.Failed)e.CellStyle.ForeColor=Color.FromArgb(244,117,108);else if(r.File.Audit==AuditStatus.FormatWarning||!r.File.Eligible)e.CellStyle.ForeColor=Color.FromArgb(238,185,94);else if(r.File.Audit==AuditStatus.Readable)e.CellStyle.ForeColor=Brand.Teal;}};
            grid.CellToolTipTextNeeded+=(s,e)=>{if(e.RowIndex<0||e.RowIndex>=shown.Count)return;var r=shown[e.RowIndex];e.ToolTipText=r.IsFolder?r.Path:r.Path+"\r\n"+(r.File.Reason??r.File.AuditDetail??"Not checked");};
            split.Panel2.Controls.Add(grid);layout.Controls.Add(split,0,2);browserInfo.Text="Open a source and scan a partition to browse folders.";browserInfo.Dock=DockStyle.Fill;browserInfo.ForeColor=muted;browserInfo.TextAlign=ContentAlignment.MiddleLeft;browserInfo.AutoEllipsis=true;layout.Controls.Add(browserInfo,0,3);
        }
        void BuildDiagnostics(){
            diagTab.BackColor=Brand.Panel;
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(9)};
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,34));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,45));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,57));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));diagTab.Controls.Add(layout);
            var title=new Label{Text="Lazarus Pulse  |  Drive and file diagnostics",Dock=DockStyle.Fill,ForeColor=Brand.Teal,Font=new Font("Segoe UI",13,FontStyle.Bold),TextAlign=ContentAlignment.MiddleLeft};layout.Controls.Add(title,0,0);
            var controls=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,RowCount=1};
            controls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,180));controls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,165));controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));controls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,140));
            ButtonStyle(checkFiles,"Check all file data",true);ButtonStyle(health,"Drive health",false);ButtonStyle(saveReport,"Save report",false);controls.Controls.Add(checkFiles,0,0);controls.Controls.Add(health,1,0);controls.Controls.Add(saveReport,3,0);layout.Controls.Add(controls,0,1);
            diagnosticInfo.Text="Check file data across recognized partitions. Hardware failure prediction is available on supported physical disks.";diagnosticInfo.Dock=DockStyle.Fill;diagnosticInfo.TextAlign=ContentAlignment.MiddleLeft;diagnosticInfo.ForeColor=muted;layout.Controls.Add(diagnosticInfo,0,2);
            ReportStyle(reportBox);reportBox.Text="Device discovery, metadata scan and diagnostic reports appear here.";layout.Controls.Add(reportBox,0,3);
        }
        void ReportStyle(TextBox box){box.Dock=DockStyle.Fill;box.Multiline=true;box.ReadOnly=true;box.BackColor=Brand.Elevated;box.ForeColor=Brand.Text;box.ScrollBars=ScrollBars.Both;box.WordWrap=false;box.Font=new Font("Consolas",9.5f);}
        void BuildDeepScan(){
            deepTab.BackColor=Brand.Panel;var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Padding=new Padding(9)};
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,34));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,45));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,48));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,25));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,72));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));deepTab.Controls.Add(layout);
            var title=new Label{Text="Lazarus DeepScan  |  Full surface read",Dock=DockStyle.Fill,ForeColor=Brand.Teal,Font=new Font("Segoe UI",13,FontStyle.Bold),TextAlign=ContentAlignment.MiddleLeft};layout.Controls.Add(title,0,0);
            var controls=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1};controls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,190));controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));controls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,140));
            ButtonStyle(surface,"Full surface read",true);ButtonStyle(deepSave,"Save report",false);controls.Controls.Add(surface,0,0);controls.Controls.Add(deepSave,2,0);layout.Controls.Add(controls,0,1);
            deepInfo.Text="Read every addressable block of the opened physical disk, image or volume. Recover important files before long reads.";deepInfo.Dock=DockStyle.Fill;deepInfo.TextAlign=ContentAlignment.MiddleLeft;deepInfo.ForeColor=Brand.Muted;layout.Controls.Add(deepInfo,0,2);
            var legend=LabelFor("Surface map   |   Teal: read    Amber: slow    Red: failed range    Gray: untested");legend.ForeColor=Brand.Muted;layout.Controls.Add(legend,0,3);map.Dock=DockStyle.Fill;layout.Controls.Add(map,0,4);
            ReportStyle(deepReport);deepReport.Text="Surface results and byte offsets appear here.";layout.Controls.Add(deepReport,0,5);
        }
    }
}