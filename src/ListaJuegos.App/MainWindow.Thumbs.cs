using System.IO;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace ListaJuegos.App;

/// <summary>
/// Miniaturas de las portadas. Las portadas se guardan a 600×900 (o más) pero las tarjetas miden ~150–250 px:
/// decodificarlas enteras multiplica la memoria del proceso de la interfaz. Se sirven reducidas a <see cref="ThumbWidth"/>
/// px de ancho en https://app.lj/thumb/&lt;archivo&gt; y se guardan en covers/thumbs. El original sigue intacto
/// (lo usa el «Resumen del año» a tamaño completo por app.lj/cache/covers).
/// </summary>
public partial class MainWindow
{
    private const int ThumbWidth = 360;
    private static readonly SemaphoreSlim ThumbGate = new(2);
    private static string ThumbFolder => Path.Combine(Bridge.CoversFolder, "thumbs");

    /// <summary>Atiende https://app.lj/thumb/&lt;archivo&gt;. Devuelve false si la ruta no es de miniaturas.</summary>
    private bool ServeThumb(string path, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!path.StartsWith("thumb/", StringComparison.OrdinalIgnoreCase)) return false;
        var env = Web.CoreWebView2.Environment;
        var name = path["thumb/".Length..];
        var src = Path.Combine(Bridge.CoversFolder, name);
        if (name.Length == 0 || Path.GetFileName(name) != name || !File.Exists(src))
        {
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
            return true;
        }
        var ready = ThumbIfFresh(src);
        if (ready != null) { e.Response = FileResponse(env, ready); return true; }

        // Hay que crearla: fuera del hilo de la interfaz, con la petición en espera
        var deferral = e.GetDeferral();
        _ = Task.Run(async () =>
        {
            string file = src;
            await ThumbGate.WaitAsync();
            try { file = MakeThumb(src) ?? src; }
            catch { /* formato que WPF no sabe leer (p. ej. webp sin el códec): el original */ }
            finally { ThumbGate.Release(); }
            await Dispatcher.InvokeAsync(() =>
            {
                try { e.Response = FileResponse(env, file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", ""); }
                finally { deferral.Complete(); }
            });
        });
        return true;
    }

    private CoreWebView2WebResourceResponse FileResponse(CoreWebView2Environment env, string file) =>
        env.CreateWebResourceResponse(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), 200, "OK",
            $"Content-Type: {Mime.GetValueOrDefault(Path.GetExtension(file), "application/octet-stream")}\r\nCache-Control: no-cache");

    private static string ThumbPath(string src, string ext) => Path.Combine(ThumbFolder, Path.GetFileNameWithoutExtension(src) + ".w" + ThumbWidth + ext);

    /// <summary>Miniatura ya hecha y más nueva que la portada (o la propia portada si ya es pequeña); si no, null.</summary>
    private static string? ThumbIfFresh(string src)
    {
        var srcTime = File.GetLastWriteTimeUtc(src);
        foreach (var ext in new[] { ".jpg", ".png" })
        {
            var t = ThumbPath(src, ext);
            if (File.Exists(t) && File.GetLastWriteTimeUtc(t) >= srcTime) return t;
        }
        var small = Path.Combine(ThumbFolder, Path.GetFileNameWithoutExtension(src) + ".small");   // marca: no hace falta reducirla
        return File.Exists(small) && File.GetLastWriteTimeUtc(small) >= srcTime ? src : null;
    }

    private static string? MakeThumb(string src)
    {
        Directory.CreateDirectory(ThumbFolder);
        BitmapFrame head;
        using (var fs = File.OpenRead(src))
            head = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var w = head.PixelWidth;
        var alpha = head.Format.Masks.Count == 4 || head.Format == System.Windows.Media.PixelFormats.Bgra32 || head.Format == System.Windows.Media.PixelFormats.Pbgra32;
        if (w <= ThumbWidth)
        {
            File.WriteAllBytes(Path.Combine(ThumbFolder, Path.GetFileNameWithoutExtension(src) + ".small"), []);
            return null;
        }

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(src);
        bmp.DecodePixelWidth = ThumbWidth;           // el escalado lo hace WIC al decodificar (alta calidad, poca memoria)
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        bmp.EndInit();
        bmp.Freeze();

        BitmapEncoder enc = alpha ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 88 };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        var dst = ThumbPath(src, alpha ? ".png" : ".jpg");
        var tmp = dst + ".tmp";
        using (var o = File.Create(tmp)) enc.Save(o);
        File.Move(tmp, dst, true);
        return dst;
    }
}
