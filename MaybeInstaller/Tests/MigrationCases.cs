using System.Text.Json;
using Maybe;
using static Maybe.Package;

// The input may be a real installation immediately after a stock OTA.
// All mutations, including simulated corruption, happen on a temporary copy.
static class MigrationCases
{
    static void Check(bool ok,string name)
    {
        if(!ok) throw new InvalidOperationException(name);
        Console.WriteLine("OK "+name);
    }

    public static async Task Run(string updated,string directory)
    {
        var copy=Directory.CreateTempSubdirectory("MMU-OTA-");
        try {await CheckCopy(updated,directory,copy.FullName);}
        finally {copy.Delete(true);}
    }

    static async Task CheckCopy(string updated,string directory,string root)
    {
        var store=new Store(directory){FromDisk=true};
        var catalog=(await store.Sync()).Catalog;
        var ids=new[]{"stronghold","training","deeprecognition","protocolrank"};
        string Local(string f)=>Path.Combine(root,f);
        void Copy(string f)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Local(f))!);
            File.Copy(Path.Combine(updated,f),Local(f));
        }
        var files=new[]{"MAA.exe",Gui,Core,"MAA.runtimeconfig.json","MaaUtils.dll","externals/Newtonsoft.Json.dll"};
        foreach(var f in files.Concat(catalog.Plugins.SelectMany(p=>p.Latest.Manifest.Baseline.Keys)).Distinct()) Copy(f);
        foreach(var id in ids.Append(RuntimeStamp.Folder))
            foreach(var path in Directory.EnumerateFiles(Path.Combine(updated,Folder,id),"*",
                new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint}))
                Copy(Path.GetRelativePath(updated,path));
        foreach(var path in new[]{"Training/plans/a.json","DeepRecognition/config.json","config/gui.new.json"})
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Local(path))!);
            File.WriteAllText(Local(path),"unchanged");
        }
        var stock=new[]{Gui,Core}.ToDictionary(name=>name,name=>Hash(Local(name)));
        var runtime=Path.Combine(Folder,RuntimeStamp.Folder);
        var build=catalog.Runtimes.First(x=>x.Host.Exe==Hash(Local("MAA.exe")));
        var version=build.Host.Version;
        var records=ids.ToDictionary(id=>id,id=>JsonSerializer.Deserialize<Receipt>(
            File.ReadAllBytes(Local(Path.Combine(Folder,id,Marker))))!);
        Plugin Pick(string id)=>Plugin.Select(catalog.Plugins.Single(p=>p.Id==id),store,root);
        Status State(string id)=>Pick(id).Read(root);
        var first=Pick(ids[0]);
        string Snapshot()=>string.Join("|",Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(path=>Path.GetRelativePath(root,path)+"="+Hash(path)));
        var start=Snapshot();
        Check(ids.All(id=>State(id).Allows(Operation.Migrate)),"four genuine pre-upgrade registrations recognized");
        Check(!(State(ids[0]) with {Running=true}).Allows(Operation.Migrate),"running host blocks migration");
        var bad=Local(Path.Combine(runtime,"backup",Gui));
        var clean=File.ReadAllBytes(bad);
        File.WriteAllText(bad,"invalid");
        Check(first.Read(root).State==Mode.EnvironmentConflict,"damaged old backup stops migration");
        File.WriteAllBytes(bad,clean);
        File.AppendAllText(Local(Core),"foreign");
        Check(first.Read(root).State==Mode.EnvironmentConflict,"partial update or unknown native binary refused");
        File.Copy(Path.Combine(updated,Core),Local(Core),true);
        var interrupted=Local(Path.Combine(Folder,"transaction-test","pending.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(interrupted)!);
        File.WriteAllText(interrupted,"{}");
        Check(first.Read(root).State==Mode.EnvironmentConflict,"interrupted transaction blocks automatic migration");
        File.Delete(interrupted);
        Directory.Delete(Path.GetDirectoryName(interrupted)!);
        var state=first.Read(root);
        await ManagedPlan.Create(first,state,Operation.Migrate).Fetch();
        var oldModule=Local(Path.Combine(Folder,ids[0],Extension.Module(records[ids[0]].HostVersion)));
        var bytes=File.ReadAllBytes(oldModule);
        File.AppendAllText(oldModule,"edited");
        try {first.Apply(state,Operation.Migrate);throw new Exception("stale plan accepted");}
        catch(IOException) {Check(stock.All(pair=>Hash(Local(pair.Key))==pair.Value),"changed plugin invalidates planned transaction");}
        File.WriteAllBytes(oldModule,bytes);
        foreach(var failure in new[]{55,70,90})
        {
            try
            {
                first.Apply(state,Operation.Migrate,(n,_)=>{if(n==failure)throw new IOException("fail-"+failure);});
                throw new Exception("missing rollback");
            }
            catch(IOException ex) when(ex.InnerException?.Message=="fail-"+failure)
            {
                Check(start==Snapshot(),"exact rollback after "+failure+"%");
            }
        }
        Console.WriteLine(first.Apply(state,Operation.Migrate));
        Check(ids.All(id=>State(id) is {State:Mode.Installed,Receipt:{} r} && r.HostVersion==version &&
            r.Version==records[id].Version && r.InstalledAt==records[id].InstalledAt &&
            Hash(Local(Path.Combine(Folder,id,Extension.Module(version))))==r.ModuleHash),"all versions, timestamps and active modules");
        Check(ids.All(id=>!State(id).Allows(Operation.Migrate)),"no second migration");
        Check(stock.All(k=>Hash(Local(Path.Combine(runtime,"backup",k.Key)))==k.Value),"new backup is stock "+version);
        var saved=Directory.GetDirectories(Local(Folder),"preserved-*").Single();
        Check(ids.Append(RuntimeStamp.Folder).All(id=>Hash(Path.Combine(saved,"old",id,Marker))==
            Hash(Path.Combine(updated,Folder,id,Marker))),"previous runtime and plugin records retained");
        async Task Apply(string id,Operation action)
        {
            var plugin=Pick(id);
            var s=plugin.Read(root);
            await ManagedPlan.Create(plugin,s,action).Fetch();
            plugin.Apply(s,action);
        }
        foreach(var id in ids) await Apply(id,Operation.Uninstall);
        Check(stock.All(pair=>Hash(Local(pair.Key))==pair.Value),"final uninstall restores new stock DLLs");
        foreach(var id in ids) await Apply(id,Operation.Install);
        Check(ids.All(id=>State(id).State==Mode.Installed),"fresh installation of all four plugins");
        File.Delete(Local(Path.Combine(Folder,"training",Extension.Module(version))));
        Check(State("training").State==Mode.Incomplete,"missing host-specific DLL detected");
        await Apply("training",Operation.Repair);
        Check(ids.All(id=>State(id).State==Mode.Installed),"repair re-adds host-specific DLL");
        Check(new[]{"Training/plans/a.json","DeepRecognition/config.json","config/gui.new.json"}
            .All(f=>File.ReadAllText(Local(f))=="unchanged"),"user configuration preserved");
    }
}
