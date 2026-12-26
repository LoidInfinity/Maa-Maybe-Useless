using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using MaaWpfGui.Configuration.Factory;
using MaaWpfGui.Helper;
using MaaWpfGui.Main;
using MaaWpfGui.Services;
using MaaWpfGui.ViewModels.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MaybeExtension;

[Flags]
internal enum Fields { None=0, Potential=1, Level=2, Elite=4, Skills=8, Modules=16, All=31 }

internal static class Files
{
    internal static string Folder => Path.Combine(AppContext.BaseDirectory,"DeepRecognition");
    internal static string PathFor(string profile, string kind) =>
        Path.Combine(Folder,kind,Convert.ToHexString(Encoding.UTF8.GetBytes(profile))+".json");

    internal static void Save(string path,JObject value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(tmp,value.ToString(Formatting.Indented));
            File.Move(tmp,path,true);
        }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }

    internal static Fields Read(string profile)
    {
        var path=PathFor(profile,"settings");
        if(!File.Exists(path)) return Fields.None;
        int mask=JObject.Parse(File.ReadAllText(path)).Value<int>("fields");
        return mask is >=0 and <=31 ? (Fields)mask : Fields.None;
    }
}

public static class Plugin
{
    internal static readonly (Fields Field,string Label)[] Choices=[
        (Fields.Potential,"潜能"),(Fields.Level,"等级"),(Fields.Elite,"精英化状态"),
        (Fields.Skills,"各技能等级与专精"),(Fields.Modules,"模组等级")
    ];
    static readonly ConcurrentDictionary<int,(string Profile,Fields Mask)> Pending=new();
    static void Log(string text) => Instances.TaskQueueViewModel?.AddLog("深度干员识别　"+text);
    internal static void Register(int id,string profile,Fields mask)
    {
        // Stopped tasks may have no final callback. Never keep an unbounded history of them.
        if(Pending.Count>=256)
            foreach(int key in Pending.Keys.Order().Take(64)) Pending.TryRemove(key,out _);
        Pending[id]=(profile,mask);
    }

    public static void AttachBox(UserControl panel)
    {
        if (panel.Content is not StackPanel root) return;
        var group=root.Children.OfType<StackPanel>().FirstOrDefault(s=>s.Children.OfType<CheckBox>()
            .Any(c=>c.GetBindingExpression(CheckBox.IsCheckedProperty)?.ParentBinding.Path.Path=="UpdateOperBox"));
        if (group==null || group.Children.OfType<FrameworkElement>().Any(c=>c.Name=="DeepRecognitionOptions")) return;
        var parent=group.Children.OfType<CheckBox>().First(c=>
            c.GetBindingExpression(CheckBox.IsCheckedProperty)?.ParentBinding.Path.Path=="UpdateOperBox");
        var section=Options(parent,()=>ConfigFactory.Root.Current,()=>SettingsViewModel.ThirdPartyServiceSettings.EnableOperBoxYituliuApi);
        group.Children.Insert(group.Children.IndexOf(parent)+1,section);
    }

    internal static StackPanel Options(CheckBox parent,Func<string> profile,Func<bool> remote)
    {
        var section=new StackPanel {Name="DeepRecognitionOptions", Margin=new Thickness(0,10,0,4)};
        var title=new TextBlock {Text="深度干员识别",Margin=new Thickness(8,0,0,0)};
        title.SetResourceReference(TextBlock.ForegroundProperty,"PrimaryTextBrush");
        section.Children.Add(title);
        var options=new ListBox { Margin=new Thickness(0,5,0,0), HorizontalContentAlignment=HorizontalAlignment.Stretch };
        options.SetResourceReference(FrameworkElement.StyleProperty,"NoSelectedHighlightListBoxStyle");
        HandyControl.Controls.BorderElement.SetCornerRadius(options,new CornerRadius(4));
        ScrollViewer.SetVerticalScrollBarVisibility(options,ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(options,ScrollBarVisibility.Disabled);
        var tip=new TextBlock {Margin=new Thickness(8,6,5,6),TextWrapping=TextWrapping.Wrap,Opacity=0.78,FontSize=12};
        tip.SetResourceReference(TextBlock.ForegroundProperty,"PrimaryTextBrush");
        var open=new Button {Content="查看识别结果",MinHeight=30,HorizontalAlignment=HorizontalAlignment.Stretch};
        open.SetResourceReference(FrameworkElement.StyleProperty,"ButtonDefault");
        section.Children.Add(options);
        section.Children.Add(tip);
        section.Children.Add(open);
        var checks=new Dictionary<Fields,CheckBox>();
        bool reading=false;
        string bound="";
        void UpdateTip(Fields mask)
        {
            options.IsEnabled=parent.IsChecked==true && !remote();
            title.IsEnabled=options.IsEnabled;
            tip.Text=remote()?"使用一图流时不进入游戏。关闭一图流干员同步后可选。":
                parent.IsChecked!=true?"请先勾选上方的干员识别。":
                mask==Fields.None?"未选择时按原流程识别。":
                (mask&(Fields.Skills|Fields.Modules))!=0?"将逐个查看干员详情，耗时较长。请勿操作游戏。":
                "仅核对干员列表，无需进入详情。";
        }
        void Refresh()
        {
            reading=true;
            try
            {
                bound=profile();
                var mask=Files.Read(bound);
                foreach(var (field,check) in checks) check.IsChecked=mask.HasFlag(field);
                UpdateTip(mask);
            }
            catch { options.IsEnabled=false; tip.Text="无法读取配置，请检查识别设置。"; }
            finally { reading=false; }
        }
        void Change(object sender,RoutedEventArgs _)
        {
            if(reading) return;
            try
            {
                if(profile()!=bound) { Refresh(); return; }
                Fields mask=Fields.None;
                foreach(var (field,check) in checks) if(check.IsChecked==true) mask|=field;
                Files.Save(Files.PathFor(bound,"settings"),new JObject {["fields"]=(int)mask});
                UpdateTip(mask);
            }
            catch(Exception e) { Refresh(); tip.Text="保存失败　"+e.Message; }
        }
        foreach(var (field,label) in Choices)
        {
            var box=new CheckBox { Content=label, HorizontalAlignment=HorizontalAlignment.Stretch };
            checks.Add(field,box);
            box.Checked+=Change;
            box.Unchecked+=Change;
            options.Items.Add(box);
        }
        parent.Checked+=(_,_)=>Refresh();
        parent.Unchecked+=(_,_)=>Refresh();
        section.Loaded+=(_,_)=>Refresh();
        section.DataContextChanged+=(_,_)=>{if(section.IsLoaded) Refresh();};
        section.IsVisibleChanged+=(_,_)=>{if(section.IsVisible) Refresh();};
        open.Click+=(_,_)=>{
            try { new Viewer(profile()){Owner=Window.GetWindow(open)}.ShowDialog(); }
            catch(Exception ex) { MessageBox.Show(ex.Message,"深度干员识别"); }
        };
        return section;
    }

    public static bool? QueueBox()
    {
        try
        {
            var profile=ConfigFactory.Root.Current;
            var mask=Files.Read(profile);
            if(mask==Fields.None) return null;
            var (ok,id)=Instances.AsstProxy.AsstAppendTaskWithEncoding(AsstProxy.TaskType.OperBox,
                (AsstTaskType.OperBox,Parameters(mask)));
            if(!ok || id<=0) return false;
            Register(id,profile,mask);
            Log("已选择"+string.Join("、",Choices.Where(c=>mask.HasFlag(c.Field)).Select(c=>c.Label)));
            return true;
        }
        catch(Exception ex) { Log("加入队列失败　"+ex.Message); return false; }
    }
    internal static JObject Parameters(Fields mask) => new() { ["maybe_deep"]=(int)mask };

    public static void ReadBox(JObject data,int id)
    {
        if(!Pending.TryGetValue(id,out var request) || data["own_opers"] is not JArray rows || rows.Count==0) return;
        bool done=data.Value<bool>("done");
        if(done) Pending.TryRemove(id,out _);
        try
        {
            var report=Report.Create(request.Mask,rows,done);
            string part=Files.PathFor(request.Profile,"progress");
            Files.Save(done?Files.PathFor(request.Profile,"reports"):part,report);
            if(done && File.Exists(part)) File.Delete(part);
            var missing=report.Value<int>("unknown");
            Log((done?"已完成 ":"已读取 ")+rows.Count+" 名干员"+(missing>0?$"，{missing} 名有未识别项":""));
        }
        catch(Exception ex) { Log("无法写入结果　"+ex.Message); }
    }
}
