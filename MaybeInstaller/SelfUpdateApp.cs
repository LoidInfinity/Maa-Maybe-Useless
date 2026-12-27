using System.Windows;
using System.Windows.Threading;

namespace Maybe;

public partial class App
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if(e.Args is [SelfUpdate.ApplySwitch, ..])
        {
            // This process is the temporary helper. Exit before WPF creates
            // the StartupUri window or starts a plugin sync.
            try { SelfUpdate.Apply(e.Args); }
            catch(Exception ex)
            {
                MessageBox.Show("MMU 更新失败。请保留更新临时目录以便恢复。\n"+ex.Message,
                    "MMU",MessageBoxButton.OK,MessageBoxImage.Error);
                Environment.Exit(1);
            }
            Environment.Exit(0);
            return;
        }
        if(e.Args is [SelfUpdate.FinishSwitch or SelfUpdate.RestoreSwitch, ..])
        {
            // WPF constructs the StartupUri window after OnStartup returns.
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if(MainWindow?.IsLoaded==true && SelfUpdate.Finish(e.Args))
                    MessageBox.Show(MainWindow,"新版本未能正常启动，已恢复更新前的 MMU。",
                        "MMU",MessageBoxButton.OK,MessageBoxImage.Warning);
            }));
        }
        base.OnStartup(e);
    }
}
