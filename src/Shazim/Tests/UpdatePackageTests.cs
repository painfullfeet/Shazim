using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Shazim.Core.Interfaces;
using Shazim.Core.Updates;
using Xunit;

namespace Shazim.Tests;

/// <summary>Updates download the compressed portable package when its checksum is signed, else the installer.</summary>
public class UpdatePackageTests
{
    private const string Base = "https://github.com/painfullfeet/Shazim/releases/download/v2.1.0/";
    private static readonly string ReleaseJson = $$"""
    {
      "tag_name": "v2.1.0", "name": "Shazim 2.1.0", "draft": false, "prerelease": false, "body": "notes",
      "html_url": "https://github.com/painfullfeet/Shazim/releases/tag/v2.1.0",
      "assets": [
        { "name": "Shazim-Setup-2.1.0.exe", "size": 1000, "browser_download_url": "{{Base}}Shazim-Setup-2.1.0.exe" },
        { "name": "Shazim-2.1.0-portable-x64.zip", "size": 500, "browser_download_url": "{{Base}}Shazim-2.1.0-portable-x64.zip" },
        { "name": "SHA256SUMS.txt", "size": 90, "browser_download_url": "{{Base}}SHA256SUMS.txt" },
        { "name": "SHA256SUMS.txt.sig", "size": 90, "browser_download_url": "{{Base}}SHA256SUMS.txt.sig" }
      ]
    }
    """;

    private static readonly byte[] Exe = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("new Shazim.exe ", 2000)));

    [Fact]
    public void ParseRelease_FindsThePortablePackage()
    {
        Assert.Equal("Shazim-2.1.0-portable-x64.zip", UpdateParser.ParseRelease(ReleaseJson)!.PortableAsset!.Name);
    }

    [Fact]
    public async Task Download_PrefersTheCompressedPackage()
    {
        var zip = Zip(("Shazim.exe", Exe), ("portable.txt", Encoding.UTF8.GetBytes("portable")));
        var (service, handler) = NewService(zip, Exe, listZip: true);

        var path = await service.DownloadAsync(UpdateParser.ParseRelease(ReleaseJson)!, null);

        Assert.Equal("Shazim-Setup-2.1.0.exe", Path.GetFileName(path));
        Assert.Equal(Exe, File.ReadAllBytes(path));
        Assert.DoesNotContain(handler.Requests, r => r.RequestUri!.AbsolutePath.EndsWith(".exe"));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "Shazim-2.1.0-portable-x64.zip")));
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }

    [Fact]
    public async Task Download_UsesTheInstallerWhenThePackageIsNotSigned()
    {
        var zip = Zip(("Shazim.exe", Exe));
        var (service, handler) = NewService(zip, Exe, listZip: false);

        var path = await service.DownloadAsync(UpdateParser.ParseRelease(ReleaseJson)!, null);

        Assert.Equal(Exe, File.ReadAllBytes(path));
        Assert.DoesNotContain(handler.Requests, r => r.RequestUri!.AbsolutePath.EndsWith(".zip"));
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }

    [Fact]
    public async Task Download_FallsBackToTheInstallerWhenThePackageHasNoExe()
    {
        var zip = Zip(("readme.txt", Encoding.UTF8.GetBytes("hello")));
        var (service, handler) = NewService(zip, Exe, listZip: true);

        var path = await service.DownloadAsync(UpdateParser.ParseRelease(ReleaseJson)!, null);

        Assert.Equal(Exe, File.ReadAllBytes(path));
        Assert.Contains(handler.Requests, r => r.RequestUri!.AbsolutePath.EndsWith(".exe"));
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }

    [Fact]
    public async Task Download_FallsBackWhenThePackagedExeIsNotTheSignedInstaller()
    {
        var zip = Zip(("Shazim.exe", Encoding.UTF8.GetBytes("some other exe")));
        var (service, handler) = NewService(zip, Exe, listZip: true);

        var path = await service.DownloadAsync(UpdateParser.ParseRelease(ReleaseJson)!, null);

        Assert.Equal(Exe, File.ReadAllBytes(path));
        Assert.Contains(handler.Requests, r => r.RequestUri!.AbsolutePath.EndsWith(".exe"));
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }

    [Fact]
    public async Task Download_RefusesATamperedPackage()
    {
        var zip = Zip(("Shazim.exe", Exe));
        var (service, _) = NewService(zip, Exe, listZip: true, tamperZip: true);
        await Assert.ThrowsAsync<Shazim.App.Services.UpdateException>(() => service.DownloadAsync(UpdateParser.ParseRelease(ReleaseJson)!, null));
    }

    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in entries)
            {
                using var s = archive.CreateEntry(name, CompressionLevel.Optimal).Open();
                s.Write(data);
            }
        return ms.ToArray();
    }

    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    private static (Shazim.App.Services.UpdateService, BytesHandler) NewService(byte[] zip, byte[] exe, bool listZip, bool tamperZip = false)
    {
        var sums = $"{Sha(exe)}  Shazim-Setup-2.1.0.exe" + (listZip ? $"\n{Sha(zip)}  Shazim-2.1.0-portable-x64.zip" : "");
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var sig = Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(sums), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var servedZip = tamperZip ? zip.Concat(new byte[] { 0 }).ToArray() : zip;
        var handler = new BytesHandler(path => path switch
        {
            var p when p.EndsWith(".txt") => Encoding.UTF8.GetBytes(sums),
            var p when p.EndsWith(".sig") => Encoding.ASCII.GetBytes(sig),
            var p when p.EndsWith(".zip") => servedZip,
            _ => exe
        });
        var settings = new Shazim.App.SettingsService(Path.Combine(Path.GetTempPath(), $"shazim_settings_{Guid.NewGuid():N}.json"));
        var service = new Shazim.App.Services.UpdateService(new BytesFactory(handler), settings,
            new Shazim.Core.Services.NullLogger<Shazim.App.Services.UpdateService>())
        { TrustedPublicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) };
        return (service, handler);
    }

    private sealed class BytesHandler(Func<string, byte[]> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(respond(request.RequestUri!.AbsolutePath)) });
        }
    }

    private sealed class BytesFactory(HttpMessageHandler handler) : IAppHttpClientFactory
    {
        private readonly HttpClient _client = new(handler);
        public HttpClient CreateClient() => _client;
    }
}
