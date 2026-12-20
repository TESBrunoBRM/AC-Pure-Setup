using System.Text;
using System.Text.RegularExpressions;

namespace AcPure;

internal sealed class Ini
{
    private static readonly Regex Line = new(
        @"^(?<prefix>\s*[^\s;#=][^=]*?\s*=\s*)(?<value>'[^']*'|""[^""]*""|[^;#]*?)(?<suffix>\s*(?:[;#].*)?)$");
    private static readonly Regex Section = new(@"^\s*\[(?<section>[^\]]+)\]\s*(?:[;#].*)?$");
    private string[] lines;
    private readonly bool bom;
    private readonly Dictionary<string, int> positions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> ambiguous = new(StringComparer.OrdinalIgnoreCase);
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public Ini(byte[] bytes)
    {
        bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        lines = Regex.Split(Utf8.GetString(bytes.AsSpan(bom ? 3 : 0)), "(\r\n|\n|\r)");
        Index();
    }

    private void Index()
    {
        positions.Clear();
        ambiguous.Clear();
        string? section = null;
        for (int i = 0; i < lines.Length; i += 2)
        {
            var header = Section.Match(lines[i]);
            if (header.Success)
            {
                section = header.Groups["section"].Value.Trim();
                continue;
            }
            var match = Line.Match(lines[i]);
            if (section is null || !match.Success) continue;
            var key = section + "/" + match.Groups["prefix"].Value.Split('=')[0].Trim();
            if (!positions.TryAdd(key, i)) ambiguous.Add(key);
        }
    }

    public static Ini? Read(string root, string relative)
    {
        var path = SafeFiles.Under(root, relative);
        return File.Exists(path) ? new Ini(SafeFiles.ReadSmall(path)) : null;
    }

    public static Ini? ReadSettings(string root, string relative)
    {
        var path = SafeFiles.Inside(root, relative);
        const int offlineOrRecall = 0x1000 | 0x40000 | 0x400000;
        var attributes = SafeFiles.Attributes(path);
        if (attributes is null || ((int)attributes & offlineOrRecall) != 0) return null;
        return File.Exists(path) ? new Ini(SafeFiles.ReadSmall(path)) : null;
    }

    public bool Has(string key) => positions.ContainsKey(key);

    public string? Get(string key)
    {
        if (ambiguous.Contains(key) || !positions.TryGetValue(key, out int index)) return null;
        return Line.Match(lines[index]).Groups["value"].Value.Trim().Trim('\'', '"');
    }

    public bool SetExisting(string key, string value)
    {
        if (Get(key) is null) return false;
        int index = positions[key];
        var match = Line.Match(lines[index]);
        lines[index] = match.Groups["prefix"].Value + value + match.Groups["suffix"].Value;
        return true;
    }

    public bool SetOrAdd(string key, string value)
    {
        if (Has(key)) return SetExisting(key, value);
        var parts = key.Split('/', 2);
        var headers = new List<int>();
        for (int i = 0; i < lines.Length; i += 2)
        {
            var match = Section.Match(lines[i]);
            if (match.Success && string.Equals(match.Groups["section"].Value.Trim(), parts[0], StringComparison.OrdinalIgnoreCase))
                headers.Add(i);
        }
        if (headers.Count > 1) return false;
        var newline = lines.Length > 1 ? lines[1] : "\r\n";
        var item = parts[1] + "=" + value;
        if (headers.Count == 0)
        {
            var separator = lines[^1].Length == 0 ? "" : newline;
            lines = Regex.Split(string.Concat(lines) + separator + "[" + parts[0] + "]" + newline + item + newline, "(\r\n|\n|\r)");
        }
        else if (headers[0] + 1 == lines.Length)
            lines = [.. lines, newline, item];
        else
        {
            var updated = lines.ToList();
            updated.InsertRange(headers[0] + 2, [item, newline]);
            lines = updated.ToArray();
        }
        Index();
        return true;
    }

    public byte[] Serialize()
    {
        var text = Utf8.GetBytes(string.Concat(lines));
        return bom ? [.. Encoding.UTF8.Preamble, .. text] : text;
    }
}
