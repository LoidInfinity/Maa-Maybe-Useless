using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using MaaWpfGui.Configuration.Factory;
using Newtonsoft.Json;

namespace ProtocolRank;

internal sealed record RankOptions
{
    public bool Reroll {get;init;}=true;
    public bool ContinueAt20 {get;init;}

    internal static string PathFor(string profile)=>Path.Combine(AppContext.BaseDirectory,
        "config","MMU","protocolrank",Convert.ToHexString(Encoding.UTF8.GetBytes(profile))+".json");
    internal static string CurrentPath()=>PathFor(ConfigFactory.Root.Current);

    internal static RankOptions Read(string path)=>File.Exists(path)?
        JsonConvert.DeserializeObject<RankOptions>(File.ReadAllText(path))??new():new();

    internal void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(tmp,JsonConvert.SerializeObject(this,Formatting.Indented));
            File.Move(tmp,path,true);
        }
        finally {if(File.Exists(tmp))File.Delete(tmp);}
    }
}

// Attach to the host's bound mode picker only. No shared runtime changes and
// no application-wide polling. Other modes retain the original help binding.
internal static class RankPanel
{
    static int registered;
    internal static void Register()
    {
        if(System.Threading.Interlocked.Exchange(ref registered,1)!=0)return;
        EventManager.RegisterClassHandler(typeof(ComboBox),FrameworkElement.LoadedEvent,
            new RoutedEventHandler(Loaded));
        EventManager.RegisterClassHandler(typeof(ComboBox),Selector.SelectionChangedEvent,
            new SelectionChangedEventHandler(Loaded),true);
    }
    static void Loaded(object sender,RoutedEventArgs args)
    {
        if(sender is not ComboBox box || !IsMode(box))return;
        box.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
            try {if(box.Parent!=null)Attach(box,RankOptions.CurrentPath);}
            catch(Exception ex){System.Diagnostics.Trace.TraceWarning("MMU rank options: {0}",ex);}
        }));
    }
    static bool IsMode(ComboBox box)=>box.GetBindingExpression(Selector.SelectedValueProperty)?
        .ParentBinding.Path?.Path=="StrongholdProtocolMode";

    internal static void Attach(ComboBox mode,Func<string> path)
    {
        if(!IsMode(mode) || mode.Parent is not StackPanel panel ||
            panel.Children.OfType<StackPanel>().Any(p=>p.Name=="MmuRankOptions"))return;
        var toggles=new StackPanel {Name="MmuRankOptions",Visibility=Visibility.Collapsed};
        CheckBox Option(string label,string description)
        {
            var check=new CheckBox{Margin=new Thickness(0,8,0,0),
                Content=new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap},ToolTip=description};
            toggles.Children.Add(check);
            return check;
        }
        var reroll=Option("开局重抽","遇到飞行和其他高风险条件叠加时，退出并重新开局。每局最多重抽一次。");
        var run=Option("解锁规程等级 20 后继续","达到 20 级后继续挑战当前最高等级，直到手动停止。");
        // MiniGameTip is normally enlarged by a Viewbox. Use a fixed-size
        // wrapping reader with the host's foreground and scrollbar instead.
        var grid=panel.Parent as Grid;
        var tip=grid?.Children.OfType<Viewbox>().Select(b=>b.Child).OfType<TextBlock>()
            .FirstOrDefault(t=>t.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path?.Path=="MiniGameTip");
        var notes=new TextBlock {Text=MaybeExtension.Plugin.Help,TextWrapping=TextWrapping.Wrap,
            FontSize=12,LineHeight=18,Margin=new Thickness(0,0,6,0)};
        var scroll=new ScrollViewer{Name="MmuRankHelp",Visibility=Visibility.Collapsed,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Margin=new Thickness(0,12,0,0),Content=notes};
        if(tip!=null && grid!=null)
        {
            Grid.SetRow(scroll,1);
            grid.Children.Add(scroll);
        }
        panel.Children.Insert(panel.Children.IndexOf(mode)+1,toggles);
        void Reload()
        {
            bool active=mode.SelectedValue as string==MaybeExtension.Plugin.Key &&
                panel.Visibility==Visibility.Visible && mode.Visibility==Visibility.Visible;
            toggles.Visibility=active?Visibility.Visible:Visibility.Collapsed;
            if(tip!=null)
            {
                if(active)tip.SetCurrentValue(UIElement.VisibilityProperty,Visibility.Collapsed);
                else if(scroll.Visibility==Visibility.Visible)tip.ClearValue(UIElement.VisibilityProperty);
                scroll.Visibility=toggles.Visibility;
            }
            if(!active)return;
            RankOptions saved;
            try {saved=RankOptions.Read(path());}
            catch(Exception ex){System.Diagnostics.Trace.TraceWarning("MMU rank config: {0}",ex);saved=new();}
            reroll.IsChecked=saved.Reroll;run.IsChecked=saved.ContinueAt20;
        }
        void Save(object sender,RoutedEventArgs e)
        {
            try {new RankOptions{Reroll=reroll.IsChecked==true,ContinueAt20=run.IsChecked==true}.Write(path());}
            catch(Exception ex)
            {
                Reload();
                MessageBox.Show("未能保存规程等级设置。"+ex.Message,"卫戍协议");
            }
        }
        reroll.Click+=Save;run.Click+=Save;
        mode.SelectionChanged+=(_,_)=>Reload();
        mode.IsVisibleChanged+=(_,_)=>Reload();
        mode.Loaded+=(_,_)=>Reload();
        mode.DataContextChanged+=(_,_)=>Reload();
        Reload();
    }
}
