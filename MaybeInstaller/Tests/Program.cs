if(args is ["--migration",var updated,var packages])
{
    await MigrationCases.Run(Path.GetFullPath(updated),Path.GetFullPath(packages));
    return;
}
if (args is ["--inspect",var host,var directory])
{
    var local=new Maybe.Store(Path.GetFullPath(directory)){FromDisk=true};
    var items=(await local.Sync()).Catalog.Plugins;
    var results=Maybe.Package.InspectTogether(()=>items.Select(entry=>{
        var p=Maybe.Plugin.Select(entry,local,host);
        var status=p.Read(host);
        return $"{entry.Name} v{p.Info.Version} | {status.Label} | {status.Message} | switch={status.CanSwitchBuild}";
    }).ToArray());
    foreach(var line in results) Console.WriteLine(line);
    return;
}
if (args.Length != 3) throw new ArgumentException("Expected MAA directory, local store and test fixtures");
var temp = Directory.CreateTempSubdirectory("MMU-");
try
{
    var store = new Maybe.Store(Path.GetFullPath(args[1])) { FromDisk=true };
    var catalog = (await store.Sync()).Catalog;
    foreach (var p in catalog.Plugins) await store.Fetch(p.Latest);
    foreach (var r in catalog.Runtimes) await store.FetchRuntime(r,null,default);
    await ManagedCases.Run(temp.FullName,args);
}
finally
{
    temp.Delete(true);
}
