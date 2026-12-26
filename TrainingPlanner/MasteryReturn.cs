using System.Buffers;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using MaaWpfGui.Constants.Enums;
using MaaWpfGui.Main;
using MaaWpfGui.Models;
using Newtonsoft.Json.Linq;

namespace TrainingPlanner;

// Each task ID owns one short-lived reference to the trainee and skill that MAA selected.
// The task graph drives navigation. Only a verified return to the skill list needs a click.
internal sealed class MasteryReturn
{
    [DllImport("MaaCore.dll", ExactSpelling=true)]
    private static extern byte AsstLoadResource([MarshalAs(UnmanagedType.LPUTF8Str)] string directory);
    [DllImport("MaaCore.dll", ExactSpelling=true)]
    internal static extern int AsstAsyncClick(nint handle, int x, int y, byte block);
    private static readonly MethodInfo? Handle=typeof(AsstProxy).GetMethod("GetHandle",
        BindingFlags.Instance|BindingFlags.NonPublic, Type.EmptyTypes);

    internal static bool Load(string directory) =>
        Handle?.ReturnType==typeof(nint) &&
        File.Exists(Path.Combine(directory,"resource","tasks","MMUTrainingReturn.json")) &&
        AsstLoadResource(directory)!=0;

    internal static bool Enable(AsstProxy proxy)
    {
        try
        {
            return !proxy.AsstRunning() &&
                Load(Path.Combine(AppContext.BaseDirectory,"maamaybeuseless","training","Recovery"));
        }
        catch(Exception) { return false; }
    }

    private sealed record Choice(int Skill, int X, int Y, byte[] Portrait, byte[] Icon, byte[] Button);
    private Choice? choice;
    private bool returning;

    private static byte[] Crop(byte[] pixels,int x,int y,int width,int height)
    {
        var result=new byte[width*height*3];
        for(int row=0;row<height;row++)
            Buffer.BlockCopy(pixels,((row+y)*1280+x)*3,result,row*width*3,width*3);
        return result;
    }

    private static bool Same(byte[] first,byte[] second)
    {
        long delta=0;
        for(int i=0;i<first.Length;i++) delta+=Math.Abs(first[i]-second[i]);
        return delta < first.Length*12L;
    }

    private static Choice Snapshot(byte[] image,int skill,int x,int y) =>
        new(skill,x,y,Crop(image,125,145,172,156),
            Crop(image,498,111+(skill-1)*210,84,70),Crop(image,x-32,y-26,64,52));

    internal void Receive(AsstProxy proxy,AsstMsg type,AsstSubTaskMsg msg,Action<string> log)
    {
        Observe(type,msg,()=>proxy.AsstGetImageBgrData(),(x,y)=>
            proxy.AsstRunning() && Handle?.Invoke(proxy,null) is nint handle && handle!=0 &&
            AsstAsyncClick(handle,x,y,0)>0,log);
    }

    internal void Observe(AsstMsg type,AsstSubTaskMsg msg,Func<byte[]?> rentFrame,
                          Func<int,int,bool> click,Action<string> log)
    {
        if(msg.What is "MaterialSynthesisFailed" or "OperProgressDetail" or "OperProgressSummary")
        {
            returning=false;
            choice=null;
            return;
        }
        if(type!=AsstMsg.SubTaskStart || msg.Details?["task"]?.Value<string>() is not string task) return;
        var name=task[(task.LastIndexOf('@')+1)..];
        var skill=name switch { "MasterySelectSkill1"=>1,"MasterySelectSkill2"=>2,"MasterySelectSkill3"=>3,_=>0 };
        // The native mastery task enters this node only after the workshop succeeds.
        if(name=="ReturnToMasteryPage") { returning=choice!=null; return; }
        if(name=="InfrastTrainingConfirm") choice=null;
        if(name is "MasteryPage" or "InfrastTrainingConfirm") returning=false;
        if(skill==0 && (name!="MMUTrainingChoose" || !returning)) return;
        returning=false; // Never click twice for the same workshop completion.
        if(skill!=0) choice=null;
        var frame=rentFrame();
        if(frame==null) return;
        try
        {
            if(frame.Length<1280*720*3) return;
            if(skill!=0)
            {
                if(msg.Details["result"]?["rect"] is not JArray {Count:4} rect) return;
                int x=(int)rect[0]+(int)rect[2]/2,y=(int)rect[1]+(int)rect[3]/2;
                if(x<344 || x>475 || Math.Abs(y-(237+210*(skill-1)))>48) return;
                choice=Snapshot(frame,skill,x,y);
            }
            else if(choice is {} prior)
            {
                var seen=Snapshot(frame,prior.Skill,prior.X,prior.Y);
                if(!Same(prior.Portrait,seen.Portrait) || !Same(prior.Icon,seen.Icon) ||
                   !Same(prior.Button,seen.Button) || !click(prior.X,prior.Y))
                {
                    choice=null;
                    log("无法核对原干员、技能或可训练状态，已停止本次续训。");
                    return;
                }
                log($"已核对原干员和第 {prior.Skill} 技能，继续检查专精材料。");
            }
        }
        finally { ArrayPool<byte>.Shared.Return(frame); }
    }
}
