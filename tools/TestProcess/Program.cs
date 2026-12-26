using Maybe;
using System.Diagnostics;

// Run on Windows x64 with .NET 10 Desktop: dotnet run --project tools/TestProcess -c Release
// The only executable inputs are built from the accompanying mock project.
string mock=Path.Combine(AppContext.BaseDirectory,"Mock");
if(!File.Exists(Path.Combine(mock,"MAA.exe"))) throw new FileNotFoundException("Mock apphost missing");
string temp=Directory.CreateTempSubdirectory("MMU-Process-").FullName;
List<string> folders=[];
int passed=0;

void Check(bool success,string label)
{
    if(!success) throw new Exception("FAIL "+label);
    Console.WriteLine("PASS "+label);
    passed++;
}
void Rejected(Action attempt,string label)
{
    try {attempt();} catch(IOException){Check(true,label);return;}
    throw new Exception("Not rejected: "+label);
}
string Make(string name,string mode)
{
    var dir=Directory.CreateDirectory(Path.Combine(temp,name)).FullName;
    folders.Add(dir);
    foreach(var file in Directory.GetFiles(mock)) File.Copy(file,Path.Combine(dir,Path.GetFileName(file)));
    File.WriteAllText(Path.Combine(dir,"mode.txt"),mode);
    return dir;
}
void Ready(string dir,int id)
{
    var path=Path.Combine(dir,$"ready-{id}");
    bool success=SpinWait.SpinUntil(()=>{
        try {return File.ReadAllText(path)==dir;}catch(IOException){return false;}
    },TimeSpan.FromSeconds(6));
    Check(success,"WorkingDirectory & PID for "+Path.GetFileName(dir));
}
MaaProcess Start(string dir)
{
    var before=MaaProcess.Read(Path.Combine(dir,"MAA.exe"))!;
    if(before.Root!=dir || before.Running || before.Exe!=Path.Combine(dir,"MAA.exe")) throw new Exception("unexpected selection");
    Check(before.Execute(),"Open "+Path.GetFileName(dir));
    var target=MaaProcess.Read(dir)!;
    Check(target.Running && target.CanControl && target.Root==dir,"Running state "+Path.GetFileName(dir));
    Ready(dir,target.Id);
    Rejected(()=>before.Execute(),"Stale start refused");
    return target;
}
void Stop(MaaProcess target)
{
    Check(target.Execute(),"Graceful close "+Path.GetFileName(target.Root));
    Check(File.Exists(Path.Combine(target.Root,$"closing-{target.Id}")),"Window received Closing");
    Check(MaaProcess.Read(target.Root) is {Running:false}, "Stopped state");
    Rejected(()=>target.Execute(force:true),"Stale forced stop refused");
}
Process Extra(string folder,string name)
{
    return Process.Start(new ProcessStartInfo(Path.Combine(folder,name)) {
        UseShellExecute=false,WorkingDirectory=folder,WindowStyle=ProcessWindowStyle.Hidden,CreateNoWindow=true
    })!;
}
try
{
    Check(MaaProcess.Read("")==null && MaaProcess.Read(temp)==null,"Invalid selection refused");
    Check(MaaProcess.Read(Make(".old","normal"))==null,"Updater backup refused");
    var idle=MaaProcess.Read(Make("busy","normal"))!;
    using(var gate=new Mutex(false,@"Local\maamaybeuseless-install"))
    {
        if(!gate.WaitOne(TimeSpan.FromSeconds(20))) throw new IOException("Wait for any real MMU operations to finish before testing.");
        try { Rejected(()=>Task.Run(()=>idle.Execute()).GetAwaiter().GetResult(),"Installer mutex blocks concurrent launch"); }
        finally { gate.ReleaseMutex(); }
    }
    var a=Start(Make("A 普通","normal"));
    var b=Start(Make("B 托盘","tray"));
    Check(a.Id!=b.Id,"Separate instances in two folders");
    Rejected(()=>(a with {Started=a.Started-1}).Execute(force:true),"Changed creation time refused");
    Stop(a);
    Check(MaaProcess.Read(b.Root)==b,"Other instance untouched");
    Stop(b);
    var c=Start(Make("C 取消","cancel"));
    Check(!c.Execute() && File.Exists(Path.Combine(c.Root,$"closing-{c.Id}")) && MaaProcess.Read(c.Root)==c,"Denied close stays open without force");
    if(c.Root!=Path.Combine(temp,"C 取消") || !File.Exists(Path.Combine(c.Root,$"ready-{c.Id}"))) throw new Exception("force limited to owned mock");
    Check(c.Execute(force:true) && !MaaProcess.Read(c.Root)!.Running,"Force closes only the confirmed mock");
    var d=Make("D 更新","tray");
    File.Copy(Path.Combine(d,"MAA.exe"),Path.Combine(d,"MAA.Updater.exe"));
    using(var updater=Extra(d,"MAA.Updater.exe"))
    {
        Ready(d,updater.Id);
        var blocked=MaaProcess.Read(d)!;
        Check(blocked.Updating && !blocked.CanControl && !blocked.Running,"Updater blocks control");
        Rejected(()=>blocked.Execute(),"Blocked attempt refused");
        Check(!updater.HasExited,"Updater untouched");
    }
    var e=Start(Make("E 多开","tray"));
    using(var duplicate=Extra(e.Root,"MAA.exe"))
    {
        Ready(e.Root,duplicate.Id);
        var multiple=MaaProcess.Read(e.Root)!;
        Check(multiple.Multiple && !multiple.CanControl,"Multiple instances block control");
        Rejected(()=>e.Execute(),"Multiple instances block stale request");
        Check(!duplicate.HasExited,"Duplicate untouched");
    }
}
finally
{
    foreach(var dir in folders) File.WriteAllText(Path.Combine(dir,"done"),"exit mock");
    // Delete only files in the unique fixture directories. If a mock is still
    // shutting down, retry briefly without interfering with other processes.
    foreach(var dir in folders)
    {
        var removed=SpinWait.SpinUntil(()=>{
            try
            {
                if(MaaProcess.Read(dir) is {Running:true} or {Updating:true}) return false;
                foreach(var file in Directory.GetFiles(dir)) File.Delete(file);
                Directory.Delete(dir);
                return true;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { return false; }
        },TimeSpan.FromSeconds(5));
        if(!removed) throw new IOException($"Mock cleanup timed out in {dir}");
    }
    Directory.Delete(temp);
}
Console.WriteLine($"Passed {passed} checks.");
