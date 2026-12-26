using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Newtonsoft.Json.Linq;

namespace MaybeExtension;

internal sealed class Viewer : HandyControl.Controls.Window
{
    public Viewer(string profile)
    {
        Title="MAA   ·   深度干员识别";
        ShowInTaskbar=false;
        ShowIcon=false;
        ShowMinButton=false;
        Width=Math.Min(1008,SystemParameters.WorkArea.Width);
        Height=Math.Min(650,SystemParameters.WorkArea.Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel {Margin=new Thickness(20,16,20,18)};
        root.SetResourceReference(TextBlock.ForegroundProperty,"PrimaryTextBrush");
        SetResourceReference(BackgroundProperty,"RegionBrush");
        Content=root;
        var title=new TextBlock {FontSize=20,FontWeight=FontWeights.SemiBold,Text="干员练度"};
        var meta=new TextBlock {Margin=new Thickness(0,5,0,14),Opacity=0.8,TextWrapping=TextWrapping.Wrap};
        var search=new TextBox {MinWidth=156,VerticalContentAlignment=VerticalAlignment.Center,MinHeight=32};
        var source=new ComboBox {MinWidth=135,Margin=new Thickness(10,0,0,0)};
        var reload=new Button {Content="刷新",MinWidth=66,Margin=new Thickness(10,0,0,0)};
        var line=new DockPanel {Margin=new Thickness(0,0,0,12)};
        DockPanel.SetDock(reload,Dock.Right);
        DockPanel.SetDock(source,Dock.Right);
        line.Children.Add(reload);
        line.Children.Add(source);
        line.Children.Add(new TextBlock{Text="搜索干员",Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center});
        line.Children.Add(search);
        foreach(var text in new[]{title,meta,line.Children.OfType<TextBlock>().Single()})
            text.SetResourceReference(TextBlock.ForegroundProperty,"PrimaryTextBrush");
        var grid=new DataGrid {IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,AutoGenerateColumns=false,
            HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.None,
            RowHeight=34,ColumnHeaderHeight=36,EnableRowVirtualization=true,SelectionMode=DataGridSelectionMode.Single};
        foreach(var v in new FrameworkElement[]{title,meta,line}) { DockPanel.SetDock(v,Dock.Top); root.Children.Add(v); }
        root.Children.Add(grid);
        var rows=new List<Dictionary<string,string?>>();
        void Filter()
        {
            string name=search.Text.Trim();
            grid.ItemsSource=rows.Where(r=>r["Name"]!.Contains(name,StringComparison.CurrentCultureIgnoreCase)).ToList();
        }
        void Load()
        {
            grid.Columns.Clear();
            rows.Clear();
            try
            {
                var path=Files.PathFor(profile,source.SelectedIndex==1?"progress":"reports");
                if(!File.Exists(path))
                {
                    meta.Text=source.SelectedIndex==1?"暂无未完成的扫描。":"还没有完整结果。勾选识别项目后，运行「更新数据」。";
                    return;
                }
                var report=JObject.Parse(File.ReadAllText(path));
                var fields=(Fields)report.Value<int>("fields");
                void Column(string key,string name,double width)
                {
                    var column=new DataGridTextColumn {Header=name,Width=width,Binding=new Binding("["+key+"]")};
                    if(key is nameof(Fields.Skills) or nameof(Fields.Modules))
                    {
                        var style=new Style(typeof(TextBlock),column.ElementStyle);
                        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding("["+key+"Tip]")));
                        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
                        column.ElementStyle=style;
                    }
                    grid.Columns.Add(column);
                }
                Column("Name","干员",155);
                foreach(var (field,label) in Plugin.Choices.Where(x=>fields.HasFlag(x.Field)))
                    Column(field.ToString(),label,field switch { Fields.Skills=>245,Fields.Modules=>248,Fields.Elite=>98,_=>68});
                foreach(var op in ((JArray)report["operators"]!).OfType<JObject>()
                    .OrderByDescending(o=>o.Value<int?>("elite")).ThenByDescending(o=>o.Value<int?>("level"))
                    .ThenBy(o=>o.Value<string>("name"),StringComparer.CurrentCulture))
                {
                    var row=new Dictionary<string,string?>{{"Name",op.Value<string>("name")??"?"}};
                    foreach(var (field,_) in Plugin.Choices.Where(x=>fields.HasFlag(x.Field)))
                    {
                        row[field.ToString()]=Report.Cell(op,field);
                        if(field is Fields.Skills or Fields.Modules) row[field+"Tip"]=Report.Tooltip(op,field);
                    }
                    rows.Add(row);
                }
                meta.Text=$"{report.Value<DateTime>("time"):yyyy-MM-dd HH:mm}    ·    {rows.Count} 名干员    ·    {report.Value<int>("unknown")} 名有未识别项"+
                    (report.Value<bool>("complete")?"":"    ·    部分结果，扫描尚未完成")+
                    (fields.HasFlag(Fields.Skills)?"\n只列出已解锁的技能。专 1 至专 3 分别对应 8 至 10 级。":"")+
                    ((fields&(Fields.Skills|Fields.Modules))!=0?"　悬停查看名称和等级。":"");
            }
            catch(Exception e) {meta.Text="无法读取扫描结果　"+e.Message;}
            finally { Filter(); }
        }
        source.Items.Add("上次完整识别");
        source.Items.Add("未完成的扫描");
        source.SelectionChanged+=(_,_)=>Load();
        search.TextChanged+=(_,_)=>Filter();
        reload.Click+=(_,_)=>Load();
        source.SelectedIndex=File.Exists(Files.PathFor(profile,"progress")) ? 1 : 0;
    }
}
