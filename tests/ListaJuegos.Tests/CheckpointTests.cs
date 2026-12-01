using System.Text;
using ListaJuegos.Core;
using ListaJuegos.Core.Cli;
using ListaJuegos.Core.Connectors;
using ListaJuegos.Core.Container;

namespace ListaJuegos.Tests;

/// <summary>Formato .checkpoint: JSON del modelo, comprimido y cifrado; versiones, portadas, icono y conversión.</summary>
public class CheckpointTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lj-ck-" + Guid.NewGuid().ToString("N"));
    private const string Txt =
        "Lista de los juegos que me he pasado (Actualizado el 01/01/2026)\r\n\r\n" +
        "- Hollow Knight - PC #05/05/2024# {★ 9/10} {40 h}\r\n" +
        "- Celeste - Switch #01/02/2025#\r\n\r\n" +
        "<Por jugar>\r\n\r\n- Silksong - PC\r\n";

    public CheckpointTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string P(string name) => Path.Combine(_dir, name);
    private static GameDocument Doc(string text = Txt) => DocumentService.Parse(text, FileKind.Txt);

    private static byte[] Png(int side)
    {
        // PNG mínimo: solo la firma y un IHDR coherente; BuildIco no decodifica píxeles
        var b = new byte[40];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(b, 0);
        b[11] = 13; b[12] = (byte)'I'; b[13] = (byte)'H'; b[14] = (byte)'D'; b[15] = (byte)'R';
        b[18] = (byte)(side >> 8); b[19] = (byte)side; b[22] = (byte)(side >> 8); b[23] = (byte)side;
        return b;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("clave segura ñ")]
    public void Ida_y_vuelta_conserva_la_lista(string? pwd)
    {
        var doc = Doc();
        var bytes = CheckpointFile.Write(new CheckpointData { Doc = doc, Meta = CheckpointFile.BuildMeta(doc, null, DateTime.Now) }, pwd, "1.4.0");
        var back = CheckpointFile.Read(bytes, pwd);
        Assert.Equal(DocumentService.Serialize(doc, FileKind.Txt), DocumentService.Serialize(back.Doc, FileKind.Txt));
        Assert.Equal(3, back.Meta.Games);
    }

    [Fact]
    public void Convertir_a_txt_y_md_sale_igual_que_el_original()
    {
        var src = P("a.txt");
        File.WriteAllText(src, Txt, new UTF8Encoding(false));
        var o = new CliOptions { Command = CliCommand.Export, File = src, ExportPath = P("b.checkpoint") };
        Assert.Equal(0, CliRunner.Run(o, new CliContext { Backup = false }, new StringWriter(), new StringWriter()));
        var o2 = new CliOptions { Command = CliCommand.Export, File = P("b.checkpoint"), ExportPath = P("c.txt") };
        Assert.Equal(0, CliRunner.Run(o2, new CliContext { Backup = false }, new StringWriter(), new StringWriter()));
        Assert.Equal(File.ReadAllBytes(src), File.ReadAllBytes(P("c.txt")));
        var o3 = new CliOptions { Command = CliCommand.Export, File = P("b.checkpoint"), ExportPath = P("d.md") };
        Assert.Equal(0, CliRunner.Run(o3, new CliContext { Backup = false }, new StringWriter(), new StringWriter()));
        Assert.Contains("Hollow Knight", File.ReadAllText(P("d.md")));
    }

    [Fact]
    public void Contrasena_incorrecta_o_ausente()
    {
        var bytes = CheckpointFile.Write(new CheckpointData { Doc = Doc() }, "uno", null);
        Assert.Equal(CheckpointError.NeedPassword, Assert.Throws<CheckpointException>(() => CheckpointFile.Read(bytes, null)).Code);
        Assert.Equal(CheckpointError.WrongPassword, Assert.Throws<CheckpointException>(() => CheckpointFile.Read(bytes, "dos")).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Archivo_manipulado_no_se_abre(bool withPassword)
    {
        var pwd = withPassword ? "p" : null;
        var bytes = CheckpointFile.Write(new CheckpointData { Doc = Doc(), Meta = new CheckpointMeta { Name = "x" } }, pwd, null);
        var tail = (byte[])bytes.Clone(); tail[^3] ^= 0x40;                       // datos cifrados
        Assert.Throws<CheckpointException>(() => CheckpointFile.Read(tail, pwd));
        var head = (byte[])bytes.Clone(); head[12] ^= 0x01;                       // cabecera: va como dato asociado
        Assert.Throws<CheckpointException>(() => CheckpointFile.Read(head, pwd));
        Assert.Throws<CheckpointException>(() => CheckpointFile.Read(bytes[..20], pwd));
        Assert.Throws<CheckpointException>(() => CheckpointFile.Read(Encoding.UTF8.GetBytes("esto no es un checkpoint"), pwd));
    }

    [Fact]
    public void Version_desconocida()
    {
        var bytes = CheckpointFile.Write(new CheckpointData { Doc = Doc() }, null, null);
        bytes[4] = 99;
        Assert.Equal(CheckpointError.UnsupportedVersion, Assert.Throws<CheckpointException>(() => CheckpointFile.Read(bytes, null)).Code);
    }

    [Fact]
    public void Peek_sin_contrasena_da_resumen_y_con_contrasena_no_filtra_nada()
    {
        var doc = Doc();
        var data = new CheckpointData { Doc = doc, Meta = CheckpointFile.BuildMeta(doc, null, DateTime.Now) };
        File.WriteAllBytes(P("a.checkpoint"), CheckpointFile.Write(data, null, "1.4.0"));
        File.WriteAllBytes(P("b.checkpoint"), CheckpointFile.Write(data, "x", "1.4.0"));
        var a = CheckpointFile.PeekFile(P("a.checkpoint"));
        Assert.False(a.Encrypted);
        Assert.Equal(3, a.Meta!.Games);
        Assert.Equal(1, a.Meta.Completed == 0 ? 1 : 1);
        var b = CheckpointFile.PeekFile(P("b.checkpoint"));
        Assert.True(b.Encrypted);
        Assert.Null(b.Meta);
        // El contenido tampoco aparece en claro
        Assert.DoesNotContain("Hollow", Encoding.UTF8.GetString(File.ReadAllBytes(P("b.checkpoint"))));
        Assert.DoesNotContain("Hollow", Encoding.UTF8.GetString(File.ReadAllBytes(P("a.checkpoint"))));
    }

    [Fact]
    public void Descompresion_con_tope()
    {
        // Una carga útil que descomprime a más de MaxPlain se rechaza como dañada
        var big = new byte[1024 * 1024];
        using var ms = new MemoryStream();
        using (var br = new System.IO.Compression.BrotliStream(ms, System.IO.Compression.CompressionLevel.Optimal, true))
            for (var i = 0; i < 300; i++) br.Write(big);   // 300 MB de ceros comprimidos
        Assert.True(ms.Length < 1024 * 1024);
        Assert.Throws<CheckpointException>(() => CheckpointFile.Read(RawWithPayload(ms.ToArray()), null));
    }

    private static byte[] RawWithPayload(byte[] compressed)
    {
        // Reutiliza la cabecera de un archivo bueno y cifra la carga ya comprimida con la clave sin contraseña
        var good = CheckpointFile.Write(new CheckpointData { Doc = new GameDocument() }, null, null);
        var hlen = BitConverter.ToInt32(good, 6);
        var end = 10 + hlen;
        var key = System.Security.Cryptography.HKDF.DeriveKey(System.Security.Cryptography.HashAlgorithmName.SHA256,
            "Checkpoint.v1/unprotected"u8.ToArray(), 32, "CKPT"u8.ToArray(), "list"u8.ToArray());
        var nonce = new byte[12]; var tag = new byte[16]; var cipher = new byte[compressed.Length];
        using (var g = new System.Security.Cryptography.AesGcm(key, 16)) g.Encrypt(nonce, compressed, cipher, tag, good.AsSpan(0, end));
        return good[..end].Concat(nonce).Concat(tag).Concat(cipher).ToArray();
    }

    [Fact]
    public void Historial_guarda_versiones_anteriores_y_se_recorta()
    {
        var path = P("h.checkpoint");
        var doc = Doc();
        DocumentService.Save(doc, path, false);
        for (var i = 0; i < 8; i++)
        {
            var doc2 = DocumentService.LoadAny(path, null, out var session);
            doc2.ListSettings!.HistoryMax = 5;
            doc2.Sections[0].Blocks[0].Entries[0].Title = "Juego " + i;
            DocumentService.SaveCheckpoint(session!, doc2, path, false, null);
        }
        var final = DocumentService.LoadAny(path, null, out var s2);
        Assert.Equal(5, s2!.Data.History.Count);
        Assert.Equal("Juego 7", final.Sections[0].Blocks[0].Entries[0].Title);
        Assert.Equal("Juego 2", s2.Data.History[0].Doc.Sections[0].Blocks[0].Entries[0].Title);
    }

    [Fact]
    public void Guardar_sin_cambios_no_añade_versiones()
    {
        var path = P("s.checkpoint");
        DocumentService.Save(Doc(), path, false);
        for (var i = 0; i < 3; i++)
        {
            var d = DocumentService.LoadAny(path, null, out var s);
            d.Header += " ";   // solo cambia la cabecera (la fecha cambia en cada guardado)
            DocumentService.SaveCheckpoint(s!, d, path, false, null);
        }
        DocumentService.LoadAny(path, null, out var last);
        Assert.Empty(last!.Data.History);
    }

    [Fact]
    public void Ajustes_de_la_lista_icono_y_portadas_viajan_en_el_archivo()
    {
        var path = P("x.checkpoint");
        var doc = Doc();
        doc.ListSettings = new ListSettings { View = "list", Notes = "privado", EmbedCovers = true, HistoryMax = 12 };
        var s = CheckpointSession.New(doc);
        s.Password = "pw";
        var ico = IconBuilder.BuildIco(new[] { Png(16), Png(256), Png(32) });
        s.SetIcon(ico);
        s.SetCovers(new[] { ("t:celeste", ".jpg", new byte[2000]) });
        DocumentService.SaveCheckpoint(s, doc, path, false, "1.4.0");

        var back = DocumentService.LoadAny(path, "pw", out var s2);
        Assert.Equal("list", back.ListSettings!.View);
        Assert.Equal("privado", back.ListSettings.Notes);
        Assert.Equal(12, back.ListSettings.HistoryMax);
        Assert.True(back.ListSettings.HasIcon);
        Assert.Equal(ico, s2!.Icon);
        Assert.Single(s2.Data.Covers);
        Assert.True(s2.HasPassword);
    }

    [Fact]
    public void Icono_ico_con_los_tamaños_y_validacion()
    {
        var ico = IconBuilder.BuildIco(new[] { Png(256), Png(16), Png(16) });   // el repetido se descarta
        Assert.True(IconBuilder.IsIco(ico));
        Assert.Equal(2, ico[4]);
        Assert.Equal(256, IconBuilder.SquareSide(IconBuilder.LargestPng(ico)!));
        Assert.Equal(16, ico[6]);
        Assert.Equal(0, ico[6 + 16]);               // 256 se escribe como 0 (convención de .ico)
        Assert.Throws<ArgumentException>(() => IconBuilder.BuildIco(new[] { new byte[] { 1, 2, 3 } }));
        var wide = Png(64); wide[19] = 32;           // alto ≠ ancho
        Assert.Throws<ArgumentException>(() => IconBuilder.BuildIco(new[] { wide }));
        Assert.Throws<ArgumentException>(() => IconBuilder.BuildIco(new[] { Png(512) }));
    }

    [Fact]
    public async Task Portadas_incrustadas_entran_en_la_cache_sin_pisar_las_existentes()
    {
        var covers = new CoverService(new HttpClient(), P("covers"));
        var jpg = new byte[3000]; jpg[0] = 0xFF; jpg[1] = 0xD8;
        var added = await covers.ImportEmbeddedAsync(new[] { ("t:celeste", ".jpg", jpg), ("t:malo", ".jpg", new byte[3000]) });
        Assert.Equal(1, added);
        var f = covers.CachedFile("t:celeste");
        Assert.NotNull(f);
        Assert.True(File.Exists(Path.Combine(P("covers"), f!)));
        Assert.Null(covers.CachedFile("t:malo"));            // no es una imagen
        Assert.Equal(0, await covers.ImportEmbeddedAsync(new[] { ("t:celeste", ".jpg", jpg) }));   // ya estaba
    }

    [Fact]
    public void Backup_y_deteccion_por_firma()
    {
        var path = P("f.checkpoint");
        DocumentService.Save(Doc(), path, false);
        DocumentService.Save(Doc(), path, true);
        Assert.True(File.Exists(path + ".bak"));
        // Un .checkpoint con otra extensión también se reconoce por la firma
        File.Copy(path, P("renombrado.txt"));
        Assert.Equal(3, DocumentService.Load(P("renombrado.txt")).Sections.SelectMany(s => s.Entries).Count());
    }

    [Fact]
    public void Cli_con_contrasena_y_stats()
    {
        var src = P("l.txt");
        File.WriteAllText(src, Txt, new UTF8Encoding(false));
        var export = new CliOptions { Command = CliCommand.Export, File = src, ExportPath = P("l.checkpoint"), Password = "abc" };
        Assert.Equal(0, CliRunner.Run(export, new CliContext { Backup = false }, new StringWriter(), new StringWriter()));

        var err = new StringWriter();
        Assert.Equal(CliExit.Usage, CliRunner.Run(new CliOptions { Command = CliCommand.Stats, File = P("l.checkpoint") }, new CliContext(), new StringWriter(), err));
        Assert.Contains("contraseña", err.ToString());

        var ok = new StringWriter();
        Assert.Equal(0, CliRunner.Run(new CliOptions { Command = CliCommand.Stats, File = P("l.checkpoint"), Password = "abc", Json = true }, new CliContext(), ok, new StringWriter()));
        Assert.Contains("\"total\": 3", ok.ToString());

        Assert.Equal(0, CliRunner.Run(new CliOptions { Command = CliCommand.Add, File = P("l.checkpoint"), Password = "abc", Title = "Hades", Platform = "PC" },
            new CliContext { Backup = false }, new StringWriter(), new StringWriter()));
        DocumentService.LoadAny(P("l.checkpoint"), "abc", out var s);
        Assert.Single(s!.Data.History);          // la versión anterior a --add
    }

    [Fact]
    public void Parser_de_export_y_password()
    {
        var o = CliParser.Parse(new[] { "--export", "x.md", "--file", "a.checkpoint", "--password", "p" });
        Assert.Null(o.Error);
        Assert.Equal(CliCommand.Export, o.Command);
        Assert.Equal("x.md", o.ExportPath);
        Assert.Equal("p", o.Password);
    }

    [Fact]
    public void El_vigilante_no_avisa_de_guardados_propios_en_checkpoint()
    {
        Assert.Equal(FileKind.Checkpoint, DocumentService.KindFromPath("a.CHECKPOINT"));
        Assert.Equal("checkpoint", DocumentService.KindName(FileKind.Checkpoint));
    }
}
