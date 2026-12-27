using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace Maybe;

internal static partial class SelfUpdate
{
    const string ExeName="MMU.exe", RunnerName="apply.exe", BackupName="previous.exe";
    internal const string ApplySwitch="--mmu-apply", FinishSwitch="--mmu-finish", RestoreSwitch="--mmu-restore";
    static string ProgramPath => Environment.ProcessPath ?? throw new IOException("找不到当前运行的 MMU。");
    static string Folder(string root,string id) => Path.Combine(root,".mmu-update-"+id);
    static string Signal(string id,string name) => @"Local\MMU-"+id+"-"+name;
    static void Require(bool condition)
    {
        if(!condition) throw new InvalidDataException("无法确认 MMU 更新程序、文件或安装位置。");
    }
    static void RequireRegular(string path) => Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
    static string HashFile(string path)
    {
        RequireRegular(path);
        using var input=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    static Process Start(string exe,params string[] args)
    {
        var info=new ProcessStartInfo(exe)
        {
            WorkingDirectory=Path.GetDirectoryName(exe)!, UseShellExecute=false, CreateNoWindow=true
        };
        foreach(var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("启动 MMU 更新程序失败。");
    }

    static void Cleanup(string folder)
    {
        try
        {
            RequireRegular(folder);
            // Only our three reserved filenames in a per-run directory.
            foreach(string name in new[] { ExeName, RunnerName, BackupName })
                File.Delete(Path.Combine(folder,name));
            Directory.Delete(folder);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException) {}
    }

    // The caller shuts down only after the verified helper acquired the running
    // process handle. Nothing is replaced while this instance can still be busy.
    internal static Task InstallAsync(FrameworkUpdate update,IProgress<int>? progress,CancellationToken token=default)
        => InstallAsync(GitHub,update,progress,token);

    internal static Task InstallAsync(HttpClient client,FrameworkUpdate update,IProgress<int>? progress,CancellationToken token)
        => Task.Run(async () =>
    {
        string original=ProgramPath;
        if(!string.Equals(Path.GetFileName(original),ExeName,StringComparison.OrdinalIgnoreCase) ||
           File.Exists(Path.Combine(AppContext.BaseDirectory,"MMU.runtimeconfig.json")))
            throw new IOException("请使用解压后的单文件 MMU.exe 进行更新。");
        RequireRegular(original);
        string id=Guid.NewGuid().ToString("N");
        string folder=Folder(Path.GetDirectoryName(original)!,id);
        Require(!Directory.Exists(folder));
        Directory.CreateDirectory(folder);
        bool handedOff=false;
        try
        {
            RequireRegular(folder);
            using var time=CancellationTokenSource.CreateLinkedTokenSource(token);
            time.CancelAfter(TimeSpan.FromMinutes(6));
            await Download(client,update,folder,progress,time.Token).ConfigureAwait(false);
            string digest=HashFile(Path.Combine(folder,ExeName));
            string runner=Path.Combine(folder,RunnerName);
            File.Copy(original,runner);
            Require(HashFile(original)==HashFile(runner));
            using var ready=new EventWaitHandle(false,EventResetMode.AutoReset,Signal(id,"ready"),out bool created);
            Require(created);
            token.ThrowIfCancellationRequested();
            using var helper=Start(runner,ApplySwitch,id,Environment.ProcessId.ToString(),digest);
            if(!WaitForSignal(ready,helper))
                throw new IOException("MMU 更新程序未能启动，当前版本已保留。");
            handedOff=true;
            progress?.Report(100);
        }
        finally
        {
            if(!handedOff) Cleanup(folder);
        }
    },token);

    static bool WaitForSignal(EventWaitHandle ready,Process process)
    {
        var elapsed=Stopwatch.StartNew();
        while(elapsed.Elapsed<TimeSpan.FromSeconds(45))
        {
            if(ready.WaitOne(150)) return true;
            if(process.HasExited) return false;
        }
        return false;
    }

    // Entry point of the copy of the *old* MMU. No caller-supplied file paths.
    // Keep the backup until the new application has constructed its main window.
    internal static void Apply(string[] args)
    {
        Require(args.Length==4 && args[0]==ApplySwitch && Guid.TryParseExact(args[1],"N",out _));
        string id=args[1], folder=Path.GetDirectoryName(ProgramPath)!;
        string root=Path.GetDirectoryName(folder)!;
        string target=Path.Combine(root,ExeName);
        string staged=Path.Combine(folder,ExeName);
        string backup=Path.Combine(folder,BackupName);
        Require(folder==Folder(root,id) && Path.GetFileName(ProgramPath)==RunnerName);
        RequireRegular(folder);
        using var parent=Process.GetProcessById(int.Parse(args[2]));
        Require(string.Equals(parent.MainModule?.FileName,target,StringComparison.OrdinalIgnoreCase));
        string expected=HashFile(ProgramPath);
        Require(HashFile(target)==expected && HashFile(staged)==args[3] && !File.Exists(backup));
        using var ready=EventWaitHandle.OpenExisting(Signal(id,"ready"));
        using var started=new EventWaitHandle(false,EventResetMode.AutoReset,Signal(id,"started"),out bool created);
        Require(created);
        ready.Set();
        if(!parent.WaitForExit(60_000)) return;
        try
        {
            Require(HashFile(target)==expected && HashFile(staged)==args[3]);
            File.Replace(staged,target,backup);
            Require(HashFile(target)==args[3] && HashFile(backup)==expected);
            using var child=Start(target,FinishSwitch,id,Environment.ProcessId.ToString());
            if(WaitForSignal(started,child)) return;
            // Only the process we just created, before it signalled startup.
            if(!child.HasExited) child.Kill();
            child.WaitForExit();
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or
               UnauthorizedAccessException or System.ComponentModel.Win32Exception) {}
        if(File.Exists(backup))
        {
            Require(HashFile(backup)==expected);
            if(File.Exists(target))
            {
                Require(HashFile(target)==args[3]);
                File.Replace(backup,target,null);
            }
            else File.Move(backup,target);
        }
        Require(HashFile(target)==expected);
        using var restored=Start(target,RestoreSwitch,id,Environment.ProcessId.ToString());
        WaitForSignal(started,restored);
    }

    // Called by the newly loaded window. Wait for apply.exe to release its
    // own file before deleting only the temporary files for this operation.
    internal static bool Finish(string[] args)
    {
        if(args.Length!=3 || args[0] is not (FinishSwitch or RestoreSwitch) ||
           !Guid.TryParseExact(args[1],"N",out _) || !int.TryParse(args[2],out int pid)) return false;
        string id=args[1], folder=Folder(Path.GetDirectoryName(ProgramPath)!,id);
        try
        {
            RequireRegular(folder);
            using var helper=Process.GetProcessById(pid);
            Require(string.Equals(helper.MainModule?.FileName,Path.Combine(folder,RunnerName),StringComparison.OrdinalIgnoreCase));
            using var started=EventWaitHandle.OpenExisting(Signal(id,"started"));
            started.Set();
            if(helper.WaitForExit(5000)) Cleanup(folder);
            return args[0]==RestoreSwitch;
        }
        catch(Exception ex) when(ex is ArgumentException or IOException or InvalidDataException or
              System.ComponentModel.Win32Exception or UnauthorizedAccessException or InvalidOperationException or
              WaitHandleCannotBeOpenedException) { return false; }
    }
}
