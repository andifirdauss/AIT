using System.Text.Json;
using Microsoft.Extensions.Logging;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class WorkflowOptimizer
{
    private void Store(Document next, bool requested)
    {
        var temp = _file + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(next));
                File.Move(temp, _file, true);
            }
            finally { File.Delete(temp); }
            _state = next;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Workflow policy was not persisted");
            if (requested) throw new AppValidationException(Lang.T("Kebijakan tidak tersimpan. Periksa izin folder data AIT.", "Policy not saved. Check AIT data folder permissions."));
        }
    }
}
