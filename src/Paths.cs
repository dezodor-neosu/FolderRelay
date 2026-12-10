using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace FolderRelay;

internal static class Paths
{
    internal static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

    public static Endpoint Resolve(string value, string appDirectory)
    {
        value = Environment.ExpandEnvironmentVariables(value.Trim());
        if (value.StartsWith('='))
        {
            var split = value.IndexOf(@":\", StringComparison.Ordinal);
            if (split < 2)
                throw new IOException(@"Для метки используйте формат =МЕТКА:\Папка.");
            var label = value[1..split];
            var matches = DriveInfo.GetDrives().Where(drive => HasLabel(drive, label))
                .Select(drive => drive.RootDirectory.FullName);
            value = ResolveLabel(label, value[(split + 2)..], matches);
        }
        else if (value == "." || value.StartsWith(@".\") || value.StartsWith("./"))
            value = RelativeTo(appDirectory, value == "." ? "" : value[2..]);
        else if (value.StartsWith(@"~\"))
            value = RelativeTo(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), value[2..]);
        else if (!System.IO.Path.IsPathFullyQualified(value) || value.StartsWith(@"\\?\") || value.StartsWith(@"\\.\"))
            throw new IOException("Укажите полный путь Windows или путь относительно приложения.");

        var full = Normalize(value);
        var driveRoot = System.IO.Path.GetPathRoot(full)!;
        if (driveRoot.StartsWith(@"\\") || new DriveInfo(driveRoot).DriveType == DriveType.Network)
            throw new IOException("Поддерживаются только локальные диски и USB-накопители.");

        CheckDirectoryChain(full);
        var expanded = new StringBuilder(32768);
        var expandedLength = GetLongPathName(full, expanded, expanded.Capacity);
        if (expandedLength > 0 && expandedLength < expanded.Capacity)
            full = Normalize(expanded.ToString());

        if (!GetVolumeInformation(driveRoot, null, 0, out var serial, out _, out _, null, 0))
            throw new IOException($"Не удалось определить том для «{full}».");
        return new Endpoint(full, $@"{serial:X8}:\{full[driveRoot.Length..].ToUpperInvariant()}");
    }

    internal static string ResolveLabel(string label, string relative, IEnumerable<string> matchingRoots)
    {
        var roots = matchingRoots.Take(2).ToArray();
        if (roots.Length != 1)
            throw new IOException(roots.Length == 0 ? $"Том «{label}» недоступен." :
                $"Найдено несколько томов с меткой «{label}».");
        return RelativeTo(roots[0], relative);
    }

    private static bool HasLabel(DriveInfo drive, string label)
    {
        try { return drive.IsReady && Comparer.Equals(drive.VolumeLabel, label); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static string Normalize(string path) => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));

    private static string RelativeTo(string root, string relative)
    {
        if (System.IO.Path.IsPathRooted(relative))
            throw new IOException("После обозначения тома или папки укажите относительный путь.");
        var full = Normalize(System.IO.Path.Combine(root, relative));
        if (!Under(full, Normalize(root)))
            throw new IOException("Относительный путь выходит за пределы исходной папки.");
        return full;
    }

    public static bool Under(string path, string parent) => Comparer.Equals(path, parent) ||
        path.StartsWith(System.IO.Path.EndsInDirectorySeparator(parent) ? parent : parent + "\\",
            StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<string> Parents(string relative)
    {
        for (var index = relative.LastIndexOf('\\'); index >= 0; index = relative.LastIndexOf('\\', index - 1))
            yield return relative[..index];
    }

    public static void CheckDirectoryChain(string path)
    {
        var current = path;
        while (current is not null)
        {
            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Путь «{current}» должен быть обычной папкой.");
            current = System.IO.Path.GetDirectoryName(current);
        }
    }

    public static bool IsTemporary(string name) =>
        name.StartsWith(".folder-relay-", StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(string root, StringBuilder? volumeName, int nameLength,
        out uint serial, out uint maxComponent, out uint flags, StringBuilder? fileSystem, int fsLength);

    [DllImport("kernel32.dll", EntryPoint = "GetLongPathNameW", CharSet = CharSet.Unicode)]
    private static extern int GetLongPathName(string path, StringBuilder result, int length);
}

internal sealed class Patterns(string value)
{
    private readonly Regex[] expressions = value.Split(new[] { '\r', '\n', ';' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(pattern =>
        {
            pattern = pattern.Replace('\\', '/').TrimStart('/');
            var expression = Regex.Escape(pattern)
                .Replace(@"\*\*/", "(?:.*/)?")
                .Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
            var prefix = pattern.Contains('/') ? "^" : "(?:^|/)";
            return new Regex(prefix + expression + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        }).ToArray();

    public bool Empty => expressions.Length == 0;
    public bool Matches(string path) => expressions.Any(expression => expression.IsMatch(path.Replace('\\', '/')));
}


