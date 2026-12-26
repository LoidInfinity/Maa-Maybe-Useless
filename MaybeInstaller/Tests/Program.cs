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
