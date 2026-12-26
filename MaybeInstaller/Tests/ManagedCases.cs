using Maybe;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Maybe.Package;

internal static class ManagedCases
{
    static void Check(bool condition,string message)
    {
        if(!condition) throw new Exception("FAIL "+message);
        Console.WriteLine("OK "+message);
    }

    internal static async Task Run(string temp,string[] args)
    {
        var host=Path.GetFullPath(args[0]);
        var fixtures=Path.GetFullPath(args[2]);
        var root=Directory.CreateDirectory(Path.Combine(temp,"MAA 副本")).FullName;
        var files=new[]{Gui,Core,"MAA.exe","MAA.runtimeconfig.json","MaaUtils.dll","externals/Newtonsoft.Json.dll",
            "resource/tasks/StrongholdProtocol/StrongholdProtocol.json","resource/stronghold_protocol/regulation/purchase.json"};
        string In(string file)=>Path.Combine(root,file);
        foreach(var name in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(In(name))!);
            File.Copy(Path.Combine(host,name),In(name));
        }
        var original=files.ToDictionary(f=>f,f=>Hash(In(f)));
        var cache=Directory.CreateDirectory(Path.Combine(temp,"local-plugins")).FullName;
        foreach(var file in Directory.EnumerateFiles(fixtures,"*.zip",SearchOption.AllDirectories))
        {
            var target=Path.Combine(cache,Path.GetRelativePath(fixtures,file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file,target);
        }
        string shared=In(Folder+"/.runtime");
        string Mark(string id)=>In(Folder+"/"+id+"/"+Marker);
        string Snapshot(string file)=>Hash(file)+"_"+File.GetLastWriteTimeUtc(file).Ticks;
        string Binaries()=>Snapshot(In(Core))+Snapshot(In(Gui))+Snapshot(Mark(".runtime"));
        string Instance(string id)=>string.Join(",",Directory.EnumerateFiles(In(Folder+"/"+id),"*",SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(Snapshot));
        var store=new Store(cache){FromDisk=true};
        void Open(string version)
        {
            File.Copy(Path.Combine(fixtures,version+".json"),Path.Combine(cache,"catalog.json"),true);
            if(store.Cached()==null) throw new Exception("Invalid fixture "+version);
        }
        Plugin Pick(string id)=>Plugin.Select(store.Current!.Plugins.Single(p=>p.Id==id),store,root);
        Status Read(string id)=>Pick(id).Read(root);
        async Task Apply(string id,Operation op,int fail=0)
        {
            var p=Pick(id);
            var s=p.Read(root);
            Check(s.Allows(op),$"{id} {op} from {s.State} {s.Message}");
            var plan=ManagedPlan.Create(p,s,op);
            await plan.Fetch();
            try { p.Apply(s,op,(n,_)=>{if(n==fail) throw new IOException("injected");}); }
            catch(IOException e) when(fail!=0 && e.InnerException?.Message=="injected"){return;}
            if(fail!=0)throw new Exception("No rollback");
        }
        const string a="stronghold",b="training",c="deeprecognition";
        void Restored()=>Check(original.All(x=>Hash(In(x.Key))==x.Value) && !Directory.Exists(shared),"original host restored");
        Directory.CreateDirectory(In("Training/plans"));
        File.WriteAllText(In("Training/plans/Q.json"),"keep");
        Open("catalog");
        foreach(var entry in store.Current!.Plugins)
        {
            var rel=entry.Latest;
            using var z=System.IO.Compression.ZipFile.OpenRead(store.Archive(rel));
            Check(z.Entries.All(e=>e.Name!=Gui && e.Name!=Core) && rel.Bytes<1000000,
                "standalone package "+entry.Id);
        }
        var version=Read(a).Version;
        // A published catalog retains the earlier release for in-place upgrades.
        foreach (var id in new[]{a,b})
        {
            var entry=Pick(id).Entry;
            var prior=entry.Releases.Where(r=>r!=entry.Latest && r.Manifest.Builds!.Contains(version))
                .MaxBy(r=>Version.Parse(r.Manifest.Version));
            if(prior==null) continue;
            var previous=new Plugin(entry with {Releases=[prior]},prior,store);
            var clean=previous.Read(root);
            await ManagedPlan.Create(previous,clean,Operation.Install).Fetch();
            previous.Apply(clean,Operation.Install);
            Check(Read(id).State==Mode.Upgrade && Read(id).Receipt?.Version==prior.Manifest.Version,
                $"detect existing {id} installation");
            var before=Binaries();
            await Apply(id,Operation.Update);
            Check(Read(id).State==Mode.Installed && Read(id).Receipt?.Version==entry.Latest.Manifest.Version &&
                before==Binaries(),$"{id} update reuses existing runtime");
            if(id==b) Check(File.Exists(In(Folder+"/training/Recovery/resource/tasks/MMUTrainingReturn.json")),
                "recovery task installed under training");
            await Apply(id,Operation.Uninstall);
            Restored();
        }
        var provider=store.Current!.Runtimes!.Single(r=>r.Host.Version==version);
        var runtime=store.RuntimePath(provider);
        await Apply(a,Operation.Install,55);
        Restored();
        await Apply(a,Operation.Install);
        var aBefore=Instance(a);
        var bin=Binaries();
        File.Move(runtime,runtime+".off");
        await Apply(b,Operation.Install);
        await Apply(c,Operation.Install);
        Check(bin==Binaries() && aBefore==Instance(a) && Read(b).Runtime?.Users==3,"join with no runtime download");
        var cBefore=Instance(c);
        var bBefore=Instance(b);
        Open("module");
        await Apply(b,Operation.Update,90);
        Check(bBefore==Instance(b) && bin==Binaries() && Read(b).State==Mode.Upgrade,"update rollback");
        await Apply(b,Operation.Update);
        Check(bBefore!=Instance(b) && bin==Binaries() && aBefore==Instance(a) && cBefore==Instance(c),
              "only training changed, both peers and runtime byte/time identical");
        bBefore=Instance(b);
        File.Move(runtime+".off",runtime);
        Open("incompatible");
        Check(!Read(b).Allows(Operation.Update) && !Read(c).Allows(Operation.UpdateRuntime),
            "new runtime missing peer feature rejected");
        Open("provider");
        Check(Read(a).Runtime?.Upgrade=="1.1.0","standalone runtime update offered");
        var stamp=Read(c);
        await Apply(a,Operation.UpdateRuntime,90);
        Check(Read(c)==stamp && aBefore==Instance(a) && bBefore==Instance(b),"runtime transaction rollback");
        await Apply(a,Operation.UpdateRuntime);
        Check(Binaries()!=bin && Read(b).Runtime?.Current=="1.1.0" &&
            aBefore==Instance(a) && bBefore==Instance(b) && cBefore==Instance(c),
            "runtime upgraded independently, all three modules and registration times unchanged");
        var x=Pick(c);
        try {x.Apply(stamp,Operation.Uninstall); throw new Exception("stale UI accepted");}
        catch(IOException){Check(File.Exists(Mark(c)),"stale UI refused");}
        File.Delete(In(Core));
        await Apply(c,Operation.RepairRuntime);
        Check(aBefore==Instance(a) && bBefore==Instance(b) && cBefore==Instance(c),"repair runtime only");
        File.WriteAllText(In(Folder+"/training/docs/version.txt"),"edited");
        await Apply(b,Operation.Repair);
        Check(File.ReadAllText(In(Folder+"/training/docs/version.txt"))=="1.0.2","repair module only");
        foreach(var name in new[]{b,a,c}) await Apply(name,Operation.Uninstall);
        Restored();
        Open("catalog");
        await Apply(b,Operation.Install);
        await Apply(a,Operation.Install);
        aBefore=Instance(a);
        var installedTraining=Read(b).Receipt!.Version;
        Open("collision");
        Check(Read(c).State==Mode.Conflict && Read(c).Message.Contains("stronghold.mode"),"exclusive hook conflict");
        Open("required");
        var newer=store.Current!.Runtimes!.Single(r=>r.Host.Version==version && r.Version=="1.1.0");
        var package=store.RuntimePath(newer);
        var data=File.ReadAllBytes(package);
        File.AppendAllText(package,"damage");
        bin=Binaries();
        try {await Apply(b,Operation.Update); throw new Exception("corrupt environment accepted");}
        catch(InvalidDataException){ Check(bin==Binaries(),"corrupted runtime rejected before write"); }
        File.WriteAllBytes(package,data);
        await Apply(b,Operation.Update,70);
        Check(Read(b).Runtime?.Current=="1.0.0" && Read(b).Receipt?.Version==installedTraining,"combined update rollback");
        await Apply(b,Operation.Update);
        Check(Read(b).Runtime?.Current=="1.1.0" && Read(b).Receipt?.Version=="1.1.0" && Instance(a)==aBefore,
              "auto-upgrade environment only when required, peer untouched");
        var stock=Path.Combine(shared,"backup",Core);
        var valid=File.ReadAllBytes(stock);
        File.WriteAllText(stock,"damaged");
        Check(!Read(b).Allows(Operation.Uninstall),"invalid centralized backup blocks removal");
        File.WriteAllBytes(stock,valid);
        await Apply(a,Operation.Uninstall);
        await Apply(b,Operation.Uninstall);
        Restored();
        Open("catalog");
        Check(File.ReadAllText(In("Training/plans/Q.json"))=="keep","user plan preserved");
        var test=JsonNode.Parse(File.ReadAllBytes(Path.Combine(fixtures,"catalog.json")))!;
        test["Plugins"]![0]!["Releases"]![0]!["Manifest"]!["Runtime"]!["Features"]="unknown.api";
        try { CatalogRules.Parse(JsonSerializer.SerializeToUtf8Bytes(test)); throw new Exception("unknown API accepted"); }
        catch(InvalidDataException){Check(true,"catalog rejects unsatisfied dependencies");}
        var http=new FakeFiles(fixtures);
        var network=new Store(Path.Combine(temp,"online"),new HttpClient(http));
        var index=(await network.Sync()).Catalog;
        var entryA=index.Plugins.Single(p=>p.Id==a);
        var plugin=Plugin.Select(entryA,network,root);
        var status=plugin.Read(root);
        var pending=ManagedPlan.Create(plugin,status,Operation.Install);
        await pending.Fetch();
        await pending.Fetch();
        Check(http.Requests.SequenceEqual(new[]{"catalog-v1.json","runtimes/1.0.0/"+version+".zip",$"packages-v1/stronghold/{entryA.Latest.Manifest.Version}.zip"}),
              "offline HTTP fixture fetches one host only and reuses cache");
    }

    sealed class FakeFiles(string dir):HttpMessageHandler
    {
        internal List<string> Requests=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            var key=req.RequestUri!.AbsolutePath.Split("/plugins/").Last();
            Requests.Add(key);
            var path=Path.Combine(dir,key=="catalog-v1.json"?"catalog.json":key);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new ByteArrayContent(File.ReadAllBytes(path))});
        }
    }
}
