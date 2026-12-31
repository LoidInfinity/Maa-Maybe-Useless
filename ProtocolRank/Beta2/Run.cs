using System.Buffers;
using MaaWpfGui.Main;
using MaaWpfGui.Models;
using Newtonsoft.Json.Linq;

namespace ProtocolRank;

// Each stage queues its successor only while its final, verified marker is still on screen.
// The single-match player returns control at the report, never on another game.
internal sealed class Run(Func<string,int> append,Func<byte[]?> getFrame,Action<string> log,
    MaaPlayer player, Func<bool> restart,Func<bool>? running=null,RankOptions? options=null)
{
    internal int Current {get;private set;}
    readonly RerollBudget rerolls=new();
    readonly RankOptions settings=options??new();
    internal bool TryReroll(bool difficult)=>settings.Reroll && rerolls.TryUse(difficult);
    internal Decision ObserveLevel(int level)
    {
        var action=summit.Observe(level);
        return action==Decision.Finished && settings.ContinueAt20?Decision.Begin:action;
    }
    Summit summit=new();
    Briefing brief=new();
    Plan? plan;
    int attempts,selectionRetries,recoveries;
    bool playing,restoring,checkPrompt;
    readonly ConnectionWait wait=new();

    // ProcessTask tries the alternatives on one screenshot. Bypass two
    // unproductive JustReturn hops per action without changing global taskDelay.
    static readonly string[] Watch=["MMURankNetwork","MMURankTransit","MMURankVictory","MMURankDefeat",
        "MMURankPlayStrategy","MMURankPlaySquad","MMURankPlayReward","MMURankPlayQuestion","MMURankPlayCollapsed"];
    internal static JObject Command(string name,bool stockAdb=false)
    {
        if(stockAdb && name is "MMURankSeek" or "MMURankEnter" or "MMURankSyncPoll")name+="_Adb";
        if(stockAdb && name.StartsWith("MMURankPlay",StringComparison.Ordinal))
        {
            var action=name[11..];
            if(action is "Scroll" or "ToTop" || action.StartsWith("Move") || action.StartsWith("Face") || action.StartsWith("Position") ||
               action.StartsWith("Equip") || action.StartsWith("Sell") || action.StartsWith("Recall") || action.StartsWith("Retire"))
                name+="_Adb";
        }
        string[] tasks=name switch {
            "MMURankPlayCheckReplace"=>["MMURankPlayReplaceLeft","MMURankPlayExpand","MMURankPlayIdle"],
            "MMURankPlayRetryWave" or "MMURankPlayLostMatch"=>[name,"MMURankPlayIdle"],
            "MMURankPlayRollFast"=>[name,"MMURankPlayIdle"],
            // The shop may open by itself between seeing 展开 and trying
            // to press it. Let the next scan handle that frame without a tap.
            "MMURankPlayExpand" or "MMURankPlayCardAt0" or "MMURankPlayCardAt1" or "MMURankPlayCardAt2"
                =>[name,"MMURankPlayIdle"],
            "MMURankPlayFast"=>[..Watch,"MMURankPlayQuick","MMURankPlayQuickText","MMURankPlayIdle"],
            "MMURankPlayReturnFast"=>[..Watch,"MMURankPlayQuick","MMURankPlayQuickText",
                "MMURankPlayTitle0","MMURankPlayCalendar0","MMURankPlayTerminal0","MMURankPlayEvent0",
                "MMURankPlayLobby","MMURankPlayResume0","MMURankPlayResumeText","MMURankPlayCheckInBanner","MMURankPlayNotice","MMURankPlaySupply",
                "MMURankPlayDifficulty","MMURankPlayBriefing","MMURankPlayIdle"],
            "MMURankPlaySlow" or "MMURankPlayLook"=>[..Watch,"MMURankPlayShop","MMURankPlayReadyText","MMURankPlayIdle"],
            _ when name.StartsWith("MMURankPlayInspectCell")=>[name,"MMURankPlayIdle"],
            "MMURankPlayCloseDetail"=>[name,"MMURankPlayIdle"],
            _=>[name]
        };
        return new JObject{["task_names"]=new JArray(tasks)};
    }
    bool Queue(string name)
    {
        Current=append(player.Fast ? name switch {
            "MMURankPlayLook"=>"MMURankPlayFast",
            "MMURankPlayRollNow"=>"MMURankPlayRollFast",
            "MMURankPlayRecover"=>"MMURankPlayReturnFast",
            _=>name
        } : name);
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

    // MaaCore processes the task queue concurrently with recognition. Never
    // let a slow callback exhaust the queue before it has appended its result.
    // Hold has no touch action, recognition or successor. Do not replace
    // Current or restart a stopped run.
    internal void WithHold(Func<string> decide)
    {
        var gate=new object();
        bool done=false;
        int owner=Current;
        using var timer=new System.Threading.Timer(_=>{
            lock(gate)
            {
                if(done || Current!=owner || owner<=0)return;
                try
                {
                    if(running?.Invoke()!=false)append("MMURankPlayHold");
                }
                catch(Exception e){System.Diagnostics.Trace.WriteLine(e.Message);}
            }
        },null,680,System.Threading.Timeout.Infinite);
        try
        {
            var next=decide();
            lock(gate)
            {
                done=true;
                if(Current==owner && running?.Invoke()!=false)Next(next);
            }
        }
        finally {lock(gate)done=true;}
    }

    internal void Receive(AsstMsg code,AsstSubTaskMsg msg)
    {
        if(Current<=0 || msg.TaskId!=Current) return;
        if(code!=AsstMsg.SubTaskStart || msg.Details?["task"]?.Value<string>() is not string name ||
            !name.StartsWith("MMURank",StringComparison.Ordinal)) return;
        var result=msg.Details["result"] as JObject;
        if(name.StartsWith("MMURankPlay",StringComparison.Ordinal))
        {
            string step=name[11..];
            if(step.EndsWith("_Adb",StringComparison.Ordinal))step=step[..^4];
            if(step is "Look" or "Recover" or "RollFast") return;
            checkPrompt=false;
            if(step is "Quick" or "QuickText") WithHold(()=>{
                string next="";
                Inspect(frame=>next=player.Quick(frame));
                return next;
            });
            else if(step=="Decide") Inspect(frame=>Next(player.Decide(frame)));
            else if(step=="GearName")
                Inspect(frame=>Next(player.OnScreen(step,result,restoring,frame)));
            else if(player.Fast && step is "BoardName" or "NoBoard" or "UnitName" or "NoUnit" &&
                    (result?.Value<double?>("score")??0)<.88)
                Inspect(frame=>Next(player.OnScreen(step,result,restoring,frame)));
            else if(step=="Pick" && player.Fast) Inspect(frame=>Next(player.OnScreen(step,result,restoring,frame)));
            else if(step=="Lobby" || step=="Difficulty")
            {
                if(playing && player.SeenRound) Stop("找不到原局存档，已停止。");
                else {playing=restoring=false; Begin();}
            }
            else if(step=="Briefing")
            {
                if(summit.Selected==0 || playing && player.SeenRound) Stop("无法确认原局，保留当前页面。");
                else {selectionRetries=0;brief=new();restoring=false;Queue("MMURankBrief");}
            }
            else if(step=="RetryWaveOK")Next("Look");
            else if(step is "Prompt" or "LostMatchOK")
            {
                checkPrompt=false;
                Next("Recover");
            }
            else if(step=="Again") Next(restoring?"Recover":"Look");
            else Next(player.OnScreen(step,result,restoring));
            return;
        }
        if(name is "MMURankWaiting" or "MMURankSync" or "MMURankCollect" or "MMURankTransit" or "MMURankSettling")
        {
            if(!wait.Due(name,Environment.TickCount64)) { Queue(name+"Poll");return; }
            wait.Clear();
            if(++recoveries>3 || !restart()) {Stop("持续等待一分钟，无法重启所配置的客户端，已保留进度。");return;}
            log("持续等待连接超过一分钟，已请求 MAA 重启游戏并恢复存档。");
            restoring=true;
            player.Recover();
            Next("Recover");
            return;
        }
        if(!name.EndsWith("Poll",StringComparison.Ordinal)) wait.Clear();
        switch(name)
        {
            case "MMURankRead":
                Inspect(frame=>CheckLevel(player.Difficulty(frame)));
                break;
            case "MMURankBrief":
                Inspect(frame=>player.Observe(brief,frame));
                break;
            case "MMURankPlan":
                plan=brief.Decide(summit.Selected);
                if(summit.Selected is >=1 and <=4 && plan.Map.Length==0)plan=plan with {Map="m01"};
                log(plan.Summary);
                if(TryReroll(plan.Difficult))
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
                player.Begin(plan);
                Next("Open");
                break;
            case "MMURankNetwork":
                var message=result?.Value<string>("text")??"";
                if(playing && player.SeenRound &&
                    (message.Contains("战斗将重新进行") || message.Contains("当前网络连接中断")))
                {
                    if(++recoveries>3){Stop("战斗重连次数过多，保留存档。");break;}
                    player.Recover();
                    restoring=true;
                    bool retry=message.Contains("战斗将重新进行");
                    log(retry?"超时后重新进行当前波。":"连接已中断，返回活动页恢复当前存档。");
                    Next(retry?"RetryWave":"LostMatch");
                    break;
                }
                if(!checkPrompt) {checkPrompt=true; Queue("MMURankPlayRecover"); break;}
                checkPrompt=false;
                if(++recoveries>3){Stop("多次同步未能恢复，请检查网络。");break;}
                log($"检测到同步或超时弹窗，正在恢复当前会话（{recoveries}/3）。");
                restoring=true;
                player.Recover();
                Next("Prompt");
                break;
            case "MMURankVictory":
            case "MMURankDefeat":
                playing=checkPrompt=restoring=false;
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

    void Stop(string reason) {Current=0; log(reason);}
    void Next(string? step)
    {
        if(step==null) return;
        if(step=="") {Stop("未能确认下一步，保留当前进度。");return;}
        if(step=="Look" || step=="Recover")checkPrompt=false;
        if(step=="Look" || step=="Scroll" || step=="Choose" || step=="Start")restoring=false;
        Queue("MMURankPlay"+step);
    }

    void CheckLevel(int level)
    {
        switch(ObserveLevel(level))
        {
            case Decision.Seek:
                if(level==0) log("两个等级标识不一致，重新检查。");
                Queue("MMURankSeek");
                break;
            case Decision.Begin:
                if(!player.Ready()) {Current=0;break;}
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

// Measure uninterrupted positive readings. A long gap between two frames
// is not evidence that the client was waiting throughout the gap.
internal sealed class ConnectionWait
{
    long first,previous;
    string? signal;
    internal void Clear()=>signal=null;
    internal bool Due(string name,long ms)
    {
        if(signal!=name || ms-previous>12000 || ms<previous) first=ms;
        signal=name;
        previous=ms;
        return ms-first>=60000;
    }
}
