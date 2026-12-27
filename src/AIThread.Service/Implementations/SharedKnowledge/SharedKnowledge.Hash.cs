using System.Security.Cryptography;
using System.Text;

namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge
{
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
