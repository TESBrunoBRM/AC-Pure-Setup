using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AcPure;

public sealed record Installation(string GameRoot, string ConfigRoot)
{
    public static Installation ForWindows(string gameRoot) => new(gameRoot,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Assetto Corsa", "cfg"));
}

public sealed record Diagnosis(bool CspClues, string? Csp, int? CspBuild,
    bool GammaFiles, bool LcsFiles, string? Gamma, string? Lcs, string? ActiveStyle,
    bool WeatherFiles, bool? WeatherEnabled, string? Controller, bool SolFiles, string? SolVersion,
    string? FilterLocal, bool FilterExists, PortableProfile Profile);

public static partial class Inspector
{
    public const string CspManifest = "extension/config/data_manifest.ini";
    public const string WeatherDefaults = "extension/config/weather_fx.ini";
    public const string WeatherUser = "extension/weather_fx.ini";
    public const string Video = "video.ini";
    internal static readonly string[] ConfigTargets = [
        Video, WeatherUser, "extension/extra_fx.ini", "extension/graphics_adjustments.ini", "extension/rain_fx.ini"
    ];

    internal static readonly VisualSetting[] Settings = [
        new("Detalle del mundo", Video, "ASSETTOCORSA/WORLD_DETAIL", 0, 5),
        new("Tamaño de reflejos", Video, "CUBEMAP/SIZE", 0, 4096),
        new("Caras de reflejos por cuadro", Video, "CUBEMAP/FACES_PER_FRAME", 0, 6),
        new("Distancia de reflejos", Video, "CUBEMAP/FARPLANE", 0, 10000),
        new("Tamaño de espejos", Video, "MIRROR/SIZE", 0, 4096),
        new("Espejos en alta calidad", Video, "MIRROR/HQ", 0, 1),
        new("Desenfoque de movimiento", Video, "EFFECTS/MOTION_BLUR", 0, 12),
        new("Humo", Video, "EFFECTS/SMOKE", 0, 5),
        new("Postprocesado", Video, "POST_PROCESS/ENABLED", 0, 1),
        new("Calidad de postprocesado", Video, "POST_PROCESS/QUALITY", 0, 6),
        new("Resplandor", Video, "POST_PROCESS/GLARE", 0, 6),
        new("Profundidad de campo", Video, "POST_PROCESS/DOF", 0, 6),
        new("FXAA de postprocesado", Video, "POST_PROCESS/FXAA", 0, 1),
        new("Ondulación por calor", Video, "POST_PROCESS/HEAT_SHIMMER", 0, 1),
        new("Rayos de luz", Video, "POST_PROCESS/RAYS_OF_GOD", 0, 1),
        new("Saturación", Video, "SATURATION/LEVEL", 0, 200),
        new("Muestras MSAA", Video, "VIDEO/AASAMPLES", 0, 8),
        new("Filtrado anisotrópico", Video, "VIDEO/ANISOTROPIC", 0, 16),
        new("Tamaño de mapa de sombras", Video, "VIDEO/SHADOW_MAP_SIZE", 0, 8192),
        new("Ancho de pantalla", Video, "VIDEO/WIDTH", 640, 32768, true),
        new("Alto de pantalla", Video, "VIDEO/HEIGHT", 480, 32768, true),
        new("Pantalla completa", Video, "VIDEO/FULLSCREEN", 0, 1, true),
        new("Sincronización vertical", Video, "VIDEO/VSYNC", 0, 1, true),
        new("Desactivar HDR legado", Video, "VIDEO/DISABLE_LEGACY_HDR", 0, 1, true),
        new("Extra FX", "extension/extra_fx.ini", "BASIC/ENABLED", 0, 1),
        new("FSR", "extension/graphics_adjustments.ini", "FSR/ACTIVE", 0, 1),
        new("Escala de render", "extension/graphics_adjustments.ini", "RENDER_SCALE/SCALE", 0.25m, 2),
        new("Filtro por script", "extension/graphics_adjustments.ini", "SCRIPTABLE_FILTER/ENABLED", 0, 1),
        new("Rain FX", "extension/rain_fx.ini", "BASIC/ENABLED", 0, 1),
        new("Gotas en pantalla", "extension/rain_fx.ini", "SCREEN_DROPS/ENABLED", 0, 1)
    ];

    public static Diagnosis Read(Installation installation)
    {
        if (!Steam.IsGame(installation.GameRoot)) throw new InvalidDataException("Selecciona la carpeta que contiene acs.exe.");
        string game = installation.GameRoot, config = installation.ConfigRoot;
        var manifest = Ini.Read(game, CspManifest);
        var declared = Version(manifest?.Get("VERSION/SHADERS_PATCH"));
        bool dll = SafeFiles.Exists(game, "dwrite.dll");
        var info = dll ? FileVersionInfo.GetVersionInfo(SafeFiles.Under(game, "dwrite.dll")) : null;
        string? csp = null;
        if (declared is not null && info?.ProductName == "AC Custom Shaders Patch" &&
            (declared == info.ProductVersion || !declared.Contains('-') && info.ProductVersion == declared + ".0"))
            csp = declared;
        int? build = csp is not null && int.TryParse(manifest?.Get("VERSION/SHADERS_PATCH_BUILD"), out int b) && b > 0
            ? b : null;
        bool gammaFiles = SafeFiles.Exists(game, "extension/weather/pure/weather.lua");
        bool lcsFiles = SafeFiles.Exists(game, "extension/weather/Pure LCS/weather.lua");
        string? gamma = ReadWeatherVersion(game, "pure", "Pure Gamma", "Peter Boese", gammaFiles);
        string? lcs = ReadWeatherVersion(game, "Pure LCS", "Pure LCS", "x4fab/PeterBoese", lcsFiles);
        var overrides = Ini.ReadSettings(config, WeatherUser);
        var defaults = Ini.Read(game, WeatherDefaults);
        var implementation = Effective(overrides, defaults, "BASIC/IMPLEMENTATION");
        var controller = Effective(overrides, defaults, "BASIC/CONTROLLER");
        string? style = implementation switch
        {
            "pure" when gammaFiles => "Gamma",
            "Pure LCS" when lcsFiles => "LCS",
            "base" when SafeFiles.Exists(game, "extension/weather/base/weather.lua") => "Estándar",
            "sol" when SafeFiles.Exists(game, "extension/weather/sol/weather.lua") => "Sol",
            _ => null
        };
        controller = controller switch
        {
            "pureCtrl" when HasController(game, "pureCtrl", "Pure") => "Pure",
            "pureCtrl static" when HasController(game, "pureCtrl static", "Pure Static") => "Pure Static",
            "base" when SafeFiles.Exists(game, "extension/weather-controllers/base/controller.lua") => "Estándar",
            _ => null
        };
        bool solWeather = SafeFiles.Exists(game, "extension/weather/sol/weather.lua");
        bool solController = SafeFiles.Exists(game, "extension/weather-controllers/sol/controller.lua");
        var solManifest = Ini.Read(game, "extension/weather/sol/manifest.ini");
        string? solVersion = solWeather && solManifest?.Get("ABOUT/NAME") == "Sol"
            ? Version(solManifest.Get("ABOUT/VERSION")) : null;
        bool weatherFiles = dll && defaults is not null && SafeFiles.Exists(game, "extension/weather/base/weather.lua");
        bool? enabled = weatherFiles ? Bit(Effective(overrides, defaults, "BASIC/ENABLED")) : null;
        var video = Ini.ReadSettings(config, Video);
        string? localFilter = video?.Get("POST_PROCESS/FILTER");
        string? filterPath = FilterPath(game, localFilter);
        var filterHash = filterPath is null ? null : SafeFiles.HashFile(filterPath);
        var values = new SortedDictionary<string, decimal>();
        foreach (var group in Settings.GroupBy(setting => setting.File))
        {
            var local = group.Key == Video ? video : Ini.ReadSettings(config, group.Key);
            var stock = group.Key == Video ? null : ReadCspDefaults(game, group.Key);
            foreach (var setting in group)
                if (setting.Parse(Effective(local, stock, setting.Key), out decimal value)) values.Add(setting.Label, value);
        }

        var profile = new PortableProfile(1, csp, build, gamma, lcs, style, enabled, controller,
            PortableProfile.KnownFilters.Contains(localFilter ?? "") && filterHash is not null ? localFilter : null,
            filterHash, values);
        return new Diagnosis(dll || manifest is not null, csp, build, gammaFiles, lcsFiles, gamma, lcs, style,
            weatherFiles, enabled, controller, solWeather || solController, solVersion, localFilter, filterPath is not null, profile);
    }

    internal static string? FilterPath(string game, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter) || !FilterId().IsMatch(filter)) return null;
        var path = SafeFiles.Under(game, "system/cfg/ppfilters/" + filter + ".ini");
        return File.Exists(path) ? path : null;
    }

    private static string? ReadWeatherVersion(string game, string id, string name, string author, bool script)
    {
        if (!script) return null;
        var manifest = Ini.Read(game, "extension/weather/" + id + "/manifest.ini");
        return manifest?.Get("ABOUT/NAME") == name && manifest.Get("ABOUT/AUTHOR") == author
            ? Version(manifest.Get("ABOUT/VERSION")) : null;
    }

    internal static bool HasController(string game, string id, string name)
    {
        if (!SafeFiles.Exists(game, "extension/weather-controllers/" + id + "/controller.lua")) return false;
        var manifest = Ini.Read(game, "extension/weather-controllers/" + id + "/manifest.ini");
        return manifest?.Get("ABOUT/NAME") == name && manifest.Get("ABOUT/AUTHOR") == "Peter Boese";
    }

    internal static string? Effective(Ini? local, Ini? defaults, string key) =>
        local?.Has(key) == true ? local.Get(key) : defaults?.Get(key);

    internal static Ini? ReadCspDefaults(string game, string userRelative) =>
        Ini.Read(game, "extension/config/" + userRelative["extension/".Length..]);

    private static bool? Bit(string? value) => value switch { "1" => true, "0" => false, _ => null };

    internal static string? Version(string? value) =>
        value is not null && VersionPattern().IsMatch(value) ? value : null;

    [GeneratedRegex(@"\A[0-9]{1,3}\.[0-9]{1,3}(?:\.[0-9]{1,4})?(?:-preview[0-9]{1,5})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"\A[\p{L}\p{Nd}][\p{L}\p{Nd} _&().-]{0,75}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FilterId();
}

internal sealed record VisualSetting(string Label, string File, string Key, decimal Min, decimal Max, bool CompareOnly = false)
{
    public bool Parse(string? text, out decimal value) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && Accepts(value);

    public bool Accepts(decimal value) => value >= Min && value <= Max && (Key.EndsWith("/SCALE") || value == decimal.Truncate(value));
}
