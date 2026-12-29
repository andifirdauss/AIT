using System.Text.Json;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static void Save(Session session) => Save(session.Path, session.State);

    private static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, Json));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
