# 5. Panduan menu

## Basic dan Advance

Instalasi baru membuka **Basic**. Pilih bahasa, lanjutkan dari halaman sambutan, lalu pilih cara kerja. Pilihan bahasa berlaku untuk AIT. Tampilan dan langkah terakhir diingat di browser ini.

- **Aplikasi desktop**: empat kartu untuk nama dan privasi, proyek, memori, serta aplikasi. Pilih Claude Desktop, Codex, Cursor, atau file proyek. Tidak perlu masuk lagi melalui 9router. Gunakan hanya konektor yang diizinkan kantor.
- **Terminal**: enam kartu. Setelah tiga langkah pertama, masuk sendiri ke penyedia AI di 9router, pilih model dan hubungkan CLI. Periksa apakah izin berlaku untuk satu proyek atau semua proyek.
- **Memori**: instalasi standar memakai komputer ini. Pengaturan khusus tidak diganti otomatis. Memilih penyimpanan lokal saat sudah ada penyimpanan tim berlaku untuk semua proyek dan menghentikan sinkronisasi tim. Periksa peringatan penyalinan sebelum melanjutkan.

Klik kartu untuk mengeditnya atau **Lanjutkan** untuk membuka langkah yang belum selesai. **Buka dasbor** menampilkan aktivitas proyek, termasuk tugas yang berjalan, selesai, gagal atau menunggu masukan. Untuk aplikasi desktop, AIT menampilkan perubahan dan laporan yang perlu Anda tinjau. Perubahan file bukan bukti bahwa AI selesai bekerja. Gunakan **Ubah penyiapan** untuk mengganti pilihan. Mengganti tampilan atau cara kerja tidak mencabut izin aplikasi.

Pilih **Advance** untuk membuka dasbor lengkap. Dari sidebar, pilih **Beralih ke Basic**. Tautan langsung `/Basic` dan `/Advance` juga menyimpan pilihan. Instalasi yang sudah mengakui pemberitahuan privasi lama tetap membuka Advance sampai Anda beralih.

Di sidebar Advance, titik biru menandai menu yang sedang bekerja. Titik berdetak sebentar, lalu tetap terlihat sampai proses selesai. Contohnya pemindaian memori dan integrasi proyek, panggilan node, serta impor skill. Titik **Log & diagnostik** muncul sebentar ketika ada log aktivitas baru. Jika pengaturan perangkat mengurangi gerakan, titik tidak beranimasi.

Pilih **Aktivitas** di sebelah logo AIT untuk melihat proses berjalan, menu terkait, durasi, dan proses yang berakhir dalam satu menit terakhir tanpa pindah halaman. Angka pada tombol menghitung proses, bukan menu. Proses yang berakhir belum tentu berhasil. Entri log atau insiden baru hanya memberi tanda singkat, tidak masuk hitungan atau riwayat. Riwayat hilang saat AIT dimulai ulang.

## Tugas Saya

Buka **Tugas Saya** dari dasbor Basic atau menu Advance. Ketik atau tempel pesan di kotak chat, lalu tekan **Kirim**. Setiap pesan menjadi satu tugas lokal, tanpa model AI atau VPN. **Shift+Enter** membuat baris baru. Tempel gambar atau file pada posisi kursor; jika clipboard tidak membawa file, seret file atau pilih **Lampirkan**. Menghapus penandanya melepas file. PNG, JPEG, GIF, dan WebP bisa dipratinjau. Batas: 10 lampiran, 25 MiB per file, dan 50 MiB per tugas.

Basic menampilkan daftar ringkas dan aksi tandai selesai/buka kembali. Advance menyediakan pencarian, filter status, repositori dan proyek, serta pengeditan pengelompokan, catatan lanjut, dan tautan sumber. Aplikasi yang terdaftar terpisah di repo yang sama tetap bisa dipilih terpisah. Tugas boleh hanya terkait repo atau belum dikelompokkan. **Ekspor (ZIP)** menyertakan pesan dan lampiran untuk cadangan. Tugas tidak ikut ke memori tim.

**Analisis otomatis dengan AI** mati secara bawaan. Jika diaktifkan, AIT menyimpan tugas dulu lalu mengirim teks yang telah melewati penyamaran rahasia ke model yang dikonfigurasi. AI menyarankan judul, tenggat, dan pengelompokan; tidak membaca repo atau mengubah data tugas langsung. Lampiran hanya dikirim saat dipilih di **Analisis catatan**. Format analisis: PNG/JPEG/GIF/WebP sampai 6 MiB atau `.txt`, `.log`, `.md`, `.csv`, `.json` UTF-8 sampai 32 KiB. Isi gambar tidak disamarkan. Jika AI gagal atau tidak tersedia, tugas tetap tersimpan.

Isi **Catatan tindak lanjut**, klik **Simpan informasi**, lalu pilih **Analisis ulang dengan catatan tambahan**. AIT memakai catatan asli dan tambahan tersimpan setelah penyamaran rahasia. Hasil baru tetap berupa saran; analisis ulang tidak membuat thread kerja baru atau mengubah thread yang sudah ada.

Di **Advance**, pilih proyek lalu konfirmasi **Kerjakan dengan AIT**. Thread dimulai dari catatan asli tanpa lampiran. Pantau tahap pekerjaan di percakapan, jawab pertanyaan Planner, dan periksa target sebelum memberi atau menolak izin. **Hentikan** tidak membatalkan perubahan file yang sudah dibuat. **Ulangi yang gagal** hanya menjalankan tugas yang belum berhasil dari rencana tersimpan. Klik referensi `file:baris` untuk pratinjau, **Lihat perubahan** untuk membandingkan isi file atau **Lihat Hasil** untuk detail thread. Tombol hijau atau klik ganda bilah judul beralih ke layar penuh; Esc mengembalikan ukuran.

**Balas ke AIT** memulai giliran berikutnya dalam percakapan yang sama. Tempel, seret, atau pilih file, lalu tekan **Kirim** untuk meninjau. Hanya **Ya, lanjutkan** yang mengirim balasan dan lampiran baru ke AI. Maksimal 10 file per balasan: hingga 6 gambar PNG/JPEG/GIF/WebP (6 MiB per gambar), serta teks UTF-8 (32 KiB per file, total 64 KiB) seperti `.txt`, `.log`, `.md`, `.csv`, `.json`, `.sql` atau kode sumber. Isi gambar tidak disamarkan. Browser menyimpan draf beserta file dan tahap konfirmasi sampai dikirim atau dikosongkan. Draf tidak ikut ekspor ZIP.

Status tetap manual secara bawaan. Pilih **Otomatis mengikuti thread** agar tugas mengikuti thread terbaru meski dialog ditutup: pekerjaan aktif menjadi **Sedang dikerjakan**; permintaan jawaban atau izin, kegagalan, dan pembatalan menjadi **Menunggu**; keberhasilan menjadi **Selesai**; rollback menjadi **Baru**. Memilih status manual menghentikan sinkronisasi. Untuk catat dan pengingat lewat terminal, lihat [Integrasi CLI](03-integrasi-cli.md#tugas-saya-di-terminal).

### Cadangan file hasil AIT

Di detail thread atau balasan **Tugas Saya**, buka **Cadangan file hasil AIT** lalu unduh versi yang diinginkan. AIT menyalin file saat menulisnya, termasuk SQL, Markdown, dan lembar skenario Excel, tanpa bergantung pada Git. Versi tetap tersedia setelah file diubah, dihapus, atau di-rollback. Unduhan tidak menimpa proyek.

Cadangan hanya untuk hasil yang ditulis setelah fitur ini terpasang. Untuk generator lewat `run_command`, Planner harus menyebut file hasil dan perintah harus berhasil; hanya keluaran baru atau berubah yang dicadangkan. File yang sekadar disebut di chat, blok kode tanpa file, serta keluaran proses lain yang tidak dideklarasikan tidak diambil. AIT melewati file kredensial, tautan, dan lokasi yang tidak diizinkan.

Arsip disimpan dengan proteksi data lokal di `%LOCALAPPDATA%\AIThread\thread-artifacts`, tanpa kedaluwarsa otomatis. Simpan kunci proteksi Windows; ini bukan cadangan di perangkat lain. AIT menyisakan 512 MiB ruang bebas. Bila pencadangan gagal, periksa log aktivitas dan salin hasil secara manual. Unduhan berisi file asli, bukan teks yang disamarkan.

## Navigasi Advance

**Dasbor**, **Tugas Saya**, **Proyek**, dan **Memori** selalu berada di **Ruang kerja**. **Konfigurasi** dan **Bantuan**
bisa dilipat tanpa mengubah urutan menu; grup halaman yang sedang dibuka tampil terbuka. Browser mengingat pilihan
buka atau lipat. Penanda penyiapan tertunda dan insiden tetap terlihat saat grupnya tertutup. Klik **Memori**,
**Pengaturan**, atau **Log & diagnostik** untuk membuka pilihan bagiannya di sidebar.
Link `/Setting#telegram`, `/Memory#bisnis`, dsb. tetap membuka bagiannya. Pill di kiri bawah sidebar menunjukkan status 9router; tombol *Ganti tema* beralih
antara mode gelap dan terang, dan kotak bahasa beralih antara Bahasa Indonesia dan English
([Bahasa tampilan](02-konfigurasi.md#bahasa-tampilan)).

**Cari di daftar pilihan.** Buka dropdown lalu ketik nama pilihan atau kelompoknya. Gunakan ↑/↓ dan Enter untuk
memilih, atau Esc untuk menutup tanpa mengubah pilihan. Saat dropdown mendapat fokus, langsung mengetik juga membuka pencarian.

**Tombol jendela.** Semua jendela, dialog, panel log, dan blok kode memakai tiga tombol gaya macOS di kiri title
bar (simbolnya muncul saat kursor di atasnya):

| Tombol | Dialog | Panel log | Blok kode (output, diff, build, pratinjau config) |
|---|---|---|---|
| 🔴 merah | tutup | kosongkan tampilan log (log baru tetap masuk) | nonaktif (abu-abu) |
| 🟡 kuning | kecilkan ke bawah layar; halaman di belakang bisa dipakai, klik judulnya untuk membuka lagi | lipat / buka | lipat / buka |
| 🟢 hijau | layar penuh | layar penuh | layar penuh |

Double-click title bar = layar penuh; Esc keluar dari layar penuh. Status lipat panel log diingat browser. Banner dan
notifikasi hanya punya tombol merah.

**Penyiapan belum selesai.** Dasbor menampilkan langkah yang tersisa dan **Lanjutkan setup** di ringkasan kesiapan.
Di halaman lain selain [Penyiapan](#penyiapan), banner bisa ditutup sampai ada langkah lain yang tertunda.
Tautan **Penyiapan** di sidebar menunjukkan progres, misalnya `2/4`.

**Panduan memulai.** Popup bergambar berisi 9 langkah: mengenal AIT, memasang AIT, menyiapkan 9router, koneksi 9router,
model per peran, Project, CLI, mulai bekerja, dan selesai. Geser, klik titik, atau pakai tombol panah ← → untuk berpindah
langkah; tombol *Kerjakan di Penyiapan* membuka langkah yang sama di halaman Penyiapan. Buka lewat menu *Panduan memulai* di
grup *Bantuan* sidebar (melanjutkan dari langkah terakhir yang dilihat) atau *Panduan bergambar* di halaman Penyiapan.

**Catatan rilis.** Banner di atas halaman merangkum rilis terbaru. Pilih *Lihat semua versi* atau buka *Bantuan → Catatan rilis*, termasuk setelah banner ditutup. Buka satu versi untuk melihat perbandingan *Sebelum / Sesudah*, cara mencoba, dan tautan panduan yang terkait.

## Dasbor

**Kesiapan AIT** tampil di atas pencarian dan **Thread terbaru**. Pilih **Catat tugas** untuk membuka Tugas Saya
langsung di kotak catatan, tanpa memilih proyek atau menjalankan thread. Analisis otomatis tetap mengikuti pengaturan
Tugas Saya. Jika setup tertunda, **Lanjutkan setup** menjadi tindakan utama; **Catat tugas** tetap tersedia.
Gangguan yang diketahui dan **Cek ulang 9router** muncul di ringkasan, tanpa membuka rincian teknis.

Di bawah **Thread terbaru**, buka **Status layanan** untuk melihat kartu berikut.

| Kartu | Isi |
|---|---|
| 9router | Online/Offline, latency, jumlah model & combo, status API key. Tombol *Cek ulang 9router* memaksa pengecekan. |
| Short memory | Terhubung atau tidak, jumlah short memory aktif, dan store yang dipakai (menu Pengaturan → Penyimpanan memory). |
| Database | Terhubung atau tidak, jumlah long memory dan thread. |
| Pipeline node | Siap / belum lengkap, beserta catatannya. |

**Statistik & token**: thread hari ini (dan total), thread yang sedang berjalan, success rate 100 thread terakhir,
rata-rata speedup paralel, token hari ini (planner + executor + wrapper), jumlah project dan memory.

**Thread terbaru**: 25 thread terakhir. ID singkat, proyek, cuplikan prompt, dan status tetap terlihat pada layar sempit.
Buka detail lewat tautan ID (Tab lalu Enter) atau klik baris. Waktu dan sumber pindah ke bawah cuplikan pada layar sempit;
metrik seperti speedup dan total token tetap tersedia di **Waktu & token** pada detail thread. Pencarian mencakup ID
(lengkap atau awalan), prompt, dan nama proyek di semua thread (maks. 100 hasil). Project → Detail memakai tabel yang sama.

Pada layar sempit, buka **Menu** di sebelah logo AIT untuk membuka navigasi, tema, dan pilihan bahasa. Tekan Esc
untuk menutup menu dan mengembalikan fokus ke tombol **Menu**.

**Log langsung** mulai terlipat; buka dengan tombol kuning. Dasbor mengingat pilihan itu di browser. Log terbaru di atas.
Filter level (*Info+* default, *Semua (debug)*, *Warning+*, *Error*) dan
tombol *Jeda*. Log debug berisi panggilan tool planner dan request passthrough.

## AIT Knowledge Hub

Aktifkan **Knowledge Hub** pada kartu aplikasi di **CLI / Desktop AI** (`/Cli`). Konektor lokal memakai identitas proyek dan disiapkan untuk proyek lokal yang sekarang atau nanti terdaftar. Pengaturan konteks, diagnostik, serta tinjauan laporan tetap di **Knowledge Hub** (`/Hub`). Tidak perlu mengalihkan model atau prompt ke AIT.

Koneksi lama per proyek tidak diperluas otomatis. Gunakan menu Knowledge Hub untuk mengakhiri cakupan lama, lalu pilih klien dari kartu integrasi. Menonaktifkan Knowledge Hub tidak mematikan Database Hub atau proxy AIT.

- **Cursor**: AIT menambahkan konektor MCP lokal, aturan proyek dan hook `beforeSubmitPrompt`. Muat ulang jendela dan setujui izin yang diperbolehkan kantor. Hook memberi tahu AIT ketika prompt akan dikirim, tanpa meneruskan teks, dan tidak memblokir pengiriman jika AIT gagal dihubungi.
- **Claude Desktop**: AIT menambahkan konektor MCP lokal per proyek pada konfigurasi pengguna. Keluar sepenuhnya dan buka lagi aplikasinya. Periksa nama proyek sebelum memberi izin. AIT baru mengetahui aktivitas saat klien meminta konteks, bukan setiap kali Anda mengetik. Klien dan kebijakan organisasi menentukan apakah alat boleh dipanggil. Jika instalasi, port atau izin berubah, simpan pilihan lagi.
- **Codex**: AIT menambahkan konektor MCP di `.codex/config.toml` milik proyek, tanpa mengganti akun atau penyedia AI. Mulai ulang Codex Desktop, buka proyek lokal tepercaya dan periksa `/mcp`. Konfigurasi juga dapat digunakan klien Codex lain di proyek itu. Jika file sudah dilacak Git atau tidak aman diubah, AIT tidak menimpanya.
- **Antigravity Desktop**: AIT menambahkan konektor MCP ke `.agents/mcp_config.json` setiap proyek yang memenuhi syarat, bukan ke profil pengguna. Buka kembali proyek dan periksa MCP di aplikasi. [Restricted Mode](https://antigravity.google/docs/workspace-trust) memblokir MCP proyek yang belum dipercaya. Antigravity IDE dan CLI juga dapat membaca konfigurasi proyek ini. AIT tidak memasang konektor pada file yang dilacak Git atau lewat tautan.
- **Notifikasi web dan Windows**: AIT yang sedang berjalan memantau nama file sumber dan perubahan HEAD lokal, termasuk setelah restart. Perubahan file pertama memicu pemberitahuan bila belum ada sinyal aktivitas; notifikasi beruntun digabung selama dua menit. Edit manual, checkout dan tool lain juga dapat memicu deteksi; ini bukan bukti siapa yang mengedit. Notifikasi Windows memerlukan AIT di tray dan izin notifikasi Windows.
- **Tanpa MCP (opsional)**: aktifkan jembatan file hanya jika diizinkan. File konteks lokal `.aithread/context/CONTEXT.md` berisi cuplikan memori, wiki, peta kode dan perubahan tertunda. Arahkan AI untuk membaca file ini dan menulis laporan baru `.aithread/inbox/<nama-unik>.json` sesuai `.aithread/context/report.schema.json`. AIT memproses inbox saat ada perubahan dan berkala sekitar tiga menit. JSON yang diterima masuk antrean lokal dan file asal dihapus; file bermasalah dipertahankan. Jika akses folder juga dilarang, gunakan pratinjau dan salin konteks lalu tempel laporan JSON di halaman Hub.

Contoh laporan: `{"module":"Orders","summary":"Batasi pembatalan setelah persetujuan","files":["Order.cs"],"tests":"UT-0042"}`. Laporan hanya menjadi memori proyek setelah Anda memilih **Setujui**. `business: true` mengusulkan halaman wiki baru, bukan menimpa halaman lama. `changeId` menautkan daftar file yang sama dari antrean. Bukti Git memeriksa nama file pada perubahan lokal atau commit yang terjangkau dari HEAD, bukan kebenaran aturan bisnis. Hanya daftar nomor `UT-…` dipisahkan koma dengan hasil lulus dan hash input cocok di katalog yang dapat diverifikasi. Teks tes lainnya hanya laporan. **Tolak** tidak mengubah memori.

Hanya izinkan AI yang disetujui organisasi: konteks dapat diteruskan ke penyedia model. AIT tidak membaca riwayat chat atau sesi login. Berkas lokal tidak terenkripsi; jangan commit. Pada repo Git, AIT menambahkan pengecualian lokal dan menahan ekspor bila berkas konteks tidak diabaikan Git. **Nonaktifkan Hub** menghentikan akses dan pemantauan, serta melepas konfigurasi dan ekspor yang masih dikelola AIT. Periksa file yang sudah diedit sendiri. Laporan lokal tersimpan di `%LOCALAPPDATA%\AIThread\knowledge-hub`.

### Aktivitas dan laporan Hub

Atur persiapan konteks otomatis dan anggaran secara global. Anggaran aplikasi desktop adalah perkiraan (empat karakter per token, 256–12.000 token). File dibatasi terpisah, 1.024–120.000 karakter. Pemilih proyek hanya menentukan konteks, aktivitas, dan laporan yang ditampilkan atau ditinjau; bukan pemberian izin. Konteks dan laporan tetap terisolasi per proyek. Status **Dikonfigurasi** berarti pengaturan terpasang. Waktu permintaan konteks menunjukkan kapan aplikasi mengambil konteks, bukan sekadar memeriksa identitas.

Cocokkan laporan, file, dan commit di ringkasan sesi dan lini masa. Bila setelah dua menit perubahan belum dilaporkan, AIT bisa mengingatkan sekali pada pemeriksaan berkala berikutnya. Perubahan file tidak membuktikan siapa yang mengeditnya. Periksa proyek dan bukti sebelum menyetujui laporan di kotak masuk lintas proyek.

## Penyiapan

Semua langkah awal di satu halaman (`/Setup`), jadi tidak perlu berpindah antara Pengaturan, Node, Project, dan CLI. Status
tiap langkah dihitung dari kondisi AIT saat itu (bukan disimpan), sehingga halaman ini juga dipakai untuk memeriksa ulang:
*Cek ulang* memeriksa semuanya, dan halaman memeriksa lagi sendiri saat Anda kembali dari tab lain (mis. dashboard 9router).
Langkah wajib pertama yang belum selesai terbuka otomatis; begitu selesai, langkah itu dilipat dan langkah berikutnya dibuka.

Tabel berikut untuk orkestrasi penuh. Untuk AI desktop tanpa CLI, buka [AIT Knowledge Hub](/Hub).

| # | Langkah | Wajib | Selesai bila | Yang bisa dikerjakan di tempat |
|---|---|---|---|---|
| 1 | Database & short memory | Ya | database utama dan short memory terhubung | — (disiapkan otomatis saat start; tautan ke Instalasi/Troubleshooting) |
| 2 | Hubungkan 9router | Ya | 9router online, API key diterima (atau tidak diwajibkan), dan minimal satu model tersedia | *Jalankan 9router*, tautan ke dashboard 9router, Base URL + API key → **Test & simpan** (hanya disimpan bila koneksi dan key-nya benar) |
| 3 | Pilih model untuk tiap peran | Ya | pipeline siap (Planner, Executor, Wrapper aktif) | pilih **model kuat** dan **model murah** → **Buat node & uji** |
| 4 | Daftarkan project | Tidak | minimal satu project terdaftar | path manual, *Telusuri…* (penelusur yang sama dengan menu Proyek) |
| 5 | Arahkan CLI coding ke AIT | Ya | minimal satu CLI diarahkan ke AIT, global atau per project | switch **global** tiap CLI; per project lewat menu CLI |
| 6 | Memory bersama tim | Tidak | Long atau Business memory memakai database eksternal | *Import profil tim*, tautan ke Pengaturan → Penyimpanan memory |

**Model (preset pipeline).** Dua pilihan model menggantikan pengisian node satu per satu. Pilihan awal ditebak dari nama model
(mis. `opus`/`fable` sebagai model kuat, `haiku`/`flash` dari provider yang sama sebagai model murah) dan bisa diganti.

| Node | Model | Default | Keterangan |
|---|---|---|---|
| `AIT Planner` | kuat | selalu | temperature 0.2, 16.384 token, 2 paralel |
| `AIT Executor` | murah | selalu | 0.1, 8.192 token, 6 paralel |
| `AIT Wrapper` | murah | selalu | 0.3, 4.096 token, 4 paralel |
| `AIT Tools Node` | murah | dicentang | planner mendelegasikan `read_file`, `search_text`, `find_references` ke node ini |
| `AIT Context Keeper` | murah | dicentang | meringkas percakapan CLI |
| `AIT Reviewer` | kuat | tidak dicentang | memeriksa hasil executor |
| `AIT Tester` | kuat | tidak dicentang | menilai unit test yang gagal setelah perubahan ([triase](07-cara-kerja.md#setelah-build)) dan menjalankan [Auto Testing](02-konfigurasi.md#auto-testing-node-tester); temperature 0.1, 4.096 token, 1 paralel. Wajib bila project memakai katalog unit test atau Auto Testing |

Semua node preset berprioritas 10, jadi dipakai lebih dulu daripada node buatan sendiri (default 100). Menjalankan preset lagi
memperbarui node `AIT …` yang sama (model, aktif); peran yang tidak dicentang menonaktifkan node preset-nya (tidak dihapus),
dan Tools Node yang dinonaktifkan melepas delegasi tool planner ke node itu. Node lain di menu Node tidak diubah. Setelah
disimpan, tiap node aktif diuji dengan satu panggilan kecil (*pong*) dan hasilnya tampil per baris.

**Profil setup tim.** Kartu di atas langkah-langkah: *Export profil* mengunduh file `ait-setup-<waktu>.json`; *Import profil…*
memilih file, menampilkan pratinjau perubahan per bagian, meminta secret yang dibutuhkan, lalu *Terapkan profil*. Lihat
[Profil setup tim](02-konfigurasi.md#profil-setup-tim).

## Detail thread

| Bagian | Isi |
|---|---|
| Header | Status, project, sumber, sesi CLI, waktu, working directory. Tombol *📋 Log* membuka [Log & diagnostik](#log--diagnostik) yang disaring ke thread ini. Tombol *Batalkan thread* saat berjalan (juga saat testing); setelah selesai, *🔁 Ulangi yang gagal* dan *↩ Batalkan perubahan file* (lihat [Penggunaan](04-penggunaan.md#mengulang-tugas-yang-gagal)), serta *🧪 Ulangi testing* untuk thread yang punya rencana testing UI/API, dengan username & password opsional (lihat [Testing](07-cara-kerja.md#6-testing-auto-testing)). |
| Izin | Muncul saat thread menunggu [izin developer](04-penggunaan.md#izin-developer) (perintah, proses latar belakang, host luar, file di luar project, branch/PR, commit/push): daftar target dan tombol *Izinkan sekali* / *Izinkan selalu* / *Tolak*, plus *Izinkan selalu untuk pola* bila perintahnya bisa dipolakan dan *Izinkan semua perintah di project ini* untuk izin perintah. |
| Permintaan | Prompt Anda (tanpa konteks yang disisipkan CLI, mis. blok `<system-reminder>` Claude Code). |
| Rencana planner | Ringkasan dan tabel **kontrak**. |
| Tugas executor | **Timeline paralel** (batang yang overlap berjalan bersamaan) dan tabel tugas. Klik tugas untuk instruksi, ketergantungan, ringkasan, error, diff berwarna, dan output model live. |
| Verifikasi | Muncul bila build/reviewer/unit test berjalan. Hasil akhir (*Lolos* / *Masih ada masalah* / *Tidak dapat dipastikan*), perintah build, model reviewer, lalu per putaran: hasil build dan errornya, temuan reviewer, ringkasan unit test, masalah yang tidak bisa diperbaiki otomatis, dan id tugas perbaikan (`V1-1`, …) yang tampil juga di tabel tugas. *Lolos* berarti setidaknya satu pemeriksaan membuktikan kelulusan; selain itu hasilnya *Tidak dapat dipastikan* dengan alasan. |
| Git | Muncul di repository git. Asal-usul thread (branch, commit awal, author) dan status perubahannya sekarang (*Belum di-commit* / *Sudah di-stage* / *Sudah di-commit* / *Sudah di-push* / *Diubah lagi di luar AIT* / *Di-stash* / *Di branch lain* / *Dibuang di luar AIT* / *Commit hilang*), commit yang memuatnya, lalu status per file (*diedit developer sebelum commit* bila commit-nya dikenali lewat baris). Tombol *Sinkronkan* menanyakan git lagi; selain itu diperbarui otomatis (lihat [Status git perubahan thread](07-cara-kerja.md#status-git-perubahan-thread)). |
| Unit test (katalog project) | Muncul bila unit test katalog dijalankan atau dipulihkan. Hasil (*Lolos* / *Gagal* / *Dilewati*), mode (atau *Hanya pengujian*), baseline (berapa dijalankan, berapa dari hasil sebelumnya, durasi), runner, lalu tabel per test: nomor, judul dan file, keputusan planner, hasil sebelum dan sesudah perubahan (*(cache)* = hasil sebelumnya untuk kode yang sama), verdict, pesan gagal atau alasan dilewati, dan verdict Tester. Di bawahnya test yang dipulihkan otomatis dan catatan. Hasil per putaran ada di kartu Verifikasi. |
| Testing | Muncul bila Auto Testing berjalan. Hasil (*Lolos* / *Gagal* / *Tidak bisa dicek* / *Dilewati*), level (UI/API), URL aplikasi, browser, model tester, username yang dipakai login, jumlah langkah, alasan bila tidak bisa berjalan, *🔐 Tester butuh login* bila tester berhenti meminta login, ringkasan tester, verdict per skenario, error browser, lalu satu jendela per `http_request` dengan URL, body request, dan body respons (jendela ke-4 dst. dilipat). |
| Hasil wrapper | Balasan yang diterima CLI. |
| Konteks sesi dari Context Keeper | Ringkasan percakapan sampai thread ini (khusus thread dari CLI) — titik awal planner di prompt berikutnya pada chat yang sama. Muncul beberapa detik setelah thread selesai. |
| Waktu & token | Model planner/reviewer/tester/wrapper, jumlah langkah planner, waktu planning / eksekusi nyata / eksekusi jika sekuensial / verifikasi / unit test / testing / wrapping / total, speedup, token per peran (token tester termasuk triase unit test). |
| Aktivitas | Log thread ini, termasuk setiap panggilan tool planner dan penolakan validator. |

**Sampai task pertama berjalan** dihitung sejak thread dibuat sampai task pertama mulai, termasuk planning,
antrean, atau waktu menunggu jawaban bila thread sempat dijeda. Retry tidak mengganti waktu mulai pertama.
Tampil `–` bila belum ada task yang mulai.

## Proyek

Daftar codebase yang dikenal AIT. Satu project = satu folder root, yaitu folder yang berisi `.git` atau file build
(`.sln`, `pom.xml`, `package.json`, `go.mod`, dst.), apa pun bahasanya.

- **Registrasi otomatis**: prompt pertama dari sesi di dalam sebuah project mendaftarkan project-nya. Sesi di folder
  tanpa marker diabaikan (lihat [Penggunaan](04-penggunaan.md#sesi-di-luar-project)).
- Cari berdasarkan nama, folder, kunci, atau stack. Klik nama untuk membuka detail atau **Integrasi** untuk meninjau repositori terkait.
- **Tambah proyek**: membuka penelusur folder tanpa perlu menyalin path:
  - pintasan lokasi: drive, *Home*, `source\repos`, dan folder induk project yang baru dipakai;
  - daftar folder — klik untuk masuk, *↑ Naik* untuk kembali, atau ketik path lalu Enter. Folder project bertanda
    stack-nya (mis. <kbd>.NET</kbd>, <kbd>Java (Maven)</kbd>, <kbd>Node.js</kbd>) atau <kbd>git</kbd>;
  - *Project di folder ini*: folder aktif bila ia sebuah root project, dengan status *Terdaftar* / *Baru*;
  - *Scan*: cari di semua sub-folder sampai kedalaman 2–8 (folder build, VCS, tersembunyi, dan junction dilewati;
    sebuah project tidak dipindai lebih dalam; berhenti di 300 hasil, 50.000 folder, atau 20 detik). *Pilih semua yang
    belum terdaftar* mencentang semua hasil baru;
  - centang satu atau beberapa project → **Daftarkan terpilih**.
  Folder terakhir yang dibuka diingat browser untuk kunjungan berikutnya.
- **Masukkan lokasi folder**: tempel path folder → *Daftarkan*. Folder dengan marker sendiri didaftarkan apa adanya; path di
  dalam sebuah project mendaftarkan project itu; folder tanpa marker sama sekali tetap bisa didaftarkan (sesi di
  dalamnya lalu diorkestrasi dan punya memory). Drive, folder Home, dan folder sistem ditolak. Path file juga diterima
  (foldernya yang dipakai).
- Registrasi diperlukan sebelum menerapkan integrasi CLI per project.
- Kolom: nama & root (beserta **project key** 🔑), **AIT**, stack, jumlah thread, sesi CLI, memory,
  terakhir dipakai. Badge *folder hilang* muncul bila folder project sudah tidak ada; badge *key lokal — belum dibagi*
  berarti memory project ini belum bisa dibagi dengan developer lain (lihat [Project key](06-memory.md#berbagi-memory-antar-developer-project-key)).
- **Switch AIT**: menyala = `<project>/.claude/settings.local.json` mengarahkan Claude Code ke proxy ini. Menyalakan
  menulis blok `env` (sama dengan switch Claude Code per project di menu [CLI](#cli)); mematikan menghapus kunci AIT
  saja, kunci lain di file tetap. Catatan *URL lain* berarti file mengarah ke alamat proxy lain (mis. port lama) —
  nyalakan ulang untuk memperbarui. Buka sesi Claude Code baru setelah mengubahnya.
- **Hapus**: riwayat thread tetap ada (tanpa project). Memory yang hanya ada di mesin ini ikut terhapus. Memory di
  penyimpanan bersama tetap ada kecuali Anda mencentang opsi penghapusan untuk seluruh tim lalu memilih **Hapus untuk semua**. **Batal** pada dialog mana pun membatalkan seluruh penghapusan. Bila clone lain dari repository yang sama masih terdaftar, memory-nya pindah ke
  clone itu.

**Detail proyek** terbuka di **Ringkasan** (sesi CLI dan thread). Pilih **Kode & memori** untuk struktur kode, modul,
dan memori proyek, **Pengujian** untuk unit test, akun uji, dan skenario, **Git & deployment** untuk Git dan deployment,
atau **Database & izin** untuk koneksi, lingkungan, dan hak akses.

**Detail project**: kartu **Izin AIT** (izin *selalu* yang diberikan di mesin ini: jenis, target, pemberi, terakhir
dipakai, badge *pola* / *semua perintah*, tombol *Cabut*, dan form *Tambah izin perintah* untuk perintah persis atau pola seperti `npm install *`;
lihat [Izin developer](04-penggunaan.md#izin-developer)), stack, kartu **Project key** (key efektif, sumbernya, dan isian *Key manual*), kartu **Git** (hanya
untuk repository git: interval `git fetch` otomatis dalam menit (kosong = bawaan 15, 0 = mati), fetch terakhir dan
errornya, jumlah thread yang diikuti, tombol *Fetch sekarang* dan *Sinkronkan*; lihat
[Status git perubahan thread](07-cara-kerja.md#status-git-perubahan-thread); lalu daftar **Environment** bersama tim:
nama, ref, tanda *prod*, jumlah perubahan yang sudah masuk, *Simpan environment* dan *Cek sekarang*; lihat
[Environment](07-cara-kerja.md#environment); lalu *Commit di luar AIT*: saran menyalakan bila ada commit di luar AIT yang belum diketahui memory (*Nyalakan & rangkum*), aktif/mati (memakai token), *Baca juga branch yang sedang di-checkout*, ref, commit per
putaran, jumlah dirangkum/dilewati/gagal, commit terbaru, *Rangkum sekarang*; lihat
[Commit di luar AIT](07-cara-kerja.md#commit-di-luar-ait)), daftar file solution/build yang ditemukan
di dalam project, sesi CLI (id sesi, jumlah thread, terakhir aktif), thread
project ini, dan tautan ke memory-nya. Tabel sesi, thread, modul, peta kode, dan riwayat gabung modul tampil
10 baris per halaman (*‹ Sebelumnya* / *Berikutnya ›*; navigasi hanya muncul bila isinya lebih dari 10). Halaman yang
sedang dibuka tetap saat data diperbarui otomatis; mengganti pencarian atau filter peta kode kembali ke halaman 1.
Di **Kode & memori**:

- **Peta kode**: modul, layer, area, dan sumber (aturan/AI/manual) tiap file, dengan pencarian dan filter modul.
  *Ubah* / *Atur file* (path atau nama class) menyimpan koreksi manual; *Scan* memetakan file yang belum terpetakan.
- **Riwayat gabung modul**: merge otomatis dan manual beserta jumlah memory/file/halaman yang dipindah; *Batalkan*
  mengembalikannya.

- **Modul**: daftar modul project (deskripsi, alias, jumlah memory dan file; klik jumlah file untuk memfilter peta kode). *Atur* mengganti nama (termasuk huruf
  besar/kecil), mengubah deskripsi/alias, atau menggabungkan modul ke modul lain; *Cek modul ganda* mencari modul yang terpisah tidak sengaja. Lihat
  [Daftar modul & gabung modul](06-memory.md#daftar-modul--gabung-modul).

### Memori teknis lokal

Di **Proyek → Detail**, cari deklarasi, rute HTTP atau pemetaan tabel berdasarkan nama atau file. Setiap hasil
menyertakan `file:baris` dari commit yang dipindai, bukan perubahan yang belum di-commit. **Muat ulang** memeriksa
indeks tanpa memindai ulang. Jika branch, commit, kunci proyek atau aturan secret berubah, pindai repo lagi.

Dalam mode *Balanced* atau *Automatic*, AIT mengambil deklarasi yang bisa dibuktikan dari sintaks C# dan
JavaScript/TypeScript, tanpa model. AIT melewati cuplikan sensitif. Planner dan Knowledge Hub dapat memakai
hasilnya untuk proyek ini saja, bukan untuk wiki bisnis, file ekspor Hub atau penyimpanan tim. *Manual* dan
*Observe Only* menonaktifkan penggunaan indeks.

### Unit test

Di **Pengujian**, kartu **Unit test** menampilkan [katalog unit test](07-cara-kerja.md#unit-test) dan hasil yang sudah
tersimpan. Pilih **Gagal terakhir** tanpa menekan **Jalankan semua**. Katalog
dan pengaturannya dipakai bersama semua developer project (lewat project key) dan disimpan bersama long memory.

- Baris info: mode, aturan test baru, runner yang dikenali beserta masalahnya (mis. *jalankan npm install dulu*),
  dan peringatan bila belum ada node Tester aktif.
- Tabel 15 baris per halaman: nomor `UT-…`, judul dan file test (alasan obsolete/karantina di bawahnya), modul,
  status (*Aktif* / *Obsolete* / *Karantina* / *Dihapus*), hasil terakhir (kapan, oleh siapa, durasi, potongan pesan
  gagal atau alasan dilewati), dan asal (*Dibuat AIT* / *Scan kode* / *Ditulis ulang*). Cari nomor/judul/file, filter
  status (termasuk *Gagal terakhir*) dan modul.
- Klik judul untuk detail: tujuan, skenario, target, kebutuhan, selector, thread asal, dan riwayat run (sebelum/setelah
  perubahan, manual, tidak stabil; mesin dan developer). Isi file test (snapshot) tidak pernah ditampilkan.
- **Scan test**: mencari test di kode, mendaftarkan yang baru, mengikuti yang pindah file, dan memberi judul, tujuan,
  dan skenario dengan model murah. **Jalankan semua** / **Jalankan** per test: menjalankan sekarang (termasuk test
  karantina yang dipilih) dan mencatat hasilnya ke katalog.
- Test *Obsolete*: **Kembalikan** (aktif lagi) atau **Konfirmasi hapus** — status menjadi *Dihapus*, snapshot ikut
  dihapus, test tidak pernah dipulihkan lagi, dan sebuah thread Dasbor menghapus kode test-nya (bisa di-rollback
  dari halaman thread itu). Test *Karantina*: **Aktifkan**.
- **Pengaturan**: *Test yang dijalankan tiap thread* (*Relevan saja* — default, *Semua test aktif*, *Mati*), *Buat unit
  test baru* (*Hanya saat diminta* — default, *Otomatis untuk perubahan logika bisnis*, *Tidak pernah*), *Simpan
  snapshot test* (default menyala; mematikannya menghapus snapshot yang ada), dan *Batas waktu run test* (10–3600
  detik; kosong = ikut *Timeout build*).
- Kartu diperbarui sendiri saat thread project ini selesai.

### Database

Daftarkan atau uji koneksi di menu **Database**. Koneksi disimpan di mesin AIT, dengan password terenkripsi.
Di **Proyek > Detail > Database & izin**, pilih koneksi dari katalog tanpa mengisi ulang kredensial. Koneksi yang sama
bisa dipilih oleh beberapa proyek. Melepas koneksi mencabut akses proyek tanpa menghapus koneksi atau backup.
Koneksi lama otomatis tetap terpilih; jika ada nama ganda, salah satunya mendapat akhiran unik.

- **Tambah koneksi:** pilih SQL Server, PostgreSQL, MySQL, Oracle, atau SQLite, dan lingkungan Dev/Staging/Prod.
  Isi host, port, nama database (path untuk SQLite), kredensial, dan batas hasil (bawaan 50 baris, maks. 500).
  **Test koneksi** menguji isi form. Koneksi baru hanya-baca di AIT secara bawaan; gunakan akun DB hanya-baca juga.
- **Analisis:** mulai thread untuk proyek itu, misalnya “Profilkan status order dan cari kategori yang paling sering muncul.”
  Planner dan Tester bisa menemukan tabel/view serta kolom, membandingkan token hasil SELECT, dan meminta profil
  frekuensi. Profil hanya mengirim jumlah turunan untuk kelompok berisi minimal 5 baris. SQL umum tidak mengirim nilai
  asli, termasuk angka, teks, hasil ekspresi, dan hasil agregat. Metadata skema, posisi, NULL dan ukuran hasil tetap terlihat.
- **Perubahan:** hanya planner yang boleh meminta `change_database` bila akses tulis diaktifkan. Token data bersifat
  satu arah; tidak dapat dipakai sebagai nilai asli dalam SQL. Backup tetap milik proyek yang membuatnya.

#### Alur change_database

1. **Backup = titik restore.** Yang bisa diubah statement dibaca dan di-stream ke file terkompresi dan terenkripsi di
   `%LOCALAPPDATA%\AIThread\db-backups`. Backup **tidak dibatasi jumlah baris**, dan isinya sesempit mungkin:
   - `UPDATE`/`DELETE` dengan `WHERE` biasa: hanya baris yang cocok dengan `WHERE` itu;
   - `INSERT` biasa: tidak ada baris yang di-backup; kunci baris baru dicatat saat statement dijalankan, dan restore
     menghapus baris itu;
   - selain itu (`MERGE`, upsert, `UPDATE … FROM`, `DELETE … USING`, CTE, tanpa `WHERE`, atau `WHERE` yang tidak
     deterministik seperti `TOP`/`LIMIT`/`RAND()`): seluruh tabel.

   Aturannya:
   - File dibaca ulang sampai akhir dan checksum-nya dicocokkan.
   - **Selama backup belum lengkap, tidak ada yang dijalankan.** Backup yang gagal di tengah (disk penuh, koneksi
     putus, verifikasi gagal) dihapus, tidak pernah dianggap sah.
   - Satu-satunya batas adalah disk: backup berhenti sebelum sisa ruang disk kurang dari cadangan
     (`BackupFreeSpaceReserveMb`, bawaan 512 MB).
   - Tabel tanpa primary key ditolak.
2. **Dry test + test restore** dalam satu transaksi yang selalu di-rollback:
   - baris yang di-backup harus masih sama dengan backup (bila ada yang mengubahnya sejak backup, alur berhenti);
   - statement dijalankan, dan jumlah baris terpengaruh serta contoh perubahan dicatat;
   - backup dipulihkan per primary key;
   - baris yang di-backup dicocokkan lagi dengan backup lewat checksum. Untuk backup `WHERE` dan `INSERT`, seluruh tabel
     juga harus sama seperti sebelum statement, jadi trigger, cascade, atau primary key yang berubah dan menyentuh baris
     di luar backup ikut menghentikan alur.

   Perbandingan memakai file kerja sementara di `db-work` (kunci di-hash, isi baris dienkripsi dengan kunci yang hanya
   ada di memori, lalu file dihapus), jadi memori tidak membesar mengikuti ukuran tabel.

   Bila salah satu gagal, alur berhenti dan tidak ada yang dijalankan. Tabel MySQL selain InnoDB ditolak, karena tanpa
   transaksi dry test akan benar-benar mengubah data.
3. **Kartu izin.** Kartu menampilkan environment, statement (nilai sensitif tetap placeholder), hasil dry test, hasil
   test restore, id backup, cakupan backup, jumlah baris dan ukuran file backup, lama backup, lama dry test, dan
   perkiraan lama perubahan sungguhan memegang transaksi (dan lock-nya). Waktu dan lock tidak ditolak, hanya
   ditampilkan: developer memutuskan untuk lanjut, latihan lokal, atau menjalankannya di luar jam sibuk.
   - **Dev/Staging:** *Izinkan sekali* / *Izinkan selalu* untuk database ini (berikutnya tanpa kartu, tetapi backup dan
     dry test tetap jalan) / *Tolak*.
   - **Prod:** tanpa *selalu*. Pilihan **6. Latihan lokal dulu** (disarankan):
     - tabel yang disentuh (maks 5) di-stream ke file SQLite sementara (tanpa batas baris, dengan cek ruang disk yang
       sama), lalu versi SQLite statement (`sqlite_sql`, wajib untuk Prod) dijalankan di sana;
     - hasilnya dibandingkan dengan dry test, lalu file dihapus;
     - planner menerima hasilnya dan meminta izin lagi; kartu kedua menampilkan hasil latihan.

     Latihan di SQLite hanya **mendekati** perilaku database target, karena dialek dan tipenya berbeda.
4. **Eksekusi** dalam transaksi:
   - baris yang di-backup harus masih sama dengan backup; bila tidak, tidak ada yang dijalankan dan planner diminta
     membuat backup dan dry test baru;
   - di-commit hanya bila jumlah baris terpengaruh sama dengan dry test yang diizinkan;
   - untuk `INSERT`, kunci baris baru ditulis di samping backup sebelum commit. Bila kunci baru yang muncul lebih banyak
     dari baris yang disisipkan (ada sesi lain yang ikut menyisipkan), perubahan di-rollback;
   - bila berbeda (data berubah sejak dry test) atau terjadi error, semuanya di-rollback.

**Backup (titik restore)** di bawah tabel database mencantumkan waktu, tabel, statement, jumlah baris, dan status
(*tidak dieksekusi* / *dieksekusi · n baris* / *dipulihkan*). **Pulihkan** mengembalikan baris yang di-backup:
- backup `WHERE`: hanya baris yang cocok dengan `WHERE` saat backup; baris lain (termasuk perubahan orang lain di
  sana) tidak disentuh;
- backup `INSERT`: baris yang disisipkan statement dihapus;
- backup seluruh tabel: baris yang diubah, ditambah, atau dihapus sejak backup dikembalikan, termasuk perubahan orang
  lain sesudahnya;
- di-commit hanya bila baris itu lalu sama persis dengan backup;
- untuk Prod ada konfirmasi kedua.

Backup berumur lebih dari 30 hari dihapus.

Trigger atau cascade di tabel target bisa mengubah tabel lain yang tidak ikut di-backup; itu tidak terdeteksi. Bila
trigger membuat isi tabel target tidak sama setelah test restore, AIT menghentikan perubahan.

Backup yang dibuat versi AIT sebelum backup di-stream (format lama) tidak bisa dipulihkan otomatis lagi.

Opsi di `appsettings.json` (section `AIThread:Databases`):

| Kunci | Bawaan | Arti |
|---|---|---|
| `CommandTimeoutSeconds` | `30` | batas waktu satu query/perubahan |
| `BackupFreeSpaceReserveMb` | `512` | ruang disk (MB) yang selalu disisakan; backup, file kerja, atau salinan latihan berhenti sebelum melewatinya (tidak ada batas baris) |
| `BackupRetentionDays` | `30` | umur backup sebelum dihapus; `0` = disimpan |
| `Directory` | kosong | folder `db-backups`, `db-work`, dan `db-rehearsal`; kosong = `%LOCALAPPDATA%\AIThread` |

### Akun uji

Kartu **Akun uji** di **Pengujian** berisi akun yang dipakai node Tester untuk [berganti user](07-cara-kerja.md#akun-uji-berganti-user)
saat testing, misalnya pengaju, atasan, approver per level, dan admin. Akun dibagi ke semua developer project lewat
project key; tanpa project key kartu menjelaskan bahwa akun belum bisa disimpan. Semua developer project boleh mengubahnya.

- Tabel: username, peran, atribut (`NIK: 123`, `Atasan: atasan01`, …), catatan, dan siapa yang terakhir mengubah.
  **Tambah akun** / **Ubah** membuka form dengan atribut dinamis; akun baru diawali kunci atribut yang sudah dipakai akun
  lain di project, supaya kolomnya konsisten. Pakai akun uji, bukan akun karyawan sungguhan.
- **Password dev**: kosong = bawaan `Test@1234`. Nilai yang diisi (di sini atau lewat balasan chat `password dev <nilai>`)
  terlihat oleh semua developer project, jadi hanya untuk password bypass di dev.
- **Login as / impersonate**: hasil deteksi (tersedia/tidak ada/belum diketahui, cara, cara kembali, peran, dasar
  temuan file:baris, sumber, dikonfirmasi atau belum). **Deteksi** menjalankan scan kode + model murah lagi; **Ubah**
  mengisi atau mengoreksi sendiri dan bisa menandai *sudah dicek*.

### Skenario test

Kartu **Skenario test** (di bawah Akun uji) berisi [skenario multi-langkah](07-cara-kerja.md#skenario-multi-langkah-excel)
project: judul, nama file (slug), versi, kolom form, jumlah langkah, peran beserta akunnya (yang belum diisi ditandai),
hasil terakhir, dan tautan ke thread asalnya.

- **Excel** mengunduh file skenario untuk diisi; **Unggah Excel** membaca file yang sudah diisi (baris yang salah
  ditampilkan per nomor baris; username baru menjadi akun uji project).
- **Jalankan** (aktif bila semua peran punya akun) meminta konfirmasi efek samping, lalu membuka halaman thread asalnya
  tempat kemajuannya tampil. **Hapus** menghapus skenario untuk semua developer project.

### Integrasi proyek

Saat mendaftarkan proyek atau memulai pemindaian mendalam, AIT mencari petunjuk di folder kerja lokal, termasuk perubahan yang belum di-commit. Buka **Integrasi proyek** di Dasbor Basic atau menu Proyek untuk meninjau ulang. AIT juga memeriksa referensi proyek dan paket, gRPC, topik pesan, Compose, submodule dan konfigurasi CI; OpenAPI menyumbang bukti kontrak. Tidak perlu model AI untuk pencarian ini.

Berkas JavaScript aplikasi maupun pustaka (`.js`, `.jsx`, `.mjs`, `.cjs`) dan komponen `.vue` tidak dipindai untuk integrasi. Berkas `.ts`, `.tsx` dan referensi paket di `package.json` tetap diperiksa.

Untuk HTTP, AIT mencari kode yang mengirim request dan tujuan di luar aplikasi yang bisa ditelusuri dari kode serta konfigurasi lokal. Registrasi klien, redirect, dan key URL tanpa panggilan tidak menjadi kandidat. Jika host atau pola endpoint baru diketahui dari database, lookup registry, atau pengaturan runtime, lihat lokasi panggilan di **Panggilan HTTP yang tujuannya belum bisa ditelusuri**. Temuan ini tidak masuk daftar kandidat. Pemindaian tidak mengirim request dan tidak memeriksa koneksi atau status server.

- Tinjau sumber, kontrak dan kandidat. **Cari sekali** hanya memeriksa penanda repo di folder induk. **Izinkan dan cari** mengingat folder kerja untuk pencarian berikutnya pada mesin ini. Cabut izin lewat daftar lokasi. Pencarian dibatasi 3 tingkat, 512 folder dan 12.000 entri per lokasi. AIT tidak otomatis menghubungkan hasil, sekalipun hanya ada satu kandidat.
- Pilih proyek terdaftar atau akar repo lokal dan konfirmasi sebelum AIT mendaftarkan serta memeriksa target. URL Git boleh disimpan tanpa mengunduh. Klon hanya untuk HTTPS publik dengan konfirmasi dan folder tujuan baru. Untuk repo privat gunakan Git perusahaan dan VPN bila perlu. **Tanpa akses**, **Layanan eksternal**, **Abaikan** dan **Ingatkan nanti** tidak mengunduh kode. **Ingatkan nanti** menunda semua popup otomatis integrasi hingga hari berikutnya menurut waktu lokal komputer. Menu **Integrasi proyek** tetap bisa dibuka manual. Saat offline, gunakan checkout lokal atau tinjau kontrak tanpa menyimpulkan implementasinya.
- AIT menelusuri tautan yang dikonfirmasi sampai tiga tingkat. Progres disimpan per proyek; siklus tidak dipindai berulang. Di bagian analisis kode, **Pilih proyek terhubung** memudahkan pemilihan sebelum menjalankan analisis.
- **Izin konteks** berlaku satu arah, hanya untuk tautan langsung. Planner dan permintaan MCP langsung dapat menerima cuplikan long memory tujuan sesuai anggaran, tidak termasuk ekspor file. Memutus tautan mencabut izin untuk permintaan berikutnya, bukan menarik kembali data yang sudah diterima.
- **Bagikan metadata** memerlukan penyimpanan long memory eksternal dan kunci nonlokal. Tim yang memakai penyimpanan sama mendapat saran berupa kunci, nama, remote bersih, kontrak, modul dan status verifikasi, bukan lokasi folder, kredensial atau izin. Sinkronisasi mengikuti replika memory. Memutus tautan lokal tidak menghapus pemetaan tim kecuali dipilih secara terpisah.

#### Analisis dengan AI

Buka **Integrasi proyek → Analisis dengan AI**, tinjau izin, lalu aktifkan per proyek. Analisis mati sebelum persetujuan. Pemeriksaan memakai proyek terhubung hingga tiga tingkat dan profil proyek terdaftar yang pernah dipindai. Izin pencarian folder saja tidak mengizinkan pembacaan isi kandidat. Tools Node menilai bukti tersanitasi, kontrak, kandidat dan petunjuk dari memori sumber yang diizinkan. Planner dapat membantu jika ambigu atau Tools Node tidak tersedia. Tanpa model, laporan menandai penilaian lokal. Jangan masukkan rahasia dalam catatan analisis ulang.

- Buka **Lihat bukti analisis** untuk meninjau berkas dan baris. Hanya kandidat tunggal dengan identitas cocok, panggilan HTTP dan implementasi yang sesuai serta bukti lengkap yang bisa dikonfirmasi bersama. Pilih dan konfirmasi secara eksplisit. Ini tidak memberi izin konteks atau berbagi metadata.
- Tinjau pilihan lain satu per satu. Anda dapat mengganti tujuan, menolak saran tanpa mengabaikan integrasi, atau meminta analisis ulang dengan catatan. Keputusan manual tetap berlaku saat pemindaian berikutnya. Penolakan berlaku untuk bukti yang sama sampai baris itu dianalisis ulang secara khusus.
- Setelah persetujuan, analisis perubahan kode dan penggunaan rekomendasi tim aktif secara bawaan dan bisa dimatikan. AIT menggunakan kembali penilaian bila bukti tidak berubah. Mematikan AI tidak memutus tautan yang sudah dikonfirmasi.

### Analisis lintas repositori

Pemindaian integrasi mengabaikan tema dan library bawaan di `wwwroot/theme`, `wwwroot/themes`, dan `wwwroot/lib`, serta direktori proyek `*.Migrations` dan `*.Tests`. Scope npm saja tidak cukup untuk menandai paket sebagai integrasi. Pilih **Pindai ulang** pada laporan integrasi untuk memperbarui temuan yang belum ditinjau; tautan yang sudah dipilih tetap tersimpan.

Untuk memeriksa perubahan API, DTO, atau topik pesan pada folder kerja atau satu commit, gunakan [Dampak kontrak lintas repo](contract-impact.md). Pilih hanya proyek tertaut yang ingin diperiksa.

Di detail proyek, pilih juga repo yang memanggil atau menyediakan API terkait. Misalnya, pilih proyek kasir dan layanan pesanan. Jalankan analisis, lalu cari endpoint pesanan. Ikuti rujukan file dan baris untuk melihat alur dari pemanggil sampai layanan dan tabel. Untuk menilai dampak perubahan, lihat juga pemanggil yang bergantung pada bagian tersebut.

Analisis ini membaca file lokal, termasuk perubahan yang belum di-commit. Hasil bergantung pada rute dan panggilan yang dikenali, bukan rekaman trafik. **Tidak ada pemanggil yang ditemukan** berarti perlu pemeriksaan, bukan izin menghapus fitur. Klien eksternal, panggilan dinamis, dan cakupan parsial bisa menyembunyikan pemanggil.

### Struktur kode

Paling bawah, jendela **Struktur kode** menampilkan isi project tanpa compile dan tanpa dependensi tambahan. Data
yang sama dipakai planner: tool `code_outline` memberi kerangka file/folder/class sebelum planner membaca file, dan file
yang disebut prompt langsung di-outline di brief planner (lihat [Cara kerja](07-cara-kerja.md#3-planner)):

- **Folder**: folder → file → class/type → member (method, constructor, property, event) dan fungsi di luar class.
  **Class**: namespace (atau folder, untuk file tanpa namespace seperti PHP lama dan JavaScript biasa) → class →
  member. Class `partial` C# yang tersebar di banyak file tampil sebagai satu class; daftar file-nya terlipat di
  *Dideklarasikan di N file*.
- Klik baris deklarasi untuk menyalin `path:baris` (bisa langsung ditempel ke prompt). Pencarian mencari nama class,
  member, dan file (100 hasil teratas). Pilihan Folder/Class diingat browser.
- **Panggilan function** (`N panggilan`): apa saja yang dipanggil sebuah method/function, mis. `p_InitForm` →
  `p_InitiateDetail`, `p_initiateData`; `p_initiateData` → `POST /Transaction/KlaimPending/InitiateData` →
  `KlaimPendingController.InitiateData`. Klik function untuk membuka daftarnya; tiap panggilan menunjuk ke file dan
  baris deklarasinya (klik untuk menyalin), atau tampil redup *belum ditemukan di project*. Lihat
  [Panggilan function](07-cara-kerja.md#panggilan-function) untuk kapan dan bagaimana dibaca.
- C# dibaca dengan Roslyn (syntax saja, tepat). PHP, JavaScript/TypeScript, Python, dan Java/Kotlin dibaca per baris
  dengan pola, dan isi class ditentukan dari indentasi. Cocok untuk kode yang rapi; closure dan class anonim tidak
  dihitung. File lain tampil sebagai file saja.
- Tidak dibaca (ditandai *pihak ketiga*): lokasi yang terdaftar di `thirdpartylibs.xml` (Moodle dan plugin-nya),
  `*.min.js`/`*.min.css`/`*.bundle.js`, folder `amd/build` dan `yui/build`, file di atas 2 MB, dan JavaScript hasil
  minify. Folder yang diabaikan di seluruh AIT (`bin`, `obj`, `node_modules`, `vendor` untuk PHP, dll.) tidak tampil.
- Project dipindai saat jendela dibuka, lalu lagi bila hasil terakhir lebih dari 1 menit atau saat *Scan ulang*.
  Selain itu, setiap thread yang selesai mengubah file (juga thread yang dibatalkan/gagal di tengah, dan rollback)
  memindai ulang project-nya di latar belakang tanpa menahan thread. Antreannya satu per project: permintaan baru
  membatalkan pemindaian sebelumnya (yang masih menunggu atau sedang berjalan) dan mengambil alih, dengan jeda 1 detik
  agar thread dari beberapa CLI yang selesai hampir bersamaan berakhir dalam satu pemindaian.
  File yang ukuran dan waktu ubahnya sama memakai hasil sebelumnya, jadi pindai ulang biasanya kurang dari 1 detik
  (scan pertama ±1 detik untuk ±1.100 file C#, ±2–4 detik untuk ±14.000 file PHP/JS). Hasil disimpan di memori server
  untuk 4 project yang terakhir dibuka; maks 100.000 file per project.

## Memori

Lihat [Memory](06-memory.md) untuk konsepnya. Halaman dibagi dua sub menu: **Short & long memory** (dengan bagian lipat
*Perlu review* di bawah kartu statistik; `/Memory#review` langsung membukanya) dan **Business memory** (`/Memory#bisnis`). Selama masih ada memory lama yang menunggu label, banner
*Migrasi label memory* menampilkan progres (menunggu, sudah berlabel, perlu review, fase beserta project dan jumlah
file yang sedang dipetakan, lokasi backup) dengan tombol
*Jalankan sekarang*.

Tab *Short & long memory*:

- **Statistik**: jumlah short & long memory, project & knowledge, belum berlabel (dan yang perlu review), status store
  short memory.
- **Filter**: level, tipe, project, pencarian label/deskripsi, modul (project terpilih + knowledge), layer, jenis,
  berlabel/belum, dan *Di &lt;environment&gt;* (project terpilih yang punya environment: hanya memory yang perubahannya
  sudah masuk environment itu). Datang dari halaman project? Filter project sudah terisi.
- **Tabel**: level (short menampilkan perkiraan sisa jam sebelum pindah ke DB), tipe, project, label
  sebagai satu tag bersegmen `Modul | Modul lain | Layer | Jenis` diikuti `#keyword` (memory lama: tanda *belum
  berlabel* + label lamanya) dan cuplikan
  deskripsi, waktu dibuat & tautan thread sumber, jumlah dipakai (long memory).
- **Aksi**: *Buka* (lihat/ubah), *→ DB* (pindahkan short ke long sekarang), *Hapus*.
- **Tambah memory / Buka**: tipe, project, modul (dropdown daftar modul; *＋ Modul baru…* menambah nama baru yang
  dibuat saat disimpan; *Ubah nama* mengganti nama modul terpilih di semua memory, peta kode, dan wiki), modul lain
  (opsional, maks 3, dipilih dari dropdown yang sama dan tampil sebagai chip), jenis, area (opsional), layer (centang),
  keyword (dipisah koma, maks 16, dihitung), deskripsi. Knowledge memory tidak terikat project dan hanya boleh jenis
  Pitfall/Pattern/Architecture. Entri baru masuk sebagai short memory.
- **Konsolidasi sekarang**: memindahkan semua short memory yang sudah melewati masa simpan.

Bagian *Perlu review* (muncul bila ada yang perlu direview; badge jumlahnya juga tampil di sub menu *Short & long memory*):

- **Memory tanpa label**: memory yang tidak bisa dilabeli otomatis (modul tidak jelas, atau gagal 3 kali) —
  *Beri label* membuka form.
- **Saran gabung modul**: modul yang kemungkinan sama tapi keyakinannya rendah — *Gabungkan* atau *Bukan duplikat*
  (tidak diusulkan lagi). Pilih project untuk melihatnya.
- **Kandidat memory duplikat**: pasangan memory dengan modul & jenis sama dan keyword sangat mirip, berdampingan
  dengan tombol *Buka* dan *Hapus*. Tidak ada yang dihapus otomatis.

Sub menu *Business memory* — lihat [Business memory](06-memory.md#business-memory-wiki-bisnis):

- **Project**: pilih project; baris info menampilkan project key, jumlah thread yang menunggu dirangkum, waktu
  rangkuman terakhir, dan store yang dipakai.
- **Modul**: daftar halaman dikelompokkan per modul, dengan pencarian. 🔒 = halaman dikurasi manual (tidak diubah AI).
- **Halaman**: isi wiki (tabel, aturan bernomor, screenshot), versi, siapa yang terakhir mengubah (AI/manual).
  *Diperbarui AI* mengunci/membuka halaman dari penulis wiki AI; *Riwayat* menampilkan semua versi dan bisa
  memulihkan salah satunya; *Edit* dan *Hapus*.
- **Halaman baru / Edit**: modul, judul, ringkasan, label, isi Markdown dengan *Pratinjau*. Tempel screenshot
  (Ctrl+V) atau *Sisipkan gambar* — gambar diunggah ke store dan disisipkan di posisi kursor. Bila halaman sudah diubah
  orang lain sejak dibuka, penyimpanan ditolak (editor tetap terbuka) supaya perubahan siapa pun tidak tertimpa.
- **Perbarui sekarang**: merangkum thread project ini yang belum masuk wiki tanpa menunggu jadwal.
- **Environment**: *Wiki kerja* (bawaan), environment terdaftar, atau branch remote (otomatis, kelompok *Branch remote*)
  — membaca wiki seperti yang berlaku di
  environment itu (hanya baca); lihat [Wiki per environment](06-memory.md#wiki-per-environment).
- **Bandingkan**: pilih dua sisi (environment atau wiki kerja) → halaman yang berbeda (diff baris), halaman yang hanya
  ada di satu sisi, dan perubahan yang hanya ada di satu sisi beserta author, branch, dan commit-nya.

## Node

Untuk memilih mode Executor, mengatur slot, dan menggunakan **Benchmark**, lihat [Orkestrasi adaptif dan performa](13-orkestrasi-adaptif.md).

**Grup node** menyimpan kombinasi pekerja untuk semua proyek. Contohnya, buat grup *Harian* dengan satu Executor dan grup *Review* dengan dua Executor dan Reviewer. Satu node boleh ada di beberapa grup dengan prioritas berbeda.

1. Pilih **Mode manual** atau grup yang ingin disalin. Klik **Buat grup dari pilihan**, beri nama dan, jika perlu, catatan. Catatan tidak masuk ke prompt.
2. Centang anggota per peran dan atur prioritas. Di **Skill bersama**, cari lalu centang skill dari gudang sekali untuk semua anggota. Klik **Simpan grup**. Grup yang belum lengkap bisa disimpan sebagai draf.
3. Pilih grup lalu **Terapkan**. Grup aktif harus memiliki Planner, Executor, dan Wrapper. Pilih **Mode manual → Terapkan** untuk mengembalikan pilihan aktif dan prioritas masing-masing node.

**Edit** pada grup aktif langsung mengubah kombinasi untuk giliran berikutnya. Untuk menghapus grup aktif, beralih dahulu. Menghapus grup tidak menghapus node atau skill. Sebelum menghapus node, lepas dari semua grup yang memakainya.

Tujuh kolom: Planner, Tools Node (opsional), Executor, Reviewer (opsional), Tester (opsional), Wrapper, Context Keeper (opsional). Setiap kartu menampilkan model, temperature, max token, max paralel,
prioritas, penanda *📝 instruksi* bila ada instruksi tambahan (isinya di tooltip), penanda *Skill: n* untuk jumlah skill pribadi dan grup aktif tanpa duplikat
(namanya di tooltip), penanda *🛰 n tool* di planner yang mendelegasikan tool ke [tools node](02-konfigurasi.md#tools-node-planner)
(di kartu tools node: *🛰 n planner* yang memakainya; detail di tooltip), penanda *🧪 auto test* di planner yang menyalakan
[Auto Testing](02-konfigurasi.md#auto-testing-node-tester) (*🧪 tanpa tester* bila belum ada node Tester aktif), penanda *↪ nama* bila node punya [node cadangan](02-konfigurasi.md#node-cadangan), dengan tombol *Test*, *Edit*, *Hapus*.
Di modal node Planner, bagian *Delegasi tool ke tools node* berisi satu pilihan per tool baca (*Planner langsung* atau tools node; termasuk `run_command` dan `web_fetch` versi baca saja); baris *Semua tool* + tombol *Terapkan ke semua* mengisi seluruh pilihan itu sekaligus, dan switch *Auto Testing* (dengan nama tester yang akan dipakai). Di modal node, field *Node cadangan* punya tombol *Terapkan ke semua node se-role* yang langsung menjadikan pilihan itu cadangan seluruh node ber-role sama tanpa menunggu *Simpan* (lihat [Node cadangan](02-konfigurasi.md#node-cadangan)). Bagian *Skill* menampilkan skill terpasang
sebagai chip; tombol *Lepas semua* mengosongkan seluruh chip. Kolom *Cari sendiri di gudang* membuka dropdown skill yang cocok dengan nama, deskripsi, tag, sumber,
atau isi skill (potongan isi yang cocok ditampilkan); klik item untuk memasang/melepas. Kolom *Butuh kemampuan apa?* + **Cari skill** meminta Skill Orchestrator mencarikan skill yang cocok
dari gudang (lihat [Skill pada node](07-cara-kerja.md#skill-pada-node)).
Bila ada project dengan katalog unit test tetapi belum ada node Tester aktif, status pipeline menampilkan peringatan
*Ada katalog unit test, tetapi belum ada node Tester aktif* (unit test yang gagal lalu diperbaiki di kode tanpa triase).
Panel *Panduan* di atas kolom menjelaskan arti angka-angka tersebut; panel bisa dilipat dan keadaannya diingat browser. *Muat ulang model 9router* menyegarkan daftar
model (cache 60 detik). Detail field ada di [Konfigurasi](02-konfigurasi.md#menu-node).

Di bawahnya, bagian *Model tugas latar* berisi dua kolom yang bukan node pipeline: **Wiki Writer** (penulis wiki
bisnis: model, perbarui otomatis, interval, nama developer — hanya diatur di sini) dan **Skill Orchestrator** (model, batas karakter skill per node). Kartunya
menampilkan model terpilih atau *otomatis → model node Planner aktif*; **Edit** menyimpan lewat API yang sama dengan
[Pengaturan](#pengaturan) / [Skill](#skill) (`/api/business/settings`, `/api/skills/settings`), jadi pilihan di kedua
menu selalu sama.
Di dialog **Edit**, ketik nama model, provider, atau combo untuk menyaring daftar. Kosongkan pilihan untuk memakai model Planner.
Tombol *Gudang* (Skill Orchestrator) membuka menu [Skill](#skill).

## Skill

Menu sidebar sendiri (`/Skill`; dulu tab Pengaturan → Skill, link lama `/Setting#skills` dialihkan ke sini). Kartu
**Skill Orchestrator** berisi model dan batas karakter skill per node (disimpan lewat **Simpan Skill**; model yang sama
juga bisa dipilih di menu [Node](#node)). Kartu **Sumber skill**: tempel link → **Tarik skill**, status live,
*Sync* / *Hapus*. Kartu **Gudang skill**: daftar skill dengan pencarian, jumlah pemasangan langsung pada node dan grup, dan pratinjau isi
(**Lihat**). Detail field ada di [Konfigurasi](02-konfigurasi.md#menu-skill); cara kerjanya di
[Skill pada node](07-cara-kerja.md#skill-pada-node).

## CLI / Desktop AI

Tiga sakelar per aplikasi, dapat dipakai terpisah atau bersama:

- **AIT penuh**: pengaturan proxy/model seperti sebelumnya; berlaku hanya pada klien dan sesi yang mendukungnya. Untuk Codex, gunakan profil CLI `aithread`. Sakelar Hub hanya mengatur konektor MCP; izin tool dalam thread orkestrasi tetap mengikuti konfigurasi AIT dan proyek.
- **Knowledge Hub**: baca memori/wiki dan ajukan laporan untuk ditinjau. Mengaktifkannya tidak mengubah penyedia model.
- **Database Hub**: baca skema, profil frekuensi dan sampel bertoken, hanya untuk koneksi yang dipilih di proyek. Tidak menerima SQL bebas atau operasi perubahan data. Pilih koneksi di **Proyek → Detail → Akses**.

Mode Hub memakai MCP lokal. Buka sesi baru setelah mengubah sakelar. AIT tidak memasang konektor pada konfigurasi proyek yang dilacak Git atau tidak aman. Konektor OpenCode memakai format `mcp.servers` OpenCode 2, bukan `opencode.jsonc` atau skema versi 1. Sebagian klien juga membaca konfigurasi MCP milik klien lain; izin berlaku pada konektor dan proyek, bukan identitas proses aplikasi. Gunakan hanya proyek dan klien yang Anda percayai.

### Pengaturan AIT penuh

Mengarahkan CLI coding ke proxy AIT dengan satu switch, tanpa menyunting file konfigurasi CLI itu sendiri. Kartu yang
tersedia: **Claude Code**, **oh-my-pi (omp) — provider AIT** (`models.yml`), **Codex CLI — profile AIT**
(`config.toml`, dipakai lewat `codex --profile aithread`), **Gemini CLI** (`.gemini/.env`), **opencode — provider
AIT** (`opencode.json`), dan **Qwen Code — model AIT** (`settings.json`). Kartu "provider/profile/model AIT" hanya
global dan tidak mengalihkan sesi lain: CLI itu mendapat pilihan `aithread` di samping provider aslinya.

Pada omp dan OpenCode, **Full AIT** juga memasang adapter sesuai versi CLI. Periksa status adapter di bawah sakelar, lalu buka ulang CLI. Aktivasi tidak mengubah delegasi otomatis. Jika file diubah manual, tinjau petunjuk pada kartu sebelum menggantinya. Mematikan proxy tidak menghapus adapter.

- **URL proxy AIT** di bagian atas: alamat yang ditulis ke konfigurasi CLI (default = alamat http aplikasi).
  Mengubahnya menyegarkan status semua switch.
- Tiap CLI punya satu kartu berisi:
  - **Global** — file konfigurasi CLI itu di level pengguna (`~/.claude/settings.json` untuk Claude Code,
    `~/.omp/agent/models.yml` untuk omp, `~/.codex/config.toml`, `~/.gemini/.env`, `~/.config/opencode/opencode.json`,
    `~/.qwen/settings.json`). Menyalakan Claude Code atau Gemini CLI global meminta konfirmasi karena semua sesinya
    ikut lewat AIT.
  - **Per project** — satu switch per project terdaftar (`<project>/.claude/settings.local.json` untuk Claude Code,
    `<project>/.gemini/.env` untuk Gemini CLI; CLI lain hanya global). Lencana *Aktif*, *Nonaktif*, atau *Mengarah ke alamat lain* (file menunjuk URL lain, mis. port
    lama — matikan lalu nyalakan lagi).
  - *Yang akan ditulis*: pratinjau isi yang akan dituliskan.
- Mematikan switch hanya menghapus yang ditulis AIT; isi lain di file tetap. Backup file asli disimpan sekali
  sebagai `*.aithread-backup`. AIT menolak menulis (dengan pesan) bila file sudah berisi entri bernama sama buatan
  Anda, atau JSON opencode/Qwen Code berisi komentar.
- Kartu Claude Code juga memuat **Context Keeper untuk /clear** (*Pasang hook* / *Lepas hook*; lihat
  [Integrasi CLI](03-integrasi-cli.md#context-keeper-untuk-clear)).
- Bila *Proxy API key* di Pengaturan diubah, matikan lalu nyalakan lagi agar key baru ikut tertulis.

Detail tiap CLI: [Integrasi CLI](03-integrasi-cli.md).

## Pengaturan

Halaman dibagi menjadi tab. Tab yang terbuka tercatat di URL (mis. `/Setting#telegram`), jadi tetap sama setelah
refresh dan bisa ditautkan langsung.

- **Koneksi 9router** (`#router`) — URL, API key, *Test koneksi* (tidak menyimpan); baris status menunjukkan apakah key tersimpan dan diterima.
- **Proxy & orkestrasi** (`#proxy`) — saklar orkestrasi, progres, *Eksekusi selama planning* & *Planner boleh bertanya*, *Planner boleh menjalankan
  perintah* (`run_command`, juga `start_process`) beserta batas waktunya, *Planner boleh membaca halaman web & API*
  (`web_fetch`), *AIT boleh commit & push bila diminta*, model passthrough, proxy API key (beserta tautan ke
  menu [CLI](#cli), tempat integrasi CLI dan hook Context Keeper diatur). Buka **Batas eksekusi** untuk langkah planner,
  retry executor, maks paralel, dan timeout permintaan. Membuka bagian ini tidak mengubah izin atau menyimpan pengaturan.
  Kartu **Delegasi otomatis dari CLI** disimpan langsung, mati secara bawaan, dan terpisah dari pengaturan proxy.
- **Build & verifikasi** (`#build`) — *Build & verifikasi otomatis*, timeout build, dan jumlah putaran perbaikan.
- **Penyimpanan memory** (`#memory`) — provider short, long, dan business memory (bawaan, Redis untuk short saja,
  SQL Server, PostgreSQL, MySQL, Oracle, SQLite) beserta host/port/database/username/password, *Test koneksi* per kartu,
  status live, dan opsi menyalin memory lama. Disimpan lewat **Simpan penyimpanan memory**. Penulis wiki bisnis
  (otomatis, interval, model, nama developer) diatur di menu [Node](#node) → kolom Wiki Writer.
- **Telegram** (`#telegram`) — token bot, aktif/nonaktif, status koneksi live, dan tabel chat (*Izinkan* / *Hapus* / *Cabut*).
- **Keamanan & privasi** (`#keamanan`) — saklar penyamaran secret dan penyamaran request passthrough, hitungan sejak AIT
  berjalan (disamarkan, bisa dipasang kembali, dipasang kembali, akses file kredensial ditolak), contoh aturan
  `.aithread/project.json`, dan tombol untuk membuka penjelasan lengkap. Disimpan lewat **Simpan pengaturan keamanan**
  ([Keamanan & privasi](12-keamanan.md)).

Tiga tab pertama adalah satu form: **Simpan pengaturan** di tab mana pun menyimpan isi ketiganya sekaligus, dan field
yang tidak valid membuka tabnya sendiri. Tab Telegram, Skill, dan Keamanan & privasi disimpan terpisah lewat tombolnya
masing-masing.

## Keamanan & privasi (popup)

Saat AIT pertama kali dibuka, popup **Keamanan & privasi** menjelaskan apa yang dilakukan AIT terhadap secret dan data
Anda: penyamaran sebelum ke model, pemulihan saat menulis file, file kredensial yang diblokir, apa yang disimpan dan
dikirim, serta batasannya. Popup ini hanya muncul sekali per instalasi (dicatat di database, bukan di browser), dan bisa
dibuka lagi lewat tombol **Keamanan & privasi** di grup Bantuan sidebar.

Detail di [Konfigurasi](02-konfigurasi.md) dan [Prompt dari Telegram](11-telegram.md).

## Log & diagnostik

Tempat melihat apa yang salah, dan membawa log klien ke pengelola AIT. Buka lewat *Log & diagnostik* di grup *Bantuan*
sidebar, atau tombol *📋 Log* di detail thread (`/Log?threadId=…` menyaring insiden dan log aktivitas ke thread itu).

| Tab | Isi |
|---|---|
| Insiden | Error yang dicatat AIT beserta **stack trace lengkap** (inner exception ikut) dan **file pendamping**. Error yang sama dalam 10 menit dilipat jadi satu (kolom *Kali*). Klik baris untuk detail: pesan, stack trace, file pendamping (*Lihat* / *Unduh*), *Salin judul + stack trace*, dan *Hapus insiden*. Bertambah live; ada pencarian (judul, kategori, pesan, stack trace) dan *Hapus semua*. |
| Log aktivitas | Log Dasbor dari database: filter level, 200/500/1000 entri terakhir, pencarian; id thread di tiap baris membuka log thread itu. |
| File log | File log `AIThread.exe` (mode menu/tray) dan `9router.log` di `%LOCALAPPDATA%\AIThread\logs`: 500/2000/5000 baris terakhir, saring baris (baris lanjutan seperti frame stack trace ikut barisnya), baris FAIL/ERROR merah dan WARN kuning. Saat AIT dijalankan dengan `dotnet run`, log tampil di konsol dan tidak ada file. |

**Yang menjadi insiden.** Setiap warning/error yang dicatat dengan exception (worker latar belakang, API, thread yang
crash seperti *Kesalahan internal: An error occurred while saving the entity changes*, dengan inner exception-nya),
kecuali pembatalan. Tugas executor yang gagal juga menjadi insiden kategori `executor` dengan file pendamping:
`task.md` (file, node/model, error per percobaan, instruksi), `task-message.md` (pesan tugas yang dikirim ke model),
dan `attempt-<n>-output.txt` / `attempt-<n>-feedback.txt` (output mentah model dan balasan AIT per percobaan). Error
tugas di detail thread menyebut id insidennya. Insiden disimpan sebagai file di `%LOCALAPPDATA%\AIThread\diagnostics`
(maks 300, 30 hari), terpisah dari database, sehingga tetap bisa di-export walau database bermasalah.

**Export ZIP.** Tombol *Export ZIP* memilih periode (1/3/7/30 hari), isi (insiden, log aktivitas, file log), dan
opsional satu id thread, lalu mengunduh `ait-diagnostics-<mesin>-<waktu>.zip`:

```
README.md                      versi AIT, OS/.NET, periode, isi
activity.log                   log aktivitas database, terlama dulu
logs/aithread-*.log            file log AIThread.exe dan 9router.log
incidents/<id>/incident.md     error + stack trace, siap dibaca
incidents/<id>/incident.json
incidents/<id>/files/*         file pendamping
```

Password, API key, token, dan bagian connection string diganti `[secret:<label>]`; kode, path file, dan prompt tetap
bisa ada di dalamnya. Dari terminal: `AIThread.exe logs export [file.zip] [--days n]` — lewat instance yang berjalan
(log aktivitas ikut), atau langsung dari folder bila AIT tidak berjalan (insiden dan file log saja).

## Dokumentasi

Dokumentasi ini, ditampilkan di aplikasi. Kolom kiri berisi daftar dokumen (dengan pencarian judul) dan daftar
isi halaman yang sedang dibuka; tombol di bawah halaman berpindah ke dokumen sebelum/berikutnya. Tautan antar-dokumen
dan anchor (mis. `#menu-node`) bekerja seperti di GitLab. Isi diambil dari folder `docs/` (`docs/en/` dalam English,
kembali ke halaman Indonesia bila halaman belum diterjemahkan) — perubahan file langsung terlihat setelah refresh.
