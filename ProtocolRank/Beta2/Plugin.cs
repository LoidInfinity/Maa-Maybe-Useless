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
    static MaaPlayer? pilot;

    [DllImport("MaaCore.dll",ExactSpelling=true)]
    static extern byte AsstLoadResource([MarshalAs(UnmanagedType.LPUTF8Str)]string path);

    internal static bool Load(string folder) =>
        Directory.Exists(Path.Combine(folder,"resource")) && AsstLoadResource(folder)!=0;

    public static LocalizedEntry<string> Entry()
    {
        RankPanel.Register();
        return (Key,"规程等级（解锁 20）");
    }
    internal const string Help=
        "从「卫戍协议 · 规程」主页或独立模拟难度页开始，自动挑战已解锁的最高等级。\n"+
        "开局重抽可跳过部分高风险组合，每局最多重抽一次，可能节省反复挑战的时间。\n"+
        "默认解锁 20 级即停止。勾选继续后将反复挑战 20 级，直到手动停止。设置在下次启动任务时生效。\n"+
        "MAA 引擎测试版，可能存在未知问题，请谨慎使用。请使用默认主题并先处理已有存档。\n"+
        "感谢 AlphaArk（Archettto）提供决策模型。https://github.com/Archettto/alpha-ark";
    public static string Hint(string original,string mode)=>mode==Key?Help:original;

    public static void Reset()
    {
        if(owner!=null) owner.AsstSubTaskMsgEvent-=Receive;
        pilot?.Dispose();
        pilot=null;
        owner=null;
        session=null;
    }

    static void Log(string message) => Instances.TaskQueueViewModel.AddLog("规程等级　"+message);

    internal static bool SlowAdb(string host,string mode)
    {
        if(!mode.Equals("adb",StringComparison.OrdinalIgnoreCase))return false;
        try
        {
            var config=JObject.Parse(File.ReadAllText(Path.Combine(host,"resource","config.json")));
            return config["options"]?.Value<double?>("adbSwipeDurationMultiplier")==10;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException or FormatException)
        {return false;}
    }

    public static bool Start(AsstProxy proxy,StrongholdProtocolSeason season)
    {
        if(season!=StrongholdProtocolSeason.Regulation || proxy.AsstRunning()) return false;
        if(!Load(Path.Combine(Root,"Active"))) { Log("独立模拟资源加载失败。"); return false; }
        RankOptions options;
        try {options=RankOptions.Read(RankOptions.CurrentPath());}
        catch(Exception ex){Log("无法读取规程等级设置，停止启动。"+ex.Message);return false;}
        var stockAdb=SlowAdb(AppContext.BaseDirectory,SettingsViewModel.ConnectSettings.TouchMode.ToString());
        int Append(string task)
        {
            var (ok,id)=proxy.AsstAppendTaskWithEncoding(AsstProxy.TaskType.StrongholdProtocol,
                (AsstTaskType.Custom,Run.Command(task,stockAdb)));
            return ok ? id : 0;
        }
        if(owner!=null) owner.AsstSubTaskMsgEvent-=Receive;
        pilot?.Dispose();
        var client=SettingsViewModel.GameSettings.ClientType.ToString();
        bool Restart()
        {
            if(client is not ("Official" or "Bilibili")) return false;
            var launch=new JObject { ["client_type"]=client, ["start_game_enabled"]=true };
            return proxy.AsstAppendTaskWithEncoding(AsstProxy.TaskType.StrongholdProtocol,
                (AsstTaskType.CloseDown,new JObject{["client_type"]=client})).IsSuccess &&
                proxy.AsstAppendTaskWithEncoding(AsstProxy.TaskType.StrongholdProtocol,
                (AsstTaskType.StartUp,launch)).IsSuccess;
        }
        pilot=new MaaPlayer(new Advisor(Path.Combine(Root,"Decision")),Log,
            ShopReader.Create(AppContext.BaseDirectory,Path.Combine(Root,"Native","RankReader.dll"),Log));
        owner=proxy;
        session=new Run(Append,proxy.AsstGetImageBgrData,Log,pilot,Restart,()=>proxy.AsstRunning(),options);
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
