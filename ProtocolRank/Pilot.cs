using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ProtocolRank;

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

// The visual player has exclusive input from Ready to the one-game report.
// Stopping MAA also stops the worker. Its stdin pipe closes if the GUI crashes.
internal sealed class Pilot(string folder, string address, string adb, Func<bool> running, Action<string> log, string? workingDirectory=null) : IDisposable
{
    readonly object gate=new();
    readonly string trace=workingDirectory ?? Path.Combine(AppContext.BaseDirectory,"debug","MMU-ProtocolRank");
    string Python=>Path.Combine(folder,"runtime","python","python.exe");
    Process? worker;
    int lastRound;
    Plan? activePlan;
    string? activeStrategy,activeMap;
    internal bool SawRound => lastRound>0;
    internal const int LostFrames = -2;

    // The solver seeds a dummy round 1 before the strategy picker. It cannot
    // distinguish an actual game from a disconnected pre-battle briefing.
    internal static bool InMatch(int round,string? phase) =>
        round>1 || (round==1 && (phase=="发现休整期" ||
        phase?.StartsWith("AlphaArk",StringComparison.Ordinal)==true));
    DateTime roundSince;
    // The battle and loading screens can legitimately be idle for minutes.
    // Stop before retrying UI input indefinitely or moving on to the next match.
    internal static bool Stalled(DateTime now,DateTime roundStart,DateTime lastUpdate,int round) =>
        now-lastUpdate>TimeSpan.FromMinutes(5) ||
        // The hidden encounter can run for several minutes after an
        // unusually long deployment. The frame heartbeat still applies.
        now-roundStart>TimeSpan.FromMinutes(round switch {0=>6,15=>25,_=>15});
    bool disposed;

    internal bool Ready()
    {
        if(!Regex.IsMatch(address,@"^(?:127\.0\.0\.1:[1-9]\d{1,4}|emulator-\d{4,5})$") || !File.Exists(adb))
        {
            log("请在 MAA 中连接本机模拟器，并确认 ADB 路径有效。");
            return false;
        }
        if(!File.Exists(Python) || !File.Exists(Path.Combine(folder,"Engine.py")) ||
           !File.Exists(Path.Combine(folder,"stronghold_maa","run_live.py")) ||
           !File.Exists(Path.Combine(folder,"stronghold_rl_ai","data","strategy_portraits_v2.npz")))
        {
            log("缺少单局决策程序，请在 MMU 中检查规程等级插件。");
            return false;
        }
        return true;
    }

    bool restoring;
    internal bool Start(Plan plan) => Spawn(plan);
    internal bool Recover() => Spawn(null);

    internal bool RestartIfPending() => Spawn(null,true);

    bool Spawn(Plan? plan,bool pending=false)
    {
        lock(gate)
        {
            if(disposed || !running()) return false;
            if(plan==null)
            {
                // The worker must release input before the synchronisation route owns it.
                Terminate();
                if(!File.Exists(Path.Combine(folder,"Recovery.py")) ||
                   !File.Exists(Path.Combine(folder,"Markers.npz"))) return false;
            }
            if(worker!=null || !Ready()) return false;
            bool same=restoring && plan!=null && ReferenceEquals(plan,activePlan) && SawRound;
            restoring=plan==null;
            if(!restoring && !same)
            {
                activePlan=plan;
                activeStrategy=activeMap=null;
            }
            Directory.CreateDirectory(trace);
            var info=new ProcessStartInfo(Python) {
                WorkingDirectory=trace, UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true
            };
            foreach(var arg in new[]{"-B","-u","-X","utf8",Path.Combine(folder,restoring ? "Recovery.py" : "Engine.py"),
                "--owned","--address",address})
                info.ArgumentList.Add(arg);
            if(pending) info.ArgumentList.Add("--pending-minute");
            if(plan!=null)
                foreach(var arg in new[]{"--bans",plan.Banned,"--strategy",activeStrategy ?? plan.Strategy,
                    "--boss",plan.Boss,"--effects",plan.Effects})
                    info.ArgumentList.Add(arg);
            if(same && activeMap!=null)
            {
                info.ArgumentList.Add("--resume-map");
                info.ArgumentList.Add(activeMap);
            }
            info.Environment["STRONGHOLD_TEST_RUNTIME"]=trace;
            info.Environment["STRONGHOLD_ADB_PATH"]=adb;
            info.Environment["MMU_MATCH_LOG"]=Path.Combine(trace,restoring ? "recovery.log" : "match.log");
            info.Environment["PATH"]=Path.GetDirectoryName(adb)+";"+info.Environment["PATH"];
            if(!restoring) lastRound=0;
            worker=Process.Start(info);
            if(worker==null) return false;
            roundSince=worker.StartTime;
            _=Watch(worker);
            return true;
        }
    }

    async Task Watch(Process active)
    {
        while(true)
        {
            await Task.Delay(300).ConfigureAwait(false);
            lock(gate)
            {
                if(active!=worker || active.HasExited) return;
                try { if(running() && DateTime.Now-active.StartTime<TimeSpan.FromHours(3)) continue; }
                catch { /* GUI shutting down */ }
                Terminate();
                return;
            }
        }
    }

    internal int? Poll()=>PollAt(DateTime.Now);

    internal int? PollAt(DateTime now)
    {
        lock(gate)
        {
            if(worker==null) return -1;
            if(worker.HasExited)
            {
                int code=worker.ExitCode;
                worker.Dispose();
                worker=null;
                return code;
            }
            if(restoring)
            {
                if(DateTime.Now-worker.StartTime<TimeSpan.FromMinutes(8)) return null;
                Terminate();
                return -1;
            }
            try
            {
                var path=Path.Combine(trace,"debug","ai_memory_state.json");
                var updated=File.GetLastWriteTime(path);
                if(Stalled(now,roundSince,updated<worker.StartTime?worker.StartTime:updated,lastRound))
                {
                    bool lost=SawRound && now-updated>TimeSpan.FromMinutes(5);
                    log(lost ? "单局识别已超过五分钟没有更新，停止旧的截图进程。" : "长时间未能确认对局进度，已停止触控。");
                    Terminate(lost);
                    return lost ? LostFrames : -1;
                }
                if(updated<worker.StartTime)
                {
                    var output=new FileInfo(Path.Combine(trace,"match.log"));
                    if(DateTime.Now-worker.StartTime>TimeSpan.FromSeconds(40) &&
                       (!output.Exists || output.LastWriteTime<worker.StartTime || output.Length==0))
                    {
                        log("单局程序启动超时，已停止。");
                        Terminate();
                        return -1;
                    }
                    return null;
                }
                using var data=JsonDocument.Parse(File.ReadAllBytes(path));
                if(data.RootElement.TryGetProperty("ocr",out var stats) && stats.ValueKind==JsonValueKind.Object &&
                   stats.TryGetProperty("round",out var round) && round.ValueKind==JsonValueKind.Number &&
                   round.TryGetInt32(out int n) && n is >=1 and <=15 && n>=lastRound &&
                   InMatch(n,data.RootElement.TryGetProperty("phase",out var phase) &&
                       phase.ValueKind==JsonValueKind.String ? phase.GetString() : null))
                {
                    if(data.RootElement.TryGetProperty("match",out var match) &&
                       match.ValueKind==JsonValueKind.Object)
                    {
                        // A full board can obscure terrain after reconnecting. Only reuse
                        // a locked in-game map corroborated by this exact game's preview.
                        if(match.TryGetProperty("map_locked",out var locked) && locked.ValueKind==JsonValueKind.True &&
                           match.TryGetProperty("map_id",out var mid) && mid.ValueKind==JsonValueKind.String)
                            activeMap=mid.GetString() is string map && map==activePlan?.Map &&
                                Regex.IsMatch(map,"^m[0-9]{2}$") ? map : null;
                        if(match.TryGetProperty("strategy_id",out var sid) && sid.ValueKind==JsonValueKind.String &&
                           sid.GetString() is string id && Regex.IsMatch(id,@"^band_[a-z0-9_]{1,48}$"))
                            activeStrategy=id;
                    }
                    if(n==lastRound) return null;
                    lastRound=n;
                    roundSince=now;
                    string hp=stats.TryGetProperty("hp",out var life) && life.ValueKind==JsonValueKind.Number
                        ? $"，剩余生命 {life}" : "";
                    log($"第 {n} 回合{hp}。");
                }
            }
            catch(IOException) {}
            catch(JsonException) {}
            return null;
        }
    }

    void Terminate(bool lostFrames=false)
    {
        if(worker==null) return;
        try
        {
            // Closing stdin first can orphan a hung adb screencap child.
            if(lostFrames && !worker.HasExited)
            {
                worker.Kill(entireProcessTree:true);
                worker.WaitForExit(1500);
                return;
            }
            worker.StandardInput.Close();
            if(!worker.WaitForExit(500)) worker.Kill();
        }
        catch(InvalidOperationException) {}
        finally {worker.Dispose();worker=null;}
    }

    public void Dispose()
    {
        lock(gate)
        {
            disposed=true;
            Terminate();
        }
    }
}
