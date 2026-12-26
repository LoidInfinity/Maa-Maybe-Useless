using System.IO;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MaybeExtension;
using Newtonsoft.Json.Linq;

static class Smoke
{
    static void Check(bool ok,string message)
    {
        if(!ok) throw new Exception("FAIL "+message);
        Console.WriteLine("OK "+message);
    }
    static void Render(FrameworkElement view,int width,int height,string path)
    {
        view.Measure(new Size(width,height));
        view.Arrange(new Rect(0,0,width,height));
        view.UpdateLayout();
        var frame=new System.Windows.Threading.DispatcherFrame();
        var timer=new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromMilliseconds(320) };
        timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        var output=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        output.Render(view);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(output));
        using var stream=File.Create(path);
        encoder.Save(stream);
    }

    [STAThread]
    static void Main(string[] args)
    {
        string external=Path.GetFullPath(args[0]);
        string target=Path.GetFullPath(args[1]);
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        AssemblyLoadContext.Default.Resolving+=(context,name)=>{
            string file=Path.Combine(external,name.Name+".dll");
            return File.Exists(file)?context.LoadFromAssemblyPath(file):null;
        };
        var app=new Application();
        var theme=new HandyControl.Themes.ThemeResources();
        bool dark=args.Contains("--dark");
        theme.BeginInit();
        theme.RequestedTheme=dark?HandyControl.Themes.ApplicationTheme.Dark:HandyControl.Themes.ApplicationTheme.Light;
        theme.EndInit();
        app.Resources.MergedDictionaries.Add(theme);
        app.Resources.MergedDictionaries.Add(new HandyControl.Themes.Theme());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/MAA;component/Res/Styles/ListBox.xaml")});
        var root=new StackPanel {Margin=new Thickness(12)};
        var parent=new CheckBox {Content="干员识别",IsChecked=true};
        root.Children.Add(parent);
        string profile="测试/"+Guid.NewGuid().ToString("N");
        bool api=false;
        var section=Plugin.Options(parent,()=>profile,()=>api);
        root.Children.Add(section);
        root.Children.Add(new CheckBox {Content="仓库识别",Margin=new Thickness(0,18,0,0)});
        var options=(ListBox)section.Children[1];
        var checks=options.Items.Cast<CheckBox>().ToArray();
        Check(checks.Length==5 && Plugin.Choices.Select(x=>x.Field).Distinct().Count()==5,"five distinct controls");
        section.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Check(options.IsEnabled && checks.All(c=>c.IsChecked==false),"off by default");
        var mechanic=new JObject {
            ["id"]="char_4230_mcnist",["name"]="机械师",["potential"]=6,["elite"]=2,["level"]=73,["mainSkillLevel"]=7,
            ["skills"]=new JArray(Enumerable.Range(1,3).Select(i=>new JObject{["id"]="skchr_mcnist_"+i,["level"]=2})),
            ["equips"]=new JArray(new JObject{["id"]="uniequip_002_mcnist",["level"]=1,["type"]="A"})
        };
        for(int i=0;i<=31;++i)
        {
            Fields mask=(Fields)i;
            for(int j=0;j<5;++j) checks[j].IsChecked=(i&(1<<j))!=0;
            var fields=Files.Read(profile);
            Check(fields==mask && Plugin.Parameters(fields).Value<int>("maybe_deep")==i,"mask "+i);
            if(i==0)continue;
            mechanic["deepFields"]=i;
            var report=Report.Create(mask,new JArray(mechanic),true);
            var op=(JObject)report["operators"]![0]!;
            var keys=new[]{"potential","level","elite","skills","equips"};
            Check(Enumerable.Range(0,5).All(j=>op.ContainsKey(keys[j])==((1<<j & i)!=0)),"requested columns "+i);
        }
        var all=Report.Create(Fields.All,new JArray(mechanic),true);
        var result=(JObject)all["operators"]![0]!;
        Check(result["skills"]!.Count()==3 && result["skills"]!.All(x=>x.Value<int>("level")==9)
            && Report.Cell(result,Fields.Modules)=="α 1 级","mechanic three specializations and alpha");
        Check(Report.Tooltip(result,Fields.Skills)!.Contains("工程学十字星　9 级（专2）") &&
            Report.Tooltip(result,Fields.Modules)!.Contains("SO-α  机械师特勤证章"),"offline labels for special operator");
        Plugin.Register(48,profile,Fields.All);
        Plugin.ReadBox(new JObject{["own_opers"]=new JArray(mechanic),["done"]=false},48);
        Check(File.Exists(Files.PathFor(profile,"progress")) && !File.Exists(Files.PathFor(profile,"reports")),"partial callbacks isolated");
        Plugin.ReadBox(new JObject{["own_opers"]=new JArray(mechanic),["done"]=true},48);
        Check(!File.Exists(Files.PathFor(profile,"progress")) && File.Exists(Files.PathFor(profile,"reports")),"final callback replaces partial");
        Plugin.ReadBox(new JObject{["own_opers"]=new JArray(mechanic),["done"]=false},123);
        Check(!File.Exists(Files.PathFor(profile,"progress")),"unrelated task ignored");
        var incomplete=(JObject)mechanic.DeepClone();
        incomplete["deepSkillUnknown"]=true;
        incomplete["deepEquipUnknown"]=true;
        var partial=Report.Create(Fields.All,new JArray(incomplete),false);
        Check(partial.Value<int>("unknown")==1 && Report.Cell((JObject)partial["operators"]![0]!,Fields.Skills)=="未识别",
            "uncertain does not mean mastery zero");
        var original=profile;
        profile+="2";
        Check(Files.Read(profile)==Fields.None,"profile isolation");
        parent.IsChecked=false;
        Check(!options.IsEnabled,"parent disabled");
        api=true;
        parent.IsChecked=true;
        Check(!options.IsEnabled,"external sync disabled");
        profile=original;
        api=false;
        parent.IsChecked=false;
        parent.IsChecked=true;
        Check(options.IsEnabled && checks.All(c=>c.IsChecked==true),"options restored");
        var frame=new Border {Child=root,Background=(Brush)app.FindResource("RegionBrush")};
        string suffix=dark?"-dark":"";
        Render(frame,268,346,Path.Combine(target,"options"+suffix+".png"));
        Check(checks.All(x=>x.ActualHeight>10 && x.ActualWidth>100),"visible checklist");
        var viewer=new Viewer(profile);
        var content=(FrameworkElement)viewer.Content;
        viewer.Content=null;
        Render(new Border{Child=content,Background=(Brush)app.FindResource("RegionBrush")},968,470,Path.Combine(target,"viewer"+suffix+".png"));
        var grid=((DockPanel)content).Children.OfType<DataGrid>().Single();
        Check(((DockPanel)content).Children.OfType<TextBlock>().Last().Text.Contains("1 名干员"),"report timestamp and count");
        Check(grid.Columns.Count==6 && grid.Items.Count==1,"searchable result grid");
        Check(grid.Columns[4].GetCellContent(grid.Items[0])?.ToolTip?.ToString()?.Contains("聚类分析")==true &&
            grid.Columns[5].GetCellContent(grid.Items[0])?.ToolTip?.ToString()?.Contains("SO-α")==true,
            "rendered tooltips");
        var search=((DockPanel)content).Children.OfType<DockPanel>().Single().Children.OfType<TextBox>().Single();
        search.Text="未收录";
        Check(grid.Items.Count==0,"filter excludes others");
        search.Text="机械";
        Check(grid.Items.Count==1,"filter name");
        var rows=new JArray(mechanic);
        JObject Sample(string id,string name,int elite,int level,int potential,int[] stars,params (string,int)[] modules)
        {
            var r=(JObject)mechanic.DeepClone();
            r["name"]=name;
            r["id"]=id;
            r["potential"]=potential;
            r["level"]=level;
            r["elite"]=elite;
            r["mainSkillLevel"]=elite==0?1:7;
            r["skills"]=new JArray(stars.Select((s,i)=>new JObject{["id"]=id+i,["level"]=s}));
            r["equips"]=new JArray(modules.Select(e=>new JObject{["id"]=id+e.Item1,["level"]=e.Item2,["type"]=e.Item1}));
            return r;
        }
        rows.Add(Sample("sample1","陈",2,90,4,[3,3,2],("X",3),("Y",0)));
        rows.Add(Sample("sample2","伊内丝",2,80,1,[0,3,0],("Y",1)));
        rows.Add(Sample("sample3","阿米娅",2,50,6,[0,0,0],("Y",0)));
        rows.Add(Sample("sample4","芬",1,55,6,[0]));
        rows.Add(Sample("sample5","炎熔",0,1,3,[0]));
        rows.Add(Sample("sample6","Castle-3",0,1,1,[]));
        var combo=((DockPanel)content).Children.OfType<DockPanel>().Single().Children.OfType<ComboBox>().Single();
        Plugin.Register(49,profile,Fields.All);
        Plugin.ReadBox(new JObject{["own_opers"]=rows,["done"]=false},49);
        search.Text="";
        combo.SelectedIndex=1;
        Check(grid.Items.Count==rows.Count,"switch to latest progress");
        combo.SelectedIndex=0;
        Check(grid.Items.Count==1,"previous report intact");
        Plugin.ReadBox(new JObject{["own_opers"]=rows,["done"]=true},49);
        combo.SelectedIndex=1;
        combo.SelectedIndex=0;
        Check(grid.Items.Count==rows.Count && grid.Columns.Count==6,"multiple operators");
        Render((FrameworkElement)content.Parent,968,470,Path.Combine(target,"viewer"+suffix+".png"));
        var source=args.FirstOrDefault(a=>a.StartsWith("--scan="));
        if(source!=null)
        {
            var live=JArray.Parse(File.ReadAllText(source.Substring(7)));
            Plugin.Register(50,profile,Fields.All);
            Plugin.ReadBox(new JObject{["own_opers"]=live,["done"]=true},50);
            combo.SelectedIndex=1;
            combo.SelectedIndex=0;
            Check(grid.Items.Count==live.Count,"native data persisted and re-opened "+live.Count);
            var stored=JObject.Parse(File.ReadAllText(Files.PathFor(profile,"reports")));
            Console.WriteLine("native unknown "+stored.Value<int>("unknown"));
            File.Copy(Files.PathFor(profile,"reports"),Path.Combine(target,"scan-report.json"),true);
        }
        if(args.Contains("--actual"))
        {
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(
                typeof(MaaWpfGui.Main.AsstProxy).Assembly.GetType("MaaWpfGui.Helper.LocalizationHelper",true)!.TypeHandle);
            var actual=new MaaWpfGui.Views.UserControl.TaskQueue.UserDataUpdateTaskUserControl();
            Plugin.AttachBox(actual);
            var panel=(StackPanel)((StackPanel)actual.Content).Children[0];
            Check(panel.Children[0] is CheckBox && panel.Children[1] is StackPanel list &&
                list.Name=="DeepRecognitionOptions","installed Update Data panel ordering");
        }
    }
}
