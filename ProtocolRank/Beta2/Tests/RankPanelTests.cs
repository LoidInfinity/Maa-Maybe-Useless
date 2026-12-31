using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using ProtocolRank;
using MaybeExtension;

internal static class RankPanelTests
{
    internal static void Check(string dir)
    {
        Exception? failure=null;
        var thread=new Thread(()=>{
            try { Exercise(dir); }catch(Exception ex){failure=ex;}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();thread.Join();
        if(failure!=null)throw new Exception("WPF test",failure);
    }
    static void Exercise(string dir)
    {
        static void Expect(bool ok,string title)
        {
            if(!ok)throw new Exception(title);
            Console.WriteLine("OK "+title);
        }
        Directory.CreateDirectory(dir);
        var profile=Path.Combine(dir,Guid.NewGuid().ToString("N")+".json");
        var original=profile;
        var mode=new ComboBox{SelectedValuePath="Key",DisplayMemberPath="Display",Height=32,
            ItemsSource=new[]{new{Key="badge",Display="刷角标（极速模拟）"},new{Key=Plugin.Key,Display="规程等级（解锁 20）"}}};
        var data=new{StrongholdProtocolMode="badge",MiniGameTip="original"};
        mode.SetBinding(ComboBox.SelectedValueProperty,new Binding("StrongholdProtocolMode"){Source=data,Mode=BindingMode.OneWay});
        var normal=new TextBlock{MaxWidth=150};
        normal.SetBinding(TextBlock.TextProperty,new Binding("MiniGameTip"){Source=data});
        var host=new Viewbox{Child=normal};
        var grid=new Grid{Width=280,Height=440,Background=Brushes.White};
        var panel=new StackPanel{Children={mode}};
        Grid.SetRow(host,1);grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        grid.RowDefinitions.Add(new RowDefinition());
        grid.Children.Add(panel);grid.Children.Add(host);
        RankPanel.Attach(mode,()=>profile);RankPanel.Attach(mode,()=>profile);
        var options=panel.Children.OfType<StackPanel>().Single();
        var boxes=options.Children.OfType<CheckBox>().ToArray();
        var help=grid.Children.OfType<ScrollViewer>().Single();
        Expect(boxes.Length==2 && options.Visibility==Visibility.Collapsed && normal.Visibility==Visibility.Visible,"other mode unchanged and no duplicate insertion");
        mode.SelectedIndex=1;
        Expect(options.Visibility==Visibility.Visible && boxes[0].IsChecked==true && boxes[1].IsChecked==false,"default reroll on, continuation off");
        Expect(help.Content is TextBlock{FontSize:12} t && t.Text.Contains("可能节省") && normal.Visibility==Visibility.Collapsed,"small wrapping help");
        grid.Measure(new Size(280,440));grid.Arrange(new Rect(0,0,280,440));grid.UpdateLayout();
        var bmp=new RenderTargetBitmap(280,440,96,96,PixelFormats.Pbgra32);
        bmp.Render(grid);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using(var f=File.Create(Path.Combine(dir,"options.png")))png.Save(f);
        foreach(var box in boxes)
        {
            box.IsChecked=!box.IsChecked;
            box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,box));
        }
        Expect(RankOptions.Read(profile) is {Reroll:false,ContinueAt20:true},"save both options");
        mode.SelectedIndex=0;
        Expect(normal.Visibility==Visibility.Visible && normal.Text=="original" && help.Visibility==Visibility.Collapsed &&
            options.Visibility==Visibility.Collapsed && normal.GetBindingExpression(TextBlock.TextProperty)!=null,"restore stock bound tip");
        profile=Path.Combine(dir,Guid.NewGuid().ToString("N")+".json");
        mode.SelectedIndex=1;
        Expect(boxes[0].IsChecked==true && boxes[1].IsChecked==false,"separate profile");
        profile=original;mode.SelectedIndex=0;mode.SelectedIndex=1;
        Expect(boxes[0].IsChecked==false && boxes[1].IsChecked==true,"reload saved profile");
        File.Delete(original);
        // Exercise the class handler as the host would, without displaying a window.
        Plugin.Entry();
        var liveBox=new ComboBox{SelectedValuePath="Key",DisplayMemberPath="Display",ItemsSource=mode.ItemsSource};
        liveBox.SetBinding(ComboBox.SelectedValueProperty,new Binding("StrongholdProtocolMode"){Source=data,Mode=BindingMode.OneWay});
        var livePanel=new StackPanel{Children={liveBox}};
        var parameters=new System.Windows.Interop.HwndSourceParameters("MMU loaded test")
            {Height=320,Width=280,WindowStyle=0};
        using var source=new System.Windows.Interop.HwndSource(parameters);
        source.RootVisual=livePanel;
        var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
        dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Expect(liveBox.IsLoaded && livePanel.Children.OfType<StackPanel>().Count()==1,"attach on initial data binding before switching");
        liveBox.SelectedIndex=1;
        dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Expect(livePanel.Children.OfType<StackPanel>().Count()==1,"reselecting does not duplicate the panel");
    }
}