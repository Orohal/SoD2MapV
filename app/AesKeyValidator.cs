using System;

namespace SoD2MapViewer;

public static class AesKeyValidator
{
    public static bool IsValidHex64(string? key)
    {
        if (key == null || key.Length != 64) return false;
        for (int i = 0; i < key.Length; i++)
        {
            if (!Uri.IsHexDigit(key[i])) return false;
        }
        return true;
    }
}