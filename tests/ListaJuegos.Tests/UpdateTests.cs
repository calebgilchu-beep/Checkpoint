using System.Net;
using System.Security.Cryptography;
using System.Text;
using ListaJuegos.Core.Update;

namespace ListaJuegos.Tests;

/// <summary>Actualizador: interpretar la publicación de GitHub, elegir el archivo, verificar el SHA-256 y solo confiar en GitHub.</summary>
public class UpdateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lj-upd-" + Guid.NewGuid().ToString("N"));
    public UpdateTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static string Release(string tag, bool prerelease = false, params string[] assets) =>
        "{\"tag_name\":\"" + tag + "\",\"prerelease\":" + (prerelease ? "true" : "false") + ",\"draft\":false,\"html_url\":\"https://github.com/calebgilchu-beep/Checkpoint/releases/tag/" + tag + "\",\"body\":\"Notas\",\"assets\":[" +
        string.Join(",", assets.Select(a => "{\"name\":\"" + a + "\",\"size\":10,\"browser_download_url\":\"https://github.com/calebgilchu-beep/Checkpoint/releases/download/" + tag + "/" + a + "\"}")) + "]}";

    [Theory]
    [InlineData("v1.4.0", 1, 4, 0)]
    [InlineData("1.10.2", 1, 10, 2)]
    [InlineData("v2.0", 2, 0, 0)]
    public void Versiones_validas(string tag, int a, int b, int c) => Assert.Equal(new Version(a, b, c), UpdateService.ParseVersion(tag));

    [Theory]
    [InlineData("latest")]
    [InlineData("v1.4.0-beta")]
    [InlineData("")]
    [InlineData(null)]
    public void Versiones_no_validas(string? tag) => Assert.Null(UpdateService.ParseVersion(tag));

    [Fact]
    public void Solo_hay_actualizacion_si_la_version_es_mayor()
    {
        var json = Release("v1.4.1", false, "SHA256SUMS.txt");
        Assert.NotNull(UpdateService.Parse(json, new Version(1, 4, 0, 0), "x86_64"));
        Assert.Null(UpdateService.Parse(json, new Version(1, 4, 1, 0), "x86_64"));
        Assert.Null(UpdateService.Parse(json, new Version(1, 5, 0, 0), "x86_64"));
        Assert.NotNull(UpdateService.Parse(Release("v1.10.0", false), new Version(1, 9, 9, 0), "x86_64"));   // 1.10 > 1.9, no es comparación de texto
    }

    [Fact]
    public void Ignora_borradores_y_prepublicaciones()
    {
        Assert.Null(UpdateService.Parse(Release("v9.0.0", true), new Version(1, 0, 0), "x86_64"));
        Assert.Null(UpdateService.Parse("{\"tag_name\":\"v9.0.0\",\"draft\":true,\"assets\":[]}", new Version(1, 0, 0), "x86_64"));
    }

    [Fact]
    public void Elige_el_archivo_de_su_plataforma_y_la_suma()
    {
        var plat = UpdateService.Platform;
        var ext = OperatingSystem.IsWindows() ? ".exe" : ".AppImage";
        var json = Release("v1.4.1", false, "Checkpoint-1.4.1-win-x64.exe", "Checkpoint-Setup-1.4.1.exe", "Checkpoint-1.4.1-x86_64.AppImage", "Checkpoint-1.4.1-aarch64.AppImage", "Checkpoint-1.4.1-win-arm64.exe", "SHA256SUMS.txt", "install-checkpoint.sh");
        var info = UpdateService.Parse(json, new Version(1, 4, 0), plat)!;
        Assert.Equal($"Checkpoint-1.4.1-{plat}{ext}", info.Asset!.Name);
        Assert.Equal("SHA256SUMS.txt", info.Sums!.Name);
        Assert.Equal(OperatingSystem.IsWindows() ? "Checkpoint-Setup-1.4.1.exe" : null, info.Installer?.Name);
        Assert.Equal("1.4.1", info.Version);
    }

    [Fact]
    public void Sin_el_archivo_de_la_plataforma_no_hay_asset()
    {
        var info = UpdateService.Parse(Release("v1.4.1", false, "SHA256SUMS.txt"), new Version(1, 4, 0), "x86_64")!;
        Assert.Null(info.Asset);
    }

    [Theory]
    [InlineData("https://github.com/a/b/releases/download/v1/x.exe", true)]
    [InlineData("https://objects.githubusercontent.com/x", true)]
    [InlineData("https://release-assets.githubusercontent.com/x", true)]
    [InlineData("http://github.com/a/b/x.exe", false)]
    [InlineData("https://evil.com/github.com/x.exe", false)]
    [InlineData("https://github.com.evil.com/x.exe", false)]
    [InlineData("https://notgithub.com/x.exe", false)]
    [InlineData("file:///C:/x.exe", false)]
    public void Solo_se_confia_en_github_por_https(string url, bool ok) => Assert.Equal(ok, UpdateService.IsTrustedUrl(url));

    [Fact]
    public void Descarta_urls_de_otros_sitios_en_la_publicacion()
    {
        var json = "{\"tag_name\":\"v1.4.1\",\"assets\":[{\"name\":\"Checkpoint-1.4.1-x86_64.AppImage\",\"size\":1,\"browser_download_url\":\"https://evil.example/Checkpoint.AppImage\"}]}";
        Assert.Null(UpdateService.Parse(json, new Version(1, 4, 0), "x86_64")!.Asset);
    }

    [Fact]
    public void Lee_el_hash_de_SHA256SUMS()
    {
        var h1 = new string('a', 64); var h2 = new string('B', 64);
        var sums = $"{h1}  Checkpoint-1.4.1-win-x64.exe\n{h2} *Checkpoint-1.4.1-x86_64.AppImage\r\nbasura\n";
        Assert.Equal(h1, UpdateService.HashFromSums(sums, "Checkpoint-1.4.1-win-x64.exe"));
        Assert.Equal(new string('b', 64), UpdateService.HashFromSums(sums, "checkpoint-1.4.1-x86_64.appimage"));
        Assert.Null(UpdateService.HashFromSums(sums, "otro.exe"));
    }

    private sealed class Stub(Func<string, byte[]?> serve) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var b = serve(r.RequestUri!.AbsoluteUri);
            return Task.FromResult(b == null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(b) });
        }
    }

    private static UpdateInfo Info(string name) => new("1.4.1", "v1.4.1", "", UpdateService.ReleasesPage,
        new UpdateAsset(name, "https://github.com/x/y/releases/download/v1.4.1/" + name, 5),
        null, new UpdateAsset("SHA256SUMS.txt", "https://github.com/x/y/releases/download/v1.4.1/SHA256SUMS.txt", 1));

    [Fact]
    public async Task Descarga_y_verifica_el_hash()
    {
        var data = Encoding.UTF8.GetBytes("contenido del programa");
        var hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var http = new HttpClient(new Stub(u => u.EndsWith("SHA256SUMS.txt") ? Encoding.UTF8.GetBytes($"{hash}  App.bin\n") : u.EndsWith("App.bin") ? data : null));
        long last = 0;
        var file = await UpdateService.DownloadVerifiedAsync(http, Info("App.bin"), Info("App.bin").Asset!, _dir, (d, _) => last = d);
        Assert.Equal(data, File.ReadAllBytes(file));
        Assert.Equal(data.Length, last);
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
    }

    [Fact]
    public async Task Un_archivo_alterado_se_rechaza_y_se_borra()
    {
        var good = new string('0', 64);
        var http = new HttpClient(new Stub(u => u.EndsWith("SHA256SUMS.txt") ? Encoding.UTF8.GetBytes($"{good}  App.bin\n") : Encoding.UTF8.GetBytes("manipulado")));
        var ex = await Assert.ThrowsAsync<UpdateException>(() => UpdateService.DownloadVerifiedAsync(http, Info("App.bin"), Info("App.bin").Asset!, _dir, null));
        Assert.Contains("suma de comprobación", ex.Message);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Sin_suma_o_sin_la_linea_del_archivo_no_se_instala()
    {
        var http = new HttpClient(new Stub(u => u.EndsWith("SHA256SUMS.txt") ? Encoding.UTF8.GetBytes("nada\n") : [1, 2, 3]));
        await Assert.ThrowsAsync<UpdateException>(() => UpdateService.DownloadVerifiedAsync(http, Info("App.bin"), Info("App.bin").Asset!, _dir, null));
        var sinSumas = Info("App.bin") with { Sums = null };
        await Assert.ThrowsAsync<UpdateException>(() => UpdateService.DownloadVerifiedAsync(http, sinSumas, sinSumas.Asset!, _dir, null));
    }

    [Fact]
    public void Desde_el_codigo_o_sin_suma_la_actualizacion_es_manual()
    {
        // En las pruebas el proceso es «testhost», no Checkpoint.exe ni un AppImage: no se puede sustituir
        Assert.Equal(UpdateMode.Manual, UpdateService.ModeFor(Info("App.bin")));
        Assert.Equal(UpdateMode.Manual, UpdateService.ModeFor(Info("App.bin") with { Sums = null }));
    }

    [Fact]
    public void Se_sabe_si_se_puede_escribir_en_una_carpeta()
    {
        Assert.True(UpdateService.CanWriteNextTo(Path.Combine(_dir, "a.bin")));
        Assert.False(UpdateService.CanWriteNextTo(Path.Combine(_dir, "no-existe", "a.bin")));
    }

    [Fact]
    public void Sustituye_el_programa_y_lo_relanza()
    {
        // Programa «instalado» falso que termina al instante; en Windows se usan .exe reales del sistema
        string target = Path.Combine(_dir, OperatingSystem.IsWindows() ? "Checkpoint.exe" : "Checkpoint.AppImage");
        string fresh = Path.Combine(_dir, "nuevo.bin");
        if (OperatingSystem.IsWindows())
        {
            File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), target);
            File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), fresh);
        }
        else
        {
            var nl = ((char)10).ToString();
            File.WriteAllText(target, "#!/bin/sh" + nl + "exit 0" + nl); File.WriteAllText(fresh, "#!/bin/sh" + nl + "# nuevo" + nl + "exit 0" + nl);
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var newBytes = File.ReadAllBytes(fresh);
        UpdateService.TargetOverride = target;
        try
        {
            UpdateService.ReplaceAndRestart(fresh, null);
            Assert.Equal(newBytes, File.ReadAllBytes(target));
            Assert.False(File.Exists(fresh));                                  // el descargado se borra
            Assert.Empty(Directory.GetFiles(_dir, ".Checkpoint.new*"));       // y no queda el temporal
            if (OperatingSystem.IsWindows())
            {
                Assert.True(File.Exists(target + ".old"));                     // el viejo se renombra (en uso no se puede sobrescribir)
                UpdateService.CleanLeftovers();
                Assert.False(File.Exists(target + ".old"));
            }
        }
        finally { UpdateService.TargetOverride = null; }
    }

    [Fact]
    public void Si_no_hay_donde_escribir_no_toca_el_programa()
    {
        var target = Path.Combine(_dir, "no-existe", OperatingSystem.IsWindows() ? "Checkpoint.exe" : "Checkpoint.AppImage");
        var fresh = Path.Combine(_dir, "nuevo.bin"); File.WriteAllText(fresh, "x");
        UpdateService.TargetOverride = target;
        try { Assert.Throws<UpdateException>(() => UpdateService.ReplaceAndRestart(fresh, null)); }
        finally { UpdateService.TargetOverride = null; }
        Assert.True(File.Exists(fresh));
    }
}
