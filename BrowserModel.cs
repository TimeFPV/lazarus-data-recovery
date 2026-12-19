using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace DiskRescue {
    internal enum AuditStatus { Unchecked, Readable, FormatWarning, Failed }
    internal sealed class FolderNode {
        public string Name, Path;
        public FolderNode Parent;
        public readonly Dictionary<string,FolderNode> Children=new Dictionary<string,FolderNode>(StringComparer.Ordinal);
        public readonly List<Entry> Files=new List<Entry>();
        public int TotalFiles, EligibleFiles;
        public int Depth;
        public IEnumerable<FolderNode> OrderedChildren(){return Children.Values.OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase);}
        public IEnumerable<Entry> RecursiveFiles(){
            var q=new Stack<FolderNode>();q.Push(this);
            while(q.Count>0){var n=q.Pop();foreach(var f in n.Files)yield return f;foreach(var child in n.Children.Values)q.Push(child);}
        }
    }
    internal sealed class BrowserRow {
        public FolderNode Folder;
        public Entry File;
        public bool IsFolder{get{return Folder!=null;}}
        public string Name{get{return IsFolder?Folder.Name:File.Name;}}
        public string Path{get{return IsFolder?Folder.Path:File.BrowsePath??File.Path;}}
    }
    internal sealed class BrowserIndex {
        public readonly FolderNode Root=new FolderNode{Name="Root",Path="",Depth=0};
        public readonly List<FolderNode> Folders=new List<FolderNode>();
        public IReadOnlyList<Entry> Files;
        public static string DisplayComponent(string input){
            if(string.IsNullOrEmpty(input))return "_";
            var invalid=System.IO.Path.GetInvalidFileNameChars();
            string s=new string(input.Select(c=>invalid.Contains(c)||char.IsControl(c)?'_':c).ToArray());
            return s=="."||s==".."?"_"+s:s;
        }
        public static string Join(string parent,string name){return string.IsNullOrEmpty(parent)?name:parent+"\\"+name;}
        FolderNode Ensure(string path){
            FolderNode current=Root;
            if(string.IsNullOrEmpty(path))return current;
            foreach(string part in path.Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries)){
                FolderNode next;
                if(!current.Children.TryGetValue(part,out next)){
                    next=new FolderNode{Name=part,Path=Join(current.Path,part),Parent=current,Depth=current.Depth+1};
                    current.Children.Add(part,next);Folders.Add(next);
                }
                current=next;
            }
            return current;
        }
        static string ParentPath(string path){int i=path.LastIndexOf('\\');return i<0?"":path.Substring(0,i);}
        public static BrowserIndex Build(ScanResult scan,CancellationToken ct){
            var result=new BrowserIndex{Files=scan.Files};
            foreach(var dir in scan.Directories){ct.ThrowIfCancellationRequested();result.Ensure(dir.BrowsePath??dir.Path);}
            foreach(var e in scan.Files){
                ct.ThrowIfCancellationRequested();
                var folder=result.Ensure(ParentPath(e.BrowsePath??e.Path));
                folder.Files.Add(e);
                for(var p=folder;p!=null;p=p.Parent){p.TotalFiles++;if(e.Eligible)p.EligibleFiles++;}
            }
            foreach(var dir in result.Folders.Concat(new[]{result.Root}))dir.Files.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name));
            return result;
        }
        public static bool IsIssue(Entry e){return !e.Eligible||e.Audit==AuditStatus.Failed||e.Audit==AuditStatus.FormatWarning;}
        public List<BrowserRow> View(FolderNode folder,string query,bool allFolders,bool issuesOnly){
            string q=(query??"").Trim();
            if(q.Length==0&&!issuesOnly){
                var rows=new List<BrowserRow>();rows.AddRange(folder.OrderedChildren().Select(x=>new BrowserRow{Folder=x}));
                rows.AddRange(folder.Files.Select(x=>new BrowserRow{File=x}));return rows;
            }
            string prefix=folder.Path.Length==0?"":folder.Path+"\\";
            Func<string,bool> inScope=p=>allFolders||prefix.Length==0||p.StartsWith(prefix,StringComparison.Ordinal);
            Func<string,bool> match=p=>q.Length==0||p.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0;
            var output=new List<BrowserRow>();
            if(!issuesOnly)output.AddRange(Folders.Where(x=>inScope(x.Path)&&match(x.Path)).OrderBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).Select(x=>new BrowserRow{Folder=x}));
            output.AddRange(Files.Where(x=>{string p=x.BrowsePath??x.Path;return inScope(p)&&match(p)&&(!issuesOnly||IsIssue(x));}).OrderBy(x=>x.BrowsePath??x.Path,StringComparer.OrdinalIgnoreCase).Select(x=>new BrowserRow{File=x}));
            return output;
        }
        public static List<Entry> Resolve(IEnumerable<BrowserRow> rows){
            var selected=new HashSet<Entry>();
            foreach(var row in rows){
                if(row.IsFolder){foreach(var e in row.Folder.RecursiveFiles())if(e.Eligible)selected.Add(e);}
                else if(row.File.Eligible)selected.Add(row.File);
            }
            return selected.OrderBy(e=>e.Path,StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
    internal sealed class VolumeState {
        public ScanResult Scan;
        public BrowserIndex Index;
        public static VolumeState Build(ScanResult result,CancellationToken ct){return new VolumeState{Scan=result,Index=BrowserIndex.Build(result,ct)};}
    }
}
