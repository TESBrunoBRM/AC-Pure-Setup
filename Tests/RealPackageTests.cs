using AcPure;
using Xunit;

namespace AcPure.Tests;

public sealed class RealPackageTests
{
    [LocalPackage("ACPURE_TEST_REFERENCE_DLL")]
    public void ExactPreviewStillNeedsWeatherFxFilesBeforePureCanBePrepared()
    {
        var temp = Directory.CreateTempSubdirectory("ACPure-compat-");
        try
        {
            var installation = new Installation(temp.FullName, Path.Combine(temp.FullName, "cfg"));
            File.WriteAllText(Path.Combine(temp.FullName, "acs.exe"), "fixture");
            File.Copy(Environment.GetEnvironmentVariable("ACPURE_TEST_REFERENCE_DLL")!, Path.Combine(temp.FullName, "dwrite.dll"));
            Directory.CreateDirectory(Path.Combine(temp.FullName, "extension/config"));
            File.WriteAllText(Path.Combine(temp.FullName, Inspector.CspManifest),
                "[VERSION]\nSHADERS_PATCH=0.3.0-preview675\nSHADERS_PATCH_BUILD=4210");
            Assert.False(LocalPure.Supports(installation, Inspector.Read(installation)));
            File.WriteAllText(Path.Combine(temp.FullName, Inspector.WeatherDefaults), "[BASIC]\nENABLED=1");
            Directory.CreateDirectory(Path.Combine(temp.FullName, "extension/weather/base"));
            File.WriteAllText(Path.Combine(temp.FullName, "extension/weather/base/weather.lua"), "fixture");
            Assert.True(LocalPure.Supports(installation, Inspector.Read(installation)));
        }
        finally { temp.Delete(true); }
    }

    [LocalPackage("ACPURE_TEST_CSP_ZIP")]
    public void OfficialPublicCspInstallsAndRestoresInAnIsolatedFolder()
    {
        var temp = Directory.CreateTempSubdirectory("ACPure-real-csp-");
        try
        {
            var game = new Installation(Path.Combine(temp.FullName, "game"), Path.Combine(temp.FullName, "cfg"));
            Directory.CreateDirectory(game.GameRoot);
            File.WriteAllText(Path.Combine(game.GameRoot, "acs.exe"), "test fixture");
            var archive = Environment.GetEnvironmentVariable("ACPURE_TEST_CSP_ZIP")!;
            Assert.Contains(Packages.ReviewOtherCsp(archive), note => note.Contains("0.2.11", StringComparison.Ordinal));
            var service = new Transactions(Path.Combine(temp.FullName, "backups"), () => { });
            var plan = Packages.WithStandardWeather(Packages.PlanCsp(game, archive));
            Assert.Equal(695, plan.Files.Count(file => file.Location == "Juego"));
            Assert.Single(plan.Files, file => file.File == Inspector.WeatherUser);
            var token = service.Apply(plan)!.Value;
            var diagnosis = Inspector.Read(game);
            Assert.Equal(Packages.PublicCsp, diagnosis.Csp);
            Assert.Equal(3465, diagnosis.CspBuild);
            Assert.True(diagnosis.WeatherFiles);
            Assert.True(diagnosis.WeatherEnabled);
            Assert.Equal("Estándar", diagnosis.ActiveStyle);
            Assert.Equal("Estándar", diagnosis.Controller);
            Assert.Empty(Packages.PlanCsp(game, archive).Files);
            var restored = service.Restore(game, token);
            Assert.Empty(restored.Conflicts);
            Assert.Equal(plan.Files.Count, restored.Restored);
            Assert.False(Inspector.Read(game).CspClues);
        }
        finally { temp.Delete(true); }
    }

    [LocalPackage("ACPURE_TEST_PURE_ZIP")]
    public void LocalPureHighresZipIsRecognizedForManualInstallation()
    {
        var reviewed = Packages.ReviewPure(Environment.GetEnvironmentVariable("ACPURE_TEST_PURE_ZIP")!);
        Assert.Contains(reviewed, note => note.Contains("3.21 Highres local revisado", StringComparison.Ordinal));
        Assert.Contains(reviewed, note => note.Contains("LZMA", StringComparison.Ordinal));
    }

    [LocalPackage("ACPURE_TEST_PURE_ZIP", "ACPURE_TEST_REFERENCE_DLL")]
    public void ApprovedPureZipIsPreparedInstalledAndRestoredWithTheReferenceCspInTemporaryFolders()
    {
        var temp = Directory.CreateTempSubdirectory("ACPure-real-pure-");
        try
        {
            var installation = new Installation(Path.Combine(temp.FullName, "game"), Path.Combine(temp.FullName, "cfg"));
            var game = installation.GameRoot;
            Directory.CreateDirectory(game);
            File.WriteAllText(Path.Combine(game, "acs.exe"), "test fixture");
            File.Copy(Environment.GetEnvironmentVariable("ACPURE_TEST_REFERENCE_DLL")!, Path.Combine(game, "dwrite.dll"));
            Write(Inspector.CspManifest, "[VERSION]\nSHADERS_PATCH=0.3.0-preview675\nSHADERS_PATCH_BUILD=4210");
            Write(Inspector.WeatherDefaults, "[BASIC]\nENABLED=0\nIMPLEMENTATION=base\nCONTROLLER=base");
            Write("extension/config/extra_fx.ini", "[BASIC]\nENABLED=0");
            Write("extension/weather/base/weather.lua", "fixture");
            var profile = new PortableProfile(1, LocalPure.CspVersion, LocalPure.CspBuild, "3.21", "3.21",
                "Gamma", true, "Pure Static", null, null, new() { ["Extra FX"] = 1 });
            using var stage = new PackageMedia();
            var plan = LocalPure.Prepare(installation, profile, Environment.GetEnvironmentVariable("ACPURE_TEST_PURE_ZIP")!, stage);
            Assert.Equal(759, plan.Files.Count(file => file.Location == "Juego"));
            Assert.DoesNotContain(plan.Files, file => file.File.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(plan.Files, file => file.File == Inspector.WeatherUser);
            Assert.False(File.Exists(Path.Combine(game, "extension/weather/pure/weather.lua")));
            var service = new Transactions(Path.Combine(temp.FullName, "backups"), () => { });
            var id = service.Apply(plan)!.Value;
            var state = Inspector.Read(installation);
            Assert.Equal("3.21", state.Gamma);
            Assert.Equal("3.21", state.Lcs);
            Assert.Equal("Gamma", state.ActiveStyle);
            Assert.Equal("Pure Static", state.Controller);
            Assert.True(state.WeatherEnabled);
            Assert.Equal(1, state.Profile.Visual["Extra FX"]);
            Assert.Empty(profile.Compare(installation).Files);
            var restore = service.Restore(installation, id);
            Assert.Empty(restore.Conflicts);
            Assert.Equal(plan.Files.Count, restore.Restored);
            Assert.False(File.Exists(Path.Combine(game, "extension/weather/pure/weather.lua")));
            Assert.True(File.Exists(Path.Combine(game, "dwrite.dll")));

            void Write(string relative, string text)
            {
                var path = Path.Combine(game, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
        }
        finally { temp.Delete(true); }
    }
}

internal sealed class LocalPackageAttribute : FactAttribute
{
    public LocalPackageAttribute(params string[] variables)
    {
        foreach (var variable in variables)
            if (!File.Exists(Environment.GetEnvironmentVariable(variable))) Skip = $"Configura {variable} para usar el paquete real.";
    }
}
