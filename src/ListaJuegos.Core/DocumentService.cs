using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ListaJuegos.Core.Container;
using ListaJuegos.Core.Parsing;

namespace ListaJuegos.Core;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}

public sealed record SaveResult(string Path, string EncodingName, bool EncodingUpgraded);

public static class DocumentService
{
    static DocumentService() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static FileKind KindFromPath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".md" or ".markdown" or ".mdown" => FileKind.Md,
            CheckpointFile.Extension => FileKind.Checkpoint,
            _ => FileKind.Txt
        };

    /// <summary>Nombre corto del tipo de archivo que usa la interfaz: txt, md o checkpoint.</summary>
    public static string KindName(FileKind kind) => kind switch { FileKind.Md => "md", FileKind.Checkpoint => "checkpoint", _ => "txt" };

    public static FileKind KindFromName(string? name) => name switch { "md" => FileKind.Md, "checkpoint" => FileKind.Checkpoint, _ => FileKind.Txt };

    /// <summary>Texto → documento. El .checkpoint no es texto: aquí se trata como .txt (la vista de texto solo enseña txt y md).</summary>
    public static GameDocument Parse(string text, FileKind kind) =>
        kind == FileKind.Md ? MdFormat.Parse(text) : TxtFormat.Parse(text);

    /// <summary>Abre una lista. Un .checkpoint cifrado necesita <paramref name="password"/> (si no, <see cref="CheckpointException"/>).</summary>
    public static GameDocument Load(string path, string? password = null) => LoadAny(path, password, out _);

    /// <summary>Como <see cref="Load"/>, y si es un .checkpoint devuelve también su sesión (versiones, portadas, contraseña).</summary>
    public static GameDocument LoadAny(string path, string? password, out CheckpointSession? session)
    {
        var bytes = File.ReadAllBytes(path);
        if (CheckpointFile.IsCheckpoint(bytes))
        {
            session = CheckpointSession.Open(bytes, password);
            return session.Data.Doc;
        }
        session = null;
        var (text, enc, bom) = Decode(bytes);
        var doc = Parse(text, KindFromPath(path));
        doc.Layout.EncodingName = enc;
        doc.Layout.Bom = bom;
        return doc;
    }

    public static string Serialize(GameDocument doc, FileKind kind) =>
        kind == FileKind.Md ? MdFormat.Write(doc) : TxtFormat.Write(doc);

    /// <summary>Guarda de forma segura (archivo temporal + reemplazo) y opcionalmente deja una copia .bak.
    /// En un .checkpoint nuevo se guarda sin contraseña; para conservar versiones y contraseña usa <see cref="SaveCheckpoint"/>.</summary>
    public static SaveResult Save(GameDocument doc, string path, bool backup)
    {
        var kind = KindFromPath(path);
        if (kind == FileKind.Checkpoint) return SaveCheckpoint(CheckpointSession.New(doc), doc, path, backup, null);
        var text = Serialize(doc, kind);
        var (bytes, encName, upgraded) = Encode(text, doc.Layout);
        WriteAtomic(path, bytes, backup);
        if (upgraded) { doc.Layout.EncodingName = encName; doc.Layout.Bom = false; }
        return new SaveResult(path, encName, upgraded);
    }

    /// <summary>Guarda un .checkpoint con su sesión: añade la versión anterior al historial y cifra si hay contraseña.</summary>
    public static SaveResult SaveCheckpoint(CheckpointSession session, GameDocument doc, string path, bool backup, string? appVersion)
    {
        var bytes = session.Build(doc, DateTime.Now, appVersion);
        WriteAtomic(path, bytes, backup);
        session.Commit(doc);
        return new SaveResult(path, "utf-8", false);
    }

    private static void WriteAtomic(string path, byte[] bytes, bool backup)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        if (backup && File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(tmp, bytes);
        if (File.Exists(path)) File.Replace(tmp, path, null, ignoreMetadataErrors: true);
        else File.Move(tmp, path);
    }

    public static GameDocument NewTemplate(DateTime today)
    {
        var doc = new GameDocument
        {
            Header = $"Lista de los juegos que me he pasado (Actualizado el {today:dd/MM/yyyy})",
            HasHeader = true
        };
        doc.Sections.Add(new Section { Name = SectionKinds.DefaultFirstSection, Implicit = true });
        doc.Sections.Add(new Section { Name = "Inconclusos" });
        doc.Sections.Add(new Section { Name = "Por jugar" });
        return doc;
    }

    public static void TouchHeaderDate(GameDocument doc, DateTime today)
    {
        if (doc.HasHeader && doc.Header.Trim().Length > 0) doc.Header = TxtFormat.UpdateHeaderDate(doc.Header, today);
    }

    public static (string text, string encoding, bool bom) Decode(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return (Encoding.UTF8.GetString(b, 3, b.Length - 3), "utf-8", true);
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return (Encoding.Unicode.GetString(b, 2, b.Length - 2), "utf-16", true);
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return (Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2), "utf-16BE", true);
        try
        {
            return (new UTF8Encoding(false, true).GetString(b), "utf-8", false);
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.GetEncoding(1252).GetString(b), "windows-1252", false);
        }
    }

    public static (byte[] bytes, string encoding, bool upgraded) Encode(string text, TextLayout lay)
    {
        Encoding enc = lay.EncodingName switch
        {
            "utf-16" => new UnicodeEncoding(false, false),
            "utf-16BE" => new UnicodeEncoding(true, false),
            "windows-1252" => Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback),
            _ => new UTF8Encoding(false)
        };
        try
        {
            var body = enc.GetBytes(text);
            if (!lay.Bom) return (body, lay.EncodingName, false);
            var pre = lay.EncodingName == "utf-8" ? new byte[] { 0xEF, 0xBB, 0xBF } : enc.GetPreamble();
            if (pre.Length == 0) pre = lay.EncodingName == "utf-16BE" ? new byte[] { 0xFE, 0xFF } : new byte[] { 0xFF, 0xFE };
            return (pre.Concat(body).ToArray(), lay.EncodingName, false);
        }
        catch (EncoderFallbackException)
        {
            // El texto tiene caracteres (★, emojis…) que el ANSI original no admite: se guarda en UTF-8.
            return (new UTF8Encoding(false).GetBytes(text), "utf-8", true);
        }
    }
}
