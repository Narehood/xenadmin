using System.Runtime.InteropServices;

namespace XcpNgCenter.Shell.Services;

internal static class ShellConsole
{
    internal static void WriteLine(string value)
    {
        // A Windows GUI process normally starts without console handles. Keep
        // valid inherited handles (including redirected output and NUL) intact.
        var attached = OperatingSystem.IsWindows()
            && GetFileType(GetStdHandle(-11)) == 0
            && AttachConsole(uint.MaxValue);
        try
        {
            if (attached)
            {
                // Acquire stdout after attaching instead of using a cached null writer.
                using var output = new StreamWriter(Console.OpenStandardOutput());
                output.WriteLine(value);
            }
            else
                Console.WriteLine(value);
        }
        finally
        {
            if (attached)
                FreeConsole();
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(nint handle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeConsole();
}
