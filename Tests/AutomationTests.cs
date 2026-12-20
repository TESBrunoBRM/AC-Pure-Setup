using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AcPure;
using Xunit;

namespace AcPure.Tests;

public sealed class AutomationTests
{
    [Fact]
    public async Task PublicDownloaderUsesAcStuffAndChecksDownloadedContent()
    {
        using var media = new PackageMedia();
        byte[] bytes = "fixture paquete oficial"u8.ToArray();
        using var client = new HttpClient(new StubResponse(bytes));
        string valid = media.File("valid.zip");
        await PublicDownload.CopyVerified(client, valid, SafeFiles.Hash(bytes), null, CancellationToken.None);
        Assert.Equal(bytes, File.ReadAllBytes(valid));
        await Assert.ThrowsAsync<InvalidDataException>(() => PublicDownload.CopyVerified(client, media.File("wrong.zip"),
            SafeFiles.Hash("other"u8.ToArray()), null, CancellationToken.None));
    }

    [Fact]
    public void SettingsOverlayAddsKnownKeysAndPreservesUnrelatedText()
    {
        var ini = new Ini(Encoding.UTF8.GetBytes("[BASIC]\r\nKEEP=1 ; preserve\r\n\r\n[OTHER]\r\nCODE=unchanged"));
        Assert.True(ini.SetOrAdd("BASIC/IMPLEMENTATION", "pure"));
        Assert.True(ini.SetOrAdd("BASIC/CONTROLLER", "'pureCtrl static'"));
        Assert.Equal("pure", ini.Get("BASIC/IMPLEMENTATION"));
        Assert.Equal("pureCtrl static", ini.Get("BASIC/CONTROLLER"));
        Assert.EndsWith("KEEP=1 ; preserve\r\n\r\n[OTHER]\r\nCODE=unchanged", Encoding.UTF8.GetString(ini.Serialize()));
    }

    [Fact]
    public void SettingsOverlayDeclinesAmbiguousSections()
    {
        var ini = new Ini("[BASIC]\nX=1\n[BASIC]\nY=2"u8.ToArray());
        Assert.False(ini.SetOrAdd("BASIC/IMPLEMENTATION", "pure"));
        Assert.Null(ini.Get("BASIC/IMPLEMENTATION"));
    }

    [Fact]
    public void ImportedProfileRejectsDuplicateProperties()
    {
        const string profile = """
            {"schema":1,"csp":null,"cspBuild":null,"gamma":null,"lcs":null,"style":null,
             "weatherFx":null,"controller":null,"filter":null,"filterSha256":null,
             "visual":{"Postprocesado":0,"Postprocesado":1}}
            """;
        Assert.Throws<System.Text.Json.JsonException>(() => PortableProfile.Parse(Encoding.UTF8.GetBytes(profile)));
    }

    private sealed class StubResponse(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(PublicDownload.CspUrl, request.RequestUri?.AbsoluteUri);
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
