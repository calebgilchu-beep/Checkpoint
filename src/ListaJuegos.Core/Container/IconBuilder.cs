namespace ListaJuegos.Core.Container;

/// <summary>
/// Icono propio de un .checkpoint. La interfaz recorta la imagen del usuario a un cuadrado y entrega un PNG por tamaño
/// (16–256 px); aquí se comprueban y se empaquetan en un .ico (PNG dentro de cada entrada, válido desde Windows Vista).
/// </summary>
public static class IconBuilder
{
    public static readonly int[] Sizes = { 16, 32, 48, 64, 128, 256 };
    private const int MaxPngBytes = 512 * 1024;
    private static readonly byte[] PngSig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>Lado de un PNG cuadrado, o null si no es un PNG válido, no es cuadrado o es mayor de 256 px.</summary>
    public static int? SquareSide(byte[] png)
    {
        if (png.Length is < 33 or > MaxPngBytes || !png.AsSpan(0, 8).SequenceEqual(PngSig)) return null;
        // IHDR: tras la firma, longitud(4) "IHDR"(4) ancho(4) alto(4)
        if (png[12] != 'I' || png[13] != 'H' || png[14] != 'D' || png[15] != 'R') return null;
        var w = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        var h = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
        return w == h && w is >= 16 and <= 256 ? w : null;
    }

    /// <summary>Empaqueta PNG cuadrados (uno por tamaño) en un .ico. Lanza <see cref="ArgumentException"/> si alguno no vale.</summary>
    public static byte[] BuildIco(IEnumerable<byte[]> pngs)
    {
        var items = pngs.Select(p => (png: p, side: SquareSide(p) ?? throw new ArgumentException("La imagen del icono no es válida.")))
            .GroupBy(x => x.side).Select(g => g.First()).OrderBy(x => x.side).ToList();
        if (items.Count == 0 || items.Count > 12) throw new ArgumentException("Falta la imagen del icono.");

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)items.Count);
        var offset = 6 + 16 * items.Count;
        foreach (var (png, side) in items)
        {
            w.Write((byte)(side >= 256 ? 0 : side)); w.Write((byte)(side >= 256 ? 0 : side));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((ushort)1); w.Write((ushort)32);
            w.Write(png.Length); w.Write(offset);
            offset += png.Length;
        }
        foreach (var (png, _) in items) w.Write(png);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>¿Es un .ico (con PNG dentro) que este formato puede guardar?</summary>
    public static bool IsIco(byte[] b) =>
        b.Length is > 22 and <= 4 * 1024 * 1024 && b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0 && (b[4] | b[5] << 8) is > 0 and <= 12;

    /// <summary>El PNG más grande de un .ico hecho por <see cref="BuildIco"/>, para enseñarlo en la interfaz.</summary>
    public static byte[]? LargestPng(byte[] ico)
    {
        if (!IsIco(ico)) return null;
        var n = ico[4] | ico[5] << 8;
        byte[]? best = null; var bestSide = 0;
        for (var i = 0; i < n; i++)
        {
            var e = 6 + 16 * i;
            if (e + 16 > ico.Length) return best;
            var size = BitConverter.ToInt32(ico, e + 8);
            var off = BitConverter.ToInt32(ico, e + 12);
            if (size <= 0 || off < 0 || off + size > ico.Length) continue;
            var png = ico.AsSpan(off, size).ToArray();
            if (SquareSide(png) is { } side && side > bestSide) { best = png; bestSide = side; }
        }
        return best;
    }
}
