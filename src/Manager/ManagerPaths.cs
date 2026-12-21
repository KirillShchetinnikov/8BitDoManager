using System.IO;

namespace BitDo.Manager;

internal static class ManagerPaths
{
    internal static readonly string Data = Resolve(AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    // The per-user MSI owns this one directory. A copied EXE stays portable.
    internal static string Resolve(string executableFolder, string local)
    {
        var installed = Path.Combine(local, "Programs", "8BitDoManager");
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(executableFolder));
        return folder.Equals(installed, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(local, "8BitDoManager") : folder;
    }
}
