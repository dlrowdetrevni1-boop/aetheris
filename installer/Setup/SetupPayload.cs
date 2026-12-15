using System.IO;
using System.Text;

namespace DlrowOptimizerSetup;

internal static class SetupPayload
{
    private static readonly byte[] Marker = Encoding.ASCII.GetBytes("DLROW_OPTIMIZER_PAYLOAD_V1");

    public static byte[] ZipBytes
    {
        get
        {
            var path = Environment.ProcessPath ?? throw new InvalidOperationException("Caminho do Setup não identificado.");
            var data = File.ReadAllBytes(path);
            var markerIndex = LastIndexOf(data, Marker);
            if (markerIndex < 0 || markerIndex + Marker.Length >= data.Length) throw new InvalidDataException("Payload de instalação não encontrado.");
            var payloadStart = markerIndex + Marker.Length;
            var payload = new byte[data.Length - payloadStart];
            Buffer.BlockCopy(data, payloadStart, payload, 0, payload.Length);
            return payload;
        }
    }

    private static int LastIndexOf(byte[] data, byte[] pattern)
    {
        for (var i = data.Length - pattern.Length; i >= 0; i--)
        {
            var found = true;
            for (var j = 0; j < pattern.Length; j++)
            {
                if (data[i + j] != pattern[j]) { found = false; break; }
            }
            if (found) return i;
        }
        return -1;
    }
}
