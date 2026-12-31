using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Windows.Controls;
using Maybe;
using static Maybe.Package;

static class RuntimeTest
{
    static void Check(bool value,string description)
    {
        if(!value) throw new InvalidDataException(description);
    }

    [STAThread]
    static void Main(string[] args)
    {
        string dir=AppContext.BaseDirectory;
        var store=new Store(Path.GetFullPath(args[0])){FromDisk=true};
        var catalog=store.Cached()!;
        string externals=Path.GetFullPath(args[1]);
        string version=args[2], scenario=args[3];
        // Run against a snapshot of an actual migrated installation. Do not
        // extract the packages or rewrite receipts, even if a file is missing.
        bool installed=scenario=="installed";
        if(installed) scenario="all";
        bool training=scenario is "both" or "training" or "all", strong=scenario is "both" or "stronghold" or "all";
        bool rank=scenario is "protocolrank" or "all";
        bool deep=scenario is "deeprecognition" or "all";
        var build=catalog.Runtimes!.Where(r=>r.Host.Version==version).MaxBy(r=>Version.Parse(r.Version))!;
        if(!installed)
        {
            store.ExtractRuntime(build,dir);
            var runtime=Directory.CreateDirectory(Path.Combine(dir,Folder,RuntimeStamp.Folder)).FullName;
            File.WriteAllBytes(Path.Combine(runtime,Marker),JsonSerializer.SerializeToUtf8Bytes(build.Stamp));
        }
        foreach(var e in catalog.Plugins)
        {
            var plugin=new Plugin(e,e.Latest,store);
            var host=plugin.Info.Hosts.Single(h=>h.Version==version);
            if(scenario is not ("all" or "damaged" or "unsupported" or "broken-runtime") && scenario!=e.Id &&
               !(scenario=="both" && e.Id is "training" or "stronghold")) continue;
            var target=Path.Combine(dir,Folder,e.Id);
            if(installed)
            {
                var live=plugin.GetReceipt(target);
                Check(live!=null && live==plugin.Registration(host,live.InstalledAt) &&
                    plugin.AssetIssue(target,version)==null,"migrated registration: "+e.Id);
                continue;
            }
            plugin.Extract(target,version);
            var receipt=plugin.Registration(host,DateTimeOffset.Now);
            if(scenario=="unsupported") receipt=receipt with {Runtime=new("999.0.0","future.api")};
            File.WriteAllBytes(Path.Combine(target,Marker),JsonSerializer.SerializeToUtf8Bytes(receipt));
            if(scenario=="damaged") File.AppendAllText(Path.Combine(target,Extension.Module(version)),"bad");
        }
        if(scenario=="broken-runtime") File.AppendAllText(Path.Combine(dir,Core),"broken");
        AssemblyLoadContext.Default.Resolving+=(context,name)=>{
            string file=Path.Combine(externals,name.Name+".dll");
            return File.Exists(file)?context.LoadFromAssemblyPath(file):null;
        };
        Directory.SetCurrentDirectory(dir);
        var maa=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(dir,Gui));
        RuntimeHelpers.RunModuleConstructor(maa.ManifestModule.ModuleHandle);
        var bridge=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Maybe.Bridge").GetType("Maybe.Bridge",true)!;
        var flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
        foreach(var (path,name) in new (string,string)[]{
            ("Views.UserControl.TaskQueue.UserDataUpdateTaskUserControl",".ctor"),
            ("ViewModels.UserControl.TaskQueue.UserDataUpdateTaskUserControlModel+ISerialize",".Serialize"),
            ("ViewModels.UI.ToolboxViewModel","OperBoxParse"),
            ("ViewModels.UI.ToolboxViewModel",".ctor"),
            ("ViewModels.UI.ToolboxViewModel","get_IsStrongholdProtocolBadgeMode"),
            ("ViewModels.UI.ToolboxViewModel","GetStrongholdProtocolTip"),
            ("Main.AsstProxy","AsstStrongholdProtocol"),
            ("Views.UserControl.TaskQueue.InfrastTaskUserControl",".ctor"),
            ("ViewModels.UserControl.TaskQueue.InfrastTaskUserControlModel+ISerialize",".Serialize"),
            ("ViewModels.UserControl.TaskQueue.OperProgressTaskUserControlModel","ProcOperProgressMsg")})
        {
            var type=maa.GetType("MaaWpfGui."+path,true)!;
            MethodBase method=name==".ctor"?type.GetConstructor(Type.EmptyTypes)!:
                type.GetMethods(flags).Single(m=>m.Name.EndsWith(name,StringComparison.Ordinal));
            RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }
        var panel=new StackPanel();
        var view=new UserControl{Content=panel};
        bridge.GetMethod("Attach")!.Invoke(null,[view]);
        Check(panel.Children.Count==(training?1:0),"panel registration");
        if(training)
        {
            Check(((Button)panel.Children[0]).Content.ToString()!.Contains("训练室"),"training button");
            var module=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Maybe.Training");
            var planner=module.GetType("TrainingPlanner.Planner",true)!;
            RuntimeHelpers.PrepareMethod(planner.GetMethod("Append")!.MethodHandle);
            var data=(System.Collections.IDictionary)planner.GetProperty("Units",flags)!.GetValue(null)!;
            Check(data.Count==408,"training data");
        }
        var update=new StackPanel();
        var box=new CheckBox();
        box.SetBinding(CheckBox.IsCheckedProperty,new System.Windows.Data.Binding("UpdateOperBox"));
        var group=new StackPanel();
        update.Children.Add(group);
        group.Children.Add(box);
        var userData=new UserControl{Content=update};
        var attach=bridge.GetMethod("AttachBox");
        if(attach!=null)
        {
            attach.Invoke(null,[userData]);
            attach.Invoke(null,[userData]);
        }
        Check(group.Children.Count==(deep?2:1),"deep panel registration");
        var app=new System.Windows.Application();
        RuntimeHelpers.RunClassConstructor(maa.GetType("MaaWpfGui.Helper.LocalizationHelper",true)!.TypeHandle);
        if(deep)
        {
            var section=(StackPanel)group.Children[1];
            Check(((TextBlock)section.Children[0]).Text=="深度干员识别" &&
                ((ListBox)section.Children[1]).Items.OfType<CheckBox>().Count()==5,"five checkboxes below OperBox");
            var plugin=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Maybe.DeepRecognition")
                .GetType("MaybeExtension.Plugin",true)!;
            foreach(var name in new[]{"QueueBox","ReadBox"})
                RuntimeHelpers.PrepareMethod(plugin.GetMethod(name)!.MethodHandle);
            RuntimeHelpers.PrepareMethod(bridge.GetMethod("QueueBox")!.MethodHandle);
            RuntimeHelpers.PrepareMethod(bridge.GetMethod("ReadBox")!.MethodHandle);

            // Exercise the patched constructor and its actual event wiring without
            // starting the host, the device or any user's update tasks.
            var control=(UserControl)Activator.CreateInstance(
                maa.GetType("MaaWpfGui.Views.UserControl.TaskQueue.UserDataUpdateTaskUserControl",true)!)!;
            var actual=(StackPanel)((StackPanel)control.Content).Children[0];
            Check(actual.Children[1] is StackPanel { Name:"DeepRecognitionOptions" },"installed constructor wiring");
            var dataType=bridge.GetMethod("ReadBox")!.GetParameters()[0].ParameterType;
            var parse=dataType.GetMethod("Parse",[typeof(string)])!;
            var data=parse.Invoke(null,["""{"done":true,"own_opers":[{"id":"sample","name":"test","level":42,"deepFields":2}]}"""]);
            var register=plugin.GetMethod("Register",flags)!;
            register.Invoke(null,[123,"probe",Enum.ToObject(register.GetParameters()[2].ParameterType,2)]);
            var reports=Path.Combine(dir,"DeepRecognition","reports");
            var read=bridge.GetMethod("ReadBox")!;
            read.Invoke(null,[data,false,123]);
            read.Invoke(null,[data,true,122]);
            Check(!Directory.Exists(reports),"ignore cached data and unrelated task");
            read.Invoke(null,[data,true,123]);
            using var report=JsonDocument.Parse(File.ReadAllBytes(Directory.GetFiles(reports,"*.json").Single()));
            var op=report.RootElement.GetProperty("operators")[0];
            Check(op.GetProperty("level").GetInt32()==42 && !op.TryGetProperty("potential",out _),"selective callback");
        }
        var modes=bridge.GetMethod("Modes")!;
        var itemType=modes.ReturnType.GetElementType()!;
        var array=Array.CreateInstance(itemType,2);
        array.SetValue(Activator.CreateInstance(itemType,"badge","Toolbox.MiniGame.StrongholdProtocol.Mode.Badge"),0);
        array.SetValue(Activator.CreateInstance(itemType,"score","Toolbox.MiniGame.StrongholdProtocol.Mode.Score"),1);
        var entries=(Array)modes.Invoke(null,[array])!;
        Check(entries.Length==2+(strong?1:0)+(rank?1:0),"mode list");
        Check(Equals(entries.GetValue(1),array.GetValue(1)),"score mode unchanged");
        var mode="badge_independent";
        var hint=bridge.GetMethod("Hint")!;
        foreach(var key in new[]{"badge","score"})
            Check((string)hint.Invoke(null,["original",key])! == "original","stock help unchanged");
        var help=(string)hint.Invoke(null,["original",mode])!;
        const string rankMode="mmu_protocol_rank";
        string rankHelp=(string)hint.Invoke(null,["original",rankMode])!;
        Check(rank ? rankHelp.Contains("解锁 20 级即停止") &&
            rankHelp.Contains("感谢 AlphaArk") && rankHelp.Contains("https://github.com/Archettto/alpha-ark") : rankHelp=="original","rank tip");
        Check(!(bool)bridge.GetMethod("IsBadge")!.Invoke(null,[false,rankMode])!,"rank never counts badges");
        if(rank)
        {
            var entry=entries.GetValue(entries.Length-1)!;
            Check(Equals(itemType.GetProperty("Value")!.GetValue(entry),rankMode),"rank key");
        }
        if(strong)
        {
            var listType=maa.GetType("MaaWpfGui.Utilities.ValueType.LocalizedObservableList`1",true)!.MakeGenericType(typeof(string));
            var list=Activator.CreateInstance(listType,[entries])!;
            listType.GetMethod("RefreshLocalization")!.Invoke(list,null);
            var items=(System.Collections.IList)listType.GetProperty("Items")!.GetValue(list)!;
            void Label(int i,string key,string display)
            {
                var item=items[i]!;
                Check(Equals(item.GetType().GetProperty("Value")!.GetValue(item),key) &&
                      Equals(item.GetType().GetProperty("Display")!.GetValue(item),display),display);
            }
            Label(0,"badge","刷角标（极速模拟）");
            Label(2,mode,"刷角标（独立模拟）");
            if(rank) Label(3,rankMode,"规程等级（解锁 20）");
            Check(help.Contains("回合数更少") && help.Contains("先刷完极速模拟") &&
                  help.Contains("再用独立模拟") && help.Contains("只累计胜局"),"independent help");
        }
        else Check(help=="original" && Equals(entries.GetValue(0),array.GetValue(0)),"stock fallback");
        app.Shutdown();
        var isBadge=(bool)bridge.GetMethod("IsBadge")!.Invoke(null,[false,mode])!;
        Check(isBadge==strong,"badge flag");
        object?[] selected=[mode];
        var result=bridge.GetMethod("Profile")!.Invoke(null,selected);
        Check(strong?result?.ToString()=="maamaybeuseless/stronghold/Independent" && (string)selected[0]! =="badge":result==null,"profile");
        object?[] stock=["score"];
        result=bridge.GetMethod("Profile")!.Invoke(null,stock);
        Check((string)stock[0]! =="score" && (!strong?result==null:result?.ToString()=="maamaybeuseless/stronghold/Original"),"original profile");
        Console.WriteLine($"OK {version} {args[3]} · {entries.Length} modes, {panel.Children.Count} infrast panel(s), deep={deep}");
    }
}
