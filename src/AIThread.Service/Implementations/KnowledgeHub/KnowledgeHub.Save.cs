using System.Text.Json;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static void Save(Session session)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(session.Path)!);
        var temp = session.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(session.State, Json));
            File.Move(temp, session.Path, true);
        }
        finally { File.Delete(temp); }
    }
}
