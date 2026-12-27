using AIThread.Common.Localization;

namespace AIThread.Common.Chat;

public static class RepoScanReply
{
    public static string? Language(string prompt) => prompt.Trim() switch
    {
        var text when text.Equals("pindai repo", StringComparison.OrdinalIgnoreCase) => Lang.Indonesian,
        var text when text.Equals("scan repo", StringComparison.OrdinalIgnoreCase) => Lang.English,
        _ => null
    };

    public static string Success(string projectName) => Lang.T(
        $"AIT: Pemindaian {projectName} selesai. Tinjau dan terbitkan draf yang tersedia di Memori → Pindai repositori.",
        $"AIT: Scan complete for {projectName}. Review and publish any draft in Memory → Scan repositories.");

    public static string Failure => Lang.T("AIT: Pemindaian repo gagal.", "AIT: Repository scan failed.");

    public static string MissingProject => Lang.T(
        "AIT tidak menemukan project lokal untuk dipindai. Clone atau sinkronkan repo ke komputer ini, lalu coba lagi dari folder repo. Jika repo perusahaan memerlukan VPN, sambungkan VPN sebelum clone atau sinkronisasi.",
        "AIT could not find a local project to scan. Clone or sync the repository to this computer, then retry from the repository folder. If your company repository requires a VPN, connect to it before cloning or syncing.");
}
