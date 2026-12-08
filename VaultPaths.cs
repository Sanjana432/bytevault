using System.Text.RegularExpressions;

namespace ByteVault;

internal static partial class VaultPaths
{
    private static readonly StringComparison PlatformComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static void NoLinkedAncestors(string path)
    {
        for (DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
        {
            if (directory.LinkTarget is not null ||
                (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0))
                throw new IOException("Symbolic links and reparse points are unavailable: " + directory.FullName);
        }
    }

    public static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Symbolic links and reparse points are unavailable: " + path);
    }

    public static bool HasEntry(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public static bool Contains(string root, string path)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        path = Path.TrimEndingDirectorySeparator(path);
        return path.Equals(root, PlatformComparison) ||
            path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, PlatformComparison);
    }

    public static void ValidateRelative(string? relative)
    {
        if (string.IsNullOrEmpty(relative) || relative.Length > 240)
            throw new InvalidDataException("A file path must contain 1 to 240 characters.");
        foreach (string part in relative.Split('/'))
        {
            if (part.Length == 0 || part.Length > 120 || part is "." or ".." ||
                part[^1] is ' ' or '.' || part.Any(char.IsControl) ||
                part.IndexOfAny(['\\', ':', '<', '>', '"', '|', '?', '*']) >= 0 ||
                ReservedName().IsMatch(part.Split('.', 2)[0]))
                throw new InvalidDataException("Unsupported relative path: " + relative);
        }
    }

    public static string Into(string root, string relative)
    {
        ValidateRelative(relative);
        string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!Contains(root, full)) throw new InvalidDataException("A file path escaped its output directory.");
        return full;
    }

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedName();
}
