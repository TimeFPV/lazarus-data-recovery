using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace DiskRescue {
    internal sealed class RecoveryResult {
        public string Folder;
        public int Complete, Failed, Skipped;
        public bool Cancelled, Stopped;
    }
    internal static class Recovery {
        static string UniquePath(string directory,string name,long id) {
            string path=Path.Combine(directory,name);
            if(!File.Exists(path)&&!Directory.Exists(path))return path;
            string stem=Path.GetFileNameWithoutExtension(name),extension=Path.GetExtension(name);
            for(int i=0;i<10000;i++){
                path=Path.Combine(directory,stem+" ["+id+(i==0?"":"-"+i)+"]"+extension);
                if(!File.Exists(path)&&!Directory.Exists(path))return path;
            }
            throw new IOException("Too many conflicting names.");
        }
        static string SafeDirectory(string root,string relative) {
            string current=root;
            foreach(var component in relative.Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries)){
                string next=Path.Combine(current,component);
                if(File.Exists(next))next=UniquePath(current,component,0);
                Directory.CreateDirectory(next);
                if((File.GetAttributes(next)&FileAttributes.ReparsePoint)!=0)throw new IOException("Blocked a reparse point in recovery output.");
                current=next;
            }
            return current;
        }
        public static RecoveryResult Run(Source source,IRecoveryVolume volume,IList<Entry> files,string destination,CancellationToken ct,Action<int,string> progress) {
            source.ValidateDestination(destination);
            string session=Path.Combine(destination,"Lazarus_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+"_"+Guid.NewGuid().ToString("N").Substring(0,6));
            Directory.CreateDirectory(session);
            var res=new RecoveryResult{Folder=session};
            string filesDir=Path.Combine(session,"Files"),partialDir=Path.Combine(session,"Partial");
            Directory.CreateDirectory(filesDir);Directory.CreateDirectory(partialDir);
            using(var log=new StreamWriter(Path.Combine(session,"Recovery-log.txt"),false,new System.Text.UTF8Encoding(true))){
                log.AutoFlush=true;
                log.WriteLine("Lazarus Resurrection 0.5 | "+DateTime.Now.ToString("O"));
                log.WriteLine("Source: "+source.Label+" | "+volume.FileSystem+" offset: "+volume.Offset);
                log.WriteLine("Recovered data is not verified against original checksums. A successful copy only means every requested byte was read.");
                for(int i=0;i<files.Count;i++){
                    if(ct.IsCancellationRequested){res.Cancelled=true;break;}
                    Entry e=files[i];
                    progress((int)(100L*i/Math.Max(1,files.Count)),"Recovering "+(i+1).ToString("N0")+" / "+files.Count.ToString("N0")+": "+e.Name);
                    if(!e.Eligible){res.Skipped++;log.WriteLine("SKIP | "+e.Id+" | "+e.Path+" | "+e.Reason);continue;}
                    string temp=null;
                    try{
                        var relative=e.Path;
                        string directory=Path.GetDirectoryName(relative)??"";
                        string folder=SafeDirectory(filesDir,directory);
                        string final=UniquePath(folder,Path.GetFileName(relative),e.Id);
                        if(final.Length>=245){
                            folder=SafeDirectory(filesDir,"_Long paths");
                            final=UniquePath(folder,e.Id+"_"+Ntfs.SafeName(e.Name),e.Id);
                        }
                        temp=Path.Combine(partialDir,e.Id+"_"+Guid.NewGuid().ToString("N")+".partial");
                        using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024))volume.Copy(e,output,ct,n=>{});
                        File.Move(temp,final);
                        res.Complete++;log.WriteLine("COPIED | "+e.Id+" | "+e.Size+" bytes | "+e.Path+" | "+final);
                    }catch(OperationCanceledException){res.Cancelled=true;log.WriteLine("CANCELLED | "+e.Path+" | partial: "+temp);break;}

                    catch(IOException ex){res.Failed++;log.WriteLine("FAILED | "+e.Path+" | "+ex.Message+" | partial: "+temp);}
                    catch(UnauthorizedAccessException ex){res.Failed++;log.WriteLine("FAILED | "+e.Path+" | "+ex.Message+" | partial: "+temp);}
                    catch(ArgumentException ex){res.Failed++;log.WriteLine("FAILED | "+e.Path+" | "+ex.Message+" | partial: "+temp);}
                    catch(NotSupportedException ex){res.Failed++;log.WriteLine("FAILED | "+e.Path+" | "+ex.Message+" | partial: "+temp);}
                    if(res.Failed>=5){res.Stopped=true;log.WriteLine("Stopped after 5 recovery failures; inspect the drive and log before trying again.");break;}
                }
                log.WriteLine("Copied "+res.Complete+" | Failed "+res.Failed+" | Skipped "+res.Skipped+" | Cancelled "+res.Cancelled+" | Stopped early "+res.Stopped);
            }
            return res;
        }
    }
}



