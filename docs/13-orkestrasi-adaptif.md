# 13. Orkestrasi adaptif dan performa

Sejak AIT 1.32.0, satu perubahan tidak selalu membutuhkan satu panggilan model per file. AIT dapat menyiapkan konteks sebelum dibutuhkan, memakai kembali potongan kode yang masih valid, menggabungkan tugas kecil, dan mengerjakan transformasi C# tertentu secara lokal. Tujuannya menghindari pekerjaan berulang tanpa mengurangi izin, pemeriksaan, atau kemampuan rollback.

**Mulai dari sini:** jalankan beberapa pekerjaan biasa, lalu buka **Node → Benchmark → Rincian per model**. Biarkan optimasi slot di **Pantau saja** ketika mengambil baseline. Setelah itu, coba **Beri saran** atau ubah satu pengaturan pada satu waktu. Tidak ada persentase percepatan yang berlaku untuk semua proyek.

## Bagaimana AIT memilih jalur

- Pertanyaan penjelasan yang jelas memakai penyelidikan hanya baca, tanpa menjalankan perintah, tes, atau perubahan. Permintaan campuran seperti “jelaskan lalu ubah” memakai Planner biasa.
- Koreksi kecil pada satu file yang disebut jelas, termasuk ejaan label, bisa langsung dikerjakan dengan model perencana. Jika yang disebut satu method, Planner bisa menerima cuplikan method yang cocok secara unik dan memeriksa pemanggilnya. Perubahan lintas proyek atau berisiko tinggi menunggu rencana lengkap. Batch yang baru diketahui menyentuh SQL atau folder `Migrations` juga ditahan. Izin, backup, dan uji pemulihan untuk perubahan database tetap berlaku.
- Dalam sesi yang sama, AIT memeriksa ulang versi file, konfigurasi, branch, dan aturan penyamaran sebelum memakai kutipan lama. Hubungan antarfile adalah petunjuk untuk membaca ulang bagian yang terdampak, bukan bukti bahwa kode masih sama. Konteks sementara ini hanya di memori, maksimal 24 file per sesi, 16 sesi, kedaluwarsa setelah 15 menit tidak aktif.
- Di antara tugas siap, AIT mendahulukan rantai tersisa terpanjang, lalu yang membuka lebih banyak tugas berbeda, lalu urutan rencana. Dengan routing Adaptif atau optimasi slot Otomatis, estimasi waktu memakai sedikitnya 8 thread berhasil dan terverifikasi dengan proyek, konfigurasi, node, profil, dan aksi sebanding. Jika tidak cukup, AIT memakai panjang rantai. Tugas berjalan tidak dipindah.

### Pilihan teknis otomatis

Tambahkan `"smartQuestions": true` ke objek `.aithread/project.json` untuk mengaktifkannya (bawaan mati). Saat Planner boleh bertanya, AIT memeriksa contoh lokal untuk gaya nama helper, bentuk helper C# sederhana, atau library tes yang sudah digunakan. Untuk gaya tanpa konvensi jelas, dua pilihan bernomor yang sama di thread berbeda dapat diingat di `%LOCALAPPDATA%\AIThread\smart-questions`, terpisah per proyek, folder, ekstensi, dan jenis pilihan. Ini tidak menjawab pertanyaan bisnis, konflik sumber, atau permintaan izin.

### Membaca waktu di `/progress`

Buka `/progress` sesudah thread selesai. Bandingkan waktu respons model, tool, antrean, tugas aktif, dan verifikasi dengan waktu aktif, bukan waktu sejak prompt dikirim. Tahap bisa tumpang tindih; jangan jumlahkan persentasenya. Waktu review hanya mencakup sisa waktu tunggu setelah build. Baseline dan tes ulang terpisah tidak masuk persentase.

Pola proyek memakai maksimal 20 thread sebanding dari 30 hari terakhir. Sinyal berulang perlu sedikitnya dua kejadian dari minimal tiga thread terukur. Bacaan identik bisa dilayani cache. Build berulang tanpa perubahan hasil tulis AIT tidak berarti file di luar AIT pasti tetap sama. Rincian ini tidak ditambahkan ke percakapan.

## Satu thread dari awal sampai akhir

<ol class="docs-flow" role="list">
  <li><strong>Prompt proyek</strong><div>Persiapan lokal mencari kerangka dan referensi yang sudah dikenal tanpa menahan Planner.</div></li>
  <li><strong>Planner menyusun rencana</strong><div>Temuan Tools Node dan konteks yang masih valid membantu menetapkan kontrak, tugas, serta dependensi. Batch yang sudah pasti bisa dikirim lebih awal.</div></li>
  <li><strong>Scheduler menjalankan tugas siap</strong><div>Pakai transformasi lokal jika cocok. Jika tidak, Executor mengerjakan satu tugas atau kelompok kecil. Pemeriksaan dan jurnal tetap berlaku per file.</div></li>
  <li><strong>Verifikasi perubahan</strong><div>Jalankan build, review, dan tes sesuai konfigurasi. Jika gagal, jalankan putaran perbaikan sesuai anggaran.</div></li>
  <li><strong>Ringkasan dan Benchmark</strong><div>Laporkan hasil ke developer dan catat performa thread.</div></li>
</ol>

| Peran | Yang dikerjakan |
|---|---|
| **Planner** | Menyelidiki permintaan, menetapkan kontrak lintas file, dan menentukan tugas serta dependensinya. Meminta persetujuan developer ketika diperlukan. |
| **Tools Node** | Menjawab penyelidikan dengan tool yang didelegasikan. Mengembalikan temuan dan kutipan yang diizinkan, bukan mengerjakan perubahan. |
| **Executor** | Menerapkan instruksi pada target yang ditetapkan. Satu panggilan bisa melayani beberapa target, tetapi status, jurnal dan rollback tetap per file. |
| **Reviewer** | Menilai perubahan dan mengusulkan perbaikan. Pemeriksaan bersama bukan putusan terpisah untuk setiap file. |
| **Tester** | Menilai kegagalan unit test bila dikonfigurasi dan menjalankan skenario Auto Testing jika fitur itu aktif. |
| **Wrapper** | Merangkum hasil. Pada perubahan sederhana yang memenuhi syarat, AIT bisa merangkum langsung tanpa panggilan Wrapper. |
| **Context Keeper** | Memadatkan riwayat percakapan. Ini berbeda dari cache kutipan kode, yang mengecek apakah file masih sama. |

Untuk edit sederhana pada satu file sumber lokal yang disebutkan, AIT dapat memilih jalur **Langsung**: model Planner mengedit tanpa panggilan perencanaan terpisah. Permintaan yang hanya mengubah komentar atau `#region` C# dapat menggabungkan sampai sepuluh file kecil dalam satu panggilan. Tindak lanjut dokumentasi dapat memakai file yang benar-benar diedit oleh thread selesai sebelumnya pada sesi yang sama. Target tetap dibatasi ke proyek, dengan pemeriksaan, jurnal dan rollback biasa. Jika target atau maksud belum jelas, perubahan besar, atau tugas membutuhkan tool tambahan, AIT tetap memakai Planner.

Alur Planner memilih jalur **Cepat**, **Standar**, atau **Mendalam** berdasarkan file dan modul yang diketahui, lalu menilai ulang rencana. Jalur Cepat mengecilkan peta awal; jalur Mendalam mendorong investigasi per area. Jalur bukan pilihan manual dan tidak melewati verifikasi. Tugas independen dapat berjalan bersamaan; tugas turunan menunggu keberhasilan dependensinya. Ketika slot kosong, rantai dependensi terpanjang yang sudah diketahui didahulukan. Dengan **Eksekusi selama planning**, Planner dapat menyerahkan batch yang sudah pasti melalui `commit_tasks`.

## Inherited tools dan konteks bersama

Ada dua hal yang dibagikan: **kemampuan** dan **hasil baca**. Keduanya tidak mengubah izin.

1. **Kemampuan didelegasikan per tool.** Planner memilih Tools Node untuk tugas baca tertentu. Tools Node tidak bisa meminta persetujuan baru. Tanpa `read_file`, node tersebut tidak bisa menyertakan kutipan file melalui `report_findings`.
2. **Pencarian kecil tidak selalu perlu subagen.** `investigate` dengan `lookup` bisa menjalankan baca terbatas secara lokal bila tool itu sudah didelegasikan. Investigasi luas tetap memakai Tools Node. Pengaturan **Planner baca langsung** dan kuotanya tetap terpisah.
3. **Konteks dan bukti dibagikan seperlunya.** Executor mendapat permintaan developer, cuplikan ringkasan dan percakapan terbaru, referensi tugas, serta hasil dependensi yang berhasil. Planner pada giliran berikutnya dapat menerima kembali kutipan `read_file` yang masih cocok dengan isi file. Riwayat pencarian dan kesimpulan lama tidak dianggap bukti terkini. Kutipan dan percakapan lama tidak memberi izin tambahan.

Contoh: setelah membaca `src/OrderService.cs` baris 1–120, AIT bisa melayani permintaan 40–60 dari cache. Jika permintaan berikutnya 100–140, AIT bisa mengambil hanya 121–140 bila satu celah itu dapat digabung dengan aman. Jika masih ada beberapa celah, hasil terpotong, atau isi file berubah, AIT kembali membaca normal. Cache memeriksa isi file, sehingga *cache hit* tidak berarti tidak ada akses disk.

Cache berada di memori, bukan long memory. Pemakaian lintas thread hanya untuk sesi eksplisit dengan sumber, proyek, workspace dan konteks penyamaran yang sama. Perubahan file atau kebijakan secret membatalkan bukti terkait. File kredensial, target di luar proyek dan jalur yang tidak aman tidak diwariskan. Penggunaan kembali ini dinonaktifkan bila penyamaran mati atau ada pengecualian secret di daftar *bukan secret*. Lihat [Keamanan dan privasi](12-keamanan.md) untuk aturan akses.

## Sepuluh optimasi

### 1. Pembelajaran dari riwayat

AIT tidak melatih ulang model. AIT mencatat hasil pertama, koreksi, durasi, token, dan sinyal rollback yang layak diatribusikan. Profil berlaku untuk proyek dan konfigurasi Executor yang sebanding. Bahasa dan stack diperkirakan dari jenis file; kompleksitas dari panjang instruksi dan dependensi. Baca [pemilihan model](#pemilihan-model) sebelum menafsirkan rekomendasi.

### 2. Cache konteks

Pembacaan identik yang masih berjalan dapat dibagi. Potongan `read_file` yang lengkap dapat melayani subrentang atau melengkapi satu celah yang aman. Cache tidak bertahan setelah AIT dimulai ulang. Simpan aturan bisnis jangka panjang di [Memory](06-memory.md), bukan dengan mengandalkan cache ini.

### 3. Persiapan lokal saat planning

AIT mencoba menyiapkan kerangka dan kutipan dari sedikit file yang sudah dikenali. Jika kerangka di indeks masih sesuai isi file, hasil itu bisa dipakai ulang. Persiapan ini dibatasi, bisa dibatalkan, dan tidak mengubah file proyek, memulai pemindaian proyek baru, atau memanggil model.

### 4. Ukuran tugas dinamis

Planner dapat menandai dua atau tiga tugas kecil, siap dan independen dalam satu rencana sebagai satu kelompok. Target harus berbeda dan memenuhi batas ukuran serta akses. Satu respons dibagi kembali per tugas. Jika respons gabungan rusak, AIT kembali ke panggilan biasa. Jika hanya satu edit yang tidak bisa diterapkan, anggota lain yang valid tidak perlu diulang. Jangan menggabungkan tugas yang membutuhkan hasil tugas lain agar dapat mulai.

### 5. Transformasi deterministik

Untuk C#, beberapa perubahan bisa dibuat tanpa memanggil model Executor: menambah properti sederhana atau `using`, mengganti nama variabel lokal yang terikat dengan jelas, atau mengubah namespace tipe `file` yang memenuhi prasyarat. AIT mengecek deklarasi dan snapshot target; jika ambigu atau berubah, pekerjaan kembali ke Executor biasa. Transformasi tidak melewati jurnal, pengecekan izin, atau verifikasi. Ini bukan rename simbol publik lintas solusi.

### 6. Paralelisme adaptif dan tekanan antrean

**Maks paralel** membatasi pekerjaan satu thread. **Max paralel** pada node membatasi panggilan lintas thread. Model yang memakai mesin CLI yang sama juga berbagi slot prosesnya. Dalam mode Adaptif, tekanan seperti antrean panjang atau pembatasan provider dapat mengurangi penerimaan tugas baru; kapasitas naik bertahap ketika tugas kembali berhasil tanpa tekanan. Tugas yang sedang berjalan tidak dibatalkan. Memperbanyak kartu node tidak menambah kuota akun yang sama.

### 7. Pemulihan dengan strategi yang sesuai

| Gejala | Tindakan yang mungkin dilakukan AIT |
|---|---|
| `SEARCH` tidak cocok | Memakai versi target terbaru dan meminta potongan pencarian yang unik. |
| Model kekurangan konteks atau menolak ukuran input | Menambah referensi yang relevan atau mengecilkan konteks, sesuai penyebab. |
| Respons edit terpotong | Menahan blok yang lengkap di memori dan meminta sisanya hanya jika target belum berubah dan semua blok bisa divalidasi bersama. Jika tidak, meminta edit lengkap. |
| Kesalahan berulang atau respons dibatasi token | Bila ada percobaan tersisa, bisa memakai fallback Executor yang dikonfigurasi. AIT tidak memilih sembarang node. |

Strategi yang berhasil dapat diingat sementara tanpa menyimpan kode mentah. **Retry Executor** menangani satu tugas; **putaran perbaikan verifikasi** menangani hasil build, review atau tes setelah eksekusi. Mengatur retry ke `0` bukan cara mematikan pemeriksaan.

### 8. Verifikasi berdasarkan dampak

Jika katalog dan data pemanggilan mendukungnya, AIT mendahulukan tes target, lalu pemanggil dan endpoint terkait. Kontrak publik, konfigurasi, atau data graf yang belum lengkap dapat memperluas cakupan. Jika tidak ada tes terkait, hasilnya bukan otomatis lulus. AIT dapat menjadwalkan `npm test` yang cocok dengan suite proyek terdaftar lewat tahap tes bawaan, bukan meminta izin shell untuk perintah yang sama. Perintah lain atau dengan argumen berbeda tetap memakai aturan izin yang berlaku. Instruksi eksplisit seperti **jangan jalankan tes** melewati baseline, unit test dan Auto Testing untuk permintaan itu; tidak mematikan build atau review dan tidak mengubah pengaturan proyek. Lihat [alur unit test](07-cara-kerja.md#unit-test).

### 9. Replay, simulasi dan perbandingan langsung

**Replay** membaca jadwal dan keputusan yang tercatat. **Simulasi** menghitung ulang jadwal eksekusi dari durasi dan dependensi yang sama dengan 1–64 slot; tidak memanggil model. **Bandingkan langsung** terpisah: dengan persetujuan, dua Executor non-CLI menerima tugas dan snapshot awal yang disamarkan. UI mengirim satu tugas; API menerima 1–3. Hasilnya mengukur apakah edit bisa diterapkan di memori, bukan apakah solusi benar. Tidak ada penulisan proyek, build atau eksekusi kode. Lihat [referensi API Node](09-referensi-api.md#node).

### 10. Optimasi batas slot

| Mode **Optimasi slot di mesin ini** | Efek |
|---|---|
| **Pantau saja** (bawaan) | Mengumpulkan sinyal beban; tidak mengubah batas. |
| **Beri saran** | Menampilkan rekomendasi tanpa menerapkannya. |
| **Otomatis** | Memerlukan persetujuan. Menyesuaikan batas untuk eksekusi berikutnya, tanpa melampaui batas pengguna atau **Maks paralel**. |

Optimizer menilai beban setelah enam eksekusi yang tercatat pada batas yang relevan. Antrean atau pembatasan yang berulang dapat menurunkan batas. Hasil stabil dapat menaikkan batas satu langkah, dan penurunan kelulusan setelah perubahan otomatis dapat memulihkan batas sebelumnya. **Batalkan perubahan terakhir** tersedia di panel riwayat. Pengaturan ini berlaku untuk seluruh mesin, bukan satu proyek; tidak mengganti model, izin atau pemeriksaan wajib.

## Pemilihan model

Jalur Langsung dan permintaan dokumentasi memakai model Planner aktif untuk edit dengan konteks yang sama. Tugas lain tetap memakai pool Executor dan kebijakan berikut.

Di **Node**, **Kapasitas** memakai slot kosong dan prioritas; **Rekomendasi** mencatat kandidat tanpa mengubah pilihan; **Adaptif** memakai kandidat yang layak bila sehat dan ada slot. Jika tidak ada bukti yang cukup atau kandidat tidak siap, AIT kembali ke kapasitas. Mode pemilihan Executor ini berbeda dari mode **Optimasi slot** di Benchmark.

AIT membandingkan hingga 200 thread awal dalam 30 hari, dengan bobot sampel berkurang setengah setiap 14 hari. Untuk rekomendasi kualitas, perlu setidaknya delapan thread sebanding per model dan keunggulan yang meyakinkan: selisih minimal 15 poin persentase serta interval Wilson 90% yang tidak bertumpuk. Pemeriksaan yang berbeda tidak ditukar begitu saja. Koreksi atau rollback dapat menahan rekomendasi; rollback bersama bukan bukti bahwa satu model tertentu gagal. Jika kualitas sebanding dan pemeriksaannya bersih, frekuensi koreksi, durasi atau token dapat membedakan kandidat. Riwayat memberi petunjuk, bukan eksperimen yang menjamin model tertentu selalu lebih baik.

## Konfigurasi awal berdasarkan kebutuhan

Ini **titik awal**, bukan preset atau target kapasitas universal. Atur [batas thread](02-konfigurasi.md#proxy--orkestrasi) di **Pengaturan → Cara kerja → Batas eksekusi**, batas tiap node di **Node → Edit**, dan bandingkan thread sejenis setelah perubahan.

| Kebutuhan | Mulai dengan | Nilai yang diperiksa |
|---|---|---|
| **Balanced** | Pertahankan node aktif yang stabil. Gunakan **Kapasitas + Pantau saja** untuk baseline; lanjut ke **Adaptif + Beri saran** setelah riwayat terkumpul. | Waktu sampai jawaban, kelulusan pertama, token per tugas berhasil. |
| **Hemat biaya** | Pakai Executor yang cukup untuk perubahan rutin, delegasikan penyelidikan luas saja, dan beri Planner file atau simbol yang jelas. Hindari tes sintetis atau perbandingan langsung yang tidak perlu. | Total token dan koreksi; model lebih murah bisa lebih boros bila sering mengulang. |
| **Kecepatan maksimum** | Mulai dari batas yang stabil. Coba naik satu langkah setelah simulasi, hanya jika banyak tugas independen dan kapasitas backend masih tersedia. | Antrean node/CLI, pembatasan provider, selisih jadwal simulasi. |
| **Kualitas maksimum** | Pakai Planner dan Reviewer yang terbukti pada stack proyek. Pertahankan build, katalog unit test dan Auto Testing yang relevan. Atur fallback yang telah diuji. | Kelulusan pertama, regresi dan putaran perbaikan; jangan hanya menilai durasi. |

| Topologi | Penyesuaian |
|---|---|
| **Single model** | Model yang sama boleh dipakai di beberapa peran. Satu Executor cukup untuk mulai; duplikasi model tidak memberi bukti pembanding atau kuota tambahan. |
| **Multi model** | Uji dua Executor aktif yang berbeda pada pekerjaan sejenis. Lihat kolom hasil pemeriksaan dan jumlah sampel sebelum mengikuti saran. Gunakan grup node bila ingin membandingkan kombinasi peran. |
| **CLI backend** | Sisakan kapasitas untuk Planner agar Executor tidak memenuhi semua proses. Naikkan batas hanya jika antrean CLI tetap rendah. Perbandingan langsung di Benchmark tidak menerima `cli:`. Lihat [CLI sebagai mesin model](03-integrasi-cli.md#cli-resmi-sebagai-mesin-model-tanpa-9router). |

## Contoh sebelum dan sesudah

Permintaan: “Tambahkan `CustomerType` ke DTO, tampilkan di daftar pelanggan, dan perbarui tes API serta dokumentasi.” Kontrak mengunci nama dan tipe field. UI dan tes harus menunggu kontrak dan implementasi yang dipakai. Dokumen yang hanya membutuhkan kontrak bisa berjalan lebih awal.

| Bagian | Eksekusi biasa | Dengan orkestrasi adaptif |
|---|---|---|
| DTO | Executor menghasilkan patch. | Properti C# sederhana bisa disisipkan lokal bila deklarasi dan snapshot cocok. |
| Service dan API | Panggilan terpisah. | Tetap terpisah jika service harus selesai sebelum API. AIT tidak memaksa penggabungan. |
| Dokumentasi dan perubahan kecil lain | Masing-masing perlu satu respons. | Bisa satu panggilan jika kedua tugas sudah siap, independen dan targetnya kecil. |
| Verifikasi | Mengikuti pemeriksaan proyek. | Tes yang langsung terkait didahulukan; perubahan kontrak dapat memperluas pengujian. |

Contoh ini menunjukkan peluang, bukan jumlah panggilan yang dijamin. Kontrak, dependensi, ukuran file dan hasil pemeriksaan menentukan jalur yang benar pada thread nyata.

## Membaca Benchmark

Untuk membandingkan AIT lewat OMP dengan OMP langsung pada fixture, prompt dan tes penerimaan yang sama, gunakan [benchmark berpasangan AIT–OMP](benchmark-ait-omp.md). Mode live bersifat opt-in.

1. Buka **Node → Benchmark**. Pilih thread selesai yang punya rencana dan rincian waktu Planner. Riwayat Planner memuat paling banyak sepuluh thread terbaru yang memenuhi syarat.
2. Buka **Rincian per model**. Pisahkan waktu sebelum Planner, waktu model, waktu tool termasuk Tools Node, dan antrean. Metrik menunjukkan percobaan awal sampai jawaban, bukan retry manual atau pekerjaan katalog di latar.
3. Gunakan **Putar ulang & simulasi** untuk melihat fase satu tugas: tunggu slot siap, antrean node, antrean proses CLI bila ada, respons model, dan penerapan. Riwayat lama mungkin tidak memiliki rincian fase. Jangan menjumlahkan antrean paralel untuk menebak waktu total.
4. Bandingkan **lolos pertama**, **putaran perbaikan**, dan **token per tugas berhasil** bersama waktu. Hasil tanpa pemeriksaan yang meyakinkan bukan gagal dan bukan lulus. Karakter konteks yang dipakai ulang bukan token yang dihemat; token tercatat juga bukan tagihan.
5. Untuk **Perbandingan perubahan setara**, gunakan proyek uji dan commit Git bersih yang sama, pengaturan pemeriksaan yang sama, serta prompt dan konteks setara. Ubah satu pengaturan. Laporan bisa tidak memasangkan dua run bila brief, memory, gambar, atau pemeriksaannya berbeda.

**Mulai tugas pertama** menunjukkan apakah persiapan dan planning menahan eksekusi. **Jalur kritis tugas** memperkirakan rantai dependensi terlama dari durasi tugas, bukan durasi seluruh thread. **Waktu slot menganggur** dijumlahkan antar-slot, sehingga dapat melebihi waktu dinding.

Contoh simulasi, **bukan hasil produksi**: dua tugas independen memerlukan 1,0 dan 1,1 detik. Dengan satu slot, perkiraan eksekusi keduanya 2,1 detik; dengan dua slot, 1,1 detik. Jika tugas kedua menunggu hasil tugas pertama, slot tambahan tidak mengubah rantainya. Simulasi memakai durasi lama dan tidak memprediksi kuota, kontensi, perubahan model atau durasi seluruh thread. **Jalankan tes sintetis** berbeda: tombol itu benar-benar memanggil model.

## Troubleshooting dan FAQ

| Yang terlihat | Cek dan lakukan |
|---|---|
| **Tidak ada metrik workflow atau replay tidak tersedia** | Pastikan thread memenuhi syarat dan sudah selesai. Thread lama mungkin hanya punya waktu Planner. Replay lama membutuhkan waktu dan dependensi yang cukup untuk direkonstruksi; jalankan satu tugas kecil yang bisa diverifikasi untuk menghasilkan rekaman baru. |
| **Antrean tinggi, waktu model rendah** | Jika antrean node tinggi, cek batas node dan thread lain yang memakai node itu. Jika antrean CLI tinggi, cek kapasitas proses bersama, bukan sekadar jumlah node. Kurangi tekanan sebelum menambah paralelisme. |
| **Jalur kritis panjang, slot menganggur** | Lihat `dependsOn`. Jika pekerjaan berikutnya wajib menunggu kontrak atau perubahan file, lebih banyak slot tidak membantu. Jangan hapus dependensi yang memang diperlukan. |
| **Mode Adaptif tidak memilih model yang disarankan** | Periksa log thread, kesehatan dan slot model. Profil bisa berbeda dari ringkasan umum, atau bukti belum sebanding. Dua node dengan model yang sama bukan pembanding independen. |
| **Cache tidak dipakai pada instruksi lanjutan** | Gunakan sesi dan project yang sama. Perubahan file, pergantian root, kebijakan secret, atau cache kedaluwarsa memicu pembacaan baru. Jangan melemahkan penyamaran demi cache hit. |
| **Banyak koreksi atau putaran perbaikan** | Buka detail tugas dan hasil tes. Perjelas target, kontrak dan batas perubahan. Jika model berulang kali menghasilkan patch tak valid, cek anggaran retry dan fallback yang dikonfigurasi. |
| **Tes relevan tidak cukup, atau cakupan mendadak melebar** | Periksa target file/simbol di katalog dan data pemanggil. Perubahan kontrak atau bukti yang belum lengkap dapat memperluas cakupan. Jangan menganggap tes tak terkait sebagai bukti lulus. |
| **Bandingkan langsung tidak tersedia** | Dibutuhkan dua Executor non-CLI yang aktif, thread proyek selesai dengan snapshot yang aman, penyamaran aktif, dan persetujuan penggunaan kuota. Hasil patch yang dapat diterapkan bukan pengganti build atau tes. |

**Apakah fitur ini selalu lebih cepat atau murah?** Tidak. Perubahan yang berurutan, suite berat, file yang sering berubah, atau provider dengan satu slot bisa mendominasi waktu. Ukur sebelum dan sesudah pada pekerjaan yang setara.

**Apakah optimasi bisa mengubah hak akses atau codebase sendiri?** Tidak menambah izin. Transformasi dan eksekusi tetap mengikuti rencana, batas workspace, jurnal dan [rollback](04-penggunaan.md#membatalkan-perubahan-file-rollback). Optimasi otomatis hanya menyesuaikan batas slot.

**Kapan sebaiknya memakai Auto?** Setelah saran konsisten pada pekerjaan nyata. Tentukan batas yang masuk akal, periksa riwayat setelah perubahan, dan kembali ke **Beri saran** atau batalkan perubahan bila kelulusan turun.
