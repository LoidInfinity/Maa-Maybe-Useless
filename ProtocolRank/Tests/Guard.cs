using System.Diagnostics;
using System.IO;
using ProtocolRank;

internal static class Guard
{
    // Run only the tiny local stdin reader below. No driver, game or network.
    internal static void Check(string folder,Action<bool,string> check)
    {
        check(File.ReadLines(Path.Combine(folder,"Engine.py")).First()=="# MMU lifetime test only","test stub");
        using var cancel=new CancellationTokenSource();
        string python=Path.Combine(folder,"runtime","python","python.exe");
        var trace=Path.Combine(folder,"testlog",Guid.NewGuid().ToString("N"));
        var plan=new Plan(true,"m06","band_bonus","","假想敌：械","飞行、致命",false,"");
        void Message(string _) {}
        using var worker=new Pilot(folder,"127.0.0.1:16384",python,()=>!cancel.IsCancellationRequested,Message,trace);
        using var invalid=new Pilot(folder,"192.0.2.1:5555",python,()=>true,Message,trace);
        check(!invalid.Ready(),"reject non-local device");
        check(worker.Ready(),"qa player ready");
        check(worker.Start(plan),"start player");
        check(!worker.Start(plan),"no duplicate players");
        var idFile=Path.Combine(trace,"test.pid");
        check(SpinWait.SpinUntil(()=>File.Exists(idFile),5000),"qa player boot");
        using var child=Process.GetProcessById(int.Parse(File.ReadAllText(idFile)));
        check(worker.Poll()==null,"running");
        cancel.Cancel();
        check(child.WaitForExit(2500),"worker stopped with task");
        check(!worker.Start(plan),"no restart after cancellation");

        using var live=new Pilot(folder,"127.0.0.1:16384",python,()=>true,Message,trace);
        File.Delete(idFile);
        check(live.Start(plan) && SpinWait.SpinUntil(()=>File.Exists(idFile),5000),"stalled worker boot");
        using var stopped=Process.GetProcessById(int.Parse(File.ReadAllText(idFile)));
        string state=Path.Combine(Directory.CreateDirectory(Path.Combine(trace,"debug")).FullName,"ai_memory_state.json");
        File.WriteAllText(state,"""{"ocr":{"round":6},"match":{"strategy_id":"band_amiya","map_id":"m06","map_locked":true}}""");
        check(live.Poll()==null && live.SawRound,"observed actual round");
        check(live.PollAt(DateTime.Now.AddMinutes(6))==Pilot.LostFrames &&
            stopped.WaitForExit(1500),"no frames closes the old reader before recovery");
        check(File.ReadLines(Path.Combine(folder,"Recovery.py")).First()=="# MMU recovery test only","no real recovery");
        check(live.Recover() && SpinWait.SpinUntil(()=>live.Poll()==13,5000),"recovered same screen");
        File.Delete(idFile);
        check(live.Start(plan) && SpinWait.SpinUntil(()=>File.Exists(idFile),5000) &&
            File.ReadAllText(Path.Combine(trace,"strategy"))=="band_amiya","same strategy after recovery");
        check(File.ReadAllText(Path.Combine(trace,"map"))=="m06","reuse map after recovery");
        check(live.Recover() && SpinWait.SpinUntil(()=>live.Poll()==13,5000),"second passive screen check");
        File.Delete(idFile);
        var fresh=plan with { };
        check(live.Start(fresh) && SpinWait.SpinUntil(()=>File.Exists(idFile),5000) &&
            File.ReadAllText(Path.Combine(trace,"strategy"))=="band_bonus","no previous strategy on fresh attempt");
        check(File.ReadAllText(Path.Combine(trace,"map"))=="","no previous map on fresh attempt");
        File.WriteAllText(state,"""{"ocr":{"round":4},"match":{"map_id":"m03","map_locked":true}}""");
        check(live.Poll()==null && live.SawRound,"different terrain");
        check(live.Recover() && SpinWait.SpinUntil(()=>live.Poll()==13,5000),"recheck different terrain");
        File.Delete(idFile);
        check(live.Start(fresh) && SpinWait.SpinUntil(()=>File.Exists(idFile),5000) &&
            File.ReadAllText(Path.Combine(trace,"map"))=="","do not reuse conflicting map");
    }
}
