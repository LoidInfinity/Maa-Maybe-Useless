using System.IO;
using static Maybe.Package;

namespace Maybe;

internal sealed partial class ManagedPlan
{
    readonly List<string> deferred=new();

    // Only migrate the exact release already installed. An unknown package or a
    // local ZIP replacing a known version must never acquire installation rights.
    void PlanMigration()
    {
        foreach(var (id,member) in members)
        {
            if(member.Verified is not {} p)
            {
                deferred.Add(member.Name+" · "+member.Issue);
                continue;
            }
            try
            {
                if(!p.Info.Hosts.Any(h=>h.Exe==host.Exe))
                    throw new IOException($"v{p.Info.Version} 暂无适配模块。");
                if(p.AssetIssue(Location(id),InstalledHost.Version) is {} error) throw new IOException(error);
                CheckSlot(p);
                CheckBaseline(p);
                write.Add(id,p);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                deferred.Add(member.Name+" · "+e.Message);
            }
        }
        if(write.Count==0) throw new IOException("没有可安全迁移的插件。"+string.Join(" ",deferred));
        target=Resolve(write.Values);
        if(Version.Parse(target.Version)<Version.Parse(previous!.Version))
            throw new IOException("新宿主缺少同等或更高版本的共享环境。");
        fingerprint.Add("migrate:"+string.Join(",",write.Keys));
    }

    string MigrationMessage(bool done=false)
    {
        string summary=$"MAA v{InstalledHost.Version} → v{host.Version}，{(done?"已迁移":"将自动迁移")} {write.Count} 个插件，保留插件版本和设置。";
        return deferred.Count==0?summary:summary+" 暂未迁移 "+string.Join("、",deferred);
    }

    void StageMigration(Plugin p,string destination)
    {
        var source=Location(p.Id);
        p.CheckPlugin(source);
        foreach(var (relative,digest) in p.Info.Resources)
        {
            var path=Path.Combine(destination,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(source,relative),path);
            Require(path,digest);
        }
        selected.Store.AddModule(p.Release,host.Version,destination);
    }
}
