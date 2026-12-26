using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using static Maybe.Inspection;
using static Maybe.Package;

namespace Maybe;

internal sealed partial class ManagedPlan
{
    static void SaveMarker<T>(string dir,T value)
    {
        using var stream=new FileStream(Path.Combine(dir,Marker),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(stream,value);
        stream.Flush(true);
    }

    // Only retire files we can attribute to a known release. Retain additions
    // or edited resources for the user instead of recursively deleting them.
    bool Disposable(string id,string dir)
    {
        var expected=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(id==RuntimeStamp.Folder)
        {
            expected["backup/"+Gui]=host.StockGui;
            expected["backup/"+Core]=host.StockCore;
        }
        if(id!=RuntimeStamp.Folder)
        {
            var old=installed[id];
            foreach(var asset in old.Info.Resources) expected[asset.Key]=asset.Value;
        }
        var dirs=new Stack<string>();
        dirs.Push(dir);
        while(dirs.TryPop(out var path))
        foreach(var file in Directory.EnumerateFileSystemEntries(path))
        {
            RejectLink(file);
            if(Directory.Exists(file)) { dirs.Push(file); continue; }
            var key=Path.GetRelativePath(dir,file).Replace('\\','/');
            if(key!=Marker && (!expected.TryGetValue(key,out var hash) || Hash(file)!=hash)) return false;
        }
        return true;
    }

    internal string Commit(Action<int,string> report)
    {
        using var processLock=new FileStream(Path.Combine(root,"MAA.exe"),FileMode.Open,FileAccess.Read,FileShare.None);
        if(Convert.ToHexString(SHA256.HashData(processLock))!=host.Exe || InUse(root))
            throw new IOException("MAA 正在运行或程序版本已经改变。");
        string key=Guid.NewGuid().ToString("N");
        var tx=Location("transaction-"+key);
        string Stage(string id)=>Path.Combine(tx,"new",id);
        string Retired(string id)=>Path.Combine(tx,"old",id);
        var changed=write.Keys.ToList();
        if(action==Operation.Uninstall) changed.Add(selected.Id);
        if(ChangesRuntime) changed.Add(RuntimeStamp.Folder);
        var stampTime=DateTimeOffset.Now;
        var undo=new Stack<Action>();
        var stagedHashes=new Dictionary<string,string>();
        string Expected(string name)=>name==Gui ? target?.Host.Gui??host.StockGui : target?.Host.Core??host.StockCore;
        void VerifyLive()
        {
            Require(Path.Combine(root,Gui),gui);
            Require(Path.Combine(root,Core),core);
            if(InUse(root)) throw new IOException("请先退出目标 MAA。");
        }
        void Replace(string name,string oldHash)
        {
            var expected=Expected(name);
            if(expected==oldHash) return;
            string live=Path.Combine(root,name), prepared=Path.Combine(tx,name), restore=prepared+".undo";
            RejectLink(live);
            Require(live,oldHash);
            Require(prepared,expected);
            if(oldHash=="")
            {
                File.Move(prepared,live);
                undo.Push(()=>File.Delete(live));
            }
            else
            {
                File.Replace(prepared,live,restore);
                undo.Push(()=>File.Replace(restore,live,null));
            }
            Require(live,expected);
        }
        void CheckModule(Plugin p,string dir)
        {
            p.CheckPlugin(dir);
            if(!p.HasAssets(dir) || p.GetReceipt(dir)!=p.Registration(host,stampTime))
                throw new IOException("插件资源或注册信息校验失败。");
        }
        VerifyLive();
        Directory.CreateDirectory(tx);
        try
        {
            report(15,"校验插件和运行环境");
            if(ChangesRuntime)
            {
                if(target!=null)
                {
                    selected.Store.ExtractRuntime(target,tx);
                    var runtime=Stage(RuntimeStamp.Folder);
                    var dest=Directory.CreateDirectory(Path.Combine(runtime,"backup")).FullName;
                    foreach(var name in new[]{Gui,Core})
                    {
                        var file=Path.Combine(dest,name);
                        File.Copy(backup[name],file);
                        Require(file,name==Gui?host.StockGui:host.StockCore);
                    }
                    SaveMarker(runtime,target.Stamp);
                    stagedHashes[RuntimeStamp.Folder]=Hash(Path.Combine(runtime,Marker));
                }
                else foreach(var name in new[]{Gui,Core})
                {
                    var file=Path.Combine(tx,name);
                    File.Copy(backup[name],file);
                    Require(file,Expected(name));
                }
            }
            foreach(var (id,p) in write)
            {
                var dir=Stage(id);
                p.Extract(dir);
                SaveMarker(dir,p.Registration(host,stampTime));
                CheckModule(p,dir);
                stagedHashes[id]=Hash(Path.Combine(dir,Marker));
            }
            report(40,"复核目标目录和已安装插件");
            var check=new ManagedPlan(selected,root,host);
            if(!fingerprint.SequenceEqual(check.fingerprint)) throw new IOException("目标状态已改变，请刷新。");
            VerifyLive();
            Directory.CreateDirectory(Path.Combine(tx,"old"));
            File.WriteAllBytes(Path.Combine(tx,"pending.json"),JsonSerializer.SerializeToUtf8Bytes(new{
                OriginalGui=gui,OriginalCore=core,Changes=changed,NewMarkers=stagedHashes}));
            if(ChangesRuntime)
            {
                Replace(Core,core);
                report(55,"写入共享运行环境");
                Replace(Gui,gui);
            }
            report(70,"提交安装记录");
            foreach(var id in changed)
            {
                var live=Location(id);
                var before=Retired(id);
                var next=Stage(id);
                RejectLink(live);
                if(Directory.Exists(live))
                {
                    if(id==RuntimeStamp.Folder ? current==null : !installed.ContainsKey(id))
                        throw new IOException("发现未登记目录，已停止操作。");
                    Directory.Move(live,before);
                    undo.Push(()=>Directory.Move(before,live));
                }
                if(Directory.Exists(next))
                {
                    Directory.Move(next,live);
                    undo.Push(()=>Directory.Move(live,next));
                }
            }
            report(90,"复核文件和共享环境");
            Require(Path.Combine(root,Gui),Expected(Gui));
            Require(Path.Combine(root,Core),Expected(Core));
            if(target!=null)
            {
                if(ReadMarker<RuntimeStamp>(shared)!=target.Stamp) throw new IOException("运行环境记录不符。");
                CheckBackup(shared);
            }
            foreach(var (id,p) in write) CheckModule(p,Location(id));
            foreach(var (id,r) in receipts)
                if(!changed.Contains(id) && ReadMarker<Receipt>(Location(id))!=r)
                    throw new IOException("其他插件的注册信息发生变化。");
            if(action==Operation.Uninstall && Directory.Exists(Location(selected.Id)))
                throw new IOException("插件未成功移除。");
        }
        catch(Exception failure)
        {
            var errors=new List<Exception>();
            while(undo.TryPop(out var rollback))
                try { rollback(); } catch(Exception error) { errors.Add(error); }
            if(errors.Count>0) throw new IOException("回滚未完成，请保留事务备份 "+tx,
                new AggregateException(errors.Prepend(failure)));
            try { Directory.Delete(tx,true); } catch(IOException) { }
            throw new IOException("本次操作未生效，已还原。"+failure.Message,failure);
        }
        var result=action switch {
            Operation.UpdateRuntime or Operation.RepairRuntime=>$"共享运行环境 v{target!.Version} 已就绪，插件保持原版本。",
            Operation.Uninstall=>target==null?"已卸载最后一个插件，原版 MAA 已还原。":"已卸载插件，保留共享环境和其他插件。",
            Operation.Repair=>"已修复插件。",
            Operation.Update=>"已更新插件。",
            _=>"已安装插件。"
        };
        try
        {
            // Successful operations leave no transaction directory in the active namespace.
            var saved=Location("preserved-"+key);
            Directory.Move(tx,saved);
            tx=saved;
            foreach(var id in changed)
            {
                var old=Retired(id);
                if(!Directory.Exists(old)) continue;
                if(Disposable(id,old)) Directory.Delete(old,true);
                else
                {
                    var keep=Location("preserved-"+key+"-"+id);
                    Directory.Move(old,keep);
                    result+=" 已保留修改过的文件 "+keep;
                }
            }
            Directory.Delete(tx,true);
            if(!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {
            result+=" 清理未完成，旧文件保留在 "+tx;
        }
        report(100,"完成");
        return result;
    }
}
