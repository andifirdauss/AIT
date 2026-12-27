using AIThread.Common.DTOs;
using AIThread.Common.Localization;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private static RepoMemoryFindingDto ToFinding(RepoMemoryFindingState f) => new(f.Id, f.Text, f.File, f.Line, f.Commit,
        f.Model, string.IsNullOrWhiteSpace(f.Confidence) ? "unknown" : f.Confidence, f.State)
    {
        Module = f.Module,
        Reason = f.Reason switch
        {
            "automatic" => Lang.T("Bukti kode dan peninjau kedua sesuai.", "Code evidence and the second reviewer agree."),
            "sensitive" => Lang.T("Perubahan sensitif perlu persetujuan manusia.", "Sensitive changes need human approval."),
            "conflict" => Lang.T("Periksa perbedaan dengan memori atau wiki yang ada.", "Compare with existing memory or wiki content."),
            "team" => Lang.T("Hasil tim, berkas dan baris cocok dengan commit lokal.", "Team result, file and line matched the local commit."),
            "unchanged" => Lang.T("Bukti dan keputusan tidak berubah.", "Evidence and decision unchanged."),
            "edit" => Lang.T("Setujui kembali hasil edit.", "Approve this edit again."),
            "removal" => Lang.T("Konfirmasikan penghapusan sumber.", "Confirm removal of the source."),
            "unverified" => Lang.T("Belum terverifikasi oleh peninjau kedua.", "Not verified by a second reviewer."),
            "verified" => Lang.T("Peninjau menemukan bukti. Keputusan tetap di tangan Anda.", "Reviewer found evidence. Your decision is still required."),
            "business" => Lang.T("Konfirmasikan aturan atau dampak bisnis.", "Confirm the business rule or impact."),
            _ => null
        }
    };
}
