using System.Diagnostics;
using System.IO;
using System.Text.Json;
using static Maybe.Package;
using static Maybe.Inspection;

namespace Maybe;

internal enum Mode { Invalid, Unsupported, Conflict, Clean, Installed, Upgrade, Incomplete, EnvironmentRepair, EnvironmentConflict, Migration }
internal enum Operation { Install, Update, Repair, Uninstall, UpdateRuntime, RepairRuntime, Migrate }
internal record Status(string Root, string Version, Mode State, string Message, bool Running=false, Host? Host=null, Receipt? Receipt=null)
{
    internal RuntimeView? Runtime {get;init;}
    internal bool CanSwitchBuild {get;init;}
    public string Label => State switch {
        Mode.Migration=>"待迁移",
        Mode.EnvironmentConflict=>"环境异常",
        Mode.EnvironmentRepair=>"环境需修复",
        Mode.Invalid => "未识别 MAA", Mode.Unsupported => "版本不支持", Mode.Conflict => "文件冲突",
        Mode.Clean => "未安装", Mode.Installed => "已安装", Mode.Incomplete => "需要修复",
        Mode.Upgrade=>"可更新", _ => "备份异常"
    };
    public bool Allows(Operation op) => !Running && Host!=null && op switch {
        Operation.Migrate => State==Mode.Migration,
        Operation.UpdateRuntime => Runtime?.Upgrade!=null && State is not (Mode.EnvironmentRepair or Mode.Migration),
        Operation.RepairRuntime => State==Mode.EnvironmentRepair,
        Operation.Install => State is Mode.Clean,
        Operation.Update => State==Mode.Upgrade,
        Operation.Repair => State==Mode.Incomplete || (State==Mode.Conflict && CanSwitchBuild),
        Operation.Uninstall => State is Mode.Installed or Mode.Upgrade or Mode.Incomplete,
        _ => false
    };
    public Operation Primary => State switch {
        Mode.Migration=>Operation.Migrate,
        Mode.Conflict when CanSwitchBuild=>Operation.Repair,
        Mode.EnvironmentRepair=>Operation.RepairRuntime,
        Mode.Upgrade => Operation.Update, Mode.Incomplete => Operation.Repair, Mode.Installed=>Operation.Uninstall,
        _=>Operation.Install
    };
}

internal static class Inspection
{
    public static string Normalize(string input)
    {
        var raw=Environment.ExpandEnvironmentVariables(input.Trim().Trim('"').Trim());
        if (raw.Length==0 || !Path.IsPathFullyQualified(raw)) return "";
        var p=Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
        return Path.GetFileName(p).Equals("MAA.exe",StringComparison.OrdinalIgnoreCase) ?
            Path.GetDirectoryName(p)! : p;
    }

    public static IEnumerable<string> RunningPaths()
    {
        foreach(var name in new[]{"MAA","MAA.Updater"})
        foreach(var p in Process.GetProcessesByName(name))
        {
            using(p)
            {
                string? file;
                try { file=p.MainModule?.FileName; } catch { continue; }
                if(file!=null) yield return Path.GetDirectoryName(file)!;
            }
        }
    }
    public static bool InUse(string root) => RunningPaths().Contains(root,StringComparer.OrdinalIgnoreCase);
    internal static void RejectLink(string file)
    {
        try
        {
            if ((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
                throw new IOException($"目标包含链接，已停止操作。请使用实际目录。{file}");
        }
        catch(FileNotFoundException) { }
        catch(DirectoryNotFoundException) { }
    }
}

internal sealed partial class Plugin
{
    internal void CheckTarget(string root)
    {
        foreach(var name in new[]{"","MAA.exe",Gui,Core,Folder})
            RejectLink(Path.Combine(root,name));
    }
    internal void CheckPlugin(string plugin)
    {
        RejectLink(plugin);
        foreach(var name in new[]{Marker,"backup","backup/"+Gui,"backup/"+Core}) RejectLink(Path.Combine(plugin,name));
        foreach(var file in Info.Resources.Keys.Concat(Release.Modules?.Keys.Select(Extension.Module)??[]))
        {
            var path=plugin;
            foreach(var component in file.Split('/')) RejectLink(path=Path.Combine(path,component));
        }
    }
    internal string? AssetIssue(string dir,string version)
    {
        // MaaCore also loads files added to these trees. Unknown tasks can
        // override otherwise intact resources, so report them for repair.
        var assets=Assets(version);
        var files=new HashSet<string>(assets.Keys,StringComparer.OrdinalIgnoreCase);
        var pending=new Stack<string>();
        foreach(var profile in Info.Resources.Keys.Select(k=>k.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase))
            pending.Push(Path.Combine(dir,profile));
        while(pending.TryPop(out var path))
        {
            RejectLink(path);
            if(!Directory.Exists(path)) return $"缺少插件目录 {Path.GetRelativePath(dir,path)}。";
            foreach(var item in Directory.EnumerateFileSystemEntries(path))
            {
                RejectLink(item);
                if(Directory.Exists(item)) pending.Push(item);
                else if(!files.Remove(Path.GetRelativePath(dir,item).Replace('\\','/')))
                    return $"发现未声明的文件 {Path.GetRelativePath(dir,item)}。";
            }
        }
        if(files.Count!=0) return $"缺少插件文件 {files.Order(StringComparer.Ordinal).First()}。";
        foreach(var (path,expected) in assets)
            if(Hash(Path.Combine(dir,path))!=expected) return $"插件文件 {path} 的 SHA-256 与清单不符。";
        return null;
    }
    internal Receipt? GetReceipt(string directory)
    {
        var path=Path.Combine(directory,Marker);
        if (!File.Exists(path) || new FileInfo(path).Length>4096) return null;
        try
        {
            var data=JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(path));
            if(data?.Plugin==Id && Entry.Releases.Any(r=>r.Manifest.Version==data.Version && r.Manifest.Hosts.Any(h=>h.Version==data.HostVersion)))
                return data;
        }
        catch(JsonException) {}
        return null;
    }
    public Status Read(string input)
    {
        var root="";
        string version="";
        try
        {
            root=Normalize(input);
            var exe=Path.Combine(root,"MAA.exe");
            if(root.Length==0 || !File.Exists(exe))
                return new(root,"",Mode.Invalid,"请选择包含 MAA.exe 的目录，或将 MAA.exe 拖入窗口。");
            if (Path.GetFileName(root).Equals(".old",StringComparison.OrdinalIgnoreCase))
                return new(root,"",Mode.Invalid,"这是 MAA 的更新备份目录，请选择实际使用的目录。");
            CheckTarget(root);
            version=FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0].TrimStart('v')??"";
            var identity=Hash(exe);
            var host=Info.Hosts.FirstOrDefault(h=>h.Exe==identity);
            if(host==null)
            {
                var message=version==""?"未识别此 MAA 构建。":$"当前插件目录尚未适配此 MAA v{version} 构建。";
                if(Directory.Exists(Path.Combine(root,Folder,RuntimeStamp.Folder)))
                    message+=" 旧安装记录已保留，请等待适配，切勿用旧 DLL 覆盖新版。";
                return new(root,version,Mode.Unsupported,message,InUse(root));
            }
            try { return ManagedPlan.Inspect(this,root,host); }
            catch(JsonException) { return new(root,host.Version,Mode.EnvironmentConflict,"共享环境的 .runtime/install.json 格式错误。",InUse(root)); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                return new(root,host.Version,Mode.EnvironmentConflict,e.Message,InUse(root));
            }
        }
        catch(Exception ex) { return new(root,version,Mode.Invalid,"读取失败。"+ex.Message); }
    }
}
