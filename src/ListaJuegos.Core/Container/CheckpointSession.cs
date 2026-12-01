using System.Text.Json;
using System.Text.Json.Nodes;

namespace ListaJuegos.Core.Container;

/// <summary>
/// Un .checkpoint abierto: contraseña, versiones anteriores y portadas incrustadas. Lo comparten la ventana (Bridge) y la
/// consola. El documento en edición sigue siendo un <see cref="GameDocument"/> normal; esto es lo que lo acompaña.
/// </summary>
public sealed class CheckpointSession
{
    public string? Password { get; set; }
    public CheckpointData Data { get; private set; } = new();
    private string? _lastFingerprint;
    private GameDocument? _lastDoc;

    public static CheckpointSession New(GameDocument doc) => new() { Data = new CheckpointData { Doc = doc } };

    public static CheckpointSession Open(byte[] bytes, string? password)
    {
        var s = new CheckpointSession { Password = string.IsNullOrEmpty(password) ? null : password, Data = CheckpointFile.Read(bytes, password) };
        s.Data.Doc.ListSettings ??= new ListSettings();
        s.Remember(s.Data.Doc);
        return s;
    }

    public bool HasPassword => !string.IsNullOrEmpty(Password);

    /// <summary>Último estado guardado: la próxima versión anterior si el contenido cambia.</summary>
    private void Remember(GameDocument doc)
    {
        _lastDoc = CheckpointFile.CloneDoc(doc);
        _lastFingerprint = Content(doc);
    }

    /// <summary>Contenido sin la cabecera (la fecha «Actualizado el» cambia en cada guardado aunque no se toque nada).</summary>
    private static string Content(GameDocument doc)
    {
        var node = JsonSerializer.SerializeToNode(doc, Json.Options)!.AsObject();
        node.Remove("header");
        return node.ToJsonString();
    }

    /// <summary>Prepara los bytes para guardar: resumen al día y, si la lista cambió, la versión anterior en el historial.
    /// Llamar a <see cref="Commit"/> cuando el archivo ya se haya escrito.</summary>
    public byte[] Build(GameDocument doc, DateTime now, string? appVersion)
    {
        doc.ListSettings ??= new ListSettings();
        doc.ListSettings.HistoryMax = Math.Clamp(doc.ListSettings.HistoryMax, 5, 50);
        if (_lastDoc != null && _lastFingerprint != Content(doc))
            CheckpointFile.PushHistory(Data, _lastDoc, null, now, doc.ListSettings.HistoryMax);
        else if (Data.History.Count > doc.ListSettings.HistoryMax)
            Data.History.RemoveRange(0, Data.History.Count - doc.ListSettings.HistoryMax);
        if (!doc.ListSettings.EmbedCovers) Data.Covers.Clear();
        doc.ListSettings.HasIcon = Data.Icon != null;
        Data.Meta = CheckpointFile.BuildMeta(doc, Data.Meta, now);
        Data.Doc = doc;
        return CheckpointFile.Write(Data, Password, appVersion);
    }

    public void Commit(GameDocument doc) => Remember(doc);

    /// <summary>Sustituye las portadas incrustadas, hasta <see cref="CheckpointFile.MaxCoversBytes"/> en total.</summary>
    public void SetCovers(IEnumerable<(string key, string ext, byte[] bytes)> covers)
    {
        var total = 0;
        var map = new Dictionary<string, CheckpointCover>();
        foreach (var (key, ext, bytes) in covers)
        {
            if (total + bytes.Length > CheckpointFile.MaxCoversBytes) break;
            total += bytes.Length;
            map[key] = new CheckpointCover { Ext = ext, Data = Convert.ToBase64String(bytes) };
        }
        Data.Covers = map;
    }

    /// <summary>El icono guardado en el archivo (.ico), o null.</summary>
    public byte[]? Icon => Data.Icon == null ? null : Convert.FromBase64String(Data.Icon);

    public void SetIcon(byte[]? ico) => Data.Icon = ico is { Length: > 0 } ? Convert.ToBase64String(ico) : null;

    public CheckpointHistoryEntry? FindVersion(string id) => Data.History.FirstOrDefault(h => h.Id == id);

    /// <summary>Lista de versiones, la más reciente primero.</summary>
    public IEnumerable<object> VersionList() =>
        Data.History.OrderByDescending(h => h.Ts).Select(h => new { h.Id, h.Ts, h.Label, h.Games });
}
