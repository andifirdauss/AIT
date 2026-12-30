# Rancangan: Status progres AIT di CLI

> **Satu format output.** `/progress` membuka kembali riwayat tanpa mengubah format percakapan. Lihat [panduan CLI](../03-integrasi-cli.md) dan [cara membaca progres](../04-penggunaan.md#membaca-output-di-cli).

## Masalah

Ketika Planner lama tidak mengirim teks, CLI bisa terlihat macet meskipun koneksi masih menerima ping. Menambahkan pesan berkala ke jawaban membuat riwayat percakapan sulit dibaca. Ping hanya menandakan koneksi masih hidup, bukan kemajuan pekerjaan.

## Cakupan

Patokannya **apakah AIT menjalankan thread untuk giliran itu**, bukan nama CLI atau provider yang sedang dipilih.

| Tempat menjalankan pekerjaan | Perilaku yang dituju |
|---|---|
| `aithread chat` interaktif | Panel langsung dan `/progress` di chat bawaan AIT. |
| omp atau OpenCode melalui proxy AIT, dengan adapter interaktif yang mendukungnya | Panel dan `/progress` langsung di CLI tersebut, tanpa perlu pindah ke `aithread chat`. |
| CLI dengan provider lain yang mendelegasikan pekerjaan ke AIT | Adapter mengikuti hanya thread yang benar-benar didelegasikan dan terhubung ke giliran itu. Pekerjaan agen sebelum atau sesudah delegasi tetap memakai tampilan CLI asal. |
| Thread AIT di CLI tanpa adapter yang kompatibel | Ringkasan teks sekali per tahap, bukan panel yang diperbarui di tempat. Jangan mengasumsikan CLI meneruskan perintah `/progress` ke proxy. |
| Percakapan biasa tanpa delegasi, atau permintaan yang hanya diteruskan AIT (*passthrough*) | Tidak ada tahap AIT. Jangan tampilkan panel, membuat riwayat semu, atau mengambil status thread lain dari proyek yang sama. |

Panel dan perintah interaktif tidak boleh mencemari keluaran `--json`, proses latar belakang, atau masukan model. Bila agen menjalankan AIT secara noninteraktif, adapter di CLI induk yang menampilkan progres.

## Tampilan yang dipilih: tahap ringkas dan linimasa redup

Gunakan satu format untuk semua pengguna. Contoh saat AIT sedang memperbaiki temuan verifikasi:

```text
AIT · eagleeye_be · dd0d9bab

✓  Planner      5 tugas · 2m54s
✓  Eksekusi     5/5 berhasil · 48s

   T1  ━━━━━━━━             MessagingExtensions.cs
   T2  ━━━━━━━              KanvasSnapshotPublisher.cs
   T3  ━━━                  KN2023_EagleEyeAPI.csproj
   T4  ━━━━                 KN2023_EagleEyeAPI.Tests.csproj
   T5  ━━━━━━━━━━━━━━━━━━━  KanvasSnapshotPublisherTests.cs

⠋  Verifikasi   Memperbaiki 2 temuan · 4m40s
   Putaran 1 · 1 tugas perbaikan
```

- Tampilkan identitas AIT, proyek, dan thread sekali. Hilangkan nomor tahap, emoji dekoratif, garis pohon, serta baris rencana terpisah. Jumlah tugas masuk ke ringkasan Planner.
- Tahap selesai cukup satu baris redup berisi hasil dan durasi. Sembunyikan tahap yang belum mulai. Tonjolkan hanya aktivitas utama yang sedang berjalan, dengan paling banyak satu baris detail. Jika Planner dan Executor berjalan bersamaan, ringkas aktivitas paralel di baris detail; jangan menandai Planner selesai sebelum waktunya.
- Pertahankan linimasa tugas saat verifikasi. Gunakan garis tipis redup, ID tugas, dan nama file. Pertahankan posisi waktu mulai relatif tiap tugas. Tambahkan bagian folder seperlunya hanya untuk nama yang sama. Di terminal sempit, pendekkan label dan skala garis agar tiap tugas tetap satu baris.
- Gunakan warna tema terminal: teks normal untuk tahap aktif, aksen kecil pada indikator aktif, kuning untuk tindakan pengguna, merah untuk kegagalan akhir. Status harus tetap jelas tanpa warna.
- Ringkas review, triase, dan perbaikan yang masih ditangani AIT. Jangan cetak model, token, perintah build panjang, atau rincian setiap percobaan. Laporkan temuan yang belum terselesaikan dan pemeriksaan gagal atau dilewati secara jujur di hasil akhir.
- Saat jawaban akhir siap, bersihkan panel sementara. Sisakan identitas, satu baris ringkasan teknis jika relevan (file berubah, hasil pemeriksaan, durasi total), dan jawaban akhir. Jangan hapus permintaan izin atau peringatan penting dari riwayat.

## Waktu kemunculan dan transisi

| Pemicu | Perubahan pada panel yang sama |
|---|---|
| ID thread tersedia | Tampilkan identitas sekali. Selama dua detik pertama cukup indikator kerja bawaan CLI. Jika jawaban sudah siap, lewati panel. |
| 2 detik sejak permintaan dimulai | Tampilkan tahap aktif, aktivitas yang diketahui, dan durasi tahap. Jangan menghitung ulang durasi dari saat panel muncul. |
| 5 detik sejak permintaan dimulai | Tambahkan maksimal satu baris detail bila ada data nyata. Ganti nama file terakhir dengan statistik saat lebih informatif. |
| Selama bekerja | Perbarui durasi lokal tiap detik. Gabungkan perubahan aktivitas kecil menjadi maksimal dua pembaruan per detik. Setelah panel muncul, pergantian tahap langsung terlihat; durasi tahap baru mulai dari waktu mulainya. |
| 30 detik tanpa aktivitas pekerjaan baru | Ganti baris detail dengan waktu sejak aktivitas terakhir dan ringkasan terakhir yang diketahui. Pulihkan detail biasa saat pekerjaan berlanjut. Ping dan animasi tidak mengatur ulang hitungan. Durasi panjang saja bukan alasan memberi peringatan. |
| Tugas pertama mulai | Munculkan linimasa. Tambahkan hanya tugas yang sudah mulai, redupkan yang selesai, dan pertahankan linimasa sampai jawaban siap. Tampilkan total tugas hanya bila sudah diketahui. |
| Verifikasi | Ganti isi tahap yang sama untuk build, review, test, triase, perbaikan, dan pemeriksaan ulang. Tampilkan jumlah temuan dan putaran, bukan log tiap percobaan. |
| Penyusunan jawaban | Ringkas hasil verifikasi dan tampilkan “Menyusun jawaban”, bukan nama node internal. Jangan hapus panel sebelum jawaban siap. |
| Selesai, gagal, atau dibatalkan | Hentikan pembaruan dan tutup panel. Pertahankan hasil nyata di transkrip, termasuk kegagalan yang tersisa. Linimasa bisa dibuka kembali lewat `/progress`. |

Permintaan izin dan perpindahan ke model cadangan tampil **segera**, tanpa menunggu ambang di atas. Hentikan spinner saat menunggu pengguna. Saat pekerjaan dilanjutkan, ikuti ID thread yang dikonfirmasi AIT. Tampilkan alasan perpindahan model secara singkat bila diketahui, bukan pesan HTTP mentah. Jika pemantau terputus, bedakan status terakhir yang diketahui dari kegagalan pekerjaan.

## `/progress` — lihat kembali progres

- Tangani sebagai perintah lokal di chat atau adapter, bukan prompt ke model. Buka riwayat thread AIT yang aktif untuk sesi ini, atau thread AIT terakhir di sesi yang sama jika sudah selesai. Jangan membuat thread baru, menjalankan ulang pekerjaan, atau menambah salinan laporan ke transkrip.
- Tampilkan identitas thread, urutan tahap beserta durasi, linimasa tugas, ringkasan verifikasi dan putaran perbaikan, status akhir, serta durasi total. Gunakan format yang sama dengan panel langsung. Durasi total berasal dari waktu mulai dan selesai thread, bukan penjumlahan tahap yang bisa tumpang tindih.
- Saat pekerjaan masih berlangsung, gunakan pemantau yang sama tanpa menggandakan langganan atau mereset timer. Tutup tampilan dengan `Esc` untuk kembali ke percakapan tanpa membatalkan pekerjaan. `/progress` bukan pemilih mode.
- Riwayat harus tetap dapat dibuka setelah panel hilang dan saat sesi dilanjutkan. Gunakan data waktu tahap dan tugas dari AIT, bukan isi layar atau potongan teks jawaban. Jika data lama tidak lengkap, tampilkan yang tersedia tanpa mengarang waktu. Bila sesi belum punya thread AIT, beri tahu pengguna secara singkat.

## Satu format, tanpa pemilih tampilan

- Hapus kedua pemilih di **Pengaturan → Output CLI**: **Tingkat detail** (`CliOutputDetail`) dan **Gaya tampilan** (`CliOutputStyle`). Jangan sediakan mode pengganti, pintasan ganti tampilan, atau pilihan per adapter. Hapus tab jika tidak ada pengaturan lain yang tersisa.
- Terapkan aturan yang sama di `ClientProgress`, laporan akhir, dan adapter. Hentikan penggunaan kedua nilai lama di pengaturan, API, dan ekspor/impor profil Setup. Konfigurasi lama tidak boleh mengubah format setelah pembaruan atau menggagalkan impor profil lain yang valid.
- `StreamProgressToClient` menentukan apakah progres dikirim, bukan bentuk tampilannya. Pertahankan fungsinya. Perbarui panduan penggunaan dan menu dalam kedua bahasa saat fitur diterapkan.

## Perilaku pemantau

- Pisahkan status sementara dari transkrip permanen. Adapter memperbarui satu panel di tempat tanpa mengirim potongan teks berulang atau kode ANSI ke jawaban.
- Tampilkan tahap yang dilaporkan AIT dan durasi tahap tersebut. Jangan menyimpulkan “menunggu model” dari status Planner saja: bisa masih antre, memanggil model, atau menjalankan tool. Jangan menganggap ping sebagai pergantian tahap.
- Ikuti thread milik permintaan aktif. Jangan memilih thread terbaru berdasarkan proyek, folder, atau potongan teks di percakapan.
- Kemampuan teknis CLI menentukan cara memperbarui progres, bukan pilihan desain. Jangan mencoba menimpa indikator `no data` bawaan omp.

## Urutan implementasi

0. **Format bersama.** Satukan aturan ringkasan tahap, linimasa, dan hasil akhir. Hapus cabang format lama beserta kontrol dan pengaturannya. Pastikan data yang sama menghasilkan isi yang sama meski pengaturan sebelumnya berbeda.
1. **Korelasi permintaan.** Gunakan `before_provider_request` di `integrations/adapters/omp.ts` untuk memberi identitas unik pada permintaan ke AIT. Hubungkan identitas itu dengan ID thread lengkap di proxy, termasuk saat melanjutkan thread. Tentukan kontrak pertukaran ID sebelum menulis adapter. Jangan kirim identitas ini ke model.
2. **Status thread.** Ikuti event SSE AIT untuk thread tersebut. Ambil status awal dan sinkronkan ulang setelah koneksi terputus, mengikuti pola `ThreadFollower` di `src/AIThread.UI/Hosting/Chat/`. Gunakan waktu mulai tahap yang diketahui; jika tidak tersedia, bedakan durasi pengamatan dari durasi tahap sebenarnya.
3. **Panel omp.** Verifikasi dukungan widget beberapa baris untuk menampilkan linimasa. Jangan mengasumsikan `ctx.ui.setStatus` cukup untuk seluruh panel. Perbarui durasi secara lokal, bukan lewat pesan server setiap detik. Bersihkan panel, timer, dan langganan saat selesai, gagal, dibatalkan, atau giliran berakhir. Abaikan event lama setelah giliran berganti. Kegagalan pemantau tidak boleh mengganggu jawaban.
4. **Riwayat dan `/progress`.** Petakan data tahap dan tugas yang sudah tersimpan. Lengkapi waktu yang belum tercatat agar riwayat bisa dibaca kembali tanpa merekam setiap detik. Kaitkan sesi dan giliran ke ID thread lengkap untuk jalur proxy maupun delegasi. Daftarkan perintah di adapter omp dan di `SlashCommands` untuk `aithread chat`; gunakan penyajian yang sama di keduanya.
5. **CLI lain.** Verifikasi dukungan panel dan perintah lokal di adapter TUI OpenCode (`integrations/adapters/opencode-tui.js`). Untuk CLI yang hanya bisa menambahkan teks, cetak ringkasan tiap tahap dan linimasa sekali, tanpa animasi, timer berulang, atau duplikasi di laporan akhir.

## Rencana pemasangan lokal — belum dijalankan

- [ ] **Build AIT.** Jalankan tes progres dan integrasi CLI, lalu buat build Windows dari sumber terbaru dengan `scripts/publish-exe.ps1 -OutputDir dist/local-stage`. Gunakan hasil build lokal, bukan paket npm yang sudah terbit.
- [ ] **Siapkan pemulihan.** Pastikan tidak ada thread aktif sebelum menghentikan AIT. Catat PID dan waktu mulai 9router di port `20128`. Cadangkan instalasi, konfigurasi, database sebelum migrasi, serta berkas adapter AIT untuk kedua CLI.
- [ ] **Perbarui AIT lokal.** Hentikan hanya AIT, pasang hasil build, lalu jalankan kembali tray. Pastikan API AIT di `127.0.0.1:5225` merespons dan migrasi berhasil. Jangan mengubah port, menghentikan, atau memulai ulang 9router.
- [ ] **Pasang ulang adapter omp** dari AIT yang baru terpasang: `aithread skill install omp`.
- [ ] **Pasang ulang adapter OpenCode** dari build yang sama: `aithread skill install opencode`. Pastikan OpenCode v2 terdeteksi untuk panel interaktif.
- [ ] **Uji setelah pemasangan.** Buka ulang kedua CLI. Pastikan satu panel tampil tanpa teks ganda, `/progress` membuka thread yang tepat saat berjalan dan setelah sesi dilanjutkan, serta `Esc` menutup riwayat tanpa membatalkan pekerjaan. Cek jalur proxy dan delegasi. Cocokkan kembali PID dan waktu mulai 9router.

Jika pembaruan gagal, pulihkan AIT dan adapter dari cadangan yang sama. Pulihkan database hanya jika diperlukan dan setelah memastikan tidak ada pekerjaan baru yang akan hilang. Rencana ini tidak mencakup commit, push, atau publikasi npm.

## Kriteria penerimaan

- Tahap panjang tetap terlihat tanpa menambah baris berkala di riwayat. Pergantian tahap mengubah status, bukan menambah indikator kedua.
- Dua sesi pada proyek yang sama tidak saling menampilkan status. Sambungan ulang tidak menggandakan indikator atau mengulang timer tahap yang sama.
- Permintaan izin tetap terbaca. Setelah giliran berakhir tidak ada status lama yang tertinggal, termasuk saat gagal atau dibatalkan.
- Jawaban tetap sampai bila pemantau tidak tersedia. Tidak ada progres ganda dari adapter dan teks proxy.
- Tidak ada pemilih detail atau gaya. Uji konfigurasi baru, kombinasi nilai lama, dan impor profil lama: untuk pekerjaan yang sama, isi dan urutan output konsisten.
- Uji terminal sempit, nama file panjang atau sama, eksekusi paralel, dan verifikasi berulang. Tidak ada baris tugas terpecah atau rincian perbaikan sementara yang membanjiri transkrip.

### Kasus waktu, riwayat, dan cakupan

- Uji jawaban sebelum 2 detik, transisi pada 2 dan 5 detik, 30 detik tanpa aktivitas meski ada ping, dan kembalinya aktivitas. Izin serta perpindahan model tidak tertunda.
- Uji `/progress` saat berjalan, setelah selesai, gagal, dibatalkan, saat sesi dilanjutkan, dan pada sesi kosong. Membuka atau menutupnya tidak mengirim pesan ke model, menjalankan pekerjaan, atau mengubah status thread.
- Uji proxy AIT, delegasi dari provider lain, dan giliran tanpa AIT di proyek yang sama. Tidak ada panel untuk giliran tanpa thread AIT, status lintas sesi, atau teks panel dalam keluaran terstruktur.
