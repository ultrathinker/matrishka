using System.Diagnostics;
using System.Runtime.InteropServices;
using Matrishka.Logging;

namespace Matrishka.App.Views;

/// <summary>
/// Opens a file or directory in the user's default application / file manager.
///
/// <list type="bullet">
/// <item>Windows — <c>ShellExecute</c> via <c>UseShellExecute = true</c>.</item>
/// <item>macOS   — invokes <c>open &lt;path&gt;</c>.</item>
/// <item>Linux   — invokes <c>xdg-open &lt;path&gt;</c>.</item>
/// </list>
///
/// All errors are swallowed and logged — the caller usually wants click-to-open to be a "nice
/// to have" not a "throw at the user".
/// </summary>
internal static class FileOpener
{
    public static void OpenInDefault(string path)
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                Process.Start(new ProcessStartInfo { FileName = "open", Arguments = $"\"{path}\"", UseShellExecute = false });
            }
            else
            {
                Process.Start(new ProcessStartInfo { FileName = "xdg-open", Arguments = $"\"{path}\"", UseShellExecute = false });
            }
        }
        catch (Exception ex)
        {
            MatrishkaLog.Logger.Warn(ex, "FileOpener: could not open {Path}", path);
        }
    }
}
