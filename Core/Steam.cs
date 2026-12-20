using Microsoft.Win32;

namespace AcPure;

public static class Steam
{
    public static string[] Find(IEnumerable<string>? steamRoots = null)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var steam in (steamRoots ?? WindowsRoots()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steam };
            try
            {
                var path = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(path))
                {
                    var file = KeyValues.Parse(File.ReadAllText(path));
                    if (file.TryGetValue("libraryfolders", out var value) && value is Dictionary<string, object> entries)
                        foreach (var (key, entry) in entries)
                            if (uint.TryParse(key, out _))
                            {
                                var library = entry is Dictionary<string, object> modern
                                    ? modern.GetValueOrDefault("path") as string : entry as string;
                                if (library is not null && Path.IsPathFullyQualified(library)) libraries.Add(library);
                            }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException) { }

            foreach (var library in libraries)
            {
                try
                {
                    var manifest = Path.Combine(library, "steamapps", "appmanifest_244210.acf");
                    if (!File.Exists(manifest)) continue;
                    var file = KeyValues.Parse(File.ReadAllText(manifest));
                    if (file.GetValueOrDefault("AppState") is not Dictionary<string, object> state ||
                        state.GetValueOrDefault("appid") as string != "244210" ||
                        state.GetValueOrDefault("installdir") is not string folder ||
                        SafeFiles.Relative(folder).Contains('/')) continue;
                    var root = Path.GetFullPath(Path.Combine(library, "steamapps", "common", folder));
                    if (IsGame(root)) found.Add(root);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException) { }
            }
        }
        return found.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static bool IsGame(string root)
    {
        return SafeFiles.Exists(root, "acs.exe");
    }

    private static IEnumerable<string> WindowsRoots()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var path in new[]
        {
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath", null) as string,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam")
        })
            if (path is not null && Path.IsPathFullyQualified(path)) yield return path;
    }
}

internal sealed class KeyValues(string text)
{
    private int index;

    public static Dictionary<string, object> Parse(string text) => new KeyValues(text).ReadObject(false, 0);

    private Dictionary<string, object> ReadObject(bool nested, int depth)
    {
        if (depth > 24) throw new InvalidDataException("Steam: estructura VDF inesperada.");
        var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            SkipSpace();
            if (index == text.Length && !nested) return values;
            if (index < text.Length && text[index] == '}' && nested)
            {
                index++;
                return values;
            }
            var key = ReadString();
            SkipSpace();
            if (index < text.Length && text[index] == '{')
            {
                index++;
                if (values.TryAdd(key, ReadObject(true, depth + 1))) continue;
            }
            else if (values.TryAdd(key, ReadString())) continue;
            throw new InvalidDataException("Steam: claves VDF duplicadas.");
        }
    }

    private string ReadString()
    {
        if (index >= text.Length || text[index++] != '"') throw new InvalidDataException("Steam: VDF inválido.");
        var value = new System.Text.StringBuilder();
        while (index < text.Length)
        {
            char c = text[index++];
            if (c == '"') return value.ToString();
            if (c == '\\' && index < text.Length && text[index] is '\\' or '"') c = text[index++];
            value.Append(c);
        }
        throw new InvalidDataException("Steam: texto VDF incompleto.");
    }

    private void SkipSpace()
    {
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]) || text[index] == '\uFEFF') index++;
            else if (text.AsSpan(index).StartsWith("//"))
                while (index < text.Length && text[index] != '\n') index++;
            else break;
        }
    }
}
