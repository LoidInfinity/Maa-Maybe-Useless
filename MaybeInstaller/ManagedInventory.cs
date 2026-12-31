using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using static Maybe.Inspection;
using static Maybe.Package;

namespace Maybe;

internal sealed partial class ManagedPlan
{
    // A directory still owns its files and uses the shared host even if its
    // registration cannot be verified. Only Verified entries are disposable.
    sealed record Member(string Name,string Stamp,Extension? Slot,Plugin? Verified=null,
                         Receipt? Receipt=null,string? Issue=null,bool Switchable=false);
    readonly Dictionary<string,Member> members=new(StringComparer.OrdinalIgnoreCase);
    IEnumerable<Plugin> Verified=>members.Values.Select(m=>m.Verified).OfType<Plugin>();

    void ScanMembers()
    {
        if(!Directory.Exists(folder)) return;
        foreach(var dir in Directory.EnumerateDirectories(folder).Order(StringComparer.Ordinal))
        {
            var id=Path.GetFileName(dir);
            if(id==RuntimeStamp.Folder || id.StartsWith("preserved-",StringComparison.Ordinal)) continue;
            if(id.StartsWith("transaction-",StringComparison.Ordinal))
            {
                RejectLink(dir);
                if(Directory.Exists(Path.Combine(dir,"old")) || File.Exists(Path.Combine(dir,"pending.json")))
                    throw new IOException("发现中断的安装事务，请保留备份并检查 "+dir);
                continue;
            }
            if(ReadMember(dir) is not {} member) continue;
            members.Add(id,member);
            fingerprint.Add(id+"@"+member.Stamp+"@"+member.Issue);
        }
        if(current==null && previous==null && Verified.Any()) throw new IOException("缺少共享运行环境记录，请检查 .runtime 和原版备份。");
        if((current!=null || previous!=null) && members.Count==0) throw new IOException("运行环境缺少插件记录，请检查备份。");
    }

    Member? ReadMember(string dir)
    {
        var host=InstalledHost;
        var current=this.current??previous;
        var id=Path.GetFileName(dir);
        var item=catalog.Plugins.SingleOrDefault(p=>p.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
        var name=item?.Name??id;
        var file=Path.Combine(dir,Marker);
        var stamp="unreadable";
        var slot=item?.Latest.Manifest.Extension;
        Member Problem(string message)=>new(name,stamp,slot,Issue:message);
        try
        {
            RejectLink(dir);
            RejectLink(file);
            if(!File.Exists(file)) return item==null ? null : Problem("插件目录缺少 install.json，已保留原文件。");
            if(new FileInfo(file).Length>4096) return Problem("install.json 超过 4096 字节，无法核验安装记录。");
            var data=File.ReadAllBytes(file);
            stamp=Convert.ToHexString(SHA256.HashData(data));
            var receipt=JsonSerializer.Deserialize<Receipt>(data);
            if(receipt==null) return Problem("install.json 中的安装记录为空。");
            if(receipt.Plugin!=id || (item!=null && item.Id!=id))
                return Problem($"install.json 中的插件 ID 与文件夹 {id} 不匹配。");
            if(receipt.HostVersion!=host.Version)
                return Problem($"插件安装于 MAA v{receipt.HostVersion}，当前为 v{host.Version}。");
            if(receipt.Extension?.Valid()==true) slot=receipt.Extension;
            if(item==null) return Problem($"当前目录未收录插件 {id}。");
            var release=item.Releases.SingleOrDefault(r=>r.Manifest.Version==receipt.Version);
            if(release==null) return Problem($"当前目录缺少已安装的 v{receipt.Version}，请加载含该版本的目录。");
            var p=new Plugin(item,release,selected.Store);
            var build=p.Info.Hosts.SingleOrDefault(x=>x.Exe==host.Exe);
            if(build==null || build.StockGui!=host.StockGui || build.StockCore!=host.StockCore)
                return Problem($"插件 v{receipt.Version} 不适用于当前 MAA v{host.Version} 构建。");
            p.CheckPlugin(dir);
            var expected=p.Registration(build,receipt.InstalledAt);
            if(receipt.Extension!=expected.Extension) return Problem("install.json 中的扩展入口或程序集与插件清单不一致。");
            if(receipt.Runtime!=expected.Runtime) return Problem("install.json 中的运行环境要求与插件清单不一致。");
            if(current!=null && !current.Stamp.Supports(slot!,receipt.Runtime))
                return Problem($"共享环境 v{current.Version} 不满足插件要求，需 v{receipt.Runtime!.Minimum} 及 {receipt.Runtime.Features}。");
            if(receipt.ModuleHash!=expected.ModuleHash)
            {
                var module=Extension.Module(host.Version);
                var actual=Hash(Path.Combine(dir,module));
                if(actual.Length==0 || actual!=receipt.ModuleHash)
                    return Problem($"{module} 缺失或与 install.json 的 SHA-256 不一致，已禁止覆盖。");
                var reason=$"v{receipt.Version} 存在不同构建。Plugin.dll 的 SHA-256 前缀为 {actual[..10]}，目录要求 {expected.ModuleHash![..10]}。";
                // Only local prereleases may opt in to switching builds. The old
                // module must match its receipt and the entire old folder is kept.
                var allow=selected.Store.FromDisk && PluginVersion.IsPrerelease(receipt.Version) && current!=null;
                return new(name,stamp,slot,Receipt:receipt,Issue:reason,Switchable:allow);
            }
            return new(name,stamp,slot,p,receipt);
        }
        catch(JsonException) { return Problem("install.json 格式错误，无法读取插件安装记录。"); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            return Problem("无法核验插件文件。"+e.Message);
        }
    }

    void CheckSlot(Plugin candidate)
    {
        foreach(var (id,peer) in members)
            if(!id.Equals(candidate.Id,StringComparison.OrdinalIgnoreCase) && peer.Slot!=null &&
                candidate.Info.Extension!.Conflict(peer.Slot) is {} hook)
                throw new IOException($"与「{peer.Name}」重复使用独占入口 {hook}。");
    }
}
