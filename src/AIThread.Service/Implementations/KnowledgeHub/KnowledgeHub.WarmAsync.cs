using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Data.Memory;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private async Task WarmAsync(Session session, CancellationToken ct)
    {
        try { await BuildContextAsync(session, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested && (StoreErrors.IsUnreachable(ex) || ex is System.Data.Common.DbException))
        {
            // A failed cache warmup must not turn an already stored report into a failed request.
            var warning = Lang.T("Konteks belum disiapkan. Periksa koneksi penyimpanan memori.",
                "Context not prepared. Check the memory store connection.");
            Activity(session, HubActivityKind.Refresh, "AIT", warning);
            Notify(session, "warning", warning);
        }
    }
}
