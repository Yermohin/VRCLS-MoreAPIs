using System;

namespace VRCLS.Services.Recognition;

internal static class AsrAudio
{
    internal static byte[] Pcm(float[] data)
    {
        var bytes = new byte[data.Length * 2];
        for (int n = 0; n < data.Length; n++)
        {
            var v = (short)(Math.Clamp(data[n], -1f, 1f) * 32767);
            bytes[n * 2] = (byte)v;
            bytes[n * 2 + 1] = (byte)(v >> 8);
        }

        return bytes;
    }

    internal static string LanguageCode(string value)
    {
        var code = value.ToLowerInvariant().Split('-', '_')[0];
        return code switch { "zt" or "cn" => "zh", "jp" => "ja", "kr" => "ko", _ => code };
    }
}
