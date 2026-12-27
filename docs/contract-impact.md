# Dampak kontrak lintas repo

Di **Proyek → Detail → Alur bisnis dan dampak perubahan**, buka **Dampak kontrak lintas repo**. Gunakan proyek tempat kontrak berubah, misalnya layanan pesanan. Jika aplikasi kasir sudah menautkan layanan pesanan lewat **Integrasi proyek**, tautan itu juga terlihat dari sisi layanan.

1. Centang hingga empat proyek terkait. Hanya tautan langsung yang sudah dikonfirmasi di mesin ini yang dapat dipilih. Gunakan **Muat ulang pilihan** sesudah mengubah tautan. Tanpa pilihan, AIT hanya mencatat perubahan di proyek ini.
2. Pilih **Belum di-commit** untuk membandingkan isi folder saat ini terhadap `HEAD`, termasuk perubahan staged, unstaged dan file baru yang tidak diabaikan Git. **Satu commit** membandingkan `HEAD` atau ID commit lokal terhadap induk pertama, bukan terhadap isi folder sekarang. Commit awal dibandingkan dengan keadaan kosong. Riwayat yang belum tersedia perlu dilengkapi sendiri.
3. Klik **Periksa dampak**. Cari nama DTO, rute, topik, nama proyek, file atau nomor tes. Baris pada kontrak yang dihapus merujuk ke versi lama. Pergantian nama dapat muncul sebagai penghapusan dan penambahan. Rujukan proyek lain selalu berasal dari checkout lokal saat ini, termasuk edit yang belum di-commit.

## Membaca bukti

- **Terdeteksi di kode**: AIT menemukan rujukan file dan baris. Contoh: pemanggil `GET /api/orders/42` cocok dengan `GET /api/orders/{id}`, bukan `POST` di alamat yang sama. Ini kemungkinan dampak, bukan bukti akan terjadi kegagalan.
- **Terverifikasi lewat tes**: AIT menampilkan nomor `UT-…`, waktu dan baris tes. Tes aktif di katalog proyek terkait harus merujuk kontrak di dalam tes yang benar-benar dijalankan. Hasil terakhir dan riwayat eksekusi manual atau sesudah perubahan harus cocok dan lulus. Tes harus berjalan setelah waktu commit atau modifikasi file sumber dan sidik jari file tes serta targetnya harus masih cocok. Penghapusan file lokal tanpa waktu perubahan yang andal tidak mendapat label ini. File tes saja, ringkasan impor tanpa riwayat, baseline, tes tidak stabil atau hasil lama tidak cukup. Ini bukti tes lokal yang relevan, bukan jaminan kedua repo diuji bersama atau telah dipasang. Untuk memperbarui bukti, jalankan tes terkait dari **Unit test** lalu periksa kembali.
- **Belum diperiksa**: checkout hilang, tidak bisa dibaca atau hanya ada keputusan tanpa checkout di Integrasi proyek. Pulihkan checkout lokal, gunakan VPN bila perlu, lalu periksa tautannya. AIT tidak mengunduh, mengklon, menjalankan aplikasi atau menjalankan tes untuk analisis ini.
- **Tidak ada kecocokan** bukan berarti aman. Perhatikan cakupan sebagian, terutama jika file atau katalog tes tidak bisa dibaca. Hasil tidak mencakup seluruh pemanggilan dinamis, pembentukan URL dari beberapa variabel atau semua sintaks framework.

Pola yang diperiksa meliputi rute dan tanda tangan aksi ASP.NET, pemetaan rute literal, dokumen bernama OpenAPI/Swagger JSON atau YAML berindentasi, deklarasi DTO (misalnya `OrderDto`, `OrderRequest`, `OrderResponse`), pesan Protobuf, serta nama literal topik/antrean. Kecocokan DTO dan topik peka huruf besar-kecil. Perubahan deskripsi spesifikasi juga bisa terdeteksi. AIT mengabaikan folder hasil build, file rahasia, tautan filesystem, proyek bersarang dan file di atas 256 KiB. Batas per pemeriksaan: 64 file sumber yang berubah, 256 perubahan kontrak, 3.000 file atau 12 MiB per proyek terkait, delapan rujukan per kontrak per proyek dan 500 hasil tes terbaru yang memenuhi syarat per proyek.

## API lokal

Hanya loopback, dari asal yang sama. `GET /api/projects/{id}/repo-intelligence/impact` memberi pilihan `{id, name}`. Entri tanpa ID menandakan integrasi tanpa checkout tertaut, bukan izin baca. Kandidat, tautan tim, tautan tidak langsung dan pilihan analisis kode biasa tidak memberi izin. Izin konteks untuk planner tetap terpisah.

`POST /api/projects/{id}/repo-intelligence/impact` menerima `{"projectIds":["<id-proyek-terkait>"],"commit":"HEAD"}`. Gunakan array kosong untuk memeriksa sumber saja. Hilangkan `commit` atau isi `null` untuk folder kerja; selain `HEAD`, hanya ID Git heksadesimal 7–64 karakter yang diterima. Tautan diperiksa kembali pada setiap permintaan. Pilihan tidak sah menghasilkan 400, proyek tidak ditemukan 404, akses di luar cakupan 403.

`data.changes` berisi `kind` (`api`, `dto`, `topic`), `name`, `action`, `file`, `line`. `data.repositories[].findings[].change` adalah indeks berbasis nol ke `changes`. Setiap temuan memuat `status` (`code` atau `verified`), `references` dan bukti `test` bila ada. Status proyek `detected`, `noMatch` atau `unavailable` terpisah dari verifikasi tiap kontrak. Periksa `partial` pada laporan dan masing-masing proyek. Respons tidak memuat isi file, URL pemanggil, pesan kegagalan tes atau jalur absolut checkout.
