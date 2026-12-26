using System.IO;
using Microsoft.Win32;

namespace Maybe;

internal static class Discovery
{
    private static readonly string Settings=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"maamaybeuseless","last-path.txt");

    internal static void Remember(string path)
    {
        try
        {
            if (!File.Exists(Path.Combine(path,"MAA.exe"))) return;
            Directory.CreateDirectory(Path.GetDirectoryName(Settings)!);
            File.WriteAllText(Settings,path);
        }
        catch(Exception ex) when(ex is UnauthorizedAccessException or IOException) { }
    }

    // Bounded, non-recursive scan. No account or emulator configuration is read.
    public static List<string> Search(string? current=null)
    {
        var paths=new List<string>();
        var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Probe(string? value)
        {
            if(string.IsNullOrWhiteSpace(value)) return;
            try
            {
                var dir=Inspection.Normalize(value);
                if (dir=="" || !visited.Add(dir) || Path.GetFileName(dir).Equals(".old",StringComparison.OrdinalIgnoreCase)) return;
                if (File.Exists(Path.Combine(dir,"MAA.exe")) && File.Exists(Path.Combine(dir,"MAA.runtimeconfig.json")))
                    paths.Add(dir);
            }
            catch(Exception ex) when(ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException) {}
        }
        void Nearby(string dir)
        {
            if(string.IsNullOrEmpty(dir)) return;
            try
            {
                Probe(dir);
                var opts=new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden};
                foreach(var sub in Directory.EnumerateDirectories(dir,"*MAA*",opts).Take(80)) Probe(sub);
                Probe(Path.Combine(dir,"IndependentBuild"));
            }
            catch(Exception ex) when(ex is UnauthorizedAccessException or IOException or ArgumentException) {}
        }

        Probe(current);
        try { if(File.Exists(Settings) && new FileInfo(Settings).Length<=32768) Probe(File.ReadAllText(Settings)); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {}
        foreach(var path in Inspection.RunningPaths()) Probe(path);
        var baseDir=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        Nearby(baseDir);
        if(Directory.GetParent(baseDir) is { } parent) Nearby(parent.FullName);
        Nearby(Environment.CurrentDirectory);
        foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine})
        {
            try
            {
                using var key=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\MAA.exe");
                Probe(key?.GetValue(null) as string);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) {}
        }
        foreach(var folder in new[]{Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.ProgramFiles,
                                    Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.MyDocuments})
            Nearby(Environment.GetFolderPath(folder));
        Nearby(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"));
        foreach(var drive in DriveInfo.GetDrives())
            if(drive.DriveType==DriveType.Fixed && drive.IsReady) Nearby(drive.RootDirectory.FullName);
        foreach(var found in paths.ToArray()) Probe(Path.Combine(found,"IndependentBuild"));
        return paths;
    }
}
