using System.Security.Cryptography;
using System.Text.Json;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    // Identitas mengikuti isi, bukan SHA commit atau nomor baris absolut. Dua kutipan serupa di
    // dalam satu cuplikan tetap dibedakan oleh bagian sebelum dan sesudah baris yang dirujuk.
    private static string EvidenceKey(Evidence excerpt, string module, string text, int line)
    {
        var lines = excerpt.Text.Replace("\r\n", "\n").Split('\n');
        var index = line - excerpt.FirstLine;
        var identity = new
        {
            module, text,
            Before = string.Join('\n', lines, 0, index).TrimStart('\n'),
            Citation = lines[index],
            After = string.Join('\n', lines, index + 1, lines.Length - index - 1).TrimEnd('\n')
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identity)));
    }
}
