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
    readonly Dictionary<string,Plugin> installed=new();
    readonly Dictionary<string,Receipt> receipts=new();
    readonly Dictionary<string,Plugin> write=new();
    readonly Dictionary<string,string> backup=new();
    readonly List<string> fingerprint=new();
    readonly Catalog catalog;
    readonly string gui,core;
    RuntimeBuild? current,target;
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
            current=builds.SingleOrDefault(b=>b.Stamp==stamp)
                ?? throw new IOException("未找到匹配的运行环境记录，请使用含该版本的完整目录。");
            CheckBackup(shared);
        }
        if(Directory.Exists(folder))
        foreach(var dir in Directory.EnumerateDirectories(folder).Order(StringComparer.Ordinal))
        {
            var id=Path.GetFileName(dir);
            if(id==RuntimeStamp.Folder || id.StartsWith("preserved-",StringComparison.Ordinal)) continue;
            RejectLink(dir);
            if(id.StartsWith("transaction-",StringComparison.Ordinal))
            {
                if(Directory.Exists(Path.Combine(dir,"old")) || File.Exists(Path.Combine(dir,"pending.json")))
                    throw new IOException("发现中断的安装事务，请保留备份并检查 "+dir);
                continue;
            }
            if(!File.Exists(Path.Combine(dir,Marker)))
            {
                if(catalog.Plugins.Any(p=>p.Id.Equals(id,StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("插件目录缺少安装记录，已保留原文件。");
                continue;
            }
            var receipt=ReadMarker<Receipt>(dir);
            var item=catalog.Plugins.SingleOrDefault(p=>p.Id==id)
                ?? throw new IOException("目录缺少已安装插件 "+id+" 的信息。");
            if(receipt.Plugin!=id || receipt.HostVersion!=host.Version)
                throw new IOException("安装记录与当前 MAA 不匹配。请核对 MAA 版本与原版备份。");
            var release=item.Releases.SingleOrDefault(r=>r.Manifest.Version==receipt.Version)
                    ?? throw new IOException("目录中缺少已安装的 "+id+" v"+receipt.Version);
            var p=new Plugin(item,release,plugin.Store);
            p.CheckPlugin(dir);
            var build=p.Info.Hosts.SingleOrDefault(x=>x.Exe==host.Exe);
            if(build==null || build.StockGui!=host.StockGui || build.StockCore!=host.StockCore ||
               receipt!=p.Registration(build,receipt.InstalledAt))
                throw new IOException("插件注册信息或 MAA 构建不匹配，已停止操作。");
            installed.Add(id,p);
            receipts.Add(id,receipt);
            if(current==null || !current.Stamp.Supports(p.Info.Extension!,p.Info.Runtime))
                throw new IOException("共享环境记录缺失或插件接口不兼容，已保留现有文件。");
        }
        if(File.Exists(Location(selected.Id))) throw new IOException("插件目录已被占用。");
        if(current!=null && installed.Count==0) throw new IOException("运行环境缺少插件记录，请检查备份。");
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
        if(!File.Exists(file) || new FileInfo(file).Length>4096) throw new IOException("安装记录缺失或异常。");
        fingerprint.Add(Path.GetFileName(dir)+"@"+Hash(file));
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(file))??throw new IOException("安装记录为空。");
    }

    void CheckBackup(string dir)
    {
        var path=Path.Combine(dir,"backup");
        RejectLink(path);
        foreach(var (name,expected) in new[]{(Gui,host.StockGui),(Core,host.StockCore)})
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
        foreach(var p in requests)
        foreach(var other in requests.Where(other=>string.CompareOrdinal(other.Id,p.Id)<0))
            if(p.Info.Extension!.Conflict(other.Info.Extension!) is {} hook)
                throw new IOException($"「{other.Entry.Name}」与「{p.Entry.Name}」重复使用独占入口 {hook}。");
        bool Meets(RuntimeBuild b)=>requests.All(p=>b.Stamp.Supports(p.Info.Extension!,p.Info.Runtime));
        if(!newest && current!=null && Meets(current)) return current;
        return builds.FirstOrDefault(b=>(current==null || Version.Parse(b.Version)>=Version.Parse(current.Version)) && Meets(b))
            ?? throw new IOException("没有可同时满足全部插件的运行环境，请更新 MMU 目录。");
    }

    bool Baseline(Plugin p)=>p.Info.Baseline.All(kv=>Hash(Path.Combine(root,kv.Key))==kv.Value) &&
        new[]{"MAA.runtimeconfig.json","externals/Newtonsoft.Json.dll","MaaUtils.dll"}.All(f=>File.Exists(Path.Combine(root,f)));

    void Plan(Operation op)
    {
        action=op;
        var after=new Dictionary<string,Plugin>(installed);
        void Replace(Plugin p)
        {
            if(!Baseline(p)) throw new IOException("MAA 基础资源与「"+p.Entry.Name+"」不匹配，请检查原版文件。");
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
        target=after.Count==0 ? null : Resolve(after.Values,op==Operation.UpdateRuntime);
    }

    public static Status Inspect(Plugin p,string root,Host host)
    {
        var plan=new ManagedPlan(p,root,host);
        return plan.Describe();
    }

    Status Describe()
    {
        var has=installed.TryGetValue(selected.Id,out var active);
        var receipt=receipts.GetValueOrDefault(selected.Id);
        RuntimeBuild? newest=current==null ? null : Resolve(installed.Values,true);
        Status Show(Mode mode,string message)
        {
            var provider=target??current;
            var runtime=new RuntimeView(current?.Version,newest!=current ? newest?.Version : null,
                provider?.Version,installed.Count,string.Join("、",installed.Values.Select(p=>p.Entry.Name)),
                string.Join("|",fingerprint),provider?.Bytes??0);
            return new(root,host.Version,mode,message,InUse(root),host,receipt){Runtime=runtime};
        }
        if(broken) return Show(Mode.EnvironmentRepair,"运行环境文件缺失或已还原。可单独修复，插件不变。");
        try
        {
            if(!has)
            {
                Plan(Operation.Install);
                return Show(Mode.Clean,current==null ? "首次安装将备份原版文件并自动配置运行环境。" :
                    target==current ? "可直接安装，无需替换共享环境。" : "安装时将一并升级运行环境，保留其他插件。");
            }
            if(active!.Info.Version!=selected.Info.Version) throw new IOException("插件版本发生变化，请刷新。");
            if(!selected.HasAssets(Location(selected.Id)))
            {
                Plan(Operation.Repair);
                return Show(Mode.Incomplete,"插件文件缺失或已改变，可单独修复。");
            }
            if(selected.Upgrade(host) is {} next)
            {
                Plan(Operation.Update);
                return Show(Mode.Upgrade,$"可更新至 v{next.Info.Version}。"+(target==current?"运行环境无需变更。":"将自动升级运行环境。"));
            }
            return Show(Mode.Installed,"插件与共享环境已通过校验。"+(installed.Count==1?"卸载后恢复原版 MAA。":"卸载后其他插件可继续使用。"));
        }
        catch(IOException ex)
        {
            return Show(has ? Mode.Installed : Mode.Conflict,ex.Message);
        }
    }

    public static ManagedPlan Create(Plugin p, Status status, Operation action)
    {
        if(!status.Allows(action)) throw new IOException("当前状态不允许此操作。");
        var plan=new ManagedPlan(p,status.Root,status.Host!);
        if(string.Join("|",plan.fingerprint)!=status.Runtime?.Fingerprint)
            throw new IOException("共享环境或插件列表已改变，请刷新。");
        plan.Plan(action);
        return plan;
    }

    bool ChangesRuntime=>target!=current || action==Operation.RepairRuntime;

    public async Task Fetch(Action<int>? progress=null,CancellationToken stop=default)
    {
        if(ChangesRuntime && target!=null) await selected.Store.FetchRuntime(target,progress,stop);
        foreach(var p in write.Values)
            await selected.Store.Fetch(p.Release,progress,stop);
    }
}
