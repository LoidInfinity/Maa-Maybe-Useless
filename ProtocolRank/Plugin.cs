using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using MaaWpfGui.Configuration.Single.Settings;
using MaaWpfGui.Helper;
using MaaWpfGui.Main;
using MaaWpfGui.Models;
using MaaWpfGui.Services;
using MaaWpfGui.Utilities.ValueType;
using Newtonsoft.Json.Linq;
using MaaWpfGui.ViewModels.UI;
using ProtocolRank;

namespace MaybeExtension;

public static class Plugin
{
    internal const string Key="mmu_protocol_rank";
    static readonly string Root=Path.Combine(AppContext.BaseDirectory,"maamaybeuseless","protocolrank");
    static AsstProxy? owner;
    static Run? session;
    static Pilot? pilot;

    [DllImport("MaaCore.dll",ExactSpelling=true)]
    static extern byte AsstLoadResource([MarshalAs(UnmanagedType.LPUTF8Str)]string path);

    internal static bool Load(string folder) =>
        Directory.Exists(Path.Combine(folder,"resource")) && AsstLoadResource(folder)!=0;

    public static LocalizedEntry<string> Entry() => (Key,"规程等级（解锁 20）");
    public static string Hint(string original,string mode) => mode!=Key ? original :
        "从「卫戍协议 · 规程」主页或独立模拟难度页开始。自动选择已解锁的最高等级，每局结算后重新检查。解锁 20 级即停止。\n"+
        "请使用默认主题，先处理已有存档。战败后重试，断线或跨日时尝试恢复原局。可随时手动停止。\n"+
        "感谢 AlphaArk（Archettto）提供决策模型。https://github.com/Archettto/alpha-ark";

    public static void Reset()
    {
        if(owner!=null) owner.AsstSubTaskMsgEvent-=Receive;
        pilot?.Dispose();
        pilot=null;
        owner=null;
        session=null;
    }

    static void Log(string message) => Instances.TaskQueueViewModel.AddLog("规程等级　"+message);

    public static bool Start(AsstProxy proxy,StrongholdProtocolSeason season)
    {
        if(season!=StrongholdProtocolSeason.Regulation || proxy.AsstRunning()) return false;
        if(!Load(Path.Combine(Root,"Active"))) { Log("独立模拟资源加载失败。"); return false; }
        int Append(string task)
        {
            var (ok,id)=proxy.AsstAppendTaskWithEncoding(AsstProxy.TaskType.StrongholdProtocol,
                (AsstTaskType.Custom,Run.Command(task)));
            return ok ? id : 0;
        }
        if(owner!=null) owner.AsstSubTaskMsgEvent-=Receive;
        pilot?.Dispose();
        var config=SettingsViewModel.ConnectSettings;
        pilot=new Pilot(Path.Combine(Root,"Pilot"),config.ConnectAddress.Trim(),
            Path.GetFullPath(config.AdbPath,AppContext.BaseDirectory),()=>proxy.AsstRunning(),Log);
        owner=proxy;
        session=new Run(Append,proxy.AsstGetImageBgrData,Log,pilot.Start,pilot.Poll,pilot.Ready,pilot.Recover,()=>pilot.SawRound,pilot.RestartIfPending);
        proxy.AsstSubTaskMsgEvent-=Receive;
        proxy.AsstSubTaskMsgEvent+=Receive;
        return session.Begin() && proxy.AsstStart();
    }

    static void Receive(AsstMsg code,AsstSubTaskMsg? msg)
    {
        if(msg==null || session==null || owner==null || msg.TaskId!=session.Current) return;
        try
        {
            if(owner.AsstRunning()) session.Receive(code,msg);
        }
        catch(Exception ex)
        {
            pilot?.Dispose();
            session=null;
            Log("已停止追加对局。"+ex.Message);
        }
    }
}
