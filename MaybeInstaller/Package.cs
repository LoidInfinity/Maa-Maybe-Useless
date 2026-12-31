using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using static Maybe.Package;

namespace Maybe;

internal record Host(string Version, string Exe, string StockGui, string StockCore, string Gui, string Core);
internal record PackageInfo(string Id, string Version, Host[] Hosts,
    Dictionary<string,string> Resources, Dictionary<string,string> Baseline, Extension? Extension=null,
    RuntimeNeed? Runtime=null, string[]? Builds=null);

internal static class Package
{
    public const string Folder="maamaybeuseless";
    public const string Gui="MAA.dll", Core="MaaCore.dll", Marker="install.json";
    // Only the read-only catalog scan reuses digests. Transactions re-open
    // files on every verification, including the final check before replacement.
    [ThreadStatic] static Dictionary<string,string>? inspectionHashes;
    internal static T InspectTogether<T>(Func<T> read)
    {
        var previous=inspectionHashes;
        try { inspectionHashes=new(StringComparer.OrdinalIgnoreCase); return read(); }
        finally { inspectionHashes=previous; }
    }
    internal static string Hash(string file)
    {
        if(inspectionHashes?.TryGetValue(file,out var known)==true) return known;
        if(!File.Exists(file)) return "";
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        var result=Convert.ToHexString(SHA256.HashData(stream));
        if(inspectionHashes!=null) inspectionHashes[file]=result;
        return result;
    }
    internal static void Require(string file,string hash)
    {
        if(Hash(file)!=hash) throw new InvalidDataException($"文件校验失败，请检查 {Path.GetFileName(file)}。");
    }
}

internal sealed partial class Plugin(Entry entry, Release release, Store store)
{
    public Entry Entry {get;}=entry;
    public Release Release {get;}=release;
    public Store Store {get;}=store;
    public string Id=>Entry.Id;
    public PackageInfo Info=>Release.Manifest;
    public static Plugin Select(Entry item, Store store, string path)
    {
        var current=new Plugin(item,item.Latest,store);
        try
        {
            var dir=Inspection.Normalize(path);
            if(dir!="" && File.Exists(Path.Combine(dir,"MAA.exe")))
            {
                var place=Path.Combine(dir,Folder,item.Id);
                Inspection.RejectLink(Path.Combine(dir,Folder));
                Inspection.RejectLink(place);
                Inspection.RejectLink(Path.Combine(place,Marker));
                var receipt=current.GetReceipt(place);
                var exe=Hash(Path.Combine(dir,"MAA.exe"));
                var matched=item.Releases.Where(r=>r.Manifest.Hosts.Any(h=>h.Exe==exe)).OrderByDescending(r=>PluginVersion.Parse(r.Manifest.Version));
                var installed=item.Releases.FirstOrDefault(r=>r.Manifest.Version==receipt?.Version);
                if(installed!=null && installed.Manifest.Hosts.Any(h=>h.Exe==exe)) return new(item,installed,store);
                if(matched.FirstOrDefault() is {} compatible) return new(item,compatible,store);
            }
        }
        catch(Exception) { /* Read reports inaccessible or invalid targets. */ }
        return current;
    }
    public Plugin? Upgrade(Host old)
    {
        var next=Entry.Releases.Where(r=>PluginVersion.Parse(r.Manifest.Version).CompareTo(PluginVersion.Parse(Info.Version))>0
            && r.Manifest.Hosts.Any(h=>h.Exe==old.Exe && h.StockGui==old.StockGui && h.StockCore==old.StockCore))
            .MaxBy(r=>PluginVersion.Parse(r.Manifest.Version));
        return next==null?null:new(Entry,next,Store);
    }

    internal IReadOnlyDictionary<string,string> Assets(string version)
    {
        if(Release.Modules?.GetValueOrDefault(version) is not {} addon) return Info.Resources;
        return new Dictionary<string,string>(Info.Resources){[Extension.Module(version)]=addon.Sha256};
    }

    internal Receipt Registration(Host h,DateTimeOffset time) =>
        new(Id,Info.Version,h.Version,time,Info.Extension,
            Assets(h.Version)[Extension.Module(h.Version)],Info.Runtime);

    internal static void ValidateLayout(ZipArchive z,PackageInfo info)
    {
        var expected=info.Resources.Keys.Select(p=>"assets/"+p).Append("manifest.json").ToHashSet(StringComparer.Ordinal);
        if(z.Entries.Count!=expected.Count || !z.Entries.All(e=>expected.Remove(e.FullName)))
            throw new InvalidDataException("ZIP 内容与 manifest.json 声明的文件不一致。");
        long limit=info.Id=="protocolrank" ? 512L*1024*1024 : 268435456;
        foreach(var e in z.Entries)
            if(e.FullName!="manifest.json" && (e.Length>134217728 || (limit-=e.Length)<0))
                throw new InvalidDataException("插件包解压大小超出限制。");
    }

    internal void Extract(string plugin,string hostVersion)
    {
        if(Release.LocalFile!=null) Inspection.RejectLink(Release.LocalFile);
        using var file=new FileStream(Store.Archive(Release),FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length!=Release.Bytes || Convert.ToHexString(SHA256.HashData(file))!=Release.Sha256)
            throw new InvalidDataException("本地插件包校验失败。");
        file.Position=0;
        using var z=new ZipArchive(file,ZipArchiveMode.Read);
        ValidateLayout(z,Info);
        void Write(string name,string target,string digest)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var part=z.GetEntry(name)??throw new InvalidDataException("插件包缺少 "+name);
            using(var input=part.Open())
            using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                var buffer=new byte[65536];
                int count;
                while((count=input.Read(buffer))>0)
                {
                    if(output.Length+count>part.Length) throw new InvalidDataException("解压长度异常。");
                    output.Write(buffer,0,count);
                }
                output.Flush(true);
            }
            Require(target,digest);
        }
        foreach(var (path,digest) in Info.Resources)
            Write("assets/"+path,Path.Combine(plugin,path),digest);
        Store.AddModule(Release,hostVersion,plugin);
    }
}
