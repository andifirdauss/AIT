# Menyelesaikan konflik memory

Buka **Pengaturan → Penyimpanan memory**. Jika entri yang sama berubah berbeda di komputer ini dan di server, AIT menyimpan kedua versi secara terpisah. Di kartu **Short memory** atau **Long memory**, pilih **Bandingkan** pada konflik yang ingin ditinjau. Gunakan jenis entri dan ID untuk membedakan konflik. Perubahan pengaturan koneksi yang belum disimpan tidak digunakan.

- **Pakai lokal** mempertahankan versi komputer ini dan mengganti versi server.
- **Pakai server** mempertahankan versi server dan mengganti versi komputer ini.
- **Gabungkan** menyimpan deskripsi yang Anda edit di **Isi gabungan**, dengan label dan metadata versi lokal. Periksa teks dari kedua versi sebelum mengonfirmasi. Jangan sertakan secret atau penanda penyamaran. Deskripsi modul maksimal 500 karakter.

Jika salah satu sisi bertanda **Dihapus**, memilih sisi itu menghapus entri dari kedua salinan. Memilih sisi yang masih berisi data memulihkan entri. Konfirmasi berlaku langsung, tanpa perlu menyimpan formulir koneksi.

## Cakupan

- Short memory: Redis/Garnet atau database relasional. Long memory: database eksternal dengan salinan lokal, termasuk SQLite.
- Katalog long memory: modul, peta kode, integrasi repo, dan riwayat penggabungan modul. Jika nama atau path yang sama dibuat dengan ID berbeda, bandingkan semua entri yang ditampilkan. Pilihan berlaku untuk satu kelompok tersebut, termasuk ID yang dipertahankan.
- **Gabungkan** hanya tersedia untuk dua deskripsi yang bisa diedit dalam cakupan yang sama, termasuk deskripsi modul yang kompatibel. Untuk penghapusan, pelajaran dari test, ringkasan dengan pemrosesan internal, dan data terstruktur tanpa deskripsi yang bisa diedit, pilih salah satu sisi. Wiki bisnis dan long memory di database utama tidak memakai mekanisme ini.

Jika salah satu versi atau tujuan penyimpanan berubah, AIT menolak keputusan lama. Pilih **Muat ulang**, bandingkan lagi dan ulangi keputusan. Jika server tidak bisa dihubungi, periksa koneksi, VPN, dan izin. Server yang tidak bisa dibaca tidak dianggap kosong. Tunggu sinkronisasi berikutnya bila daftar konflik belum berubah. Jangan menghapus salinan lokal untuk memaksa sinkronisasi.

## API

Ambil `shortStatus.conflictDetails` atau `longStatus.conflictDetails` dari `GET /api/settings/memory-storage`. Gunakan setiap nilai sebagai `key` yang di-encode untuk URL; `level` adalah `Short` atau `Long`.

1. `GET /api/settings/memory-storage/conflicts/{level}/{key}` mengembalikan `entity`, `version`, `local`, `server`, `canMerge`, dan `maxDescriptionLength`. Array kosong berarti dihapus. Pratinjau menyamarkan secret dan tidak berisi konfigurasi koneksi atau data pemulihan internal.
2. `POST /api/settings/memory-storage/conflicts/{level}/{key}/resolve` menerima `version` dari pratinjau dan `choice` (`Local`, `Server`, atau `Merge`). Kirim `description` hanya untuk `Merge`.

HTTP 400 berarti pilihan atau isi tidak valid, 409 berarti perlu meninjau ulang, dan 503 berarti kedua salinan tidak dapat diperiksa atau disimpan. Jangan mengirim ulang keputusan lama secara otomatis.
