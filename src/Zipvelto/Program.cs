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
        return application.Run(new MainWindow(args));
    }
}
