using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Maybe;

internal sealed partial class Store
{
    internal string ImportFolder=>FromDisk?Root:Path.Combine(Root,"local-plugins");
    internal string[] ImportErrors {get;private set;}=[];

    // Keep user ZIPs separate from both the online cache and the installed
    // runtime. Scanning a package never extracts or executes its contents.
    Catalog IncludeLocal(Catalog source,CancellationToken stop)
    {
        var entries=source.Plugins.ToDictionary(p=>p.Id);
        var reserved=entries.Keys.ToHashSet();
        var errors=new List<string>();
        try
        {
            Inspection.RejectLink(ImportFolder);
            if(Directory.Exists(ImportFolder))
            foreach(var path in Directory.EnumerateFiles(ImportFolder,"*.zip").Order(StringComparer.OrdinalIgnoreCase))
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    var item=ReadPackage(path,source.Runtimes);
                    var next=item.Latest;
                    if(!entries.TryGetValue(item.Id,out var old))
                    {
                        if(entries.Count>=256) throw new InvalidDataException("插件总数已达上限。");
                        entries.Add(item.Id,item);
                        continue;
                    }
                    var same=old.Releases.SingleOrDefault(r=>r.Manifest.Version==next.Manifest.Version);
                    if(same!=null && same.Sha256==next.Sha256)
                    {
                        // An exact copy can supply an official archive offline.
                        entries[item.Id]=old with {Releases=old.Releases.Select(r=>r==same?r with {LocalFile=path}:r).ToArray()};
                        continue;
                    }
                    if(reserved.Contains(item.Id))
                        throw new InvalidDataException($"ID {item.Id} 已由内置目录使用，请勿覆盖已有插件。");
                    if(same!=null) throw new InvalidDataException($"{item.Id} v{next.Manifest.Version} 已有另一份同版本 ZIP。");
                    if(old.Releases.Length>=128) throw new InvalidDataException("该插件的版本数量已达上限。");
                    var latest=PluginVersion.Parse(next.Manifest.Version).CompareTo(PluginVersion.Parse(old.Latest.Manifest.Version))>0?item:old;
                    entries[item.Id]=latest with {Releases=[..old.Releases,next]};
                }
                catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException
                    or JsonException or ArgumentException or InvalidOperationException or NotSupportedException
                    or NullReferenceException or OverflowException)
                {
                    var reason=ex is JsonException or NullReferenceException or ArgumentException
                        ? "manifest.json 格式错误或缺少必填字段。" : ex.Message;
                    errors.Add(Path.GetFileName(path)+"  ·  "+reason);
                }
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            errors.Add("无法读取本地插件目录。"+ex.Message);
        }
        ImportErrors=errors.ToArray();
        return source with {Plugins=entries.Values.ToArray()};
    }

    sealed record Presentation(string? Name,string? Summary,string[]? Details,string[]? Help);
    static readonly JsonSerializerOptions LocalJson=new(){AllowDuplicateProperties=false};
    static Entry ReadPackage(string path,RuntimeBuild[] runtimes)
    {
        Inspection.RejectLink(path);
        using var input=File.OpenRead(path);
        if(input.Length is <=0 or >245_000_000) throw new InvalidDataException("ZIP 大小异常。");
        using var zip=new ZipArchive(input,ZipArchiveMode.Read,true);
        var manifest=zip.GetEntry("manifest.json")??throw new InvalidDataException("ZIP 根目录缺少 manifest.json。");
        if(manifest.Length is <2 or >1_048_576) throw new InvalidDataException("manifest.json 大小异常。");
        var bytes=new byte[(int)manifest.Length];
        using(var stream=manifest.Open())
        {
            stream.ReadExactly(bytes);
            if(stream.ReadByte()!=-1) throw new InvalidDataException("manifest.json 长度不符。");
        }
        var info=JsonSerializer.Deserialize<PackageInfo>(bytes,LocalJson)??throw new InvalidDataException("插件清单为空。");
        var description=JsonSerializer.Deserialize<Presentation>(bytes,LocalJson)!;
        input.Position=0;
        var release=new Release(info,input.Length,Convert.ToHexString(SHA256.HashData(input))){LocalFile=path};
        var item=new Entry(info.Id,description.Name??info.Id,description.Summary??"本地导入的 MMU 插件",
            description.Details??[$"插件 ID  ·  {info.Id}","请保留各版本的 ZIP，以便后续检查、更新和卸载。"],
            description.Help??[],[release]);
        CatalogRules.ValidateEntry(item,runtimes);
        Plugin.ValidateLayout(zip,item.Latest.Manifest);
        return item;
    }
}
