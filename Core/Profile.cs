using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AcPure;

public sealed record PortableProfile(int Schema, string? Csp, int? CspBuild, string? Gamma, string? Lcs,
    string? Style, bool? WeatherFx, string? Controller, string? Filter, string? FilterSha256,
    SortedDictionary<string, decimal> Visual)
{
    internal static readonly HashSet<string> KnownFilters = new(StringComparer.Ordinal) {
        "Realism Ultra", "pure", "pureCandy", "pureHDR", "pureLinear", "pureVR", "default", "natural", "photographic"
    };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static PortableProfile Load(string path) => Parse(SafeFiles.ReadSmall(path, 64 * 1024));

    public static PortableProfile Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length > 64 * 1024) throw new InvalidDataException("El perfil excede el tamaño admitido.");
        var profile = JsonSerializer.Deserialize<PortableProfile>(data, Json);
        if (profile is null || profile.Schema != 1 || profile.Visual is null ||
            profile.Csp != Inspector.Version(profile.Csp) || profile.Gamma != Inspector.Version(profile.Gamma) ||
            profile.Lcs != Inspector.Version(profile.Lcs) ||
            profile.CspBuild is <= 0 or > 99999 ||
            profile.Style is not (null or "Gamma" or "LCS" or "Estándar" or "Sol") ||
            profile.Controller is not (null or "Pure" or "Pure Static" or "Estándar") ||
            profile.Filter is not null && (!KnownFilters.Contains(profile.Filter) || profile.FilterSha256 is null) ||
            profile.FilterSha256 is not null && !Regex.IsMatch(profile.FilterSha256, @"\A[0-9A-F]{64}\z") ||
            profile.Visual.Any(pair => !Inspector.Settings.Any(s => s.Label == pair.Key && s.Accepts(pair.Value))))
            throw new InvalidDataException("El archivo no es un perfil portable AC Pure Setup válido.");
        return profile;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static string Report(Diagnosis diagnosis, string inGame)
    {
        var result = inGame switch
        {
            "Confirmado por el usuario" => inGame,
            "El usuario informó un fallo" => inGame,
            _ => "Pendiente"
        };
        return JsonSerializer.Serialize(new {
            app = "AC Pure Setup",
            steamApp = 244210,
            evidencias = new { diagnosis.CspClues, diagnosis.GammaFiles, diagnosis.LcsFiles,
                diagnosis.WeatherFiles, diagnosis.SolFiles, diagnosis.SolVersion, diagnosis.FilterExists },
            profile = diagnosis.Profile,
            verificacionEnJuego = result
        }, Json);
    }

    public Plan Compare(Installation installation) => CompareInternal(installation, false);

    internal Plan CompareProjected(Installation installation) => CompareInternal(installation, true);

    private Plan CompareInternal(Installation installation, bool stagedPure)
    {
        var current = Inspector.Read(installation);
        var notes = new List<string> {
            $"CSP · perfil {Csp ?? "sin versión confirmada"} | equipo {current.Csp ?? "sin versión confirmada"}",
            $"Pure Gamma · perfil {Gamma ?? "—"} | equipo {current.Gamma ?? "—"}",
            $"Pure LCS · perfil {Lcs ?? "—"} | equipo {current.Lcs ?? "—"}",
            $"Estilo · perfil {Style ?? "—"} | equipo {current.ActiveStyle ?? "—"}",
            $"Weather FX · perfil {WeatherLabel(WeatherFx)} | equipo {WeatherLabel(current.WeatherEnabled)}",
            $"Controlador · perfil {Controller ?? "—"} | equipo {current.Controller ?? "—"}"
        };
        if (Csp is not null && current.Csp is null)
            notes.Add("Falta confirmar CSP. Si tu amigo no dispone de la versión del perfil, puede usar CSP público y clima estándar.");
        else if (Csp is not null && (current.Csp != Csp || current.CspBuild != CspBuild))
            notes.Add("El CSP de este equipo difiere del perfil. Se conserva la versión instalada. Para replicar el clima exacto se requiere la versión indicada en el perfil.");
        if (!stagedPure && (Gamma is not null && current.Gamma is null || Lcs is not null && current.Lcs is null))
            notes.Add("Falta confirmar Pure del perfil en este equipo. Usa el ZIP oficial autorizado de Peter Boese o la alternativa gratuita con clima estándar.");
        try { SafeFiles.CheckAncestors(installation.ConfigRoot); }
        catch (InvalidDataException)
        {
            notes.Add("La carpeta de configuración usa una redirección o un punto de reanálisis. Revisa los cambios en Content Manager.");
            foreach (var (label, value) in Visual)
                if (!current.Profile.Visual.TryGetValue(label, out decimal existing) || existing != value)
                    notes.Add($"{label} · perfil {value} · revisar en Content Manager.");
            CompareFilter(current, notes);
            return new Plan(installation, "Comparar perfil", notes, []);
        }

        bool sameCsp = Csp is not null && CspBuild is not null && current.Csp == Csp && current.CspBuild == CspBuild;
        bool exactPreview = sameCsp && LocalPure.SamePreview(installation, current);
        string? sourceVersion = Style == "Gamma" ? Gamma : Lcs;
        string? targetVersion = stagedPure ? "3.21" : Style == "Gamma" ? current.Gamma : current.Lcs;
        bool knownLayout = exactPreview &&
            Style is "Gamma" or "LCS" && sourceVersion == "3.21" && targetVersion == sourceVersion;
        var changes = new List<Change>();
        foreach (var group in Inspector.Settings.Where(s => Visual.ContainsKey(s.Label)).GroupBy(s => s.File))
        {
            var relative = group.Key;
            var cspDefaults = relative != Inspector.Video && exactPreview
                ? Inspector.ReadCspDefaults(installation.GameRoot, relative) : null;
            var document = ReadConfig(installation, relative, allowNew: cspDefaults is not null);
            foreach (var setting in group)
            {
                var right = current.Profile.Visual.TryGetValue(setting.Label, out var value)
                    ? value.ToString(CultureInfo.InvariantCulture) : "—";
                var left = Visual[setting.Label].ToString(CultureInfo.InvariantCulture);
                if (left == right) continue;
                var applied = !setting.CompareOnly && (relative == Inspector.Video
                    ? document.Ini?.SetExisting(setting.Key, left) == true
                    : setting.Parse(cspDefaults?.Get(setting.Key), out _) &&
                      document.Ini?.SetOrAdd(setting.Key, left) == true);
                notes.Add($"{setting.Label} · {right} → {left} · {(applied ? "incluido" : "revisar en Content Manager")}");
            }
            if (relative == Inspector.Video)
            {
                if (current.Profile.FilterSha256 == FilterSha256 && current.FilterExists)
                    CompareFilter(current, notes);
                else if (knownLayout && Style == "Gamma" && MatchesReferenceFilter(installation.GameRoot, stagedPure) &&
                    document.Ini?.SetExisting("POST_PROCESS/FILTER", "Realism Ultra") == true)
                    notes.Add("Realism Ultra · coincide el filtro local y el script de referencia · incluido.");
                else CompareFilter(current, notes);
            }
            AddChange(relative, document, changes);
        }
        if (!Inspector.Settings.Any(s => s.File == Inspector.Video && Visual.ContainsKey(s.Label)))
            CompareFilter(current, notes);
        var weather = ReadConfig(installation, Inspector.WeatherUser, allowNew: knownLayout);
        if (Style is "Gamma" or "LCS" && (Style != current.ActiveStyle || stagedPure))
            StageWeather("Estilo de clima", "BASIC/IMPLEMENTATION", Style == "Gamma" ? "pure" : "Pure LCS");
        if (WeatherFx is not null && WeatherFx != current.WeatherEnabled)
            StageWeather("Interruptor Weather FX", "BASIC/ENABLED", WeatherFx.Value ? "1" : "0");

        if (Controller is not null && Controller != current.Controller)
        {
            var controllerId = Controller switch { "Pure" => "pureCtrl", "Pure Static" => "pureCtrl static", _ => null };
            if (controllerId is not null && (stagedPure || Inspector.HasController(installation.GameRoot, controllerId, Controller)))
                StageWeather("Controlador de clima", "BASIC/CONTROLLER", "'" + controllerId + "'");
            else notes.Add($"Selecciona {Controller} en Drive → Weather → Weather controller.");
        }
        AddChange(Inspector.WeatherUser, weather, changes);
        return new Plan(installation, "Comparar y aplicar perfil", notes, changes, refresh: () => Compare(installation));

        void StageWeather(string label, string key, string value)
        {
            var applied = knownLayout && weather.Ini?.SetOrAdd(key, value) == true;
            notes.Add($"{label} · {(applied ? "incluido" : "ajústalo en Settings → Custom Shaders Patch → Weather FX")}");
        }
    }

    private bool MatchesReferenceFilter(string game, bool stagedPure)
    {
        if (Filter != "Realism Ultra" || FilterSha256 != "959E61C1E135559B5F3084EA7127E300063C1296AA92D933F9141591507ED4FB")
            return false;
        string? file = Inspector.FilterPath(game, Filter);
        if (file is null || SafeFiles.HashFile(file) != FilterSha256) return false;
        const string scripts = "system/cfg/ppfilters/purelcs_scripts/";
        return SafeFiles.HashFile(SafeFiles.Under(game, scripts + "Realism Ultra.lua")) ==
            "9E93CD903EEC84AA218234CA218A1D891901C8FDD7437F4399306BB461836A92" &&
            (stagedPure || SafeFiles.HashFile(SafeFiles.Under(game, scripts + "pure.lua")) ==
                "1BCB02BAE5C15071A1FE54E153C7CA62CD06FD4E503FABF312EC434D7E6DB435");
    }

    private void CompareFilter(Diagnosis current, List<string> notes)
    {
        if (FilterSha256 is null) return;
        var name = Filter ?? "Filtro personalizado del perfil";
        if (FilterSha256 == current.Profile.FilterSha256)
            notes.Add($"{name} · coincide el INI del filtro seleccionado.");
        else
            notes.Add($"{name} · el filtro seleccionado difiere o falta. Verifica el filtro y sus scripts antes de seleccionarlo en Settings → Assetto Corsa → Video → Post-Processing.");
    }

    private static string WeatherLabel(bool? value) => value switch { true => "activo", false => "desactivado", _ => "—" };

    private static (byte[]? Raw, Ini? Ini) ReadConfig(Installation installation, string relative, bool allowNew = false)
    {
        var path = SafeFiles.Under(installation.ConfigRoot, relative);
        if (!File.Exists(path)) return (null, allowNew ? new Ini([]) : null);
        var bytes = SafeFiles.ReadSmall(path);
        return (bytes, new Ini(bytes));
    }

    private static void AddChange(string relative, (byte[]? Raw, Ini? Ini) document, List<Change> changes)
    {
        if (document.Ini is null) return;
        var after = document.Ini.Serialize();
        if (!document.Raw.AsSpan().SequenceEqual(after))
            changes.Add(new Change(Scope.Config, relative, document.Raw is null ? null : SafeFiles.Hash(document.Raw), SafeFiles.Hash(after), after));
    }
}
