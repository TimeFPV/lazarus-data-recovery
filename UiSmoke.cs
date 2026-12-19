using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace DiskRescue {
 internal static class UiSmoke {
  static object F(RescueForm f,string n){return typeof(RescueForm).GetField(n,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(f);}
  static object Invoke(RescueForm f,string n,params object[] args){return typeof(RescueForm).GetMethod(n,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(f,args);}
  static async Task Run(RescueForm f,string n,params object[] args){await (Task)Invoke(f,n,args);}
  static void Require(bool yes,string text){if(!yes)throw new Exception("FAIL "+text);Console.WriteLine("PASS: "+text);}
  static void Shot(Form f,string p){f.PerformLayout();using(var b=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(b,new Rectangle(0,0,b.Width,b.Height));b.Save(p);}}
  [STAThread]static int Main(string[] args){
    int result=1;
    Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
    using(var form=new RescueForm()){
      form.ShowInTaskbar=false;form.Opacity=0;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-30000,-30000);
      SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
      form.Shown+=async(s,e)=>{
      try{
        var start=DateTime.Now;while((bool)F(form,"busy")){await Task.Delay(40);if((DateTime.Now-start).TotalSeconds>40)throw new Exception("Discovery timeout");}
        var disks=(ComboBox)F(form,"disks");Require(disks.Items.Count>0,"Device selector enumerated "+disks.Items.Count+" physical/volume alternatives (metadata only)");
        ((RadioButton)F(form,"file")).Checked=true;((TextBox)F(form,"image")).Text=Path.Combine(args[0],"NTFS-demo.img");
        await Run(form,"OpenSource");await Run(form,"Scan");
        var tree=(TreeView)F(form,"tree");var grid=(DataGridView)F(form,"grid");var state=(VolumeState)F(form,"loaded");
        if(state==null||tree.Nodes.Count!=1||tree.Nodes[0].Nodes.Count<3)Console.WriteLine(F(form,"reportText").ToString());
        Require(state!=null&&tree.Nodes.Count==1&&tree.Nodes[0].Nodes.Count>=3,"NTFS browser tree and root index displayed");
        var music=state.Index.Root.Children["Music"];Invoke(form,"Navigate",music,true);
        Require(grid.RowCount==3&&((FolderNode)F(form,"currentFolder"))==music,"Folder navigation shows only direct folder contents");
        var bread=(ToolStrip)F(form,"breadcrumb");Require(bread.Items.OfType<ToolStripButton>().Count()==2,"Clickable root and folder breadcrumbs displayed");
        bread.Items.OfType<ToolStripButton>().First().PerformClick();
        Require(((FolderNode)F(form,"currentFolder"))==state.Index.Root,"Breadcrumb navigates to root");
        ((Button)F(form,"back")).PerformClick();Require(((FolderNode)F(form,"currentFolder"))==music,"Back returns to prior folder");
        ((Button)F(form,"up")).PerformClick();Require(((FolderNode)F(form,"currentFolder"))==state.Index.Root,"Up navigates to parent");
        ((TextBox)F(form,"search")).Text="fragmented";Invoke(form,"Filter");Require(grid.RowCount==1,"Global search narrows results");
        Invoke(form,"Navigate",music,true);await Task.Delay(200);Shot(form,args[1]);
        await Run(form,"CheckAllFiles",false);Require(F(form,"reportText").ToString().Contains("Readable: 5"),"All-partition audit UI reports file results");
        ((TabControl)F(form,"tabs")).SelectedTab=(TabPage)F(form,"browserTab");((CheckBox)F(form,"issues")).Checked=true;
        Require(grid.RowCount==2,"Issues-only browser shows metadata issues");
        await Run(form,"ScanSurface",false);
        Require(F(form,"reportText").ToString().Contains("Surface read completed")&&((SurfaceMap)F(form,"map")).Cells.All(x=>x==1),"Surface diagnostics UI report and green map");
        await Task.Delay(400);Shot(form,args[2]);
        var tc=(TabControl)F(form,"tabs");Require(tc.TabPages.Count==4&&tc.TabPages[0].Text=="Lazarus Explorer"&&tc.TabPages[1].Text=="Lazarus DeepScan"&&tc.TabPages[2].Text=="Lazarus Pulse"&&tc.TabPages[3].Text=="Lazarus Clone","Four branded module views available");
        var modes=(TabControl)F(form,"cloneModes");Require(modes.TabPages.Count==2&&modes.TabPages[0].Text=="Disk to disk"&&modes.TabPages[1].Text=="Image file","Clone offers separate direct disk and image-file modes");
        ((TabControl)F(form,"tabs")).SelectedTab=(TabPage)F(form,"cloneTab");modes.SelectedTab=(TabPage)F(form,"directCloneTab");
        Require(!((Button)F(form,"directStart")).Enabled&&!((Button)F(form,"directInspect")).Enabled&&((ComboBox)F(form,"directTargets")).SelectedIndex==-1,"Direct clone refuses a raw image source and has no default target");
        Require(((ComboBox)F(form,"directTargets")).Items.Cast<DeviceChoice>().All(d=>!d.Volume&&d.Number.HasValue),"Direct targets list only physical disk numbers");
        await Task.Delay(300);Shot(form,args[4]);
        string dest=Path.Combine(Path.GetTempPath(),"LazarusUiClone_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dest);await Run(form,"CloneTo",dest,false);
        Require(F(form,"lastCloneImage") is string && File.Exists((string)F(form,"lastCloneImage")),"Clone UI creates and finalizes test image");
        Require(((SurfaceMap)F(form,"cloneMap")).Cells.All(x=>x==1)&&((Button)F(form,"openClone")).Enabled,"Clone UI reports complete map and open image action");
        await Task.Delay(400);Shot(form,args[3]);
        foreach(var name in new[]{"FAT32-demo.img","exFAT-demo.img"}){
          ((RadioButton)F(form,"file")).Checked=true;((TextBox)F(form,"image")).Text=Path.Combine(args[0],name);await Run(form,"OpenSource");await Run(form,"Scan");var index=(VolumeState)F(form,"loaded");
          Require(index!=null&&index.Index.Root.Children.Count>0,name+" browser opens and indexes folder hierarchy");
        }
        result=0;
      }catch(Exception ex){Console.Error.WriteLine(ex);}finally{form.Close();}
      };
      Application.Run(form);
    }
    return result;
  }
 }
}
