using Maybe;
using System.IO.Compression;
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
        string[] ordered=["0.9.9","1.0.0-alpha","1.0.0-beta","1.0.0-beta.1","1.0.0-beta.2","1.0.0-beta.10",
            "1.0.0-beta.11.1","1.0.0-rc.1","1.0.0","1.0.1-beta.1"];
        Check(ordered.Reverse().OrderBy(PluginVersion.Parse).SequenceEqual(ordered),"beta, numeric precedence and promotion to stable");
        Check(PluginVersion.IsPrerelease("1.0.0-beta.1") && !PluginVersion.IsPrerelease("1.0.0"),"beta badge");
        foreach(string bad in new[]{"01.0.0","1.0.0-beta.01","1.0.0-beta..1","1.0.0-beta.1/..","1.0.0-","1.0.0-beta.1+"})
        {
            try { PluginVersion.Parse(bad);throw new Exception("Accepted malformed version "+bad); }
            catch(InvalidDataException) {}
        }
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
            Check(z.Entries.All(e=>e.Name!=Gui && e.Name!=Core) && rel.Bytes<(entry.Id=="protocolrank"?245_000_000:1_000_000),
                "standalone package "+entry.Id);
        }
        var version=Read(a).Version;
        async Task LocalImports()
        {
            const string custom="sample";
            var originalCatalog=Hash(Path.Combine(cache,"catalog.json"));
            var source=store.Archive(Pick(c).Release);
            string Zip(string file)=>Path.Combine(store.ImportFolder,file+".zip");
            void Pack(string file,string id,string ver,bool extra=false)
            {
                using var input=ZipFile.OpenRead(source);
                using var output=ZipFile.Open(Zip(file),ZipArchiveMode.Create);
                foreach(var entry in input.Entries)
                {
                    using var content=entry.Open();
                    using var target=output.CreateEntry(entry.FullName).Open();
                    if(entry.FullName!="manifest.json") { content.CopyTo(target);continue; }
                    var info=JsonNode.Parse(content)!;
                    info["Id"]=id;
                    info["Name"]="自制插件";
                    info["Version"]=ver;
                    JsonSerializer.Serialize(target,info);
                }
                if(extra) output.CreateEntry("assets/../MAA.dll");
            }
            Pack("local",custom,"1.0.0");
            Pack("collision",a,"9.9.9");
            Pack("unexpected","unsafe","1.0.0",true);
            File.WriteAllText(Zip("broken"),"not a zip");
            File.Copy(source,Zip("copy"));
            await store.Sync();
            Check(Pick(custom).Entry.Name=="自制插件" && Pick(custom).Release.LocalFile==Zip("local") &&
                Read(custom).State==Mode.Clean && store.ImportErrors.Length==3 && Read(a).State==Mode.Clean &&
                Pick(c).Release.LocalFile==Zip("copy") && store.Current!.Plugins.Length==5,
                "ZIP discovery, bad file isolation, reserved IDs, offline copy and no automatic install");
            await Apply(custom,Operation.Install);
            Check(Read(c).State==Mode.Conflict && Read(a).Allows(Operation.Install),"local plugin respects shared hooks");
            Pack("next",custom,"1.0.1");
            await store.Sync();
            Check(Read(custom).State==Mode.Upgrade,"local versions merged for update");
            await Apply(custom,Operation.Update);
            await Apply(custom,Operation.Uninstall);
            Restored();
            var saved=Pick(custom);
            File.AppendAllText(Zip("next"),"changed");
            try { await store.Fetch(saved.Release);throw new Exception("changed ZIP accepted"); }
            catch(InvalidDataException) { Check(true,"refuse ZIP replaced after discovery"); }
            foreach(var file in new[]{"local","next","collision","unexpected","broken","copy"}) File.Delete(Zip(file));
            await store.Sync();
            Check(store.Current!.Plugins.Length==4 && store.ImportErrors.Length==0 &&
                Hash(Path.Combine(cache,"catalog.json"))==originalCatalog,"rescan removes local entries and keeps catalog intact");
            var offline=new Store(Path.Combine(temp,"cached-imports"),new HttpClient(new FakeFiles(fixtures)));
            Directory.CreateDirectory(offline.ImportFolder);
            File.Copy(source,Path.Combine(offline.ImportFolder,"offline.zip"));
            var synced=await offline.Sync();
            var localCopy=synced.Catalog.Plugins.Single(x=>x.Id==c).Latest;
            Check(localCopy.LocalFile!=null && offline.Archive(localCopy)==localCopy.LocalFile,
                "online catalog accepts matching local copy without downloading");
            await offline.Fetch(localCopy);
        }
        await LocalImports();
        // A published catalog retains the earlier release for in-place upgrades.
        foreach (var id in new[]{a,b})
        {
            var entry=Pick(id).Entry;
            var prior=entry.Releases.Where(r=>r!=entry.Latest && r.Manifest.Builds!.Contains(version))
                .MaxBy(r=>PluginVersion.Parse(r.Manifest.Version));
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
        var provider=store.Current!.Runtimes!.Where(r=>r.Host.Version==version).MaxBy(r=>Version.Parse(r.Version))!;
        const string rank="protocolrank";
        async Task IsolatedConflicts()
        {
            Open("catalog");
            await Apply(rank,Operation.Install);
            var runtimeBefore=Binaries();
            var module=In(Folder+"/"+rank+"/"+Extension.Module(version));
            var record=Read(rank).Receipt!;
            void Put(Receipt value)=>File.WriteAllBytes(Mark(rank),JsonSerializer.SerializeToUtf8Bytes(value));
            File.AppendAllText(module,"older test build");
            var old=record with {ModuleHash=Hash(module)};
            Put(old);
            var local=Read(rank);
            Check(local.State==Mode.Conflict && local.Message.Contains(old.ModuleHash![..10]) &&
                local.Message.Contains(record.ModuleHash![..10]) && local.CanSwitchBuild && local.Allows(Operation.Repair) &&
                !local.Allows(Operation.Uninstall),"same-version prerelease has explicit local switch and both digests");
            var online=new Store(cache);
            var index=online.Cached()!;
            var publicState=Plugin.Select(index.Plugins.Single(entry=>entry.Id==rank),online,root).Read(root);
            Check(publicState.State==Mode.Conflict && !publicState.Allows(Operation.Repair),
                "published builds cannot switch to an unverified same-version replacement");
            var before=Instance(rank);
            await Apply(b,Operation.Install);
            Open("module");
            await Apply(b,Operation.Update);
            await Apply(a,Operation.Install);
            Check(Read(rank).State==Mode.Conflict && Read(a).State==Mode.Installed &&
                Read(b).State==Mode.Installed && Read(c).State==Mode.Clean && before==Instance(rank) &&
                Binaries()==runtimeBefore,"only rank marked, peer install and update keep conflict and runtime untouched");
            await Apply(a,Operation.Uninstall);
            await Apply(b,Operation.Uninstall);
            Check(Binaries()==runtimeBefore && before==Instance(rank) && Read(c).Runtime?.Users==1,
                "last healthy peer removed without retiring shared runtime");
            Open("incompatible");
            Check(!Read(c).Allows(Operation.UpdateRuntime),"unverified peer cannot lose runtime features");
            Open("provider");
            Check(Read(c).Allows(Operation.UpdateRuntime),"compatible runtime upgrade available with isolated peer");
            Open("catalog");
            var stale=Read(c);
            Put(record with {ModuleHash=new string('A',64)});
            Check(Read(rank).State==Mode.Conflict && !Read(rank).Allows(Operation.Repair) &&
                Read(rank).Message.Contains("Plugin.dll"),"inconsistent module and receipt cannot be switched");
            try { Pick(c).Apply(stale,Operation.Install); throw new Exception("stale conflict accepted"); }
            catch(IOException) { Check(!File.Exists(Mark(c)),"changed conflict invalidates pending install"); }
            Put(old with {Version="9.9.9"});
            Check(Read(rank).Message.Contains("9.9.9") && Read(b).Allows(Operation.Install),"unlisted version isolated");
            Put(old with {HostVersion="6.20.0"});
            Check(Read(rank).Message.Contains("6.20.0") && Read(b).Allows(Operation.Install),"host mismatch isolated");
            File.Delete(Mark(rank));
            Check(Read(rank).Message.Contains("install.json") && Read(c).Allows(Operation.Install),"missing receipt isolated");
            File.WriteAllText(Mark(rank),"{bad");
            Check(Read(rank).State==Mode.Conflict && Read(rank).Message.Contains("格式错误"),"corrupt receipt shown");
            await Apply(c,Operation.Install);
            Check(File.ReadAllText(Mark(rank))=="{bad" && Read(c).State==Mode.Installed,"corrupt peer left intact");
            await Apply(c,Operation.Uninstall);
            Put(old);
            var reverted=Instance(rank);
            await Apply(rank,Operation.Repair,90);
            Check(Instance(rank)==reverted && Read(rank).CanSwitchBuild,"failed switch restores old build");
            await Apply(rank,Operation.Repair);
            var kept=Directory.EnumerateDirectories(In(Folder),"preserved-*-"+rank).Single();
            Check(Read(rank).State==Mode.Installed && Hash(module)==record.ModuleHash &&
                Hash(Path.Combine(kept,Extension.Module(version)))==old.ModuleHash && Binaries()==runtimeBefore,
                "explicit switch verifies new build, keeps previous folder and runtime");
            await Apply(rank,Operation.Uninstall);
            Restored();

            await Apply(a,Operation.Install);
            var badge=Read(a).Receipt!;
            await Apply(c,Operation.Install);
            var deep=Read(c).Receipt!;
            File.WriteAllBytes(Mark(c),JsonSerializer.SerializeToUtf8Bytes(deep with {Extension=badge.Extension}));
            Check(Read(a).State==Mode.Conflict && Read(c).State==Mode.Conflict &&
                Read(b).Allows(Operation.Install),"two colliding slots do not block a third plugin");
            await Apply(b,Operation.Install);
            File.WriteAllBytes(Mark(c),JsonSerializer.SerializeToUtf8Bytes(deep));
            var extra=In(Folder+"/training/modules/extra.dll");
            File.WriteAllText(extra,"untracked");
            Check(Read(b).State==Mode.Incomplete && Read(b).Message.Contains("extra.dll") &&
                Read(a).State==Mode.Installed,"repair identifies precise extra asset");
            File.Delete(extra);
            var interrupted=Directory.CreateDirectory(In(Folder+"/transaction-test")).FullName;
            File.WriteAllText(Path.Combine(interrupted,"pending.json"),"{}");
            Check(Read(b).State==Mode.EnvironmentConflict && !Read(c).Allows(Operation.Uninstall),
                "interrupted transaction still blocks mutations");
            Directory.Delete(interrupted,true);
            var sharedRecord=File.ReadAllBytes(Mark(".runtime"));
            File.WriteAllText(Mark(".runtime"),"{bad");
            Check(Read(b).State==Mode.EnvironmentConflict && !Read(a).Allows(Operation.Uninstall),
                "malformed shared marker protects all writes");
            File.WriteAllBytes(Mark(".runtime"),sharedRecord);
            foreach(var id in new[]{a,b,c}) await Apply(id,Operation.Uninstall);
            Restored();
        }
        await IsolatedConflicts();
        var named=Pick(rank).Info.Extension!;
        Check(named.Conflict(Pick(a).Info.Extension!)==null && named.Conflict(named with {Assembly="Maybe.Duplicate"})==Extension.Modes &&
            !(named with {Mode="badge"}).Valid() && !(named with {Hooks=Extension.Panel}).Valid(),"named simulation contract");
        foreach(bool rankFirst in new[]{true,false})
        {
            string first=rankFirst?rank:a, other=rankFirst?a:rank;
            bool upgrade=!rankFirst && File.Exists(Path.Combine(fixtures,"before-rank.json"));
            if(upgrade) Open("before-rank");
            await Apply(first,Operation.Install);
            var existing=Instance(first);
            var sharedBefore=Binaries();
            if(upgrade)
            {
                Open("catalog");
                Check(Read(rank).Runtime?.Current=="1.0.0" && Read(rank).Runtime?.Required=="1.0.1",
                    "rank offers required runtime for existing badge installation");
            }
            await Apply(other,Operation.Install);
            Check(existing==Instance(first) && (sharedBefore!=Binaries())==upgrade,
                "adding second simulation preserves first and replaces runtime only if needed");
            sharedBefore=Binaries();
            var remaining=Instance(other);
            Check(Read(rank).State==Mode.Installed && Read(a).State==Mode.Installed &&
                File.Exists(In(Folder+"/protocolrank/Active/resource/tasks/Rank.json")), "two independent simulation modes installed");
            bool native=Pick(rank).Info.Resources.ContainsKey("Native/RankReader.dll");
            string payload=In(Folder+"/protocolrank/"+(native?"Decision":"Pilot"));
            if(native)
            {
                Check(File.Exists(Path.Combine(payload,"alphaark_cpu.exe")) &&
                    File.Exists(In(Folder+"/protocolrank/Native/RankReader.dll")) &&
                    !Directory.Exists(In(Folder+"/protocolrank/Pilot")),"rank native reader and decision bundle");
            }
            else
            {
                string pilot=payload;
                Check(new[]{"Engine.py","Grid.py","Shop.py","Waves.py","Layers.py","Recovery.py","Markers.npz","runtime/python/python.exe",
                        "stronghold_maa/run_live.py","stronghold_rl_ai/data/strategy_portraits_v2.npz",
                        "stronghold_maa/models/alphaark/alphaark_cpu.exe","stronghold_maa/models/alphaark/AlphaArk-source.zip",
                        "LICENSE","NOTICE.md"}.All(f=>File.Exists(Path.Combine(pilot,f))),"rank offline CPU and OCR bundle");
                string engine=Path.Combine(pilot,"stronghold_maa");
                Check(!Directory.EnumerateFiles(Path.Combine(engine,"agent"),"packet_*.py").Any() &&
                    !File.Exists(Path.Combine(engine,"agent","stronghold_proto.py")) &&
                    !Directory.Exists(Path.Combine(engine,"packet_sidecar")) &&
                    !Directory.Exists(Path.Combine(engine,"scripts")),"rank uses visual input only");
            }
            if(rankFirst)
            {
                await Apply(b,Operation.Install);
                await Apply(c,Operation.Install);
                var rankBefore=Instance(rank);
                var deepBefore=Instance(c);
                var stable=Pick(rank).Info with {Version="1.0.0"};
                var set=Pick(rank).Entry;
                var promoted=set with {Releases=[..set.Releases,new Release(stable,1,new string('A',64))]};
                var current=new Plugin(promoted,Pick(rank).Release,store);
                Check(new[]{a,b,c,rank}.All(k=>Read(k).State==Mode.Installed) &&
                    PluginVersion.IsPrerelease(Read(rank).Receipt!.Version) &&
                    current.Upgrade(stable.Hosts.Single(h=>h.Version==version))?.Info.Version=="1.0.0",
                    "four plugins installed, same-number stable supersedes beta");
                Open("module");
                await Apply(b,Operation.Update);
                Check(Instance(rank)==rankBefore && Instance(a)==remaining && Instance(c)==deepBefore && Binaries()==sharedBefore,
                    "training update preserves rank, badge, recognition and shared binaries");
                var peers=new[]{a,b,c}.ToDictionary(k=>k,k=>Instance(k));
                await Apply(rank,Operation.Uninstall);
                Check(!Directory.Exists(payload) && peers.All(p=>p.Value==Instance(p.Key) && Read(p.Key).State==Mode.Installed)
                    && Binaries()==sharedBefore,"beta removal preserves all three peers");
                foreach(string id in peers.Keys) await Apply(id,Operation.Uninstall);
                Restored();
                Open("catalog");
                continue;
            }
            await Apply(first,Operation.Uninstall);
            Check(Directory.Exists(payload)==(other==rank),"only rank owns pilot");
            Check(Instance(other)==remaining && sharedBefore==Binaries() && Read(other).State==Mode.Installed,
                "uninstall preserves "+other);
            await Apply(other,Operation.Uninstall);
            Restored();
        }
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
        Check(Read(b).Runtime?.Current==provider.Version && Read(b).Receipt?.Version==installedTraining,"combined update rollback");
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
        Check(http.Requests.SequenceEqual(new[]{"catalog-v2.json","runtimes/"+provider.Version+"/"+version+".zip",$"packages-v1/stronghold/{entryA.Latest.Manifest.Version}.zip"}),
              "offline HTTP fixture fetches one host only and reuses cache");
        var beta=index.Plugins.Single(p=>p.Id=="protocolrank").Latest;
        var expectedTag="protocolrank-v"+beta.Manifest.Version;
        var path=Path.Combine(fixtures,"packages-v1","protocolrank",beta.Manifest.Version+".zip");
        var fake=new RankDownload(path,expectedTag);
        var delivery=new Store(Path.Combine(temp,"download"),new HttpClient(fake));
        foreach(var problem in new[]{"host","size","digest","short","cancel"})
        {
            fake.Problem=problem;
            using var abort=new CancellationTokenSource();
            bool refused=false;
            try {await delivery.Fetch(beta,percent=>{if(problem=="cancel") abort.Cancel();},abort.Token);}
            catch(InvalidDataException) {refused=problem!="cancel";}
            catch(OperationCanceledException) {refused=problem=="cancel";}
            Check(refused && !Directory.EnumerateFiles(delivery.Root).Any(),"reject rank download "+problem);
        }
        fake.Problem="";
        await delivery.Fetch(beta);
        int count=fake.Requests;
        await delivery.Fetch(beta);
        Check(fake.Requests==count && Hash(delivery.Archive(beta))==beta.Sha256,"verified rank asset with cache");
    }

    sealed class RankDownload(string path,string tag):HttpMessageHandler
    {
        public string Problem="";
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Requests++;
            if(request.RequestUri!.AbsoluteUri==$"https://github.com/LoidInfinity/Maa-Maybe-Useless/releases/download/{tag}/{tag}.zip")
            {
                var response=new HttpResponseMessage(System.Net.HttpStatusCode.Redirect);
                response.Headers.Location=new Uri(Problem=="host"?"https://invalid.example/file":"https://release-assets.githubusercontent.com/content");
                return Task.FromResult(response);
            }
            if(request.RequestUri.AbsoluteUri!="https://release-assets.githubusercontent.com/content")throw new Exception("unexpected URL");
            HttpContent content;
            if(Problem=="digest")
            {
                byte[] raw=File.ReadAllBytes(path);
                raw[0]^=1;
                content=new ByteArrayContent(raw);
            }
            else if(Problem is "size" or "short")
            {
                content=new ByteArrayContent(new byte[5]);
                if(Problem=="short")content.Headers.ContentLength=new FileInfo(path).Length;
            }
            else content=new StreamContent(File.OpenRead(path));
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=content});
        }
    }

    sealed class FakeFiles(string dir):HttpMessageHandler
    {
        internal List<string> Requests=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            var key=req.RequestUri!.AbsolutePath.Split("/plugins/").Last();
            Requests.Add(key);
            var path=Path.Combine(dir,key=="catalog-v2.json"?"catalog.json":key);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new ByteArrayContent(File.ReadAllBytes(path))});
        }
    }
}
