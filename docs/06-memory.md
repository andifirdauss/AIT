# 6. Memory

Memory membuat planner makin paham konteks bisnis dan teknis project dari waktu ke waktu, tanpa Anda mengulang
penjelasan.

## Catatan perubahan (project memory)

Project memory ditulis seperti sebuah `MEMORY.md`: yang disimpan adalah **apa yang berubah**, bukan fakta teknis
yang lepas-lepas. Isinya tiga jenis:

| Jenis | Isi | Jumlah |
|---|---|---|
| `Change` | Satu entri per thread: judul, fitur yang berubah, **file yang berubah**, validasi yang ditambah/diubah (`sebelum → sesudah`), flow yang ditambah/diubah, dan catatan (jebakan, keputusan, pekerjaan yang belum selesai). | Satu per thread |
| `Summary` | **Kondisi modul saat ini**: fitur, file utama dan perannya, validasi dan flow yang berlaku, catatan. Diperbarui dari entri `Change` modul itu. | Satu per modul (per project key) |
| `Lesson` | Pelajaran dari regresi yang diperbaiki dan diuji ulang, dengan nomor test dan thread sumber. | Maksimal lima per thread |

Contoh entri `Change`:

```markdown
### Tambah kolom Deskripsi di User
**Fitur:** User bisa mengisi deskripsi (opsional) saat tambah/edit user.

**File berubah:**
- `Views/User/Index.cshtml` (ubah) — input `#txtDescription`
- `wwwroot/js/pages/user.js` (ubah) — `saveUser()` mengirim `description`
- `Migrations/20261026_AddUserDescription.cs` (baru) — kolom `Users.Description nvarchar(500)`

**Validasi:**
- `Description` maks 500 karakter → "Deskripsi maksimal 500 karakter"

**Flow:**
1. `user.js` `saveUser()` → `POST /User/Save`
2. `UserService.Save` memvalidasi lalu `UserRepository.Upsert`

**Catatan:**
- Migrasi belum dijalankan di server dev.
```

- **Daftar file diambil dari file yang benar-benar diubah thread** (snapshot rollback), bukan dari model: file yang
  disebut model tapi tidak diubah dibuang, file yang diubah tapi tidak dijelaskan model tetap dicantumkan. Model hanya
  menulis judul, fitur, keterangan per file, validasi, flow, dan catatan. Formatnya ditulis AIT sendiri, jadi semua entri
  seragam.
- Isi ditulis dalam bahasa developer; identifier, path, nilai, dan pesan di dalam backtick.
- `Summary` hanya ada di long memory dan ditulis ulang otomatis — lihat [Ringkasan modul](#ringkasan-modul).
- Memory dengan jenis lama (`Pitfall`, `Rule`, `Flow`, …) dimigrasi ke `Summary` modulnya — lihat
  [Migrasi memory lama](#migrasi-memory-lama-ke-ringkasan-modul). Knowledge memory tetap memakai jenis lama.

## Isi satu memory

| Bagian | Fungsi |
|---|---|
| **Label** | `[Area ·] Modul · Layer · Jenis`, mis. `User · Logic · Rule`; memory yang membahas beberapa modul: `Order+Invoice · Logic · Flow`. Lapis pertama pencarian: planner menyaring berdasarkan modul (dan bila perlu layer/jenis). |
| **Keyword** | Maks 16 kata, mis. `Description, Deskripsi, UserValidator`. Lapis kedua: di dalam hasil lapis pertama, mana yang memuat istilah yang dicari. |
| **Deskripsi** | Penjelasan mandiri berupa baris-baris berlabel sesuai jenis (lihat [Format deskripsi](#format-deskripsi)), maks ±700 karakter. Untuk project memory berisi path file dan identifier dalam backtick. Hanya dibaca setelah lolos dua lapis. |

Semua bagian label dan keyword ditulis **PascalCase**, dinormalisasi oleh AIT (bukan dipercayakan ke model):
`user dto` → `UserDTO`, `api client` → `APIClient`, `users` → `Users`. Singkatan ditulis kapital semua: daftar bawaan
(API, DTO, UI, SQL, DB, ID, URL, JSON, …) ditambah kata 2–3 huruf yang memang ditulis kapital (`TO`, `PO`, `SKU`); daftar bisa
ditambah lewat `AIThread:MemoryAcronyms`. Identifier dari kode tetap seperti aslinya (`UserDto`, `UserBL`), hanya huruf
pertamanya dibesarkan.

**Nama modul** sering berupa singkatan, jadi bagian yang ditulis kapital selalu dipertahankan, berapa pun panjangnya:
`MKPP` tetap `MKPP` (singkatan penuh), `KlaimDF` / `Klaim DF` → `KlaimDF` (PascalCase + singkatan). Yang ditulis huruf
kecil semua hanya diberi huruf besar di depan (`klaimdf` → `Klaimdf`), karena AIT tidak bisa menebak singkatannya. Nama
yang kurang tepat diperbaiki lewat [ganti nama modul](#daftar-modul--gabung-modul).

### Format deskripsi

Deskripsi ditulis per baris. Tiap baris diawali label tetap sesuai jenis, dalam bahasa developer. Bagian yang kosong boleh dilewati.

| Jenis | Urutan label |
|---|---|
| Pitfall | Masalah · Penyebab · Solusi · Lokasi |
| Rule | Aturan · Ditegakkan di · Pengecualian |
| Flow | Pemicu · Langkah (bernomor) · Hasil · Lokasi |
| Convention | Konvensi · Contoh · Alasan |
| Architecture | Komponen · Hubungan · Alasan |
| Pattern | Masalah · Solusi · Kapan dipakai |

- Identifier, path, key konfigurasi, nilai, dan pesan ditulis dalam backtick.
- Sebut nama, bukan "ini" atau "bug tadi".
- Tulis faktanya, bukan cerita thread.
- Knowledge memory tanpa path atau identifier project.

Contoh (Rule):

```text
Aturan: `TokenBadge` selalu lebar 24 kolom agar `[` dan `]` sejajar.
Ditegakkan di: `src/AIThread.Service/Orchestration/ClientProgress.cs`, `WithBadge`.
Pengecualian: badge tidak muat di sisa baris, pindah utuh ke baris baru rata kanan.
```

Memory lama tetap dengan format bebas. Format ini berlaku untuk memory yang diekstrak setelahnya.

### Modul

Fitur atau entitas bisnis (`User`, `Invoice`, `TransferOrder`), sama untuk semua layer fitur itu: `UserController`,
`UserBL`, `UserRepository`, dan `Views/User/Index.cshtml` semuanya modul `User`. Untuk knowledge memory, modulnya adalah
teknologi atau domain (`EFCore`, `Redis`, `Auth`). Modul diambil dari [daftar modul](#daftar-modul--gabung-modul) project
yang sama dengan modul wiki bisnis, dan untuk project memory diturunkan dari [peta kode](#peta-kode) file yang dibahas.

Satu memory punya satu **modul utama** dan boleh punya sampai 3 **modul lain** bila fakta yang sama memang membahas
beberapa modul (mis. alur posting `Order` yang membuat `Invoice`). Filter modul di menu Memori, pencarian planner, peta
memory, dan jumlah memory per modul ikut menghitung modul lain itu. Modul utama tersimpan di kolom `Module` (dibaca juga
oleh AIT versi lama), modul lain di kolom `ExtraModules`.

### Layer

Peran file di codebase-nya sendiri, bukan posisinya di FE atau BE. Satu memory boleh punya beberapa layer (memory alur).

| Layer | Peran | Contoh |
|---|---|---|
| `UI` | Tampilan & interaksi | `.cshtml`, component React/Vue, CSS, `pages/*.js` |
| `Entry` | Pintu masuk request/perintah | controller, route, handler, CLI command, consumer |
| `Logic` | Aturan & proses bisnis, klien keluar | service, BL, validator, store, API client |
| `Data` | Penyimpanan & bentuk data | repository, DbContext, migration, query, entity, DTO |
| `Infra` | Wiring, konfigurasi, build | `Program.cs`, DI, `appsettings`, Dockerfile, CI |
| `Test` | Pengujian | `*Tests.cs`, `*.spec.ts` |

### Jenis

Project memory baru berupa `Change` (catatan perubahan), `Summary` (kondisi modul), atau `Lesson` (pelajaran regresi) — lihat
[Catatan perubahan](#catatan-perubahan-project-memory). Jenis di bawah ini adalah format fakta dari versi sebelumnya,
masih dipakai knowledge memory; untuk project memory dilipat ke `Summary` modulnya.

Macam fakta yang disimpan. Ditentukan dengan pertanyaan **berurutan** — jawaban "ya" pertama yang dipakai, supaya kasus
ambigu selalu jatuh ke jenis yang sama:

1. Kesalahan atau jebakan yang harus dihindari (beserta solusinya)? → `Pitfall`
2. Syarat bisnis yang dipaksakan sistem (boleh, wajib, dihitung, divalidasi)? → `Rule`
3. Urutan langkah lintas komponen atau waktu? → `Flow`
4. Cara developer menulis kode di project ini? → `Convention`
5. Susunan/hubungan komponen atau alasan desain? → `Architecture`
6. Selain itu → `Pattern`

Knowledge memory hanya boleh `Pitfall`, `Pattern`, atau `Architecture` (tidak pernah `Change`/`Summary`). Satu memory satu jenis; fakta dengan dua jenis
dipecah jadi dua memory.

### Area

Aplikasi di repository yang berisi beberapa aplikasi (mis. `apps/web` React dan `apps/api` .NET): folder manifest
terdekat, tanpa awalan yang sama di semua area. Hanya diisi bila manifest-nya berbeda stack atau ada beberapa aplikasi di
`apps/`, `packages/`, `services/`, `projects/`; solusi .NET berisi beberapa project tetap satu aplikasi tanpa area.

## Tipe

| Tipe | Isi | Cakupan |
|---|---|---|
| **Project** | Aturan bisnis, validasi, alur data, arsitektur, konvensi, lokasi kode. | Project asalnya — semua clone-nya, di mesin developer mana pun (lihat [project key](#berbagi-memory-antar-developer-project-key)). |
| **Knowledge** | Pola teknis umum yang berguna di project lain, mis. "cache data master di Redis, refresh tiap 5 menit". | Semua project. |
| **Business** | Wiki bisnis per modul: requirement, aturan bisnis, status & alur, validasi, screenshot. Ditulis untuk pembaca non-teknis. | Project asalnya (per project key). Lihat [Business memory](#business-memory-wiki-bisnis). |

## Dua level

| Level | Penyimpanan | Umur |
|---|---|---|
| **Short** | Default: Garnet di dalam AIT (protokol Redis, tanpa TTL). Bisa diganti — lihat [Penyimpanan memory](#penyimpanan-memory). | Sampai berumur `ShortMemoryHours` (default 24 jam). |
| **Long** | Default: tabel `LongMemories` di database utama. Bisa diganti — lihat [Penyimpanan memory](#penyimpanan-memory). | Permanen sampai dihapus. |

<ol class="docs-flow" role="list">
  <li><strong>Thread selesai</strong><div>Model Wrapper menulis entri <code>Change</code> ke short memory (Garnet secara default).</div></li>
  <li><strong>Worker memindahkan entri ke long memory</strong><div>Setiap 10 menit, worker memindahkan entri yang melampaui batas umur (default 24 jam) ke database dengan ID yang sama.</div></li>
  <li><strong>Worker memperbarui ringkasan modul</strong><div>Dalam putaran yang sama, worker memperbarui entri <code>Summary</code>, dengan urutan node Tools, Wrapper, lalu Planner.</div></li>
</ol>

- Memory dipindah oleh worker, bukan oleh kedaluwarsa (TTL) — jadi tidak ada yang hilang walau aplikasi mati saat
  sebuah memory berumur 24 jam. Id tetap sama sehingga pemindahan aman diulang.
- Jika Planner membaca ID yang sama di kedua tempat saat pemindahan, ia memakai salinan long. Hasil pencarian dan
  daftar perubahan tidak berulang, dan setiap modul terkait menghitung entri itu sekali. Jika store long tidak
  bisa dibaca, salinan short yang masih tersedia tetap dipakai.
- Short memory bertahan saat AIT di-restart atau crash: Garnet mencatat setiap penulisan ke disk
  (`%LOCALAPPDATA%\AIThread\garnet\<port>`) sebelum dikonfirmasi.
- **Redis atau database memory eksternal tidak tersedia**: AIT memakai [salinan lokal](#bekerja-tanpa-koneksi-ke-penyimpanan-memory).
  Konsolidasi menunggu sinkronisasi; memory baru tetap short, bukan langsung menjadi long.
- Short memory dari project yang sudah dihapus berubah menjadi knowledge memory saat dipindah.

## Berbagi memory antar developer (project key)

Folder root project berbeda di tiap mesin (`D:\a\eep` di laptop Andi, `C:\src\eep` di laptop Budi), jadi memory
tidak diikat ke folder, melainkan ke **project key** yang sama untuk semua clone sebuah repository:

1. file `.aithread/project.json` di root repository, mis. `{ "key": "eep" }` — di-commit tim, selalu menang (file yang
   sama bisa memuat `"run"`, perintah menjalankan aplikasi untuk testing; lihat
   [Menjalankan aplikasi](07-cara-kerja.md#menjalankan-aplikasi));
2. **key manual** di menu Proyek → detail project (untuk repository tanpa remote);
3. **git remote** `origin` (atau remote pertama), dinormalisasi: `https://user:token@gitlab.com/Org/EEP.git`,
   `git@gitlab.com:org/eep.git`, dan `ssh://git@gitlab.com:22/org/eep` semuanya menjadi `gitlab.com/org/eep`
   (kredensial tidak pernah ikut). Worktree dan submodule (`.git` berupa file) mengikuti repository utamanya;
4. tanpa semua itu: key **lokal** (`local:…`, dari path folder) — memory hanya ada di mesin ini. Menu Project
   menandainya *key lokal — belum dibagi*.

AIT membaca file itu langsung (tidak menjalankan `git`) dan menghitung ulang key setiap kali project terlihat,
juga sekali saat start. Supaya long memory dari semua developer terkumpul di satu tempat, arahkan **Long memory**
(dan **Business memory**) semua developer ke database yang sama di Pengaturan → Penyimpanan memory. Short memory boleh
tetap lokal: setelah 24 jam ia pindah ke long memory bersama.

- Memory baru menyimpan key dan nama project-nya, sehingga tetap bernama walau project itu belum terdaftar di mesin
  Anda. Di menu Memori, memory dari developer lain ditampilkan atas nama clone project yang sama di mesin Anda.
- Memory dari versi lama (tanpa key) otomatis diberi key project-nya saat AIT start. Di store bersama, setiap
  developer mengisi baris miliknya sendiri, jadi lama-lama semuanya terkunci ke key.
- Saat key project berubah dari **lokal** menjadi key bersama (remote, file, atau key manual ditambahkan), memory-nya
  ikut pindah. Memory di bawah key bersama tidak pernah dipindah, karena clone developer lain mungkin masih memakainya.
- **Menghapus project**: memory yang hanya ada di mesin ini ikut terhapus; memory di store bersama tetap disimpan untuk
  developer lain, kecuali Anda mengiyakan *hapus juga untuk SEMUA developer*. Bila clone lain dengan key yang sama
  masih terdaftar di mesin ini, memory pindah ke clone itu.
- Daftar modul, peta kode, dan [katalog unit test](07-cara-kerja.md#unit-test) project mengikuti aturan yang sama:
  ikut pindah saat key berubah dari lokal ke key bersama, dan ikut terhapus bersama memory-nya.

### Asal-usul git memory

Project memory yang lahir dari thread menyimpan **siapa** (identitas git developer, `Nama <email>`), **branch**, dan
**commit** tempat thread itu mulai. Nilainya diambil dari thread saat memory pindah ke long memory, jadi ikut terbaca
developer lain di store bersama dan ikut file export/import `aithread-memory`. Di menu Memori, branch tampil di bawah
tautan *thread* (arahkan kursor untuk author dan commit). Ke mana perubahan thread itu bergerak setelahnya (di-commit,
dibuang, di branch lain) tampil di halaman thread — lihat
[Status git perubahan thread](07-cara-kerja.md#status-git-perubahan-thread).

Knowledge memory dan memory dari versi lama tidak punya asal-usul git.

### Memory dan git

Status git perubahan thread dibagi ke tim lewat tabel `ThreadChanges` di database long memory (lihat
[Status git perubahan thread](07-cara-kerja.md#status-git-perubahan-thread)). Dari situ:

- **Menu Memori** menampilkan badge status perubahan memory di clone author-nya (*di-commit*, *di-push*, *dibuang*,
  *di branch lain*, …) di bawah tautan *thread*. Memory yang dirangkum dari
  [commit di luar AIT](07-cara-kerja.md#commit-di-luar-ait) menyebut *commit &lt;id&gt;* sebagai sumbernya.
- **Planner** memeriksa clone yang sedang dipakai:

  | Perubahan memory | Planner |
  |---|---|
  | Ada di branch yang sedang aktif (commit-nya ada di `HEAD`, atau semua blob-nya, mis. setelah squash merge) | Dibaca seperti biasa |
  | Di branch lain yang belum di-merge ke sini | Dibaca dengan tanda `(not in this branch: committed on <branch> by <author>)`, ditaruh setelah memory lain |
  | Belum di-commit atau di-stash di mesin author | Dibaca dengan tanda `(not in this branch: not committed yet …)`, ditaruh setelah memory lain |
  | Dibuang atau commit-nya hilang | Tidak dibaca |
  | Tidak diketahui (knowledge, memory lama, bukan repository git) | Dibaca seperti biasa |

- **Ringkasan modul** melewati perubahan `Discarded` atau `Lost`. Jika A dilewati lalu B yang lebih baru sudah
  dirangkum, AIT menyimpan ID A per modul, termasuk modul tambahan. Saat A kembali, worker memproses ulang A sampai B
  menurut urutan promosi, tanpa menunggu perubahan baru. Entri yang sudah dirangkum sebelum dibuang tidak otomatis
  dikeluarkan. Entri yang terlewat sebelum fitur ini aktif belum memiliki penanda pemulihan.

## Penyimpanan memory

Menu **Pengaturan → Penyimpanan memory** (`/Setting#memory`) menentukan di mana tiap level disimpan. Perubahan langsung
berlaku tanpa restart.

| Provider | Short | Long | Business | Field yang dipakai |
|---|---|---|---|---|
| Bawaan | Garnet di dalam AIT (`ConnectionStrings:Redis`) | Database utama (`ConnectionStrings:Default`) | Database utama | — |
| Redis | ✓ | — | — | host, port (6379), database = indeks (opsional), username (ACL Redis 6+), password |
| SQL Server | ✓ | ✓ | ✓ | host, port (1433), database, username/password — username kosong = Windows authentication |
| PostgreSQL | ✓ | ✓ | ✓ | host, port (5432), database, username, password |
| MySQL | ✓ | ✓ | ✓ | host, port (3306), database, username, password |
| Oracle | ✓ | ✓ | ✓ | host, port (1521), database = service name (mis. `FREEPDB1`), username, password |
| SQLite | ✓ | ✓ | ✓ | database = path file (kosong = `%LOCALAPPDATA%\AIThread\memory.db`) |

- **Opsi tambahan** ditambahkan ke connection string dan menimpa field di atas, mis. `SSL Mode=Require` (PostgreSQL),
  `Encrypt=True` (SQL Server), atau `ssl=true` (Redis, dipisah koma). Keyword yang tidak dikenal ditolak saat disimpan.
- **Test koneksi** memakai isi form tanpa menyimpan. Password kosong = memakai password tersimpan.
- Saat **disimpan**, AIT menghubungi store baru dan membuat database (bila belum ada dan user punya hak) serta
  tabel `ShortMemories`/`LongMemories`, atau `BusinessPages`/`BusinessPageRevisions`/`BusinessAssets` untuk business
  memory. Daftar modul, peta kode, dan riwayat gabung modul (`ProjectModules`, `CodeMapEntries`, `ModuleMergeLogs`)
  ikut tinggal di database long memory, jadi store bersama juga berbagi daftar modulnya. Begitu juga
  [katalog unit test](07-cara-kerja.md#unit-test) (`UnitTestCases`, `UnitTestRuns`, `UnitTestSettings`): developer yang
  memakai store bersama menjalankan test yang sama. Store yang tidak bisa dihubungi
  ditolak, jadi pengaturan lama tetap berlaku. Database eksternal tidak memakai migrasi EF; tabel dibuat sendiri pada
  pemakaian pertama, dan tabel dari versi lama otomatis mendapat kolom baru (`ProjectKey`, `ProjectName`, kolom label
  `Module`, `Layers`, `Kind`, `Area`, `Keywords`, `LabelVersion`, `LegacyLabel`, `ReviewReason`, `RelabelAttempts`) —
  user perlu hak `ALTER TABLE` sekali itu.
- **Salin memory yang ada** (default aktif) menyalin memory dari store lama ke store baru berdasarkan id, jadi aman
  diulang dan tidak menggandakan. Katalog unit test ikut disalin bersama long memory. Store lama tidak dihapus atau diubah. Tanpa salinan, memory lama tidak terlihat
  sampai provider dikembalikan.
- Password disimpan terenkripsi (ASP.NET Core Data Protection) dan tidak pernah dikirim balik ke browser.
- Short, long, dan business memory boleh memakai database yang sama; masing-masing punya tabel sendiri.
- Long memory di database eksternal tidak punya foreign key ke `Projects`: memory diikat ke project key dan menyimpan
  nama project-nya sendiri. Lihat [Berbagi memory antar developer](#berbagi-memory-antar-developer-project-key) untuk
  apa yang terjadi saat project dihapus.
- Menyalin business memory ke store yang sudah berisi wiki developer lain melewati halaman yang judulnya sudah ada di
  sana (dilaporkan sebagai peringatan), agar tidak ada halaman ganda.

### Bekerja tanpa koneksi ke penyimpanan memory

AIT otomatis menyimpan short memory (termasuk Garnet/Redis) serta long memory eksternal, daftar modul, peta kode,
dan riwayat merge di `%LOCALAPPDATA%\AIThread\memory-replicas`. Long memory bawaan sudah berada di database utama AIT.
Salinan SQLite dipisahkan menurut database AIT, tujuan, dan akun. Isinya dapat memuat informasi internal; lindungi profil
Windows ini dan jangan membagikan folder atau menghapusnya saat masih ada perubahan yang belum tersinkron.

- Saat koneksi atau VPN terputus, pencarian planner dan menu **Memori** memakai data lokal. Tambah, edit, dan hapus
  tetap tersimpan setelah restart. Komputer yang belum pernah tersinkron hanya memiliki data yang dibuat di komputer itu.
- AIT mencoba sinkronisasi saat mulai, setelah mengganti penyimpanan, lalu sekitar satu menit setelah tiap putaran.
  Perubahan tim terlihat setelah sinkronisasi. Bila entri yang sama berubah berbeda di kedua sisi, AIT mempertahankan
  versi masing-masing. Di **Pengaturan → Penyimpanan memory**, pilih **Bandingkan** untuk [menyelesaikan konflik](memory-conflicts.md) dengan memilih satu versi atau menggabungkan isinya. Jangan menghapus salinan lokal untuk memaksa sinkronisasi.
- Cek **Salinan lokal** di Memori atau Pengaturan. Kembalikan akses jaringan dan izin ke server yang sama. **Test koneksi**
  selalu menguji server asli. Mengganti tujuan tanpa menyalin data tidak mengirim perubahan tertunda ke tujuan lain;
  pilih lagi tujuan semula untuk melanjutkan sinkronisasi.
- Database utama AIT (`ConnectionStrings:Default`, biasanya LocalDB) tetap diperlukan untuk proyek dan thread.
  Wiki bisnis, data Git tim, katalog unit test dan akun uji tidak ikut disalin. Untuk ekspor memory tanpa server
  tes, gunakan `includeUnitTests=false&includeTestAccounts=false`. Akses model tetap mengikuti konfigurasi node.

## Kapan memory dibuat

Setelah thread selesai (minimal satu tugas berhasil, atau planner menjawab langsung):

1. AIT mengambil **file yang diubah thread** dari snapshot rollback-nya (`baru`/`ubah`/`hapus`). Tanpa snapshot (thread
   lama), file tugas yang berhasil dipakai.
2. File itu, file yang direncanakan, dan file yang disebut prompt dipetakan ke modul dan layer
   ([peta kode](#peta-kode); bila perlu menunggu model peta kode).
3. Model **Wrapper** membaca permintaan, rencana, kontrak, hasil tugas, daftar file yang berubah, jawaban akhir, peta
   kode, daftar modul, serta `Summary` dan 2 entri terbaru modul itu (supaya tidak mengulang), lalu menulis **satu**
   entri `Change`.
4. AIT menyusun teksnya (lihat [Catatan perubahan](#catatan-perubahan-project-memory)), menyamarkan secret, dan
   menyimpannya sebagai short memory. Modul dari model (dari daftar modul) atau, bila kosong, modul terbanyak dari file
   yang berubah; layer dan area dari peta kode.

**Selesai bukan berarti terverifikasi.** Ekstraksi dan penulis wiki menerima jumlah tugas utama yang berhasil,
status pembatalan, verifikasi, build, review, unit test, dan pengujian API/UI. Label verifikasi lulus tanpa pemeriksaan
nyata tidak cukup. AIT membedakan gagal, terhambat, dilewati, terhenti, belum dijalankan, dan hasil tidak diketahui.
Jika hanya API berhasil, catatan menyebut file yang berubah dan tugas UI yang belum selesai, bukan fitur lengkap.
Wiki memberi tanda *Perlu konfirmasi* pada isi dan ringkasan yang memakai bukti terbatas. Perubahan yang sudah
dibatalkan tidak dipakai untuk menulis halaman. Diskusi tetap dapat mencatat keputusan tanpa harus lulus build.

Thread yang **tidak mengubah file** (tanya-jawab, investigasi, review) hanya dicatat bila model menilai ada temuan
yang perlu diingat thread berikutnya — penyebab bug, keputusan, aturan atau flow yang tadinya tidak jelas. Selain itu
tidak ada entri. Thread tanpa project (project dihapus saat thread berjalan) tidak dicatat.
Proses ini berjalan di belakang dan tidak menunda balasan ke CLI.

## Pelajaran regresi

Contoh: test laporan tanggal akhir lulus sebelum perubahan, gagal setelah filter diubah, lalu lulus setelah
perbaikan di file yang sama. AIT mencatat kondisi, dugaan penyebab, ringkasan perbaikan dan putaran pengujian.
Yang terbukti adalah hasil test, bukan bahwa dugaan penyebab berlaku di semua laporan.

- Hanya test lama yang stabil, dengan baseline lulus dan satu sasaran perbaikan yang jelas. Perbaikan harus benar-benar
  mengubah kode dan test yang sama harus lulus di putaran berikutnya tanpa mengubah test. Hasil parsial, test yang
  dilewati atau tidak stabil, dan verifikasi gagal tidak memenuhi syarat. Penyembunyian secret harus aktif.
- Pelajaran langsung masuk long memory per `ProjectKey`, tanpa panggilan model tambahan. Pilih **Memori → Jenis →
  Lesson** untuk membaca atau menghapusnya. Tidak bisa dibuat atau diedit manual dan tidak dilipat ke ringkasan.
  Rollback menarik pelajaran thread itu. Bila store tidak bisa dihubungi, periksa peringatan log sebelum memakai
  salinannya di mesin lain. Gunakan hanya file impor tim yang dipercaya.
- Planner menerima hingga tiga pelajaran terkait. Setiap Executor menerima maksimal dua yang cocok dengan tugasnya.
  Nomor test, berkas, simbol, modul dan kata kunci dipakai untuk memilih konteks, termasuk lintas file. Hasil yang
  diketahui hilang atau berada di branch lain tidak otomatis disisipkan. Ini konteks historis, bukan aturan permanen.

## Ringkasan modul

Setiap putaran worker konsolidasi (tiap `MemoryConsolidationIntervalMinutes`, default 10 menit), setelah short memory
dipindah ke long memory, AIT memperbarui `Summary` setiap modul yang punya entri `Change` baru di long memory:

- Model murah (node Tools, lalu Wrapper, lalu Planner) menerima ringkasan saat ini + entri baru (terlama dulu, maks 15
  per panggilan) dan menulis ulang kondisi modul: entri yang lebih baru menang, yang sudah diganti dihapus, duplikat
  digabung. Entri yang menyebut beberapa modul ikut ke ringkasan setiap modul itu.
- `Summary` punya id tetap per project key + modul, jadi beberapa mesin yang berbagi store tidak membuat ringkasan
  ganda. Kolom *dipindah ke DB* pada ringkasan berarti **waktu entri terakhir yang sudah dilipat**; entri setelahnya
  diproses di putaran berikutnya.
- Pemulihan yang memerlukan lebih dari 15 entri dilanjutkan per putaran. Ringkasan yang bisa dibaca tetap versi
  terakhir sampai seluruh pemulihan selesai. Kolom `LongMemories.SummaryReplayJson` menyimpan penanda dan draf
  internal agar proses bisa dilanjutkan setelah restart. Skema DB utama diperbarui lewat migrasi `ModuleSummaryReplay`;
  store eksternal menambahkan kolom saat dibuka.
- Entri `Change` tetap disimpan (riwayat); ringkasan hanya tambahan di atasnya.
- Modul yang digabung membawa ringkasannya masing-masing; keduanya dilebur menjadi satu pada putaran berikutnya.
- Maks 30 modul per putaran; sisanya menunggu putaran berikutnya. Tanpa node model aktif, ringkasan menunggu.
- **Bahasa ditentukan AIT**, bukan ditebak model — lihat [Bahasa memory](#bahasa-memory).

### Bahasa memory

Memory ditulis dalam Bahasa Indonesia atau Inggris, dan AIT yang menentukannya:

- Entri `Change`: bahasa permintaan developer (dan ringkasan rencana); bila tidak jelas (mis. hanya tempelan log),
  [bahasa tampilan](02-konfigurasi.md#bahasa-tampilan).
- Ringkasan modul: bahasa entri dan fakta yang dilipat, bila tidak jelas bahasa entri `Change` terbaru project, lalu
  bahasa ringkasan saat ini, lalu bahasa tampilan. Model diminta menerjemahkan isi lain ke bahasa itu.
- Judul bagian mengikuti bahasa isinya: *Fitur / File berubah / Validasi / Flow / Catatan* dengan aksi file
  `baru`/`ubah`/`hapus`, atau *Feature / Changed files / Validation / Flow / Notes* dengan `new`/`modified`/`deleted`
  (ringkasan: *kondisi saat ini* / *current state*, *File utama* / *Main files*). Bahasa tampilan tidak mengubah memory
  yang sudah tersimpan, karena memory dibagi ke anggota tim yang mungkin memakai bahasa lain.
- Jawaban yang ternyata berbahasa lain (mis. Vietnam) tidak disimpan; ringkasan yang terlanjur berbahasa lain ditulis
  ulang di putaran berikutnya.

## Migrasi memory lama ke ringkasan modul

Project memory berformat lama (`Pitfall`, `Rule`, `Flow`, `Convention`, `Architecture`, `Pattern`) yang sudah berlabel
dan punya project key dimigrasi otomatis oleh worker yang sama:

1. **Backup** sekali: semua long project memory ke
   `%LOCALAPPDATA%\AIThread\backup\memory-before-changelog-<waktu>.json` (format import menu Memori). Bila backup gagal,
   migrasi ditunda (ringkasan dari entri `Change` tetap jalan).
2. Per modul, fakta lama (maks 40 per panggilan) dilipat ke `Summary` modul itu bersama entri `Change` yang menunggu:
   `Rule` → validasi, `Flow` → flow, `Pitfall`/`Convention`/`Architecture` → catatan, dst.
3. Fakta yang sudah dilipat **dihapus** — isinya kini ada di ringkasan (dan di file backup). Ringkasan disimpan dan
   fakta dihapus dalam satu transaksi, jadi AIT yang berhenti di tengah tidak melipat fakta yang sama dua kali.

**Restart di tengah migrasi aman**: setiap modul yang selesai langsung tersimpan, dan setelah AIT start lagi migrasi
melanjutkan modul yang tersisa (paling lambat ±20 detik setelah start). Modul yang sedang diproses saat AIT berhenti
diulang dari awal. Progres keseluruhan (jumlah memory lama saat migrasi dimulai) disimpan di
`%LOCALAPPDATA%\AIThread\backup\memory-changelog-progress.json`; sisanya dihitung dari store, jadi kerja mesin lain
yang berbagi store ikut terhitung. File itu dihapus setelah semua memory lama selesai dimigrasi.

Memory lama yang belum berlabel dilabeli dulu oleh [migrasi label](#migrasi-label-memory-lama), lalu ikut dimigrasi.
Memory yang menunggu review tidak disentuh. Knowledge memory tidak dimigrasi.

Banner **Migrasi memory lama ke ringkasan modul** di menu Memori tampil selama masih ada memory lama yang menunggu:
progres keseluruhan `120/300 dimigrasi (40%)` dengan progress bar (bertahan setelah restart), yang menunggu dan di
berapa modul, jumlah ringkasan modul, yang masih di short memory, status (putaran yang berjalan `modul 3/12 (User)`,
menunggu node model, atau waktu putaran terakhir), pesan terakhir (mis. backup gagal), dan path backup. Banner diperbarui lewat SSE setiap modul selesai dan hilang sendiri setelah semuanya dimigrasi.

> **Store bersama**: AIT versi sebelum catatan perubahan tidak mengenal jenis `Change`/`Summary`. Bila long memory
> dipakai bersama tim, perbarui AIT semua developer.

## Cara planner memakai memory

<ol class="docs-flow" role="list">
  <li><strong>Filter modul, layer, dan jenis</strong><div>Ambil daftar memory yang sesuai.</div></li>
  <li><strong>Cocokkan keyword</strong><div>Cari entri yang memuat istilah di dalam daftar itu.</div></li>
  <li><strong>Baca entri terpilih</strong><div>Ambil deskripsi lengkap dengan <code>read_memory</code>.</div></li>
</ol>

1. Sebelum planner jalan, file dan class yang disebut prompt dipetakan ke modul (peta kode yang tersimpan + aturan;
   yang ragu dipetakan model di belakang tanpa menahan planner).
2. Brief planner berisi:
   - **Peta kode** file yang disebut prompt (`path: Modul · Layer`). Bila nama yang sama ada di beberapa solution
     (mis. template + sample), file diurutkan per solution, yang memuat paling banyak nama dari prompt lebih dulu (lalu
     yang paling dangkal), dan brief mendapat bagian `# The request's names are in several solutions` berisi tiap
     solution beserta nama yang dimiliki/tidak dimilikinya, agar planner memilih target dengan sadar (atau bertanya).
     Path di peta kode tersimpan yang tidak ada di clone ini (milik branch atau mesin lain dengan key yang sama)
     dilewati;
   - **Memory modul** (`# Module memory`), ditulis **utuh**, bukan hanya label: untuk maks 3 modul yang dibahas
     permintaan (dari peta kode, atau modul memory teratas hasil pencarian), `Summary` modul lalu 3 entri `Change`
     terbarunya (short maupun long), maks ±14.000 karakter. Tanpa modul: 3 entri `Change` terbaru project
     (`# Recent changes in this project`). Planner diminta mengikuti validasi dan flow di dalamnya kecuali permintaan
     mengubahnya, dan tetap membaca kode terbaru sebelum merencanakan perubahan;
   - **Peta memory**: tiap modul dengan jumlah memory per layer dan jenis, mis. `User (12): Logic 5 · Entry 3 | Rule 4 · Flow 3`;
   - **Indeks memory** (id + label + keyword, maks 25 baris, tanpa yang sudah ditulis utuh di atas; entri `Change` ikut
     tanggal dan judulnya, mis. `User · UI/Logic · Change "Tambah kolom Deskripsi di User" — Description, Deskripsi`): memory modul dari peta kode atau yang disebut prompt (nama
     atau alias modul), diurutkan berdasarkan keyword; ditambah short memory terbaru. Halaman wiki bisnis punya jatah
     sendiri (maks 8), memory lama yang belum berlabel juga (tanda `unlabeled`).
     Peta memory dan kedua ranking (20 relevan, 10 terbaru sebelum digabung) memakai satu pembacaan indeks long dan
     satu indeks wiki per brief bila tersedia. Detail modul dibaca terpisah; indeks tidak di-cache antar-thread.
3. `search_memory` menerima `module`, `layer`, `kind` (`Change`, `Summary`, atau jenis lama), dan `keywords`. Tanpa modul,
   modul yang disebut di keyword dipakai; bila lapis 2 kosong, seluruh isi lapis 1 dikembalikan supaya planner tidak buta.
   Untuk riwayat yang lebih lama dari 3 entri di brief, planner mencari `kind: Change` + keyword fitur; hasilnya juga
   memuat tanggal dan judul tiap entri.
4. `read_memory` membaca deskripsi (atau isi halaman wiki, gambar diganti keterangannya, maks 15.000 karakter); planner
   diminta membaca halaman modul sebelum mengubah perilakunya dan mengikuti aturannya.
   Jika `environment` tidak dikirim, `null`, atau kosong (termasuk hanya spasi), halaman berasal dari **wiki kerja**
   lintas branch. Untuk pertanyaan tentang ref tertentu, Planner
   dapat memanggil `read_memory(ids, environment)` dengan ID halaman bisnis dan nama environment, branch remote,
   ref, atau `production` untuk satu environment yang ditandai produksi. Bila target tidak jelas, ref tidak ditemukan,
   atau revisi belum memenuhi syarat, AIT tidak menggantinya dengan halaman kerja.
   Hasil thread dan output CLI mencantumkan judul, ID, versi, serta cakupan setiap halaman yang berhasil dibaca,
   dan alasan pembacaan yang gagal. Daftar ini menunjukkan sumber yang dilihat, bukan bukti bahwa semua aturan
   itu diterapkan atau sudah dirilis. Jika halaman yang relevan bertentangan dan tidak ada sumber otoritatif,
   Planner diminta meminta klarifikasi sebelum mengubah kode. Nomor versi hanya bisa dibandingkan pada halaman yang sama.
5. Setiap kali long memory dibaca, kolom *Dipakai* bertambah — penanda memory yang bernilai.

Pencocokan keyword **per token**, bukan substring: `UserValidator` cocok dengan `user`, `validator`, dan
`uservalidator`; `form` tidak cocok dengan `information`. Bentuk jamak `-s`/`-es` dianggap sama. Keyword yang dipakai banyak
memory project (mis. `Service`) bernilai kecil, keyword yang jarang (identifier) bernilai besar. Karena itu keyword
sebaiknya memuat istilah bahasa Inggris **dan** istilah yang Anda pakai sehari-hari, plus nama class yang relevan.

## Peta kode

Modul dan layer setiap file, diputuskan sekali lalu disimpan (per project key + path relatif root, jadi berlaku di mesin
semua developer) supaya file yang sama selalu mendapat jawaban yang sama.

<ol class="docs-flow" role="list">
  <li><strong>Cek peta file tersimpan</strong><div>Untuk file yang disebut prompt atau disentuh tugas, pakai kembali peta yang sudah ada.</div></li>
  <li><strong>Terapkan aturan bila belum ada peta</strong><div>Layer mengikuti akhiran, folder, atau ekstensi (Controller: Entry; BL/Service: Logic; Repository: Data; .cshtml: UI). Cocokkan nama tanpa kata peran dengan daftar modul, misalnya UserController ke User. Simpan hasil jika cocok.</div></li>
  <li><strong>Pakai model jika aturan belum cukup</strong><div>Urutan node: Tools, Wrapper, Planner. Satu panggilan per kelompok nama yang sama. Pilih modul yang ada bila cocok, lalu simpan hasilnya.</div></li>
</ol>

- Planner hanya menunggu langkah 1 dan 2. Langkah 3 berjalan paralel, dan ekstraksi memory menunggu hasilnya.
- File plumbing tanpa fitur (startup, konfigurasi, layout, helper) masuk modul `Core`.
- Tanpa node model aktif, modul diambil dari nama file.
- **Koreksi manual** dari menu Proyek → detail → *Peta kode* (*Atur file* / *Ubah*), atau lewat prompt: planner
  punya tool `set_module` ("anggap `UserBL` modul Account"). Koreksi manual tidak pernah ditimpa aturan atau model.
- **Scan** memetakan semua file sumber yang belum terpetakan (maks 3.000 file per scan; `bin`, `obj`, `node_modules`,
  `wwwroot/lib`, dsb. dilewati). Setiap file pasti mendapat entri (dari model atau nama file), jadi scan yang terputus
  (mis. AIT di-restart) dilanjutkan dari file yang belum terpetakan. Dijalankan otomatis saat migrasi label.
- Panggilan model berisi 40 grup file (per stem nama). Batch pertama jalan sendiri untuk mengisi daftar modul, sisanya
  3 panggilan sekaligus (tetap dibatasi *Max concurrency* node); hasilnya disimpan bergantian agar modul baru dari satu
  batch dipakai batch berikutnya, bukan dibuat ganda.

## Daftar modul & gabung modul

Satu daftar modul per project key (dan satu untuk knowledge memory), dipakai bersama label memory dan modul wiki bisnis.
Nama dicocokkan tanpa melihat huruf besar/kecil dan pemisah, lewat **alias** (nama lain/terjemahan, mis. `Pengguna`
untuk `User`), lalu bentuk jamak bahasa Inggris. Modul yang sudah digabung tetap tersimpan sebagai pengalih, jadi nama
lamanya masih diarahkan ke modul tujuan.

**Modul ganda** (terpisah tidak sengaja) dicari saat migrasi, setiap kali modul baru dibuat, dan lewat tombol *Cek
modul ganda*:

| Kondisi | Aksi |
|---|---|
| Nama sama dengan penulisan berbeda (huruf besar/kecil, pemisah, jamak) | Digabung otomatis ke modul yang lebih banyak dipakai |
| Model menilai sama dengan keyakinan ≥ 85% (terjemahan, nama lebih panjang, typo) | Digabung otomatis, tercatat, bisa dibatalkan |
| Model ragu | Saran di **Memori → Perlu review** (*Gabungkan* / *Bukan duplikat*) |

Menggabungkan modul memindahkan memory (short & long, label ikut ditulis ulang), peta kode, dan halaman wiki bisnis;
nama dan alias modul asal menjadi alias modul tujuan. Halaman wiki yang judulnya sudah ada di modul tujuan tidak
dipindah (dilaporkan di log). **Batalkan** di riwayat gabung modul (Proyek → detail) mengembalikan tepat baris yang
dipindah. Saran yang ditolak tidak diusulkan lagi.

**Ganti nama modul** (form memory: tombol *Ubah nama* di samping dropdown modul; Proyek → detail: field *Nama* di
*Atur*) juga bisa hanya mengganti huruf besar/kecil, mis. `Klaimdf` → `KlaimDF`. Memory (modul utama maupun modul
lain, label ikut ditulis ulang), peta kode, halaman wiki bisnis, pengalih modul yang sudah digabung, dan riwayat gabung
ikut berganti nama. Nama lama yang berbeda (bukan hanya huruf besar/kecil) disimpan sebagai alias. Nama yang sudah
dipakai modul lain (termasuk aliasnya atau bentuk jamaknya) ditolak — pakai *Gabungkan* untuk itu.

## Migrasi label (memory lama)

Memory dari versi sebelum label berstruktur (dan dari AIT versi lama developer lain di store bersama) dimigrasi
otomatis oleh worker saat AIT start lalu tiap `MemoryRelabelIntervalMinutes` (default 10 menit):

1. **Backup** semua short & long memory ke `%LOCALAPPDATA%\AIThread\backup\memory-before-labels-v1-<waktu>.json`
   (plus modul & label halaman wiki), sekali per versi label. Bila backup gagal, migrasi tidak jalan.
2. **Wiki bisnis**: modul halaman diselaraskan dengan daftar modul (mengisi daftar awal) dan label halaman dinormalisasi
   PascalCase. Isi halaman tidak diubah, tidak membuat revisi.
3. **Per project** terdaftar yang punya memory menunggu (yang paling banyak lebih dulu):
   - **Peta kode**: hanya file yang disebut deskripsi memory itu (path dan nama class, maks 10 per memory, maks 3 file
     per nama), dicari dengan satu kali jelajah folder project. Hanya itu yang dibaca saat relabel;
   - **Relabel** memory project itu, 20 memory per panggilan model: path/identifier di deskripsi dicocokkan ke peta
     kode dulu, model menentukan modul (dari daftar), layer, jenis, dan keyword. Label lama disimpan sebagai *label
     lama*. Setiap baris diklaim dulu (update bersyarat), jadi beberapa mesin yang berbagi store tidak memproses baris
     yang sama.
4. **Relabel sisa**: knowledge memory, memory project yang terdaftar di mesin lain, dan memory tanpa project key.
5. Memory yang modulnya tidak bisa ditentukan, atau gagal 3 kali, masuk **Memori → Perlu review**.
6. **Peta kode lengkap**: scan penuh semua project terdaftar (yang punya memory lebih dulu), setelah semua label
   selesai. Sekali per proses AIT; scan yang terputus dilanjutkan.
7. **Cek modul ganda** dan daftar **kandidat memory duplikat** (modul & jenis sama, keyword sangat mirip; hanya saran).

Banner *Migrasi label memory* menampilkan fase dan kemajuannya, mis.
`Peta kode: KN2018_KCO (1/5) · 12/40 file disebut memory`, `Relabel: KN2018_KCO (1/5)`, atau
`Peta kode lengkap: KN2018_KCO (1/12) · 363/1.700 file`.

Selama migrasi, memory lama tetap terlihat oleh planner sebagai `unlabeled` (dicocokkan dengan label lamanya). Kolom
`Label` lama tetap diisi gabungan `Modul · Layer · Jenis | keyword` supaya AIT versi lama yang berbagi store masih bisa
membacanya. Migrasi butuh node Tools node, Wrapper, atau Planner yang aktif; tanpa itu worker menunggu.

## Katalog aturan bisnis

Di **Memori → Bisnis**, pilih proyek lalu buka katalog aturan. Beri nomor tetap untuk tiap aturan pada halaman wiki. Contoh:

```markdown
1. **BR-PO-01** — Pesanan di atas Rp10 juta perlu persetujuan manajer. `file:src/Order.cs` `function:Order.Approve` `endpoint:POST /api/orders` `table:Orders` `column:Orders.Status` `UT-0001`
```

Cari di wiki kerja atau saring aturan tanpa tautan tes aktif. Hanya nomor tes tertulis yang dihitung; kandidat, hasil lulus, dan cakupan nyata berbeda. Perbaiki ID ganda pada halaman yang sama. Detail memuat referensi tertulis, lokasi yang tidak ambigu di clone ini, revisi halaman, thread atau commit sumber serta revisi wiki yang memenuhi syarat per ref Git. Ini bukan konfirmasi deployment. Pertahankan ID saat mengubah aturan; perbaiki tautan lewat wiki. Planner mendapat kutipan relevan, bukan seluruh katalog.

## Business memory (wiki bisnis)

Memory project dan knowledge ditulis untuk planner (label + deskripsi singkat). **Business memory** ditulis untuk
manusia: satu halaman per modul bisnis (mis. modul **TO — Transfer Order** di project EEP) yang menjelaskan apa yang
dilakukan sistem dan aturan yang diikutinya, sederhana dan ramah dibaca analis, tester, user bisnis, dan anggota tim
baru. Isinya Markdown dengan struktur tetap:

```
# TO — Transfer Order
> Pemindahan stok antar gudang.
## Tujuan
## Istilah            (tabel Istilah | Arti)
## Alur & status      (tabel Status | Arti | Pelaku | Berikutnya)
## Aturan bisnis      (bernomor: BR-TO-01, BR-TO-02, …)
## Validasi           (tabel Field | Aturan | Pesan)
## Tampilan           (screenshot dengan keterangan)
## Lokasi di kode     (opsional, path file saja)
```

### Cara wiki dibangun

<ol class="docs-flow" role="list">
  <li><strong>Thread selesai dan masuk antrean lokal</strong><div>Perangkuman berjalan sesuai interval (default 6 jam) atau lewat tombol Perbarui sekarang.</div></li>
  <li><strong>Model memilih halaman</strong><div>Kelompokkan thread menurut modul yang disentuh. Lewati perubahan teknis murni.</div></li>
  <li><strong>Model memperbarui halaman</strong><div>Gabungkan isi lama, thread baru, dan screenshot yang relevan.</div></li>
  <li><strong>Simpan ke business memory</strong><div>Halaman, revisi, dan gambar dapat dibagi ke developer lain lewat store bersama.</div></li>
</ol>

- Bahan tiap thread: permintaan developer, ringkasan rencana, kontrak nama, daftar perubahan file, dan balasan akhir.
  Maks 15 thread / ±60.000 karakter per putaran, maks 5 putaran per jalan.
- **Screenshot**: gambar yang Anda lampirkan di prompt (Claude Code, Codex, …) disimpan bersama thread, lalu diberikan
  ke penulis wiki. Gambar yang dipakai di halaman disalin ke store business memory; sisanya dibuang setelah thread
  dirangkum (atau setelah masa retensi log, default 14 hari). Model yang tidak bisa membaca gambar tetap menulis dari
  teksnya saja.
- Penulis wiki diminta mempertahankan isi lama (termasuk tulisan manual), hanya menulis fakta yang didukung thread,
  menandai yang meragukan dengan *(perlu konfirmasi)* atau *(needs confirmation)*, dan memakai bahasa halaman (halaman
  baru: bahasa permintaan developer, bawaan bahasa tampilan).
- AIT memeriksa seluruh pilihan halaman sebelum menulis. Jika respons bukan JSON yang valid, struktur target salah,
  ID halaman tidak dikenal, atau label thread tidak ada di batch, AIT mencatat peringatan. Tidak ada halaman yang
  ditulis untuk batch itu. Semua sumber tetap mengantre untuk proses berikutnya dan lampiran tetap mengikuti masa retensi.
- Pilihan kosong yang eksplisit (`{"pages":[]}`) sah untuk pekerjaan teknis. Halaman terkunci dilewati. Jika penulisan
  halaman gagal, hanya thread yang menjadi sumber halaman gagal yang tetap mengantre.
- **Banyak developer**: setiap AIT merangkum thread miliknya sendiri ke store yang sama. Setiap halaman punya
  nomor versi; penyimpanan atas versi yang sudah berubah ditolak (penulis wiki membaca ulang lalu menulis ulang sekali,
  editor di menu Memori menampilkan pesan *sudah diubah …*). Setiap simpan membuat revisi baru yang bisa dipulihkan.
- Halaman yang **dikunci** (*Diperbarui AI* dimatikan) tidak pernah diubah penulis wiki — cocok untuk halaman yang
  sudah dikurasi manual.

### Baseline dari repo Git

[Pusat pemindaian](scan-center.md) menyimpan antrean di server. Tutup popup kapan saja setelah antrean diterima, atau hentikan dan lanjutkan dari kelompok file terakhir yang selesai.

Buka **Memori → Kotak masuk pengetahuan** untuk meninjau semua proyek, atau **Pindai repositori** untuk memeriksa commit lokal dan memulai pemindaian. Pilih **Pindai cepat** atau centang beberapa proyek lalu klik **Pindai pilihan**. AIT memproses antrean satu per satu; proyek tertahan atau sibuk tidak dapat dipilih. Di CLI yang terhubung ke proyek, balas `pindai repo`. Prompt biasa tetap berjalan. Web dan CLI berbagi satu batas pengingat setiap delapan jam untuk seluruh proyek di komputer ini, termasuk setelah AIT dimulai ulang.

Pindai cepat mengirim cuplikan hingga 60 file dari **commit lokal** ke model yang dikonfigurasi, setelah penyamaran secret. Perubahan yang belum di-commit tidak ikut. Secara bawaan kedua mode, termasuk perintah CLI, hanya membuat **draf lokal**. Checkpoint selesai dipindai tidak berarti sudah diterbitkan. Pemindaian tidak menjalankan tes atau membuktikan deployment.

Di dasbor Basic pilih **Lihat perubahan**, atau di Advance buka **Memori → Pindai repositori**. Bandingkan usulan per modul dengan isi saat ini dan periksa file, baris serta commit. Saring modul sebelum persetujuan massal. Setelah mengedit, setujui ulang. Selesaikan semua keputusan sebelum menerbitkan. Hanya isi yang disetujui masuk ke long memory dan wiki bisnis kerja per branch. Modul tanpa persetujuan serta halaman yang diedit manual dipertahankan. Usulan penghapusan baseline juga perlu disetujui. Jika branch, commit atau kebijakan penyamaran berubah, tolak semua dan tutup draf sebelum memindai kembali.

Jika checkout atau objek Git belum ada di lokal, AIT tidak menjalankan clone/fetch: sambungkan VPN perusahaan jika diperlukan, clone atau sinkronkan repo sendiri, lalu klik **Periksa lagi** atau ulangi perintah CLI.

Untuk melampaui 60 file, buka **Memori → Pindai repositori** dan pilih pemindaian mendalam. AIT membagi isi file yang memenuhi syarat menjadi beberapa cuplikan setelah menyamarkan rahasia. Pemindaian ini dapat memakai lebih banyak token. File yang diabaikan, dilindungi, berupa biner atau melebihi 256.000 byte tidak dianalisis. File Git LFS yang hanya berisi penunjuk juga dilewati.

Jika proses terputus, jalankan lagi pemindaian mendalam pada proyek tersebut. AIT melanjutkan dari kelompok file yang sudah selesai; kelompok yang belum selesai dapat diproses ulang. Pada commit berikutnya, AIT membandingkan file dengan hasil sebelumnya untuk menggunakan ulang bukti yang masih berlaku. Jumlah file yang diproses bukan persentase penyelesaian fitur bisnis.

Pindai cepat juga memakai ulang hasil file yang tidak berubah di cabang yang sama. AIT memeriksa ulang modul yang berkaitan dengan file yang berubah. Keputusan dan koreksi sebelumnya tetap berlaku bila bukti, modul, dan klaim sama, termasuk pemindahan file yang tidak ambigu. Jika semua temuan tetap sama dalam mode yang sama, tidak ada draf baru. Perubahan kebijakan penyamaran membatalkan penggunaan ulang.

**Tinjauan otomatis.** Di Pengaturan → Pembelajaran repositori, pilih Otomatis, setujui penerbitan dan izinkan peninjau kedua. Hanya kemampuan baca sederhana (pencarian atau paginasi) pada modul baru yang bisa lolos otomatis. AIT memeriksa deklarasi dalam kode dan meminta model Reviewer yang berbeda mencocokkan kutipan baris persis. Keyakinan model saja tidak cukup. Aturan bisnis, perubahan sensitif, isi yang sudah ada dan penghapusan tetap perlu Anda periksa. Jika ada temuan tertunda, draf belum terbit. Mode Observasi hanya mengumpulkan draf; Anda dapat menolak semua untuk menutupnya.

**Pengetahuan bersama.** Izinkan pengiriman dan penggunaan hasil tim secara terpisah di Pengaturan → Pembelajaran repositori. Hasil bisnis yang diterbitkan bisa digunakan kembali melalui katalog long memory bersama, bukan lewat file Git. AIT menyimpan ringkasan, modul, cabang, commit, jalur relatif, identitas berkas dan nomor baris; bukan salinan kode. Kunci `local:` tidak dibagikan. Mode cepat dan mendalam memakai hasil terpisah. Saat penyamaran rahasia mati, AIT tidak membaca atau mengirim hasil tim.

Saat memindai, AIT mencocokkan kunci proyek, kebijakan penyamaran, versi analisis, jalur dan isi berkas Git. Untuk cabang lain, berkas yang sama dapat menghemat panggilan model, tetapi hasilnya tetap perlu ditinjau. Untuk melihat referensi tim tanpa memindai, buka **Proyek → Detail → Pengetahuan bersama**. Tanpa checkout AIT menggunakan kebijakan terakhir yang diketahui atau kebijakan standar dan menandai hasil sebagai belum diperiksa lokal. Saat offline, hasil dibatasi pada replika yang sudah tersinkron. Mematikan izin tidak menarik publikasi yang sudah diterima tim.

### Mengedit manual

Menu **Memori → Business memory**: pilih project, buka halaman, lalu *Edit*, atau buat *Halaman baru*. Tempel screenshot
langsung ke editor (Ctrl+V) atau pakai *Sisipkan gambar*; gambar (PNG/JPEG/GIF/WebP, maks 5 MB) disimpan di store dan
ditulis sebagai `![keterangan](asset:<id>)`. *Pratinjau* menampilkan halaman persis seperti setelah disimpan. HTML mentah
tidak dirender, dan tautan hanya boleh ke `http(s)`, `mailto`, atau dalam aplikasi — wiki bisa ditulis siapa saja yang
berbagi store, jadi isinya tidak dipercaya mentah-mentah.

### Wiki per environment

Bila project punya [environment](07-cara-kerja.md#environment), wiki bisnis punya **halaman terpisah per environment**
selain wiki kerja (versi terbaru dari semua branch). Halaman sebuah environment adalah **revisi terbaru** halaman kerja
yang semua thread sumbernya (di revisi itu dan sebelumnya) sudah masuk environment itu:

- revisi manual (tanpa thread) ikut berlaku bila revisi sebelumnya berlaku;
- thread tanpa pelacakan Git (thread lama atau bukan repository) tidak menahan halaman. Setiap sumber yang terlacak,
  termasuk `Discarded` dan `Lost`, wajib punya catatan `ChangePresence` di environment tujuan. Bila revisi pertama
  belum memenuhi syarat, halaman tidak tampil. Kehadiran yang pernah tercatat di Git bukan bukti deployment aktual;
- isi halaman **disalin** dari revisi itu, tidak ditulis ulang model — jadi persis yang pernah ditulis wiki. Bila
  thread revisi lebih lama belum masuk, halaman tertahan di revisi sebelumnya walau revisi lebih baru sudah masuk.

Halaman environment terdaftar disalin dan diperbarui setelah environment dicek dan setelah penulis wiki menulis halaman;
halaman branch remote otomatis dihitung dengan aturan yang sama saat dibuka (tidak disalin per branch). Di
**Memori → Business memory**, pilih *Environment* untuk membaca wiki environment itu (hanya baca; badge kuning bila wiki
kerja sudah lebih baru), dan **Bandingkan** dua sisi (environment atau wiki kerja): halaman yang berbeda dengan diff
baris, halaman yang hanya ada di satu sisi, dan perubahan (thread/commit) yang hanya ada di satu sisi — mis. *ada di
staging, belum di prod*.

## Mengelola dari menu Memori

### Menilai dan memulihkan pengetahuan

Pilih proyek di Memori. Bandingkan pasangan catatan dalam modul dan area yang sama. Kata yang mirip bisa menandakan duplikasi; perbedaan nilai atau negasi bisa menandakan pertentangan. Misalnya, dua batas persetujuan bisa berbeda karena kebijakan berubah atau karena keduanya berlaku untuk cabang berbeda. Periksa bukti sebelum mengonfirmasi atau menonaktifkan versi pada mesin ini. AIT tidak otomatis menggabungkan atau menghapus catatan tersebut.

Setelah 180 hari tanpa pembaruan atau konfirmasi, periksa kembali relevansi catatan. Skor 0–100 menimbang perubahan file, hasil tes, pembatalan, usia dan konfirmasi pengguna. Ini indikator bukti, bukan probabilitas kebenaran. Masukkan pertanyaan untuk melihat alasan pemilihan hasil, termasuk kata atau label yang cocok. Skor pencarian berbeda dari skor bukti.

Riwayat menyimpan isi sebelumnya saat long memory berubah. Periksa versi sebelum memulihkan: pemulihan menjadi perubahan baru, bukan pembatalan kode, commit atau wiki. Jika isi sudah berubah, muat ulang dan bandingkan lagi. Riwayat bukan cadangan entri yang dihapus dan tidak menyediakan versi sebelum fitur ini diaktifkan.

- **Tambah memory**: tulis pengetahuan yang ingin selalu diingat planner, mis. perubahan yang dikerjakan di luar AIT
  atau keputusan tim. Jenis bawaan `Change`; deskripsi kosong menampilkan contoh formatnya. Isi modul (saran dari daftar
  modul), layer, keyword (maks 16), dan deskripsi. Masuk sebagai short memory, lalu otomatis pindah ke long memory dan
  ikut ke ringkasan modulnya. `Summary` tidak bisa ditambah (ditulis AIT), tapi bisa dibuka dan diedit; jenis lama untuk
  project memory akan dilipat ke ringkasan modul.
- **Buka**: ubah tipe, project, label, deskripsi. Perbaiki memory yang kurang tepat — planner mempercayainya.
  Deskripsi (Markdown) terbuka dalam mode **Pratinjau**; pindah ke **Tulis** untuk mengedit (atau klik dua kali
  pratinjaunya). Memory baru dengan deskripsi kosong langsung terbuka di mode Tulis.
  Menyimpan memory yang belum berlabel memberinya label (label lamanya tetap tercatat).
- **Filter** modul, layer, jenis, dan *berlabel / belum berlabel* di atas tabel; banner *Migrasi label memory* tampil
  selama masih ada memory yang menunggu label (tombol *Jalankan sekarang*).
- Tab **Perlu review**: memory tanpa label (*Beri label*), saran gabung modul, dan kandidat memory duplikat.
- Menu **Proyek → detail**: daftar modul (deskripsi, alias, gabung ke modul lain, *Cek modul ganda*), peta kode
  (cari, *Atur file*, *Scan*), dan riwayat gabung modul (*Batalkan*).
- **→ DB**: pindahkan short memory ke long memory sekarang.
- **Hapus**: hapus memory yang salah atau usang.
- **Konsolidasi sekarang**: jalankan pemindahan short → long tanpa menunggu worker.
- **Export / Import**: simpan memory ke file atau masukkan dari file — lihat [Export & import](#export--import).
- Tab **Business memory**: halaman wiki bisnis per project — lihat [Business memory](#business-memory-wiki-bisnis).

### Export & import

Untuk backup, pindah mesin, atau mengirim memory satu project ke rekan tanpa store bersama. Untuk pindah store di
mesin yang sama, pakai *Salin memory yang ada* di [Penyimpanan memory](#penyimpanan-memory).

- **Export** mengunduh short dan long memory **sesuai filter** tabel (level, tipe, project, pencarian) sebagai file JSON
  (`"format": "aithread-memory"`). Bila short memory ikut dipilih tetapi store-nya tidak terhubung, export ditolak
  (pilih level *Long* untuk long memory saja), supaya tidak ada yang hilang diam-diam. Business memory tidak termasuk.
- **Katalog unit test** project yang diekspor (semua project bila tidak difilter) ikut di file, supaya tim tanpa store
  bersama tetap berbagi katalog: judul, skenario, status, alasan obsolete, hasil terakhir, dan **snapshot** isi file test
  (kecuali project yang mematikan *Simpan snapshot test*). Tidak ikut bila filter memakai pencarian teks atau tipe
  *Knowledge*. Riwayat run tidak ikut.
- **Akun uji**, **skenario test** (langkah, peran, kolom form; tanpa hasil run), dan pengaturan testing project (password
  dev, hasil deteksi *login as*) ikut dengan aturan yang sama (bagian `testing`). Password dev ikut karena isinya hanya password bypass di dev yang terlihat seluruh tim.
- Project ditulis dengan **project key**-nya (memory lama tanpa key memakai key project-nya di mesin ini), jadi di
  mesin lain memory masuk ke clone project yang sama walau folder root-nya berbeda.
- **Import** memeriksa file dulu (*dry run*) dan menampilkan ringkasan: yang ditambahkan, ditimpa, sudah ada, tidak
  valid, serta project di file dan apakah sudah terdaftar di mesin ini. Data baru ditulis setelah tombol *Import*.
- Format file v2 membawa label berstruktur (modul, layer, jenis, area, keyword, label lama); modulnya masuk daftar modul
  key-nya di mesin tujuan. Item tanpa label (file v1) masuk sebagai *belum berlabel* dan dimigrasi worker. Format v3
  menambah bagian `unitTests`, v4 (saat ini) bagian `testing`; file v1–v3 tetap diterima.
- **Akun uji** dari file dicocokkan per id, lalu per project key + username (tidak peka huruf besar/kecil), dan
  pengaturan testing per project key. Yang sudah ada diperbarui hanya bila salinan di file lebih baru. Ringkasan import
  menampilkan jumlah akun uji baru, diperbarui, dan dilewati.
- **Unit test** dari file dicocokkan per id, lalu per project key + nama test. Yang sudah ada diperbarui hanya bila
  salinan di file lebih baru (diubah atau dijalankan lebih akhir), terlepas dari pilihan *lewati/timpa*. Test baru
  mempertahankan nomornya, kecuali nomor itu sudah dipakai test lain di project yang sama — lalu mendapat nomor
  berikutnya (dilaporkan). Status *Dihapus* ikut terbawa, jadi test yang sudah dihapus tim tidak dipulihkan lagi.
  Ringkasan dry run menampilkan jumlah unit test baru, diperbarui, bernomor baru, dan dilewati (tanpa isi snapshot).
- Id memory dipertahankan: memory yang id-nya sudah ada **dilewati** (default) atau **ditimpa** (tipe, project, label,
  deskripsi dari file). Memory dengan isi sama (project, tipe, label, deskripsi — huruf besar/kecil dan spasi
  diabaikan) tapi id lain juga dilewati. Import aman diulang.
- Short memory tetap short dengan waktu dibuat aslinya. Saat offline, salinan lokal menunggu sinkronisasi sebelum konsolidasi.
- Project yang belum terdaftar: memory tetap disimpan di bawah key-nya dan muncul begitu project itu ditambahkan.
  Project memory tanpa key dan tanpa project terdaftar menjadi knowledge memory. Key **lokal** (`local:…`) dari mesin
  lain tidak akan cocok dengan project mana pun — beri project key bersama di mesin asal sebelum mengekspor.
- File berisi teks biasa (deskripsi bisa memuat path, potongan kode, atau info internal; snapshot unit test berisi kode
  test project). Pengaturan koneksi store dan password tidak pernah ikut. Maksimal 100.000 memory per import.

Tips menulis memory manual:

- Pilih modul yang sudah ada (lihat saran di kolom Modul); buat modul baru hanya bila memang fitur lain.
- Keyword spesifik: `Tax, Pajak, Rounding, InvoiceService` lebih berguna daripada `Bisnis`.
- Deskripsi menyebut lokasi: "Perhitungan pajak ada di `InvoiceService.CalculateTax`; pembulatan ke atas per baris."
- Satu fakta, satu jenis per memory.

## Konfigurasi

| Kunci `appsettings.json` | Default |
|---|---|
| `AIThread:ShortMemoryHours` | 24 |
| `AIThread:MemoryConsolidationIntervalMinutes` | 10 |
| `AIThread:MemoryRelabelIntervalMinutes` | 10 (interval migrasi label & cek modul ganda) |
| `AIThread:MemoryAcronyms` | `[]` (singkatan tambahan yang ditulis kapital di label, mis. `["SKU", "GL"]`) |
| `ConnectionStrings:Redis` | `localhost:6379` (port Garnet; lihat [Instalasi](01-instalasi.md#1-short-memory-garnet)) |
| `AIThread:EmbeddedRedis:Enabled` | `true` |

Dua kunci terakhir hanya dipakai saat short memory memakai provider *Bawaan*.

Business memory diatur di menu Node → kolom Wiki Writer (aktif, interval, model, nama developer) — lihat
[Konfigurasi](02-konfigurasi.md#business-memory).

Perkiraan "±N jam lagi ke long memory" di tabel Memory selalu dihitung dari 24 jam.
