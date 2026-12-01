using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using ListaJuegos.Core;
using ListaJuegos.Core.Connectors;
using ListaJuegos.Core.Container;
using ListaJuegos.Core.Stats;
using ListaJuegos.Core.Suggest;
using ListaJuegos.Core.Sync;
using ListaJuegos.Core.Update;

namespace ListaJuegos.App;

/// <summary>Órdenes que llegan de la interfaz (app.js) y sus respuestas.</summary>
public sealed class Bridge
{
    private readonly IHostUi _win;
    private readonly AppSettings _s;
    private readonly HttpClient _http;
    private readonly CoverService _covers;
    private readonly HashSet<string> _backedUp = new(StringComparer.OrdinalIgnoreCase);
    private FileChangeWatcher? _watch;
    /// <summary>El .checkpoint abierto (contraseña, versiones, portadas); null si la lista viene de un .txt o .md.</summary>
    private CheckpointSession? _cp;
    private string? _cpPath;
    /// <summary>Icono elegido en esta sesión y aún sin guardar (.ico; vacío = quitado). _iconTouched = hay cambio pendiente.</summary>
    private byte[]? _iconOverride;
    private bool _iconTouched;
    private UpdateInfo? _update;
    private bool _updating;
    private static readonly HttpClient UpdateHttp = UpdateService.CreateClient();
    public string? StartupFile { get; set; }

    public Bridge(IHostUi win, AppSettings settings, HttpClient http)
    {
        _win = win;
        _s = settings;
        _http = http;
        _covers = new CoverService(http, CoversFolder) { SgdbKey = settings.SgdbKey };
    }

    public static string CoversFolder => Path.Combine(AppSettings.DataFolder, "covers");

    public async Task<object?> HandleAsync(string cmd, JsonElement a)
    {
        switch (cmd)
        {
            case "init":
                object? file = null, resume = null;
                if (StartupFile != null && File.Exists(StartupFile)) file = OpenPath(StartupFile);
                else if (_s.Onboarded && _s.Recent.FirstOrDefault(File.Exists) is { } last)
                {
                    // Última lista abierta: se abre directamente, se pregunta (lo hace la interfaz) o nada, según Ajustes
                    if (_s.Resume == "always")
                    {
                        try { file = OpenPath(last); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { resume = new { path = last }; }
                    }
                    else if (_s.Resume != "never") resume = new { path = last };
                }
                return new { settings = _s.Public(), recent = _s.RecentList(), sagas = Sagas.All, file, resume, version = typeof(Bridge).Assembly.GetName().Version?.ToString(3) };

            case "file.new":
                Watch(null);
                _cp = null; _cpPath = null; _iconOverride = null; _iconTouched = false;
                return new { doc = DocumentService.NewTemplate(DateTime.Now) };

            case "file.open":
            {
                var path = Str(a, "path");
                if (path == null)
                {
                    path = _win.PickOpen(Lang.T("Abrir lista de juegos", "Open game list", "Abrir lista de jogos"), new[]
                    {
                        new FileFilter(Lang.T("Listas de juegos", "Game lists", "Listas de jogos"), "txt", "md", "markdown", "checkpoint"),
                        new FileFilter(Lang.T("Texto", "Text", "Texto"), "txt"),
                        new FileFilter("Markdown", "md", "markdown"),
                        new FileFilter("Checkpoint", "checkpoint"),
                        new FileFilter(Lang.T("Todos los archivos", "All files", "Todos os arquivos"), "*")
                    }, InitialDir());
                    if (path == null) return null;
                }
                if (!File.Exists(path)) throw new UserError("Ese archivo ya no existe.");
                return OpenPath(path, Str(a, "password"));
            }

            case "file.save":
            {
                var doc = Doc(a);
                var current = Str(a, "path");
                var asKind = Str(a, "as");
                var path = current;
                if (path == null || asKind != null)
                {
                    var kind = asKind ?? (current != null ? DocumentService.KindName(DocumentService.KindFromPath(current)) : "txt");
                    var baseName = current != null ? Path.GetFileNameWithoutExtension(current) : "Juegos que me he pasado";
                    var (idx, ext) = kind switch { "md" => (2, ".md"), "checkpoint" => (3, CheckpointFile.Extension), _ => (1, ".txt") };
                    path = _win.PickSave(Lang.T("Guardar lista de juegos", "Save game list", "Salvar lista de jogos"),
                        new[] { new FileFilter(Lang.T("Texto", "Text", "Texto"), "txt"), new FileFilter("Markdown", "md"), new FileFilter("Checkpoint", "checkpoint") },
                        idx, ext, baseName + ext,
                        (current != null ? Path.GetDirectoryName(current) : null) ?? InitialDir());
                    if (path == null) return null;
                }
                if (_s.UpdateDate) DocumentService.TouchHeaderDate(doc, DateTime.Now);
                ApplyMarkdownDefaults(doc);
                bool backup;
                lock (_backedUp) backup = _s.Backup && _backedUp.Add(Path.GetFullPath(path));
                SaveResult res;
                var target = DocumentService.KindFromPath(path);
                // Escritura propia: el vigilante no la confunde con un cambio externo.
                using (_watch != null && string.Equals(_watch.FilePath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ? _watch.OwnWrite() : null)
                {
                    if (target == FileKind.Checkpoint)
                    {
                        // Versiones y portadas viajan con la lista aunque se guarde en otro .checkpoint
                        var session = _cp ?? CheckpointSession.New(doc);
                        if (Bool(a, "removePassword")) session.Password = null;
                        else if (Str(a, "password") is { Length: > 0 } pw) session.Password = pw;
                        doc.ListSettings ??= new ListSettings();
                        if (_iconTouched) session.SetIcon(_iconOverride);
                        if (doc.ListSettings.EmbedCovers && _s.Covers && a.TryGetProperty("coverFiles", out var cf) && cf.ValueKind == JsonValueKind.Object)
                            session.SetCovers(EmbeddedCovers(cf));
                        res = DocumentService.SaveCheckpoint(session, doc, path, backup, AppVersion);
                        _cp = session; _cpPath = Path.GetFullPath(path);
                        _iconOverride = null; _iconTouched = false;
                    }
                    else
                    {
                        res = DocumentService.Save(doc, path, backup);
                        _cp = null; _cpPath = null; _iconOverride = null; _iconTouched = false;
                    }
                }
                Watch(path);
                _s.AddRecent(path); _s.Save(); _win.RecentChanged(_s.Recent);
                return new
                {
                    doc, path, kind = DocumentService.KindName(target),
                    encoding = doc.Layout.EncodingName, newLine = NewLineName(doc), upgraded = res.EncodingUpgraded, recent = _s.RecentList(),
                    checkpoint = CheckpointInfo()
                };
            }

            case "file.serialize":
            {
                var doc = Doc(a);
                ApplyMarkdownDefaults(doc);
                return new { text = DocumentService.Serialize(doc, DocumentService.KindFromName(Str(a, "kind"))) };
            }

            case "file.parse":
                return new { doc = DocumentService.Parse(Str(a, "text") ?? "", DocumentService.KindFromName(Str(a, "kind"))) };

            // ───── .checkpoint: resumen de la cabecera, versiones y exportación ─────
            case "checkpoint.peek":
            {
                var path = Str(a, "path");
                if (path == null || !File.Exists(path) || !CheckpointFile.IsCheckpointPath(path)) return null;
                try
                {
                    var h = CheckpointFile.PeekFile(path);
                    return new { encrypted = h.Encrypted, meta = h.Meta, version = h.AppVersion };
                }
                catch (Exception e) when (e is CheckpointException or IOException or UnauthorizedAccessException) { return null; }
            }

            case "checkpoint.icon.set":
            {
                // La interfaz entrega la imagen ya recortada a un cuadrado: un PNG por tamaño (data URL). Aquí se valida y se empaqueta.
                if (Bool(a, "clear")) { _iconOverride = null; _iconTouched = true; return new { icon = (string?)null }; }
                if (!a.TryGetProperty("pngs", out var list) || list.ValueKind != JsonValueKind.Array) throw new UserError("Falta la imagen del icono.");
                var pngs = new List<byte[]>();
                foreach (var it in list.EnumerateArray())
                {
                    var d = it.GetString() ?? "";
                    var comma = d.IndexOf(',');
                    if (!d.StartsWith("data:image/png;base64,", StringComparison.Ordinal) || comma < 0) throw new UserError("La imagen del icono no es válida.");
                    try { pngs.Add(Convert.FromBase64String(d[(comma + 1)..])); } catch (FormatException) { throw new UserError("La imagen del icono no es válida."); }
                }
                try { _iconOverride = IconBuilder.BuildIco(pngs); }
                catch (ArgumentException e) { throw new UserError(e.Message); }
                _iconTouched = true;
                return new { icon = IconDataUrl(_iconOverride) };
            }

            case "checkpoint.icon.export":
            {
                var ico = EffectiveIcon() ?? throw new UserError("Esta lista no tiene icono propio.");
                var path = _win.PickSave(Lang.T("Exportar icono", "Export icon", "Exportar ícone"),
                    new[] { new FileFilter(Lang.T("Icono", "Icon", "Ícone"), "ico") }, 1, ".ico", "Icono.ico", InitialDir());
                if (path == null) return null;
                File.WriteAllBytes(path, ico);
                return new { path };
            }

            case "checkpoint.history":
                return new { versions = _cp?.VersionList() ?? Enumerable.Empty<object>() };

            case "checkpoint.restore":
            {
                var v = _cp?.FindVersion(Str(a, "id") ?? "") ?? throw new UserError("Esa versión ya no está en el archivo.");
                var restored = CheckpointFile.CloneDoc(v.Doc);
                // Los ajustes y las notas de la lista son de ahora, no de la versión: solo vuelve el contenido
                restored.ListSettings = Doc(a).ListSettings ?? restored.ListSettings;
                return new { doc = restored, ts = v.Ts };
            }

            case "checkpoint.exportVersion":
            {
                var v = _cp?.FindVersion(Str(a, "id") ?? "") ?? throw new UserError("Esa versión ya no está en el archivo.");
                var kind = Str(a, "as") == "md" ? "md" : "txt";
                var ext = "." + kind;
                var path = _win.PickSave(Lang.T("Exportar versión", "Export version", "Exportar versão"),
                    new[] { new FileFilter(Lang.T("Texto", "Text", "Texto"), "txt"), new FileFilter("Markdown", "md") },
                    kind == "md" ? 2 : 1, ext, "Versión " + v.Ts.ToString("yyyy-MM-dd HH.mm") + ext, InitialDir());
                if (path == null) return null;
                var snap = CheckpointFile.CloneDoc(v.Doc);
                ApplyMarkdownDefaults(snap);
                DocumentService.Save(snap, path, false);
                return new { path };
            }

            case "state.dirty":
                _win.SetDirty(Bool(a, "dirty"), Str(a, "title") ?? "Checkpoint");
                return null;

            case "settings.set":
                ApplySettings(a);
                _s.Save();
                if (a.TryGetProperty("theme", out _)) _win.ApplyTitleBarTheme();
                return _s.Public();

            case "secrets.set":
                if (Bool(a, "clear")) { _s.SteamKeyProtected = null; _s.XblKeyProtected = null; _s.SgdbKeyProtected = null; _s.RaKeyProtected = null; _s.IgdbSecretProtected = null; }
                else
                {
                    if (Str(a, "steamKey") is { Length: > 0 } sk) _s.SteamKey = sk;
                    if (a.TryGetProperty("steamId", out var sid) && sid.ValueKind == JsonValueKind.String) _s.SteamId = sid.GetString()!.Trim();
                    if (Str(a, "xblKey") is { Length: > 0 } xk) _s.XblKey = xk;
                    if (Str(a, "sgdbKey") is { Length: > 0 } gk) _s.SgdbKey = gk;
                    if (a.TryGetProperty("raUser", out var ru) && ru.ValueKind == JsonValueKind.String) _s.RaUser = ru.GetString()!.Trim();
                    if (Str(a, "raKey") is { Length: > 0 } rk) _s.RaKey = rk;
                    if (a.TryGetProperty("igdbClientId", out var ic) && ic.ValueKind == JsonValueKind.String) _s.IgdbClientId = ic.GetString()!.Trim();
                    if (Str(a, "igdbSecret") is { Length: > 0 } isec) _s.IgdbSecret = isec;
                }
                _s.Save();
                _covers.SgdbKey = _s.SgdbKey;
                return _s.Public();

            case "sgdb.check":
            {
                // Comprueba la clave guardada con una búsqueda; devuelve el error en español si la rechaza.
                var key = _s.SgdbKey;
                if (key == null) return new { ok = false, error = "No hay clave de SteamGridDB." };
                try { await new SteamGridDbClient(_http, key).CheckKeyAsync(); return new { ok = true, error = (string?)null }; }
                catch (ConnectorException e) { return new { ok = false, error = (string?)e.Message }; }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return new { ok = false, error = (string?)"No se pudo conectar con SteamGridDB." }; }
            }

            case "sgdb.search":
            {
                // Buscador de la ficha: juegos de SteamGridDB con su mejor carátula, para elegir el {sgdb:id} sin copiar enlaces.
                var key = _s.SgdbKey ?? throw new UserError("Añade la clave de SteamGridDB en Ajustes › Cuentas.");
                var client = new SteamGridDbClient(_http, key);
                var hits = (await client.SearchAsync(Str(a, "query") ?? "")).Take(8).ToList();
                using var gate = new SemaphoreSlim(3);
                var games = await Task.WhenAll(hits.Select(async g =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        SteamGridDbClient.Grid? grid = null;
                        try { grid = await client.GridForGameAsync(g.Id); }
                        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { /* sin miniatura */ }
                        return new { id = g.Id.ToString(), name = g.Name, year = g.Year, verified = g.Verified, thumb = grid?.Thumb ?? grid?.Url };
                    }
                    finally { gate.Release(); }
                }));
                return new { games };
            }

            case "covers.reset":
                await _covers.ResetAsync();
                return null;

            case "open.url":
            {
                var url = Str(a, "url");
                if (url != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http"))
                    _win.OpenUrl(u.AbsoluteUri);
                return null;
            }

            case "covers.resolve":
                if (!_s.Covers) return null;
                foreach (var it in a.GetProperty("items").EnumerateArray())
                {
                    var key = Str(it, "key")!; var title = Str(it, "title") ?? ""; var steam = Str(it, "steam"); var xbox = Str(it, "xbox"); var sgdb = Str(it, "sgdb");
                    _ = Task.Run(async () =>
                    {
                        string? f = null;
                        try { f = await _covers.ResolveAsync(title, steam, xbox, null, sgdb); } catch { /* sin portada */ }
                        _win.PostEvent("cover", new { key, url = f != null ? _win.CoverUrl(f) : null });
                    });
                }
                return null;

            case "steam.find":
            {
                var r = await new SteamClient(_http).FindAppAsync(Str(a, "title") ?? "");
                return r == null ? null : new { appId = r.Value.appId, name = r.Value.name };
            }

            case "suggest.category":
            {
                var (name, paren) = ImportPlanner.SuggestCategory(Doc(a), Str(a, "title") ?? "");
                return new { name, paren };
            }

            case "next.suggest":
            {
                var length = Str(a, "length") switch { "short" => GameLength.Short, "medium" => GameLength.Medium, "long" => GameLength.Long, _ => GameLength.Any };
                var picks = NextGame.Suggest(Doc(a), new NextFilter(length, Bool(a, "sagaOnly"), Str(a, "platform")));
                return new { picks };
            }

            case "stats.compute":
                return LibraryStats.Compute(Doc(a));

            case "stats.year":
            {
                var year = a.TryGetProperty("year", out var y) && y.ValueKind == JsonValueKind.Number ? y.GetInt32() : DateTime.Now.Year;
                return LibraryStats.Year(Doc(a), year);
            }

            case "export.png":
                return ExportPng(Str(a, "data") ?? "", Str(a, "name") ?? "Resumen.png");

            case "ttb.lookup":
            {
                // Duración de un juego en IGDB (solo al pulsar «Buscar duración»: se envía el título)
                var found = await Igdb().FindAsync(Str(a, "title") ?? "", Str(a, "platforms"));
                return new { results = found.Select(Ttb).ToList() };
            }

            case "ttb.fill":
            {
                // Rellena {ttb: …} en los juegos de la sección que no lo tienen; la interfaz aplica los cambios (un solo «Deshacer»)
                var doc = Doc(a);
                var sec = doc.Sections.ElementAtOrDefault(a.TryGetProperty("section", out var si) && si.TryGetInt32(out var n) ? n : -1)
                          ?? throw new UserError("No se encuentra la sección.");
                var client = Igdb();
                return await DurationFiller.FillAsync(sec, (t, p, ct) => client.FindAsync(t, p, ct),
                    new Progress<string>(t => _win.PostEvent("progress", new { text = t })));
            }

            case "igdb.check":
            {
                // Comprueba el Client ID y el secreto con una búsqueda de prueba
                try { await Igdb().FindAsync("Celeste"); return new { ok = true, error = (string?)null }; }
                catch (ConnectorException e) { return new { ok = false, error = (string?)e.Message }; }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return new { ok = false, error = (string?)"No se pudo conectar con IGDB." }; }
            }

            case "import.scan":
                return await ScanAsync(Doc(a), a.GetProperty("sources").EnumerateArray().Select(x => x.GetString()!).ToHashSet(), Bool(a, "achievements"));

            case "import.apply":
            {
                var doc = Doc(a);
                var items = a.GetProperty("items").Deserialize<List<ImportCandidate>>(Json.Options) ?? new();
                ApplyImport(doc, items);
                return new { doc };
            }

            case "import.refresh":
            {
                var doc = Doc(a);
                var sources = a.GetProperty("sources").EnumerateArray().Select(x => x.GetString()!).ToHashSet();
                sources.UnionWith(new[] { "steamOnline", "xboxOnline", "steamLocal" });
                if (_s.RaKeyProtected != null && _s.RaUser.Length > 0) sources.Add("raOnline");
                var scan = await GatherAsync(sources, achievements: true);
                var changed = ImportPlanner.RefreshLinked(doc, scan.games);
                return new { doc, changed };
            }

            case "zoom":
            {
                var dir = a.TryGetProperty("dir", out var d) ? d.GetInt32() : 0;
                var z = dir == 0 ? 1.0 : Math.Clamp(Math.Round((_win.Zoom + dir * 0.1) * 10) / 10, 0.6, 2.0);
                _win.Zoom = z; _s.Zoom = z; _s.Save();
                _win.PostEvent("zoomChanged", new { factor = z });
                return null;
            }

            case "window.fullscreen":
                return new { on = _win.SetFullScreen(a.TryGetProperty("on", out var fs) && fs.ValueKind is JsonValueKind.True or JsonValueKind.False ? fs.GetBoolean() : !_win.FullScreen) };

            // ───── actualizador: consulta GitHub, descarga, comprueba el SHA-256 y sustituye la app ─────
            case "update.check":
            {
                var manual = Bool(a, "manual");
                if (!manual && (!_s.UpdateCheck || (_s.LastUpdateCheck is { } last && DateTime.Now - last < TimeSpan.FromHours(6)))) return new { available = false, skipped = true };
                var current = typeof(Bridge).Assembly.GetName().Version ?? new Version(0, 0);
                UpdateInfo? info;
                try { info = await UpdateService.CheckAsync(UpdateHttp, current); }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or UpdateException)
                {
                    if (!manual) return new { available = false, skipped = true };
                    throw new UserError(e is UpdateException ? e.Message : "No se pudo consultar GitHub. Comprueba la conexión a Internet.");
                }
                _s.LastUpdateCheck = DateTime.Now; _s.Save();
                if (info == null || (!manual && info.Version == _s.SkipVersion)) { _update = null; return new { available = false, current = current.ToString(3) }; }
                _update = info;
                var mode = UpdateService.ModeFor(info);
                return new { available = true, version = info.Version, notes = info.Notes, page = info.PageUrl, mode = mode.ToString().ToLowerInvariant(), size = info.Asset?.Size ?? 0L, current = current.ToString(3) };
            }

            case "update.skip":
                _s.SkipVersion = Str(a, "version"); _s.Save();
                return null;

            case "update.apply":
            {
                var info = _update ?? throw new UserError("Busca actualizaciones primero.");
                var mode = UpdateService.ModeFor(info);
                if (mode == UpdateMode.Manual) { _win.OpenUrl(info.PageUrl); return new { opened = true }; }
                if (_updating) throw new UserError("Ya se está descargando la actualización.");
                _updating = true;
                try
                {
                    var asset = mode == UpdateMode.Installer ? info.Installer! : info.Asset!;
                    var dir = Path.Combine(AppSettings.DataFolder, "updates");
                    var pkg = await UpdateService.DownloadVerifiedAsync(UpdateHttp, info, asset, dir, (done, total) => _win.PostEvent("updateProgress", new { done, total }));
                    if (mode == UpdateMode.Installer) UpdateService.RunInstaller(pkg);
                    else UpdateService.ReplaceAndRestart(pkg, Str(a, "path"));
                }
                catch (UpdateException e) { throw new UserError(e.Message); }
                finally { _updating = false; }
                _s.Save();
                _win.ForceClose();
                return new { restarting = true };
            }

            case "app.quit":
                _win.ForceClose();
                return null;
        }
        throw new UserError($"Orden desconocida: {cmd}");
    }

    // ───────────────────────────── archivos ─────────────────────────────

    private static string? AppVersion => typeof(Bridge).Assembly.GetName().Version?.ToString(3);

    private object OpenPath(string path, string? password = null)
    {
        path = Path.GetFullPath(path);
        // Recargar el mismo .checkpoint (vigilante, «Volver a abrir») no vuelve a pedir la contraseña
        if (password == null && _cp != null && string.Equals(_cpPath, path, StringComparison.OrdinalIgnoreCase)) password = _cp.Password;
        GameDocument doc;
        CheckpointSession? session;
        try { doc = DocumentService.LoadAny(path, password, out session); }
        catch (CheckpointException e) when (e.Code == CheckpointError.NeedPassword)
        {
            return new { needPassword = true, path };
        }
        catch (CheckpointException e) { throw new UserError(e.Message); }
        _cp = session; _cpPath = session != null ? path : null;
        _iconOverride = null; _iconTouched = false;
        if (session is { Data.Covers.Count: > 0 })
        {
            var covers = session.Data.Covers.Select(c => SafeCover(c.Key, c.Value)).Where(c => c.bytes != null).Select(c => (c.key, c.ext, c.bytes!)).ToList();
            _ = ImportCoversAsync(covers);
        }
        Watch(path);
        _s.AddRecent(path); _s.Save(); _win.RecentChanged(_s.Recent);
        return new
        {
            doc, path, kind = DocumentService.KindName(DocumentService.KindFromPath(path)),
            encoding = doc.Layout.EncodingName, newLine = NewLineName(doc), recent = _s.RecentList(),
            checkpoint = CheckpointInfo()
        };
    }

    /// <summary>Portadas incrustadas → caché de portadas (sin pisar las que ya hay); avisa a la interfaz si se añadió alguna.</summary>
    private async Task ImportCoversAsync(List<(string key, string ext, byte[] bytes)> covers)
    {
        try
        {
            if (await _covers.ImportEmbeddedAsync(covers) > 0) _win.PostEvent("coversImported", new { });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* sin portadas incrustadas */ }
    }

    private IEnumerable<(string key, string ext, byte[] bytes)> EmbeddedCovers(JsonElement files)
    {
        foreach (var p in files.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.String) continue;
            if (_covers.ReadForEmbedding(p.Value.GetString()!) is { } c) yield return (p.Name, c.ext, c.bytes);
        }
    }

    private static (string key, string ext, byte[]? bytes) SafeCover(string key, CheckpointCover c)
    {
        try { return (key, c.Ext.ToLowerInvariant(), Convert.FromBase64String(c.Data)); }
        catch (FormatException) { return (key, c.Ext, null); }
    }

    /// <summary>El icono vigente: el elegido y aún sin guardar o, si no, el del archivo. Null si no hay.</summary>
    private byte[]? EffectiveIcon() => _iconTouched ? (_iconOverride is { Length: > 0 } ? _iconOverride : null) : _cp?.Icon;

    private static string? IconDataUrl(byte[]? ico) =>
        ico != null && IconBuilder.LargestPng(ico) is { } png ? "data:image/png;base64," + Convert.ToBase64String(png) : null;

    /// <summary>Lo que la interfaz muestra del .checkpoint abierto (null si no hay).</summary>
    private object? CheckpointInfo() => _cp == null ? null : new
    {
        hasPassword = _cp.HasPassword, versions = _cp.Data.History.Count, covers = _cp.Data.Covers.Count, meta = _cp.Data.Meta,
        icon = IconDataUrl(EffectiveIcon())
    };

    private static string NewLineName(GameDocument d) => d.Layout.NewLine == "\n" ? "LF" : "CRLF";

    /// <summary>Vigila el archivo abierto para avisar de cambios hechos fuera (OneDrive, Syncthing, otro editor).</summary>
    private void Watch(string? path)
    {
        if (path != null && _watch != null && string.Equals(_watch.FilePath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
        {
            _watch.Acknowledge();
            return;
        }
        _watch?.Dispose();
        _watch = null;
        if (path == null || !File.Exists(path)) return;
        try
        {
            var w = new FileChangeWatcher(path);
            w.Changed += x =>
            {
                // El próximo guardado vuelve a dejar un .bak: si se mantienen los cambios propios, la versión que llegó de fuera no se pierde.
                lock (_backedUp) _backedUp.Remove(x.FilePath);
                _win.PostEvent("fileChanged", new { path = x.FilePath });
            };
            _watch = w;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Carpetas que no admiten avisos (algunas unidades de red): la app funciona igual, sin recarga automática.
        }
    }

    /// <summary>Guarda el PNG del «Resumen del año» con el diálogo de Windows. Solo acepta un PNG de verdad.</summary>
    private object? ExportPng(string data, string name)
    {
        var comma = data.IndexOf(',');
        if (data.StartsWith("data:", StringComparison.Ordinal) && comma > 0) data = data[(comma + 1)..];
        byte[] bytes;
        try { bytes = Convert.FromBase64String(data); } catch (FormatException) { throw new UserError("La imagen no es válida."); }
        byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        if (bytes.Length < sig.Length || !bytes.AsSpan(0, sig.Length).SequenceEqual(sig)) throw new UserError("La imagen no es válida.");

        var invalid = Path.GetInvalidFileNameChars();
        var safe = string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c)).Trim();
        if (!safe.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) safe += ".png";
        var pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        var path = _win.PickSave(Lang.T("Guardar imagen del resumen", "Save summary image", "Salvar imagem do resumo"),
            new[] { new FileFilter(Lang.T("Imagen PNG", "PNG image", "Imagem PNG"), "png") }, 1, ".png", safe,
            Directory.Exists(pics) ? pics : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (path == null) return null;
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
        return new { path };
    }

    private string InitialDir()
    {
        var last = _s.Recent.FirstOrDefault(File.Exists);
        return last != null ? Path.GetDirectoryName(last)! : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    private void ApplyMarkdownDefaults(GameDocument doc)
    {
        // Una lista de .checkpoint lleva sus propias opciones de .md; las de Ajustes valen para las que vienen de .txt
        if (doc.ListSettings == null && doc.Layout.SourceKind != FileKind.Md) doc.Markdown = _s.Markdown;
    }

    private void ApplySettings(JsonElement a)
    {
        foreach (var p in a.EnumerateObject())
        {
            switch (p.Name)
            {
                case "theme": _s.Theme = p.Value.GetString() ?? "system"; break;
                case "language": _s.Language = p.Value.GetString() ?? "system"; Lang.Set(_s.Language); break;
                case "view": _s.View = p.Value.GetString() ?? "grid"; break;
                case "effects": _s.Effects = p.Value.GetString() is "full" or "lite" ? p.Value.GetString()! : "auto"; break;
                case "covers": _s.Covers = p.Value.GetBoolean(); break;
                case "coversAsked": _s.CoversAsked = p.Value.GetBoolean(); break;
                case "updateDate": _s.UpdateDate = p.Value.GetBoolean(); break;
                case "writeStoreIds": _s.WriteStoreIds = p.Value.GetBoolean(); break;
                case "backup": _s.Backup = p.Value.GetBoolean(); break;
                case "onboarded": _s.Onboarded = p.Value.GetBoolean(); break;
                case "updateCheck": _s.UpdateCheck = p.Value.GetBoolean(); break;
                case "resume": _s.Resume = p.Value.GetString() is "always" or "never" ? p.Value.GetString()! : "ask"; break;
                case "markdown": _s.Markdown = p.Value.Deserialize<MarkdownOptions>(Json.Options) ?? _s.Markdown; break;
            }
        }
    }

    // ───────────────────────────── importación ─────────────────────────────

    private async Task<(List<ImportCandidate> games, List<object> messages)> GatherAsync(HashSet<string> sources, bool achievements)
    {
        var results = new List<ConnectorResult>();
        var messages = new List<object>();
        void Progress(string t) => _win.PostEvent("progress", new { text = t });

        async Task Run(string name, Func<Task<ConnectorResult>> f)
        {
            try { results.Add(await f()); }
            catch (ConnectorException e) { messages.Add(new { source = name, ok = false, message = e.Message }); }
            catch (HttpRequestException) { messages.Add(new { source = name, ok = false, message = $"No se pudo conectar con {name}. Comprueba la conexión a Internet." }); }
            catch (TaskCanceledException) { messages.Add(new { source = name, ok = false, message = $"{name} ha tardado demasiado en responder." }); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { messages.Add(new { source = name, ok = false, message = $"{name}: {e.Message}" }); }
        }

        if (sources.Contains("steamLocal")) { Progress("Buscando juegos de Steam en este PC…"); await Run("Steam", () => Task.Run(() => SteamLocal.Scan())); }
        if (sources.Contains("xboxLocal")) { Progress("Buscando juegos de Xbox en este PC…"); await Run("Xbox", () => Task.Run(() => XboxLocal.Scan())); }
        if (sources.Contains("epicLocal")) { Progress("Buscando juegos de Epic Games…"); await Run("Epic Games", () => Task.Run(() => EpicLocal.Scan())); }
        if (sources.Contains("gogLocal")) await Run("GOG", () => Task.Run(RegistryLaunchers.ScanGog));
        if (sources.Contains("eaLocal")) await Run("EA app", () => Task.Run(RegistryLaunchers.ScanEa));
        if (sources.Contains("ubisoftLocal")) await Run("Ubisoft Connect", () => Task.Run(RegistryLaunchers.ScanUbisoft));
        if (sources.Contains("steamOnline") && _s.SteamKey is { } key && _s.SteamId.Length > 0)
        {
            Progress("Leyendo tu biblioteca de Steam…");
            var prog = new Progress<string>(Progress);
            await Run("Steam", () => new SteamClient(_http).GetLibraryAsync(key, _s.SteamId, achievements, prog));
        }
        else if (sources.Contains("steamOnline"))
            messages.Add(new { source = "Steam", ok = false, message = "Para leer tu biblioteca de Steam falta la clave o el SteamID (Ajustes › Cuentas)." });
        if (sources.Contains("xboxOnline") && _s.XblKey is { } xk)
        {
            Progress("Leyendo tu historial de Xbox…");
            await Run("Xbox", () => new OpenXblClient(_http).GetTitleHistoryAsync(xk));
        }
        if (sources.Contains("raOnline") && _s.RaKey is { } rk && _s.RaUser.Length > 0)
        {
            Progress("Leyendo tu perfil de RetroAchievements…");
            await Run("RetroAchievements", () => new RetroAchievementsClient(_http).GetLibraryAsync(_s.RaUser, rk, new Progress<string>(Progress)));
        }
        else if (sources.Contains("raOnline"))
            messages.Add(new { source = "RetroAchievements", ok = false, message = "Para leer RetroAchievements falta tu usuario o la Web API Key (Ajustes › Cuentas)." });
        if (sources.Contains("emuLocal")) { Progress("Buscando juegos de emuladores en este PC…"); await Run("Emuladores", () => Task.Run(() => EmulatorScanner.Scan())); }

        foreach (var r in results.Where(r => !r.Ok || r.Message != null))
            messages.Add(new { source = r.Source, ok = r.Ok, message = r.Message });
        return (ImportPlanner.Merge(results.SelectMany(r => r.Games)), messages);
    }

    private async Task<object> ScanAsync(GameDocument doc, HashSet<string> sources, bool achievements)
    {
        var (games, messages) = await GatherAsync(sources, achievements);
        ImportPlanner.Plan(doc, games, DateTime.Now);
        Directory.CreateDirectory(CoversFolder);
        var list = games.OrderBy(g => g.DuplicateOf != null).ThenByDescending(g => g.LastPlayed ?? DateTime.MinValue).ThenBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(g =>
            {
                string? thumb = null;
                if (g.LocalImage != null && File.Exists(g.LocalImage))
                {
                    var name = "local_" + string.Concat((g.StoreId ?? g.Title).Select(c => char.IsLetterOrDigit(c) ? c : '_')) + Path.GetExtension(g.LocalImage);
                    try { File.Copy(g.LocalImage, Path.Combine(CoversFolder, name), true); thumb = _win.CoverUrl(name); } catch (IOException) { }
                }
                thumb ??= g.CoverUrl;
                return new
                {
                    g.Source, g.Title, g.StoreKey, g.StoreId, g.Hours, g.Achievements, g.LastPlayed, g.Installed, g.Platform, g.CoverUrl,
                    g.Note, g.Hardcore, g.Beaten,
                    g.SuggestedSection, g.SuggestedCategory, g.SuggestedParen, g.DuplicateOf, g.DuplicateEntryId, g.Selected, thumb
                };
            }).ToList();
        if (list.Count == 0 && messages.Count == 0) messages.Add(new { source = "", ok = true, message = "No se ha encontrado ningún juego en las fuentes elegidas." });
        return new { candidates = list, messages };
    }

    private void ApplyImport(GameDocument doc, List<ImportCandidate> items)
    {
        var now = DateTime.Now;
        foreach (var g in items)
        {
            var secName = string.IsNullOrWhiteSpace(g.SuggestedSection) ? ImportPlanner.SectionName(doc, SectionKind.Backlog) : g.SuggestedSection!.Trim();
            var sec = doc.Sections.FirstOrDefault(s => string.Equals(s.Name.Trim(), secName, StringComparison.CurrentCultureIgnoreCase));
            if (sec == null) { sec = new Section { Name = secName }; doc.Sections.Add(sec); }

            Block block;
            if (string.IsNullOrWhiteSpace(g.SuggestedCategory))
            {
                block = sec.Blocks.FirstOrDefault(b => b.Type == BlockType.Category && b.Style == BlockStyle.None)
                        ?? Insert(sec, new Block { Style = BlockStyle.None }, atStart: true);
            }
            else
            {
                var name = g.SuggestedCategory!.Trim();
                block = sec.Blocks.FirstOrDefault(b => b.Type == BlockType.Category && b.Style != BlockStyle.None && SectionKinds.Normalize(b.Name) == SectionKinds.Normalize(name))
                        ?? Insert(sec, new Block { Name = name, Style = g.SuggestedParen ? BlockStyle.Paren : BlockStyle.Colon }, atStart: false);
            }
            g.SuggestedSection = sec.Name;
            block.Entries.Add(ImportPlanner.ToEntry(g, _s.WriteStoreIds, now));
        }
    }

    private static Block Insert(Section s, Block b, bool atStart)
    {
        if (atStart) { s.Blocks.Insert(0, b); return b; }
        var at = s.Blocks.Count;
        while (at > 0 && s.Blocks[at - 1].Type == BlockType.Divider) at--;
        s.Blocks.Insert(at, b);
        return b;
    }

    // ───────────────────────────── IGDB ─────────────────────────────

    private IgdbClient Igdb() =>
        _s.IgdbClientId.Length > 0 && _s.IgdbSecret is { } secret
            ? new IgdbClient(_http, _s.IgdbClientId, secret)
            : throw new UserError("Para buscar duraciones añade el Client ID y el secreto de IGDB en Ajustes › Cuentas.");

    private static object Ttb(IgdbDuration d) => new { d.Id, d.Name, d.Year, d.Platforms, d.Main, d.Full, d.Count, d.Exact, d.Url, d.Field };

    // ───────────────────────────── utilidades ─────────────────────────────

    private static GameDocument Doc(JsonElement a) =>
        a.GetProperty("doc").Deserialize<GameDocument>(Json.Options) ?? throw new UserError("Documento vacío.");
    private static string? Str(JsonElement a, string name) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool Bool(JsonElement a, string name) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

public sealed class UserError(string message) : Exception(message);
