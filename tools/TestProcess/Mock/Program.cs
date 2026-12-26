using System.IO;
using System.Windows;
using System.Windows.Threading;

internal static class Program
{
    // Minimal WPF window with normal, hidden-to-tray and cancelled Closing paths.
    // This mock never connects to a real MAA, a device or the network.
    [STAThread]
    static void Main()
    {
        string Local(string name) => Path.Combine(AppContext.BaseDirectory,name);
        if(!File.Exists(Local("mode.txt"))) return;
        var mode=File.ReadAllText(Local("mode.txt"));
        var app=new Application();
        var window=new Window {
            Title="MAA Mock", ShowInTaskbar=mode!="tray", ShowActivated=false,
            Width=100, Height=100, WindowStartupLocation=WindowStartupLocation.Manual,
            Left=-5000, Top=-5000, Opacity=0
        };
        window.Closing+=(_,e)=>{
            File.WriteAllText(Local($"closing-{Environment.ProcessId}"),"requested");
            if(mode=="cancel") e.Cancel=true;
        };
        window.Show();
        if(mode=="tray") window.Hide();

        // Exit even when the test runner crashes or is interrupted.
        var deadline=DateTime.UtcNow.AddSeconds(60);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
        timer.Tick+=(_,_)=>{
            if(DateTime.UtcNow>deadline || File.Exists(Local("done"))) Environment.Exit(0);
        };
        timer.Start();
        File.WriteAllText(Local($"ready-{Environment.ProcessId}"),Environment.CurrentDirectory);
        app.Run();
    }
}
