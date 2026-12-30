using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace AIThread.Service.Orchestration;

public sealed partial class PromptInspectorService
{
    // Each edit replaces the snapshot only after the atomic local file update succeeds.
    private void Save(Guid nodeId, NodeRevisions entry)
    {
        var updated = new Dictionary<Guid, NodeRevisions>(Read());
        if (entry.Revisions.Count == 0 && entry.Active is null) updated.Remove(nodeId);
        else updated[nodeId] = entry;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var temp = _file + ".tmp";
        try
        {
            File.WriteAllText(temp, _protector.Protect(JsonSerializer.Serialize(updated, Json)));
            File.Move(temp, _file, overwrite: true);
            _saved = updated;
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
