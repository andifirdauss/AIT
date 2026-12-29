using System.Security.Cryptography;
using System.Text;

namespace AIThread.Service.Databases;

// Scoped to the project and connection. No vault, reversible substitutions, or general secret allowlist.
internal sealed class DatabaseTokens(DatabaseTarget database)
{
    private static readonly byte[] ProcessKey = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _key = HMACSHA256.HashData(ProcessKey, Encoding.ASCII.GetBytes($"{database.ProjectId:N}{database.Id:N}"));

    public string Of(Cell? cell)
    {
        if (cell is null) return "—";
        if (cell.Tag == "null") return "NULL";
        Span<byte> digest = stackalloc byte[32];
        HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"{cell.Tag}:{cell.Text}"), digest);
        return "db_" + Convert.ToHexStringLower(digest[..16]);
    }
}
