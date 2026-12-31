using System.IO;
using System.Security.Cryptography;
using static Maybe.Package;

namespace Maybe;

// Bind a new host to an immutable release without repackaging its resources.
internal sealed partial class Store
{
    static string ModuleKey(Release release,string version)=>
        $"modules-v1/{release.Manifest.Id}/{release.Manifest.Version}/{version}/Plugin.dll";

    string ModulePath(Release release,string version,HostModule module)=>
        Path.Combine(Root,FromDisk?ModuleKey(release,version):module.Sha256+".dll");

    internal async Task FetchModule(Release release,string version,Action<int>? progress,CancellationToken stop)
    {
        if(release.Modules?.GetValueOrDefault(version) is not {} module) return;
        var path=ModulePath(release,version,module);
        if(File.Exists(path) && new FileInfo(path).Length==module.Bytes && Hash(path)==module.Sha256) return;
        if(FromDisk) throw new InvalidDataException($"缺少或无法验证 {release.Manifest.Id} 的 MAA v{version} 模块。");
        var data=await Get(ModuleKey(release,version),module.Bytes,60,progress,stop);
        if(data.Length!=module.Bytes || Convert.ToHexString(SHA256.HashData(data))!=module.Sha256)
            throw new InvalidDataException("插件适配模块校验失败。");
        Save(path,data);
    }

    internal void AddModule(Release release,string version,string dir)
    {
        if(release.Modules?.GetValueOrDefault(version) is not {} module) return;
        string src=ModulePath(release,version,module);
        string dest=Path.Combine(dir,Extension.Module(version));
        Inspection.RejectLink(src);
        if(new FileInfo(src).Length!=module.Bytes) throw new InvalidDataException("插件适配模块长度异常。");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(src,dest);
        Require(dest,module.Sha256);
    }
}
