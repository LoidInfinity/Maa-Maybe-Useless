using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Maybe;

public partial class MainWindow : Window
{
    readonly DispatcherTimer typed=new(){Interval=TimeSpan.FromMilliseconds(400)};
    readonly DispatcherTimer watcher=new(){Interval=TimeSpan.FromSeconds(2)};
    bool ignore,busy,watching,dark;
    int token;
    List<string> paths=[];
    Status? shown;
    MaaProcess? maa;

    public MainWindow()
    {
        InitializeComponent();
        LocalFolder.ToolTip=$"将 MMU 插件 ZIP 复制到此处，然后刷新插件目录。\n{store.ImportFolder}";
        string version=$"v{SelfUpdate.CurrentVersion}{(store.FromDisk?"-local":"")}";
        FrameworkVersion.Text="MMU   "+version;
        UpdateSource.Text=$"当前版本 {version}    ·    GitHub / LoidInfinity / Maa-Maybe-Useless";
        UpdateStatus.Text=store.FromDisk?"本地预览版支持手动检查和查看更新说明。":"启动时自动检查，有新版本时会在这里提醒。";
        ShowCurrentNotes();
        UpdateHint.Text=UpdateScope;
        typed.Tick+=async (_,_)=>{typed.Stop(); await Inspect(Input.Text,true);};
        watcher.Tick+=async (_,_)=>await Watch();
        StateChanged+=(_,_)=>{
            SizeButton.Content=WindowState==WindowState.Maximized?"\uE923":"\uE922";
            SizeButton.ToolTip=WindowState==WindowState.Maximized?"还原":"最大化";
            Padding=WindowState==WindowState.Maximized?new Thickness(7):new Thickness();
        };
        PreviewKeyDown+=(_,e)=>{ if(e.Key==Key.F5 && !busy) Refresh(this,e); };
    }

    readonly Store store=Store.Default();
    readonly CancellationTokenSource shutdown=new();
    Entry[] entries=[];
    Entry? selected;
    Plugin? engine;
    bool syncing,catalogReady;
    string? lastAttempt;
    DateTime hostUpdated;
    (Plugin plugin,Status status)? pendingMigration;
    readonly Dictionary<string,TextBlock> labels=new();
    readonly Dictionary<string,Border> channels=new();
    const string BetaCaution="测试版插件可能存在未知的问题，请谨慎使用。";
    const string LocalCaution="本地插件会在 MAA 中运行，请仅安装来源可信的 ZIP。";
    FrameworkUpdate? offer;
    bool checking;
    CancellationTokenSource? downloading;

    async void OnLoad(object sender,RoutedEventArgs e)
    {
        ShowHelp();
        if(!store.FromDisk) _=CheckFramework();
        var previous=store.Cached();
        if(previous!=null) LoadEntries(previous);
        await Search(false);
        if(!shutdown.IsCancellationRequested) await Sync();
        if(!shutdown.IsCancellationRequested) watcher.Start();
    }

    void ShowHelp()
    {
        Articles.Children.Clear();
        Supported.Text=store.FromDisk?"本地测试模式 · 从安装器旁的 local-plugins 读取插件。":"插件目录来自 LoidInfinity/Maa-Maybe-Useless 的 plugins 分支。";
        AddSection("01   选择目录","用下拉菜单切换副本或拖入 MAA.exe。「启动 MAA」和「关闭 MAA」仅针对当前目录。关闭前请保存设置并停止任务。若 MAA 正在更新，请等待更新结束。");
        AddSection("02   安装与共存","左侧选择插件，点击右侧安装按钮。安装器会校验 SHA-256 并备份原版文件。插件共用一套运行环境。首次安装自动配置，普通更新只替换选中的插件。卸载最后一个插件后恢复原版 MAA。");
        AddSection("03   共享运行环境","MMU 会核对所有已安装插件的接口和最低版本。需要新环境时会随插件升级，也可点击「更新环境」单独升级。");
        AddSection("04   同步与还原","点击插件目录右上角的刷新按钮检查新插件和更新。网络不可用时会使用缓存。卸载不需要下载。保留 maamaybeuseless 下的插件和备份。已适配的 MAA 更新完成后，MMU 会在目标程序退出时自动迁移。");
        AddSection("05   版本与更新",BetaCaution+" 请在「软件更新」中查看 MMU 的新版本及更新说明。"+(store.FromDisk?"本地预览版只支持手动检查。":"确认后才会下载更新并重启 MMU。"));
        AddSection("06   冲突排查","选择标红的插件可查看具体原因。其他插件仍可独立操作。共享环境或备份异常时，请先核对 MAA 目录。"+
            (store.FromDisk?"本地测试版同号构建不同时，核对校验值后可点击「切换构建」。旧目录会另行保留。":""));
        AddSection("07   导入本地插件","点击「打开本地插件目录」，将符合 MMU 协议的 ZIP 直接复制到打开的文件夹，无需解压。点击插件目录右上角的刷新按钮，再选择插件安装。保留已装版本的 ZIP 供更新和卸载使用。上方的「已安装插件目录」按钮可查看当前 MAA 的安装文件。"+LocalCaution);
        AddSection("08   MAA 更新后迁移","保持 MMU 打开或在更新后启动 MMU。检测到支持的新版 MAA 后，退出目标 MAA 即自动迁移已校验的插件。旧备份保留在 preserved- 目录。无需卸载重装。");
        if(selected!=null)
            foreach(var (line,i) in selected.Help.Select((line,i)=>(line,i)))
                AddSection($"{selected.Name}   ·   {i+1:00}",line);
    }

    async void SyncClick(object sender,RoutedEventArgs e)=>await Sync(true);
    async Task Sync(bool manual=false)
    {
        if(syncing||busy)return;
        syncing=true;
        UpdateButtonState();
        MaaButton.IsEnabled=false;
        Reload.IsEnabled=false;
        Retry.Visibility=Visibility.Collapsed;
        SyncState.Text=store.FromDisk?"读取本地目录…":"正在同步 GitHub…";
        SyncDot.SetResourceReference(ShapeFill,"Accent");
        NoText.Text=store.FromDisk?"正在检查本地插件…":"正在从 GitHub 获取插件目录…";
        try
        {
            var result=await Task.Run(()=>store.Sync(shutdown.Token));
            if(shutdown.IsCancellationRequested)return;
            SyncState.Text=store.FromDisk?"本地测试 · 已加载":result.Offline?"离线 · 使用缓存":"GitHub · 已同步";
            SyncState.ToolTip=store.FromDisk?store.Root:result.Warning??"LoidInfinity/Maa-Maybe-Useless  ·  plugins";
            SyncDot.SetResourceReference(ShapeFill,result.Offline?"Warn":"Good");
            int imports=result.Catalog.Plugins.Count(p=>p.Releases.Any(r=>r.LocalFile!=null));
            if(imports!=0) SyncState.Text+=$"\n本地 ZIP  ·  {imports} 个插件";
            if(store.ImportErrors.Length!=0)
            {
                var details=string.Join("\n",store.ImportErrors.Take(8));
                SyncState.Text+=$"\n{store.ImportErrors.Length} 个导入问题";
                SyncState.ToolTip=details;
                SyncDot.SetResourceReference(ShapeFill,"Warn");
                if(manual) MessageBox.Show(this,details,"MMU · 本地插件导入提示",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            if(!busy)
            {
                catalogReady=true;
                LoadEntries(result.Catalog);
                await Select(Input.Text,false);
            }
        }
        catch(Exception ex) when(!shutdown.IsCancellationRequested)
        {
            SyncState.Text=store.FromDisk?"本地目录异常":"GitHub · 同步失败";
            SyncState.ToolTip=ex.GetBaseException().Message;
            SyncDot.SetResourceReference(ShapeFill,"Warn");
            NoText.Text=ex.Message;
            Retry.Visibility=Visibility.Visible;
        }
        catch(OperationCanceledException) {}
        catch(Exception) when(shutdown.IsCancellationRequested) {}
        finally {syncing=false;Reload.IsEnabled=!busy;PaintProcess(maa);UpdateButtonState();}
        await AutoMigrate();
    }
    void LoadEntries(Catalog catalog)
    {
        entries=catalog.Plugins;
        selected=entries.FirstOrDefault(x=>x.Id==selected?.Id)??entries[0];
        NoCatalog.Visibility=Visibility.Collapsed;
        Count.Text=$"插件目录  ·  {entries.Length}";
        RenderChoices();
        ShowCard();
    }
    void RenderChoices()
    {
        Choices.Children.Clear();
        labels.Clear();
        channels.Clear();
        foreach(var item in entries)
        {
            var panel=new StackPanel{Width=138};
            var heading=new TextBlock{Text=(item.Latest.LocalFile==null?"":"[本地] ")+item.Name,FontSize=15,FontWeight=FontWeights.DemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
            heading.SetResourceReference(TextBlock.ForegroundProperty,selected==item?"Accent":"Ink");
            var line=new DockPanel{Margin=new Thickness(0,6,0,0)};
            var chip=new Border{CornerRadius=new CornerRadius(3),Padding=new Thickness(5,1,5,1),
                Margin=new Thickness(0,0,8,0),Child=new TextBlock{FontSize=11}};
            channels[item.Id]=chip;
            PaintChannel(chip,item.Latest.Manifest.Version);
            var label=new TextBlock{Text="正在检查…",Style=(Style)FindResource("Caption"),FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis};
            labels[item.Id]=label;
            line.Children.Add(chip);line.Children.Add(label);
            panel.Children.Add(heading);panel.Children.Add(line);
            var button=new Button{Content=panel,ToolTip=item.Summary,Margin=new Thickness(0,1,0,4),Padding=new Thickness(4,8,4,8)};
            button.SetResourceReference(BackgroundProperty,selected==item?"AccentSoft":"Surface");
            button.SetResourceReference(BorderBrushProperty,selected==item?"Accent":"Rule");
            button.Click+=async (_,_)=>{
                if(busy||selected==item)return;
                selected=item;RenderChoices();ShowCard();await Select(Input.Text,false);
            };
            Choices.Children.Add(button);
        }
    }
    static void PaintChannel(Border chip,string version)
    {
        bool beta=Maybe.PluginVersion.IsPrerelease(version);
        var text=(TextBlock)chip.Child;
        text.Text=beta?"测试版":"稳定版";
        text.SetResourceReference(TextBlock.ForegroundProperty,beta?"Warn":"Good");
        chip.SetResourceReference(Border.BackgroundProperty,beta?"WarnSoft":"GoodSoft");
        chip.ToolTip="v"+version;
    }
    static Release TargetRelease(Plugin plugin,Status status) =>
        status is {State:Mode.Upgrade,Host:{} host} ? plugin.Upgrade(host)?.Release??plugin.Release : plugin.Release;

    void DisplayRelease(Release release,string? installed=null)
    {
        string version=release.Manifest.Version;
        bool beta=Maybe.PluginVersion.IsPrerelease(version);
        bool previousBeta=installed!=null && Maybe.PluginVersion.IsPrerelease(installed);
        PaintChannel(ChannelBadge,version);
        string previous=installed!=null && installed!=version?$"已装 v{installed}  →  ":"";
        PluginVersion.Text=$"{previous}v{version}   ·   {release.Bytes/1048576.0:0.##} MB";
        if(release.LocalFile!=null) PluginVersion.Text+="   ·   本地 ZIP";
        PluginVersion.ToolTip=release.LocalFile??PluginVersion.Text;
        WarningText.Text=beta?BetaCaution:previousBeta?"当前安装的是测试版，可能存在未知的问题，请谨慎使用。":"";
        if(release.LocalFile!=null) WarningText.Text+=LocalCaution;
        BetaWarning.Visibility=WarningText.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
    }
    void ShowCard()
    {
        if(selected==null)return;
        Card.Visibility=Visibility.Visible;
        PluginTitle.Text=selected.Name;
        Summary.Text=selected.Summary;
        Shield.Visibility=selected.Icon=="shield"?Visibility.Visible:Visibility.Collapsed;
        GenericIcon.Text=selected.Icon switch { "training"=>"\uE7BE", "recognition"=>"\uE721", _=>"\uE74C" };
        GenericIcon.Visibility=selected.Icon=="shield"?Visibility.Collapsed:Visibility.Visible;
        PluginTitle.ToolTip=selected.Name;
        Summary.ToolTip=selected.Summary;
        DisplayRelease(selected.Latest);
        Details.Children.Clear();
        foreach(var line in selected.Details)
        {
            var row=new DockPanel{Margin=new Thickness(0,4,0,8)};
            var dot=new System.Windows.Shapes.Ellipse{Width=6,Height=6,Margin=new Thickness(2,8,12,0),VerticalAlignment=VerticalAlignment.Top};
            dot.SetResourceReference(ShapeFill,"Accent");
            row.Children.Add(dot);
            row.Children.Add(new TextBlock{Text=line,TextWrapping=TextWrapping.Wrap,LineHeight=22});
            Details.Children.Add(row);
        }
        Details.Children.Add(new TextBlock{Style=(Style)FindResource("Caption"),TextWrapping=TextWrapping.Wrap,
            Margin=new Thickness(20,5,0,0),Text=$"MAA  ·  Windows x64   {selected.Supported}"});
        ShowHelp();
    }
    void OnClosing(object? sender,CancelEventArgs e)
    {
        if(busy) { e.Cancel=true;return; }
        token++;
        shutdown.Cancel();
        watcher.Stop();
        typed.Stop();
    }
    void Exit(object sender,RoutedEventArgs e)=>Close();
    void Minimize(object sender,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    void ToggleSize(object sender,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Normal?WindowState.Maximized:WindowState.Normal;

    void SwitchTheme(object sender,RoutedEventArgs e)
    {
        dark=!dark;
        foreach(var (name,color) in new Dictionary<string,string>{
            ["Surface"]="#202226",["Ink"]="#EDF2F7",["Secondary"]="#BBC5CF",["Weak"]="#A7B3BF",
            ["Rule"]="#414750",["Fill"]="#2A2E35",["Accent"]="#60B9FF",["AccentSoft"]="#193C59",
            ["Good"]="#66D5B0",["GoodSoft"]="#123F36",["Warn"]="#FFCE73",["WarnSoft"]="#42331D",
            ["Bad"]="#FF9999",["BadSoft"]="#48292E"})
        {
            if(dark) Resources[name]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            else Resources.Remove(name);
        }
        Theme.Content=dark?"\uE706":"\uE708";
        Theme.ToolTip=dark?"切换浅色模式":"切换深色模式";
        if(shown!=null && !busy) Paint(shown);
    }

    void ChangeTab(object sender,RoutedEventArgs e)
    {
        if(PageUpdate==null) return;
        PageMain.Visibility=TabMain.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        PageHistory.Visibility=TabHistory.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        PageHelp.Visibility=TabHelp.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        PageUpdate.Visibility=TabUpdate.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        if(TabHistory.IsChecked==true) RenderLog();
    }
    string UpdateScope=>store.FromDisk?"本地预览版不会替换程序。":"更新只替换 MMU，保留 MAA、插件和个人设置。";

    void ShowCurrentNotes()
    {
        ReleaseTitle.Text="本版本更新内容";
        ReleaseNotes.Text=
            "•  支持 MAA 6.24.0。检测到新版 MAA 时，退出目标程序后自动迁移兼容插件，并为新版本重新建立备份。\n\n"+
            "•  单个插件的安装记录异常时，其他插件仍可安装、更新和卸载。\n\n"+
            "•  插件详情会显示文件名、版本或校验值，方便定位冲突。共享组件或备份异常会单独标明。"+
            "\n\n•  可打开本地插件目录，复制 MMU 插件 ZIP 后刷新列表，确认来源后再安装。"+
            (store.FromDisk?"\n\n•  本地测试插件支持确认后切换同版本构建，并保留旧目录。":"");
    }
    void UpdateButtonState()
    {
        bool working=downloading!=null;
        CheckButton.IsEnabled=!checking && !working;
        CheckText.Text=checking?"检查中…":"检查更新";
        InstallButton.Visibility=offer!=null && !working && !store.FromDisk ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.IsEnabled=!checking && !busy && !syncing;
        UpdateDot.Visibility=UpdateNotice.Visibility=offer!=null?Visibility.Visible:Visibility.Collapsed;
        UpdateNotice.Text=offer==null?"":$"发现新版 v{offer.Version}";
        CancelButton.Visibility=DownloadBar.Visibility=working ? Visibility.Visible : Visibility.Collapsed;
    }

    async void OpenUpdate(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        TabUpdate.IsChecked=true;
        if(offer==null)await CheckFramework();
    }
    async void CheckClick(object sender,RoutedEventArgs e)=>await CheckFramework();

    async Task CheckFramework()
    {
        if(busy || checking || shutdown.IsCancellationRequested)return;
        checking=true;
        UpdateButtonState();
        UpdateTitle.Text="正在检查更新…";
        UpdateHint.Text=UpdateScope;
        UpdateIcon.Text="\uE72C";
        UpdateIcon.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
        UpdateStatus.Text="正在从 GitHub 获取 MMU 版本信息。";
        try
        {
            var found=await SelfUpdate.CheckAsync(shutdown.Token);
            if(shutdown.IsCancellationRequested)return;
            offer=found;
            CheckedAt.Text=$"上次检查  {DateTime.Now:MM-dd HH:mm}";
            UpdateNotes.ScrollToTop();
            if(found==null)
            {
                UpdateTitle.Text="已是最新版本";
                UpdateIcon.Text="\uE73E";
                UpdateIcon.SetResourceReference(TextBlock.ForegroundProperty,"Good");
                UpdateStatus.Text=SelfUpdate.SourceStatus.Length==0?"没有发现更新的 MMU 版本。":SelfUpdate.SourceStatus;
                ShowCurrentNotes();
            }
            else
            {
                UpdateIcon.Text="\uE896";
                UpdateTitle.Text=$"发现新版本 v{found.Version}";
                string channel=found.FromFeed?"发布渠道未标明":found.Prerelease?"预发行版":"稳定版";
                UpdateStatus.Text=$"{channel}   ·   Windows x64   ·   {found.Bytes/1048576.0:0.##} MB"+
                    (found.FromFeed?"\n"+SelfUpdate.SourceStatus:"");
                ReleaseTitle.Text=string.IsNullOrWhiteSpace(found.Title)?"更新说明":found.Title;
                ReleaseNotes.Text=string.IsNullOrWhiteSpace(found.Notes)?"此版本未提供更新说明。":found.Notes.Trim();
            }
        }
        catch(Exception ex)
        {
            if(shutdown.IsCancellationRequested)return;
            UpdateIcon.Text="\uE7BA";
            UpdateIcon.SetResourceReference(TextBlock.ForegroundProperty,"Warn");
            UpdateTitle.Text="检查更新失败";
            UpdateStatus.Text=SelfUpdate.SourceStatus.Length>0 ? SelfUpdate.SourceStatus :
                ex is OperationCanceledException?"连接超时，请稍后重试。":ex.GetBaseException().Message;
            offer=null;
            ShowCurrentNotes();
        }
        finally
        {
            checking=false;
            UpdateButtonState();
        }
    }

    void CancelDownload(object sender,RoutedEventArgs e)
    {
        CancelButton.IsEnabled=false;
        UpdateHint.Text="正在取消下载…";
        downloading?.Cancel();
    }

    async void InstallUpdate(object sender,RoutedEventArgs e)
    {
        if(store.FromDisk || busy || checking || syncing || offer is not {} update)return;
        string caution=update.FromFeed?"GitHub 订阅源未标明是否为预发行版，请谨慎使用。\n\n":update.Prerelease?"这是预发行版，可能存在未知的问题，请谨慎使用。\n\n":"";
        if(MessageBox.Show(this,$"{caution}下载并安装 MMU v{update.Version}？\n\n安装后将自动重启 MMU。MAA、插件和个人设置会保留。",
                "MMU 软件更新",MessageBoxButton.OKCancel,update.Prerelease?MessageBoxImage.Warning:MessageBoxImage.Question,
                MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        busy=true;
        ++token;
        typed.Stop();
        using var download=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        downloading=download;
        CancelButton.IsEnabled=true;
        Navigation.IsEnabled=RefreshButton.IsEnabled=false;
        DownloadBar.Value=0;
        UpdateHint.Text="正在连接 GitHub…";
        UpdateButtonState();
        var progress=new Progress<int>(n=>{
            if(downloading!=download || download.IsCancellationRequested)return;
            DownloadBar.Value=Math.Clamp(n,0,100);
            CancelButton.IsEnabled=n<96;
            UpdateHint.Text=n switch {
                <96=>$"正在下载 MMU   {n}%",
                <98=>"正在核对程序版本…",
                _=>"更新包已通过校验，即将重启 MMU…"
            };
        });
        bool restart=false;
        try
        {
            await SelfUpdate.InstallAsync(update,progress,download.Token);
            restart=true;
        }
        catch(OperationCanceledException)
        {
            UpdateHint.Text=download.IsCancellationRequested?"已取消更新。":"下载超时，请检查网络后重试。";
        }
        catch(Exception ex)
        {
            UpdateHint.Text="未能完成更新。"+ex.GetBaseException().Message;
        }
        finally
        {
            downloading=null;
            busy=false;
            Navigation.IsEnabled=RefreshButton.IsEnabled=true;
            UpdateButtonState();
        }
        if(restart)Application.Current.Shutdown();
        else await Inspect(Input.Text,false);
    }

    void AddSection(string title,string content)
    {
        Articles.Children.Add(new TextBlock{Text=title,FontWeight=FontWeights.DemiBold});
        Articles.Children.Add(new TextBlock{Text=content,TextWrapping=TextWrapping.Wrap,LineHeight=22,
            Style=(Style)FindResource("Caption"),Margin=new Thickness(0,5,0,15)});
    }

    void Editing()
    {
        typed.Stop();
        ++token;
        pendingMigration=null;
        shown=null;
        ActionButton.IsEnabled=false;
        RuntimePanel.Visibility=Visibility.Collapsed;
        Extra.Visibility=Visibility.Collapsed;
        PaintBadge("检测中","Weak","Fill");
        MaaVersion.Text="";
        PaintProcess(null);
        Message.Text="正在检查 MAA 目录…";
        Message.ToolTip=null;
        Message.SetResourceReference(TextBlock.ForegroundProperty,"Secondary");
    }
    void PathChanged(object sender,TextChangedEventArgs e)
    {
        if(ignore || !IsLoaded || busy) return;
        Editing();
        typed.Start();
    }
    void PathFocus(object sender,KeyboardFocusChangedEventArgs e)=>PathFrame.SetResourceReference(Border.BorderBrushProperty,"Accent");
    void PathBlur(object sender,KeyboardFocusChangedEventArgs e)=>PathFrame.SetResourceReference(Border.BorderBrushProperty,"Rule");
    async void PathKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Enter){e.Handled=true;await Select(Input.Text,true);}
    }

    async Task Search(bool explicitSearch)
    {
        if(busy) return;
        Editing();
        var seq=token;
        Footer.Text="正在查找 MAA…";
        try
        {
            var found=await Task.Run(()=>Discovery.Search());
            if(seq!=token) return;
            paths=found;
            await Select(found.FirstOrDefault()??Input.Text,false);
            if(seq==token-1 && explicitSearch && found.Count>1) ShowDirectories(this,new RoutedEventArgs());
        }
        catch(Exception ex)
        {
            if(seq==token) { Paint(new("","",Mode.Invalid,"查找失败。"+ex.Message)); Footer.Text="可手动指定路径"; }
        }
    }
    async Task Select(string text,bool remember)
    {
        if(busy) return;
        Editing();
        ignore=true;
        try {Input.Text=text; Input.CaretIndex=0;} finally {ignore=false;}
        await Inspect(text,remember);
    }
    async Task Inspect(string input,bool remember,string? result=null)
    {
        var sequence=token;
        var list=entries;
        var focus=selected;
        var (results,process)=await Task.Run(()=>(Package.InspectTogether(()=>list.Select(item=>{
            var p=Plugin.Select(item,store,input);
            return (p,s:p.Read(input));
        }).ToArray()),MaaProcess.Read(input)));
        if(sequence!=token) return;
        PaintProcess(process);
        hostUpdated=process==null ? default : File.GetLastWriteTimeUtc(process.Exe);
        pendingMigration=null;
        ListButton.IsEnabled=paths.Count>0;
        if(focus==null)
        {
            Footer.Text=paths.Count==0?"可拖入 MAA.exe 或安装目录":$"已识别 {paths.Count} 个 MAA 目录";
            return;
        }
        foreach(var (p,s) in results)
        {
            var label=labels[p.Id];
            PaintChannel(channels[p.Id],TargetRelease(p,s).Manifest.Version);
            label.Text=s.Label;
            label.ToolTip=$"v{s.Receipt?.Version??p.Info.Version}   ·   {s.Label}\n{s.Message}";
            label.SetResourceReference(TextBlock.ForegroundProperty,s.State switch{
                Mode.Conflict or Mode.EnvironmentConflict=>"Bad",
                Mode.Installed=>"Good", Mode.Clean or Mode.Invalid=>"Secondary", _=>"Warn"});
        }
        var chosen=results.First(x=>x.p.Id==focus.Id);
        engine=chosen.p;
        DisplayRelease(TargetRelease(engine,chosen.s),chosen.s.Receipt?.Version);
        // The process may have exited or started while the plugin files were checked.
        var status=process==null ? chosen.s : chosen.s with {Running=process.Running || process.Updating};
        shown=status;
        if(process is {Running:false,Updating:false})
            foreach(var (plugin,candidate) in results)
                if(candidate.Allows(Operation.Migrate)) {pendingMigration=(plugin,candidate);break;}
        if(status.Version!="" && status.State!=Mode.Invalid)
        {
            if(!paths.Contains(status.Root,StringComparer.OrdinalIgnoreCase)) paths.Add(status.Root);
            if(remember) Discovery.Remember(status.Root);
        }
        ListButton.IsEnabled=paths.Count>0;
        Input.ToolTip=status.Root==""?"可直接粘贴 MAA.exe 或文件夹的完整路径":status.Root;
        Footer.Text=paths.Count switch {
            0=>"可拖入 MAA.exe 或安装目录",
            1=>"已识别 1 个 MAA 目录",
            _=>$"已识别 {paths.Count} 个 MAA 目录，可在上方切换"
        };
        Paint(status);
        if(result!=null) { Message.Text=result;Message.ToolTip=result;Message.SetResourceReference(TextBlock.ForegroundProperty,"Good"); }
        await AutoMigrate();
    }

    async Task AutoMigrate()
    {
        if(!catalogReady || busy || syncing || shutdown.IsCancellationRequested || pendingMigration is not {} pending) return;
        var key=pending.status.Root+"|"+pending.status.Version+"|"+pending.status.Runtime!.Fingerprint;
        if(key==lastAttempt) return;
        lastAttempt=key;
        await Run(Operation.Migrate,pending);
    }
    void PaintBadge(string label,string tone,string fill)
    {
        BadgeText.Text=label;
        BadgeText.SetResourceReference(TextBlock.ForegroundProperty,tone);
        BadgeDot.SetResourceReference(ShapeFill,tone);
        Badge.SetResourceReference(Border.BackgroundProperty,fill);
    }
    static DependencyProperty ShapeFill=>System.Windows.Shapes.Shape.FillProperty;
    void Paint(Status s)
    {
        RuntimePanel.Visibility=s.Runtime==null ? Visibility.Collapsed : Visibility.Visible;
        if(s.Runtime is {} runtime)
        {
            RuntimeText.Text=s.State switch {
                Mode.EnvironmentRepair=>$"v{runtime.Current}  ·  需修复",
                _ when runtime.Current==null && runtime.Required==null=>"未配置",
                _ when runtime.Current==null=>$"v{runtime.Required}  ·  首次安装时配置",
                _ when runtime.Upgrade!=null=>$"v{runtime.Current}  →  v{runtime.Upgrade}",
                _=>$"v{runtime.Current}  ·  {runtime.Users} 个插件共用"
            };
            RuntimePanel.ToolTip=$"API {Extension.Current}　最低版本 v{engine?.Info.Runtime?.Minimum}\n"+(runtime.Users==0?"尚未安装":runtime.Members);
            RuntimeButton.Visibility=runtime.Upgrade!=null && s.State!=Mode.EnvironmentRepair ? Visibility.Visible : Visibility.Collapsed;
            RuntimeButton.IsEnabled=s.Allows(Operation.UpdateRuntime);
        }
        bool ok=s.State is Mode.Installed;
        var tone=ok?"Good":s.State switch{
            Mode.Clean=>"Secondary",Mode.Invalid or Mode.Conflict or Mode.EnvironmentConflict=>"Bad",_=>"Warn"};
        PaintBadge(s.Label,tone,ok?"GoodSoft":tone switch{"Secondary"=>"Fill","Bad"=>"BadSoft",_=>"WarnSoft"});
        MaaVersion.Text=s.Version!=""?"MAA  v"+s.Version:"";
        var primary=s.Primary;
        ActionText.Text=primary switch{
            Operation.Repair when s.CanSwitchBuild=>"切换构建",
            _ when s.State is Mode.Conflict or Mode.EnvironmentConflict or Mode.Unsupported=>"暂不可用",
            Operation.Migrate=>"迁移插件",
            Operation.RepairRuntime=>"修复环境",
            Operation.Update=>"更新插件",Operation.Repair=>"修复插件", Operation.Uninstall=>"卸载插件",
            _=>"安装插件"
        };
        ActionGlyph.Text=primary switch{
            Operation.Repair=>"\uE90F",Operation.Uninstall=>"\uE74D",_=>ok?"\uE73E":"\uE896"};
        ActionButton.IsEnabled=s.Allows(primary);
        ActionButton.Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(primary==Operation.Uninstall?"#B63434":"#0078D4"));
        Extra.Visibility=(s with {Running=false}).Allows(Operation.Uninstall) && s.State is Mode.Incomplete or Mode.Upgrade?Visibility.Visible:Visibility.Collapsed;
        Extra.Content="卸载";
        Extra.IsEnabled=s.Allows(Operation.Uninstall);
        var wait=s.Running && (s with {Running=false}).Allows(primary);
        var prompt=maa?.Updating==true?"MAA 正在更新，请等待更新结束。":"请先关闭此目录的 MAA，退出后将自动刷新。";
        if(s.State==Mode.Migration) prompt=maa?.Updating==true?"MAA 正在更新，完成后再迁移。":"退出此目录的 MAA 后将自动迁移，无需卸载插件。";
        Message.Text=!wait?s.Message:s.State is Mode.Conflict or Mode.Incomplete?s.Message+"\n"+prompt:prompt;
        MessageScroll.ScrollToTop();
        Message.ToolTip=Message.Text;
        Message.SetResourceReference(TextBlock.ForegroundProperty,wait?"Warn":ok?"Secondary":tone);
    }

    void PaintProcess(MaaProcess? target)
    {
        maa=target;
        var folder=target==null?null:Path.Combine(target.Root,Package.Folder);
        InstalledFolder.Visibility=Directory.Exists(folder)?Visibility.Visible:Visibility.Collapsed;
        InstalledFolder.ToolTip="查看此 MAA 的插件和备份，导入请使用左侧按钮。\n"+folder;
        bool running=target?.Running==true;
        ProcessDot.Visibility=target==null?Visibility.Collapsed:Visibility.Visible;
        ProcessText.Text=target switch { null=>"", {Updating:true}=>"更新中", {Multiple:true}=>"多个进程",
            {Running:true}=>"运行中", _=>"已退出" };
        ProcessDot.SetResourceReference(ShapeFill,target is {CanControl:false}?"Warn":running?"Good":"Weak");
        MaaText.Text=running?"关闭 MAA":"启动 MAA";
        MaaGlyph.Text=running?"\uE71A":"\uE768";
        MaaGlyph.SetResourceReference(TextBlock.ForegroundProperty,running?"Bad":"Accent");
        MaaButton.IsEnabled=!busy && !syncing && target is {CanControl:true};
        MaaButton.ToolTip=target switch {
            null=>"请选择包含 MAA.exe 的有效安装目录",
            {Updating:true}=>"此目录的 MAA 正在更新，请稍后再试。",
            {Multiple:true}=>"此目录有多个 MAA 进程，请先手动退出多余的进程。",
            _=>$"{MaaText.Text}\n{target.Exe}"
        };
    }

    async void ControlMaa(object sender,RoutedEventArgs e)
    {
        if(busy || syncing || maa is not {CanControl:true} target) return;
        var version=shown?.Version;
        var action=target.Running?"关闭 MAA":"启动 MAA";
        busy=true;
        ++token;
        typed.Stop();
        FolderArea.IsEnabled=Choices.IsEnabled=Navigation.IsEnabled=Reload.IsEnabled=RefreshButton.IsEnabled=false;
        RuntimeButton.IsEnabled=ActionButton.IsEnabled=Extra.IsEnabled=false;
        try
        {
            if(target.Running && MessageBox.Show(this,
                $"关闭此目录的 MAA？\n\n{target.Exe}\n\n请先停止正在执行的任务并保存设置。其他目录的 MAA 不受影响。",
                "关闭 MAA",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
            MaaText.Text=target.Running?"正在关闭…":"正在启动…";
            bool done=await Task.Run(()=>target.Execute());
            if(!done)
            {
                if(!target.Running || await Task.Run(()=>MaaProcess.Read(target.Root))!=target) return;
                if(MessageBox.Show(this,
                    $"MAA 仍在运行。请先检查托盘或 MAA 的确认窗口。\n\n{target.Exe}\n进程 ID  {target.Id}\n\n强制结束会中断任务，未保存的设置可能丢失。确定强制结束这个进程吗？",
                    "强制结束 MAA",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                action="强制结束 MAA";
                if(!await Task.Run(()=>target.Execute(force:true))) throw new IOException("进程尚未退出，请稍后刷新。");
            }
            if(version!=null) History.Add(new(DateTimeOffset.Now,action,version,target.Root,true,
                target.Running?"此目录的 MAA 已退出。":"已从所选安装目录启动 MAA。"));
        }
        catch(Exception ex)
        {
            if(version!=null) History.Add(new(DateTimeOffset.Now,action,version,target.Root,false,ex.Message));
            MessageBox.Show(this,ex.Message,action+"未完成",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally
        {
            busy=false;
            Editing();
            FolderArea.IsEnabled=Choices.IsEnabled=Navigation.IsEnabled=Reload.IsEnabled=RefreshButton.IsEnabled=true;
            await Inspect(Input.Text,false);
        }
    }

    async Task Watch()
    {
        if(watching || busy || syncing || typed.IsEnabled || !IsVisible) return;
        var input=Input.Text;
        if(string.IsNullOrWhiteSpace(input)) return;
        var sequence=token;
        var snapshot=maa;
        watching=true;
        try
        {
            // During an updater swap MAA.exe can disappear for a moment.
            var process=await Task.Run(()=>MaaProcess.Read(input));
            if(!busy && sequence==token && maa==snapshot && (process!=snapshot ||
                (process!=null && File.GetLastWriteTimeUtc(process.Exe)!=hostUpdated)))
                await Inspect(input,false);
        }
        catch(Exception ex){Debug.WriteLine(ex.Message);}
        finally {watching=false;}
    }
    async void Refresh(object sender,RoutedEventArgs e)
    {
        if (busy) return;
        TabMain.IsChecked=true;
        if(string.IsNullOrWhiteSpace(Input.Text)) await Search(false); else await Select(Input.Text,false);
    }
    async void AutoFind(object sender,RoutedEventArgs e)=>await Search(true);
    void OpenLocalFolder(object sender,RoutedEventArgs e)=>OpenFolder(store.ImportFolder,true);
    void OpenInstalledFolder(object sender,RoutedEventArgs e)
    {
        if(maa is {} target) OpenFolder(Path.Combine(target.Root,Package.Folder),false);
    }
    void OpenFolder(string path,bool imports)
    {
        try
        {
            Inspection.RejectLink(path);
            if(imports) Directory.CreateDirectory(path);
            if(!Directory.Exists(path)) throw new DirectoryNotFoundException("该目录已不存在，请刷新状态。");
            Process.Start(new ProcessStartInfo(path){UseShellExecute=true,Verb="open"});
            if(imports) Footer.Text="复制 MMU 插件 ZIP 后，点击插件目录右上角刷新。";
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            MessageBox.Show(this,error.Message+"\n"+path,"MMU · 无法打开目录",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
    async void ChooseFolder(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFolderDialog{Title="请选择包含 MAA.exe 的目录",Multiselect=false};
        if(Directory.Exists(shown?.Root)) dlg.InitialDirectory=shown.Root;
        if(dlg.ShowDialog(this)==true) await Select(dlg.FolderName,true);
    }
    void ShowDirectories(object sender,RoutedEventArgs e)
    {
        if(busy || paths.Count==0) return;
        var menu=new ContextMenu { PlacementTarget=PathFrame,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MinWidth=PathFrame.ActualWidth,MaxWidth=ActualWidth-45,Padding=new Thickness(3),
            Background=(Brush)FindResource("Surface"),BorderBrush=(Brush)FindResource("Rule")};
        foreach(var path in paths)
        {
            string? ver;
            try{ver=FileVersionInfo.GetVersionInfo(Path.Combine(path,"MAA.exe")).ProductVersion?.Split('+')[0];}catch{ver=null;}
            var item=new MenuItem{Header=new TextBlock{Text=$"{ver??"未找到"}    {path}",TextTrimming=TextTrimming.CharacterEllipsis},Padding=new Thickness(7,7,10,7),
                IsChecked=string.Equals(shown?.Root,path,StringComparison.OrdinalIgnoreCase),ToolTip=path,
                Foreground=(Brush)FindResource("Ink")};
            item.Click+=async (_,_)=>await Select(path,true);
            menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }

    void DragOverFile(object sender,DragEventArgs e)
    {
        if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;
        e.Effects=busy?DragDropEffects.None:DragDropEffects.Copy;
        e.Handled=true;
    }
    async void DropFile(object sender,DragEventArgs e)
    {
        if(!busy && e.Data.GetData(DataFormats.FileDrop) is string[] {Length:1} values)
        {e.Handled=true; TabMain.IsChecked=true; await Select(values[0],true);}
    }
    async void PrimaryAction(object sender,RoutedEventArgs e)
    {
        if(shown!=null) await Run(shown.Primary);
    }
    async void RuntimeAction(object sender,RoutedEventArgs e)=>await Run(Operation.UpdateRuntime);
    async void Uninstall(object sender,RoutedEventArgs e)=>await Run(Operation.Uninstall);
    async Task Run(Operation op,(Plugin plugin,Status status)? automatic=null)
    {
        var chosen=automatic?.plugin??engine;
        var target=automatic?.status??shown;
        if(busy || syncing || chosen==null || target==null || !target.Allows(op))return;
        var package=op==Operation.Update?chosen.Upgrade(target.Host!)!:chosen;
        var verb=op switch {Operation.Migrate=>"迁移",Operation.RepairRuntime=>"修复",Operation.UpdateRuntime=>"更新",Operation.Update=>"更新",Operation.Install=>"安装",Operation.Repair=>"修复",_=>"卸载"};
        bool switching=op==Operation.Repair && target.CanSwitchBuild;
        if(switching) verb="切换构建";
        var global=op is Operation.UpdateRuntime or Operation.RepairRuntime or Operation.Migrate;
        var subject=op==Operation.Migrate?"MAA 插件":global ? "共享运行环境" : chosen.Entry.Name;
        string explanation=op switch {
            Operation.Migrate=>target.Message,
            Operation.UpdateRuntime or Operation.RepairRuntime=>$"只{verb}共享环境，保留已安装的 {target.Runtime!.Users} 个插件及其版本。",
            Operation.Uninstall when target.Runtime!=null=>target.Runtime.Users==1 ? "将移除最后一个插件及共享环境，恢复原版 MAA。个人配置保留。" : "只卸载此插件，保留其他插件及共享运行环境。",
            Operation.Install when target.Runtime!=null=>target.Runtime.Users==0 ? "首次安装将备份 MAA.dll 和 MaaCore.dll，配置共享环境。" : "将安装此插件，保留其他插件和个人配置。",
            Operation.Update=>"将更新插件，保留原版备份。",
            Operation.Repair when target.CanSwitchBuild=>target.Message+"\n将换用本地目录中的构建。原插件文件夹会保存在 maamaybeuseless 下的 preserved- 目录中。",
            Operation.Repair=>"将用已校验的文件修复插件，保留原版备份。",
            _=>"将校验备份并还原原版文件，移除插件资源。"
        };
        if(target.Runtime is {} rt && op!=Operation.Uninstall)
        {
            var next=op==Operation.UpdateRuntime ? rt.Upgrade : rt.Required;
            explanation+=next==rt.Current && !global ? $"\n运行环境 v{next} 可直接复用。" :
                $"\n共享运行环境  {(rt.Current!=null && rt.Current!=next?"v"+rt.Current+" → ":"")}v{next}  ·  API {Extension.Current}";
        }
        bool local=!global && op!=Operation.Uninstall && package.Release.LocalFile!=null;
        if(!global && op!=Operation.Uninstall)
        {
            var source=package.Release.LocalFile??(store.FromDisk?"本地测试目录":"GitHub · LoidInfinity/Maa-Maybe-Useless");
            explanation+=$"\n\n插件来源  {source}\n版本  v{package.Info.Version}  ·  {package.Release.Bytes/1048576.0:0.##} MB";
        }
        if(!global && op!=Operation.Uninstall && package.Info.Extension!=null)
            explanation+=$"\n接口 API {package.Info.Extension.Api}  ·  "+string.Join("、",package.Info.Extension.Slots.Select(key=>key switch {
                Extension.Panel=>"基建面板",Extension.Submit=>"基建任务",Extension.Progress=>"培养回调",
                Extension.Modes=>"卫戍模式",Extension.OperBox=>"干员识别",_=>key}));
        bool beta=!global && op!=Operation.Uninstall && Maybe.PluginVersion.IsPrerelease(package.Info.Version);
        if(beta) explanation=BetaCaution+"\n\n"+explanation;
        if(local) explanation=$"{LocalCaution}\n插件 ID  {package.Id}\nSHA-256  {package.Release.Sha256}\n\n"+explanation;
        var question=switching?$"切换「{subject}」的本地构建？":$"{verb}「{subject}」？";
        if(automatic==null && MessageBox.Show(this,$"{question}\n\nMAA v{target.Version}\n{target.Root}\n\n{explanation}",
            local?"MMU · 本地插件":beta?"MMU · 测试版插件":"MMU",MessageBoxButton.OKCancel,beta||local?MessageBoxImage.Warning:MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;

        if(automatic==null && (engine!=chosen || shown!=target))return;
        busy=true;
        Reload.IsEnabled=Choices.IsEnabled=false;
        ++token;
        typed.Stop();
        RuntimeButton.IsEnabled=ActionButton.IsEnabled=Extra.IsEnabled=RefreshButton.IsEnabled=FolderArea.IsEnabled=Navigation.IsEnabled=false;
        Progress.Visibility=Visibility.Visible;
        Progress.Value=0;
        var progress=new Progress<(int N,string T)>(p=>{if(busy){Progress.Value=p.N;Message.Text=p.T;}});
        string result;
        bool ok=false;
        try
        {
            void Report(int n,string t)=>((IProgress<(int,string)>)progress).Report((n,t));
            var offset=op==Operation.Uninstall?0:50;
            if(offset>0)
            {
                Report(1,store.FromDisk||local?"校验本地插件…":"检查缓存并从 GitHub 获取插件…");
                await Task.Run(()=>ManagedPlan.Create(chosen,target,op).Fetch(n=>Report(n/2,$"获取组件   {n}%"),shutdown.Token));
            }
            result=await Task.Run(()=>chosen.Apply(target,op,(n,t)=>Report(offset+n*(100-offset)/100,t)));
            ok=true;
        }
        catch(OperationCanceledException){result="插件下载超时，未修改 MAA。请检查网络后重试。";}
        catch(Exception ex){result=ex.Message;}
        finally
        {
            busy=false;Choices.IsEnabled=true;Reload.IsEnabled=!syncing;Progress.Visibility=Visibility.Collapsed;
            RefreshButton.IsEnabled=FolderArea.IsEnabled=Navigation.IsEnabled=true;
        }
        History.Add(new(DateTimeOffset.Now,subject+" · "+verb,target.Version,target.Root,ok,result));
        await Inspect(Input.Text,true,ok?result:null);
        if(!ok && automatic!=null)
        {
            Message.Text="自动迁移未完成。"+result;
            Message.ToolTip=Message.Text;
            Message.SetResourceReference(TextBlock.ForegroundProperty,"Bad");
        }
        else if(!ok) MessageBox.Show(this,result,"操作未完成",MessageBoxButton.OK,MessageBoxImage.Warning);
    }

    void RenderLog()
    {
        Events.Children.Clear();
        var rows=History.Read();
        Empty.Visibility=rows.Count==0?Visibility.Visible:Visibility.Collapsed;
        foreach(var row in rows)
        {
            var content=new StackPanel{Margin=new Thickness(16,12,16,12)};
            var bar=new DockPanel();
            var stamp=new TextBlock{Text=row.At.ToLocalTime().ToString("yyyy-MM-dd  HH:mm:ss"),Style=(Style)FindResource("Caption")};
            DockPanel.SetDock(stamp,Dock.Right);
            bar.Children.Add(stamp);
            var heading=new TextBlock{Text=$"{row.Action}{(row.Ok?"成功":"未完成")}    ·    MAA v{row.Version}",FontWeight=FontWeights.DemiBold};
            heading.SetResourceReference(TextBlock.ForegroundProperty,row.Ok?"Good":"Bad");
            bar.Children.Add(heading);
            content.Children.Add(bar);
            content.Children.Add(new TextBlock{Text=row.Root,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,4)});
            content.Children.Add(new TextBlock{Text=row.Detail,TextWrapping=TextWrapping.Wrap,Style=(Style)FindResource("Caption")});
            var border=new Border{BorderThickness=new Thickness(0,0,0,1),Child=content};
            border.SetResourceReference(Border.BorderBrushProperty,"Rule");
            Events.Children.Add(border);
        }
    }
}

internal record LogEntry(DateTimeOffset At,string Action,string Version,string Root,bool Ok,string Detail);
internal static class History
{
    static readonly string PathName=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"maamaybeuseless","history.json");
    public static List<LogEntry> Read()
    {
        try { return File.Exists(PathName) && new FileInfo(PathName).Length<524288?
            JsonSerializer.Deserialize<List<LogEntry>>(File.ReadAllBytes(PathName))?.Where(x=>x!=null).Take(50).ToList()??[]:[]; }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) {return [];}
    }
    public static void Add(LogEntry row)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            File.WriteAllBytes(PathName,JsonSerializer.SerializeToUtf8Bytes(Read().Prepend(row).Take(50)));
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) {Debug.WriteLine(e.Message);}
    }
}
