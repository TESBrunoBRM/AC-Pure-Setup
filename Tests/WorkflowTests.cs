using System.IO.Compression;
using System.Text;
using AcPure;
using Xunit;

namespace AcPure.Tests;

public sealed class WorkflowTests : IDisposable
{
    private readonly string temp = Path.Combine(Path.GetTempPath(), "ACPureSetup-" + Guid.NewGuid().ToString("N"));
    private Installation Game => new(Path.Combine(temp, "game"), Path.Combine(temp, "cfg"));
    private string Storage => Path.Combine(temp, "backups");

    [Fact]
    public void FindsOriginalGameInAnotherSteamLibrary()
    {
        string steam = Path.Combine(temp, "system-drive", "Steam");
        string library = Path.Combine(temp, "other-drive", "SteamLibrary");
        string root = Path.Combine(library, "steamapps", "common", "assettocorsa");
        Write(steam, "steamapps/libraryfolders.vdf", $$"""
            "libraryfolders" {
              "1" { "path" "{{library.Replace("\\", "\\\\")}}" "apps" { "244210" "123" } }
            }
            """);
        Write(library, "steamapps/appmanifest_244210.acf", """
            // Steam manifest
            "AppState" { "appid" "244210" "installdir" "assettocorsa" }
            """);
        Write(root, "acs.exe", "placeholder");
        Assert.Equal([root], Steam.Find([steam]));
        Write(library, "steamapps/appmanifest_244210.acf", """ "AppState" { "appid" "805550" "installdir" "assettocorsa" } """);
        Assert.Empty(Steam.Find([steam]));
    }

    [Fact]
    public void EmptyDiagnosisDoesNotCreateLocalFoldersAndDoesNotInferSolFromWeatherPresets()
    {
        PrepareGame();
        Write(Game.GameRoot, "content/weather/sol_01_clear/weather.ini", "");
        var result = Inspector.Read(Game);
        Assert.False(result.CspClues);
        Assert.False(result.SolFiles);
        Assert.Null(result.WeatherEnabled);
        Assert.False(Directory.Exists(Game.ConfigRoot));
        Assert.False(Directory.Exists(Storage));
    }

    [Fact]
    public void CleanInstallationStagesCreatesAndRestoresJustAffectedFiles()
    {
        PrepareGame();
        Write(Game.GameRoot, "content/cars/original/file", "car");
        var transactions = new Transactions(Storage, () => { });
        var plan = FixturePlan(MakeCsp());
        Assert.Equal(4, plan.Files.Count);
        Assert.All(plan.Files, file => Assert.Equal("Crear", file.Action));
        Assert.False(File.Exists(Path.Combine(Game.GameRoot, "dwrite.dll")));
        var id = transactions.Apply(plan);
        Assert.NotNull(id);
        Assert.Single(transactions.Available(Game));
        Assert.Equal(4, transactions.PreviewRestore(Game, id.Value).Count);
        Assert.Equal(4, transactions.Restore(Game, id.Value).Restored);
        Assert.Empty(transactions.Available(Game));
        Assert.Equal("car", File.ReadAllText(Path.Combine(Game.GameRoot, "content/cars/original/file")));
        Assert.False(File.Exists(Path.Combine(Game.GameRoot, "dwrite.dll")));
    }

    [Fact]
    public void ExistingCspIsPreservedAndRepeatHasNoChanges()
    {
        PrepareGame();
        var transactions = new Transactions(Storage, () => { });
        var zip = MakeCsp();
        Assert.NotNull(transactions.Apply(FixturePlan(zip)));
        var second = FixturePlan(zip);
        Assert.Empty(second.Files);
        Assert.Null(transactions.Apply(second));
        Assert.Single(transactions.Available(Game));
        Assert.Equal("Conservar CSP", second.Title);
    }

    [Fact]
    public void PackageNameCannotClaimVersionOrFormat()
    {
        PrepareGame();
        var namedLikeCsp = MakeCsp();
        Assert.Throws<InvalidDataException>(() => Packages.PlanCsp(Game, namedLikeCsp));
        Assert.Contains("sin confirmar", string.Join(' ', Packages.ReviewPure(namedLikeCsp)));
    }

    [Fact]
    public void ApplyRejectsChangedArchiveBeforeWritingGameFiles()
    {
        PrepareGame();
        string zip = MakeCsp();
        var plan = FixturePlan(zip);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
            archive.CreateEntry("extension/weather/base/extra.txt");

        var transactions = new Transactions(Storage, () => { });
        Assert.Throws<InvalidDataException>(() => transactions.Apply(plan));
        Assert.Empty(transactions.Available(Game));
        Assert.False(Directory.Exists(Path.Combine(Game.GameRoot, "extension")));
    }

    [Fact]
    public void RestoreIgnoresDamagedBackupWithoutChangingInstalledFiles()
    {
        PrepareGame();
        var transactions = new Transactions(Storage, () => { });
        var id = transactions.Apply(FixturePlan(MakeCsp()))!.Value;
        string manifest = Path.Combine(Storage, id.ToString("N"), "manifest.json");
        var journal = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifest))!;
        journal["Files"] = null;
        File.WriteAllText(manifest, journal.ToJsonString());

        Assert.Empty(transactions.Available(Game));
        Assert.Throws<System.Text.Json.JsonException>(() => transactions.Restore(Game, id));
        Assert.True(File.Exists(Path.Combine(Game.GameRoot, "dwrite.dll")));
    }

    [Fact]
    public void ApplyingProfileRequiresAnInstallationThatStillExists()
    {
        PrepareGame();
        Write(Game.ConfigRoot, "video.ini", "[POST_PROCESS]\nQUALITY=1\n");
        var plan = ProfileWith("Calidad de postprocesado", 3).Compare(Game);
        File.Delete(Path.Combine(Game.GameRoot, "acs.exe"));
        Assert.Throws<InvalidOperationException>(() => new Transactions(Storage, () => { }).Apply(plan));
        Assert.False(Directory.Exists(Storage));
        Assert.Contains("QUALITY=1", File.ReadAllText(Path.Combine(Game.ConfigRoot, "video.ini")));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("extension/weather/../../../escape.txt")]
    [InlineData("D:/escape.txt")]
    [InlineData("/escape.txt")]
    [InlineData("extension/weather/one.ini:stream")]
    [InlineData("extension/weather/COM¹.ini")]
    [InlineData("extension/weather/dir./test")]
    [InlineData("extension/WEATHER/test")]
    [InlineData("extension/weather/base/weather.lua")]
    public void RejectsUnsafeZipPathsBeforeWrites(string path)
    {
        PrepareGame();
        var zip = MakeCsp(path);
        Assert.Throws<InvalidDataException>(() => FixturePlan(zip));
        Assert.False(Directory.Exists(Storage));
        Assert.False(File.Exists(Path.Combine(temp, "escape.txt")));
        Assert.False(Directory.Exists(Path.Combine(Game.GameRoot, "extension")));
    }

    [Fact]
    public void RejectsZipSymlink()
    {
        PrepareGame();
        var zip = MakeCsp();
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
            archive.CreateEntry("extension/weather/link").ExternalAttributes = unchecked((int)0xA1FF0000);
        Assert.Throws<InvalidDataException>(() => FixturePlan(zip));
    }

    [Fact]
    public void RejectsDestinationReparsePoint()
    {
        PrepareGame();
        var outside = Path.Combine(temp, "outside");
        var link = Path.Combine(Game.GameRoot, "extension");
        Directory.CreateDirectory(outside);
        if (OperatingSystem.IsWindows())
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") {
                Arguments = $"/d /c mklink /J \"{link}\" \"{outside}\"",
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
            };
            using var process = System.Diagnostics.Process.Start(start)!;
            process.WaitForExit(10000);
            Assert.Equal(0, process.ExitCode);
        }
        else Directory.CreateSymbolicLink(link, outside);
        try
        {
            Assert.Throws<InvalidDataException>(() => FixturePlan(MakeCsp()));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void FailsSafelyForLockedFileThenAllowsRetry()
    {
        PrepareGame();
        Write(Game.ConfigRoot, "video.ini", "[POST_PROCESS]\r\nQUALITY=1\r\n");
        var plan = ProfileWith("Calidad de postprocesado", 3).Compare(Game);
        var transactions = new Transactions(Storage, () => { });
        string video = Path.Combine(Game.ConfigRoot, "video.ini");
        using (var locked = new FileStream(video, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => transactions.Apply(plan));
        Assert.Empty(transactions.Available(Game));
        Assert.Contains("QUALITY=1", File.ReadAllText(video));
        Assert.NotNull(transactions.Apply(plan));
        Assert.Contains("QUALITY=3", File.ReadAllText(video));
        Assert.Empty(ProfileWith("Calidad de postprocesado", 3).Compare(Game).Files);
    }

    [Fact]
    public void RollsBackAfterFailureMidCopy()
    {
        PrepareGame();
        var zip = MakeCsp();
        var transactions = new Transactions(Storage, () => { }, i =>
        {
            if (i == 2)
            {
                Assert.True(File.Exists(Path.Combine(Game.GameRoot, Inspector.CspManifest)));
                throw new IOException("fallo simulado");
            }
        });
        var error = Assert.Throws<IOException>(() => transactions.Apply(FixturePlan(zip)));
        Assert.Contains("Se restauraron", error.Message);
        Assert.Empty(transactions.Available(Game));
        Assert.False(File.Exists(Path.Combine(Game.GameRoot, Inspector.CspManifest)));
        Assert.False(File.Exists(Path.Combine(Game.GameRoot, "extension/weather/base/weather.lua")));
        Assert.False(File.Exists(Path.Combine(Game.GameRoot, "dwrite.dll")));
    }

    [Fact]
    public void RestoresExistingConfigPreservesCommentsAndProtectsLaterEdits()
    {
        PrepareGame();
        const string original = "[POST_PROCESS]\r\n  QUALITY = 1 ; comentario\r\nFILTER=prueba\r\n\r\n[OTHER]\r\nTOKEN=preservar";
        Write(Game.ConfigRoot, "video.ini", original);
        var plan = ProfileWith("Calidad de postprocesado", 3).Compare(Game);
        var transactions = new Transactions(Storage, () => { });
        var id = transactions.Apply(plan)!.Value;
        var video = Path.Combine(Game.ConfigRoot, "video.ini");
        var changed = original.Replace("= 1", "= 3");
        Assert.Equal(changed, File.ReadAllText(video));
        var modified = changed.Replace("preservar", "nuevo");
        File.WriteAllText(video, modified);
        Assert.Contains("editado después", Assert.Single(transactions.PreviewRestore(Game, id)).Action);
        Assert.Single(transactions.Restore(Game, id).Conflicts);
        Assert.Equal(modified, File.ReadAllText(video));
        File.WriteAllText(video, changed);
        Assert.Equal(1, transactions.Restore(Game, id).Restored);
        Assert.Equal(original, File.ReadAllText(video));
    }

    [Fact]
    public void ProfileOmitsPrivateStringsAndDeclinesUnconfirmedCspSettings()
    {
        PrepareGame();
        Write(Game.ConfigRoot, "video.ini", "[POST_PROCESS]\nFILTER=Mi filtro privado\nQUALITY=1\n[XYZ]\nTOKEN=secret");
        Write(Game.GameRoot, "system/cfg/ppfilters/Mi filtro privado.ini", "contenido privado");
        Write(Game.ConfigRoot, "extension/extra_fx.ini", "[BASIC]\nENABLED=1");
        var report = PortableProfile.Report(Inspector.Read(Game), "secret");
        Assert.DoesNotContain("privado", report);
        Assert.DoesNotContain("secret", report);
        Assert.DoesNotContain(temp, report);
        Assert.DoesNotContain("Mi filtro", report);
        Assert.Empty(ProfileWith("Extra FX", 0).Compare(Game).Files);
    }

    [Fact]
    public void NeverAppliesWhenGameOrManagerIsOpen()
    {
        PrepareGame();
        var plan = FixturePlan(MakeCsp());
        var transactions = new Transactions(Storage, () => throw new InvalidOperationException("CM abierto"));
        Assert.Throws<InvalidOperationException>(() => transactions.Apply(plan));
        Assert.False(Directory.Exists(Storage));
        Assert.False(File.Exists(Path.Combine(Game.GameRoot, "dwrite.dll")));
    }

    private void PrepareGame() => Write(Game.GameRoot, "acs.exe", "fixture");

    private Plan FixturePlan(string zip)
    {
        using var source = File.OpenRead(zip);
        var reviewed = new ReviewedArchive(zip, SafeFiles.Hash(source));
        source.Position = 0;
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        return Packages.PlanReviewedCsp(Game, reviewed, Packages.Validate(archive), Inspector.Read(Game));
    }

    private string MakeCsp(string? extra = null)
    {
        string zip = Path.Combine(temp, "lights-patch-v0.2.11.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var file in new[] { Inspector.CspManifest, "extension/weather/base/weather.lua",
            Inspector.WeatherDefaults, "dwrite.dll" })
        {
            using var writer = new StreamWriter(archive.CreateEntry(file).Open());
            writer.Write(file == Inspector.CspManifest ? "[VERSION]\nSHADERS_PATCH=0.2.11" : "fixture");
        }
        if (extra is not null) archive.CreateEntry(extra);
        return zip;
    }

    private static PortableProfile ProfileWith(string label, decimal value) =>
        new(1, null, null, null, null, null, null, null, null, null, new() { [label] = value });

    private static void Write(string root, string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    public void Dispose()
    {
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
    }
}
