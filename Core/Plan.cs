namespace AcPure;

public enum Scope { Game, Config }
public sealed record FilePreview(string Location, string File, string Action);

internal sealed record Change(Scope Scope, string File, string? Before, string After,
    byte[]? Bytes = null, string? Entry = null, bool Prepared = false)
{
    public FilePreview Preview => new(Scope == Scope.Game ? "Juego" : "Configuración de AC", File,
        Before is null ? "Crear" : "Reemplazar");
}

internal sealed record ReviewedArchive(string Path, string Sha256);

public sealed class Plan
{
    public Installation Installation { get; }
    internal IReadOnlyList<Change> Changes { get; }
    internal ReviewedArchive? Archive { get; }
    internal Func<Plan>? Refresh { get; }
    internal string? PreparedRoot { get; }
    internal Action? ValidatePrerequisites { get; }
    public string Title { get; }
    public IReadOnlyList<string> Notes { get; }
    public IReadOnlyList<FilePreview> Files { get; }

    internal Plan(Installation installation, string title, IReadOnlyList<string> notes,
        IReadOnlyList<Change> changes, ReviewedArchive? archive = null, Func<Plan>? refresh = null,
        string? preparedRoot = null, Action? validatePrerequisites = null)
    {
        Installation = installation;
        Title = title;
        Notes = notes;
        Changes = changes;
        Archive = archive;
        Refresh = refresh;
        PreparedRoot = preparedRoot;
        ValidatePrerequisites = validatePrerequisites;
        Files = changes.Select(change => change.Preview).ToArray();
    }
}
