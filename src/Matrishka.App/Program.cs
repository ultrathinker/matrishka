using System.Runtime.InteropServices;
using Avalonia;
using Matrishka;
using Matrishka.Logging;

namespace Matrishka.App;

/// <summary>
/// Entry point — dispatches to GUI when invoked without arguments, otherwise routes to the
/// CLI runner shared with the headless build.
/// </summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        MatrishkaLog.Initialize(AppSettings.Load());
        try
        {
            if (args.Length == 0)
            {
                return RunGui(args);
            }

            // CLI invocation. The exe is built as WinExe (no console window on Windows), so
            // attach to the parent console so stdout/stderr go where the user expects.
            if (OperatingSystem.IsWindows())
            {
                AttachConsole(AttachParentProcess);
            }

            return CliRunner.RunAsync(args).GetAwaiter().GetResult();
        }
        finally
        {
            MatrishkaLog.Shutdown();
        }
    }

    private static int RunGui(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            MatrishkaLog.Logger.Fatal(e.ExceptionObject as Exception, "Unhandled AppDomain exception (IsTerminating={IsTerm})", e.IsTerminating);
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            MatrishkaLog.Logger.Error(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return 0;
        }
        catch (Exception ex)
        {
            MatrishkaLog.Logger.Fatal(ex, "GUI failed to start");
            // No console attached in GUI-on-Windows path; fall back to console error if
            // anything is listening.
            if (OperatingSystem.IsWindows()) AttachConsole(AttachParentProcess);
            Console.Error.WriteLine($"GUI failed to start: {ex.Message}");
            Console.Error.WriteLine("Run 'matrishka --help' for the CLI.");
            return 1;
        }
    }

    private static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<MatrishkaApp>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    private const int AttachParentProcess = -1;
}
