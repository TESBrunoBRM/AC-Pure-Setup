using System.IO.Compression;

namespace AcPure;

public static class Packages
{
    public const string PublicCsp = "0.2.11";
    public const string CspHash = "0729CCAEBB403A7A6D1C40516990DA8116CB5F56EEA4C1FE0BDD29863A5A6FFB";
    public const string PureHighresHash = "CE89E2CFAF04C264AE29EC46E1F65C6BA6EC4732BB2EC578AA7F3C7167D36AB0";
    internal const long MaximumCspZipSize = 160L * 1024 * 1024;
    private static readonly string[] CspFolders = [
        "extension/config/", "extension/internal/", "extension/lua/", "extension/sfx/",
        "extension/textures/", "extension/weather/", "extension/weather-controllers/"
    ];

    internal static bool CspFile(string path) => path is "dwrite.dll" or "extension/shaders.zip" ||
        CspFolders.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal));

    public static Plan PlanCsp(Installation installation, string zip)
    {
        var diagnosis = Inspector.Read(installation);
        var reviewed = new ReviewedArchive(Path.GetFullPath(zip), CspHash);
        using var source = OpenVerified(reviewed);
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        return PlanReviewedCsp(installation, reviewed, Validate(archive), diagnosis);
    }

    internal static FileStream OpenVerified(ReviewedArchive reviewed)
    {
        SafeFiles.CheckAncestors(reviewed.Path);
        var source = File.OpenRead(reviewed.Path);
        try
        {
            if (source.Length > MaximumCspZipSize || SafeFiles.Hash(source) != reviewed.Sha256)
                throw new InvalidDataException("El ZIP no coincide con el paquete oficial de CSP revisado. Vuelve a verificar el archivo.");
            source.Position = 0;
            return source;
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    public static Plan WithStandardWeather(Plan publicCsp)
    {
        if (publicCsp.Changes.Count == 0 || publicCsp.Archive is null) return publicCsp;
        var notes = publicCsp.Notes.ToList();
        var files = publicCsp.Changes.ToList();
        try
        {
            var path = SafeFiles.Under(publicCsp.Installation.ConfigRoot, Inspector.WeatherUser);
            if (SafeFiles.Attributes(path) is null)
            {
                var ini = new Ini([]);
                ini.SetOrAdd("BASIC/ENABLED", "1");
                ini.SetOrAdd("BASIC/IMPLEMENTATION", "base");
                ini.SetOrAdd("BASIC/CONTROLLER", "base");
                var bytes = ini.Serialize();
                files.Add(new Change(Scope.Config, Inspector.WeatherUser, null, SafeFiles.Hash(bytes), bytes));
                notes[1] = "El plan activa Weather FX y selecciona el estilo y el controlador Default. Entra en Práctica para comprobar el clima.";
            }
            else notes.Add("Se conserva el archivo de clima existente. Puedes elegir el estilo Default y el controlador Default en Content Manager.");
        }
        catch (InvalidDataException)
        {
            notes.Add("La carpeta de configuración está redirigida. Selecciona el clima Default en Content Manager.");
        }
        return new Plan(publicCsp.Installation, publicCsp.Title, notes, files, publicCsp.Archive);
    }

    internal static Plan PlanReviewedCsp(Installation installation, ReviewedArchive reviewed, IReadOnlyList<ZipArchiveEntry> files,
        Diagnosis diagnosis)
    {
        if (diagnosis.CspClues)
            return new Plan(installation, "Conservar CSP", [
                "Ya hay señales de CSP. Se conserva la instalación existente.",
                "Comprueba la versión y el funcionamiento desde Content Manager."
            ], []);
        if (diagnosis.GammaFiles || diagnosis.LcsFiles || diagnosis.SolFiles)
            return new Plan(installation, "Revisar la instalación existente", [
                "Se encontraron archivos de Pure o Sol. Revisa la combinación en Content Manager."
            ], []);
        return BuildCspPlan(installation, reviewed, files);
    }

    private static Plan BuildCspPlan(Installation installation, ReviewedArchive reviewed, IReadOnlyList<ZipArchiveEntry> files)
    {
        if (!files.Any(entry => entry.FullName == "dwrite.dll") ||
            !files.Any(entry => entry.FullName == Inspector.CspManifest) ||
            !files.Any(entry => entry.FullName == "extension/weather/base/weather.lua"))
            throw new InvalidDataException("Faltan componentes de CSP en el ZIP.");

        var changes = new List<Change>();
        foreach (var entry in files.OrderBy(entry => entry.FullName == "dwrite.dll"))
        {
            var relative = SafeFiles.Relative(entry.FullName);
            if (!CspFile(relative)) throw new InvalidDataException("El ZIP de CSP incluye archivos fuera de la lista permitida.");
            using var data = entry.Open();
            var after = SafeFiles.Hash(data);
            var before = SafeFiles.HashFile(SafeFiles.Under(installation.GameRoot, relative));
            if (before == after) continue;
            if (before is not null)
                throw new InvalidDataException("El ZIP coincide con un archivo existente distinto. Conserva tus archivos y revisa CSP en Content Manager.");
            changes.Add(new Change(Scope.Game, relative, null, after, Entry: entry.FullName));
        }
        return new Plan(installation, "CSP público · clima estándar",
            ["Paquete oficial 0.2.11 reconocido. La instalación copia los archivos incluidos en la lista permitida.",
             "Después, en Weather FX selecciona Default como estilo y controlador. Entra en Práctica para comprobar el clima estándar.",
             "La prueba de juego y la compatibilidad con Pure se verifican por separado."], changes, reviewed);
    }

    public static string[] ReviewPure(string zip)
    {
        using var source = File.OpenRead(zip);
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, true);
        var files = Validate(archive);
        source.Position = 0;
        if (SafeFiles.Hash(source) != PureHighresHash)
            return ["El ZIP es legible, pero su edición y procedencia quedan sin confirmar.",
                "Comprueba la versión en el Patreon de Peter Boese y sigue su guía para el paquete que tengas."];
        if (!files.Any(e => e.FullName == "Pure 3.21/extension/weather/pure/manifest.ini"))
            throw new InvalidDataException("Falta el manifiesto de Gamma.");
        return [
            "ZIP Pure 3.21 Highres local revisado. Algunas entradas usan compresión LZMA.",
            "El paquete incluye scripts de desinstalación. Consulta la sección Pure de la guía para conservar Sol y tus filtros.",
            "Sigue el vídeo oficial con 7-Zip y después pulsa Diagnosticar. La combinación con tu versión de CSP requiere prueba en el juego."
        ];
    }

    public static string[] ReviewOtherCsp(string zip)
    {
        using var archive = ZipFile.OpenRead(zip);
        var files = Validate(archive);
        var manifest = files.SingleOrDefault(e => e.FullName == Inspector.CspManifest);
        if (manifest is null || !files.Any(e => e.FullName == "dwrite.dll") || manifest.Length > 1024 * 1024)
            throw new InvalidDataException("El ZIP no tiene el manifiesto y la DLL esperados en la raíz del paquete.");
        string? version = null;
        try
        {
            using var data = manifest.Open();
            var bytes = new byte[(int)manifest.Length];
            data.ReadExactly(bytes);
            if (data.ReadByte() == -1)
                version = Inspector.Version(new Ini(bytes).Get("VERSION/SHADERS_PATCH"));
        }
        catch (InvalidDataException) { }
        catch (EndOfStreamException) { }
        return [
            $"CSP · versión declarada en el paquete: {version ?? "versión no confirmada"}.",
            "Comprueba que el paquete venga de AC Stuff o de la publicación de x4fab. La versión declarada no confirma el origen ni la compatibilidad con Pure.",
            "Si tu CSP actual funciona, consérvalo. Para otra versión, revisa Settings → Custom Shaders Patch → About & Updates o el paso de instalación Preview del vídeo oficial. Vuelve a diagnosticar después de la instalación."
        ];
    }

    internal static IReadOnlyList<ZipArchiveEntry> Validate(ZipArchive archive)
    {
        var paths = new Dictionary<string, (string Spelling, bool Folder, bool Explicit)>(StringComparer.OrdinalIgnoreCase);
        var files = new List<ZipArchiveEntry>();
        long size = 0;
        if (archive.Entries.Count > 20000) throw new InvalidDataException("El ZIP supera el número de entradas admitido.");
        foreach (var entry in archive.Entries)
        {
            var flags = (uint)entry.ExternalAttributes;
            uint fileType = (flags >> 16) & 0xF000;
            bool folder = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            if ((flags & 0x400) != 0 || fileType is not (0 or 0x8000 or 0x4000) ||
                (fileType == 0x4000 || (flags & 0x10) != 0) && !folder ||
                folder && (fileType == 0x8000 || entry.Length != 0))
                throw new InvalidDataException("El ZIP contiene enlaces, atributos especiales o carpetas ambiguas.");
            var path = SafeFiles.Relative(folder ? entry.FullName[..^1] : entry.FullName);
            if (path.Length > 400) throw new InvalidDataException("Una ruta interna del ZIP es demasiado larga.");
            int slash = path.IndexOf('/');
            while (slash >= 0)
            {
                Register(path[..slash], true, false);
                slash = path.IndexOf('/', slash + 1);
            }
            Register(path, folder, true);
            if (folder) continue;
            if (entry.Length > 4L * 1024 * 1024 * 1024 || (size += entry.Length) > 16L * 1024 * 1024 * 1024)
                throw new InvalidDataException("El tamaño descomprimido excede el límite admitido.");
            files.Add(entry);
        }
        return files;

        void Register(string path, bool folder, bool explicitEntry)
        {
            if (paths.TryGetValue(path, out var previous) &&
                (previous.Spelling != path || previous.Folder != folder || previous.Explicit && explicitEntry))
                throw new InvalidDataException("El ZIP contiene archivos duplicados o rutas ambiguas para Windows.");
            if (!previous.Explicit) paths[path] = (path, folder, explicitEntry);
        }
    }
}
