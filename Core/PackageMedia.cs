using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace AcPure;

public sealed class PackageMedia : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("ACPure-media-").FullName;

    public string File(string relative) => SafeFiles.Under(Root, relative);

    public void Dispose()
    {
        try
        {
            SafeFiles.CheckAncestors(Root);
            Directory.Delete(Root, true);
        }
        catch (Exception error) when (Transactions.Expected(error)) { }
    }
}

public static class PublicDownload
{
    public const string CspUrl = "https://acstuff.club/patch/?get=0.2.11";

    public static async Task<string> GetCsp(PackageMedia stage, IProgress<int>? progress = null,
        CancellationToken cancellation = default)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        using var client = new HttpClient(handler);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(8));
        string path = stage.File("csp-publico.zip");
        await CopyVerified(client, path, Packages.CspHash, progress, deadline.Token);
        return path;
    }

    internal static async Task CopyVerified(HttpClient client, string path, string expected,
        IProgress<int>? progress, CancellationToken cancellation)
    {
        using var response = await client.GetAsync(CspUrl, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/zip")
            throw new InvalidDataException("AC Stuff no devolvió el ZIP oficial esperado.");
        long? total = response.Content.Headers.ContentLength;
        if (total > Packages.MaximumCspZipSize) throw new InvalidDataException("El ZIP público excede el tamaño esperado.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var input = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true);
        var buffer = new byte[128 * 1024];
        long bytes = 0;
        int previous = -1;
        int count;
        while ((count = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
        {
            bytes += count;
            if (bytes > Packages.MaximumCspZipSize) throw new InvalidDataException("El ZIP público excede el tamaño esperado.");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), cancellation).ConfigureAwait(false);
            if (total is > 0)
            {
                int percent = (int)Math.Min(100, bytes * 100 / total.Value);
                if (percent != previous) progress?.Report(percent);
                previous = percent;
            }
        }
        if (Convert.ToHexString(hash.GetHashAndReset()) != expected)
            throw new InvalidDataException("La huella del ZIP descargado no coincide con la edición oficial revisada.");
    }
}
