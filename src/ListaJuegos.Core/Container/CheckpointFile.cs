using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ListaJuegos.Core.Parsing;
using ListaJuegos.Core.Stats;

namespace ListaJuegos.Core.Container;

public enum CheckpointError { NeedPassword, WrongPassword, Corrupt, UnsupportedVersion }

public sealed class CheckpointException(CheckpointError code, string message) : Exception(message)
{
    public CheckpointError Code { get; } = code;
}

/// <summary>Datos de la lista visibles de un vistazo (también sin abrir el contenido si el archivo no lleva contraseña).</summary>
public sealed class CheckpointMeta
{
    public string Name { get; set; } = "";
    public int Games { get; set; }
    public int Completed { get; set; }
    public double Hours { get; set; }
    public double? Rating { get; set; }
    public string? TopPlatform { get; set; }
    public DateTime Created { get; set; }
    public DateTime Updated { get; set; }
}

/// <summary>Cabecera en claro del archivo. Con contraseña no lleva estadísticas.</summary>
public sealed class CheckpointHeader
{
    public string Format { get; set; } = "checkpoint";
    public int Version { get; set; } = CheckpointFile.CurrentVersion;
    public string? AppVersion { get; set; }
    public bool Encrypted { get; set; }
    public string? Kdf { get; set; }
    public int Iterations { get; set; }
    public string? Salt { get; set; }
    public CheckpointMeta? Meta { get; set; }
}

public sealed class CheckpointHistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public DateTime Ts { get; set; }
    public string? Label { get; set; }
    public int Games { get; set; }
    public GameDocument Doc { get; set; } = new();
}

public sealed class CheckpointCover
{
    public string Ext { get; set; } = ".jpg";
    public string Data { get; set; } = "";
}

/// <summary>Todo lo que lleva un .checkpoint: la lista y lo propio del formato (versiones, portadas, resumen).</summary>
public sealed class CheckpointData
{
    public GameDocument Doc { get; set; } = new();
    public CheckpointMeta Meta { get; set; } = new();
    public List<CheckpointHistoryEntry> History { get; set; } = new();
    /// <summary>Clave de portada (la misma de la caché: sgdb:ID, steam:ID, xbox:ID, t:título) → miniatura.</summary>
    public Dictionary<string, CheckpointCover> Covers { get; set; } = new();
    /// <summary>Icono propio de la lista (.ico en Base64); null si no tiene.</summary>
    public string? Icon { get; set; }
}

/// <summary>
/// Formato propio .checkpoint: el modelo de la lista en JSON, comprimido (Brotli) y cifrado (AES-256-GCM).
/// <code>
/// "CKPT" | versión(1) | flags(1) | longitud de la cabecera(4, LE) | cabecera JSON | nonce(12) | tag(16) | datos cifrados
/// </code>
/// La cabecera y el prefijo van como datos asociados del cifrado: tocarlos invalida el archivo.
/// Sin contraseña la clave es una constante de la app (ofusca, no protege); con contraseña, PBKDF2-SHA256.
/// </summary>
public static class CheckpointFile
{
    public const int CurrentVersion = 1;
    public const string Extension = ".checkpoint";
    public const int Iterations = 600_000;
    public const long MaxPlain = 256L * 1024 * 1024;
    public const int MaxCoversBytes = 8 * 1024 * 1024;
    private const int PrefixLen = 10, NonceLen = 12, TagLen = 16, SaltLen = 16;
    private static readonly byte[] Magic = "CKPT"u8.ToArray();

    private static readonly JsonSerializerOptions Opt = Json.Options;

    public static bool IsCheckpoint(ReadOnlySpan<byte> b) => b.Length >= PrefixLen && b[..4].SequenceEqual(Magic);

    public static bool IsCheckpointPath(string path) =>
        Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

    // ───────────────────────────── cabecera ─────────────────────────────

    /// <summary>Lee solo la cabecera (sin contraseña, sin descifrar ni descomprimir).</summary>
    public static CheckpointHeader Peek(byte[] bytes) => ParseHeader(bytes, out _);

    public static CheckpointHeader PeekFile(string path)
    {
        using var f = File.OpenRead(path);
        var prefix = new byte[PrefixLen];
        if (f.Read(prefix, 0, PrefixLen) < PrefixLen) throw Corrupt();
        if (!IsCheckpoint(prefix)) throw Corrupt();
        var len = BitConverter.ToInt32(prefix, 6);
        if (len < 2 || len > 1 << 20) throw Corrupt();
        var all = new byte[PrefixLen + len];
        prefix.CopyTo(all, 0);
        if (f.Read(all, PrefixLen, len) < len) throw Corrupt();
        return ParseHeader(all, out _);
    }

    private static CheckpointHeader ParseHeader(byte[] b, out int headerEnd)
    {
        if (!IsCheckpoint(b)) throw Corrupt();
        if (b[4] > CurrentVersion || b[4] == 0)
            throw new CheckpointException(CheckpointError.UnsupportedVersion, "Este archivo .checkpoint es de una versión más nueva. Actualiza Checkpoint para abrirlo.");
        var len = BitConverter.ToInt32(b, 6);
        if (len < 2 || len > 1 << 20 || PrefixLen + len > b.Length) throw Corrupt();
        headerEnd = PrefixLen + len;
        try { return JsonSerializer.Deserialize<CheckpointHeader>(b.AsSpan(PrefixLen, len), Opt) ?? throw Corrupt(); }
        catch (JsonException) { throw Corrupt(); }
    }

    private static CheckpointException Corrupt() =>
        new(CheckpointError.Corrupt, "El archivo .checkpoint está dañado o no es un .checkpoint válido.");

    // ───────────────────────────── claves ─────────────────────────────

    private static byte[] KeyFor(string? password, byte[]? salt, int iterations)
    {
        if (string.IsNullOrEmpty(password))
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, "Checkpoint.v1/unprotected"u8.ToArray(), 32, "CKPT"u8.ToArray(), "list"u8.ToArray());
        return Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)), salt!, iterations, HashAlgorithmName.SHA256, 32);
    }

    // ───────────────────────────── escribir ─────────────────────────────

    /// <summary>Resumen de la lista para la cabecera y el menú «Abrir».</summary>
    public static CheckpointMeta BuildMeta(GameDocument doc, CheckpointMeta? previous, DateTime now)
    {
        var st = LibraryStats.Compute(doc);
        var title = TxtFormat.SplitHeader(doc.Header).title.Trim();
        return new CheckpointMeta
        {
            Name = title,
            Games = st.Total,
            Completed = st.Completed,
            Hours = Math.Round(st.Hours, 1),
            Rating = st.Rating is { } r ? Math.Round(r, 1) : null,
            TopPlatform = st.Platforms.FirstOrDefault()?.Name,
            Created = previous?.Created is { Year: > 1 } c ? c : now,
            Updated = now
        };
    }

    /// <summary>Serializa, comprime y cifra. <paramref name="password"/> null o vacío = sin contraseña.</summary>
    public static byte[] Write(CheckpointData data, string? password, string? appVersion = null)
    {
        var enc = !string.IsNullOrEmpty(password);
        var salt = enc ? RandomNumberGenerator.GetBytes(SaltLen) : null;
        var header = new CheckpointHeader
        {
            AppVersion = appVersion,
            Encrypted = enc,
            Kdf = enc ? "pbkdf2-sha256" : null,
            Iterations = enc ? Iterations : 0,
            Salt = salt != null ? Convert.ToBase64String(salt) : null,
            Meta = enc ? null : data.Meta
        };
        var hj = JsonSerializer.SerializeToUtf8Bytes(header, Opt);

        var prefix = new byte[PrefixLen + hj.Length];
        Magic.CopyTo(prefix, 0);
        prefix[4] = CurrentVersion;
        prefix[5] = (byte)(enc ? 1 : 0);
        BitConverter.GetBytes(hj.Length).CopyTo(prefix, 6);
        hj.CopyTo(prefix, PrefixLen);

        var plain = Compress(JsonSerializer.SerializeToUtf8Bytes(data, Opt));
        var key = KeyFor(password, salt, Iterations);
        var nonce = RandomNumberGenerator.GetBytes(NonceLen);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagLen];
        using (var gcm = new AesGcm(key, TagLen)) gcm.Encrypt(nonce, plain, cipher, tag, prefix);
        CryptographicOperations.ZeroMemory(key);

        var all = new byte[prefix.Length + NonceLen + TagLen + cipher.Length];
        prefix.CopyTo(all, 0);
        nonce.CopyTo(all, prefix.Length);
        tag.CopyTo(all, prefix.Length + NonceLen);
        cipher.CopyTo(all, prefix.Length + NonceLen + TagLen);
        return all;
    }

    // ───────────────────────────── leer ─────────────────────────────

    /// <exception cref="CheckpointException">Falta la contraseña, es incorrecta o el archivo está dañado.</exception>
    public static CheckpointData Read(byte[] bytes, string? password)
    {
        var header = ParseHeader(bytes, out var end);
        if (header.Encrypted && string.IsNullOrEmpty(password))
            throw new CheckpointException(CheckpointError.NeedPassword, "Este archivo está protegido con contraseña.");
        if (end + NonceLen + TagLen > bytes.Length) throw Corrupt();

        byte[]? salt = null;
        if (header.Encrypted)
        {
            try { salt = Convert.FromBase64String(header.Salt ?? ""); } catch (FormatException) { throw Corrupt(); }
            if (salt.Length < 8 || header.Iterations is < 1000 or > 10_000_000) throw Corrupt();
        }
        var key = KeyFor(header.Encrypted ? password : null, salt, header.Iterations);
        var nonce = bytes.AsSpan(end, NonceLen);
        var tag = bytes.AsSpan(end + NonceLen, TagLen);
        var cipher = bytes.AsSpan(end + NonceLen + TagLen);
        var plain = new byte[cipher.Length];
        try
        {
            using var gcm = new AesGcm(key, TagLen);
            gcm.Decrypt(nonce, cipher, tag, plain, bytes.AsSpan(0, end));
        }
        catch (CryptographicException)
        {
            throw header.Encrypted
                ? new CheckpointException(CheckpointError.WrongPassword, "Contraseña incorrecta (o el archivo está dañado).")
                : Corrupt();
        }
        finally { CryptographicOperations.ZeroMemory(key); }

        try
        {
            var data = JsonSerializer.Deserialize<CheckpointData>(Decompress(plain), Opt) ?? throw Corrupt();
            return data;
        }
        catch (JsonException) { throw Corrupt(); }
        catch (InvalidDataException) { throw Corrupt(); }
    }

    // ───────────────────────────── compresión ─────────────────────────────

    private static byte[] Compress(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var br = new BrotliStream(ms, CompressionLevel.Optimal, leaveOpen: true)) br.Write(raw);
        return ms.ToArray();
    }

    private static byte[] Decompress(byte[] packed)
    {
        using var br = new BrotliStream(new MemoryStream(packed), CompressionMode.Decompress);
        using var o = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = br.Read(buf, 0, buf.Length)) > 0)
        {
            if (o.Length + n > MaxPlain) throw new InvalidDataException("Contenido demasiado grande.");
            o.Write(buf, 0, n);
        }
        return o.ToArray();
    }

    // ───────────────────────────── versiones ─────────────────────────────

    /// <summary>Contenido del documento sin lo que cambia en cada guardado, para saber si cambió algo.</summary>
    public static string Fingerprint(GameDocument doc) => JsonSerializer.Serialize(doc, Opt);

    /// <summary>Guarda <paramref name="previous"/> como versión anterior y recorta el historial a <paramref name="max"/> (5–50).</summary>
    public static void PushHistory(CheckpointData data, GameDocument previous, string? label, DateTime now, int max)
    {
        max = Math.Clamp(max, 5, 50);
        var meta = BuildMeta(previous, null, now);
        data.History.Add(new CheckpointHistoryEntry { Ts = now, Label = label, Games = meta.Games, Doc = previous });
        if (data.History.Count > max) data.History.RemoveRange(0, data.History.Count - max);
    }

    /// <summary>Copia profunda por JSON (el historial no debe compartir objetos con el documento en edición).</summary>
    public static GameDocument CloneDoc(GameDocument doc) =>
        JsonSerializer.Deserialize<GameDocument>(JsonSerializer.Serialize(doc, Opt), Opt)!;
}
