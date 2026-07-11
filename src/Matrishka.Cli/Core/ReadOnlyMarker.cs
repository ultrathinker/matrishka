using System.Runtime.InteropServices;

namespace Matrishka.Core;

/// <summary>
/// Cross-platform read-only file attribute helper. On Windows uses <see cref="FileAttributes.ReadOnly"/>;
/// on Unix uses <see cref="UnixFileMode"/> to strip write bits from user/group/other.
/// </summary>
public static class ReadOnlyMarker
{
    /// <summary>Marks the file at <paramref name="path"/> as read-only.</summary>
    public static void Mark(string path)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        }
        else
        {
            UnixFileMode mode = File.GetUnixFileMode(path);
            mode &= ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite);
            File.SetUnixFileMode(path, mode);
        }
    }

    /// <summary>Removes the read-only attribute (or restores user write bit on Unix).</summary>
    public static void Unmark(string path)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        }
        else
        {
            UnixFileMode mode = File.GetUnixFileMode(path);
            mode |= UnixFileMode.UserWrite;
            File.SetUnixFileMode(path, mode);
        }
    }
}
