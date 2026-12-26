using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;


namespace TrainingPlanner;

internal sealed class Editor : HandyControl.Controls.Window
{
    static Brush Ink => ThemeBrush("PrimaryTextBrush","#262626");
    static bool IsDark => Ink is SolidColorBrush b && b.Color.R+b.Color.G+b.Color.B>500;
    static Brush Dim => IsDark ? ColorOf("#C3C7CD") : ThemeBrush("SecondaryTextBrush","#606266");
    static Brush Accent => IsDark ? ColorOf("#9BC5FF") : ThemeBrush("PrimaryBrush","#1677FF");
    static Brush Surface => ThemeBrush("RegionBrush","#FFFFFF");
    static Brush Rule => ThemeBrush("BorderBrush","#E4E7ED");
    static Brush ThemeBrush(string key,string fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? ColorOf(fallback);
    static Brush ColorOf(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    readonly ComboBox unit = new() { IsEditable=true, IsTextSearchEnabled=true, MaxDropDownHeight=280 };
    readonly ComboBox skill = new(), goal = new(), current = new();
    readonly CheckBox enabled = new() { Content="随基建运行", FontSize=14 };
    readonly ListBox list = new() { Background=Brushes.Transparent, BorderThickness=new Thickness(0), HorizontalContentAlignment=HorizontalAlignment.Stretch };
    readonly TextBlock preview = Text("",13,Dim), summary = Text("",14,Ink,true);
    readonly Button up = Btn("上移"), down = Btn("下移"), remove = Btn("移除"), reset = Btn("重新检查");
    readonly TextBlock empty=Text("暂无训练目标\n选择干员和技能，再点击「加入计划」",14,Dim);
    readonly string path;
    readonly QueueFile plan;
    readonly Dictionary<string,Entry> original;
    int previewVersion;

    internal Editor(string profile)
    {
        path = Planner.PathFor(profile);
        plan = QueueFile.Read(path);
        original = plan.Entries.ToDictionary(Key,e=>e with {});
        Title = "MAA   ·   训练室专精计划";
        ShowInTaskbar = false;
        ShowMinButton = false;
        ShowIcon = false;
        Width = Math.Min(820, SystemParameters.WorkArea.Width);
        Height = Math.Min(700, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(745,SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(560, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (Application.Current?.MainWindow is {} main && main!=this) FontFamily=main.FontFamily;
        Background = ThemeBrush("SecondaryRegionBrush","#F5F7FA");
        Foreground = Ink;
        FontSize = 14;
        var body = new DockPanel { Margin = new Thickness(22,18,22,18) };
        Content = body;
        var heading = new StackPanel();
        Add(body,heading,Dock.Top);
        var title = new DockPanel();
        heading.Children.Add(title);
        enabled.IsChecked = plan.Enabled;
        enabled.VerticalAlignment = VerticalAlignment.Center;
        Add(title,enabled,Dock.Right);
        title.Children.Add(Text("训练室专精计划",20,Ink,true));
        var desc=Text($"配置　{profile}　 ·　基建后按顺序检查，每次最多开训一级。训练室忙时等待下一次。",13,Dim);
        desc.Margin=new Thickness(0,6,0,8);
        heading.Children.Add(desc);
        var form = new StackPanel { Margin=new Thickness(14,10,14,10) };
        heading.Children.Add(Card(form));
        var fields = new DockPanel();
        form.Children.Add(fields);
        var add = Btn("加入计划",true);
        add.VerticalAlignment=VerticalAlignment.Bottom;
        add.ToolTip="已有相同干员和技能时更新目标";
        Add(fields,add,Dock.Right);
        Add(fields,Field("目标",goal,96),Dock.Right);
        Add(fields,Field("干员 · 可输入名称",unit,190),Dock.Left);
        fields.Children.Add(Field("技能",skill,double.NaN));
        goal.ItemsSource = new[]{"专一","专二","专三"};
        goal.SelectedIndex = 0;
        unit.SelectionChanged += (_,_) => {
            skill.ItemsSource = (unit.SelectedItem as Operator)?.Skills.Select((s,i)=>$"{i+1}  {s}").ToArray();
            skill.SelectedIndex=0;
        };
        unit.ItemsSource = Planner.Units.Values.OrderBy(x=>x.Name,StringComparer.Create(new("zh-CN"),false)).ToArray();
        unit.SelectedIndex=0;
        add.Click += (_,_) => Change();
        var estimate = new DockPanel { Margin = new Thickness(0,10,0,0) };
        form.Children.Add(estimate);
        Add(estimate, Text("预估起点",13,Dim),Dock.Left);
        current.ItemsSource = new[]{"未专精","专一","专二"};
        current.SelectedIndex=0;
        current.Width=94;
        current.MinHeight=30;
        current.Margin=new Thickness(6,0,6,0);
        Add(estimate,current,Dock.Left);
        var calc=Btn("预估材料");
        calc.Click += async (_,_) => await Preview();
        Add(estimate,calc,Dock.Left);
        estimate.Children.Add(Text("　仅用于预估，开训前会重新核对实际等级。",12,Dim));
        preview.LineHeight=20;
        preview.Margin=new Thickness(0,9,0,0);
        var estimateBox=new ScrollViewer { Content=preview, MaxHeight=105, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        estimateBox.SetBinding(VisibilityProperty,new System.Windows.Data.Binding("Text.Length")
            { Source=preview,Converter=new HasText() });
        form.Children.Add(estimateBox);
        foreach (var box in new[] {current,unit,skill,goal})
            box.SelectionChanged += (_,_) => { ++previewVersion; preview.Text=""; };
        var bar = new DockPanel { Margin=new Thickness(0,14,0,2) };
        heading.Children.Add(bar);
        foreach(var b in new[]{remove,reset,down,up}) Add(bar,b,Dock.Right);
        bar.Children.Add(summary);
        up.Click += (_,_) => Move(-1);
        down.Click += (_,_) => Move(1);
        remove.Click += (_,_) => {
            var i=list.SelectedIndex;
            if (i<0) return;
            plan.Entries.RemoveAt(i);
            Render(Math.Min(i,plan.Entries.Count-1));
        };
        reset.Click += (_,_) => {
            var i=list.SelectedIndex;
            if (i<0) return;
            var e=plan.Entries[i];
            e.Done=false;
            e.Status="待训练";
            Render(i);
        };
        list.SelectionChanged += (_,_) => {
            int i=list.SelectedIndex;
            up.IsEnabled=i>0;
            down.IsEnabled=i>=0 && i+1<plan.Entries.Count;
            remove.IsEnabled=reset.IsEnabled=i>=0;
            if (i<0 || i>=plan.Entries.Count) return;
            var e=plan.Entries[i];
            unit.SelectedItem=e.Op;
            skill.SelectedIndex=e.Skill-1;
            goal.SelectedIndex=e.Target-1;
        };
        var bottom = new StackPanel();
        Add(body,bottom,Dock.Bottom);
        var note=Text("请勾选换班设施「训练室」。启用后接管续训，干员需精二且技能 7 级。缺料时保留目标。",13,Dim);
        note.Margin=new Thickness(0,10,0,4);
        bottom.Children.Add(note);
        var actions=new DockPanel();
        bottom.Children.Add(actions);
        var save=Btn("保存计划",true);
        save.Click += (_,_) => Save();
        Add(actions,save,Dock.Right);
        var cancel=Btn("取消");
        cancel.IsCancel=true;
        Add(actions,cancel,Dock.Right);
        actions.Children.Add(Text(plan.AutoSynthesis ? "已开启自动合成，会消耗材料、龙门币和心情。" : "自动合成已关闭，可在基建高级设置开启。",13,Dim));
        var rows=new Grid();
        rows.Children.Add(list);
        list.SelectionMode=SelectionMode.Single;
        empty.HorizontalAlignment=HorizontalAlignment.Center;
        empty.TextAlignment=TextAlignment.Center;
        empty.LineHeight=26;
        empty.IsHitTestVisible=false;
        rows.Children.Add(empty);
        body.Children.Add(Card(rows));
        Render(plan.Entries.Count>0 ? 0 : -1);
    }

    sealed class HasText : System.Windows.Data.IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture) =>
            value is int n && n>0 ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture) =>
            System.Windows.Data.Binding.DoNothing;
    }
    static TextBlock Text(string s,int size,Brush color,bool bold=false) => new() {
        Text=s, FontSize=size, Foreground=color, TextWrapping=TextWrapping.Wrap,
        FontWeight=bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment=VerticalAlignment.Center
    };
    static Border Card(UIElement child) => new() { Background=Surface, CornerRadius=new CornerRadius(5),
        BorderThickness=new Thickness(1), BorderBrush=Rule, Margin=new Thickness(0,8,0,4), Child=child, Padding=new Thickness(4) };
    static Button Btn(string s,bool primary=false)
    {
        var b=new Button { Content=s, MinHeight=32, MinWidth=62, Padding=new Thickness(12,4,12,4),
            Margin=new Thickness(6,0,0,0) };
        if(Application.Current?.TryFindResource(primary?"ButtonPrimary":"ButtonDefault") is Style style)
            b.Style=style;
        else if(primary) { b.Background=Accent; b.Foreground=Brushes.White; b.BorderBrush=Accent; }
        return b;
    }
    static void Add(DockPanel parent,UIElement child,Dock side)
    {
        DockPanel.SetDock(child,side);
        parent.Children.Add(child);
    }
    static StackPanel Field(string label,ComboBox input,double width)
    {
        var panel=new StackPanel { Width=width, Margin=new Thickness(0,0,9,0) };
        panel.Children.Add(Text(label,12,Dim));
        input.Margin=new Thickness(0,4,0,0);
        input.MinHeight=33;
        panel.Children.Add(input);
        return panel;
    }
    static string Key(Entry e) => $"{e.OperatorId}/{e.Skill}/{e.Target}";
    void Save()
    {
        try
        {
            if (enabled.IsChecked==true && plan.Entries.Count==0)
            {
                MessageBox.Show(this,"请先添加训练目标，或取消勾选随基建运行。","清单为空");
                return;
            }
            // Do not overwrite callbacks received while the dialog was open.
            QueueFile.Update(path, q => {
                var latest=q.Entries.ToDictionary(Key);
                foreach (var e in plan.Entries)
                    if (original.TryGetValue(Key(e),out var old) && old==e &&
                        latest.TryGetValue(Key(e),out var live))
                    { e.Status=live.Status; e.Done=live.Done; }
                q.Enabled=enabled.IsChecked==true;
                q.Entries=plan.Entries;
            });
            DialogResult=true;
        }
        catch(Exception e) { MessageBox.Show(this,e.Message,"保存失败"); }
    }
    void Move(int delta)
    {
        int i=list.SelectedIndex,j=i+delta;
        if (i<0 || j<0 || j>=plan.Entries.Count) return;
        (plan.Entries[i],plan.Entries[j])=(plan.Entries[j],plan.Entries[i]);
        Render(j);
    }
    Entry? ReadEntry()
    {
        if (unit.SelectedItem is not Operator op || skill.SelectedIndex<0 || goal.SelectedIndex<0 ||
            (unit.Text != op.ToString() && unit.Text != op.Name))
        {
            MessageBox.Show(this,"请在下拉列表中选定干员、职业和技能。","检查训练目标");
            return null;
        }
        return new(op.Id,skill.SelectedIndex+1,goal.SelectedIndex+1);
    }
    void Change()
    {
        var e=ReadEntry();
        if (e==null) return;
        int i=plan.Entries.FindIndex(p=>p.OperatorId==e.OperatorId && p.Skill==e.Skill);
        if (i<0) { i=plan.Entries.Count; plan.Entries.Add(e); }
        else if (plan.Entries[i].Target!=e.Target) plan.Entries[i]=e;
        Render(i);
    }
    void Render(int selected)
    {
        list.Items.Clear();
        int n=plan.Entries.Count;
        empty.Visibility=n==0 ? Visibility.Visible : Visibility.Collapsed;
        summary.Text=n==0 ? "训练顺序" : $"训练顺序　{n} 项 · 已完成 {plan.Entries.Count(x=>x.Done)} 项";
        up.IsEnabled=down.IsEnabled=remove.IsEnabled=reset.IsEnabled=false;
        for(int i=0;i<n;i++)
        {
            var e=plan.Entries[i];
            var row=new DockPanel { LastChildFill=true, Margin=new Thickness(6,8,6,8) };
            Add(row,Text($"{i+1:00}　",13,IsDark?Ink:Dim),Dock.Left);
            var status=Text(e.Status,13,e.Done?Accent:Ink);
            status.Width=150;
            Add(row,status,Dock.Right);
            var target=Text($"专{"一二三"[e.Target-1]}",14,Accent,true);
            target.Width=70;
            Add(row,target,Dock.Right);
            row.Children.Add(Text(e.Label,14,Ink));
            list.Items.Add(row);
        }
        list.SelectedIndex=selected;
        if (selected>=0) list.ScrollIntoView(list.SelectedItem);
    }

    async Task Preview()
    {
        var e=ReadEntry();
        if (e==null) return;
        if (current.SelectedIndex>=e.Target) { preview.Text="请将预估起点设为低于目标的专精等级。"; return; }
        int version=++previewVersion;
        preview.Text="正在读取本地仓库记录…";
        try
        {
            int from=current.SelectedIndex;
            var text=await Task.Run(()=>Estimate.Preview(e,from));
            if (version==previewVersion) preview.Text=text;
        }
        catch { if (version==previewVersion) preview.Text="未能读取材料数据。仍可使用原生专精与合成。"; }
    }
}
