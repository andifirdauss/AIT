# 2. Konfigurasi

Konfigurasi runtime disimpan di database dan diubah dari UI — tidak perlu restart.

Untuk setup pertama, menu **Penyiapan** mengerjakan bagian yang wajib (koneksi 9router, node, CLI) di satu halaman — lihat
[Panduan menu → Penyiapan](05-menu.md#penyiapan). Dalam tim, pengaturan yang sama dibagikan lewat
[profil setup tim](#profil-setup-tim). Halaman ini menjelaskan semua field lengkapnya.

## Bahasa tampilan

AIT tampil dalam **Bahasa Indonesia** (bawaan) atau **English**. Pilih di kotak bahasa di bawah sidebar; halaman dimuat
ulang dan pilihan disimpan di database untuk mesin ini (`PUT /api/settings/language`). Bahasa berlaku untuk semua yang
dibaca developer: halaman web, menu Dokumentasi (`docs/en/` untuk English), menu `AIThread.exe` dan ikon tray, output AIT di
CLI (progres, laporan akhir), log aktivitas, pesan validasi & respons API, pesan Telegram, serta file skenario Excel.

- **Perintah chat dikenali dalam dua bahasa**, apa pun bahasa yang dipilih: `ulangi` / `retry`, `jalankan test lanjutan 2`
  / `run follow-up test 2`, `buat skenario test lanjutan 2` / `create scenario for follow-up test 2`, `jalankan skenario
  <nama> setuju` / `run scenario <nama> agree`, `password dev <nilai>` / `dev password <nilai>`.
- **Output AIT di CLI mengikuti bahasa prompt**, bukan bahasa tampilan: prompt "tolong tambahkan filter tanggal" dijawab
  dalam Bahasa Indonesia walaupun bahasa tampilan English, dan sebaliknya. Bahasa dikenali dari kata-kata prompt (kode,
  log, dan tag yang ditempel tidak dihitung); bila prompt tidak menunjukkan bahasanya (mis. `👍` atau hanya tempelan
  log), dipakai prompt user sebelumnya di percakapan itu, lalu bahasa tampilan. Bahasa itu berlaku untuk seluruh thread:
  progres, pertanyaan planner, laporan akhir, catatan memory, dan entri log aktivitas thread tersebut.
- **Jawaban model** tetap mengikuti bahasa prompt Anda; bahasa tampilan hanya dipakai bila prompt tidak menunjukkan
  bahasanya (mis. hanya tempelan log).
- **Memory** ditulis dalam bahasa permintaan developer, bawaan bahasa tampilan. Judul bagian catatan perubahan
  (*Fitur*/*Feature*, *File berubah*/*Changed files*, …) mengikuti bahasa isinya, bukan bahasa tampilan, karena memory
  dibagi ke tim — lihat [Memori → Bahasa](06-memory.md#bahasa-memory).
- File skenario Excel ditulis dalam bahasa tampilan (sheet *Panduan/Akun/Langkah* atau *Guide/Accounts/Steps*) dan
  dibaca dalam dua bahasa, jadi file dari rekan yang memakai bahasa lain tetap bisa diunggah.
- `AIThread.exe` membaca bahasa dari `cli.json` di `%LOCALAPPDATA%\AIThread`, disamakan otomatis saat bahasa diganti dari web.

## Menu Pengaturan

### Koneksi 9router

| Field | Keterangan |
|---|---|
| Base URL | Alamat 9router, default `http://localhost:20128`. Akhiran `/v1` (seperti yang ditampilkan dashboard 9router) dibuang otomatis. |
| API key | Key dari dashboard 9router. Disimpan **terenkripsi**; setelah disimpan hanya ditampilkan tersamar (mis. `sk-abc••••1234`). Kosongkan field untuk mempertahankan key lama. |
| Hapus API key tersimpan | Centang lalu *Simpan pengaturan* untuk menghapus key. |

Tombol **Test koneksi** memakai nilai di form **tanpa menyimpannya**. Setelah hasilnya benar, klik **Simpan pengaturan**
— hanya key yang tersimpan yang dipakai AIT. Saat halaman dibuka, baris hasil menampilkan
status konfigurasi yang tersimpan.

- `✓ Online · 12 ms · 48 model · 3 combo · API key OK` — siap dipakai.
- `… · key ini belum disimpan — klik Simpan` — key yang Anda ketik valid, tetapi belum tersimpan.
- `API key wajib, belum disimpan` — 9router mewajibkan key (*require API key* aktif) dan belum ada key tersimpan.
  Semua panggilan model akan gagal `401 Missing API key`.
- `API key ditolak` — key salah atau sudah dihapus di 9router.
- `tanpa API key (tidak diwajibkan)` — tidak ada key dan 9router tidak memintanya.
- `✕ Offline — …` — 9router tidak berjalan atau URL salah.

"Online" saja belum cukup: health check dan daftar model 9router tidak butuh key, jadi status key dicek terpisah
(dengan request kosong yang ditolak 9router sebelum model dipanggil — tanpa biaya token). Masalah key juga tampil
sebagai *Online · cek API key* (kuning) di Dasbor dan sebagai peringatan di log.

### Proxy & orkestrasi

**Cara kerja** terpisah dari **Izin**. Buka **Batas eksekusi** untuk langkah planner, retry executor,
maks paralel, dan timeout permintaan. **Batas waktu perintah** tetap di bagian **Izin**, dekat saklar perintah.

| Field | Default | Rentang | Keterangan |
|---|---|---|---|
| Orkestrasi aktif | aktif | — | Jika dimatikan, semua request CLI diteruskan ke 9router dengan *model passthrough* — CLI bekerja sebagai agen biasa. |
| Tampilkan progres di CLI | aktif | — | Menampilkan progres di CLI melalui proxy. Jika mati, anchor dan jawaban akhir tetap tampil. |
| Output CLI → Tingkat detail | Standar | — | Ringkas, Standar, atau Terperinci. Berlaku untuk proxy dan `aithread chat` interaktif. |
| Output CLI → Gaya tampilan | Visual | — | Teks biasa, Visual, atau Dasbor. Lihat [contoh output](04-penggunaan.md#membaca-output-di-cli). |
| Mode senyap | mati | — | Tidak menampilkan notifikasi hasil ekstraksi memory, baik di web maupun di desktop Windows. Hasilnya tetap tercatat di log aktivitas. |
| Eksekusi selama planning | aktif | — | Untuk perubahan besar planner mengirim tugas yang sudah pasti per batch (`commit_tasks`) dan executor langsung mengerjakannya selagi planner menyusun sisanya; planner melihat hasilnya dan bisa menambah tugas perbaikan. Mati: batch menunggu rencana akhir. Lihat [Eksekusi selama planning](07-cara-kerja.md#eksekusi-selama-planning). |
| Planner boleh bertanya | aktif | — | Planner boleh menghentikan thread dengan satu pertanyaan bernomor bila permintaan benar-benar ambigu, perubahannya berisiko dan tidak diminta, atau ada fakta yang tidak bisa ditemukan di kode/memory. Bukan konfirmasi tiap prompt. Lihat [Pertanyaan dari planner](07-cara-kerja.md#pertanyaan-dari-planner). |
| Model passthrough | otomatis | — | Model untuk request pendukung (judul sesi, `/compact`, cek kuota). *Otomatis* = model node Wrapper aktif, lalu Executor. |
| Proxy API key | kosong | — | Jika diisi, CLI wajib mengirimnya sebagai bearer token (Claude Code: `ANTHROPIC_AUTH_TOKEN`); menu CLI menuliskannya otomatis. Tombol *Generate* membuat key acak. |
| Langkah planner | 24 | 3–100 | Maksimal putaran tool planner. Di langkah terakhir planner dipaksa mengirim rencana. |
| Retry executor | 1 | 0–5 | Berapa kali executor boleh mencoba ulang bila editnya gagal diterapkan. |
| Maks paralel | 8 | 1–64 | Batas tugas yang berjalan bersamaan **dalam satu thread**. |
| Timeout permintaan (detik) | 600 | 30–3600 | Batas waktu satu panggilan model ke 9router. |

### Build & verifikasi

| Field | Default | Rentang | Keterangan |
|---|---|---|---|
| Build & verifikasi otomatis | aktif | — | AIT boleh menjalankan perintah build project (`dotnet build`, MSBuild Visual Studio untuk project .NET Framework format lama, `tsc`/`npm run build`, `go build`, `cargo check`, `mvn compile`): sebagai tool `run_build` planner dan untuk memeriksa hasil executor. Error build diserahkan ke executor sebagai tugas perbaikan. Lihat [Verifikasi](07-cara-kerja.md#5-verifikasi-build-dan-reviewer). |
| Timeout build (detik) | 300 | 30–3600 | Batas satu kali build; build yang melewatinya dihentikan beserta proses anaknya. Juga batas satu kali run [unit test](07-cara-kerja.md#unit-test) bila project tidak mengisi *Batas waktu run test*. |
| Putaran perbaikan | 2 | 0–5 | Maksimal putaran build/review → tugas perbaikan. `0` = hanya verifikasi dan laporkan. Regresi unit test punya batas sendiri (3 putaran); `0` juga mematikannya. |

Tab *Koneksi 9router*, *Proxy & orkestrasi*, dan *Build & verifikasi* adalah satu form: **Simpan pengaturan** di tab
mana pun menyimpan ketiganya. Setelah mengganti proxy API key, matikan lalu nyalakan lagi switch CLI yang aktif di menu
CLI agar key baru ikut tertulis.

### Penyimpanan memory

Tab `/Setting#memory`: satu kartu masing-masing untuk short memory, long memory, dan business memory (wiki bisnis),
disimpan lewat tombol sendiri **Simpan penyimpanan memory**. Perubahan langsung berlaku tanpa restart. Untuk tim,
arahkan **Long** dan **Business memory** semua developer ke database yang sama: memory dibagi per
[project key](06-memory.md#berbagi-memory-antar-developer-project-key), bukan per folder root.

| Field | Default | Keterangan |
|---|---|---|
| Provider | Bawaan | Short: Garnet bawaan, Redis, SQL Server, PostgreSQL, MySQL, Oracle, SQLite. Long & business: database utama, SQL Server, PostgreSQL, MySQL, Oracle, SQLite. |
| Host / Port | kosong | Server database/Redis. Port kosong = port default provider. |
| Database | kosong | Nama database; service name untuk Oracle; indeks untuk Redis; path file untuk SQLite. |
| Username / Password | kosong | Password disimpan **terenkripsi**; kosongkan untuk mempertahankan password lama, atau centang *Hapus password tersimpan*. |
| Opsi tambahan | kosong | Keyword connection string tambahan (mis. `SSL Mode=Require`). |
| Salin memory yang ada | aktif | Menyalin memory dari store lama ke store baru saat provider/server diganti. Store lama tidak diubah. |

Store yang tidak bisa dihubungi ditolak saat disimpan. Rincian per provider di [Memory](06-memory.md#penyimpanan-memory).

### Pembelajaran repositori

Di **Pengaturan → Pembelajaran repositori**, pilih **Bawaan semua proyek** atau satu proyek. Bawaan berlaku
untuk proyek sekarang dan mendatang di komputer ini. Menyimpan untuk satu proyek mengganti seluruh kebijakan
proyek itu saja. **Gunakan bawaan** menghapus pengecualian dan mengikuti perubahan bawaan berikutnya.

- **Manual** (awal, termasuk setelah pembaruan): pindai atas permintaan dan tinjau semua temuan.
- **Seimbang**: simpan fakta teknis terverifikasi secara lokal; aturan bisnis dan perubahan sensitif tetap ditinjau.
- **Otomatis**: setelah Anda menyetujui penerbitan otomatis, temuan berisiko rendah yang lolos pemeriksaan dapat
  masuk ke memori dan wiki yang dikonfigurasi, termasuk penyimpanan bersama. Temuan kritis tetap perlu persetujuan.
- **Observasi saja**: kumpulkan draf tanpa menerbitkan atau membagikannya.

Saat setup Basic atau setelah menambahkan proyek di menu Proyek, Anda bisa mengaktifkan **Seimbang** untuk
satu proyek yang belum memiliki pengaturan. **Lewati** tidak mengubah kebijakan. Pemindaian latar belakang
memerlukan izin terpisah dan tidak tersedia dalam Manual. Konteks proyek dapat dikirim ke penyedia AI.
Batas bawaan per proyek adalah 30.000 token per hari UTC (1–1.000.000) dan interval pemeriksaan 60 menit
(5–1.440). Tinjauan AI kedua, berbagi hasil yang disetujui dengan tim, dan menggunakan hasil tim masing-masing
memiliki izin sendiri. Izin berbagi analisis tidak mengubah lokasi penyimpanan memori atau wiki.

Pemindaian latar belakang memberi prioritas pada thread dan antrean pengguna. AIT memeriksa satu checkout lokal dalam satu giliran, tanpa clone atau fetch. Giliran maksimal sepuluh menit; setelah terputus AIT memakai checkpoint terakhir. Repo tanpa akses dan draf terbuka ditunda. Tanpa model, mode Seimbang dan Otomatis tetap dapat membuat indeks teknis. Batas token hanya untuk pekerjaan latar belakang, bukan pemindaian yang Anda minta. AIT memesan perkiraan token sebelum tiap panggilan, lalu memakai pemakaian aktual bila diketahui. Respons gagal atau tanpa jumlah token tetap memakai jatah perkiraan. Batas ini bukan jaminan biaya penyedia.

### Telegram

Tab terakhir halaman Pengaturan (`/Setting#telegram`), untuk mengirim prompt dari HP — panduan lengkap di
[Prompt dari Telegram](11-telegram.md).

| Field | Default | Keterangan |
|---|---|---|
| Aktifkan bot Telegram | mati | Menyalakan long polling ke Telegram. Butuh token tersimpan. |
| Bot token | kosong | Token dari `@BotFather`. Diverifikasi ke Telegram (`getMe`) saat disimpan, lalu disimpan **terenkripsi** dan hanya ditampilkan tersamar. Kosongkan field untuk mempertahankan token lama. |
| Hapus token tersimpan | — | Centang lalu *Simpan Telegram* untuk menghapus token (bot otomatis berhenti). |
| Chat | — | Chat pribadi yang pernah mengirim pesan ke bot. **Izinkan** chat Anda sendiri; **Hapus** chat asing; **Cabut** menghentikan akses chat yang sudah diizinkan. |

Tombol **Simpan Telegram** hanya menyimpan bagian ini (terpisah dari *Simpan pengaturan*) dan langsung berlaku tanpa
restart. Progres di Telegram selalu tampil, tidak dipengaruhi saklar *Tampilkan progres di CLI*.

### Keamanan & privasi

Tab `/Setting#keamanan` mengatur penyamaran secret. Detailnya ada di [Keamanan & privasi](12-keamanan.md).

| Field | Default | Keterangan |
|---|---|---|
| Samarkan secret sebelum dikirim ke model dan sebelum disimpan | aktif | Password, API key, token, JWT, private key, dan password di connection string diganti `{{AIT_SECRET:…}}` sebelum dikirim ke model, lalu dipasang kembali saat AIT menulis file. Bila dimatikan, semuanya dikirim apa adanya. |
| Samarkan juga request passthrough | aktif | Berlaku untuk request yang diteruskan apa adanya ke 9router. Untuk Claude Code, pasang hook di menu CLI agar placeholder dikembalikan sebelum Edit/Write/Bash. |

Blokir file kredensial (`.pem`, `.pfx`, kunci SSH, `.npmrc`, `~/.aws`, …) selalu berlaku. Pengecualian dan nama pengaturan
tambahan diatur per project di `.aithread/project.json` → `"secrets"`. Lokasi kunci placeholder bisa diubah lewat
`AIThread:SecretKeyPath` di `appsettings.json` (default `%LOCALAPPDATA%\AIThread\secret-mask.key`).
Revisi Inspektur prompt disimpan terenkripsi di `AIThread:PromptRevisionsPath` (default
`%LOCALAPPDATA%\AIThread\prompt-revisions.dat`). Instance kedua (lab, benchmark) wajib memakai path sendiri: file yang
tidak bisa dibaca menghentikan semua node.

## Menu Node

Pipeline butuh minimal **1 Planner, 1 Executor, 1 Wrapper** yang aktif. Banner di atas halaman menunjukkan
kesiapan pipeline beserta catatannya. Node **Reviewer** (lihat
[Verifikasi](07-cara-kerja.md#5-verifikasi-build-dan-reviewer)) dan **Context Keeper** (lihat
[Konteks sesi](07-cara-kerja.md#konteks-sesi-context-keeper)) opsional, begitu juga **Tools Node** (lihat
[Tools node planner](#tools-node-planner)). Node **Tester** wajib bersyarat: dibutuhkan bila project memakai
[katalog unit test](#unit-test-project) atau [Auto Testing](#auto-testing-node-tester); tanpa itu boleh tidak ada.

Cara tercepat mengisi semua peran sekaligus: Penyiapan → langkah *Pilih model untuk tiap peran* (cukup pilih model kuat dan
model murah) — lihat [preset pipeline](05-menu.md#penyiapan). Node `AIT …` yang dibuatnya bisa diubah di sini seperti node lain.

### Inspektur prompt

Buka **Node → Edit → Inspektur prompt** untuk melihat pratinjau konfigurasi tersimpan, sumber instruksi, dan perkiraan token per bagian. Pratinjau bukan payload yang dikirim ke model. Peringatan konflik membantu meninjau instruksi; tidak memberi atau mencabut izin tool.

Revisi hanya mengganti instruksi tambahan. Aktifkan revisi, kembali ke default node, atau pilih bawaan tanpa instruksi tambahan. Untuk membandingkan dua versi, gunakan 1–3 kasus sintetis dengan jawaban yang diharapkan; AIT meminta persetujuan sebelum mengirimnya ke model 9router tanpa tool.

**Rekam panggilan nyata** tersedia dari loopback saat penyamaran rahasia aktif. AIT menyimpan hingga 12 panggilan HTTP thread terakhir per node selama maksimal 15 menit, hanya di memori. Gambar, model CLI, dan perbandingan sintetis tidak direkam. Matikan atau hapus rekaman untuk langsung mengosongkannya. Kode dan data pribadi bisa tetap terlihat meski rahasia yang terdeteksi telah disamarkan.

### Business memory

Kolom **Wiki Writer** di bagian *Model tugas latar* menu Node (`/Node`), diubah lewat **Edit**. Dulu kartu di
Pengaturan → Penyimpanan memory; tempat penyimpanan wiki-nya tetap diatur di sana (kartu *Business memory*). Lihat
[Business memory](06-memory.md#business-memory-wiki-bisnis).

| Field | Default | Keterangan |
|---|---|---|
| Perbarui wiki bisnis otomatis | aktif | Worker merangkum thread yang selesai menjadi halaman wiki bisnis per modul. Tombol *Perbarui sekarang* di menu Memori → Business memory tetap bisa dipakai saat nonaktif. |
| Interval (jam) | 6 | 1–168. Jeda antar rangkuman otomatis. |
| Model penulis wiki | otomatis | Model 9router penulis wiki; kosong = model node Planner aktif. Juga bisa dipilih di menu Node (kolom Wiki Writer). Pilih model yang teliti dan bisa membaca gambar agar screenshot dari prompt ikut masuk halaman. |
| Nama developer | `git config user.name` | Dicatat pada halaman dan riwayat revisi, supaya tim tahu siapa (AIT siapa) yang mengubah. Kosong = `user.name` dari git config global (dibaca langsung dari `~/.gitconfig`); bila git juga tidak punya, AIT menanyakannya sekali lewat popup saat UI pertama dibuka. |

### Field node

Isi **Nama**, **Role**, dan **Model** di bagian atas. **Parameter model & eksekusi** merangkum pengaturan aktif;
buka untuk mengubah Temperature, Max tokens, Max paralel, atau Prioritas.

| Field | Default (UI) | Keterangan |
|---|---|---|
| Nama | — | Label bebas, tampil di progres dan detail thread. |
| Role | Executor | Planner / Tools Node / Executor / Reviewer / Tester / Wrapper / Context Keeper. |
| Model / combo | — | Dipilih dari `/v1/models` 9router, dikelompokkan: *Combo* dulu, lalu per provider. Jika 9router offline, muncul input teks untuk mengetik id model manual. |
| Temperature | Planner 0.2 · Tools Node 0.1 · Executor 0.1 · Reviewer 0.1 · Tester 0.1 · Wrapper 0.3 · Context Keeper 0.2 | 0–2. Kosongkan untuk nilai default yang sama. |
| Max tokens | Planner 16384 · Tools Node 4096 · Executor 8192 · Reviewer 4096 · Tester 4096 · Wrapper 4096 · Context Keeper 4096 | 256–200000. Batas output per panggilan. |
| Max paralel | Planner 2 · Tools Node 4 · Executor 6 · Reviewer 2 · Tester 1 · Wrapper 4 · Context Keeper 2 | 1–64. Berapa request ke model node ini yang boleh berjalan bersamaan, dihitung **di semua thread** (berguna untuk rate limit provider). Bukan jumlah proses/instance. |
| Prioritas | 100 | Angka kecil diutamakan. |
| Node cadangan | tidak ada | Node lain dengan **role yang sama** yang mengambil alih bila node ini tetap gagal setelah 9router mencoba ulang. Tombol **Terapkan ke semua node se-role** menjadikan pilihan itu cadangan seluruh node ber-role sama sekaligus (node nonaktif ikut; node yang dipilih sendiri tidak berubah agar rantainya tetap). Lihat [Node cadangan](#node-cadangan). |
| Instruksi tambahan | kosong | Ditambahkan di akhir prompt bawaan peran, mis. konvensi coding tim. |
| Skill | kosong | Skill dari gudang (maks 10). Cari sendiri lewat dropdown *Cari sendiri di gudang* (cocok dengan nama, deskripsi, tag, atau isi skill; klik untuk memasang/melepas), atau tulis kebutuhan di *Butuh kemampuan apa?* lalu klik **Cari skill**: Skill Orchestrator menyarankan skill yang cocok beserta alasannya, Anda centang, lalu **Terapkan** dan **Simpan**. Tombol **Terapkan semua hasil** memasang seluruh hasil pencarian sekaligus (dipotong di batas 10), dan **Lepas semua** melepas semua chip. Isi skill ditempel ke system prompt node setelah instruksi tambahan; field *Instruksi tambahan* tidak berubah. |
| Delegasi tool | semua di planner | Khusus Planner: per tool baca, pilih *Planner langsung* atau sebuah Tools Node. Lihat [Tools node planner](#tools-node-planner). |
| Planner baca langsung | mati, batas 100% | Khusus Planner: planner tetap boleh memanggil sendiri tool yang didelegasikan. *Batas baca langsung* 100% = seluruh bacaan oleh planner; angka lebih kecil = setelah planner membaca sebanyak itu dari anggaran 200.000 karakter, bacaan berikutnya wajib lewat tools node; 0% = sama dengan mati. Lihat [Tools node planner](#tools-node-planner). |
| Auto Testing | mati | Khusus Planner: planner ikut menyusun rencana testing, lalu node Tester mencoba perubahan di aplikasi yang berjalan (UI lewat browser non-headless, API lewat HTTP). Lihat [Auto Testing](#auto-testing-node-tester). |
| Aktif | aktif | Node nonaktif tidak dipakai. |

Tombol **Test** mengirim prompt singkat ("Reply with exactly one word: pong") dan menampilkan latency, token, dan
balasan — cara cepat memastikan model dan key benar.

Tombol **Benchmark** membuka **Planner di thread nyata** (`GET /api/nodes/benchmark/planner-threads`). Riwayat memuat
hingga 10 thread terbaru yang sudah berakhir, telah mengirim rencana, dan memiliki rincian waktu Planner. Setiap baris
menautkan detail thread dan menampilkan status, model terakhir, giliran, token, waktu total Planner, rincian waktu
model/tool/antrean Planner, dan waktu total thread. Waktu model mencakup menunggu respons, bukan reasoning saja;
waktu tool termasuk Tools Node. Waktu menunggu jawaban pengguna tidak dihitung. Memuat riwayat tidak menjalankan
thread atau memanggil model.

Buka **Rincian per model** untuk melihat waktu penyusunan brief, jumlah pembacaan indeks long dan wiki, serta
waktu dari awal eksekusi thread sampai sebelum Planner dipanggil. `Threads.BenchmarkJson` (migrasi `ThreadBenchmark`)
menyimpan pengukuran sampai jawaban awal, termasuk giliran sebelum jeda, bukan pengulangan manual atau pekerjaan
katalog di latar. Thread lama tanpa data tetap tampil tanpa rincian baru. Untuk setiap pasangan peran dan model:

- Jawaban, token dan waktu jawaban hanya dihitung pada model yang menjawab; token cache bagian dari total.
  Nama model/combo router tidak membuktikan provider di baliknya. Token bukan tagihan.
- Antrean menjumlahkan waktu memperoleh slot node, termasuk yang paralel, bukan durasi thread. Fallback dihitung
  di model asal; koreksi edit adalah percobaan Executor setelah hasil sebelumnya tak terbaca atau tak bisa diterapkan.
  Putaran perbaikan dihitung terpisah saat verifikasi menjalankan tugas perbaikan.

**Perbandingan perubahan setara** memakai maksimal 200 thread terukur terbaru yang sudah berakhir dengan rencana
(termasuk rollback, bukan pembatalan). AIT hanya memasangkan konfigurasi berbeda pada project dan commit Git bersih
yang sama, dengan sidik prompt, brief, gambar, jenis pekerjaan dan cakupan pemeriksaan yang cocok. ID kasus dan
konfigurasi bukan teks prompt. Perubahan lokal, jeda untuk bertanya, atau konteks memory yang berbeda dapat mencegah
perbandingan. Jenis *API + UI* adalah perkiraan dari layer `Entry` dan `UI` file rencana; edit satu file dihitung
tersendiri. Untuk membandingkan, gunakan project uji bersih yang sama, kembalikan kode dan konteks ke kondisi awal,
ubah konfigurasi node, lalu ulangi permintaan dan pemeriksaan yang sama. Membuka laporan tidak mengulang pekerjaan.

**Lolos pertama** = perubahan yang semua tugas rencananya berhasil dan pemeriksaannya lulus tanpa putaran perbaikan,
dibagi perubahan dengan hasil pemeriksaan yang meyakinkan. Satuan satu perubahan, bukan satu file: build atau review
bersama tidak memberi putusan per file. Tanpa hasil dilaporkan terpisah, bukan nol persen. Perhatikan jumlah sampel,
putaran perbaikan, antrean, waktu sampai jawaban dan token. Benchmark per perubahan ini tidak memilih Executor.

**Alur kerja** di rincian model menampilkan waktu hingga tugas pertama dimulai (tanpa jeda menunggu developer),
jalur dependensi terlama berdasarkan durasi tugas, dan total waktu slot Executor thread yang tidak terpakai.
Untuk thread yang pernah dijeda, metrik penjadwalan menggambarkan segmen eksekusi pertama. Jumlah pembacaan
mencakup operasi lokal yang dapat dipakai ulang. Karakter konteks ulang bukan estimasi token atau biaya yang
hemat. Rasio token per tugas berhasil memakai token tercatat dari semua peran sampai jawaban awal.

**Jalankan tes sintetis** tetap tersedia untuk memperkirakan waktu model satu perubahan kecil tanpa menjalankan
thread. Tiap model dan ukuran konteks dipanggil 3 kali (Planner dan Tools Node sekitar 30.000 token, node lain 6.000).
Mediannya dikalikan perkiraan jumlah panggilan per node. Cache prompt sengaja tidak dipakai; build, test, dan antrean
AIT tidak dihitung. Satu tes bisa memakai sekitar 200.000 token.

### Pemilihan Executor

Di **Node**, pilih mode untuk semua proyek. **Capacity** (bawaan) membagi tugas berdasarkan slot dan prioritas. **Recommendation** mencatat saran tanpa mengubah pilihan. **Adaptive** mengikuti saran bila model siap dan slot tersedia. Jika bukti kurang, AIT memakai kapasitas. Adaptive memperhitungkan slot bersama per CLI, mengurangi tugas baru saat antrean panjang, timeout atau pembatasan provider, lalu menaikkan paralelisme bertahap setelah tugas berhasil. Pekerjaan yang sudah berjalan tidak dihentikan.

Profil membandingkan hingga 200 thread awal dalam 30 hari untuk proyek dan konfigurasi Executor yang sesuai. Bahasa dan stack diperkirakan dari file, kompleksitas dari panjang instruksi dan dependensi. Bobot sampel berkurang setengah tiap 14 hari. Jawaban yang dikoreksi, pemeriksaan tak pasti dan rollback bukan nilai lolos pertama. Koreksi dan rollback dapat membatalkan rekomendasi. Jika semua pemeriksaan sebanding lulus, AIT mempertimbangkan koreksi yang lebih jarang, lalu waktu minimal 15% lebih singkat, lalu token minimal 15% lebih rendah bila waktu tidak lebih dari 15% di atas yang tercepat. Build atau review bersama bukan putusan untuk setiap file.

AIT membandingkan satu hasil per thread, jenis, model dan pemeriksaan sebanding. Syarat: model aktif berbeda, minimal 8 thread sebanding masing-masing, unggul minimal 15 poin persentase, interval Wilson 90% tidak bertumpuk dan tidak ada kelompok yang memenuhi syarat tetapi bertentangan. Riwayat bukan eksperimen terkontrol. Lihat keputusan saat tugas dimulai di log thread.

### Aturan pemilihan node

Bawaan: **Mode manual**. Jika [grup node](05-menu.md#node) aktif, hanya anggotanya yang menerima pekerjaan biasa, termasuk anggota yang nonaktif dalam mode manual. Prioritas mengikuti grup. Kombinasi yang sudah dipakai oleh giliran berjalan tidak berubah saat Anda beralih grup. Model, instruksi, paralelisme, delegasi tool, dan cadangan tetap milik node dan berlaku di semua grupnya. Cadangan eksplisit di luar grup tetap dapat mengambil alih, tetapi tidak menerima skill grup. Tools Node di luar grup mengembalikan tool ke Planner.

Skill pribadi masuk lebih dulu, lalu skill grup yang belum ada, dengan batas gabungan 10 skill unik per anggota. **Lepas semua** di editor node hanya melepas skill pribadi. Menghapus sumber melepas skill dari node maupun grup. Preset dan ekspor/impor profil penyiapan memakai konfigurasi manual; daftar grup, catatan, dan pilihan aktif disimpan di instalasi ini saja.

- **Planner**: node aktif dengan prioritas terkecil yang dipakai. Bila ia kena rate limit, yang mengambil alih adalah
  [node cadangan](#node-cadangan) yang dipilih untuknya, bukan otomatis planner aktif berikutnya.
- **Wrapper**: hanya satu yang dipakai — node aktif dengan prioritas terkecil.
- **Executor**: kecuali bila Adaptive memilih model unggul, tugas diberikan ke executor dengan slot kosong terbanyak, lalu
  prioritas terkecil, lalu bergiliran.
- **Wrapper** juga dipakai untuk ekstraksi memory, dan menjadi model passthrough bila *Model passthrough* diset
  otomatis.
- **Context Keeper**: node aktif dengan prioritas terkecil meringkas percakapan CLI setelah tiap thread.
  Tanpa node ini, Wrapper yang meringkas.
- **Tools Node**: tidak dipilih lewat prioritas; dipakai hanya oleh planner yang mendelegasikan tool kepadanya.
- **Reviewer**: node aktif dengan prioritas terkecil memeriksa hasil executor (diff, kontrak, hasil build) di setiap
  putaran verifikasi. Tanpa node ini, verifikasi hanya memakai build. Model yang teliti lebih penting daripada model
  yang cepat: setiap temuannya memicu tugas perbaikan.
- **Tester**: node aktif dengan prioritas terkecil. Dipakai untuk menilai unit test yang gagal setelah perubahan
  (project dengan [katalog unit test](#unit-test-project)), dan untuk testing aplikasi bila planner yang dipakai
  menyalakan *Auto Testing* (lihat [Auto Testing](#auto-testing-node-tester)).

### Kesehatan model

Halaman **Node** menampilkan hasil terakhir per ID model atau combo, termasuk model CLI, penulis wiki dan Skill
Orchestrator. Semua peran dengan ID yang sama berbagi status selama server berjalan. Ini bukan status setiap akun
di balik combo. 9router yang online belum membuktikan model bisa menjawab. Membuka halaman tidak menguji model.

- Kartu menunjukkan waktu terakhir berhasil, jumlah gagal beruntun, jenis dan waktu kegagalan terakhir, serta waktu
  untuk mencoba lagi. Satu panggilan dihitung setelah percobaan ulang internal. Pembatalan dan kesalahan isi permintaan
  tidak menambah hitungan. Perubahan ke status dijeda, perlu akses, atau pulih dicatat di log aktivitas.
- **Perlu akses**: perbaiki API key di Pengaturan jika ditolak 9router, atau sambungkan kembali provider/CLI,
  lalu klik **Test**. Panggilan otomatis ditahan sampai tes berhasil. Mengganti alamat atau memasukkan ulang key
  9router menghapus status model router, bukan status CLI. Restart menghapus semua status.
- **Dijeda**: batas pemakaian (429) atau dua gangguan beruntun (timeout, koneksi putus, error server) menahan
  permintaan selama 60 detik. Jika ada waktu tunggu positif dari server (`Retry-After` atau `retry-after-ms`),
  waktu itu berlaku sejak kegagalan terakhir, termasuk pada gangguan pertama. Test juga mematuhi waktu tunggu.
- Setelah jeda, satu permintaan berikutnya menguji pemulihan. Tidak ada panggilan terjadwal untuk mengetes model.
  **Test** mengirim permintaan singkat langsung ke model tanpa memakai cadangan dan dapat memakai token.
- Executor mendahulukan model yang tidak dijeda sebelum membandingkan slot dan prioritas. Panggilan lewat node
  mengikuti rantai cadangan yang dipilih bila model tidak tersedia. Penolakan key 9router tidak memicu perpindahan.
  Ringkasan modul yang tertunda tetap bisa diproses pada putaran berikutnya. Penerusan HTTP mentah ke 9router
  di luar orkestrasi tidak termasuk pemeriksaan ini.

### Node cadangan

Setiap node bisa diberi satu **node cadangan** di form node (opsional). Alurnya:

1. Panggilan ke node gagal dengan error yang berarti "model sedang tidak tersedia": rate limit **429**, timeout
   **408**, atau error server **5xx**. Panggilan yang tidak menerima data sama sekali dari 9router selama 3 menit
   (koneksi menggantung setelah jaringan putus) juga dihitung timeout 408, tanpa menunggu *Request timeout* habis.
2. 9router lebih dulu mencoba ulang dengan jeda (seperti sebelumnya). Pengecualian: panggilan yang habis oleh
   *Timeout (detik)* padahal model masih menulis (jawaban atau thinking yang sangat panjang) **tidak** diulang ke model
   yang sama, karena input yang sama hampir pasti habis lagi; panggilan itu langsung ke node cadangan bila ada.
3. Bila tetap gagal, panggilan yang **sama** dikirim ke node cadangan. Untuk planner dan executor, percakapan
   dilanjutkan dari titik terakhir, tidak diulang dari awal. Bila node cadangan juga gagal dan punya cadangan sendiri,
   rantainya diikuti terus. Setiap node paling banyak dicoba sekali per panggilan.
4. Peralihan tercatat di aktivitas dan progres, mis. *Executor T2 `model-a` tidak tersedia (rate limit 429), beralih
   ke `model-b`…*. Kolom executor di tabel tugas menampilkan node yang benar-benar mengerjakan.
   Slot Executor asal dilepas sebelum menunggu cadangan. Setiap panggilan koreksi mengambil slot node terakhir
   yang menjawab. Batas paralel tiap node dan batas tugas thread tetap berlaku. Tidak ada fallback setelah delta pertama.

Aturannya:

- Node cadangan harus ber-role sama, tidak boleh node itu sendiri, dan rantainya tidak boleh berputar (A → B → A
  ditolak saat menyimpan).
- Node cadangan **boleh nonaktif**. Node nonaktif tidak menerima pekerjaan biasa, sehingga cocok sebagai cadangan murni
  yang hanya dipakai saat dibutuhkan.
- Error lain (mis. 400 request tidak valid, 401 key salah) tidak memicu peralihan, karena node lain kemungkinan besar
  akan gagal dengan cara yang sama.
- Berlaku untuk semua peran: Planner, Executor, Reviewer, Tester, Wrapper, Context Keeper, serta ekstraksi memory
  (memakai node Wrapper).
- Menghapus node, atau mengubah role-nya, otomatis melepasnya dari node lain yang memakainya sebagai cadangan.
- Sebelum fitur ini ada, planner aktif otomatis menjadi cadangan satu sama lain. Saat update, migrasi mengisi node
  cadangan planner yang sudah ada sesuai urutan prioritas, jadi perilakunya tetap sama dan sekarang bisa diubah.
- Tombol **Terapkan ke semua node se-role** di form node menjadikan pilihan cadangan itu milik **seluruh** node ber-role
  sama sekaligus, lewat `PUT /api/nodes/{id}/fallback` (satu transaksi: bila salah satu rantai berputar, tidak ada yang
  berubah). Node yang dipilih sendiri tidak ikut diubah, sehingga rantai yang dimulainya tetap; pilih *Tidak ada* lalu
  klik tombolnya untuk melepas cadangan seluruh role itu. Node disimpan lebih dulu, jadi tombol ini tidak menunggu
  *Simpan*.

### Tools node planner

Output tool planner (isi file dari `read_file`, hasil `search_text`/`find_references`, dst.) masuk ke percakapan
planner dan **dikirim ulang ke model planner di setiap langkah berikutnya**. Satu `read_file` 600 baris di langkah 3
ikut terbayar lagi di langkah 4, 5, … sampai `submit_plan`. Tools node memindahkan pekerjaan itu ke model murah:

1. Buat node ber-role **Tools Node** dengan model murah yang **mendukung tool calling**.
2. Edit node Planner → bagian **Delegasi tool ke tools node**: untuk tiap tool, pilih *Planner langsung* atau tools node.
   Baris **Semua tool** + tombol **Terapkan ke semua** mengisi seluruh pilihan sekaligus (mis. semua tool ke satu tools
   node), lalu klik **Simpan**.
3. Tool yang didelegasikan **dihapus** dari daftar tool planner. Sebagai gantinya planner mendapat tool
   `investigate(question)` (plus `agent` bila ada lebih dari satu tools node). Tools node menjalankan tool-nya sendiri dalam
   loop (maks 12 langkah), lalu mengembalikan **temuan ringkas** — fakta dengan `path:baris`, biasanya di bawah 1.500
   karakter (dipotong di 6.000). Tools node tidak menyalin kode: kode yang dibutuhkan planner persis (file yang akan
   diedit, pola yang ditiru) cukup disebut rentang barisnya di `excerpts`, lalu **AIT menyalin baris itu dari file**
   dan melampirkannya di bawah *Exact excerpts* (maks 8 rentang, 400 baris; secret tetap disamarkan seperti
   `read_file`). Teksnya persis dan model murah tidak perlu menulis ulang file, yang merupakan giliran paling lambatnya.
   Output mentah tool lain tidak pernah masuk ke konteks planner. Brief tools node
   memuat peta folder project (kedalaman 4, tanpa file) agar tidak menghabiskan giliran untuk `list_directory`/`find_files`,
   dan tools node diminta menjalankan semua pencarian/pembacaan yang independen dalam satu giliran. Planner mengutamakan
   rencana yang benar, lalu paralel: pertanyaan yang independen dikirim sekaligus dan dibagi per area agar tidak membaca
   file yang sama; pertanyaan yang bergantung pada jawaban sebelumnya tetap berurutan.

Tools node juga bisa memegang `run_command` dan `web_fetch` dalam mode **baca saja**: perintah baca saja (curl GET ke
localhost, git read, cek versi) dan host yang sudah diizinkan jalan, sisanya tidak dijalankan dan dilaporkan ke planner.
Planner tetap memegang `run_command` untuk meminta izin; tools node tidak pernah menghentikan thread untuk izin.

| Tool | Saran |
|---|---|
| `read_file`, `search_text`, `find_references` | Delegasikan — output terbesar, paling boros di planner. |
| `list_directory`, `find_files`, `read_thread`, `read_memory` | Opsional; delegasikan bila sering panjang di project Anda. |
| `find_symbol`, `search_memory` | Biarkan di planner — hasilnya pendek, panggilan `investigate` justru lebih mahal. |
| `git_diff`, `git_show` | Delegasikan bila Anda sering meminta review perubahan — diff bisa panjang. |
| `git_status`, `git_log`, `git_blame` | Biarkan di planner — hasilnya pendek. |
| `run_build` | Biarkan di planner kecuali Anda ingin daftar error dirangkum tools node. |

`ask_user` dan `submit_plan` tidak bisa didelegasikan. `code_outline` dan `function_calls` juga tidak: hasilnya
pendek, jadi selalu ada di planner supaya ia melihat kerangka kode lebih dulu dan bertanya ke tools node dengan file,
member, dan rentang baris yang tepat. Tools node yang memegang `read_file` otomatis ikut mendapat kedua tool ini.

Aturannya:

- Satu tool hanya ke satu tools node per planner; satu planner boleh memakai beberapa tools node (mis. satu untuk baca
  kode, satu untuk memory). Beberapa `investigate` dalam satu langkah berjalan paralel, dibatasi *Max paralel* tools node.
- Dengan **Planner baca langsung** menyala, tool yang didelegasikan tetap ada di daftar tool planner di samping
  `investigate`, sehingga perubahan kecil tidak menunggu tools node. Saat *Batas baca langsung* tercapai, planner
  mendapat pesan untuk memakai `investigate`; daftar tool-nya tidak berubah agar cache prompt provider tetap cocok.
- Tools node **nonaktif** = tool-nya kembali dijalankan planner sendiri (banner node memberi catatan). Cara cepat
  membandingkan hasil dengan dan tanpa tools node.
- Tools node memakai [node cadangan](#node-cadangan) ber-role Tools Node bila kena rate limit. Bila tetap gagal, planner
  menerima error dan melanjutkan dengan yang sudah ia ketahui.
- Menghapus tools node atau mengubah role-nya melepas semua delegasi ke node itu; mengubah role planner menghapus
  delegasinya.
- Trade-off: planner hanya melihat apa yang dilaporkan tools node. Pakai model tools node yang teliti menyalin nama dan
  nomor baris; model yang terlalu lemah membuat planner bertanya ulang (lebih banyak langkah).
- Token tools node dicatat terpisah (*Token tools node* di detail thread) dan ikut dalam total token thread.

### Alur kerja node

Untuk contoh per thread, pilihan konfigurasi, dan cara membaca hasilnya, lihat [Orkestrasi adaptif dan performa](13-orkestrasi-adaptif.md).

AIT memilih jalur **Cepat**, **Standar**, atau **Mendalam** dari file dan modul yang diketahui, lalu menilai ulang dari rencana. Jalur cepat memakai peta lebih ringkas; jalur mendalam meminta investigasi independen per area dan menjaga Wrapper bila dikonfigurasi. Ketiganya mempertahankan izin, build, review, unit test, dan Auto Testing yang berlaku. Tugas siap mendahulukan rantai dependensi terpanjang yang sudah diketahui sewaktu slot terbuka, termasuk saat batch baru datang lewat `commit_tasks`.

Untuk pertanyaan pasti, `investigate` dapat langsung menjalankan `lookup` lokal tanpa satu giliran model tambahan. Hanya tool baca yang sudah didelegasikan, maksimal delapan lookup per sesi planning aktif, dengan hasil yang dibatasi. Investigasi yang lebih luas tetap memakai Tools Node. Tools Node tanpa `read_file` tidak bisa meminta kutipan file lewat `report_findings`.

AIT dapat menyiapkan kerangka kode lokal dari file yang disebutkan tanpa meminta model lain. Kutipan tersamarkan dari file proyek yang tidak berubah dapat dipakai ulang untuk rentang yang tercakup, juga pada giliran berikutnya di sesi, proyek, workspace dan konteks keamanan yang sama. Pencarian identik hanya dibagi selama berjalan. Perubahan file atau kebijakan penyamaran membatalkan hasil terkait. Executor mendapat ringkasan dependensi yang berhasil. Reviewer dan Tester hanya menerima kutipan yang dirujuk sesuai anggaran masing-masing.

Planner bisa mengelompokkan dua atau tiga tugas kecil yang siap dan independen. Satu jawaban model dibagi per target; token dibagi tanpa dihitung ganda. Perubahan C# sederhana seperti penambahan properti, `using`, penggantian nama lokal dan namespace tipe lokal file bisa dilakukan tanpa model Executor jika prasyarat terpenuhi. Setiap file tetap melewati pemeriksaan, jurnal dan rollback biasa. Jika prasyarat berubah atau hasil tidak valid, AIT kembali ke eksekusi biasa. Koreksi menyesuaikan konteks, melanjutkan blok terpotong hanya bila aman, atau memakai cadangan terkonfigurasi dalam anggaran retry. Strategi yang berhasil disimpan sementara tanpa isi kode. Verifikasi memprioritaskan tes terdekat, pemanggil dan endpoint terkait, tanpa menghapus pemeriksaan wajib.

### Simulasi dan optimasi slot

Di **Node → Benchmark**, pilih thread dan coba 1–64 slot. Simulasi memakai durasi terekam, bukan prediksi kualitas atau kuota. Riwayat lama direkonstruksi bila memungkinkan. **Bandingkan langsung** memerlukan persetujuan: dua Executor non-CLI menerima tugas dan isi awal file yang disamarkan. Hasil hanya menunjukkan apakah edit bisa diterapkan di memori. Tidak ada penulisan proyek, eksekusi kode atau build.

**Optimasi slot** berlaku untuk seluruh mesin. **Pantau saja** (bawaan) mencatat beban, **Beri saran** menampilkan rekomendasi, **Otomatis** memerlukan persetujuan dan tidak melampaui batas pengguna. AIT menilai beban setelah enam eksekusi, mengurangi batas bila setidaknya sepertiga mengalami tekanan, dan menaikkannya bertahap saat pemeriksaan stabil. Penurunan tingkat kelulusan lebih dari 15 poin dengan minimal empat hasil dapat memulihkan batas sebelumnya. Riwayat menampilkan 20 perubahan terakhir. **Batalkan perubahan terakhir** memulihkan mode dan batas sebelumnya.

### Auto Testing (node Tester)

Dengan **Auto Testing** menyala di modal node Planner, perubahan yang lolos verifikasi langsung dicoba di aplikasi yang
sedang berjalan:

1. Planner menilai dari perubahannya **cara mengujinya** dan menuliskannya di rencana: `ui` (halaman), `api` (endpoint
   HTTP), atau `none` (tidak bisa dicoba dari luar), beserta URL aplikasi di localhost dan 1–6 skenario.
2. Setelah executor dan verifikasi selesai, node **Tester** menjalankannya:
   - **UI**: halaman dibuka di browser Playwright **non-headless** — jendela Edge/Chrome muncul di layar dan Anda bisa
     melihat tester mengisi form dan mengklik tombol;
   - **API**: request HTTP dikirim ke endpoint, dan **output-nya** (status, durasi, body respons) tampil di progres CLI,
     di jawaban akhir (*Output API*), dan di kartu *Testing* detail thread.
3. Hasil per skenario (lolos / gagal / tidak bisa dicek) masuk ke jawaban akhir; skenario gagal membuat status
   *Selesai sebagian*.

Yang perlu disiapkan:

- Tambah node ber-role **Tester** (model yang mendukung *tool calling*; default max paralel 1) lalu nyalakan
  *Auto Testing* di node Planner. Tanpa node Tester aktif, banner pipeline memberi catatan dan testing dilewati. Node
  yang sama menilai unit test yang gagal, jadi pakai model kuat (preset `AIT Tester` di Penyiapan).
- **Aplikasi yang belum jalan dijalankan AIT** untuk testing itu, lalu dihentikan lagi setelahnya: project ASP.NET Core
  (`dotnet run --urls <baseUrl>`), Laravel (`php artisan serve`), atau script `dev`/`start`/`serve` di `package.json`.
  Untuk stack lain, atau bila perintahnya khusus, tulis di `.aithread/project.json` (di-commit tim):
  `{ "run": "docker compose up web" }`. Aplikasi yang sudah Anda jalankan sendiri (mis. `dotnet watch`) dipakai apa
  adanya dan tidak dihentikan. Bila aplikasi tetap tidak menjawab, testing berakhir *tidak bisa dicek* dan bisa diulang
  lewat **🧪 Ulangi testing** di detail thread. Lihat [Menjalankan aplikasi](07-cara-kerja.md#menjalankan-aplikasi).
- Login: tidak perlu disiapkan. Bila aplikasi meminta login, tester **bertanya di chat**; balas
  `login <username> <password>` (akun uji) dan testing dijalankan lagi. Password tidak disimpan ke disk, tidak dikirim ke
  model, dan diingat selama sesi chat itu. Untuk thread dari Dashboard/Telegram, isi di modal **🧪 Ulangi testing**.
  Lihat [Login](07-cara-kerja.md#login).
- **Akun uji** (opsional, untuk alur multi-user seperti approval berjenjang): isi di Proyek > Detail → *Akun uji*
  (username, peran, atribut; tanpa password per akun) dan, bila perlu, *Password dev* (bawaan `Test@1234`). Tester
  berganti akun dengan `switch_user` dan memakai fitur *login as* project bila terdeteksi. Lihat
  [Akun uji](07-cara-kerja.md#akun-uji-berganti-user).
- Hanya alamat `localhost`/`127.0.0.1`/`[::1]` yang boleh dites. Arahkan aplikasinya ke database pengembangan.

Detail alur, tool tester, dan batasannya: [Testing (Auto Testing)](07-cara-kerja.md#6-testing-auto-testing).

### Unit test project

Project yang punya unit test (xUnit/NUnit/MSTest, jest/vitest/mocha, pytest, PHPUnit, Maven/Gradle, Go, Rust) otomatis
memakai [katalog unit test](07-cara-kerja.md#unit-test): thread pertama mendaftarkan test-nya, lalu setiap thread
menjalankan test yang terkait sebelum dan sesudah perubahan. Tidak ada switch global; pengaturannya per project di
[Proyek > Detail → Unit test](05-menu.md#unit-test) dan berlaku untuk semua developer project itu (lewat project
key, jadi project butuh key — lihat [Project key](06-memory.md#berbagi-memory-antar-developer-project-key)).
Project yang **belum punya test project** juga ikut: bila sebuah perubahan butuh test baru, planner membuatkan test
project-nya sekalian (lihat [Keputusan planner](07-cara-kerja.md#keputusan-planner)). Dengan Auto Testing aktif,
perubahan di background job atau yang efeknya di sistem eksternal selalu dicek dengan unit test dry-run (lihat
[Background job dan sistem eksternal](07-cara-kerja.md#background-job-dan-sistem-eksternal)).

Yang perlu disiapkan:

- **Runner bisa jalan di mesin ini**: .NET SDK (atau Visual Studio untuk `vstest.console` project .NET Framework lama,
  yang assembly test-nya sudah di-build), `npm install` (jest/vitest/mocha di `node_modules`), `composer install`
  (`vendor/bin/phpunit`), Python dengan pytest (virtualenv `.venv`/`venv` dipakai bila ada), Maven/Gradle (atau
  wrapper `mvnw`/`gradlew`), Go, Cargo. AIT tidak menginstal paket; suite yang tidak bisa jalan tampil dengan alasannya
  di kartu Unit test.
- **Node Tester** (model kuat) untuk menilai test yang gagal: regresi di kode, test baru yang salah, lingkungan, atau
  tidak stabil. Tanpa Tester, AIT langsung memperbaiki kode yang diuji test itu, dan banner pipeline memberi catatan.
- Test yang butuh database/jaringan/config yang tidak ada di mesin Anda tidak perlu dimatikan: hasilnya *dilewati*
  dengan alasan, bukan gagal.
- Untuk project yang kodenya tidak boleh disimpan di luar repository, matikan *Simpan snapshot test* (test yang hilang
  lalu hanya bisa ditulis ulang dari skenarionya).

### Cara kerja *Max paralel*

Setiap panggilan model ke sebuah node memakai satu slot; bila semua slot terpakai, panggilan berikutnya menunggu.
Slot dibagi di antara semua thread yang sedang berjalan (beberapa project sekaligus).

| Peran | Yang memakai slot |
|---|---|
| Executor | Satu tugas selama dikerjakan, termasuk retry. Executor dengan 6 slot mengerjakan maksimal 6 tugas serentak. |
| Planner | Satu slot per panggilan model; slot dilepas saat planner menjalankan tool baca-kode. Dengan 2 slot, maksimal 2 thread menunggu jawaban planner bersamaan. |
| Wrapper | Satu slot untuk ringkasan akhir dan satu untuk ekstraksi memory tiap thread. |
| Context Keeper | Satu slot per pembaruan konteks sesi (sekali per thread dari CLI, di belakang). |
| Tools Node | Satu slot per panggilan model dalam sebuah `investigate`; dilepas saat tools node menjalankan tool. |

Selain itu, Pengaturan → *Maks paralel* membatasi tugas serentak **per thread**. Jumlah tugas yang benar-benar berjalan
bersamaan = nilai terkecil dari: tugas yang siap, *Maks paralel* per thread, dan total slot kosong semua executor.
Panggilan passthrough (request pendukung CLI) dan tombol *Test* tidak memakai slot.

### Biaya token planner

Planner bekerja lewat 9router (`/v1/chat/completions`, format OpenAI), dan setiap langkah mengirim ulang seluruh
percakapan. Bagian yang sama dengan langkah sebelumnya dilayani dari **prompt cache** provider, yang jauh lebih murah
daripada input baru:

- Model Claude (termasuk `cc/…`): 9router memasang `cache_control` sendiri di tools, system prompt, dan pesan
  assistant terakhir.
- OpenAI, DeepSeek, Gemini, dan sejenisnya: caching prefix otomatis di sisi provider.

AIT menjaga awal percakapan tetap sama agar cache terus cocok: daftar tool planner tidak berubah selama satu
thread, brief disusun dari bagian paling stabil (project, struktur) ke permintaan di akhir, dan pesan executor
diawali kontrak + ringkasan rencana yang sama untuk semua tugas. Tiap request juga membawa `prompt_cache_key`
`ait:<thread>:planner|tools|executor` agar provider (OpenAI/Codex) mengarahkan request yang awalnya sama ke cache yang
sama; model yang provider-nya menolak field itu otomatis dipanggil tanpa kunci (sekali tercatat di log). Detail thread
menampilkan porsinya, mis. *Token planner 120.000 (85% cache)*. Persentase 0 berarti provider tidak melaporkan cache
atau tidak memakainya.

Untuk menghemat lebih jauh:

- Turunkan Pengaturan → *Langkah planner*.
- Hindari model langganan `cc/…` (Claude via 9router) untuk planner; pakai model/combo yang kuotanya longgar.
- Tambahkan node Planner kedua dan pilih sebagai [node cadangan](#node-cadangan) planner utama.
- Delegasikan tool yang outputnya besar ke [tools node](#tools-node-planner) bermodel murah.

### Memilih model

| Peran | Kebutuhan | Saran |
|---|---|---|
| Planner | Paling cerdas, konteks besar, **wajib mendukung tool calling** (function calling). | Model kelas teratas yang Anda punya di 9router. Kualitas rencana & kontrak menentukan akurasi semua executor. |
| Executor | Murah, cepat, patuh format. | Model murah/gratis. Tambahkan beberapa node dari provider berbeda agar beban dan rate limit tersebar; combo memberi fallback otomatis. |
| Wrapper | Murah, bisa merangkum. | Model murah yang sama dengan executor cukup. |
| Tools Node | Murah, **wajib mendukung tool calling**, teliti menyalin path, nomor baris, dan identifier. | Model murah yang kuat di kode; konteksnya cukup untuk beberapa file sekaligus. |
| Tester | Teliti menilai diff dan kode test; **wajib tool calling** untuk Auto Testing. | Model kuat, sekelas planner: keputusannya menentukan apakah kode atau test yang diperbaiki. Hanya dipanggil bila ada unit test yang gagal atau Auto Testing berjalan. |
| Context Keeper | Murah, teliti menyalin nama file & identifier, konteks cukup untuk ±15 catatan thread. | Model murah yang rapi merangkum; tidak perlu tool calling. Jangan pakai model langganan Claude agar tidak memakai kuota. |

Tips:

- *Max tokens* executor harus cukup untuk seluruh output edit. Tugas `create` menulis file utuh — naikkan bila
  sering muncul "Output was cut off (max tokens)".
- Jika planner sering gagal membuat rencana valid, naikkan *Langkah planner* atau ganti ke model yang lebih kuat.
- Model planner yang tidak mendukung tool calling tetap dicoba: AIT membaca rencana JSON dari teks, dan bila
  tetap berupa teks biasa setelah dua kali diingatkan, teks itu dipakai sebagai jawaban langsung.

Contoh susunan (id model hanya ilustrasi — pilih dari dropdown sesuai provider Anda):

| Nama | Role | Model | Max paralel | Prioritas |
|---|---|---|---|---|
| Planner utama | Planner | model terkuat, mis. dari provider Claude Code | 2 | 1 |
| Executor A | Executor | combo murah | 6 | 10 |
| Executor B | Executor | model murah dari provider lain | 4 | 10 |
| Wrapper | Wrapper | model murah | 4 | 1 |

## Menu Skill

Menu **Skill** di sidebar (`/Skill`, dulu tab Pengaturan → Skill; link lama `/Setting#skills` dialihkan ke sini) berisi
Skill Orchestrator dan gudang skill offline. Cara kerjanya dijelaskan di
[Skill pada node](07-cara-kerja.md#skill-pada-node).

| Field | Default | Keterangan |
|---|---|---|
| Model Skill Orchestrator | otomatis | Model 9router yang memeriksa isi link saat skill ditarik dan yang mencarikan skill di modal Node. Juga bisa dipilih di menu Node (kolom Skill Orchestrator). *Otomatis* = model node Planner aktif dengan prioritas terkecil. |
| Batas karakter skill per node | 40000 | 4000–200000. Total isi skill yang ditempel ke system prompt satu node, dibagi rata antar skill. |
| Sumber skill | — | Tempel link lalu klik **Tarik skill**. Formatnya: repository GitHub/GitLab (boleh `/tree/<branch>/<folder>`), `owner/repo`, URL `.git`, file `.md`, atau halaman web. Status: *Antre* → *Mengunduh…* → *Dianalisis AI…* → *Siap*/*Gagal*. **Sync** menarik ulang; **Hapus** membuang sumber, skill-nya, dan foldernya, serta melepas skill itu dari node. |
| Gudang skill | — | Daftar skill dengan pencarian (nama, deskripsi, tag, sumber), jumlah node pemakai, dan tombol **Lihat** untuk isi serta file pendukungnya. |

**Simpan Skill** hanya menyimpan model dan batas karakter. Sumber diproses satu per satu di latar belakang, dan status
berubah langsung tanpa refresh. Folder gudang: `%LOCALAPPDATA%\AIThread\skills`, bisa diubah lewat
`AIThread:SkillsDirectory` di `appsettings.json`.

## Profil setup tim

Satu file JSON (format `aithread-setup` v1) berisi pengaturan yang dipakai bersama satu tim, supaya setup developer baru
tidak dimulai dari nol. Ketua tim mengatur AIT sekali lalu mengekspornya; developer lain mengimpornya dan hanya mengisi
secret miliknya sendiri.

| Bagian | Isi | Tidak ikut |
|---|---|---|
| Koneksi 9router | Base URL | API key |
| Proxy & orkestrasi | semua field tab *Proxy & orkestrasi* dan *Build & verifikasi* | proxy API key |
| Node | semua node: peran, model, temperature, token, paralel, prioritas, instruksi tambahan, aktif, node cadangan (nama), delegasi tool (nama tools node), skill (nama + link sumber) | — |
| Penyimpanan memory | provider, host, port, database, username, opsi tambahan untuk short, long, dan business memory. File SQLite di lokasi default ditulis sebagai *default* | password |
| Business memory | aktif, interval, model | nama developer |
| Skill | model Skill Orchestrator, maks karakter, link semua sumber skill | — |

Telegram (token dan chat) tidak pernah masuk profil.

**Export.** Penyiapan → *Export profil*, atau `AIThread.exe setup export tim.json` (instance harus berjalan).

**Import.** Penyiapan → *Import profil…*, atau `AIThread.exe setup import tim.json` (tambah `--yes` untuk tanpa konfirmasi):

1. **Pratinjau.** Daftar perubahan per bagian dibandingkan dengan komputer ini; tidak ada yang diubah. Bagian bisa dicentang
   atau dilewati.
2. **Secret.** Isi API key 9router dan password database yang dibutuhkan. Field yang sudah tersimpan untuk server yang sama
   boleh dikosongkan. Untuk server memory yang **berbeda**, password lama komputer ini tidak pernah dikirim ke sana: yang
   dipakai hanya password yang Anda ketik (kosong = tanpa password).
3. **Terapkan.** Urutannya: 9router → orkestrasi → penyimpanan memory → skill → node → business memory. Bagian yang gagal
   (mis. database memory tidak bisa dihubungi) dilaporkan, bagian lain tetap diterapkan. Perbaiki lalu import lagi.

| Aturan | Keterangan |
|---|---|
| Idempoten | Import ulang file yang sama hanya menerapkan yang berbeda; tanpa perbedaan, tidak ada yang berubah. |
| Node | Dicocokkan lewat **nama + peran** (huruf besar/kecil diabaikan). Node baru dibuat dulu, lalu node cadangan dan delegasi tool disambungkan lewat nama. Untuk node di profil, isi file yang berlaku (termasuk daftar skill). |
| Node lain | *Biarkan apa adanya* (default), atau *Nonaktifkan* agar pipeline persis sama dengan profil (node tidak dihapus). |
| Tautan yang hilang | Node cadangan atau tools node yang tidak ada di profil maupun di komputer ini dikosongkan, dengan peringatan. |
| Skill | Sumber skill baru ditambahkan lalu ditarik di latar belakang, jadi skill-nya belum ada saat import pertama. Import profil lagi setelah sumbernya *Siap* untuk memasang skill ke node. |
| Memory | *Salin memory yang sudah ada ke penyimpanan baru* (default aktif) sama dengan opsi di Pengaturan → Penyimpanan memory. |
| Versi | File dari AIT yang lebih baru (versi format lebih tinggi) ditolak; perbarui AIT dulu. |

Lanjut ke [Integrasi CLI](03-integrasi-cli.md).
