using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AcPure;

public sealed record RestorePoint(Guid Id, DateTimeOffset When, string Title, int Count)
{
    public override string ToString() => $"{When.LocalDateTime:g} · {Title} · {Count} archivos";
}

public sealed record RestoreResult(int Restored, IReadOnlyList<FilePreview> Conflicts);

public sealed class Transactions
{
    private sealed record Journal(string Identity, DateTimeOffset When, string Title, JournalFile[] Files);
    private sealed record JournalFile(Scope Scope, string File, string? Before, string After);
    private readonly string storage;
    private readonly Action ensureClosed;
    private readonly Action<int>? beforeCommit;

    public Transactions() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AC Pure Setup", "Respaldos"), RequireClosed) { }

    internal Transactions(string storage, Action ensureClosed, Action<int>? beforeCommit = null)
    {
        this.storage = storage;
        this.ensureClosed = ensureClosed;
        this.beforeCommit = beforeCommit;
    }

    public static void RequireClosed()
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                var name = process.ProcessName.Replace(" ", "").Replace("_", "").Replace("-", "");
                if (name.Equals("acs", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("acsx86", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("AssettoCorsa", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("acShowroom", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("ContentManager", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("AcToolsContentManager", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Cierra Assetto Corsa y Content Manager, y vuelve a intentarlo.");

                if (!OperatingSystem.IsWindows()) continue;
                try
                {
                    var product = process.MainModule?.FileVersionInfo;
                    if (product?.ProductName?.Contains("Content Manager", StringComparison.OrdinalIgnoreCase) == true &&
                        (product.CompanyName?.Contains("AcTools", StringComparison.OrdinalIgnoreCase) == true ||
                         product.FileDescription?.Contains("Assetto Corsa", StringComparison.OrdinalIgnoreCase) == true ||
                         product.InternalName?.Contains("AcManager", StringComparison.OrdinalIgnoreCase) == true))
                        throw new InvalidOperationException("Cierra Content Manager y vuelve a intentarlo.");
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
        }
    }

    public Guid? Apply(Plan plan)
    {
        if (plan.Changes.Count == 0) return null;
        ensureClosed();
        RequireGame(plan.Installation);
        using var operation = Lock();
        plan.ValidatePrerequisites?.Invoke();
        if (plan.Archive is not null && Inspector.Read(plan.Installation).CspClues)
            throw new InvalidOperationException("Se encontró CSP después de crear el plan. Vuelve a diagnosticar.");
        var id = Guid.NewGuid();
        var folder = SafeFiles.Under(storage, id.ToString("N"));
        var journal = new Journal(Identity(plan.Installation), DateTimeOffset.Now, plan.Title,
            plan.Changes.Select(c => new JournalFile(c.Scope, c.File, c.Before, c.After)).ToArray());
        var stage = SafeFiles.Under(folder, "stage");
        Directory.CreateDirectory(stage);
        try
        {
            Stage(plan, folder, stage);
            ensureClosed();
            RequireGame(plan.Installation);
            plan.ValidatePrerequisites?.Invoke();
            if (plan.Refresh is { } refresh)
            {
                var refreshed = refresh();
                if (!refreshed.Notes.SequenceEqual(plan.Notes) ||
                    !refreshed.Changes.Select(c => (c.Scope, c.File, c.Before, c.After))
                        .SequenceEqual(plan.Changes.Select(c => (c.Scope, c.File, c.Before, c.After))))
                    throw new InvalidOperationException("La instalación cambió desde la vista previa. Vuelve a comparar el perfil.");
            }
            WriteNew(SafeFiles.Under(folder, "manifest.json"), JsonSerializer.SerializeToUtf8Bytes(journal));
            for (int i = 0; i < journal.Files.Length; i++)
            {
                beforeCommit?.Invoke(i);
                var file = journal.Files[i];
                var target = Target(plan.Installation, file);
                if (SafeFiles.HashFile(target, FileShare.None) != file.Before)
                    throw new IOException("Un archivo cambió desde la vista previa. Crea otro plan.");
                Mark(folder, i);
                ReplaceFrom(StagedFile(plan, stage, i), target, file.After, file.Before, id, i);
            }
            return id;
        }
        catch (Exception error) when (Expected(error))
        {
            if (!File.Exists(SafeFiles.Under(folder, "manifest.json"))) throw;
            RestoreResult? rollback = null;
            try
            {
                ensureClosed();
                rollback = RestoreInternal(plan.Installation, folder, id, journal);
            }
            catch (Exception recoveryError) when (Expected(recoveryError)) { }
            var message = rollback?.Conflicts.Count == 0
                ? "Se interrumpió la operación. Se restauraron los archivos tocados."
                : "Se interrumpió la operación. Abre Restaurar para revisar el respaldo.";
            throw new IOException(message, error);
        }
        finally
        {
            for (int i = 0; i < plan.Changes.Count; i++)
                try { File.Delete(SafeFiles.Under(stage, Name(i))); }
                catch (Exception error) when (Expected(error)) { }
            try { Directory.Delete(stage); }
            catch (Exception error) when (Expected(error)) { }
        }
    }

    private static void Stage(Plan plan, string folder, string stage)
    {
        using var sourceArchive = plan.Archive is null ? null : Packages.OpenVerified(plan.Archive);
        using var archive = sourceArchive is null ? null : new ZipArchive(sourceArchive, ZipArchiveMode.Read, leaveOpen: true);
        if (archive is not null) Packages.Validate(archive);
        for (int i = 0; i < plan.Changes.Count; i++)
        {
            var change = plan.Changes[i];
            var target = Target(plan.Installation, new JournalFile(change.Scope, change.File, change.Before, change.After));
            if (SafeFiles.HashFile(target, FileShare.None) != change.Before)
                throw new IOException("Los archivos cambiaron desde la vista previa. Crea otro plan.");
            var staged = StagedFile(plan, stage, i);
            if (!change.Prepared)
            {
                using var source = change.Bytes is not null ? new MemoryStream(change.Bytes) :
                    archive?.GetEntry(change.Entry!)?.Open() ?? throw new InvalidDataException("El ZIP cambió desde la vista previa.");
                CopyNew(source, staged);
            }
            if (SafeFiles.HashFile(staged) != change.After)
                throw new InvalidDataException("El contenido cambió desde la vista previa.");
            if (change.Before is not null)
            {
                string backup = SafeFiles.Under(folder, "before/" + Name(i));
                using var original = File.OpenRead(target);
                CopyNew(original, backup);
                if (SafeFiles.HashFile(backup) != change.Before)
                    throw new IOException("El archivo original cambió al preparar su respaldo.");
            }
        }
    }

    private static string StagedFile(Plan plan, string stage, int index)
    {
        var change = plan.Changes[index];
        return change.Prepared
            ? SafeFiles.Under(plan.PreparedRoot ?? throw new InvalidDataException("Falta la carpeta de preparación."),
                change.Entry ?? throw new InvalidDataException("Falta el archivo preparado."))
            : SafeFiles.Under(stage, Name(index));
    }

    public IReadOnlyList<RestorePoint> Available(Installation installation)
    {
        SafeFiles.CheckAncestors(storage);
        if (!Directory.Exists(storage)) return [];
        var points = new List<RestorePoint>();
        foreach (var path in Directory.EnumerateDirectories(storage))
        {
            if (!Guid.TryParseExact(Path.GetFileName(path), "N", out Guid id)) continue;
            try
            {
                var journal = Open(installation, id);
                if (journal is not null)
                    points.Add(new RestorePoint(id, journal.When, journal.Title, journal.Files.Length));
            }
            catch (Exception error) when (Expected(error) || error is JsonException) { }
        }
        return points.OrderByDescending(p => p.When).ToArray();
    }

    public IReadOnlyList<FilePreview> PreviewRestore(Installation installation, Guid id)
    {
        var journal = Open(installation, id) ?? throw new InvalidOperationException("Respaldo no disponible.");
        var folder = SafeFiles.Under(storage, id.ToString("N"));
        var preview = new List<FilePreview>();
        for (int i = 0; i < journal.Files.Length; i++)
        {
            if (!WasMarked(folder, i)) continue;
            var file = journal.Files[i];
            try
            {
                var hash = SafeFiles.HashFile(Target(installation, file));
                if (hash == file.Before) continue;
                preview.Add(Preview(file, hash == file.After ?
                    (file.Before is null ? "Retirar" : "Restaurar") : "Conservar · editado después"));
            }
            catch (Exception error) when (Expected(error))
            {
                preview.Add(Preview(file, "Conservar · inaccesible"));
            }
        }
        return preview;
    }

    public RestoreResult Restore(Installation installation, Guid id)
    {
        ensureClosed();
        RequireGame(installation);
        using var operation = Lock();
        var journal = Open(installation, id) ?? throw new InvalidOperationException("Respaldo no disponible.");
        return RestoreInternal(installation, SafeFiles.Under(storage, id.ToString("N")), id, journal);
    }

    private static RestoreResult RestoreInternal(Installation installation, string folder, Guid id, Journal journal)
    {
        var conflicts = new List<FilePreview>();
        int restored = 0;
        for (int i = journal.Files.Length - 1; i >= 0; i--)
        {
            if (!WasMarked(folder, i)) continue;
            var file = journal.Files[i];
            try
            {
                string target = Target(installation, file);
                string? current = SafeFiles.HashFile(target, FileShare.None);
                var temporary = Temporary(target, id, i);
                SafeFiles.CheckAncestors(temporary);
                if (File.Exists(temporary)) File.Delete(temporary);
                if (current == file.Before) continue;
                if (current != file.After)
                {
                    conflicts.Add(Preview(file, "Conservado · editado después"));
                    continue;
                }
                if (file.Before is null) File.Delete(target);
                else ReplaceFrom(SafeFiles.Under(folder, "before/" + Name(i)), target, file.Before, file.After, id, i);
                restored++;
            }
            catch (Exception error) when (Expected(error))
            {
                conflicts.Add(Preview(file, "Conservado · archivo bloqueado, respaldo dañado o ruta insegura"));
            }
        }
        if (conflicts.Count == 0) WriteNew(SafeFiles.Under(folder, "restored"), []);
        return new RestoreResult(restored, conflicts);
    }

    private Journal? Open(Installation installation, Guid id)
    {
        var folder = SafeFiles.Under(storage, id.ToString("N"));
        string manifest = SafeFiles.Under(folder, "manifest.json");
        if (!File.Exists(manifest) || SafeFiles.Exists(folder, "restored")) return null;
        var journal = JsonSerializer.Deserialize<Journal>(
            SafeFiles.ReadSmall(manifest, 8 * 1024 * 1024), JsonSerializerOptions.Strict);
        if (journal?.Identity != Identity(installation)) return null;
        if (journal.Files is not { Length: > 0 and <= 20000 })
            throw new InvalidDataException("El manifiesto del respaldo no contiene una lista de archivos válida.");
        var paths = new HashSet<(Scope Scope, string File)>();
        foreach (var file in journal.Files)
        {
            if (file is null || string.IsNullOrEmpty(file.File) || SafeFiles.Relative(file.File) != file.File ||
                !AllowedTarget(file.Scope, file.File) || !paths.Add((file.Scope, file.File.ToUpperInvariant())))
                throw new InvalidDataException("El manifiesto del respaldo contiene un destino inválido o duplicado.");
            if (!HashFormat(file.After) || file.Before is not null && !HashFormat(file.Before))
                throw new InvalidDataException("El manifiesto del respaldo tiene una huella inválida.");
        }
        return journal;
    }

    private static bool HashFormat(string? hash) => hash is not null && Regex.IsMatch(hash, @"\A[0-9A-F]{64}\z");

    private static void RequireGame(Installation installation)
    {
        if (!Steam.IsGame(installation.GameRoot))
            throw new InvalidOperationException("La carpeta de Assetto Corsa ya no se puede validar. Vuelve a diagnosticar.");
    }

    private FileStream Lock()
    {
        SafeFiles.CheckAncestors(storage);
        Directory.CreateDirectory(storage);
        return new FileStream(SafeFiles.Under(storage, "operation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static string Target(Installation installation, JournalFile file)
    {
        if (!AllowedTarget(file.Scope, file.File))
            throw new InvalidDataException("La operación incluye un archivo fuera de las rutas permitidas.");
        return SafeFiles.Under(file.Scope == Scope.Game ? installation.GameRoot : installation.ConfigRoot, file.File);
    }

    private static bool AllowedTarget(Scope scope, string path) => scope switch
    {
        Scope.Game => Packages.CspFile(path) || LocalPure.Allowed(path),
        Scope.Config => Inspector.ConfigTargets.Contains(path),
        _ => false
    };

    private static void ReplaceFrom(string source, string target, string expected, string? previous, Guid id, int index)
    {
        string temporary = Temporary(target, id, index);
        SafeFiles.CheckAncestors(target);
        SafeFiles.CheckAncestors(temporary);
        bool created = false;
        try
        {
            using (var input = File.OpenRead(source))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                created = true;
                input.CopyTo(output);
                output.Flush(true);
            }
            if (SafeFiles.HashFile(temporary) != expected || SafeFiles.HashFile(target, FileShare.None) != previous)
                throw new IOException("Cambió el archivo o su respaldo durante la operación.");
            SafeFiles.CheckAncestors(target);
            File.Move(temporary, target, previous is not null);
        }
        finally { if (created && File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string Temporary(string target, Guid id, int index) =>
        Path.Combine(Path.GetDirectoryName(target)!, $".ac-pure-{id:N}-{index}.tmp");

    private static void Mark(string folder, int index) => WriteNew(SafeFiles.Under(folder, "started/" + Name(index)), []);
    private static bool WasMarked(string folder, int index) => SafeFiles.Exists(folder, "started/" + Name(index));
    private static string Name(int index) => index.ToString("D5", System.Globalization.CultureInfo.InvariantCulture);
    private static FilePreview Preview(JournalFile file, string action) =>
        new(file.Scope == Scope.Game ? "Juego" : "Configuración de AC", file.File, action);

    private static string Identity(Installation installation) => SafeFiles.Hash(Encoding.UTF8.GetBytes(
        Canonical(installation.GameRoot) + "\n" + Canonical(installation.ConfigRoot)));

    private static string Canonical(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant();

    private static void CopyNew(Stream source, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        source.CopyTo(output);
        output.Flush(true);
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        CopyNew(stream, path);
    }

    internal static bool Expected(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException;
}
