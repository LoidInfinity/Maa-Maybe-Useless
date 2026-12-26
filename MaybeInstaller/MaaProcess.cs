using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Maybe;

// Keep the identity that the user saw. A new instance in the same directory
// must never receive an exit request meant for the previous one.
internal sealed record MaaProcess(string Root,int Id=0,long Started=0,bool Updating=false,bool Multiple=false)
{
    internal bool Running => Id!=0;
    internal bool CanControl => !Updating && !Multiple;
    internal string Exe => Path.Combine(Root,"MAA.exe");

    internal static MaaProcess? Read(string input)
    {
        try
        {
            var root=Inspection.Normalize(input);
            if(root=="" || Path.GetFileName(root).Equals(".old",StringComparison.OrdinalIgnoreCase)) return null;
            var target=new MaaProcess(root);
            Inspection.RejectLink(root);
            Inspection.RejectLink(target.Exe);
            if(!File.Exists(target.Exe) || !File.Exists(Path.Combine(root,"MAA.runtimeconfig.json"))) return null;
            foreach(var name in new[]{"MAA","MAA.Updater"})
            foreach(var process in Process.GetProcessesByName(name))
            using(process)
            {
                try
                {
                    if(!Matches(process,Path.Combine(root,name+".exe"))) continue;
                    if(name=="MAA.Updater") target=target with {Updating=true};
                    else if(target.Running) target=target with {Multiple=true};
                    else target=target with {Id=process.Id,Started=process.StartTime.Ticks};
                }
                catch(Exception e) when(e is InvalidOperationException or Win32Exception or NotSupportedException) { }
            }
            return target;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    static bool Matches(Process process,string file) =>
        !process.HasExited && string.Equals(process.MainModule?.FileName,file,StringComparison.OrdinalIgnoreCase);

    // Run on a worker thread. Use the same cross-process gate as the installer.
    // Only the caller may decide to retry with force after separate consent.
    internal bool Execute(bool force=false)
    {
        using var gate=new Mutex(false,@"Local\maamaybeuseless-install");
        try { if(!gate.WaitOne(0)) throw new IOException("另一个 MMU 正在操作，请稍后重试。"); }
        catch(AbandonedMutexException) {}
        try
        {
            if(!CanControl || Read(Root)!=this)
                throw new IOException("所选目录或程序状态已经变化，请刷新后重试。");
            if(!Running)
            {
                if(force) throw new InvalidOperationException("没有可关闭的 MAA。");
                using var started=Process.Start(new ProcessStartInfo(Exe) {
                    WorkingDirectory=Root, UseShellExecute=false
                }) ?? throw new IOException("无法启动 MAA。");
                if(started.WaitForExit(700) && !Inspection.InUse(Root))
                    throw new IOException("MAA 启动后立即退出，请检查所选目录的日志。");
                return true;
            }

            using var process=Process.GetProcessById(Id);
            // Pin the handle before rechecking the executable and creation time.
            _=process.SafeHandle;
            if(process.StartTime.Ticks!=Started || !Matches(process,Exe))
                throw new IOException("MAA 已重新启动，已取消本次关闭。");
            if(force) process.Kill(entireProcessTree:false);
            else if(!process.CloseMainWindow() && !process.HasExited) CloseHiddenWindow(process);
            return process.WaitForExit(7000);
        }
        finally { gate.ReleaseMutex(); }
    }

    // WPF hides the main HWND when MAA is minimized to the notification area.
    // Process.CloseMainWindow only considers visible windows. Never dismiss a
    // modal prompt or broadcast a close to every window in the process.
    static void CloseHiddenWindow(Process process)
    {
        var windows=new List<nint>();
        var className=new StringBuilder(256);
        var title=new StringBuilder(1024);
        EnumWindows((hwnd,_)=>{
            GetWindowThreadProcessId(hwnd,out var pid);
            if(pid==process.Id && !IsWindowVisible(hwnd) && IsWindowEnabled(hwnd) &&
               GetClassNameW(hwnd,className,className.Capacity)>0 &&
               className.ToString().StartsWith("HwndWrapper[",StringComparison.Ordinal) &&
               GetWindowTextW(hwnd,title,title.Capacity)>0 && title.ToString().Contains("MAA",StringComparison.Ordinal))
                windows.Add(hwnd);
            return true;
        },0);
        if(windows.Count!=1 || process.HasExited) return;
        GetWindowThreadProcessId(windows[0],out var owner);
        const uint WM_CLOSE=0x0010;
        if(owner==process.Id) PostMessageW(windows[0],WM_CLOSE,0,0);
    }

    delegate bool WindowCallback(nint hwnd,nint state);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback,nint state);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd,out uint processId);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetWindowTextW(nint hwnd,StringBuilder buffer,int length);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetClassNameW(nint hwnd,StringBuilder buffer,int length);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint hwnd,uint message,nint wparam,nint lparam);
}
