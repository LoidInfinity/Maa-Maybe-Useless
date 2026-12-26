using System.IO;

namespace Maybe;

internal sealed partial class Plugin
{
    // Use only catalog paths. A receipt identifies the previous installation.
    public string Apply(Status shown, Operation action, Action<int,string>? progress=null)
    {
        using var gate=new Mutex(false,@"Local\maamaybeuseless-install");
        try { if(!gate.WaitOne(0)) throw new IOException("另一项插件操作正在执行。"); }
        catch(AbandonedMutexException) {}
        try { return Execute(shown,action,progress??((_,_)=>{})); }
        finally { gate.ReleaseMutex(); }
    }

    string Execute(Status shown,Operation action,Action<int,string> report)
    {
        if(!shown.Allows(action)) throw new InvalidOperationException("当前状态不允许此操作。");
        report(5,"检查目标目录");
        var root=shown.Root;
        var state=Read(root);
        if(state.Running) throw new IOException("请先退出所选目录的 MAA，包含托盘和更新程序。");
        if(state!=shown || !state.Allows(action)) throw new IOException("文件状态已改变，请刷新后再操作。");
        return ManagedPlan.Create(this,state,action).Commit(report);
    }
}
