using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MaaWpfGui.Main;
using AsstSubTaskMsg=MaaWpfGui.Models.AsstSubTaskMsg;
using MaaWpfGui.Models.AsstTasks;
using Newtonsoft.Json.Linq;
using TrainingPlanner;

static class Smoke
{
    static void Check(bool ok,string what)
    {
        if(!ok) throw new InvalidOperationException(what);
        Console.WriteLine("OK " + what);
    }
    static void RequireInvalid(QueueFile q)
    {
        try { q.Validate(); throw new Exception("Validation accepted a bad entry"); }
        catch (InvalidDataException){ Console.WriteLine("OK invalid row rejected"); }
    }
    [STAThread]
    static void Main(string[] args)
    {
        var external=Path.GetFullPath(args[0]);
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        AssemblyLoadContext.Default.Resolving += (context,name) => {
            var file=Path.Combine(external,name.Name+".dll");
            return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
        };
        var app=new Application();
        var theme=new HandyControl.Themes.ThemeResources();
        bool dark=args.Contains("--dark");
        theme.BeginInit();
        theme.RequestedTheme=dark?HandyControl.Themes.ApplicationTheme.Dark:HandyControl.Themes.ApplicationTheme.Light;
        theme.EndInit();
        app.Resources.MergedDictionaries.Add(theme);
        app.Resources.MergedDictionaries.Add(new HandyControl.Themes.Theme());
        Console.WriteLine($"theme {app.TryFindResource("PrimaryBrush")} {app.TryFindResource("ButtonPrimary")} {app.TryFindResource(typeof(Button))}");
        var maa=typeof(AsstProxy).Assembly;
        RuntimeHelpers.RunModuleConstructor(maa.ManifestModule.ModuleHandle);
        const string queue="MaaWpfGui.ViewModels.UserControl.TaskQueue.";
        var ser=maa.GetType(queue+"InfrastTaskUserControlModel+ISerialize",true)!;
        var method=ser.GetMethods(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).Single(x=>x.Name.EndsWith(".Serialize"));
        RuntimeHelpers.PrepareMethod(method.MethodHandle);
        RuntimeHelpers.PrepareMethod(maa.GetType(queue+"OperProgressTaskUserControlModel",true)!
            .GetMethod("ProcOperProgressMsg",BindingFlags.NonPublic|BindingFlags.Instance)!.MethodHandle);
        RuntimeHelpers.PrepareMethod(typeof(Planner).GetMethod(nameof(Planner.Append))!.MethodHandle);
        Check(true,"installed MAA serializer, callback and planner JIT");
        ReturnChecks.Run(Check);
        string profile="测试/配置";
        string path=Planner.PathFor(profile);
        var units=Planner.Units.Values.ToArray();
        Check(path!=Planner.PathFor(profile+"2"),"profiles isolated");
        var wis=units.Single(u=>u.Name=="维什戴尔");
        var nymph=units.Single(u=>u.Name=="妮芙");
        var a=new Entry(wis.Id,3,3);
        var b=new Entry(nymph.Id,2,2);
        RequireInvalid(new(){Entries=[a,a]});
        RequireInvalid(new(){Entries=[new(nymph.Id,4,3)]});
        var plan=new QueueFile {Entries=[a,b]};
        plan.Save(path);
        Check(QueueFile.Read(path).Entries.SequenceEqual(plan.Entries),"saved + reopened in order");
        List<AsstBaseTask> calls=[];
        (bool,int) Append(AsstProxy.TaskType kind,AsstBaseTask task)
        {
            calls.Add(task);
            return (true,calls.Count);
        }
        var infrast=new AsstInfrastTask { ContinueTraining=true, Facilitys=["Training"] };
        var disabled=Planner.Submit(path,infrast,Append,Console.WriteLine);
        Check(disabled.Item1==true && disabled.Item2.SequenceEqual([1]) && infrast.ContinueTraining,"disabled leaves original behavior");
        var advanced=new StackPanel();
        var group=new StackPanel();
        group.Children.Add(advanced);
        var anchor=new CheckBox { Content="训练完成后继续尝试专精当前技能",Margin=new Thickness(0,10,0,10) };
        anchor.SetBinding(CheckBox.IsCheckedProperty,"ContinueTraining");
        advanced.Children.Add(anchor);
        Planner.AttachSynthesis(group,()=>profile);
        Planner.AttachSynthesis(group,()=>profile);
        var toggle=(CheckBox)advanced.Children[1];
        Check(advanced.Children.Count==2 && toggle.Name=="MaybeTrainingSynthesis" && toggle.Margin==anchor.Margin,
              "synthesis inserted once after ContinueTraining");
        Check(!QueueFile.Read(path).AutoSynthesis,"synthesis off by default");
        toggle.IsChecked=true;
        Check(QueueFile.Read(path).AutoSynthesis && !QueueFile.Read(path).Enabled &&
              QueueFile.Read(path).Entries.SequenceEqual(plan.Entries),"toggle saves without editing the queue");
        profile+="2";
        toggle.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Check(toggle.IsChecked==false && !File.Exists(Planner.PathFor(profile)),"profile switch does not write");
        profile=profile[..^1];
        toggle.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Check(toggle.IsChecked==true,"profile restored");
        List<AsstBaseTask> additional=[];
        (bool,int) Capture(AsstProxy.TaskType kind,AsstBaseTask task)
        {
            additional.Add(task);
            return (true,100+additional.Count);
        }
        Planner.Submit(path,infrast,Capture,Console.WriteLine,loadRecovery:()=>false);
        Check(additional.Last().Serialize().Params["maybe_training_synthesis"]==null &&
              QueueFile.Read(path).AutoSynthesis,"missing recovery disables synthesis for this run only");
        Planner.Submit(path,infrast,Capture,Console.WriteLine,loadRecovery:()=>true);
        var normal=additional.Last().Serialize().Params;
        Check((bool)normal["maybe_training_synthesis"]! && (bool)normal["continue_training"]!,
              "original continuation receives opt-in");
        normal.Remove("maybe_training_synthesis");
        Check(JToken.DeepEquals(normal,infrast.Serialize().Params),"all other infrastructure settings unchanged");
        foreach(var ignored in new[]{new AsstInfrastTask { ContinueTraining=true,Facilitys=["Dorm"] },
                                    new AsstInfrastTask { ContinueTraining=false,Facilitys=["Training"] }})
        {
            Planner.Submit(path,ignored,Capture,Console.WriteLine);
            Check(ReferenceEquals(ignored,additional.Last()),"no synthesis without active continuation");
        }
        toggle.IsChecked=false;
        plan.Enabled=true;
        plan.Save(path);
        var active=Planner.Submit(path,infrast,Append,Console.WriteLine);
        Check(active.Item1==true && active.Item2.SequenceEqual([2,3]) && !infrast.ContinueTraining,"double training prevented and IDs registered");
        var json=calls.Last().Serialize().Params;
        Check(JToken.DeepEquals(json,JObject.Parse("""{"maybe_training_synthesis":false,"plans":[{"name":"维什戴尔","role":"Sniper","skill_mastery":[0,0,3]},{"name":"妮芙","role":"Caster","skill_mastery":[0,2,0]}]}""")),"exact mastery-only payload");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"sample.json"),json.ToString());
        var duplicate=new AsstInfrastTask { ContinueTraining=true, Facilitys=["Training"] };
        var second=Planner.Submit(path,duplicate,Append,Console.WriteLine,active.Item2);
        Check(second.Item2.SequenceEqual([4]) && !duplicate.ContinueTraining && calls.Count==4,
            "multiple infrastructure rows enqueue training only once");
        var off=Planner.Submit(path,new AsstInfrastTask(),Append,Console.WriteLine);
        Check(off.Item2.SequenceEqual([5]) && calls.Count==5,"unchecked training facility skips plan");
        toggle.IsChecked=true;
        var activated=new AsstInfrastTask { ContinueTraining=true,Facilitys=["Training"] };
        Planner.Submit(path,activated,Capture,Console.WriteLine);
        Check(!activated.ContinueTraining && additional[^2].Serialize().Params["maybe_training_synthesis"]==null &&
            (bool)additional.Last().Serialize().Params["maybe_training_synthesis"]!,"only plan receives synthesis");
        var batch=new Batch(path,plan.Entries);
        JObject Result(string name,string role,string detail,int[] levels,string status="Success") => new() {
            ["role"]=role,["name"]=name,["result_detail"]=detail,["result"]=status,["skill_mastery"]=new JArray(levels) };
        Check(batch.Accept(Result(wis.Name,"Medic","AlreadySatisfied",[0,0,3]))==null &&
              batch.Accept(Result(wis.Name,wis.Role,"AlreadySatisfied",[0,3,0]))==null,"wrong role or skill ignored");
        batch.Accept(Result(wis.Name,wis.Role,"AlreadySatisfied",[0,0,3]));
        batch.Accept(Result(nymph.Name,nymph.Role,"PrerequisiteTraining",[0,1,0]));
        var live=QueueFile.Read(path);
        Check(live.AutoSynthesis,"result callback preserves current toggle");
        Check(live.Entries[0].Done && !live.Entries[1].Done && live.Entries[1].Status.Contains("开训"),"training is not completed early");
        Planner.Submit(path,infrast,Append,Console.WriteLine);
        Check(((AsstOperProgressTask)calls.Last()).Plans.Single().Name==nymph.Name,"confirmed targets skipped");
        foreach (string reason in new[]{"TrainingRoomBusy","FormulaLocked","ResourceInsufficient","RecognitionFailed","Completed"})
        {
            var next=new Batch(path,[b]);
            next.Accept(Result(nymph.Name,nymph.Role,reason,[0,2,0],reason=="Completed"?"Success":"Failed"));
            var row=QueueFile.Read(path).Entries[1];
            Check(!row.Done && row.Status!=live.Entries[1].Status,reason+" retained");
        }
        int skills=0;
        HashSet<string> products=[];
        foreach(var op in units)
        for(int i=1;i<=op.Skills.Length;i++)
        {
            ++skills;
            var row=new Entry(op.Id,i,3);
            var basic=Estimate.Calculate(row,0,new());
            var enough=Estimate.Calculate(row,0,basic.Required);
            var craft=Estimate.Calculate(row,0,basic.Missing);
            if(!basic.Required.ContainsKey("3303") || enough.Craft.Count!=0 || enough.Missing.Count!=0 ||
                craft.Missing.Count!=0 || !craft.Craft.SequenceEqual(basic.Craft)) throw new Exception(row.Label);
            products.UnionWith(basic.Craft.Keys);
        }
        Check(skills==958 && products.Count==41,"958 skills and 41 recipes with empty, stocked and craftable inventories");
        var amiya=new Entry(units.Single(x=>x.Name=="阿米娅" && x.Role=="Caster").Id,1,1);
        var books=Estimate.Calculate(amiya,0,new(){["30053"]=5,["30074"]=3,["3303"]=3,["3302"]=2,["3301"]=11});
        Check(books.Missing.Count==1 && books.Missing["3301"]==1 && books.Craft["3302"]==4,"recursive synthesis");
        var fee=Estimate.Calculate(new(units.Single(x=>x.Name=="协律").Id,1,1),0,
            new(){["30013"]=5,["30012"]=5,["30033"]=2,["31073"]=1,["3303"]=2,["4001"]=499});
        Check(fee.Fee==500 && fee.Missing["4001"]==1 && fee.Craft["30013"]==1,"shared materials and fee");
        var depot=Path.Combine(AppContext.BaseDirectory,"mock-depot.json");
        File.WriteAllText(depot,"""{"done":true,"data":{"3301":-1}}""");
        Check(Estimate.Preview(amiya,0,depot).Contains("暂无完整仓库"),"invalid depot ignored");
        File.WriteAllText(depot,"""{"done":true,"data":{"3301":11}}""");
        Check(Estimate.Preview(amiya,0,depot).Contains("仍需补充"),"inventory estimate");
        var edit=new Editor(profile);
        var t=typeof(Editor);
        void Call(string method,params object[] args)=>t.GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(edit,args);
        T Field<T>(string name)=>(T)t.GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(edit)!;
        Call("Move",1);
        Check(Field<QueueFile>("plan").Entries[0].OperatorId==nymph.Id,"WPF reorder");
        Field<ComboBox>("goal").SelectedIndex=1;
        Call("Change");
        Check(Field<QueueFile>("plan").Entries.Count==2 && Field<QueueFile>("plan").Entries[1].Target==2,"WPF update by operator + skill");
        Field<TextBlock>("preview").Text=Estimate.Preview(new(wis.Id,3,2),0,Path.Combine(AppContext.BaseDirectory,"no-snapshot"));
        var root=(FrameworkElement)edit.Content;
        edit.Measure(new Size(810,720)); edit.Arrange(new Rect(0,0,810,720)); edit.UpdateLayout();
        root.Measure(new Size(766,659));
        root.Arrange(new Rect(0,0,766,659));
        root.UpdateLayout();
        var bmp=new RenderTargetBitmap(766,659,96,96,PixelFormats.Pbgra32);
        var visual=new DrawingVisual();
        using(var d=visual.RenderOpen()) {d.DrawRectangle(edit.Background,null,new Rect(0,0,766,659)); d.DrawRectangle(new VisualBrush(root),null,new Rect(22,18,root.ActualWidth,root.ActualHeight));}
        bmp.Render(visual);
        PngBitmapEncoder png=new();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using(var stream=File.Create(Path.Combine(AppContext.BaseDirectory,dark?"editor-dark.png":"editor.png")))png.Save(stream);
        edit.Close();
        if(args.Contains("--actual"))
        {
            RuntimeHelpers.RunClassConstructor(maa.GetType("MaaWpfGui.Helper.LocalizationHelper",true)!.TypeHandle);
            app.Resources.MergedDictionaries.Add(new ResourceDictionary {
                Source=new Uri("pack://application:,,,/MAA;component/Res/Styles/TextBlock.xaml") });
            var control=new MaaWpfGui.Views.UserControl.TaskQueue.InfrastTaskUserControl();
            var panel=(StackPanel)control.Content;
            Planner.AttachSynthesis(panel,()=>profile);
            Planner.Attach(control);
            Planner.Attach(control);
            var section=panel.Children.OfType<StackPanel>().Single(g=>g.Children.OfType<CheckBox>().Any(c=>c.Name=="MaybeTrainingSynthesis"));
            var check=section.Children.OfType<CheckBox>().Single(c=>c.Name=="MaybeTrainingSynthesis");
            int pos=section.Children.IndexOf(check);
            var prev=(CheckBox)section.Children[pos-1];
            Check(prev.GetBindingExpression(CheckBox.IsCheckedProperty)?.ParentBinding.Path.Path=="ContinueTraining"
                && panel.Children.OfType<Button>().Count(b=>b.Name=="MaybeTrainingPlan")==1,"actual MAA advanced checkbox location");
            app.Resources["Infrast.ContinueTraining"]="训练完成后继续尝试专精当前技能";
            app.Resources["Infrast.Reception.SendClue"]="赠送线索";
            check.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Check(check.IsChecked==true,"actual MAA control loads current profile");
            check.IsChecked=false;
            Check(!QueueFile.Read(path).AutoSynthesis,"actual MAA checkbox saves");
            check.IsChecked=true;
            var strip=new StackPanel {Margin=new Thickness(20,12,20,12)};
            foreach(var row in section.Children.Cast<UIElement>().Skip(pos-2).Take(3).ToArray())
            {
                section.Children.Remove(row);
                strip.Children.Add(row);
            }
            var surface=new Border {Child=strip,Background=dark ? new SolidColorBrush(Color.FromRgb(38,38,38)) : Brushes.White};
            surface.Measure(new Size(352,158));
            surface.Arrange(new Rect(0,0,352,158));
            surface.UpdateLayout();
            var frame=new System.Windows.Threading.DispatcherFrame();
            var timer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(320)};
            timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            var capture=new RenderTargetBitmap(352,158,96,96,PixelFormats.Pbgra32);
            capture.Render(surface);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(capture));
            using var file=File.Create(dark?"advanced-dark.png":"advanced.png");
            encoder.Save(file);
        }
        File.WriteAllText(path,"invalid json");
        var before=calls.Count;
        infrast.ContinueTraining=true;
        Planner.Submit(path,infrast,Append,Console.WriteLine);
        Check(calls.Count==before+1 && !infrast.ContinueTraining,"corrupt settings fail closed");
        var fixture=args.Length>1?args[1]:"";
        if (File.Exists(fixture))
        {
            var events=JArray.Parse(File.ReadAllText(fixture)).ToObject<AsstSubTaskMsg[]>()!;
            var archived=new QueueFile { Enabled=true, Entries=[new(wis.Id,3,3),new(wis.Id,1,3),new(wis.Id,2,3)] };
            archived.Save(path);
            var simulated=new Batch(path,archived.Entries);
            foreach(var item in events.Where(x=>x.What=="OperProgressDetail")) simulated.Accept(item.Details!);
            var checkedRows=QueueFile.Read(path).Entries;
            Check(checkedRows[0].Done && checkedRows[1].Status=="训练室占用" && checkedRows[2].Status=="待训练",
                  "native roster replay callbacks saved to the matching WPF rows");
        }
    }
}
