using AIThread.Common.DTOs;
using AIThread.Common.Localization;

namespace AIThread.Service.Implementations;

public sealed partial class ScanQueue
{
    private static ScanJobDto Describe(ScanJobDto status) => status.State != "failed" ? status : status with
    {
        Message = Lang.T("Pemindaian gagal. Periksa folder proyek, Git, dan node AI aktif, lalu lanjutkan dari checkpoint terakhir.",
            "Scan failed. Check the project folder, Git and active AI nodes, then resume from the last checkpoint.")
    };
}
