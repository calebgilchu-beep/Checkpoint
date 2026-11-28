using System.Runtime.InteropServices;
using ListaJuegos.Core;

namespace ListaJuegos.App;

/// <summary>
/// Miniaturas de las portadas en Linux, con GdkPixbuf (viene siempre con GTK, sin dependencias nuevas).
/// Las portadas se guardan a 600×900 o más, pero las tarjetas miden ~150–250 px: WebKitGTK las decodifica y escala en
/// la CPU, y con muchas portadas eso se nota al desplazar. Se reducen a <see cref="Width"/> px en covers/thumbs.
/// Si algo falla (biblioteca o formato), se usa la portada original.
/// </summary>
internal static class Thumbs
{
    public const int Width = 360;
    public static string Folder => Path.Combine(Bridge.CoversFolder, "thumbs");

    private const string Pixbuf = "libgdk_pixbuf-2.0.so.0", GObject = "libgobject-2.0.so.0", GLib = "libglib-2.0.so.0";
    [DllImport(Pixbuf)] private static extern IntPtr gdk_pixbuf_get_file_info(string filename, out int width, out int height);
    [DllImport(Pixbuf)] private static extern IntPtr gdk_pixbuf_new_from_file_at_scale(string filename, int width, int height, bool preserveAspect, out IntPtr error);
    [DllImport(Pixbuf)] private static extern bool gdk_pixbuf_get_has_alpha(IntPtr pixbuf);
    [DllImport(Pixbuf)] private static extern bool gdk_pixbuf_savev(IntPtr pixbuf, string filename, string type, string?[] keys, string?[] values, out IntPtr error);
    [DllImport(GObject)] private static extern void g_object_unref(IntPtr obj);
    [DllImport(GLib)] private static extern void g_error_free(IntPtr error);

    private static bool _broken;
    private static readonly object Gate = new();

    private static string PathFor(string src, string ext) => Path.Combine(Folder, Path.GetFileNameWithoutExtension(src) + ".w" + Width + ext);

    /// <summary>Miniatura ya hecha y al día; si no la hay, null (se sirve el original).</summary>
    public static string? Existing(string src)
    {
        var t0 = File.GetLastWriteTimeUtc(src);
        foreach (var ext in new[] { ".jpg", ".png" })
        {
            var t = PathFor(src, ext);
            if (File.Exists(t) && File.GetLastWriteTimeUtc(t) >= t0) return t;
        }
        return null;
    }

    /// <summary>Crea la miniatura si hace falta (llamar fuera del hilo de la ventana).</summary>
    public static void Ensure(string src)
    {
        if (_broken || !File.Exists(src) || Existing(src) != null) return;
        lock (Gate)
        {
            if (Existing(src) != null) return;
            try
            {
                if (gdk_pixbuf_get_file_info(src, out var w, out _) == IntPtr.Zero || w <= Width) return;   // ya es pequeña
                var pb = gdk_pixbuf_new_from_file_at_scale(src, Width, -1, true, out var err);
                if (pb == IntPtr.Zero) { if (err != IntPtr.Zero) g_error_free(err); return; }
                try
                {
                    Directory.CreateDirectory(Folder);
                    var alpha = gdk_pixbuf_get_has_alpha(pb);
                    var dst = PathFor(src, alpha ? ".png" : ".jpg");
                    var tmp = dst + ".tmp";
                    var ok = alpha
                        ? gdk_pixbuf_savev(pb, tmp, "png", new string?[] { null }, new string?[] { null }, out err)
                        : gdk_pixbuf_savev(pb, tmp, "jpeg", new string?[] { "quality", null }, new string?[] { "88", null }, out err);
                    if (ok) File.Move(tmp, dst, true);
                    else { if (err != IntPtr.Zero) g_error_free(err); File.Delete(tmp); }
                }
                finally { g_object_unref(pb); }
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { _broken = true; }
            catch (IOException) { }
        }
    }
}
