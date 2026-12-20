using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AcPure;

internal static class SafeFiles
{
    private static readonly Regex Device = new(@"^(CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Relative(string path)
    {
        var parts = path.Replace('\\', '/').Split('/');
        foreach (var part in parts)
        {
            if (part.Length is 0 or > 255 || part is "." or ".." || part.EndsWith('.') ||
                part.EndsWith(' ') || part.Any(c => char.IsControl(c) || ":*?<>|\"".Contains(c)) ||
                Device.IsMatch(part.Split('.')[0].TrimEnd()))
                throw new InvalidDataException("El archivo contiene una ruta absoluta, reservada o ambigua.");
        }
        return string.Join('/', parts);
    }

    public static string Under(string root, string relative)
    {
        var result = Inside(root, relative);
        CheckAncestors(result);
        return result;
    }

    // Content Manager can read settings from a redirected Windows Documents folder.
    // File changes and game paths always use Under and reject all reparse points.
    public static string Inside(string root, string relative)
    {
        relative = Relative(relative);
        root = Path.GetFullPath(root);
        var result = Path.GetFullPath(Path.Combine(root, relative));
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!result.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Ruta fuera de la carpeta elegida.");
        return result;
    }

    public static void CheckAncestors(string path)
    {
        for (string? item = Path.GetFullPath(path); item is not null; item = Path.GetDirectoryName(item))
        {
            var attributes = Attributes(item);
            if (attributes?.HasFlag(FileAttributes.ReparsePoint) == true)
                throw new InvalidDataException("Se encontró un enlace o un punto de reanálisis en una ruta.");
            if (item != path && attributes is not null && !attributes.Value.HasFlag(FileAttributes.Directory))
                throw new InvalidDataException("Hay un archivo donde se esperaba una carpeta.");
        }
    }

    public static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static bool Exists(string root, string relative) => File.Exists(Under(root, relative));

    public static string? HashFile(string path, FileShare sharing = FileShare.Read)
    {
        var attributes = Attributes(path);
        if (attributes is null) return null;
        if ((attributes.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("El destino no es un archivo ordinario.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, sharing);
        return Hash(stream);
    }

    public static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream));
    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static byte[] ReadSmall(string path, int limit = 1024 * 1024)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new InvalidDataException("Un archivo de configuración excede el tamaño admitido.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}
