using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace AcPure;

public static class LocalPure
{
    public const string CspVersion = "0.3.0-preview675";
    public const int CspBuild = 4210;
    private const string ReferenceDll = "178E3FEF2CC08ADE04BA37624F277DA07EDB0C633B2F4AF3D7695202C2E4C645";
    private const long ZipSize = 2807126274;
    private const string Prefix = "Pure 3.21/";
    private static readonly string[] Roots = ["apps", "content", "extension", "system"];
    private static readonly string[] Folders = [
        "apps/lua/PureConfig/", "apps/lua/PurePlanner/", "apps/lua/PurePP/",
        "extension/config-ext/Pure/", "extension/config-ext/PurePlanner/", "extension/config-ext/PureShaders/",
        "extension/lua/pp-filters/pure/", "extension/weather/pure/", "extension/weather/Pure LCS/",
        "extension/weather-controllers/pureCtrl/", "extension/weather-controllers/pureCtrl static/",
        "system/cfg/ppfilters/pure_scripts/", "system/cfg/ppfilters/purelcs_scripts/"
    ];
    private static readonly string[] Exact = [
        "content/gui/icons/Sol Planner_OFF.png", "content/gui/icons/Sol Planner_ON.png",
        "system/cfg/ppfilters/pure.ini", "system/cfg/ppfilters/pureCandy.ini", "system/cfg/ppfilters/pureHDR.ini",
        "system/cfg/ppfilters/pureLinear.ini", "system/cfg/ppfilters/pureVR.ini"
    ];
    private static readonly Regex WeatherResources = new(
        @"\Acontent/weather/sol_(00_no_clouds|01_clear|02_few_clouds|03_scattered_clouds|04_windy|05_broken_clouds|06_overcast|11_mist|12_fog|21_haze|22_dust|23_sand|24_smoke|31_light_drizzle|32_drizzle|33_heavy_drizzle|34_light_rain|35_rain|36_heavy_rain|41_light_thunderstorm|42_thunderstorm|43_heavy_thunderstorm|44_squalls|45_tornado|46_hurricane|51_light_snow|52_snow|53_heavy_snow|54_light_sleet|55_sleet|56_heavy_sleet|57_hail)/",
        RegexOptions.CultureInvariant);

    internal static bool Allowed(string path) => Exact.Contains(path) ||
        Folders.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal)) ||
        WeatherResources.IsMatch(path);

    public static bool Supports(Installation installation, Diagnosis current) =>
        current.WeatherFiles && SamePreview(installation, current) &&
        !current.SolFiles && !current.GammaFiles && !current.LcsFiles;

    internal static bool SamePreview(Installation installation, Diagnosis current) =>
        current.Csp == CspVersion && current.CspBuild == CspBuild &&
        SafeFiles.HashFile(SafeFiles.Under(installation.GameRoot, "dwrite.dll")) == ReferenceDll;

    public static string? Find(IEnumerable<string> folders)
    {
        foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                SafeFiles.CheckAncestors(folder);
                foreach (var zip in Directory.EnumerateFiles(folder, "*.zip"))
                {
                    var info = new FileInfo(zip);
                    if (info.Length != ZipSize || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (SafeFiles.HashFile(info.FullName) == Packages.PureHighresHash) return info.FullName;
                }
            }
            catch (Exception error) when (Transactions.Expected(error)) { }
        }
        return null;
    }

    public static Plan Prepare(Installation installation, PortableProfile profile, string zip, PackageMedia stage)
    {
        if (profile.Style != "Gamma" || profile.Gamma != "3.21" || profile.Csp != CspVersion || profile.CspBuild != CspBuild)
            throw new InvalidOperationException("La instalación automática de Pure corresponde al perfil Gamma con CSP Preview 675.");
        void Ensure()
        {
            if (!Supports(installation, Inspector.Read(installation)))
                throw new InvalidOperationException("Para instalar Pure automáticamente se requiere el CSP Preview 675 verificado y una instalación libre de Pure y Sol.");
        }
        Ensure();
        var changes = BuildFiles(installation, zip, stage);
        Plan settings = profile.CompareProjected(installation);
        var notes = new List<string> {
            "Pure 3.21 Highres · se reconoció el ZIP local y se prepararon las cuatro carpetas de la guía de Peter Boese.",
            "En el equipo de referencia, los registros muestran CSP Preview 675, Weather FX y las apps de Pure cargados.",
            "La selección de clima y el resultado visual deben comprobarse en una Práctica en este PC."
        };
        notes.AddRange(settings.Notes);
        var batch = changes.Concat(settings.Changes).ToArray();
        return new Plan(installation, "Instalar Pure y aplicar perfil", notes, batch,
            preparedRoot: stage.Root, validatePrerequisites: Ensure,
            refresh: () =>
            {
                var updated = profile.CompareProjected(installation);
                return new Plan(installation, "Instalar Pure y aplicar perfil",
                    notes.Take(3).Concat(updated.Notes).ToArray(), changes.Concat(updated.Changes).ToArray());
            });
    }

    internal static IReadOnlyList<Change> BuildFiles(Installation installation, string zip, PackageMedia stage)
    {
        SafeFiles.CheckAncestors(zip);
        using var source = File.OpenRead(zip);
        if (source.Length != ZipSize || SafeFiles.Hash(source) != Packages.PureHighresHash)
            throw new InvalidDataException("El ZIP no coincide con Pure 3.21 Highres revisado.");
        source.Position = 0;
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, true);
        var files = Packages.Validate(archive);
        var layout = files.Where(file => Roots.Any(root =>
            file.FullName.StartsWith(Prefix + root + "/", StringComparison.Ordinal))).ToArray();
        if (layout.Length == 0 || layout.Any(file => !Allowed(file.FullName[Prefix.Length..])))
            throw new InvalidDataException("El ZIP de Pure contiene archivos fuera de la lista revisada.");

        var expected = new List<(string File, long Size)>();
        foreach (var entry in layout)
        {
            string path = SafeFiles.Relative(entry.FullName[Prefix.Length..]);
            _ = SafeFiles.Under(installation.GameRoot, path);
            expected.Add((path, entry.Length));
        }
        long bytes = expected.Sum(file => file.Size);
        string? stagingDrive = Path.GetPathRoot(stage.Root);
        string? gameDrive = Path.GetPathRoot(installation.GameRoot);
        if (stagingDrive is not null && gameDrive is not null &&
            FileSpace(stagingDrive) < (string.Equals(stagingDrive, gameDrive, StringComparison.OrdinalIgnoreCase) ? bytes * 2 : bytes))
            throw new IOException("Libera espacio para preparar e instalar Pure. Esta edición necesita unos 5 GB en cada ubicación.");
        if (gameDrive is not null && FileSpace(gameDrive) < bytes)
            throw new IOException("Libera al menos 5 GB en el disco del juego para instalar Pure.");
        ExtractReviewedFolders(zip, stage);
        var changes = new List<Change>();
        foreach (var (file, size) in expected)
        {
            string extracted = stage.File(file);
            if (new FileInfo(extracted).Length != size)
                throw new InvalidDataException("Cambia el tamaño de un archivo al preparar Pure.");
            string after = SafeFiles.HashFile(extracted) ?? throw new InvalidDataException("Falta un archivo de Pure.");
            string? before = SafeFiles.HashFile(SafeFiles.Under(installation.GameRoot, file));
            if (before == after) continue;
            if (before is not null)
                throw new InvalidDataException("Pure coincide con un archivo existente distinto. La instalación guiada permite revisar esa colisión.");
            changes.Add(new Change(Scope.Game, file, before, after, Entry: file, Prepared: true));
        }
        return changes;
    }

    private static long FileSpace(string drive)
    {
        try { return new DriveInfo(drive).AvailableFreeSpace; }
        catch (Exception error) when (Transactions.Expected(error)) { return long.MaxValue; }
    }

    private static void ExtractReviewedFolders(string zip, PackageMedia stage)
    {
        string tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(tar))
            throw new InvalidOperationException("Windows no ofrece el extractor necesario para este ZIP de Pure.");
        var start = new ProcessStartInfo(tar)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[] { "-x", "-f", Path.GetFullPath(zip), "-C", stage.Root,
                     "--strip-components", "1", "--no-same-permissions", "--no-same-owner", "--" })
            start.ArgumentList.Add(arg);
        foreach (var folder in Roots) start.ArgumentList.Add(Prefix + folder);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows no pudo preparar el ZIP.");
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(300000))
        {
            process.Kill();
            throw new IOException("La preparación de Pure excedió el tiempo disponible.");
        }
        _ = stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new IOException("Windows no pudo extraer Pure. Revisa el ZIP y el espacio libre.");
    }
}
