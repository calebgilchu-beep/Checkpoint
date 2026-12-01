using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ListaJuegos.Core.Update;

public sealed record UpdateAsset(string Name, string Url, long Size);

/// <summary>Una versión más nueva publicada en GitHub, con lo que hace falta para instalarla en este sistema.</summary>
public sealed record UpdateInfo(string Version, string Tag, string Notes, string PageUrl, UpdateAsset? Asset, UpdateAsset? Installer, UpdateAsset? Sums);

/// <summary>Cómo se puede aplicar la actualización en esta copia de la app.</summary>
public enum UpdateMode
{
    /// <summary>Se sustituye el propio archivo (.exe en Windows, .AppImage en Linux) y se reinicia.</summary>
    Replace,
    /// <summary>Windows con la carpeta sin permiso de escritura (instalación para todos): se ejecuta el instalador.</summary>
    Installer,
    /// <summary>Esta copia no se puede actualizar sola (ejecutada desde el código, sin AppImage…): se abre la página de la versión.</summary>
    Manual
}

public sealed class UpdateException(string message) : Exception(message);

/// <summary>
/// Actualizador: consulta la última versión publicada en GitHub (API pública, sin cuenta ni clave), descarga el archivo de
/// su plataforma, comprueba el SHA-256 de SHA256SUMS.txt y sustituye la app. Solo habla con github.com.
/// </summary>
public static class UpdateService
{
    public const string Repo = "calebgilchu-beep/Checkpoint";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases";
    private const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";

    /// <summary>Plataforma de esta copia: win-x64, win-arm64, x86_64 o aarch64 (como en los nombres de archivo).</summary>
    public static string Platform =>
        OperatingSystem.IsWindows() ? (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64")
        : RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";

    public static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Checkpoint-Updater/1.0");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    /// <summary>«v1.4.0» o «1.4.0» → versión comparable; null si no se entiende (p. ej. etiquetas de prueba).</summary>
    public static Version? ParseVersion(string? tag)
    {
        var m = Regex.Match(tag ?? "", @"^v?(\d+)\.(\d+)(?:\.(\d+))?$");
        return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0) : null;
    }

    /// <summary>Solo se descarga de GitHub, por HTTPS.</summary>
    public static bool IsTrustedUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && (u.Host == "github.com" || u.Host.EndsWith(".github.com") || u.Host.EndsWith(".githubusercontent.com"));

    /// <summary>Interpreta la respuesta de «releases/latest». Devuelve null si no hay nada más nuevo que <paramref name="current"/>.</summary>
    public static UpdateInfo? Parse(string json, Version current, string platform)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) return null;
        if ((r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) || (r.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True)) return null;
        var tag = r.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
        var v = ParseVersion(tag);
        if (v == null || v <= new Version(current.Major, current.Minor, Math.Max(current.Build, 0))) return null;
        var ver = v.ToString(3);

        var assets = new List<UpdateAsset>();
        if (r.TryGetProperty("assets", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var a in arr.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) ? n.GetString() : null;
                var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                if (name == null || url == null || !IsTrustedUrl(url)) continue;
                assets.Add(new UpdateAsset(name, url, a.TryGetProperty("size", out var s) && s.TryGetInt64(out var sz) ? sz : 0));
            }
        UpdateAsset? Find(string name) => assets.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        var main = OperatingSystem.IsWindows() ? Find($"Checkpoint-{ver}-{platform}.exe") : Find($"Checkpoint-{ver}-{platform}.AppImage");
        var setup = OperatingSystem.IsWindows() ? Find($"Checkpoint-Setup-{ver}.exe") : null;
        var page = r.TryGetProperty("html_url", out var h) && h.GetString() is { } hu && IsTrustedUrl(hu) ? hu : ReleasesPage;
        var notes = r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return new UpdateInfo(ver, tag!, notes.Length > 4000 ? notes[..4000] + "…" : notes, page, main, setup, Find("SHA256SUMS.txt"));
    }

    public static async Task<UpdateInfo?> CheckAsync(HttpClient http, Version current, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        using var resp = await http.GetAsync(LatestApi, cts.Token);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;     // sin publicaciones todavía
        if ((int)resp.StatusCode is 403 or 429) throw new UpdateException("GitHub ha limitado las consultas desde esta conexión. Prueba de nuevo dentro de un rato.");
        resp.EnsureSuccessStatusCode();
        return Parse(await resp.Content.ReadAsStringAsync(cts.Token), current, Platform);
    }

    // ───────────────────────────── cómo se aplica en esta copia ─────────────────────────────

    /// <summary>Solo para pruebas: ruta que se trata como «la app» en vez del proceso actual.</summary>
    public static string? TargetOverride { get; set; }

    /// <summary>Ruta del archivo que habría que sustituir: el .exe de Windows o el .AppImage de Linux; null si no procede.</summary>
    public static string? TargetPath()
    {
        if (TargetOverride != null) return TargetOverride;
        if (OperatingSystem.IsWindows())
        {
            var p = Environment.ProcessPath;
            return p != null && Path.GetFileName(p).Equals("Checkpoint.exe", StringComparison.OrdinalIgnoreCase) ? p : null;
        }
        var ai = Environment.GetEnvironmentVariable("APPIMAGE");
        return !string.IsNullOrEmpty(ai) && File.Exists(ai) ? ai : null;
    }

    public static bool CanWriteNextTo(string path)
    {
        try
        {
            var probe = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".ck-write-{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static UpdateMode ModeFor(UpdateInfo info)
    {
        var target = TargetPath();
        if (target == null || info.Sums == null) return UpdateMode.Manual;
        if (CanWriteNextTo(target)) return info.Asset != null ? UpdateMode.Replace : UpdateMode.Manual;
        return OperatingSystem.IsWindows() && info.Installer != null ? UpdateMode.Installer : UpdateMode.Manual;
    }

    // ───────────────────────────── descarga y comprobación ─────────────────────────────

    /// <summary>Hash esperado de <paramref name="name"/> en un SHA256SUMS.txt («hash  nombre» por línea).</summary>
    public static string? HashFromSums(string sums, string name)
    {
        foreach (var line in sums.Split('\n'))
        {
            var m = Regex.Match(line.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
            if (m.Success && m.Groups[2].Value.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) return m.Groups[1].Value.ToLowerInvariant();
        }
        return null;
    }

    public static string FileSha256(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    /// <summary>Descarga <paramref name="asset"/> a <paramref name="dir"/> y comprueba su SHA-256. Borra el archivo si no coincide.</summary>
    public static async Task<string> DownloadVerifiedAsync(HttpClient http, UpdateInfo info, UpdateAsset asset, string dir, Action<long, long>? progress, CancellationToken ct = default)
    {
        if (info.Sums == null || !IsTrustedUrl(asset.Url)) throw new UpdateException("Esta versión no trae la suma de comprobación (SHA256SUMS.txt), así que no se instala sola.");
        string sums;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            sums = await http.GetStringAsync(info.Sums.Url, cts.Token);
        }
        var expected = HashFromSums(sums, asset.Name) ?? throw new UpdateException($"SHA256SUMS.txt no incluye «{asset.Name}».");

        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, asset.Name + ".part");
        try
        {
            using (var resp = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? asset.Size;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(dest);
                var buf = new byte[81920];
                long done = 0; int n; var last = Stopwatch.StartNew();
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (last.ElapsedMilliseconds > 150) { progress?.Invoke(done, total); last.Restart(); }
                }
                progress?.Invoke(done, total);
            }
            if (FileSha256(dest) != expected) throw new UpdateException("El archivo descargado no coincide con su suma de comprobación. No se instala.");
            var final = Path.Combine(dir, asset.Name);
            File.Move(dest, final, true);
            return final;
        }
        catch { try { File.Delete(dest); } catch { } throw; }
    }

    // ───────────────────────────── aplicar ─────────────────────────────

    /// <summary>Variable de entorno con el PID del proceso que debe terminar antes de que arranque el nuevo (instancia única en Windows).</summary>
    public const string WaitPidVar = "CHECKPOINT_WAIT_PID";

    /// <summary>Si esta copia la ha lanzado un actualizador, espera a que termine la anterior y borra el .exe viejo.</summary>
    public static void WaitForPreviousInstance()
    {
        var v = Environment.GetEnvironmentVariable(WaitPidVar);
        if (v == null) return;
        Environment.SetEnvironmentVariable(WaitPidVar, null);
        if (int.TryParse(v, out var pid) && pid != Environment.ProcessId)
        {
            try { using var p = Process.GetProcessById(pid); p.WaitForExit(20000); }
            catch (ArgumentException) { /* ya terminó */ }
            catch (InvalidOperationException) { }
        }
    }

    /// <summary>Borra lo que dejó una actualización anterior (el .exe renombrado). Mejor esfuerzo.</summary>
    public static void CleanLeftovers()
    {
        try
        {
            var t = TargetPath();
            if (t != null && OperatingSystem.IsWindows()) File.Delete(t + ".old");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Sustituye el archivo de la app por <paramref name="newFile"/> y lanza la nueva. El que llama debe cerrar la app justo después.</summary>
    public static void ReplaceAndRestart(string newFile, string? openPath)
    {
        var target = TargetPath() ?? throw new UpdateException("Esta copia de Checkpoint no se puede actualizar sola.");
        var dir = Path.GetDirectoryName(Path.GetFullPath(target))!;
        var staged = Path.Combine(dir, ".Checkpoint.new" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        try
        {
            File.Copy(newFile, staged, true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(staged, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                File.Move(staged, target, true);       // rename sobre el AppImage en uso: el inodo viejo sigue vivo hasta que salga
            }
            else
            {
                // Un .exe en uso se puede renombrar pero no sobrescribir
                var old = target + ".old";
                try { File.Delete(old); } catch (IOException) { }
                File.Move(target, old);
                try { File.Move(staged, target); }
                catch { File.Move(old, target); throw; }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(staged); } catch { }
            throw new UpdateException("No se pudo sustituir el programa: " + e.Message);
        }
        try { File.Delete(newFile); } catch { }

        var psi = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = dir };
        if (openPath != null && File.Exists(openPath)) psi.ArgumentList.Add(openPath);
        psi.Environment[WaitPidVar] = Environment.ProcessId.ToString();
        if (!OperatingSystem.IsWindows()) foreach (var k in new[] { "APPDIR", "APPIMAGE", "ARGV0", "OWD" }) psi.Environment.Remove(k);
        Process.Start(psi);
    }

    /// <summary>Windows sin permiso de escritura: lanza el instalador (pide permisos de administrador) y el que llama cierra la app.</summary>
    public static void RunInstaller(string setupExe) =>
        Process.Start(new ProcessStartInfo(setupExe) { UseShellExecute = true });
}
