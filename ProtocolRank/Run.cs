using System.Buffers;
using MaaWpfGui.Main;
using MaaWpfGui.Models;
using Newtonsoft.Json.Linq;

namespace ProtocolRank;

// Each stage queues its successor only while its final, verified marker is still on screen.
// The single-match player returns control at the report, never on another game.
internal sealed class Run(Func<string,int> append,Func<byte[]?> getFrame,Action<string> log,
    Func<Plan,bool> launch,Func<int?> status,Func<bool> ready, Func<bool>? recover=null, Func<bool>? sawRound=null, Func<bool>? restartIfPending=null)
{
    internal int Current {get;private set;}
    readonly RerollBudget rerolls=new();
    Summit summit=new();
    Briefing brief=new();
    Plan? plan;
    int attempts,selectionRetries,recoveries;
    bool playing,seenRound,restarted;
    readonly ConnectionWait wait=new();

    internal static JObject Command(string name)=>new() {["task_names"]=new JArray(name)};
    bool Queue(string name)
    {
        Current=append(name);
        if(Current<=0) log("无法提交下一步，已停止。");
        return Current>0;
    }

    public bool Begin()
    {
        summit=new();
        brief=new();
        plan=null;
        selectionRetries=0;
        log("正在查找已解锁的最高规程等级。");
        return Queue("MMURankEnter");
    }

    void Inspect(Action<byte[]> action)
    {
        var frame=getFrame();
        if(frame==null || frame.Length<1280*720*3)
        {
            if(frame!=null) ArrayPool<byte>.Shared.Return(frame);
            Current=0;
            log("截图不可用，停止本次运行。");
            return;
        }
        try { action(frame); }
        finally {ArrayPool<byte>.Shared.Return(frame);}
    }

    internal void Receive(AsstMsg code,AsstSubTaskMsg msg)
    {
        if(Current<=0 || msg.TaskId!=Current) return;
        if(code!=AsstMsg.SubTaskStart || msg.Details?["task"]?.Value<string>() is not string name ||
            !name.StartsWith("MMURank",StringComparison.Ordinal)) return;
        var result=msg.Details["result"] as JObject;
        // These terminal nodes need postDelay while their SubTaskStart callback runs.
        // Otherwise MaaCore can finish the chain before we stop a stalled reader
        // and enqueue the recovery route. Keep the polling interval split across both nodes.
        if(name is "MMURankWaiting" or "MMURankSync" or "MMURankCollect" or "MMURankTransit" or "MMURankSettling")
        {
            if(!wait.Due(name,Environment.TickCount64)) { Queue(name+"Poll");return; }
            wait.Clear();
            seenRound |= playing && (sawRound?.Invoke() ?? true);
            if(++recoveries>3 || restartIfPending?.Invoke()!=true)
            {
                Current=0;
                log("等待连接超过一分钟，已停止。请检查网络和存档。");
                return;
            }
            log("连续等待连接超过一分钟，正在复核提示和前台游戏。");
            Queue("MMURankRecover");
            return;
        }
        if(!name.EndsWith("Poll",StringComparison.Ordinal)) wait.Clear();
        switch(name)
        {
            case "MMURankRead":
                Inspect(frame=>CheckLevel(Levels.Read(frame)));
                break;
            case "MMURankBrief":
                Inspect(brief.ObserveMap);
                break;
            case "MMURankPlan":
                plan=brief.Decide(summit.Selected);
                log(plan.Summary);
                if(rerolls.TryUse(plan.Difficult))
                {
                    log("飞行与其他高风险条件重叠，尝试重抽一次。");
                    Queue("MMURankExit");
                    break;
                }
                Queue(plan.Right?"MMURankRight":"MMURankLeft");
                break;
            case "MMURankRerolled":
                log("已确认退出，等待模拟重载。本局不再重抽。");
                Begin();
                break;
            case "MMURankReady" when plan!=null:
                bool? right=null;
                Inspect(frame=>right=Pacts.SelectedRight(frame));
                if(Current==0) break;
                if(right!=plan.Right)
                {
                    if(++selectionRetries<=2) Queue(plan.Right?"MMURankRight":"MMURankLeft");
                    else {Current=0; log("无法确认已选盟约，停止本次运行。");}
                    break;
                }
                if(!playing) attempts++;
                playing=true;
                log($"第 {attempts} 局，等级 {summit.Selected}，正在启动单局决策。");
                if(launch(plan)) Queue("MMURankObserve");
                else {Current=0;log("启动失败，停止本次运行。");}
                break;
            case "MMURankNetwork":
                var reason=result?.Value<string>("text")?.Contains("即将进行同步")==true ? "每日同步" : "连接超时";
                seenRound |= playing && (sawRound?.Invoke() ?? true);
                if(++recoveries>3 || recover==null || !recover())
                {
                    Current=0;
                    log(reason+"，无法继续自动同步。请检查存档，本次未计为战败。");
                    break;
                }
                log($"{reason}，正在恢复当前会话（{recoveries}/3）。");
                Queue("MMURankRecover");
                break;
            case "MMURankRecover":
                AfterRecovery(status());
                break;
            case "MMURankWatch":
                var resultCode=status();
                if(!resultCode.HasValue) Queue("MMURankObserve");
                else if(resultCode==0) Queue("MMURankReport");
                else if(resultCode==Pilot.LostFrames && playing && !restarted && plan!=null &&
                        recoveries<3 && recover?.Invoke()==true)
                {
                    restarted=seenRound=true;
                    recoveries++;
                    log("正在核对当前存档和界面，仅尝试恢复本局一次。");
                    Queue("MMURankRecover");
                }
                else {Current=0;log("单局决策已中断，保留当前进度。");}
                break;
            case "MMURankVictory":
            case "MMURankDefeat":
                playing=seenRound=restarted=false;
                recoveries=0;
                rerolls.Settled();
                log($"第 {attempts} 局{(name=="MMURankVictory"?"通关":"未通过")}，重新检查等级。");
                break;
            case "MMURankHome":
                Begin();
                break;
            default:
                if(result?.Value<string>("text") is string text) brief.Record(name[7..],text);
                break;
        }
    }

    // Recovery.py returns distinct states. Only a verified report settles a game.
    // Never open a replacement game when we were already playing.
    void AfterRecovery(int? result)
    {
        switch(result)
        {
            case null: Queue("MMURankRecover"); return;
            case 10 when !seenRound:
                if(playing) log("开战前连接中断，已返回无存档的独立模拟入口。");
                playing=false;
                log("同步完成，未进入战斗，重新确认可选等级。");
                Begin();
                return;
            case 11 when summit.Selected>0:
                log("已回到本局信息页，重新确认盟约。");
                selectionRetries=0;
                brief=new();
                Queue("MMURankBrief");
                return;
            case 12 when playing:
                log("重连后已到结算页，正在核对结果。");
                Queue("MMURankReport");
                return;
            case 13 when playing && plan!=null:
                log("已回到当前对局，恢复单局决策。");
                if(launch(plan)) {Queue("MMURankObserve");return;}
                break;
        }
        Current=0;
        log("同步未能确认本局状态，已停止。请检查网络或现有存档。");
    }

    void CheckLevel(int level)
    {
        switch(summit.Observe(level))
        {
            case Decision.Seek:
                if(level==0) log("两个等级标识不一致，重新检查。");
                Queue("MMURankSeek");
                break;
            case Decision.Begin:
                if(!ready()) {Current=0;break;}
                log($"当前最高等级 {level}，开始独立模拟。");
                Queue("MMURankBegin");
                break;
            case Decision.Finished:
                Current=0;
                log("规程等级 20 已解锁，任务完成。");
                break;
            default:
                Current=0;
                log("未能稳定确认最高等级，已停止。");
                break;
        }
    }
}
