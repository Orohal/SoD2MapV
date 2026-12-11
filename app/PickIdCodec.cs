namespace SoD2MapViewer;

/// <summary>
/// Pure codec for the 3D GPU picking IDs. IDs are 1-based (0 = background) and
/// stored into a 24-bit RGB colour by the pick shader
/// (<c>id &amp; 255, (id &gt;&gt; 8) &amp; 255, (id &gt;&gt; 16) &amp; 255</c>).
/// The CPU decode must mirror that encoding exactly — no offset applied.
/// </summary>
public static class PickIdCodec
{
    /// <summary>Maximum encodable pick ID (24-bit colour channels).</summary>
    public const int MaxId = 0xFFFFFF;

    /// <summary>Encodes an ID into its 24-bit pick colour value.</summary>
    public static int Encode(int id) => id & MaxId;

    /// <summary>Splits an ID into the R/G/B bytes written by the pick shader.</summary>
    public static (byte R, byte G, byte B) ToBytes(int id)
    {
        var encoded = Encode(id);
        return ((byte)(encoded & 0xFF), (byte)((encoded >> 8) & 0xFF), (byte)((encoded >> 16) & 0xFF));
    }

    /// <summary>Decodes the R/G/B bytes read back from the pick framebuffer. 0 means background.</summary>
    public static int Decode(byte r, byte g, byte b) =>
        r | (g << 8) | (b << 16);
}
