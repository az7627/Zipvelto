using System.IO;
using System.Runtime.CompilerServices;
using System.Security;

namespace Zipvelto;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is not [ExplorerCommand.Register or ExplorerCommand.Unregister])
            return RunDesktop(args);

        try
        {
            if (args[0] == ExplorerCommand.Register)
                ExplorerCommand.Apply(ExplorerCommand.SavedSelection());
            else
                ExplorerCommand.Remove();
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    // Installation and removal can update the shell without starting WPF in the installer session.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunDesktop(string[] args)
    {
        var application = new App();
        application.InitializeComponent();
        if (args is [var argument, var path] && ExplorerCommand.FindAction(argument) is { } item)
        {
            if (item.Action == ExplorerAction.Open)
                return application.Run(new MainWindow(path));

            // Setting dialogs shown from Explorer are standalone and can close before the progress window exists.
            application.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            application.Startup += (_, _) =>
            {
                var window = ExplorerOperationWindow.Prepare(item, path);
                if (window is null)
                {
                    application.Shutdown();
                    return;
                }
                application.MainWindow = window;
                application.ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
                window.Show();
            };
            return application.Run();
        }
        return application.Run(new MainWindow(args.FirstOrDefault()));
    }
}
