using System.Buffers;
using MaaWpfGui.Main;
using MaaWpfGui.Models;
using Newtonsoft.Json.Linq;
using TrainingPlanner;

internal static class ReturnChecks
{
    public static void Run(Action<bool,string> check)
    {
        for (var skill=1;skill<=3;skill++)
        {
            var recovery=new MasteryReturn();
            int x=408, y=238+(skill-1)*210, clicks=0;
            string changed="";
            byte[] Frame()
            {
                var data=ArrayPool<byte>.Shared.Rent(1280*720*3);
                Array.Clear(data);
                void Paint(int left,int top,int width,int height)
                {
                    for(int row=top;row<top+height;row++)
                        Array.Fill(data,(byte)255,(row*1280+left)*3,width*3);
                }
                if(changed=="trainee") Paint(150,170,100,90);
                if(changed=="icon") Paint(500,y-120,72,62);
                if(changed=="button") Paint(x-22,y-20,44,40);
                return data;
            }
            void Task(string task,string what="")
            {
                var msg=new JObject {
                    ["what"]=what,
                    ["details"]=new JObject { ["task"]=task,
                        ["result"]=new JObject {["rect"]=new JArray(x-46,y-42,93,85)} }
                }.ToObject<AsstSubTaskMsg>()!;
                recovery.Observe(AsstMsg.SubTaskStart,msg,Frame,(a,b)=>{
                    if(a!=x || b!=y) throw new InvalidOperationException("Wrong skill");
                    clicks++;
                    return true;
                },_=>{});
            }
            void Select()=>Task($"OperProgress@MasterySelectSkill{skill}");
            void Return()=>Task("ReturnToMasteryPage");
            void Choose()=>Task("MMUTrainingChoose");

            Return(); Choose();
            Select(); Task("MasteryPage"); Choose();
            Return(); Task("MasteryPage"); Choose();
            Return(); Task("","MaterialSynthesisFailed"); Choose();
            check(clicks==0,$"skill {skill} ignores unrelated, direct, failed or untracked returns");
            foreach(var part in new[]{"trainee","icon","button"})
            {
                Select(); Return();
                changed=part;
                Choose();
                changed="";
                Choose();
                check(clicks==0,$"skill {skill} stops on changed {part}");
            }
            Select(); Return(); Choose(); Choose();
            check(clicks==1,$"skill {skill} selected exactly once");
            Task("MasteryPage"); Return(); Choose();
            check(clicks==2,$"skill {skill} can recover a second missing material");
            Task("InfrastTrainingConfirm"); Return(); Choose();
            check(clicks==2,$"skill {skill} clears selection on confirmation");
            Select(); Task("","OperProgressDetail"); Return(); Choose();
            check(clicks==2,$"skill {skill} does not carry over to another trainee");
        }
    }
}
