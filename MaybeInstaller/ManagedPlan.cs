using System.IO;
using System.Text.Json;
using static Maybe.Inspection;
using static Maybe.Package;

namespace Maybe;

internal record RuntimeView(string? Current,string? Upgrade,string? Required,int Users,string Members,
                            string Fingerprint,long Bytes);

internal sealed partial class ManagedPlan
{
    readonly Plugin selected;
    readonly string root,folder,shared;
    readonly Host host;
    readonly RuntimeBuild[] builds;
    readonly Dictionary<string,Plugin> write=new();
    readonly Dictionary<string,string> backup=new();
    readonly List<string> fingerprint=new();
    readonly Catalog catalog;
    readonly string gui,core;
    RuntimeBuild? current,target,previous;
    Host InstalledHost=>previous?.Host??host;
    bool broken;
    Operation action;
    string Location(string id)=>Path.Combine(folder,id);

    ManagedPlan(Plugin plugin,string directory,Host h)
    {
        selected=plugin;
        root=directory;
        host=h;
        folder=Path.Combine(root,Folder);
        shared=Location(RuntimeStamp.Folder);
        catalog=plugin.Store.Current??throw new IOException("请重新加载 MMU 目录。");
        builds=catalog.Runtimes.Where(b=>b.Host.Exe==host.Exe)
            .OrderByDescending(b=>Version.Parse(b.Version)).ToArray();
        selected.CheckTarget(root);
        RejectLink(shared);
        gui=Hash(Path.Combine(root,Gui));
        core=Hash(Path.Combine(root,Core));
        fingerprint.Add(gui+core);
        if(File.Exists(folder) || File.Exists(shared)) throw new IOException("运行环境目录被其他文件占用。");
        if(Directory.Exists(shared))
        {
            var stamp=ReadMarker<RuntimeStamp>(shared);
            var registered=catalog.Runtimes.SingleOrDefault(b=>b.Stamp==stamp)
                ?? throw new IOException("未找到匹配的运行环境记录，请使用含该版本的完整目录。");
            if(registered.Host.Exe==h.Exe) current=registered;
            else
            {
                if(Version.Parse(registered.Host.Version)>=Version.Parse(h.Version))
                    throw new IOException("目标 MAA 并非更高版本，已保留旧环境和备份。");
                if(gui!=h.StockGui || core!=h.StockCore)
                    throw new IOException("新 MAA 的主程序、界面与核心未全部匹配官方构建，暂不迁移。");
                previous=registered;
            }
            CheckBackup(shared,InstalledHost);
        }
        ScanMembers();
        foreach(var (name,actual,stock,expected) in new[]{
            (Gui,gui,h.StockGui,current?.Host.Gui),(Core,core,h.StockCore,current?.Host.Core)})
        {
            if(current==null)
            {
                if(actual!=stock) throw new IOException(name+" 并非受支持的原版文件，已停止操作。");
                backup[name]=Path.Combine(root,name);
            }
            if(current!=null && actual!=expected)
            {
                if(actual!="" && actual!=stock) throw new IOException(name+" 有未知改动，MMU 不会覆盖。");
                broken=true;
            }
        }
    }

    T ReadMarker<T>(string dir) where T:class
    {
        var file=Path.Combine(dir,Marker);
        RejectLink(file);
        if(!File.Exists(file) || new FileInfo(file).Length>4096) throw new IOException(".runtime/install.json 缺失或超过 4096 字节。");
        fingerprint.Add(Path.GetFileName(dir)+"@"+Hash(file));
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(file))??throw new IOException(".runtime/install.json 记录为空。");
    }

    void CheckBackup(string dir,Host owner)
    {
        var path=Path.Combine(dir,"backup");
        RejectLink(path);
        foreach(var (name,expected) in new[]{(Gui,owner.StockGui),(Core,owner.StockCore)})
        {
            var file=Path.Combine(path,name);
            RejectLink(file);
            if(Hash(file)!=expected) throw new IOException("原版备份不完整，无法安全更新或还原 "+name);
            backup[name]=file;
        }
    }

    RuntimeBuild Resolve(IEnumerable<Plugin> plugins,bool newest=false)
    {
        var requests=plugins.ToArray();
        // An unverified registration may still be loaded by the host. A
        // runtime upgrade must retain every capability it could be using.
        bool preserve=current!=null && members.Values.Any(m=>m.Verified==null);
        bool Meets(RuntimeBuild b)=>requests.All(p=>b.Stamp.Supports(p.Info.Extension!,p.Info.Runtime)) &&
            (!preserve || !current!.Features.Split(',').Except(b.Features.Split(',')).Any());
        if(!newest && current!=null && Meets(current)) return current;
        return builds.FirstOrDefault(b=>(current==null || Version.Parse(b.Version)>=Version.Parse(current.Version)) && Meets(b))
            ?? throw new IOException("没有可同时满足全部插件的运行环境，请更新 MMU 目录。");
    }

    void CheckBaseline(Plugin p)
    {
        foreach(var (file,hash) in p.Info.Baseline)
            if(Hash(Path.Combine(root,file))!=hash) throw new IOException($"MAA 基础资源 {file} 缺失或校验值不符。");
        foreach(var file in new[]{"MAA.runtimeconfig.json","externals/Newtonsoft.Json.dll","MaaUtils.dll"})
            if(!File.Exists(Path.Combine(root,file))) throw new IOException($"MAA 缺少基础文件 {file}。");
    }

    void Plan(Operation op)
    {
        action=op;
        if(previous!=null)
        {
            if(op!=Operation.Migrate) throw new IOException("需先迁移原 MAA 的插件。");
            PlanMigration();
            return;
        }
        var after=Verified.ToDictionary(p=>p.Id);
        var member=members.GetValueOrDefault(selected.Id);
        if(op is not (Operation.UpdateRuntime or Operation.RepairRuntime))
        {
            if(member?.Issue!=null && !(op==Operation.Repair && member.Switchable))
                throw new IOException(member.Issue);
            RejectLink(Location(selected.Id));
            if(File.Exists(Location(selected.Id))) throw new IOException("插件目录被同名文件占用。");
        }
        void Replace(Plugin p)
        {
            CheckSlot(p);
            CheckBaseline(p);
            after[p.Id]=write[p.Id]=p;
        }
        switch(op)
        {
            case Operation.Install:
            case Operation.Repair: Replace(selected); break;
            case Operation.Update: Replace(selected.Upgrade(host)??throw new IOException("无可用更新。")); break;
            case Operation.Uninstall: after.Remove(selected.Id); break;
            case Operation.RepairRuntime: target=current; return;
            case Operation.UpdateRuntime: break;
            default: throw new IOException("不支持的操作。");
        }
        target=op==Operation.Uninstall && members.Count==1 ? null : Resolve(after.Values,op==Operation.UpdateRuntime);
    }

    public static Status Inspect(Plugin p,string root,Host host)
    {
        var plan=new ManagedPlan(p,root,host);
        return plan.Describe();
    }

    Status Describe()
    {
        var member=members.GetValueOrDefault(selected.Id);
        var active=member?.Verified;
        var receipt=member?.Receipt;
        RuntimeBuild? newest=current==null ? null : Resolve(Verified,true);
        Status Show(Mode mode,string message,bool switchable=false)
        {
            var provider=target??current;
            var runtime=new RuntimeView((current??previous)?.Version,newest!=current ? newest?.Version : null,
                provider?.Version,members.Count,string.Join("、",members.Values.Select(m=>m.Name)),
                string.Join("|",fingerprint),provider?.Bytes??0);
            return new(root,host.Version,mode,message,InUse(root),host,receipt){Runtime=runtime,CanSwitchBuild=switchable};
        }
        if(broken) return Show(Mode.EnvironmentRepair,"运行环境文件缺失或已还原。可单独修复，插件不变。");
        if(previous!=null)
        {
            Plan(Operation.Migrate);
            return Show(Mode.Migration,MigrationMessage());
        }
        try
        {
            if(member?.Issue is {} issue)
            {
                if(member.Switchable) Plan(Operation.Repair);
                return Show(Mode.Conflict,issue,member.Switchable);
            }
            if(active==null)
            {
                Plan(Operation.Install);
                return Show(Mode.Clean,current==null ? "首次安装将备份原版文件并自动配置运行环境。" :
                    target==current ? "可直接安装，无需替换共享环境。" : "安装时将一并升级运行环境，保留其他插件。");
            }
            CheckSlot(active);
            if(active.Info.Version!=selected.Info.Version) throw new IOException("插件版本发生变化，请刷新。");
            if(selected.AssetIssue(Location(selected.Id),host.Version) is {} reason)
            {
                Plan(Operation.Repair);
                return Show(Mode.Incomplete,reason+" 可单独修复。");
            }
            if(selected.Upgrade(host) is {} next)
            {
                Plan(Operation.Update);
                return Show(Mode.Upgrade,$"可更新至 v{next.Info.Version}。"+(target==current?"运行环境无需变更。":"将自动升级运行环境。"));
            }
            return Show(Mode.Installed,"插件与共享环境已通过校验。"+(members.Count==1?"卸载后恢复原版 MAA。":"卸载后其他插件可继续使用。"));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            return Show(Mode.Conflict,ex.Message);
        }
    }

    public static ManagedPlan Create(Plugin p, Status status, Operation action)
    {
        if(!status.Allows(action)) throw new IOException("当前状态不允许此操作。");
        var plan=new ManagedPlan(p,status.Root,status.Host!);
        plan.Plan(action);
        if(string.Join("|",plan.fingerprint)!=status.Runtime?.Fingerprint)
            throw new IOException("共享环境或插件列表已改变，请刷新。");
        return plan;
    }

    bool ChangesRuntime=>target!=current || action==Operation.RepairRuntime;

    public async Task Fetch(Action<int>? progress=null,CancellationToken stop=default)
    {
        if(ChangesRuntime && target!=null) await selected.Store.FetchRuntime(target,progress,stop);
        foreach(var p in write.Values)
        {
            if(action!=Operation.Migrate) await selected.Store.Fetch(p.Release,progress,stop);
            await selected.Store.FetchModule(p.Release,host.Version,progress,stop);
        }
    }
}
