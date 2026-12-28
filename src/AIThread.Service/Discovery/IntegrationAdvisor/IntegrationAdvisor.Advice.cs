using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Discovery;

public sealed partial class IntegrationAdvisor
{
    private static IntegrationAdvice Advice(DiscoveryInput input, Choice choice, string origin)
    {
        var target = choice.Candidate is int number ? input.Candidates[number - 1] : null;
        var (confidence, id, en) = choice.Reason switch
        {
            "verifiedRoute" => ("high", "Identitas proyek cocok. Setiap panggilan HTTP memiliki implementasi dengan metode dan rute yang sama.",
                "The project identity matches. Each HTTP call has a handler with the same method and route."),
            "partialContract" => ("medium", "Identitas dan sebagian kontrak cocok. Periksa implementasi sebelum menghubungkan proyek.",
                "The identity and some contract details match. Check the implementation before linking the projects."),
            "teamMatch" => ("medium", "Rekomendasi tim didukung oleh nama atau kontrak yang cocok. Periksa tujuan secara manual.",
                "A matching name or contract supports the team recommendation. Verify the destination manually."),
            "contractOnly" => ("medium", "Ada kontrak yang cocok, tetapi identitas proyek belum terverifikasi.",
                "A contract matches, but the project identity is unverified."),
            "ambiguous" => ("low", "Lebih dari satu tujuan mungkin cocok. Bandingkan kandidat sebelum memilih.",
                "More than one destination may match. Compare the candidates before selecting one."),
            "publicHost" => ("medium", "Alamat mengarah ke host publik, tanpa kandidat lokal yang cocok.",
                "The address points to a public host with no matching local candidate."),
            "internalConfig" => ("medium", "Konfigurasi mengarah kembali ke aplikasi lokal. Tidak ditemukan panggilan antarproyek.",
                "The configuration points back to the local application. No cross-project call was found."),
            "folder" => ("low", "Nama folder cocok, tetapi belum terdaftar sebagai proyek. Periksa lokasinya.",
                "The folder name matches, but it is not a registered project. Check its location."),
            "missing" => ("low", "Repositori tujuan belum ditemukan atau tidak dapat diakses. Periksa lokasi dan koneksi.",
                "The destination repository is missing or inaccessible. Check its location and connectivity."),
            "conflict" => ("low", "Petunjuk tujuan saling bertentangan. Periksa konfigurasi dan identitas proyek.",
                "Destination clues conflict. Check the configuration and project identity."),
            "partial" => ("low", "Pemindaian belum lengkap. Periksa repositori lalu pindai kembali.",
                "The scan is incomplete. Check the repositories and rescan."),
            _ => ("low", "Bukti belum cukup untuk memastikan hubungan antarproyek. Periksa tujuan panggilan.",
                "There is not enough evidence of a cross-project integration. Check the call destination.")
        };
        return new(choice.Category, confidence, target?.ProjectId, id, en, Evidence(input, target), input.Fingerprint, origin);
    }
}
