using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using static Maybe.Package;

namespace Maybe;

internal sealed partial class Store
{
    internal string RuntimePath(RuntimeBuild build) => Path.Combine(Root,
        FromDisk ? RuntimeKey(build) : build.Sha256 + ".zip");

    static string RuntimeKey(RuntimeBuild build) =>
        $"runtimes/{build.Version}/{build.Host.Version}.zip";

    internal async Task FetchRuntime(RuntimeBuild build, Action<int>? progress=null, CancellationToken stop=default)
    {
        var path=RuntimePath(build);
        if(File.Exists(path) && new FileInfo(path).Length==build.Bytes && Hash(path)==build.Sha256) return;
        if(FromDisk) throw new InvalidDataException("共享运行环境包缺失或校验失败。");
        var data=await Get(RuntimeKey(build),(int)build.Bytes,180,progress,stop);
        if(data.Length!=build.Bytes || Convert.ToHexString(SHA256.HashData(data))!=build.Sha256)
            throw new InvalidDataException("共享运行环境包大小或校验值不符。");
        Save(path,data);
    }

    internal void ExtractRuntime(RuntimeBuild build,string stage)
    {
        using var file=File.OpenRead(RuntimePath(build));
        if(file.Length!=build.Bytes || Convert.ToHexString(SHA256.HashData(file))!=build.Sha256)
            throw new InvalidDataException("共享运行环境包校验失败。");
        file.Position=0;
        using var zip=new ZipArchive(file,ZipArchiveMode.Read);
        if(zip.Entries.Count!=2) throw new InvalidDataException("运行环境包内容异常。");
        foreach(var (name,hash) in new[]{(Gui,build.Host.Gui),(Core,build.Host.Core)})
        {
            var item=zip.GetEntry(name)??throw new InvalidDataException("共享运行环境缺少 "+name);
            if(item.Length is <=0 or >134217728) throw new InvalidDataException("组件大小异常。");
            var path=Path.Combine(stage,name);
            using(var input=item.Open())
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                var buffer=new byte[65536];
                int count;
                while((count=input.Read(buffer))>0)
                {
                    if(output.Length+count>item.Length) throw new InvalidDataException("组件长度异常。");
                    output.Write(buffer,0,count);
                }
                output.Flush(true);
            }
            Require(path,hash);
        }
    }
}
