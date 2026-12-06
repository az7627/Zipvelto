using System.IO;
using System.Security;
using System.Windows;

namespace Zipvelto;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is [ExplorerCommand.Register or ExplorerCommand.Unregister])
        {
            try
            {
                if (e.Args[0] == ExplorerCommand.Register)
                    ExplorerCommand.Apply(ExplorerCommand.SavedSelection());
                else
                    ExplorerCommand.Remove();
                Shutdown();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
            {
                Console.Error.WriteLine(ex.Message);
                Shutdown(1);
            }
            return;
        }

        MainWindow = new MainWindow(e.Args);
        MainWindow.Show();
    }
}
