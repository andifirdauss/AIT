# 7. Cara kerja

Dokumen ini menjelaskan apa yang terjadi di balik satu prompt, agar Anda bisa menilai hasil dan menyetel
konfigurasi dengan tepat.

## 1. Klasifikasi request

CLI coding mengirim banyak request, tidak hanya prompt Anda, ke salah satu endpoint proxy: `POST /v1/messages`
(Claude Code, oh-my-pi, opencode), `/v1/chat/completions` (Qwen Code, dll.), `/v1/responses` (Codex), atau
`/v1beta/models/…` (Gemini CLI) — lihat [Integrasi CLI](03-integrasi-cli.md). Semuanya lebih dulu diubah ke satu
bentuk internal (`ProtocolAdapter`), jadi aturan di bawah sama untuk semua format. AIT **mengorkestrasi**
sebuah request hanya bila semua syarat terpenuhi:

- *Orkestrasi aktif* menyala di Pengaturan;
- request membawa daftar `tools` (ciri request agen utama);
- pesan terakhir berasal dari user, **bukan** `tool_result`;
- teks prompt tidak kosong setelah blok `<system-reminder>` dibuang;
- prompt bukan permintaan sampingan Claude Code: `<title-request>` (menamai sesi) dan `<recap>` (rangkuman saat
  developer kembali) dikirim Claude Code lengkap dengan `tools`, tetapi bukan tugas untuk planner;
- **sesi berasal dari sebuah project**, yaitu folder dengan `.git` atau file build (lihat bagian 2).

Teks yang dilampirkan sebagai blok `document` bersumber teks (tempelan atau lampiran file teks) ikut menjadi bagian
prompt, dibungkus `<document title="…">`; dokumen biner (mis. PDF) tidak dibaca.

Selain itu (judul sesi, rangkuman sesi, `/compact`, cek kuota, sesi di luar project, dll.) request diteruskan apa adanya ke
endpoint 9router yang sama dengan **model passthrough** — AIT tidak membuat thread dan tidak memanggil planner. `POST /v1/messages/count_tokens` juga diteruskan; bila gagal, jumlah token
diperkirakan (±4 karakter per token).

Jika *Proxy API key* diisi, request tanpa key yang cocok (`Authorization: Bearer` atau `x-api-key`) ditolak `401`.

## 2. Cek sesi: project atau bukan

Sebelum planner dipanggil, AIT memeriksa **sesi** asal prompt:

1. Id sesi diambil dari header `X-AIThread-Session` / `x-claude-code-session-id` / `x-session-id`, atau dari
   `metadata.user_id`; working directory dari header `X-AIThread-Cwd`, atau dari baris `Primary working directory:` /
   `Working directory:` / `Current working directory:` / `cwd:` (atau tag `<cwd>`) di system prompt.
2. **Project = folder root** yang berisi `.git` atau file build, tanpa memandang bahasanya: `.sln`/`.slnx`/`.csproj`,
   `pom.xml`, `build.gradle(.kts)`, `package.json`, `pyproject.toml`/`requirements.txt`, `go.mod`, `Cargo.toml`,
   `composer.json`, `Gemfile`, `pubspec.yaml`, `CMakeLists.txt`, dan sejenisnya. Yang dilihat hanya folder working
   directory dan **folder induknya** (hingga 6 tingkat), tidak pernah sub-foldernya. Urutan pemilihan:
   1. project yang sudah terdaftar dan memuat folder itu (yang rootnya paling dalam), agar project yang didaftarkan
      manual atau oleh versi lama tetap dikenali;
   2. root repository terdekat (folder `.git`);
   3. tanpa `.git`: file penghimpun paling luar (`.sln`/`.slnx`, `settings.gradle`, `pom.xml` berisi `<modules>`,
      `package.json` berisi `workspaces`, `pnpm-workspace.yaml`, `go.work`, dst.);
   4. lainnya: manifest terdekat.

   Header `X-AIThread-Project` (folder root) menjadi titik awal pencarian menggantikan working directory (bila tidak
   menghasilkan project, working directory dipakai); header lama `X-AIThread-Solution` (path `.sln`, foldernya yang
   dipakai) tetap diterima. Drive, folder Home, dan folder sistem tidak pernah menjadi project, walau ada `package.json` atau
   `.git` nyasar di sana.
3. **Project ditemukan** → didaftarkan otomatis bila belum ada (prompt pertama sesi), lalu prompt diorkestrasi.
   **Root workspace** = folder root project, sehingga sesi yang dibuka di `repo/services/api` tetap bekerja pada
   `repo`; planner diberi tahu bahwa sesi dibuka di `services/api`.
4. **Tidak ada marker** (atau working directory tidak ada/tidak diketahui) → sesi **diabaikan**: setiap prompt-nya
   diteruskan langsung ke 9router dengan model passthrough, sehingga CLI tetap bekerja sebagai agen biasa. Tidak
   ada thread, project, maupun memory yang dibuat, misalnya untuk folder kosong tempat Anda hanya meminta dibuatkan
   sebuah file teks. Folder induk yang hanya berisi beberapa project (mis. `a`, `b`, `c`) juga diabaikan karena
   ambigu, dan log menyebut nama project di dalamnya agar Anda membuka sesi di salah satunya.

Stack ditentukan dari manifest yang ditemukan (kedalaman 3): `.NET`, `Java (Maven)`, `JVM (Gradle)`, `Node.js`,
`Python`, `Go`, `Rust`, `PHP`, `Ruby`, dan lainnya; satu project boleh campuran. Stack dipakai untuk badge di menu
Project, brief planner, dan daftar folder build yang disembunyikan (mis. `target/` untuk Maven, `dist/` untuk Node.js).

Keputusan ini **diingat per sesi** selama 30 menit — prompt berikutnya di sesi yang sama tidak memindai disk lagi.
Sesi yang terhubung ke project diperpanjang setiap kali dipakai; sesi yang diabaikan dicek ulang setelah sekitar 5
detik (berguna bila Anda baru menambahkan `.git` atau file build). Log dashboard mencatat satu baris per keputusan:
`Sesi xxxxxxxx terhubung ke project …` atau `Sesi xxxxxxxx (…) bukan bagian project (alasannya) — prompt diabaikan orkestrasi…`.

Bila pengecekan gagal (mis. database mati), prompt juga diteruskan tanpa orkestrasi dan kesalahannya dicatat di log.

## 3. Planner

### Analisis dampak sebelum perubahan

- **Laporan saja:** `Analisis dampak perubahan CalculateBonus di src/Payroll.cs tanpa edit`. AIT menyimpan jawaban
  di thread tanpa memanggil model, memulihkan atau menjalankan test, mengubah file, maupun mengirim dugaan ke wiki.
- **Analisis lalu ubah:** `Analisis dampak src/Payroll.cs lalu ubah pembulatan bonus`. Untuk permintaan berisiko
  tinggi (misalnya penggajian, penghapusan data, hak akses, perubahan kontrak API, atau lintas modul), AIT juga
  melakukan analisis otomatis. Perubahan tampilan sederhana biasanya tidak memicunya. Deteksi berdasarkan istilah
  prompt dan modul, bukan jaminan semua risiko ditemukan.
- Laporan muncul di progres dan log thread sebelum perubahan. Planner mendapatkannya sebelum bisa mengirim batch
  pertama. Contoh: periksa apakah aturan bonus boleh menghitung ulang periode tertutup. Analisis bukan persetujuan
  eksekusi dan tidak menggantikan pemeriksaan atau izin.
- AIT mencari kandidat file, fungsi dan modul, pemanggil hingga dua tingkat, serta nomor test aktif yang terkait.
  Panggilan tercatat dibedakan dari kandidat referensi lokal (C#/JS/TS). Pindai dan jumlah hasil dibatasi;
  panggilan dinamis atau relasi yang belum dipindai bisa terlewat. Bila target belum jelas, sebutkan path dan nama fungsi.

### Isi brief

Planner menerima **brief**, disusun dari bagian paling stabil ke yang paling spesifik (agar prompt cache provider
bisa dipakai ulang antar langkah dan antar thread, dan permintaan berada setelah semua bahan yang dirujuknya):

1. info project: nama, root, stack, daftar file solution/build yang ditemukan, dan perintah build yang bisa dijalankan
   AIT (lihat [Verifikasi](#5-verifikasi-build-dan-reviewer));
2. struktur folder 2 tingkat (maks 200 entri), lalu folder tempat sesi dibuka (bila di bawah root). Folder sesi
   sengaja di bawah struktur: ia berbeda per sesi, sehingga bila di atas, struktur tidak ikut ter-cache antar sesi;
3. konteks yang disisipkan CLI (di Claude Code: isi `CLAUDE.md`, reminder, file yang dilampirkan), maks 30.000 karakter;
4. **konteks sesi** dari Context Keeper bila chat ini sudah punya thread AIT sebelumnya (lihat
   [Konteks sesi](#konteks-sesi-context-keeper)), maks 12.000 karakter;
5. percakapan sebelumnya: tanpa konteks sesi, 12 pesan terakhir; dengan konteks sesi, hanya pesan setelah thread yang
   ringkasannya dipakai. Tiap pesan maks 1.500 karakter, total maks 12.000 karakter. Lalu **catatan investigasi**
   thread AIT terakhir di chat ini (lihat [Konteks sesi](#konteks-sesi-context-keeper)), maks 8.000 karakter;
6. **peta kode** file yang disebut permintaan (modul · layer), **peta memory** per modul, dan **indeks memory**
   (id + label, maks 25) hasil pencarian label: memory modul file tersebut lebih dulu, lalu diurutkan per keyword.
   Bila permintaan tidak menyebut file (lanjutan seperti "berlaku buat yang lainnya juga"), labelnya diambil dari
   sesi: file yang diubah lalu file yang dibaca planner thread AIT terakhir di chat ini (atau yang disebut
   prompt-nya), bila tidak ada dari
   percakapan terakhir lalu dari konteks sesi; prompt thread terakhir itu ikut dipakai sebagai keyword;
7. **isi penuh file kecil** yang disebut prompt (maks 3 file, 200 baris per file, 16.000 karakter), dalam format
   `read_file`, sehingga planner tidak perlu giliran khusus untuk membacanya; lalu
   **outline** file lainnya (maks 6 file, 12.000 karakter): class, member, dan function beserta rentang
   `baris-awal-baris-akhir` dan signature-nya, dibaca langsung dari disk (sama dengan `code_outline`). Planner jadi
   tahu kerangka file sebelum membacanya, dan cukup membaca rentang baris yang dibutuhkan. File yang modulnya belum
   terpetakan tetap ikut;
8. **perubahan di sesi ini**: file yang diubah thread-thread AIT sebelumnya di chat ini (10 thread terakhir yang
   benar-benar mengubah file; thread yang hanya menjawab/membaca dan thread yang di-rollback tidak ikut), dikelompokkan
   per modul (file tanpa modul di peta kode dikelompokkan per thread), terbaru dulu, beserta unit test yang
   meng-cover-nya — lihat [Merujuk perubahan sebelumnya](#merujuk-perubahan-sebelumnya);
9. **perubahan belum di-commit di luar AIT** (`# Uncommitted changes made outside AIT`): file di working tree yang
   berbeda dari `HEAD` (diubah, dihapus, atau file baru yang tidak di-ignore git) tetapi bukan tulisan thread AIT —
   diubah manual, di IDE, atau lewat CLI lain yang langsung ke provider-nya sehingga AIT tidak pernah melihat prompt-nya.
   File yang ditulis thread AIT 30 hari terakhir dianggap milik AIT selama isinya masih persis tulisan thread; bila
   diubah lagi, file itu ikut tercantum dengan catatan *diubah setelah thread AIT*. Isinya hanya path, jenis perubahan,
   dan jumlah baris +/− (maks 30 file, tanpa isi file dan tanpa model); file kredensial dan folder `.aithread/` tidak
   ikut. Planner diminta membaca isi file tersebut sebelum memercayai memory tentangnya;
10. **unit test** dari [katalog unit test](#unit-test) project (bila aktif): suite, aturan membuat test baru, dan test
   yang terkait file/modul permintaan beserta hasil terakhirnya (maks 30);
11. permintaan terbaru developer (tanpa `<system-reminder>`), maks 40.000 karakter.

Bila sebuah bagian melebihi batas, yang dibuang adalah bagian tengahnya; awal dan akhir teks tetap ada.

Lalu planner bekerja dalam putaran tool (maks *Langkah planner*); setiap putaran tercatat di log aktivitas thread
(*Planner langkah N/M*: tool, waktu model/antre/tool, token). Semua tool **read-only**, kecuali `run_build` yang
menjalankan build project (tidak mengubah kode; hanya ditawarkan bila *Build & verifikasi otomatis* menyala dan project
punya perintah build) dan `run_tests` yang menjalankan unit test katalog (juga tidak mengubah kode). Path relatif dihitung dari
root project; tool baca (`list_directory`, `find_files`, `search_text`, `find_symbol`, `find_references`, `code_outline` untuk file, `read_file`) juga menerima **path absolut di luar
root**, supaya planner bisa mengecek folder atau project lain ketika Anda memintanya (mis. "cek ke
`D:/project/otherproject`"). Di luar root hasilnya ditampilkan dengan path absolut:

| Tool | Batas |
|---|---|
| `list_directory(path, depth)` | depth 1–4, maks 300 entri |
| `find_files(pattern, path?)` | glob, mis. `**/*User*.cs`; maks 200 hasil; `path` = folder pencarian (default root; bila di luar root, pola relatif terhadap folder itu) |
| `search_text(query, glob?, regex?, path?, wide?)` | Tidak peka huruf besar/kecil; file ≤ 1 MB; maks 80 hasil. `wide: true` mencoba ripgrep untuk literal ASCII jika `AIThread:WorkspaceSearch:RipgrepPath` menunjuk ke executable absolut tepercaya. Regex tetap .NET. |
| `find_symbol(name, kind?, path?)` | Lokasi deklarasi; `Tipe.Member` didukung. C# memakai sintaks Roslyn, JavaScript memakai Tree-sitter. Nyalakan `AIThread:WorkspaceSearch:TypeScriptTreeSitter` untuk pilot TypeScript/TSX. Maks 60 hasil. |
| `find_references(name, path?, declarationPath?, line?, column?)` | Untuk C#, berikan posisi identifier (baris dan kolom UTF-16, mulai dari 1). Roslyn memakai ulang solution dari `AIThread:WorkspaceSearch:TrustedReferenceSolutions` (path absolut). MSBuild dapat menjalankan konfigurasi proyek: daftarkan hanya solution tepercaya. Jika simbol tidak bisa diikat, hasil diberi label pencocokan nama. Maks 120 hasil. |
| `find_calls(name, path?, declarationPath?, line?, column?)` | Lokasi panggilan langsung dari source saat ini, tanpa model. Posisi deklarasi C# dalam solusi tepercaya (setelan yang sama dengan `find_references`) memberi hasil **semantik** untuk metode itu. Tanpa binding, hasil C#/JS/TS diberi label **kandidat sintaks**, bukan bukti targetnya sama. `path` membatasi ke file/folder dalam project. Maks 120 baris; jalur sintaks memeriksa hingga 20.000 file dan source ≤ 1 MB. |
| `code_outline(path?, name?)` | kerangka kode tanpa isi, dari [Struktur kode](05-menu.md#proyek): **file** → setiap class/member/function dengan `baris-awal-baris-akhir` dan signature, dibaca dari disk saat itu; function yang panggilannya sudah tercatat diberi `[calls: N]` (`, changed since` bila isinya berubah sejak dibaca). **Folder** (`.` = seluruh project) → satu baris per file: class (jumlah member) dan function. **`name` saja** → class itu di seluruh project, termasuk semua file class `partial` (lebih dari 6 file → daftar lokasinya saja). C#, PHP, JS/TS, Python, Java, Kotlin; file ≤ 2 MB; maks 24.000 karakter, folder maks 300 file |
| `function_calls(path, name)` | panggilan satu function/method (`name` atau `Tipe.Member`) yang sudah dicatat [Panggilan function](#panggilan-function): baris, jenis, target, dan lokasi deklarasinya, plus **pemanggilnya** yang tercatat (maks 40). Belum tercatat atau isinya berubah → dimasukkan antrean Tools Node. Hanya file di dalam project; maks 5 overload |
| `read_file(path, startLine?, endLine?)` | bernomor baris; maks 600 baris per panggilan; file ≤ 2 MB |
| `search_memory(query)` | maks 25 label |
| `read_memory(ids, environment?)` | deskripsi lengkap atau wiki kerja; dengan `environment`, hanya [revisi wiki yang memenuhi syarat](06-memory.md#wiki-per-environment) di ref tujuan, bukan bukti deployment |
| `read_thread(id)` | catatan lengkap thread sebelumnya di project ini (permintaan, rencana, tugas, balasan) |
| `git_status(path?)` | branch saat ini (ahead/behind upstream) dan setiap file staged, modified, dan untracked; maks 300 entri |
| `git_diff(path?, base?, staged?, stat?)` | unified diff. Default: semua yang belum di-commit (staged + belum) terhadap `HEAD`; `staged` = hanya index; `base` = commit/branch/tag atau range (mis. `main...HEAD`: perubahan branch ini sejak berpisah dari `main`); `stat` = daftar file + jumlah baris saja. File untracked tidak ada di diff (lihat `git_status`) |
| `git_log(path?, revision?, limit?, query?, change?, files?)` | commit terbaru dulu: hash, tanggal, author, subjek; default 20, maks 100. `path` = riwayat file/folder (rename diikuti), `query` = teks di pesan commit, `change` = commit yang menambah/menghapus teks itu di kode (`git log -S`), `files` = daftar file per commit |
| `git_show(commit, path?, stat?)` | satu commit: author, tanggal, pesan lengkap, daftar file, dan diff; `stat` = tanpa diff |
| `git_blame(path, startLine?, endLine?)` | commit, author, dan tanggal terakhir per baris (baris yang belum di-commit: `Not Committed Yet`); maks 200 baris per panggilan, file ≤ 2 MB |
| `run_build(target?)` | build project, hasilnya status + setiap error `file(baris,kolom): kode: pesan` (maks 40). `target` = solution/project/manifest lain di dalam root. Dipakai bila Anda minta build atau memperbaiki error build |
| `run_tests(tests?, file?, all?)` | hanya bila project punya [katalog unit test](#unit-test) aktif: menjalankan test katalog (nomor `UT-0012`, satu file test, atau semua) dan mengembalikan hasil per test (lolos, gagal + pesan, dilewati + alasan). Dipakai bila permintaan memang soal test |
| `investigate(question, agent?)` | hanya ada bila node planner [mendelegasikan tool ke tools node](02-konfigurasi.md#tools-node-planner); tools node menjalankan tool yang didelegasikan (yang hilang dari daftar ini) dalam loop sendiri, maks 12 langkah, lalu mengembalikan temuan ringkas (biasanya di bawah 1.500 karakter, dipotong di 6.000). Di progres: `investigate  #1 "…"`, lalu baris `#1 › read_file …` per tool tools node, dan `#1 › complete  n langkah · 8.4s (model 6.1s, laporan 2.0s, antre 1.2s) · token · model` (sejajar dengan kolom tool; bila gagal `#1 › failed  …`). Waktu pertama = seluruh investigasi, *model* = total waktu tools node menjawab, *laporan* = bagian dari *model* untuk giliran terakhir yang menulis temuan (tidak punya baris tool sendiri), *antre* (hanya muncul bila ada) = menunggu slot *paralel* tools node. Badge `[↑ prompt ↓ completion cache% waktu]` di baris tool pertama tiap giliran (planner, tools node, tester) menunjukkan token dan lama model menjawab giliran itu. Baris akhir planner `selesai dalam 45.2s (model 30.1s · tool 12.0s · antre 2.0s)` memisahkan waktu model planner, waktu tool (termasuk investigate; giliran yang memanggil beberapa investigate sekaligus menunggu yang paling lambat), dan antre slot planner. Di progres CLI, path panjang diringkas menjadi `folder-awal/…/folder/file` (maks 48 karakter) dan query pencarian dipotong di 60 karakter agar satu tool tetap satu baris; log aktivitas menyimpan versi lengkap |
| `ask_user(question, options?)` | menghentikan thread dengan satu pertanyaan ke developer (lihat [Pertanyaan dari planner](#pertanyaan-dari-planner)); hanya ditawarkan bila *Planner boleh bertanya* menyala dan prompt berasal dari sesi yang bisa menjawab |
| `commit_tasks(batch)` | mengirim sekumpulan tugas yang sudah pasti sebelum rencana lengkap (lihat [Eksekusi selama planning](#eksekusi-selama-planning)) |
| `submit_plan(plan)` | mengakhiri planning; setelah `commit_tasks` cukup berisi tugas yang belum di-commit |

Folder `.git .vs .idea .nuget bin obj node_modules packages TestResults artifacts` dan `wwwroot/lib/` disembunyikan
dari semua tool. Isi `.git` tidak pernah dibaca langsung; tool `git_*` menjalankan `git` itu sendiri.

**Tool git** hanya ditawarkan bila project berada di dalam repository git (ada `.git` di root atau folder induknya),
dan membutuhkan `git` di `PATH`. Kelimanya hanya membaca: argumennya tetap (tanpa shell), nama commit/branch yang
diawali `-` atau berisi spasi ditolak, path selalu ditaruh setelah `--`, dan git dijalankan tanpa lock opsional
(`GIT_OPTIONAL_LOCKS=0`, jadi `git_status` tidak menulis ulang index), pager, warna, diff eksternal, textconv, atau
cek signature, dengan batas waktu 30 detik. Planner memakainya bila permintaan menyinggung perubahan yang belum
di-commit, commit, atau branch ("review perubahan saya", "lanjutkan yang tadi"). Bila project ada di sub-folder
repository, hasilnya dibatasi ke folder project dan path-nya relatif terhadap root project. Commit, checkout, merge,
dan push tetap urusan Anda. Output git maks 24.000 karakter; bila terpotong, planner diberi saran mempersempit
(`path`, `stat`).

Beberapa tool dalam satu putaran dijalankan paralel. Daftar tool tidak berubah selama satu thread
(mengubahnya membatalkan prompt cache). Di langkah terakhir planner diminta memanggil `submit_plan`; hanya bila ia
mengabaikannya, satu langkah tambahan dijalankan dengan `submit_plan` sebagai satu-satunya tool.

AIT menyimpan hingga dua solusi Roslyn tepercaya, dengan cache dipakai bersama oleh `find_calls` dan `find_references`.
Lookup pada solusi yang sama bergiliran; solusi berbeda bisa dicari bersamaan. MSBuild tetap memuat satu solusi
pada satu waktu. Jika kedua slot diperlukan, solusi yang tidak sedang digunakan dan paling lama tidak dipakai diganti.
Snapshot diperiksa sebelum lookup; perubahan isi file di-refresh, perubahan `.sln`/`.slnx`, `.csproj`, atau daftar file C# memicu load ulang.

Di **Detail thread → Aktivitas**, tiap lookup mencatat waktu total, antre solusi, antre MSBuild, load solusi (jumlah
percobaan dan eviksi cache), refresh snapshot (cache hit), pencarian simbol, dan pencarian non-semantik. `–` berarti
fase tidak dijalankan. Ini waktu per panggilan; jangan jumlahkan durasi panggilan paralel untuk menghitung waktu planning.

### Eksekusi selama planning

Untuk perubahan yang menyentuh banyak file, planner tidak perlu menunggu rencana lengkap. Begitu sekumpulan tugas sudah
pasti (kodenya sudah dibaca, nama kontraknya sudah tetap, dan tidak ada pertanyaan terbuka yang bisa mengubahnya), ia
mengirimnya dengan `commit_tasks`, lalu lanjut menyusun sisanya:

- **Validasi per batch.** Batch diperiksa bersama batch sebelumnya seperti rencana biasa (path, aksi, `dependsOn`,
  batas 40 tugas). Keberadaan file dinilai seperti saat tugasnya di-commit, karena batch sebelumnya mungkin sudah membuat,
  memindahkan, atau menghapusnya. Batch pertama wajib punya `summary`. Id tugas tidak boleh dipakai ulang.
- **Tugas dan kontrak yang sudah di-commit tetap.** Batch berikutnya dan `submit_plan` hanya boleh menambah item
  dengan nama baru. Nama dibandingkan tanpa membedakan kapitalisasi dan spasi di tepi. Mengirim ulang item yang sama
  tidak menduplikasinya; nilai atau catatan yang bertentangan membuat batch atau rencana ditolak sebelum tugas baru dijalankan.
  File yang ditangani batch sebelumnya boleh diubah lewat tugas baru; AIT menjalankannya *setelah* tugas sebelumnya
  selesai (berhasil atau gagal), tanpa perlu `dependsOn`.
- **Eksekusi langsung** (Pengaturan → *Eksekusi selama planning*, bawaan aktif): executor mengerjakan batch saat itu
  juga, sejajar dengan planner. Panggilan model planner mendapat slot CLI berikutnya lebih dulu daripada executor yang
  menunggu, jadi planner tidak tertahan oleh tugasnya sendiri. Executor tiap batch melihat ringkasan dan kontrak saat
  batch itu di-commit. Di progres muncul `📦 batch 1 · 3 tugas langsung dijalankan: …`, dan baris tugas yang selesai
  muncul di tengah fase planner.
- **Planner melihat hasilnya.** Sebelum giliran berikutnya planner menerima `# Committed task results` (berhasil +
  ringkasan, gagal/dilewati + alasan). Tugas yang gagal bisa ia ganti dengan tugas baru untuk file yang sama, atau
  dibiarkan ke verifikasi di akhir (build dan review dengan putaran perbaikan).
- **Penutup tetap `submit_plan`**: ringkasan akhir, bagian `test`/`tests`/`publish`, dan hanya tugas yang belum
  di-commit (boleh kosong). Verifikasi, testing, dan wrapper berjalan setelah *semua* tugas selesai, seperti biasa.
- **Pertanyaan dan izin.** Planner diminta bertanya dulu sebelum meng-commit tugas yang bergantung pada jawabannya.
  Bila ia tetap bertanya (atau perlu izin) setelah ada tugas yang berjalan, AIT menunggu tugas-tugas itu selesai dulu
  baru thread berhenti; pertanyaannya diberi catatan berapa tugas sudah dijalankan. Setelah dijawab, rencana dilanjutkan
  bersama tugas yang sudah selesai. Tugas di luar folder project hanya diterima `commit_tasks` bila foldernya sudah
  diizinkan; selain itu harus lewat `submit_plan`, yang meminta izin.
- **Bila planner gagal** (timeout, batas langkah), tugas yang sedang berjalan diselesaikan dulu; thread gagal dan bisa
  di-rollback seperti biasa.
- **Unit test.** AIT hanya mengambil baseline sebelum perubahan pertama dimulai. Baseline yang sudah sah tetap dipakai,
  termasuk setelah thread dijeda. Tes yang baru diketahui setelah penulisan pertama tetap dicek sesudah perubahan;
  bila gagal, hasilnya *gagal, baseline tidak diketahui*, bukan *sudah gagal sebelum perubahan*.
- **Mode mati.** Bila *Eksekusi selama planning* dimatikan, `commit_tasks` tetap ada: batch divalidasi saat itu dan
  baru dijalankan bersama rencana akhir. Gunanya membuat setiap jawaban planner tetap pendek, sehingga tidak ada satu
  giliran raksasa yang habis oleh *Timeout*.

### Pertanyaan dari planner

Seperti agen coding pada umumnya, planner bisa bertanya, tetapi **jarang**. Ia hanya bertanya bila:

- permintaan punya dua tafsiran wajar atau lebih yang menghasilkan perubahan berbeda nyata;
- rencananya akan menghapus data, mengubah/menghapus skema, membuang fitur, atau jauh melampaui permintaan, padahal
  Anda tidak memintanya dengan jelas; atau
- ia butuh fakta yang tidak ada di kode, memory, maupun percakapan (aturan bisnis, nilai, sistem eksternal).

Permintaan yang jelas tidak pernah dikonfirmasi ulang; hal yang bisa ditebak dari kode (nama, gaya) diputuskan sendiri
dan asumsinya disebut di ringkasan. Planner menyelidiki kode dulu agar pertanyaannya spesifik.

1. Planner memanggil `ask_user` dengan pertanyaan dan 2–4 opsi (rekomendasinya di urutan pertama). Thread berhenti
   dengan status **Menunggu jawaban**, dan balasannya adalah pertanyaan bernomor:

   ```
   ❓ Pertanyaan dari planner

   Kolom Deskripsi wajib diisi atau opsional?

   1. Opsional — NULL di database, tanpa validasi
   2. Wajib — NOT NULL, validasi di service dan form

   Balas dengan nomor pilihan atau tulis jawaban Anda sendiri.
   ```

2. **Pesan berikutnya di sesi yang sama adalah jawabannya**: angka (`2`) atau kalimat bebas. Thread yang sama
   dilanjutkan; planner meneruskan percakapannya dari titik ia bertanya (tidak membaca ulang kode), lalu rencana,
   eksekusi, dan wrapper berjalan seperti biasa. Wrapper dan reviewer melihat permintaan awal beserta klarifikasinya.
3. Jawaban yang ternyata permintaan baru juga diterima apa adanya; planner menyesuaikan rencananya.

Batasan:

- Maks 2 pertanyaan per thread, satu per waktu, dan tidak di langkah terakhir planner.
- Pertanyaan disimpan di memori proses: bila AIT di-restart, atau tidak dijawab dalam **2 jam**, thread ditutup
  sebagai *Dibatalkan* dan pesan berikutnya dijalankan sebagai thread baru (riwayat chat yang berisi pertanyaan tetap
  terbaca planner). Tombol *Batalkan* di detail thread juga menutup thread yang menunggu jawaban.
- Sesi dikenali dari id sesi klien (Claude Code, Codex, Telegram, …); klien yang tidak mengirim id sesi, dan prompt
  dari Dasbor, tidak pernah ditanya. Prompt di project lain dalam sesi yang sama menutup pertanyaan yang tertunda.
- Matikan lewat Pengaturan → *Planner boleh bertanya* bila Anda ingin planner selalu memutuskan sendiri.

### Aktivitas tim

**Proyek → Detail** menampilkan pekerjaan AIT yang aktif. Lintas mesin perlu project key dan long memory bersama yang sama. AIT membagikan ID thread, developer, branch, path relatif, perkiraan fungsi dan waktu kedaluwarsa, bukan prompt atau isi kode. Entri diperbarui tiap 30 detik, kedaluwarsa setelah dua menit dan dilepas saat jeda atau selesai. Ini peringatan, bukan kunci. Edit langsung lewat IDE tidak terpantau.

Sebelum tugas dikirim, file yang sama (termasuk tujuan pemindahan) dapat menjeda rencana. Jawab di halaman thread, chat atau `aithread thread approve <id> <pilihan>`: 1/once lanjut sekali, 3/deny batalkan sisanya, 7/wait cek hingga dua menit, 8/independent kerjakan hanya tugas yang tidak bergantung pada bagian bentrok lalu tanya lagi. 9/branch memindahkan worktree saat ini ke branch lokal baru hanya jika ditawarkan: izin fitur Git aktif, root repo bersih, HEAD dan branch tetap, tidak ada thread lokal lain, tugas yang terkirim atau rencana publikasi. Tidak ada commit atau push. Tanpa izin permanen; `chat -p -y` tidak menjawab pilihan ini. Tanpa saluran balasan, saat retry, pemulihan atau perbaikan otomatis, AIT memperingatkan tanpa menahan tugas. Gangguan penyimpanan dapat membuat benturan tidak terdeteksi.

### Izin developer

Beberapa hal membuat planner berhenti meminta izin, dengan mekanisme yang sama seperti pertanyaan (status **Menunggu
jawaban**, pesan berikutnya di sesi = jawaban, atau tombol di halaman thread untuk thread Dasbor):

- **`run_command`** — `CommandPolicy` memecah perintah tanpa shell. Pipeline yang semua bagiannya ada di allowlist
  baca saja langsung jalan (lewat Git Bash, atau `cmd.exe` bila tidak ada). Operator shell, ekspansi variabel,
  perintah di luar allowlist, atau `curl` yang mengirim data/menulis file butuh izin perintah; `curl` ke host luar
  butuh izin host. Disetujui → perintah dijalankan dan outputnya menjadi hasil tool; ditolak → planner diberi tahu.
- **`start_process`** — proses latar belakang (server dev, watcher) selalu butuh izin perintah. Disetujui → `BackgroundProcesses`
  menjalankannya (shell & environment sama dengan `run_command`), menunggu `wait_for_url` localhost / `wait_for_text` /
  `wait_seconds`, lalu mengembalikan id + output awal. Maks 3 per thread, umur maks 30 menit, dihentikan saat
  `submit_plan` diterima atau thread berakhir (thread yang menunggu jawaban membiarkannya hidup sampai batas umur).
- **`web_fetch`** — `WebFetcher` hanya GET, tanpa cookie/kredensial, redirect diikuti manual (maks 5, host dicek per
  hop), body maks 2 MB, HTML → Markdown, JSON dirapikan. localhost langsung; host lain butuh izin host yang sama dengan
  `curl`; alamat metadata cloud selalu ditolak (juga setelah DNS).
- **Tugas di luar root project** — validator menerima path absolut di luar root (kecuali folder sistem/program dan file
  kredensial) dan mencatat foldernya di `outsideFolders` rencana. Folder tanpa izin tersimpan → rencana ditahan;
  disetujui → rencana dipakai apa adanya (tanpa memanggil model lagi), `WorkspaceScope.AllowWrites` membuka folder itu
  untuk executor, dan jurnal mencatat path absolut agar rollback tetap bisa. Ditolak → planner merencanakan ulang.
- **Commit/push** — bagian `publish` rencana (hanya bila developer meminta). Setelah verifikasi, unit test, dan
  testing lolos, `GitPublisher` mengelompokkan file thread per repository; tanpa izin tersimpan, jawaban diakhiri kartu
  izin dan balasan `1`/`2`/`3` di sesi yang sama menjalankannya.
  Bila `publish.branch` diisi: `git switch -c` → commit → `push --set-upstream`; bila `publish.pullRequest` diisi, PR
  dibuka setelah push lewat `gh`/`glab` (tanpa shell, body lewat stdin), atau link compare/MR bila CLI tidak tersedia.

Izin *selalu* untuk perintah bisa berupa **pola** (`npm install *`, opsi 4): `ApprovalTargets` mencocokkan kata-kata awal
perintah tunggal tanpa operator/pipe/substitusi; saran pola tidak dibuat untuk perintah berisiko. `run_command` dan
`web_fetch` juga bisa didelegasikan ke tools node: di sana `CanApprove = false`, jadi hanya perintah baca saja / izin
tersimpan yang jalan dan sisanya dilaporkan ke planner.

Izin *selalu* disimpan di tabel `ApprovalGrants` (database lokal, tidak dibagi ke tim). Jeda izin tidak dihitung ke
batas pertanyaan planner dan tidak bergantung pada *Planner boleh bertanya*.

### Merujuk perubahan sebelumnya

Permintaan seperti *"test perubahan ini"*, *"review yang tadi"*, atau *"batalkan yang itu"* merujuk ke perubahan
sebelumnya tanpa menyebut yang mana. Planner mengartikannya sebagai file di bagian *perubahan di sesi ini* — **bukan
seluruh `git diff`**, karena sesi CLI lain (tab lain) bisa sedang mengubah folder yang sama. Sesi ditentukan dari
anchor `**AIT** · thread …` di riwayat chat, jadi dua tab = dua sesi yang tidak saling tercampur.

- Satu modul, atau permintaan menyebut modul/file/fitur → langsung dipakai.
- Lebih dari satu modul → planner [bertanya](#pertanyaan-dari-planner) dulu: satu pilihan per modul (maks 3 terbaru,
  dengan thread dan jumlah file-nya) plus *semua*. Anda juga boleh menjawab modul lain atau beberapa nomor sekaligus.
- Tanpa kemungkinan bertanya (Dasbor, Telegram, atau *Planner boleh bertanya* mati) → modul terbaru dipakai dan
  asumsi itu disebut di ringkasan.

### Bentuk rencana

```json
{
  "summary": "Menambah field Deskripsi pada form User …",
  "answer": null,
  "contract": [
    { "name": "UI input id", "value": "txtDescription" },
    { "name": "DTO property", "value": "Description" },
    { "name": "DB column", "value": "Description NVARCHAR(500) NULL", "note": "table Users" }
  ],
  "tasks": [
    {
      "id": "T1",
      "title": "Add description textarea to the user form",
      "file": "src/Web/Views/User/Index.cshtml",
      "action": "edit",
      "instruction": "After the txtName form group add …",
      "focus": [{ "startLine": 40, "endLine": 60 }],
      "context": [],
      "dependsOn": []
    },
    {
      "id": "T2",
      "title": "Send description in saveUser",
      "file": "src/Web/wwwroot/js/user.js",
      "action": "edit",
      "instruction": "In saveUser add description: $('#txtDescription').val() …",
      "context": [{ "file": "src/Web/Views/User/Index.cshtml", "startLine": 1, "endLine": 12, "note": "form markup" }]
    }
  ]
}
```

- **Kontrak** adalah kunci akurasi: semua nama lintas file ditetapkan sekali, sehingga tugas bisa berjalan paralel
  tanpa saling melihat.
- `focus` menandai area file target yang besar; `context` melampirkan potongan file lain (read-only) untuk executor.
- Permintaan tanpa perubahan file → `tasks` kosong dan jawaban di `answer`; tidak ada executor yang berjalan. Bila
  developer hanya meminta pengujian, `tasks` kosong disertai `tests.run` dan/atau `test` (lihat
  [Thread yang hanya menguji](#thread-yang-hanya-menguji)).
- Dengan katalog unit test aktif, field `tests` berisi keputusan per test terdaftar dan test baru (lihat
  [Keputusan planner](#keputusan-planner)).

### Validasi rencana

Rencana ditolak dan dikembalikan ke planner (memakan satu langkah) bila:

- lebih dari 40 tugas, atau `summary` kosong padahal ada tugas;
- id tugas ganda, `instruction` kosong (kecuali untuk `delete`/`move`/`extract`), `action` bukan
  `edit`/`create`/`delete`/`move`/`extract`;
- path (termasuk tujuan `to`) di luar root (perubahan hanya boleh di dalam root; membaca di luar root diperbolehkan),
  menunjuk folder, atau berada di folder yang disembunyikan;
- `edit` untuk file yang tidak ada, `create` untuk file yang sudah ada, atau dua tugas membuat/memindahkan file ke path
  yang sama;
- `delete`/`move` untuk file yang tidak ada; `move` tanpa `to`, ke file yang sudah ada, atau hanya mengubah huruf
  besar/kecil;
- `extract` tanpa `members`, tanpa `to`, bukan file `.cs`, atau ke file yang juga dibuat tugas `create` (beberapa
  `extract` boleh mengisi file baru yang sama);
- file yang dihapus atau dipindahkan juga disentuh tugas lain. File hasil `move` atau file baru hasil `extract` boleh
  di-`edit` asal tugas itu bergantung (`dependsOn`) pada tugas `move`/`extract`-nya;
- `dependsOn` menunjuk tugas yang tidak ada, dirinya sendiri, atau membentuk siklus;
- bagian `tests` tidak valid (lihat [Keputusan planner](#keputusan-planner)).

Path dinormalisasi (`\` → `/`, relatif terhadap root). Penolakan tercatat di log aktivitas thread.

## 4. Eksekusi paralel

- Tugas tanpa ketergantungan langsung berjalan; tugas lain mulai begitu semua `dependsOn`-nya **berhasil**. Jika
  salah satu gagal, tugas penunggu **dilewati**.
- Dua batas berlaku bersamaan: *Maks paralel* (per thread) dan *Max paralel* tiap node (lintas semua thread).
- Mode **Kapasitas** memilih Executor berdasarkan slot kosong, lalu prioritas dan giliran. Mode **Adaptif** juga menilai
  riwayat dan batas backend. Jika model tetap tidak tersedia setelah retry yang berlaku, tugas dapat dilanjutkan oleh
  [node cadangan](02-konfigurasi.md#node-cadangan) yang dikonfigurasi.
- Sebelum menulis file untuk pertama kali, isi asli file dicatat agar thread bisa dibatalkan
  ([rollback](04-penggunaan.md#membatalkan-perubahan-file-rollback)).
  Setelah setiap penulisan, hash isi yang ditulis juga dicatat.
- Durasi eksekusi terukur berbeda dari estimasi jalur kritis. Antrean dan batas kapasitas juga dapat memengaruhi durasi.
  Lihat [Orkestrasi adaptif dan performa](13-orkestrasi-adaptif.md) untuk interpretasi Benchmark, pengelompokan tugas, dan pemulihan.

### Hapus, pindah file, dan pindah member C#

Selain `edit` dan `create`, sebuah tugas bisa berupa:

- `delete` — menghapus satu file;
- `move` — memindahkan/me-rename satu file ke path `to`. Isinya tidak berubah (byte demi byte);
- `extract` — memindahkan member C# (`members`: method, property, field, event, nested type) dari file `.cs` ke file
  `.cs` lain (`to`). Lihat [Pindah member C#](#pindah-member-c-extract).

Ketiga aksi ini dijalankan **langsung oleh AIT tanpa model** (tanpa token, tanpa node executor; di detail thread
kolom node bertuliskan *tanpa model*), di bawah lock file yang sama dengan executor. Folder yang menjadi kosong setelah
file diambil darinya ikut dihapus (tidak pernah root project). Bila isi file yang dipindahkan juga perlu berubah
(namespace, import, nama class), planner menambah tugas `edit` di path baru yang bergantung pada tugas `move`; referensi
ke file itu di file lain diubah lewat tugas `edit` masing-masing. Seperti penulisan executor, isi asli file dicatat
dulu sehingga hapus dan pindah ikut dikembalikan saat
[rollback](04-penggunaan.md#membatalkan-perubahan-file-rollback).

#### Pindah member C# (`extract`)

Untuk memecah class besar menjadi beberapa file `partial` (atau memindahkan method ke file lain), planner memakai
`extract`, bukan `create` + `edit`. Executor tidak bisa diandalkan untuk menyalin atau menghapus ribuan baris: ia hanya
melihat potongan file besar dan outputnya dibatasi *max tokens*, sehingga pemindahan berhenti di tengah dan build gagal
karena member ganda.

AIT mengerjakan `extract` dengan parser C# (Roslyn), dalam hitungan milidetik:

- Member disalin **apa adanya** (isi, komentar dokumentasi, indentasi). Semua overload dengan nama yang sama ikut
  pindah; field dengan beberapa variabel dalam satu deklarasi harus dipindah bersama.
- Class sumber (dan class pembungkusnya bila nested) diberi `partial` bila belum.
- File tujuan baru mendapat `using`, namespace (gaya blok atau *file-scoped* mengikuti sumber), dan header class yang
  sama tanpa atribut, base class/interface, dan constraint (cukup di bagian utama).
- File tujuan yang sudah ada harus berisi bagian `partial` dari class yang sama; member ditambahkan di akhir class.
  Member yang sudah ada di tujuan dengan signature sama hanya dihapus dari sumber (tidak digandakan).
- `#region`/`#if` di sekitar member tetap di file sumber agar tetap seimbang. Constructor dan operator tidak bisa
  dipindah.
- Beberapa `extract` dari file sumber yang sama berjalan paralel; lock file membuat masing-masing bekerja pada isi
  terbaru.

### Yang dilihat executor

1. Prompt peran executor (+ instruksi tambahan node, + isi skill node; lihat [Skill pada node](#skill-pada-node)).
2. Bagian rencana yang sama untuk semua tugas: kontrak dan ringkasan rencana (sebagai konteks saja). Bagian ini
   sengaja paling depan agar executor-executor satu rencana berbagi awal prompt yang sama di prompt cache provider.
3. Judul, aksi, dan path file target; instruksi.
4. Potongan referensi dari `context` (maks 250 baris per potongan, total maks 40.000 karakter).
5. Isi file target:
   - file ≤ `ExecutorFullFileMaxLines` (400) baris → utuh;
   - file lebih besar → potongan di sekitar `focus` ±40 baris dengan penanda `... (lines X-Y not shown) ...`;
     tanpa `focus` → 400 baris pertama;
   - file baru → keterangan bahwa file belum ada.

### Format jawaban executor

```
<<<<<<< SEARCH
        <input type="text" id="txtName" class="form-control" />
    </div>
=======
        <input type="text" id="txtName" class="form-control" />
    </div>
    <div class="mb-3">
        <label for="txtDescription">Deskripsi</label>
        <textarea id="txtDescription" class="form-control" rows="3"></textarea>
    </div>
>>>>>>> REPLACE
SUMMARY: Added the txtDescription textarea after the name field.
```

Blok dengan SEARCH kosong berarti membuat file baru (isi lengkap di bagian REPLACE).

### Menerapkan edit

1. File target **dibaca ulang di dalam lock per file** — tugas lain di file yang sama mungkin sudah mengubahnya.
2. Setiap blok dicocokkan bertahap: teks persis → baris per baris mengabaikan spasi di akhir baris → mengabaikan
   indentasi (indentasi pengganti disesuaikan). Kecocokan lebih dari satu tempat **ditolak**, tidak ditebak.
3. **All-or-nothing**: file hanya ditulis bila semua blok berhasil.
4. BOM dan gaya line ending (CRLF/LF) file asli dipertahankan; file baru memakai line ending sistem.
5. Bila gagal (tidak ada blok valid, SEARCH tidak ketemu, output terpotong), executor menerima pesan error beserta
   isi file terkini lalu mencoba ulang hingga *Retry executor* kali.

Diff yang ditampilkan di detail thread dibangun dari blok-blok tersebut.

## 5. Verifikasi: build dan reviewer

Setelah eksekusi, bila minimal satu tugas berhasil, AIT memeriksa hasilnya (status thread *Verifikasi*). Tahap ini
berjalan bila ada salah satu dari:

- **perintah build**: *Build & verifikasi otomatis* menyala di Pengaturan dan project punya perintah build;
- **node Reviewer** aktif (yang prioritasnya terkecil dipakai);
- **unit test**: project punya [katalog unit test](#unit-test) aktif dan suite yang dikenali.

Perintah build dipilih dari manifest project, **bukan oleh model** (model hanya boleh memilih manifest lain di dalam
root lewat `run_build`):

| Stack | Perintah | Target default |
|---|---|---|
| .NET | `dotnet build <file> -v:q -p:GenerateFullPaths=true -p:CopyRetryCount=1 -p:NuGetAudit=false` | `.sln`/`.slnx` paling dangkal, kalau tidak ada `.csproj`/`.fsproj`/`.vbproj` paling dangkal. Verifikasi setelah eksekusi mem-build solution yang **memuat semua project file yang diubah**: repository dengan beberapa solution (mis. template + sample) mem-build solution sample bila perubahannya ada di sana |
| .NET Framework (csproj format lama/non-SDK, mis. ASP.NET MVC 5) | `MSBuild.exe <file> -restore -t:Build -m -nr:false -p:RestorePackagesConfig=true …` dari Visual Studio / Build Tools (dicari lewat `vswhere`, lalu folder standar `Program Files\Microsoft Visual Studio`) | sama dengan .NET; solution dianggap format lama bila salah satu project-nya format lama atau berisi web site project |
| Node.js | `tsc --noEmit` (TypeScript lokal di `node_modules`), kalau tidak ada `npm run build` | `package.json` paling dangkal yang punya salah satunya |
| Go | `go build ./...` | `go.mod` |
| Rust | `cargo check --message-format short` | `Cargo.toml` |
| Java (Maven) | `mvnw`/`mvn -q -B compile` | `pom.xml` |

Stack lain (Python, PHP, Gradle, …) tidak punya perintah build; verifikasinya hanya lewat Reviewer bila ada.

Build .NET selalu **incremental tanpa clean** (`dotnet build` / `msbuild -t:Build`), jadi perubahan kecil cukup
beberapa detik. File di `bin` milik program yang sedang berjalan juga tetap utuh: clean akan menghapus semua file di
sekitar file yang terkunci (mis. `*.runtimeconfig.json`, `*.deps.json`) tanpa menyalinnya lagi. Copy ke `bin` yang gagal karena file terkunci (`MSB3021`/`MSB3027`) tetap dihitung lolos: kodenya sudah
terkompilasi. Project format lama
tidak bisa di-build `dotnet build` karena meng-import target milik Visual Studio (mis.
`Microsoft.WebApplication.targets`). Kalau MSBuild Visual Studio tidak ada, project itu tidak di-build sama sekali
(tidak diganti build stack lain seperti `npm run build` di sebelahnya). Build yang gagal **hanya** karena toolchain
kurang (`MSB4019` target import tidak ada, `MSB4236` SDK tidak ada, `NETSDK1045` target framework tidak didukung)
dilaporkan sebagai "build tidak bisa dijalankan" (🟡): bukan masalah kode, jadi tidak dibuatkan tugas perbaikan.

Satu putaran verifikasi:

1. **Build** (bila ada perintahnya). Satu build per project pada satu waktu (dua build berebut `obj/`). Build
   dihentikan beserta proses anaknya bila melewati *Timeout build* atau thread dibatalkan. Error dibaca dari output
   (format MSBuild/Roslyn, tsc, Maven, dan `file:baris:kolom` untuk Go/Rust); bila tidak ada error yang dikenali,
   120 baris terakhir output yang dipakai.
2. **Reviewer** (bila ada node aktif). Ia menerima permintaan, rencana, kontrak, instruksi dan diff setiap tugas (maks
   150 baris per tugas), dan hasil build, lalu menjawab JSON: disetujui, atau daftar masalah per file — kebutuhan yang
   terlewat, nama yang tidak cocok antar file/kontrak, salah ketik, `using`/import yang kurang, dan penyebab error
   build. Gaya, refactor, dan hal di luar permintaan tidak dilaporkan. Reviewer yang gagal dihubungi atau menjawab
   bukan JSON hanya membuat review dilewati. Reviewer berjalan bersamaan dengan build; bila build tidak lolos, review
   itu dibatalkan dan diulang dengan hasil build-nya.
3. **Unit test** (bila build lolos atau tidak ada perintah build): test relevan dijalankan dan dibandingkan dengan
   hasil sebelum perubahan; kegagalan didiagnosis node Tester (bila ada) — lihat [Setelah build](#setelah-build).
4. **Tugas perbaikan**. Masalah dikelompokkan per file menjadi tugas `V<putaran>-<n>` (mis. `V1-1`) yang dikerjakan
   executor seperti tugas biasa, dengan instruksi berisi error build (baris, kolom, kode, pesan), temuan reviewer, dan
   instruksi tugas awal file itu sebagai konteks. *Focus* diarahkan ke awal file (tempat `using`/import) dan ke baris
   setiap error atau baris yang dikutip reviewer. Nama yang dikutip pesan error (mis. `OracleEntities` pada
   `CS7036 … 'OracleEntities.OracleEntities(string)'`) dicari di bagian lain file yang sama: maksimal 6 baris yang
   memakainya ikut masuk *focus* dan instruksi sebagai pola yang harus diikuti. Tanpa ini, executor file besar hanya
   melihat ±40 baris di sekitar error dan tidak tahu cara yang dipakai method lain. Lalu putaran berikutnya dimulai.

   Nama yang tidak ditemukan (`CS0103`, `CS0117`, `CS1061`) diperbaiki di **file yang seharusnya mendeklarasikannya**,
   bukan di file pemanggil, bila tepat satu tugas lain (file C#) menyebut nama itu di instruksinya dan file tersebut
   belum memuat nama itu sama sekali. Instruksinya menyebut lokasi pemanggil, dan baris pemanggil (±5 baris) ikut
   sebagai excerpt referensi supaya signature-nya cocok. Tanpa itu executor file pemanggil hanya bisa menjawab
   "pemanggilannya sudah sesuai kontrak" dan putaran perbaikan terbuang.

   Pengecualian: error member ganda C# (`CS0111`, `CS0102`) antara file yang **diisi** thread ini (tugas `create`
   atau tujuan `extract`) dan file yang sudah ada sebelumnya berarti pemindahan member belum tuntas. Untuk itu dibuat
   tugas `extract` (tanpa model) dari file lama ke file baru, sehingga salinan di file lama yang dihapus — bukan
   salinan di file baru. Tugas perbaikan lain pada kedua file menunggu tugas ini, dan temuan reviewer untuk kedua
   file itu ditunda ke putaran berikutnya (reviewer memeriksa ulang setelah pemindahan).

Batas dan aturan:

- Maksimal *Putaran perbaikan* putaran (default 2). Nilai `0` = hanya verifikasi dan laporkan. Regresi unit test punya
  batas sendiri: 3 putaran perbaikan (tetap mati bila nilai ini `0`).
- Error build hanya diperbaiki otomatis di **file yang diubah thread ini** (atau, untuk nama yang tidak ditemukan, di
  file yang menurut rencana harus mendeklarasikannya). Error di file lain (mungkin sudah ada
  sebelum thread), di folder hasil generate, di luar root, atau tanpa file (mis. paket NuGet tidak ditemukan)
  dilaporkan apa adanya. Reviewer tetap boleh menunjuk file lain bila jelas rusak akibat perubahan, dan boleh
  meminta **file baru** (`"create": true`, mis. handler yang diminta source generator: `MSG0005` Mediator tanpa
  handler) yang menjadi tugas `create`. Temuan pada file yang tidak ada tanpa tanda itu tetap dilaporkan saja.
- Error `MSB3021`/`MSB3026`/`MSB3027` (file output terkunci oleh aplikasi yang sedang berjalan) dianggap **lolos**:
  kodenya berhasil dikompilasi.
- Build yang timeout atau tidak bisa dijalankan (toolchain tidak terpasang) tidak diulang di putaran berikutnya.
- Verifikasi berhenti bila tidak ada tugas perbaikan yang berhasil, atau masalah yang tersisa tidak bisa diperbaiki
  otomatis.

Hasilnya: **Lolos**, **Masih ada masalah**, atau **Tidak dapat dipastikan** (build tidak bisa jalan dan tidak ada
review). Thread tetap *Selesai*; masalah yang tersisa dicatat di kolom error thread dan disebutkan wrapper. Detail
setiap putaran tampil di kartu *Verifikasi* pada detail thread.

## 6. Testing (Auto Testing)

Bila node Planner yang dipakai menyalakan **Auto Testing** (modal node Planner) dan ada node **Tester** aktif, AIT
mencoba perubahan di aplikasi yang **sedang berjalan** setelah verifikasi (status thread *Testing*). Yang dipakai node
Tester aktif dengan prioritas terkecil.

### Rencana testing dari planner

Saat Auto Testing menyala, prompt planner mendapat bagian *Auto Testing* dan `submit_plan` mewajibkan field `test`
untuk rencana yang mengubah file. Di situ planner menilai **seperti apa perubahan itu terlihat dari luar**:

```json
"test": {
  "level": "ui",
  "baseUrl": "http://localhost:5000",
  "notes": "Menu Master → User.",
  "scenarios": [
    {
      "title": "Simpan user dengan deskripsi",
      "target": "/User",
      "steps": ["Klik Tambah", "Isi #txtDescription dengan 'AIT test'", "Klik Simpan"],
      "expect": "Baris baru di tabel menampilkan deskripsi 'AIT test'"
    }
  ]
}
```

- `level`: `ui` bila perubahan tampil di halaman (tester mengendalikan browser dan boleh memanggil endpoint juga),
  `api` bila hanya bisa dicapai lewat endpoint HTTP, `none` bila tidak bisa dicoba dari luar (refactor, script build,
  library, script database saja) — alasannya di `notes`. Untuk background job dan sistem eksternal lihat di bawah.

#### Background job dan sistem eksternal

Kode yang hanya jalan di background (job Hangfire/Quartz, hosted service, consumer antrian, sync terjadwal) atau yang
efeknya hanya terlihat di sistem eksternal **tidak dites dengan memicu job-nya**. Bila project punya katalog unit test
(atau bisa dibuatkan test project, lihat [Keputusan planner](#keputusan-planner)), planner menambah **unit test
dry-run**:

- test memanggil method yang dijalankan job itu **langsung**, dengan API eksternal, database, antrian, dan jam
  dipalsukan (mock/fake): tidak ada yang keluar dari proses, tidak ada data yang benar-benar tertulis;
- input-nya persis kasus yang diubah (record dari API eksternal, field kosong, respons error), lalu hasilnya di-assert;
- bila method itu tidak bisa dipanggil tanpa framework job-nya (static, membuat `HttpClient`/`DbContext` sendiri),
  planner menambah refactor kecil agar fake bisa dimasukkan;
- `level` = `none` (atau tetap `ui`/`api` untuk bagian yang memang tampil di aplikasi) dan `notes` menyebut test-nya.
  Hasilnya ada di bagian *🧪 Unit test*, bukan langkah manual untuk developer.

Test itu masuk katalog, jadi ikut menjaga regresi di thread berikutnya. Tanpa katalog unit test (mode *Mati* atau
*Buat unit test baru* = *Tidak pernah*) testing tetap dilewati dengan alasan dari planner.
- `baseUrl`: dicari planner sendiri dari `Properties/launchSettings.json`, `appsettings*.json` (Kestrel/`urls`), script
  `package.json` dan konfigurasi dev server (vite, next, angular), `.env` (`PORT`), atau port `docker-compose`. Harus
  alamat mesin ini: `localhost`, `*.localhost`, `127.0.0.1`, atau `[::1]`.
- `scenarios`: 1–6 skenario (jalur utama dulu, lalu kasus tepi yang ditangani perubahan), masing-masing dengan `steps`
  yang memakai nama dari kontrak dan `expect` yang bisa dilihat (teks, nilai, status code, field respons).
- Validator mengembalikan rencana ke planner bila `test` tidak ada, `level` tidak dikenal, `baseUrl` kosong atau bukan
  localhost, tidak ada skenario, atau skenario tanpa `expect`. Tanpa node Tester aktif planner tidak diminta bagian ini,
  dan bagian `test` yang tetap dikirim diabaikan. Rencana tanpa tugas hanya dites bila developer memang hanya meminta
  pengujian (lihat [Thread yang hanya menguji](#thread-yang-hanya-menguji)).

### Jalannya testing

1. **Dilewati** bila `level` = `none` (progres: *Testing · dilewati* + alasan planner), atau bila build terakhir masih
   gagal (aplikasi belum bisa memuat perubahan). Tidak berjalan sama sekali bila tidak ada tugas yang berhasil (kecuali
   thread yang hanya menguji).
2. **Cek aplikasi**: sebelum memanggil model, AIT mengirim `GET` ke `baseUrl` (5 detik). Respons apa pun (juga 404 atau
   redirect ke login) berarti aplikasinya berjalan. Tanpa respons, **AIT menjalankan aplikasinya** (lihat
   [Menjalankan aplikasi](#menjalankan-aplikasi)) dan menunggu sampai `baseUrl` menjawab. Bila tetap tidak menjawab,
   semua skenario *tidak bisa dicek* tanpa token terpakai, dengan alasannya (perintah tidak dikenali, exit code dan
   output terakhir, atau batas waktu).
3. **Tester** bekerja dalam loop tool-nya sendiri (maks 40 langkah). Ia melihat permintaan, ringkasan rencana, kontrak,
   diff tiap tugas yang berhasil (maks 80 baris per tugas), [endpoint dari kode](#endpoint-dari-kode), dan rencana
   testing — bukan kode lain. Tool-nya:

| Tool | Level | Keterangan |
|---|---|---|
| `http_request(method, url, headers?, body?)` | ui, api | `url` = path relatif `baseUrl` atau URL localhost absolut. Body objek/array dikirim sebagai JSON. Cookie dari respons sebelumnya ikut terkirim (login sekali, lalu panggil endpoint yang dilindungi). Aplikasi dengan Windows Authentication (IIS/Negotiate) otomatis memakai akun Windows yang menjalankan AIT. Redirect tidak diikuti (302 menampilkan `Location`). Timeout 30 detik; body dibaca maks 512 KB, JSON dirapikan. |
| `browser_open(url)` | ui | Membuka halaman di **browser yang tampil di layar** (non-headless). Hanya localhost. |
| `browser_snapshot()` | ui | Halaman sebagai *accessibility snapshot* Playwright: elemen beserta `ref` (mis. `[ref=e12]`), teks, dan nilai field. |
| `browser_click`, `browser_fill`, `browser_select` | ui | Elemen dipilih lewat `ref` dari snapshot terakhir, atau selector CSS/Playwright (`#txtDescription`, `text=Simpan`); `element` = nama elemen yang tampil di progres. `browser_fill` bisa menekan Enter sesudahnya. |
| `browser_press(key)`, `browser_wait(text?, gone?, seconds?)` | ui | Menekan tombol (`Enter`, `Escape`, `Control+A`, …); menunggu teks muncul/hilang atau beberapa detik (maks 15). |
| `report_test(summary, scenarios)` | — | Mengakhiri testing dengan `passed` / `failed` / `blocked` per skenario beserta penjelasannya. |
| `ask_login(reason, loginUrl?)` | — | Hanya untuk thread dari chat (Claude Code/Codex/…, ada id sesi). Menghentikan testing untuk meminta login ke developer — lihat [Login](#login). |

   Setiap aksi browser dijawab dengan URL, judul, kejadian sejak aksi sebelumnya — error console, error JavaScript yang
   tidak tertangkap, request 4xx/5xx atau gagal (termasuk stylesheet, script, dan gambar), serta dialog (`alert`/`confirm`
   otomatis diterima) — lalu snapshot (maks 12.000 karakter). Request dicatat dengan path dan jenis resource. Aksi dijalankan pelan (250 ms per langkah) agar bisa
   diikuti mata, dengan timeout 10 detik; elemen yang tidak ditemukan dilaporkan ke tester bersama snapshot terbaru. Tab
   baru atau popup otomatis diikuti. Beberapa tool dalam satu giliran dijalankan berurutan.
4. **Progres** di CLI: fase `🧪 Testing · UI · http://localhost:5000 · model`, satu baris per tool (mis.
   `browser_fill  Deskripsi ← "AIT test"`), dan untuk `http_request` status, durasi, content type, serta 8 baris pertama
   body respons di bawahnya.

Hasil build dan unit test berasal dari runner AIT, bukan dari komentar Reviewer atau Tester. Detail thread mencatat
waktu cek dan startup aplikasi, waktu membuka/mengoperasikan browser, serta waktu respons model Tester (di luar antrean).
Total Testing juga mencakup persiapan, tool lain, dan penutupan.

Laporan browser menggabungkan pesan console bila request dan status yang sama sudah tercatat. Respons hanya ditandai
*diharapkan* bila setiap skenario dalam run mencantumkan `expectedBrowserResponses` dengan `method`, `path` (termasuk
query bila ada), serta `status` yang cocok persis pada origin aplikasi. Contoh: `GET /api/auth/me` dengan status `401`
untuk halaman anonim. Status yang tidak cocok tetap tampil di diagnostik browser.

### Endpoint dari kode

Path endpoint tidak ditebak dari nama class. Saat testing dimulai (setelah perubahan diterapkan, jadi endpoint baru
ikut), `Testing/AspNetRoutes` membaca atribut route ASP.NET (Core MVC/Web API dan Web API 2) di semua file `.cs` project
dengan Roslyn, tanpa build:

- `[controller]` = nama class tanpa `Controller` (`OutletUnionApiController` → `OutletUnionApi`), `[action]` = nama
  method (`[ActionName]`, akhiran `Async` dibuang), `[area]` = `[Area]`, `{version:apiVersion}` = `[ApiVersion]`
  (`"1.0"` → `1`); parameter `{controller}`/`{action}` di template diisi nama yang sama.
- `[Route]`/`[RoutePrefix]` class digabung dengan `[HttpGet("…")]`, `[HttpPost]` + `[Route("…")]`, `[AcceptVerbs]` di
  method; template method yang diawali `/` atau `~/` tidak digabung. Class tanpa route memakai route base class-nya (juga
  di file lain). Controller tanpa atribut route sama sekali dianggap memakai route default `{controller}/{action}`.

Hasilnya dipakai di dua tempat:

- **Brief tester** mendapat bagian `# Endpoints in the code` (maks 30): route di file yang diubah thread dan route yang
  dituju skenario. Target skenario yang tidak dilayani route mana pun tetapi jelas mirip satu route (segmen sama, satu
  atau dua ditulis sedikit beda, mis. `OutletUnion` untuk `OutletUnionApi`) diganti ke route itu, termasuk di
  langkah-langkahnya, dengan catatan path yang ditulis planner.
- **Setelah 404**, jawaban `http_request` ke tester diberi catatan AIT: route di kode yang paling mirip, atau bila path
  itu memang ada di kode, kemungkinan aplikasi belum memuat perubahan (perlu restart/build ulang). Tanpa route yang
  mirip, tester diarahkan ke `/swagger/index.html`; respons halaman Swagger UI selalu diberi daftar dokumen OpenAPI yang
  disebutnya (`Testing/SwaggerDocuments`, mis. `/swagger/OutboundService/swagger.json`).

Planner juga diberi aturan token yang sama saat menulis `target`.

### Menjalankan aplikasi

Bila `baseUrl` tidak menjawab, AIT menjalankan aplikasinya sendiri untuk testing itu (`Testing/AppLaunchResolver` +
`AppLauncher`). Perintahnya tetap per stack dan tidak pernah dari model:

| Urutan | Kondisi | Perintah |
|---|---|---|
| 1 | `.aithread/project.json` punya `"run"`, mis. `{ "key": "eep", "run": "npm run dev:all" }` | perintah itu, lewat `cmd /c` (Windows) atau `sh -c`, di root project |
| 2 | Project ASP.NET Core (`Microsoft.NET.Sdk.Web`): yang punya launch profile `Project` di `Properties/launchSettings.json` dengan port `baseUrl`, atau satu-satunya | `dotnet run --project <csproj> --launch-profile <profile> --urls <origin baseUrl>` di folder project. Profile yang hanya berisi alamat itu didahulukan (`http` untuk `http://localhost:5211`, bukan `https` yang juga memuatnya); environment variable profile itu menang atas bawaan AIT. Tanpa profile yang cocok: `--no-launch-profile` |
| 3 | Laravel (`artisan` di root) | `php artisan serve --host=<host> --port=<port>` |
| 4 | `package.json` (yang paling dangkal) dengan script `dev`, `start`, atau `serve` | `npm run <script>`; `node_modules` harus sudah ada |

- Environment tambahan: `PORT`, `ASPNETCORE_URLS` (origin `baseUrl`), `ASPNETCORE_ENVIRONMENT`/`DOTNET_ENVIRONMENT` =
  `Development`, `BROWSER=none`. Dev server yang tidak membaca `PORT` (mis. vite) tetap memakai port dari konfigurasinya;
  planner mengambil `baseUrl` dari konfigurasi yang sama.
- AIT menunggu sampai `baseUrl` menjawab (dicek tiap detik, maks 3 menit, karena `dotnet run` membuild dulu). Proses
  yang berhenti sebelum menjawab dilaporkan dengan exit code (kode crash Windows juga dalam hex, mis. `0xC0000005`);
  yang tidak menjawab dalam 3 menit dihentikan. Satu kalimat penyebabnya tampil di laporan, lalu 15 baris terakhir
  output aplikasi di blok **Output aplikasi** (jawaban akhir dan detail thread). Warning build (`warning NU1903: …`,
  `warning CS…`, `npm warn …`) tidak ikut, agar error start-nya (mis. stack trace) tidak tertutup. Bila aplikasi lain sempat menjawab di URL itu (dijalankan developer atau thread lain), aplikasi itu yang
  dipakai.
- Progres: `🚀 Aplikasi belum jalan, AIT menjalankannya: …` lalu `🟢 Aplikasi menjawab di …`. Laporan testing (jawaban
  akhir dan detail thread) menyebut *dijalankan AIT* beserta perintahnya.
- Setelah testing (juga bila dibatalkan) proses itu dihentikan beserta semua proses turunannya. Aplikasi yang sudah
  berjalan sebelum testing tidak pernah dihentikan.
- Tidak didukung otomatis: project .NET Framework lama (IIS Express), beberapa project web .NET tanpa port yang cocok,
  dan stack lain (Python, Go, Java, Docker, …). Pakai `"run"` di `.aithread/project.json` atau jalankan sendiri. Untuk
  perubahan yang langsung termuat, `dotnet watch`/dev server yang Anda jalankan sendiri tetap paling cepat.

### Browser tester

- Dipakai **Microsoft Edge** (bawaan Windows), lalu **Google Chrome**, lalu **Chromium** milik Playwright (diunduh sekali
  ±150 MB ke `%LOCALAPPDATA%\ms-playwright` bila keduanya tidak ada). Driver Playwright ikut terpasang bersama AIT
  (folder `.playwright` di samping `AIThread.exe`), tetapi tanpa `node.exe`-nya agar paket tidak membengkak ±90 MB.
  Node.js untuk driver dicari saat browser tester pertama kali dibuka: env `PLAYWRIGHT_NODEJS_PATH` → `node.exe`
  bawaan driver (build dev) → `node` di `PATH` (versi 20+) → unduhan sebelumnya → unduh Node.js resmi sekali (±36 MB,
  dicek SHA-256 dari nodejs.org) ke `%LOCALAPPDATA%\AIThread\node\v<versi>\node.exe`.
- Profilnya terpisah dari browser harian Anda, di `%LOCALAPPDATA%\AIThread\tester-browser\<browser>`. Cookie persisten
  ikut tersimpan antar testing, tetapi jangan mengandalkannya untuk login: session cookie hilang saat jendela ditutup.
  Pakai [Login](#login).
- Hanya satu browser tester terbuka pada satu waktu; testing UI thread lain menunggu giliran. Jendela ditutup 2 detik
  setelah testing selesai. Testing API tidak membuka browser.
- Browser hanya terlihat bila AIT berjalan di sesi Windows Anda (tray/menu `AIThread.exe`), bukan sebagai service.

### Login

Bila aplikasi meminta login dan tester belum punya akun, **tester bertanya ke Anda di chat**:

1. Tester memanggil `ask_login` (mis. *`/User` mengalihkan ke halaman login*). Testing berhenti di situ; skenario yang belum
   dicek menjadi *tidak bisa dicek — Butuh login*. Thread tetap **selesai** seperti biasa (wrapper, file berubah, footer),
   dan bagian *Testing* di akhir jawaban ditutup dengan:

   ```
   🔐 Tester butuh login — /User mengalihkan ke halaman login (`/Account/Login`)

   Balas pesan ini dengan `login <username> <password>` (akun uji) untuk menjalankan testing lagi dengan akun itu. …
   ```

2. Anda membalas di chat yang sama, mis. `login admin rahasia123`. Format lain yang diterima: balasan pendek berlabel
   seperti `username: admin` + `password: rahasia123` (urutan bebas). Pesan lain dianggap prompt biasa.
3. AIT menjalankan **testing thread tadi lagi** dengan akun itu — tanpa planner dan tanpa mengubah kode — dan
   menampilkan progres serta bagian *Testing* barunya sebagai balasan. Kalau login ditolak, tester boleh bertanya lagi.

Penanganan password:

- Tester (model) **tidak pernah melihat password**. Ia hanya diberi username dan placeholder `{{password}}`; AIT
  menggantinya dengan nilai asli saat `browser_fill` atau `http_request` dijalankan, lalu menyamarkannya lagi di semua
  yang kembali ke model, di progres, log, dan laporan testing.
- Password **tidak ditulis ke disk** (database, log, laporan). Ia disimpan di memori proses AIT untuk sesi chat itu dan
  project itu selama 8 jam, sehingga thread berikutnya di sesi yang sama langsung login tanpa ditanya ulang. Hilang bila
  AIT di-restart.
- Riwayat chat berisi balasan `login …` ikut terkirim bersama setiap prompt berikutnya; AIT menyamarkan password itu
  sebelum riwayat sampai ke planner atau model lain.
- Balasan Anda tetap tercatat di riwayat chat CLI (mis. transcript Claude Code). Pakai **akun uji**, bukan akun pribadi.
- Pertanyaan menunggu 2 jam. Thread dari Dasbor atau Telegram tidak bisa ditanya; isi username & password di modal
  **🧪 Ulangi testing** detail thread (juga tidak disimpan).
- **Captcha**: di lingkungan pengembangan captcha biasanya tidak diperiksa asal terisi, jadi tester mengisi field captcha
  dengan nilai apa saja (mis. `1234`) dan lanjut; widget centang (reCAPTCHA, hCaptcha, Turnstile) diklik sekali. Bila
  aplikasi tetap menolak, skenario di baliknya *tidak bisa dicek* dengan keterangan captcha tidak di-bypass di lingkungan
  ini — tester tidak meminta apa pun ke chat untuk itu.
- Alternatif lama tetap berlaku: kredensial yang ditulis di *Instruksi tambahan* node Tester dipakai tester (tetapi
  tersimpan apa adanya, terkirim ke model, dan ikut export profil setup — hindari untuk password).

### Akun uji (berganti user)

Alur bisnis jarang selesai di satu user: pengaju submit, atasan level 1 meng-approve, HR level 2, dan seterusnya. Untuk
itu tiap project punya **akun uji** (Proyek > Detail → *Akun uji*), dibagi ke semua developer project lewat project
key dan ikut store long memory seperti katalog unit test.

- Tiap akun: **username**, **peran** (*Pengaju*, *Atasan*, *HR*, *Administrator*, …), **atribut bebas** (NIK, Unit,
  Level approval, Atasan = username atasannya, …), dan catatan. Username unik per project, tidak peka huruf besar/kecil.
- **Tidak ada password per akun.** Project punya satu **Password dev**: kosong = bawaan `Test@1234` (cukup panjang, ada
  huruf besar, angka, dan simbol, supaya lolos validasi browser yang umum). Nilai ini bukan rahasia dan terlihat oleh
  semua developer project; untuk password asli tetap pakai balasan `login <user> <password>` (memori saja).
- Brief planner dan tester mendapat bagian `# Test accounts` (username · peran · atribut, tanpa password). Planner
  memberi skenario field **`actor`** (username atau peran dari daftar itu); validator menolak aktor yang tidak dikenal.
  Alur yang melewati beberapa user ditulis sebagai beberapa skenario berurutan, masing-masing dengan aktornya.
- Tool tester **`switch_user(account)`** menjadikan satu akun aktif:
  - **browser**: jendela yang terbuka ditutup, dan tool browser berikutnya membuka **profil browser milik akun itu**
    (`%LOCALAPPDATA%\AIThread\tester-browser\accounts\<project>-<username>\<browser>`), terpisah per project karena cookie
    `localhost` tidak dipisah per port. Login akun itu bertahan untuk run berikutnya;
  - **HTTP**: `http_request` memakai cookie jar akun itu (sesi akun lain tetap utuh dalam run yang sama);
  - **placeholder**: `{{username}}` = username akun aktif, `{{password}}` = Password dev project. Model tidak pernah
    melihat nilainya, dan nilainya disamarkan lagi di semua output.
- Progres `👤 switch_user`, laporan menyebut `akun pengaju01, atasan01` dan aktor per skenario
  (`✅ **Approve** (atasan01) — …`). Bila password dev bawaan yang dipakai, laporan memberi catatan dan menautkan ke
  kartu *Akun uji*.
- **Password dev ditolak**: tester memanggil `ask_login` dengan `kind: "dev_password"`. Jawaban akhir meminta balasan
  `password dev <nilai>`. Nilai itu disimpan sebagai Password dev project (sumber *chat*), lalu testing thread tadi
  diulang dengan akun uji. Balasan `login <user> <password>` tetap bisa dipakai sebagai gantinya (hanya untuk sesi itu).

#### Login as / impersonate

Banyak aplikasi internal punya fitur admin *login sebagai user lain*. Ada atau tidaknya, cara memakainya, dan peran yang
boleh memakainya berbeda per project, jadi AIT **mendeteksinya per project**:

1. **Scan kode tanpa model** (`ImpersonationScanner`): pola seperti `Impersonate`, `LoginAs`, `SwitchUser`, `RunAs`,
   `SignInAs`, *login sebagai*, beserta beberapa baris di sekitarnya (tempat `[Authorize(Roles = …)]`/`IsInRole`
   biasanya ada). Folder build/pihak ketiga dan file yang dilindungi kebijakan rahasia dilewati.
2. **Model murah** (node Tools → Wrapper → Planner, seperti `MemoryAi`) membaca temuan itu dan menjawab: tersedia atau
   tidak, *cara* (menu/URL/endpoint, dengan `{{target}}` untuk user tujuan), *cara kembali*, dan *peran* yang boleh.
   Tanpa temuan tidak ada model yang dipanggil (hasil: *tidak ada*).
3. Berjalan **sekali** saat test pertama di project yang punya lebih dari satu akun uji (progres
   `🔎 Mencari fitur login as…`), atau lewat tombol **Deteksi** di kartu *Akun uji*.
4. **Pengamatan tester**: bila tester melihat fitur *login as* yang belum tercatat, ia melaporkannya di `report_test`
   (`impersonation`), dan AIT mencatatnya (sumber *tester*), kecuali developer sudah mengisi atau mengonfirmasinya.
5. Hasil tampil di kartu *Akun uji* beserta dasarnya (file:baris), dan bisa **diubah/dikonfirmasi** developer. Hasil yang
   belum dikonfirmasi tetap dipakai, dan brief tester menyebutnya.

Saat `switch_user` ke akun yang bukan pemegang peran itu, tester diberi jalan pintas: login di profil akun itu sebagai
akun uji ber-peran admin (password dev), lalu pakai *cara* login as untuk masuk sebagai akun tujuan; bila gagal, logout
dan login biasa. Peran dicocokkan tanpa peka huruf besar/kecil. SSO (Microsoft/Google) di luar cakupan: skenario yang
membutuhkannya ditandai *tidak bisa dicek* dengan alasan.

### Test lanjutan dan nilai antar langkah

Setelah testing, Tester bisa **menyarankan test lanjutan** untuk alur yang belum selesai: approve per level, edit atau
batal sebelum approve, reject lalu ajukan ulang, notifikasi yang mengikuti. Saran tidak dijalankan otomatis, karena bisa
membuat data sungguhan.

- `report_test` mendapat `follow_ups` (maks 5 per run): judul, alasan, `needs` (yang harus disiapkan developer, mis.
  *akun dengan peran HR*), dan skenario dengan aktor. Jawaban akhir menampilkan **🧭 Test lanjutan yang disarankan**
  bernomor, beserta aktor, kebutuhan, dan hasil run terakhirnya.
- **Menjalankan**: balas `jalankan test lanjutan <nomor>` (juga `test lanjutan #1`, `lanjut test 2`, `run follow-up 3`)
  di chat yang sama. AIT mencari thread terbaru sesi itu yang punya saran bernomor itu. Atau pakai tombol
  **Jalankan** di kartu Testing halaman thread (`POST /api/threads/{id}/follow-ups/{number}/run`).
- Run test lanjutan = testing ulang thread itu dengan skenario dari saran, tanpa planner dan tanpa mengubah kode, memakai
  akun uji project. Hasilnya disimpan **di saran itu** (laporan utama thread tetap), dan saran baru dari run itu
  ditambahkan dengan nomor berikutnya (maks 20 per thread). Jadi alur bisa berlanjut langkah demi langkah: submit →
  approve level 1 → approve level 2.
- **Nilai antar langkah**: tool tester `remember(name, value)` menyimpan nilai yang ditampilkan aplikasi (mis. nomor
  dokumen `REQ-0123` sebagai `requestNo`). Langkah berikutnya dan test lanjutan menulis `{{requestNo}}`, dan AIT mengisi
  nilainya. Nilai ikut tersimpan di thread (maks 30, `username`/`password`/`target` dicadangkan), tampil di kartu
  Testing, dan dibawa ke *Ulangi testing* serta test lanjutan.
- Thread yang hanya menguji (tanpa tugas) sekarang juga bisa diulang testing-nya dan dijalankan test lanjutannya.

### Skenario multi-langkah (Excel)

Bila test lanjutan butuh data yang hanya developer tahu (siapa approver tiap level, nilai form yang mau dites), saran itu
dijadikan **skenario** yang diisi lewat file Excel. Model menyusun strukturnya (langkah, aktor per peran, `fields` = input
form yang perlu dipilih nilainya), dan **file Excel-nya ditulis AIT** (ClosedXML), bukan model, jadi formatnya selalu bisa
dibaca balik.

1. **Buat**: balas `buat skenario test lanjutan <nomor>` di chat. AIT menulis `.aithread/testing/<nama>.xlsx` di project
   dan menyebut path-nya beserta yang masih perlu diisi. Atau di halaman thread: **Buat skenario Excel** pada saran
   (file langsung terunduh).
2. **Isi** file itu:
   - **Panduan**: cara mengisi dan peringatan efek samping;
   - **Akun**: satu baris per peran (*Pengaju*, *Atasan*, …) dengan username-nya dan kolom atribut project. Sel kuning =
     perlu diisi. Username yang belum ada **otomatis ditambahkan** sebagai akun uji project saat file dibaca;
   - **Langkah**: satu baris per langkah: aktor (dropdown peran dari sheet Akun), aksi (dropdown *submit/approve/reject/
     edit/revisi/batal/lihat/lainnya*), target, langkah, satu kolom per field form (sel kuning), dan hasil yang
     diharapkan. Baris boleh ditambah, dihapus, atau diurutkan ulang (maks 30 langkah);
   - sheet tersembunyi `_AIT` berisi id dan versi skenario. Jangan ubah nama sheet.
3. **Jalankan**: balas `jalankan skenario <nama>`. AIT membaca file `.aithread/testing/<nama>.xlsx` dulu (versi naik bila
   isinya berubah), lalu menjalankan skenario di thread asalnya. Dari Web UI: Proyek > Detail → *Skenario test* →
   **Unggah Excel**, lalu **Jalankan**.
4. **Pertama kali per project** AIT meminta konfirmasi efek samping: submit dan approve sungguhan membuat data dan bisa
   mengirim email/notifikasi bila database dev berisi salinan data production. Balas `jalankan skenario <nama> setuju`
   (atau konfirmasi dialog di Web UI). Persetujuan dicatat dengan nama developer dan tidak ditanya lagi.

Saat dijalankan, **tiap langkah satu sesi Tester** (batas 40 langkah tool per sesi), dengan aktor = username peran itu,
instruksi + `Isi <field>: <nilai>` per kolom form, dan nilai yang diingat langkah sebelumnya (`{{requestNo}}`). Teks bebas
yang diketik tester diawali `[AIT TEST]` supaya data uji mudah dicari dan dibersihkan. Skenario **berhenti di langkah
pertama yang tidak lolos**; langkah sesudahnya ditandai *tidak bisa dicek — Langkah sebelumnya tidak lolos*. Hasil
gabungannya (`n dari m langkah lolos`) disimpan di skenario, di saran asalnya, dan nilai yang diingat ikut ke thread.

Skenario disimpan per project key di store long memory (dibagi ke tim, ikut export/import memory), sehingga developer lain
bisa menjalankannya tanpa mengisi ulang. Skenario hasil import dari mesin lain menunjuk thread di mesin itu; buat ulang
dari thread di mesin ini bila ingin menjalankannya.

### Hasil

*Lolos* (tidak ada skenario gagal dan minimal satu lolos), *Gagal* (ada skenario gagal), *Tidak bisa dicek* (tidak ada
skenario yang bisa diperiksa: aplikasi mati, browser tidak terbuka, butuh login), atau *Dilewati*. Skenario yang gagal
membuat baris status *🟡 Selesai sebagian* dan dicatat di kolom error thread (`Testing: n skenario gagal.`), tetapi
**tidak** memicu tugas perbaikan; status thread tetap *Selesai*. Wrapper menerima hasilnya dan menyarankan langkah
berikutnya. Jawaban akhir memuat bagian **🧪 Testing** (verdict per skenario, error browser, dan **Output API**) — lihat
[Membaca output](04-penggunaan.md#membaca-output-di-cli). Detail lengkap, termasuk body request dan respons
setiap `http_request` (maks 30 request), ada di kartu *Testing* detail thread.

- **Data**: tester diminta memakai data yang ada, menandai data buatannya (mis. awalan `AIT test`), menghapusnya bila
  aplikasi menyediakan caranya, dan tidak mengubah data lain. Arahkan aplikasi yang dites ke database pengembangan.
- **Ulangi testing**: detail thread → **🧪 Ulangi testing** (thread *Selesai* yang punya rencana testing UI/API)
  menjalankan testing lagi dari rencana tersimpan — kode, verifikasi, dan jawaban akhir tidak berubah. Berguna setelah
  aplikasi dijalankan atau di-restart. Modalnya punya field username & password opsional (lihat [Login](#login)).
  Hasilnya menggantikan kartu Testing.

## 7. Wrapper

Wrapper menerima permintaan Anda, ringkasan rencana, kontrak, hasil setiap tugas termasuk tugas perbaikan (ringkasan,
error, maks 60 baris diff per tugas), ringkasan verifikasi per putaran (termasuk unit test), dan hasil testing, lalu menulis bagian jawaban
yang perlu penjelasan, dalam bahasa permintaan Anda: 1–3 kalimat tentang apa yang dikerjakan, saran untuk tugas gagal atau
masalah verifikasi yang tersisa, dan langkah lanjutan bila perlu. Fakta lainnya ditulis AIT sendiri dari hasil, bukan
oleh model: baris status (tugas, build, reviewer, unit test, testing) dan daftar *Perlu perhatian* sebelum teks Wrapper, tabel
*File berubah*, bagian *Unit test* dan *Testing*, dan footer (durasi, token, memory, wiki, sisa kuota provider, link thread) sesudahnya — lihat
[Membaca output di CLI](04-penggunaan.md#membaca-output-di-cli). Teks Wrapper di-stream ke CLI.

Perubahan kecil yang lolos semua pemeriksaan (paling banyak 2 tugas, semua berhasil, verifikasi lolos tanpa putaran
perbaikan, testing dan unit test tidak gagal, prompt tidak meminta penjelasan seperti *kenapa* atau *jelaskan*, dan
tidak berisi tanda tanya) tidak memanggil Wrapper; `AIThread:WrapperSkipMaxTasks` di
`appsettings.json` mengatur batasnya (`0` = Wrapper selalu dipanggil).

Jika tidak ada wrapper aktif, wrapper dilewati, atau wrapper gagal, CLI menampilkan ringkasan rencana sebagai pengganti teksnya;
yang disimpan sebagai jawaban thread (Dasbor, Telegram) adalah ringkasan otomatis (✅/❌/⏭️ per tugas, plus hasil
verifikasi).

Setelah itu ekstraksi memory dijalankan di latar belakang tanpa ditunggu (`AIThread:MemoryWaitSeconds`, bawaan `0`).
Saat selesai, Dasbor dan halaman thread menampilkan notifikasi, dan saat AIT berjalan di tray Windows juga menampilkan
notifikasi desktop; bila batas itu dinaikkan dan ekstraksi sempat selesai,
footer ikut menyebut jumlah memory baru.

## 8. Setelah thread

- Status akhir: *Selesai* bila ada tugas yang berhasil (atau jawaban langsung), *Gagal* bila tidak ada. Thread yang
  berhenti pada pertanyaan planner berstatus *Menunggu jawaban* sampai dijawab, dibatalkan, atau kedaluwarsa.
- Waktu (termasuk verifikasi, unit test, dan testing; waktu menunggu jawaban tidak dihitung), token per peran (planner beserta porsi
  cache-nya, executor termasuk tugas perbaikan dan pemulihan test, reviewer, tester termasuk triase unit test, wrapper), dan setiap tugas tersimpan di database dan tampil di Dasbor.
- Hasil unit test, test baru, dan keputusan obsolete dicatat ke katalog project — lihat
  [Saat thread selesai](#saat-thread-selesai).
- Ekstraksi memory ditunggu sebelum footer jawaban (maks 30 detik, lalu lanjut di belakang) — lihat [Memory](06-memory.md).
- Thread yang *Selesai* menunggu dirangkum ke wiki bisnis project oleh penulis wiki (berkala, default tiap 6 jam) —
  lihat [Business memory](06-memory.md#business-memory-wiki-bisnis). Gambar yang dilampirkan di prompt disimpan
  sampai saat itu, agar screenshot bisa masuk ke halaman modulnya.
- Untuk thread dari CLI (juga yang gagal), Context Keeper memperbarui konteks sesi di belakang.
- Bila ada file yang diubah (juga thread yang dibatalkan/gagal di tengah), Struktur kode project dipindai ulang dan
  function yang diubah dibaca panggilannya (lihat [Panggilan function](#panggilan-function)), keduanya di belakang.
- Di repository git, perubahan thread mulai diikuti: sudah di-commit, dibuang, atau ada di branch lain — lihat
  [Status git perubahan thread](#status-git-perubahan-thread).

## Status git perubahan thread

Satu project disentuh banyak developer di banyak branch. AIT mencatat dari mana perubahan sebuah thread berasal dan
mengikuti ke mana perubahan itu bergerak di git. AIT hanya **membaca** git (tidak pernah commit, checkout, reset, atau
push), kecuali `git fetch` berkala (lihat di bawah).

**Asal-usul** dicatat saat thread mulai: branch (`HEAD` bila detached), commit tempat thread mulai, dan identitas git
developer (`user.name <user.email>`; config repository menang atas config global). Asal-usul ini ikut ke memory yang
lahir dari thread itu (lihat [Asal-usul git memory](06-memory.md#asal-usul-git-memory)).

**Sidik jari**: setiap kali executor menulis file, AIT menyimpan *blob id* git dari isinya (`git hash-object`, dengan
`.gitattributes`/`autocrlf` repository, sama seperti saat di-commit). Blob id tidak berubah karena squash merge, rebase,
atau cherry-pick, jadi AIT tetap mengenali perubahan thread walau SHA commit-nya berbeda. Bila developer mengedit file
lagi sebelum commit, blob-nya berbeda; AIT lalu mencocokkan **baris** yang ditambah/dihapus tugas thread (dari diff
tugas): bila file di `HEAD` memuat ≥ 80% baris tambahan dan tidak lagi memuat ≥ 80% baris yang dihapus, perubahan
dianggap sudah di-commit *dengan suntingan developer*.

| Status | Arti |
|---|---|
| Belum di-commit | Isi file masih persis tulisan thread, belum di-stage |
| Sudah di-stage | Sudah `git add`, belum di-commit |
| Sudah di-commit | `HEAD` memuat isi tulisan thread (atau baris-barisnya, ditandai *diedit developer*); commit-nya dicatat, juga commit squash |
| Sudah di-push | Sudah di-commit dan ada di branch remote (per fetch terakhir) |
| Diubah lagi di luar AIT | Isi file berubah lagi dan belum di-commit (bukan tulisan thread, bukan isi asli) |
| Di-stash | Diambil `git stash` (juga `stash -u`); kembali normal setelah `stash pop` |
| Di branch lain | Perubahan ada di commit branch lain (lokal/remote) atau tag, tapi tidak di branch yang sedang aktif, mis. setelah pindah branch |
| Dibuang di luar AIT | File kembali ke isi sebelum thread (discard, `checkout --`, reset, atau commit-nya di-revert) dan tidak ada branch/tag yang memuat perubahannya |
| Commit hilang | Pernah di-commit, tetapi tidak ada branch/tag yang memuat commit itu lagi (`reset --hard`, rebase, force-push, branch dihapus) |

Status thread diambil dari file-filenya: semua dibuang/hilang = *Commit hilang* bila ada commit yang hilang, selain itu
*Dibuang*; ada yang diubah lagi = *Diubah lagi di luar AIT*; tidak ada yang tersisa di working tree = *Di-stash* atau
*Di branch lain*; sisanya status yang paling belum maju (mis. 2 file di-push, 1 belum di-commit = *Belum di-commit*).
File yang di-ignore git tidak dihitung.

**Kapan dicek**:

- saat thread selesai (sidik jari yang belum ada diambil saat itu);
- saat folder `.git` berubah (`HEAD`, index, refs, reflog: commit, checkout, merge, reset, stash, fetch), 2 detik
  setelah perubahan terakhir;
- tiap 5 menit (edit di working tree tidak menyentuh `.git`);
- sebelum planner menyusun bagian brief `# Changes in this session`;
- manual: tombol **Sinkronkan** di kartu Git halaman thread atau Proyek > Detail.

Thread diikuti 30 hari setelah selesai, maks 200 thread terbaru per project. Thread yang di-rollback lewat AIT tidak
diikuti lagi.

**`git fetch` otomatis**: supaya push dan merge developer lain terlihat, AIT menjalankan `git fetch --all --prune`
untuk project yang dipakai (terlihat atau punya thread yang diikuti dalam 30 hari), default tiap **15 menit**, satu
project per giliran. Interval diatur per project di [Proyek > Detail → Git](05-menu.md#proyek) (0 = mati),
dan ada tombol *Fetch sekarang*. Fetch tidak pernah meminta kredensial: remote yang butuh login gagal dan disebut sekali
di log aktivitas.

**Dibagi ke tim**: status git setiap thread (beserta branch, author, commit, dan blob tiap file) ditulis ke tabel
`ThreadChanges` di database long memory. Developer lain yang memakai store yang sama ikut tahu di mana perubahan itu,
dan AIT mereka memeriksa clone masing-masing: perubahan dianggap ada di branch mereka bila `HEAD` memuat salah satu
commit-nya atau semua blob-nya (squash merge).

**Efek ke planner**:

- Thread yang perubahannya *Dibuang*, *Di branch lain*, atau *Di-stash* tidak lagi dianggap "perubahan ini" di bagian
  brief `# Changes in this session` (filenya tidak ada di working tree).
- Memory dari perubahan yang *Dibuang* atau *Commit hilang* tidak dibaca planner (tetap ada di menu Memori).
- Memory dari perubahan yang tidak ada di branch yang sedang aktif (di branch lain, atau belum di-commit di mesin
  author) tetap dibaca, tapi ditandai `(not in this branch: …)` dan ditaruh setelah memory lain; planner diminta
  memeriksa file sebelum mengandalkannya. Lihat [Memory dan git](06-memory.md#memory-dan-git).

## Environment

**Setiap branch remote clone ini otomatis jadi environment**, dinamai sesuai branch-nya (`develop`, `main`,
`feature/login`; ref `origin/<branch>`, branch yang ada di beberapa remote diambil dari `origin`). Daftar ini dibaca
langsung dari `git for-each-ref refs/remotes` (maks 100 branch yang paling baru berubah, tanpa `origin/HEAD`) dan tidak
disimpan; branch yang dihapus di remote hilang setelah `git fetch --prune`.

Branch juga bisa **didaftarkan** sebagai environment bernama (dev, staging, staging2, prod, …) di
[Proyek > Detail → Git](05-menu.md#proyek): nama, ref (mis. `origin/develop`), dan tanda *prod*. Daftarnya **dipakai
bersama** semua developer project key itu (disimpan di database long memory), jadi cukup diatur satu orang. Environment
terdaftar menggantikan branch otomatis dengan nama atau ref yang sama, tampil lebih dulu, dan halaman wikinya disalin
(lihat di bawah).

Setelah setiap `git fetch` (otomatis atau *Fetch sekarang*), tiap 5 menit, atau lewat *Cek sekarang*, AIT mencari
setiap perubahan yang dibagi tim (`ThreadChanges`, dari developer mana pun) di ref tiap environment pada clone ini.
Perubahan dianggap **sudah masuk** environment bila:

1. riwayat environment memuat salah satu commit-nya (merge, fast-forward); atau
2. tree environment memuat blob setiap file yang ditulisnya dan tidak lagi memuat file yang dihapusnya (squash merge,
   cherry-pick); atau
3. riwayat environment pernah memuat blob itu (file-nya sudah berubah lagi setelahnya; maks 50 perubahan per environment
   terdaftar dan 10 per branch otomatis per putaran).

Environment yang head dan daftar perubahannya sama dengan putaran sebelumnya dilewati, supaya puluhan branch tidak
dicek ulang setiap fetch (diingat selama AIT berjalan).

Yang terlihat dicatat di tabel bersama `ChangePresences` (thread, environment, commit environment yang membawanya,
siapa yang melihat). Sekali masuk tetap tercatat; AIT developer mana pun yang fetch ikut mengisinya. Mengganti ref atau
menghapus environment terdaftar melupakan catatannya. Nama `work` tidak boleh dipakai (dipakai AIT untuk wiki kerja);
branch bernama `work` atau yang namanya lebih dari 50 karakter tidak dijadikan environment otomatis.

Efeknya:

- **Wiki bisnis per environment** — lihat [Wiki per environment](06-memory.md#wiki-per-environment).
- **Menu Memori**: filter *Di &lt;environment&gt;* menampilkan hanya memory yang perubahannya sudah masuk environment
  itu (memory tanpa thread tetap tampil).

## Laporan deployment

Daftarkan environment di **Proyek → Detail**. Git menunjukkan kode di ref; hanya laporan CI/CD yang mengonfirmasi rilis. Pasang secret acak di `AIT_DEPLOYMENT_TOKEN` pada proses server AIT sebelum mulai (32–256 karakter ASCII tercetak tanpa spasi). Simpan secret yang sama di CI. Gunakan runner lokal atau batasi reverse proxy HTTPS hanya ke path POST tersebut. Jangan buka seluruh server AIT. Kirim `Authorization: Bearer <token>` dan `Content-Type: application/json` ke `POST /api/projects/{id}/deployments` setelah percobaan:

```json
{"environment":"prod","ref":"origin/main","eventId":"release-482","source":"GitHub Actions","commit":"01ab23cd45ef678901ab23cd45ef678901ab23cd","version":"2.3.1","status":"deployed","occurredAt":"2026-01-15T09:30:00Z"}
```

Gunakan eventId unik per environment dan percobaan. Kirim ulang dengan isi identik. Pakai SHA commit lengkap dan waktu event UTC (Z atau +00:00, maksimal lima menit ke depan). Sertakan ref opsional untuk mendeteksi tujuan lama. Jangan kirim secret dalam metadata maupun note opsional (500 karakter). Gunakan `deployed` untuk sukses, `rolled_back` dengan versi dan commit yang dipulihkan, atau `failed` untuk percobaan gagal. Urutan mengikuti waktu event. Kegagalan tidak mengganti konfirmasi terakhir. Tanpa konfirmasi, status belum diketahui; bukan pengecekan langsung. Menghapus environment atau mengganti ref menghapus riwayatnya.

## Commit di luar AIT

Commit yang dibuat developer **tanpa AIT** bisa ikut dirangkum ke memory dan wiki bisnis. Fitur ini **mati secara
bawaan** karena tiap commit memakai token node memory (node murah: Tools → Wrapper → Planner). Nyalakan di
[Proyek > Detail → Git](05-menu.md#proyek), bagian *Commit di luar AIT*; pengaturannya dipakai bersama semua developer
project key itu.

| Pengaturan | Arti |
|---|---|
| Ref | Branch yang commit-nya dibaca, mis. `origin/develop`. Kosong = ref environment *prod*, atau `origin/HEAD` |
| Mulai dari | Hanya commit setelah fitur dinyalakan (menyalakan ulang mulai dari saat itu), supaya riwayat lama tidak dirangkum sekaligus |
| Commit per putaran | Maks commit yang dirangkum per putaran (bawaan 10, maks 50) |
| Baca juga branch yang sedang di-checkout | Bawaan nyala. Commit di branch yang sedang di-checkout di clone tiap developer yang belum ada di ref (feature branch lokal, atau `main` yang belum di-push) ikut dirangkum, jadi memory sudah tahu perubahannya sebelum di-merge |

Setiap putaran (setelah `git fetch`, tiap 5 menit, atau *Rangkum sekarang*) AIT membaca commit ref itu, lalu commit branch
yang sedang di-checkout yang belum ada di ref (dilewati bila `HEAD` *detached*, mis. saat rebase berjalan), yang paling
lama dulu, tanpa merge commit, lalu **melewati** commit milik AIT sendiri: commit atau commit squash dari thread AIT yang
dibagi tim, dan commit yang semua filenya berisi persis tulisan thread AIT. Sisanya:

1. **diklaim** di tabel bersama `IngestedCommits` — satu commit hanya diproses satu AIT, walau beberapa developer
   menyalakannya;
2. diff-nya (maks 14.000 karakter, secret disamarkan) dan pesan commit-nya dirangkum model menjadi satu **catatan
   perubahan** (`Change`) dengan format yang sama seperti thread; author dan ref-nya menjadi asal-usul memory, dan di menu
   Memori sumbernya tertulis *commit &lt;id&gt;*;
3. dicatat sebagai `ThreadChange` (ditandai *ingested*), jadi status git, [environment](#environment), dan wiki per
   environment memperlakukannya seperti thread;
4. dirangkum ke **wiki bisnis** oleh penulis wiki AIT yang mengklaimnya, bersama thread berikutnya.

Commit tanpa hal yang perlu diingat (format, versi, file hasil generate) dilewati model. Commit yang gagal dirangkum
ditandai *gagal* dan tidak dicoba lagi otomatis. Daftar commit terbaru beserta statusnya (dan branch kerja asalnya)
tampil di kartu Git.

**Commit branch kerja yang muncul lagi dengan id lain tidak dirangkum ulang** (tanpa token):

| Kejadian | Dikenali dari | Hasil |
|---|---|---|
| Rebase, amend, cherry-pick | `git patch-id --stable` sama dengan commit yang sudah dirangkum | *salinan &lt;id&gt;* |
| Squash merge ke ref | Semua file commit squash berisi blob yang ditulis commit branch lain yang sudah dirangkum (atau tulisan thread AIT) | *squash dari N commit*; commit squash juga mewakili commit lebih awal di branch itu yang semua filenya ikut tersentuh |
| Merge biasa | Commit-nya sendiri sudah tercatat | dilewati |

Id commit salinan ditambahkan ke `ThreadChange` commit asalnya, jadi memory tetap dianggap *ada di branch ini* walau
branch asalnya sudah dihapus setelah di-merge. AIT yang mengklaim commit branch kerja terus mengikutinya di clone-nya
(30 hari): *Sudah di-push* bila ada di branch remote, *Sudah di-commit* bila masih di branch lokal/tag, dan *Commit hilang* bila git masih
menyimpan commit-nya tetapi tidak ada ref yang memuatnya lagi (branch di-reset atau dihapus tanpa di-merge) — planner
semua developer lalu melewati memory-nya, sama seperti thread yang perubahannya hilang. Bila branch-nya kembali memuat
commit itu, statusnya ikut kembali.

**Saran menyalakan.** Selama fitur ini mati, kartu Git menghitung commit 30 hari terakhir di ref (dan di branch yang
sedang di-checkout) yang belum diketahui AIT — bukan commit thread AIT dan belum pernah diklaim — tanpa membaca isi
commit dan tanpa model. Bila ada, kartu menampilkan saran beserta tombol *Nyalakan & rangkum*: fitur dinyalakan mulai
30 hari lalu (supaya commit yang dihitung ikut dirangkum, sesuai *Commit per putaran*) lalu satu putaran langsung
dijalankan.

Perubahan yang **belum di-commit** dari luar AIT tidak dirangkum ke memory (isinya masih bisa berubah); planner
melihatnya lewat bagian brief *perubahan belum di-commit di luar AIT* (lihat [Planner](#3-planner)).

## Unit test

Setiap project punya **katalog unit test** yang dipakai bersama semua developer project itu (scope `ProjectKey`,
disimpan bersama long memory, jadi ikut pindah ke DB eksternal). Tujuannya: developer yang bekerja di project yang
asing ikut menjalankan test peninggalan developer sebelumnya, sehingga perubahannya tidak merusak perilaku yang sudah
dijaga. Katalog dan pengaturannya ada di [Proyek > Detail → Unit test](05-menu.md#unit-test).

Test dijalankan **oleh AIT sendiri, tanpa model**. Model hanya dipakai untuk memberi judul dan tujuan test hasil
*Scan test* (node murah, seperti label memory), memutuskan nasib test per perubahan (planner), mendiagnosis test yang
gagal (node Tester), dan menulis atau memperbaiki kode test (executor).

### Runner yang dikenali

Perintahnya tetap per stack dan tidak pernah berasal dari model, sama seperti perintah build. Nama test hanya masuk
sebagai filter yang di-escape AIT.

| Stack | Suite dikenali dari | Perintah | Hasil |
|---|---|---|---|
| .NET | project (`.csproj`/`.fsproj`/`.vbproj`, juga yang tercantum di `.sln`/`.slnx`) yang mereferensikan xUnit, NUnit, MSTest, atau `Microsoft.NET.Test.Sdk` | `dotnet test <project> --logger trx` (+ `--filter`; `--no-build` sesudah build verifikasi yang sukses dan mencakup test project itu) | per test (TRX) |
| .NET Framework (csproj format lama) | sama | `vstest.console.exe` dari Visual Studio atas assembly test di `bin` (harus sudah di-build) | per test (TRX) |
| .NET, test project SDK-style yang mereferensikan project format lama (`ProjectReference`, sampai 4 tingkat) | sama | dibuild dulu oleh **MSBuild Visual Studio** (`-restore -p:RestorePackagesConfig=true`, `SolutionDir` = solution terdekat di atasnya, output ke folder milik AIT), lalu `vstest.console.exe` atas assembly hasilnya | per test (TRX) |
| Node.js | `package.json` dengan jest, vitest, atau mocha (dependency atau script `test`) | runner dari `node_modules` dijalankan lewat `node` dengan reporter JSON (+ filter judul) | per test |
| Node.js lain | script `test` lain (selain bawaan `npm init`) | `npm test` | hanya exit code: semua test suite itu lolos atau gagal bersama |
| Python | folder `pyproject.toml`/`setup.py`/`requirements.txt`/`Pipfile` yang berisi `test_*.py`/`*_test.py` | `python -m pytest --junitxml` (virtualenv `.venv`/`venv` dipakai bila ada) | per test (JUnit XML) |
| PHP | `composer.json` + `phpunit.xml(.dist)` | `vendor/bin/phpunit --log-junit` (+ `--filter`) | per test (JUnit XML) |
| Java (Maven) | `pom.xml` dengan folder `src/test` | `mvnw`/`mvn -B -q test` (+ `-Dtest=`) | per test (surefire) |
| JVM (Gradle) | `build.gradle(.kts)` dengan folder `src/test` | `gradlew`/`gradle test` (+ `--tests`) | per test (JUnit XML) |
| Go | `go.mod` dengan file `*_test.go` | `go test -json -count=1 ./...` (+ `-run`) | per test |
| Rust | `Cargo.toml` | `cargo test --no-fail-fast` | per test |

- Suite yang tidak bisa jalan di mesin ini ditandai dengan alasannya (mis. *jest tidak ada di node_modules (jalankan
  npm install dulu)*, *vendor/bin/phpunit tidak ada*, *assembly test belum di-build*). AIT tidak menginstal paket.
- **Kenapa test project campuran tidak memakai `dotnet test`:** `dotnet` tidak bisa me-restore `packages.config` dan tidak
  punya target Visual Studio (`Microsoft.WebApplication.targets`, dll.), jadi gagal membuild project .NET Framework lama.
  MSBuild Visual Studio yang dipakai build solusi (verifikasi) juga dipakai di sini, termasuk restore dan kredensial
  feed NuGet yang sama, sehingga test project baru tidak butuh login terpisah. Langkah build memakai sebagian dari
  batas waktu run test; kegagalannya (restore, compile) tampil sebagai *Test tidak bisa dijalankan* dengan akhir
  output MSBuild. Tanpa Visual Studio/Build Tools suite itu ditandai tidak bisa jalan dengan alasannya.
- Satu project menjalankan build atau test satu per satu (keduanya berebut `obj/`/`bin`), dengan batas waktu *Batas
  waktu run test* (default sama dengan *Timeout build*). Variabel `CI=true` diset agar runner tidak menunggu input.
- Bila lebih dari 120 test dipilih, filter dibuang dan seluruh suite dijalankan (command line terlalu panjang di
  Windows); hasilnya tetap dicocokkan per test.

### Isi katalog

Satu baris per test: nomor `UT-0001` (urut per project; nomor test yang dihapus tidak dipakai ulang), judul dan tujuan dalam bahasa
developer, skenario (*given / when / then* dengan nilai konkret), modul, file yang diuji (target), framework, file dan
nama test, kebutuhan (`database`, `network`, `config`), status, asal, pembuat dan thread asal, hasil terakhir (kapan,
oleh siapa, durasi, pesan gagal, alasan dilewati), dan riwayat 20 run terakhir per test.

| Status | Arti |
|---|---|
| Aktif | Dijalankan bila relevan. |
| Karantina | Tidak stabil (lolos saat diulang, atau menurut Tester); tidak dijalankan thread sampai diaktifkan lagi. Masih bisa dijalankan manual. |
| Obsolete | Fitur yang diuji dihapus oleh sebuah thread. Wajib punya alasan, tidak dijalankan, dan menunggu konfirmasi hapus dari developer. |
| Dihapus | Sudah dikonfirmasi hapus. Tetap tercatat (nomornya tidak dipakai ulang) dan tidak pernah dipulihkan. |

Asal: *AIT* (dibuat lewat thread), *Scan* (sudah ada di repo), *Ditulis ulang* (dipulihkan dari skenario — lihat
[Pemulihan](#pemulihan-test-yang-hilang)).

Katalog juga menyimpan **snapshot** isi file test (beserta method test-nya dan file pendukung yang dibutuhkan:
`.csproj` test, fixture, config runner) untuk pemulihan. Snapshot diambil saat test didaftarkan dan diperbarui setiap
kali test lolos. Snapshot **tidak pernah tampil** di UI atau dikirim lewat `/api`; satu-satunya jalan keluarnya adalah
[export memory](06-memory.md#export--import). Matikan *Simpan snapshot test* untuk project yang kodenya tidak boleh
disimpan di luar repository (snapshot yang ada ikut dihapus).

### Mengisi katalog

- **Otomatis**: thread pertama sebuah project yang punya suite test tetapi katalognya masih kosong memindai kode dulu
  (tanpa model). Judulnya dibentuk dari nama method (`Save_WithoutName_IsRejected` → *Save without name is rejected*).
- **Scan test** (Proyek > Detail): memindai lagi, mendaftarkan test baru, mengikuti test yang pindah file, dan memberi
  judul, tujuan, skenario, modul, serta target dengan node murah (Tools → Wrapper → Planner, seperti label memory).
- Deteksi statis: C# lewat Roslyn (`[Fact]`, `[Theory]`, `[Test]`, `[TestCase]`, `[TestMethod]`, …), stack lain lewat
  pola (`it(`/`test(`, `def test_`, `@Test`/`@ParameterizedTest`, `func TestX`, `#[test]`, method `test*` PHPUnit). Target ditebak dari nama
  file/class test (`UserServiceTests` → `UserService.*`) dan peta kode.
- **Lewat thread**: test baru yang dirancang planner (lihat di bawah) masuk katalog saat thread selesai, lengkap dengan
  skenario dari planner.

### Alur di thread

<ol class="docs-flow" role="list">
  <li><strong>Pulihkan test yang hilang</strong><div>AIT memulihkannya sebelum Planner mulai.</div></li>
  <li><strong>Susun rencana dan ukur baseline</strong><div>AIT menjalankan test relevan secara paralel dengan Planner, sebelum file berubah.</div></li>
  <li><strong>Eksekusi tugas</strong><div>Kerjakan implementasi dan file test secara paralel sesuai dependensi.</div></li>
  <li><strong>Build dan jalankan unit test</strong><div>Jika ada regresi, Tester melakukan triase. Tugas perbaikan diikuti build dan unit test ulang, maksimal tiga putaran.</div></li>
  <li><strong>Selesaikan thread</strong><div>Jalankan Auto Testing UI/API jika aktif. Wrapper merangkum hasil, lalu AIT mencatatnya ke katalog.</div></li>
</ol>

Tahap ini berjalan bila project punya `ProjectKey`, mode katalog bukan *Mati*, dan ada suite test yang dikenali.
Katalog dibaca paling lama 10 detik; store yang tidak bisa dihubungi membuat unit test dilewati, bukan menahan thread.

**Test relevan** = test aktif yang file test-nya, file targetnya, atau modulnya beririsan dengan file yang disentuh.
Mode *Semua test aktif* mengambil semuanya. Sebelum rencana ada, perkiraannya diambil dari file yang disebut prompt
dan peta kodenya; setelah rencana jadi, test terkait file tugas dan test yang di-`update` ditambahkan, test yang
di-`obsolete` dikeluarkan.

**Baseline** (hasil sebelum perubahan) dijalankan **paralel dengan planner**, karena file belum berubah. Eksekusi
menunggu baseline selesai (progres `🧪 Unit test · baseline · n test terkait`). Hasil dipakai ulang tanpa menjalankan:

- bila isi file test dan file targetnya sama persis dengan saat hasil terakhir dicatat (hash) dan hasil itu belum lewat
  14 hari — kode yang sama memberi hasil yang sama, siapa pun yang menjalankannya;
- bila test itu dilewati karena lingkungan di mesin ini kurang dari 24 jam lalu (tanpa menunggu timeout koneksi lagi).

### Keputusan planner

Brief planner mendapat bagian `# Unit tests`: suite, aturan membuat test baru, dan test relevan (maks 30) berisi
nomor, judul, tujuan, file → target, dan hasil terakhir. `submit_plan` mendapat field `tests`:

```json
"tests": {
  "decisions": [
    { "test": "UT-0012", "decision": "update", "reason": "Request: \"nama boleh kosong untuk user tamu\"" },
    { "test": "UT-0015", "decision": "obsolete", "reason": "Fitur export PDF dihapus sesuai permintaan." }
  ],
  "new": [
    {
      "title": "Simpan user tamu tanpa nama diterima",
      "purpose": "User tamu boleh disimpan tanpa nama.",
      "scenario": "given user tamu dengan nama \"\", when Save, then tersimpan tanpa error",
      "file": "tests/Shop.Tests/UserTests.cs",
      "name": "Save_GuestWithoutName_IsAccepted",
      "targets": ["src/Shop/UserService.cs"],
      "requires": []
    }
  ]
}
```

| Keputusan | Arti | Akibat |
|---|---|---|
| `keep` (default) | Perilaku yang diuji tidak berubah | Harus tetap lolos; bila gagal, **kode** yang diperbaiki |
| `update` | Request **sengaja** mengubah perilaku yang diuji | Wajib ada tugas edit file test-nya di rencana yang sama dan alasan yang mengutip request |
| `obsolete` | Request menghapus fitur yang diuji | Wajib alasan. Test tidak dijalankan, berstatus *Obsolete* setelah thread selesai, dan menunggu konfirmasi hapus |
| `new` | Test baru | Judul, skenario, file, nama test persis seperti di kode, target; wajib ada tugas create/edit file test itu |

- Test baru dibuat **hanya bila developer memintanya**, kecuali pengaturan *Buat unit test baru* = *Otomatis untuk
  perubahan logika bisnis* (layer Logic yang belum punya test) atau *Tidak pernah*. Dengan Auto Testing aktif, perubahan
  yang tidak bisa dicek Tester di aplikasi yang berjalan **selalu** dibuatkan test dry-run (kecuali *Tidak pernah*) —
  lihat [Background job dan sistem eksternal](#background-job-dan-sistem-eksternal).
- **Project tanpa test project**: bila test baru dibutuhkan, planner langsung merencanakan test project-nya juga, tanpa
  bertanya: untuk .NET project xUnit `<Nama>.Tests` di sebelah project yang diuji (`Microsoft.NET.Test.Sdk`, `xunit`,
  `xunit.runner.visualstudio`, Moq bila perlu fake, `ProjectReference` ke project yang diuji); untuk Node.js runner yang
  sudah dipakai package, atau Vitest; pytest untuk Python, PHPUnit untuk PHP, JUnit untuk Java. Solution `.slnx` ditambah
  baris `<Project Path=…>`; `.sln` klasik dibiarkan (`dotnet test` membuild test project sendiri). Brief planner menyebut
  *No test project yet*, dan `run_tests` tidak ditawarkan. Setelah executor selesai, AIT membaca ulang suite dari
  manifest di disk (maks 3 folder dalam), lalu test baru dijalankan dan didaftarkan seperti biasa. Rencana yang tidak
  menambah test tidak menjalankan unit test apa pun.
- Kasus dirancang planner dari request dan aturan bisnis, bukan dari implementasi. Executor file test hanya melihat
  kontrak dan instruksi (bukan kode implementasinya) dan mengikuti gaya file test lain di suite yang sama.
- Planner tidak boleh mengubah atau mempensiunkan test developer lain hanya agar perubahannya lolos; bila ragu ia
  bertanya lewat `ask_user`.
- Validator menolak rencana bila nomor test tidak ada di katalog, satu test punya dua keputusan, `update`/`obsolete`
  tanpa alasan, `update` tanpa tugas edit file test-nya, test baru tanpa nama/judul/skenario/file atau tanpa tugas yang
  menulis file-nya, lebih dari 15 test baru, test baru padahal dimatikan, atau test baru di rencana tanpa tugas.

Tool `run_tests(tests?, file?, all?)` menjalankan test katalog (nomor, satu file test, atau semua) dan mengembalikan
hasilnya ke planner: lolos, gagal beserta pesannya, atau dilewati beserta alasannya. Dipakai hanya untuk permintaan
yang memang soal test (*"perbaiki test yang gagal"*, *"kenapa UT-0012 gagal"*). Hasilnya sekaligus menjadi baseline,
dan dipakai ulang oleh `tests.run` di thread yang sama (test tidak dijalankan dua kali; progres: *n dari run_tests
planner*). Tool ini tidak bisa didelegasikan ke tools node.

**Menguji sebuah perubahan** (*"test perubahan ini"*, *"jalankan test untuk fitur X"*) hanya memakai test katalog yang
meng-cover perubahan itu (file test dan targetnya). Test fitur lain tidak dijalankan sebagai pengganti — lolosnya tidak
membuktikan apa pun tentang perubahan ini. Bila belum ada yang meng-cover, permintaan itu dianggap permintaan test:
planner merancang test `new` untuk perubahan tersebut (dependensi ke database, API, atau service lain di-mock), atau
bertanya dulu lewat `ask_user` bila cakupannya tidak jelas. Saat tidak ada test terkait, brief planner menyebut file
test apa saja yang ada di katalog (maks 10).

### Setelah build

Unit test berjalan di setiap putaran verifikasi **setelah build lolos** (project tanpa perintah build dianggap lolos):
test relevan, test yang di-`update`, test di file yang disentuh tugas perbaikan, dan test baru (dicari di file-nya
setelah executor selesai; yang tidak ditemukan dilaporkan *test baru tidak ditemukan*). Test yang gagal **diulang
sekali**; bila lalu lolos, ia ditandai *tidak stabil* dan tidak dihitung gagal.

| Hasil | Arti | Tindakan |
|---|---|---|
| ✅ lolos | | |
| ✅ diperbaiki | Gagal sebelum perubahan, sekarang lolos | dilaporkan |
| ❌ regresi | Lolos sebelum perubahan (baseline, atau hasil terakhir katalog), sekarang gagal; atau test `update` yang gagal | diperbaiki |
| ❌ gagal, baseline tidak diketahui | Gagal sesudah perubahan, tetapi tidak ada hasil yang sah sebelum penulisan awal | diperiksa dan tetap menahan kelulusan verifikasi |
| ❌ test baru gagal | Test `new` gagal | diperbaiki |
| 🟠 sudah gagal sebelumnya | Gagal sebelum dan sesudah perubahan | hanya dilaporkan, bukan kesalahan perubahan ini |
| 〰️ tidak stabil | Gagal lalu lolos saat diulang, atau menurut Tester | dikarantina saat thread selesai |
| ⏭️ dilewati | Lihat [Test yang dilewati](#test-yang-dilewati) | dilaporkan dengan alasan |

**Triase Tester.** Bila ada regresi atau test baru yang gagal dan ada node **Tester** aktif, Tester (model kuat)
menerima request, ringkasan rencana, keputusan planner per test, diff setiap file yang berubah (maks 150 baris per
file), serta kode, tujuan, dan pesan gagal tiap test, lalu memutuskan per test. Bila test masih gagal setelah satu
putaran perbaikan test, triase berikutnya dikerjakan node **Reviewer** (bila aktif, biasanya model yang lebih kuat),
tidak menebak ulang dengan model yang sama:

| Verdict | Akibat |
|---|---|
| `regression` | Tugas perbaikan ke **kode** yang ditunjuk Tester |
| `test_wrong` | Tugas perbaikan ke **file test** — hanya untuk test `new` atau `update` thread ini. Untuk test lama milik developer lain, kodenya yang diperbaiki dan catatannya masuk laporan |
| `plan_wrong` | Perilaku memang sengaja diubah request tetapi planner menandai `keep`: test dijadikan `update`, diperbaiki mengikuti perilaku baru, dan developer diberi tahu di laporan |
| `environment` | Bukan kesalahan kode: test menjadi *dilewati* dengan alasan dari Tester |
| `flaky` | Tidak stabil: dikarantina saat thread selesai |

Semua lolos = 0 token Tester. **Tanpa node Tester** (atau bila Tester gagal menjawab) aturannya mekanis: yang
diperbaiki adalah file target test yang diubah thread, atau satu-satunya file non-test yang diubah; bila tidak bisa
ditentukan, kegagalan dilaporkan tanpa perbaikan. Progres: `🩺 Triase · n test gagal · model`.

**Perbaikan** memakai tugas `V<putaran>-<n>` yang sama dengan build/reviewer (judul *Fix failing unit tests*, bagian
*Unit tests that fail after the change* di instruksinya: test, tujuan, pesan gagal, dan arahan *jangan mengubah test*
untuk perbaikan kode). Putaran perbaikan unit test dibatasi **3** (terpisah dari *Putaran perbaikan* build/reviewer,
tetapi `0` di sana mematikan keduanya); regresi yang tersisa dilaporkan apa adanya. Setiap putaran membuild ulang lalu
menjalankan test lagi.

Progres per putaran di fase `🔍 Verifikasi`:

```text
│  ├─ ✅ Build berhasil (9.8s)
│  ├─ 🔴 Unit test · 14 test · 12 lolos, 1 regresi, 1 sudah gagal sebelum perubahan (8.2s)
│  │     UT-0012 Simpan user tanpa nama ditolak — Assert.False() Failure …
│  ├─ 🩺 Triase · 1 test gagal · cc/claude-opus
│  ├─ 🔧 Perbaikan 1 · 1 tugas
```

### Test yang dilewati

Hasil *dilewati* **selalu disertai alasan** dan tidak pernah dihitung regresi:

| Sumber | Contoh alasan |
|---|---|
| Gagal karena lingkungan, dikenali dari pesan error (koneksi database ditolak, host tidak dikenal, connection string kosong, file config tidak ada) | *Butuh database yang tidak tersedia di mesin ini: Login failed for user 'app'* |
| Triase Tester `environment` | *Lingkungan (menurut Tester): service pembayaran tidak berjalan* |
| Di-skip oleh test-nya sendiri (`[Fact(Skip = "…")]`, `@Disabled`, `pytest.skip`, `it.skip`) | alasan dari kodenya, atau *Di-skip oleh runner tanpa alasan.* |
| Runner tidak bisa dijalankan | *jest tidak ada di node_modules (jalankan npm install dulu).* |
| Dilewati karena lingkungan di mesin ini kurang dari 24 jam lalu | alasan sebelumnya + *(tidak dicoba lagi: run terakhir di mesin ini juga dilewati)* |

**Pengecualian: test baru dari thread yang sama.** Test yang ditulis untuk perubahan ini adalah test dry-run (semua
database, jaringan, dan config dipalsukan), jadi kegagalan karena database/jaringan/config **tidak pernah dilewati**:
test itu dianggap tidak terisolasi dan diperbaiki (fix task ke file test-nya, maks 3 putaran) dengan instruksi
*fake or inject every database, network call, config and clock it touches*. Verdict `environment` dari Tester untuk
test baru diperlakukan sama **bila pesannya memang error database/jaringan/config saat test berjalan**. Restore atau
build yang tidak bisa jalan di mesin ini (feed NuGet/npm yang butuh kredensial: `NU1301 401 Unauthorized`, SDK atau
targeting pack tidak ada) tetap *dilewati* dengan alasannya, karena tidak ada perubahan di kode test yang bisa
memperbaikinya. Tanpa pengecualian ini sebuah thread bisa selesai *lolos* tanpa satu pun test baru yang pernah jalan.

Kebutuhan yang terdeteksi (`database`, `network`, `config`) dicatat di test itu. Menjalankan test dari Proyek > Detail
selalu mencoba lagi. Test yang tidak dilaporkan runner sama sekali (nama atau file-nya berubah) tampil *tidak
dilaporkan runner*; jalankan *Scan test* untuk mengikuti perubahannya.

### Pemulihan test yang hilang

Test adalah bagian standar project, jadi test katalog (aktif atau karantina) yang file atau method-nya tidak ada di
repository developer **dipulihkan otomatis sebelum planner berjalan** (progres `🧷 Pemulihan unit test · n test`),
berhenti di lapis pertama yang berhasil:

1. **Pindah file**: test dengan nama yang sama ditemukan di file lain → katalog mengikuti file barunya.
2. **Catatan git** (tanpa model): commit tempat snapshot diambil dicek terhadap branch Anda. Belum ada → *UT-0012
   berasal dari commit `abc12345` (branch feature/x) yang belum ada di branch ini; pull/merge branch itu …*. Sudah ada
   tetapi file-nya terhapus setelahnya → saran menandai test itu obsolete bila memang sengaja dihapus. Pemulihan tetap
   lanjut supaya pengamannya ada sekarang juga.
3. **Snapshot** (tanpa model, persis): file yang hilang ditulis dari snapshot beserta file pendukung yang juga hilang
   (project test baru didaftarkan dengan `dotnet sln add`). Method yang hilang dari file yang masih ada disisipkan
   kembali lewat Roslyn untuk C#; stack lain lewat tugas executor kecil (`R1`, …) yang menyalin kode method dari
   snapshot.
4. **Tulis ulang dari skenario** (pakai model, cadangan terakhir): executor menulis test baru dari skenario katalog
   dengan file test lain sebagai contoh gaya. Asalnya menjadi *Ditulis ulang* dan perlu ditinjau developer.

**Test yang tidak pernah di-commit tidak dipulihkan.** Di repository git, test hanya dipulihkan bila ada commit yang
dikenal clone ini (riwayat branch Anda, atau commit snapshot-nya di branch lain) yang pernah menambahkan method-nya ke
file-nya. Test yang hanya pernah ada di working copy (dibuat di clone lain dan belum di-commit, atau perubahannya dibuang
dengan `git checkout`/`git stash`) dilewati, karena kode yang diujinya kemungkinan besar juga tidak ada sehingga build
akan rusak. Laporan menyebutnya: *UT-0012 tidak dipulihkan: tidak ada commit di repository ini yang memuatnya …*. Test
itu tidak dijalankan di thread tersebut, dan ikut dijalankan lagi begitu perubahan menulis file-nya. Project tanpa git
tetap memulihkan semua test.

File yang sudah ada **tidak pernah ditimpa**. Pemulihan **tidak ikut rollback** thread (bukan bagian dari request):
file hasil pulihan muncul sebagai file baru di `git status` untuk Anda commit. Test hasil pulihan yang gagal di
baseline dilaporkan *sudah gagal sebelum perubahan* (kode Anda mungkin sudah berbeda dari saat test dibuat), bukan
regresi.

### Thread yang hanya menguji

Permintaan yang hanya meminta pengujian tanpa perubahan kode (*"jalankan semua unit test"*, *"tolong tes fitur
Homecoming"*) tidak berakhir di jawaban langsung. Planner mengirim rencana tanpa tugas dengan `tests.run` (nomor test,
atau `["all"]`) dan/atau bagian `test` [Auto Testing](#6-testing-auto-testing); AIT menjalankan unit test dan/atau
Tester terhadap perilaku yang sudah ada, tanpa eksekusi, build, atau review, lalu Wrapper menjelaskan hasilnya. Baris
status: `🧪 **Pengujian selesai** · tanpa perubahan kode · unit test lolos (12)` (atau *ada yang gagal*). Test yang
gagal dicatat di kolom error thread.

| Yang diminta | Yang dijalankan |
|---|---|
| Form / halaman | Rencana tanpa tugas + `test.level = ui`: Tester mencoba flow-nya di browser (aplikasi dijalankan AIT bila belum jalan) |
| API | Rencana tanpa tugas + `test.level = api`: Tester mengirim request, respons tampil di *Output API* |
| Function / scheduler yang sudah punya test di katalog | Rencana tanpa tugas + `tests.run` |
| Function / scheduler **tanpa** test (atau yang tidak terlihat dari aplikasi: job Hangfire/Quartz, hosted service, consumer) | Planner menulis **test dry-run** baru: tugasnya hanya file test (dan test project bila belum ada), **kode yang diuji tidak diubah**. Test itu dijalankan setelah build lalu masuk katalog. File test-nya tetap ada di repository; rollback thread bila tidak ingin menyimpannya |

Planner tidak boleh menjawab permintaan seperti itu tanpa test atau menyuruh developer mengetes sendiri. Rencana
tanpa tugas yang berisi `tests.new` ditolak validator (*tests.new needs tasks that write the tests*), sehingga test
baru tidak pernah hilang diam-diam. Butuh project key dan katalog unit test yang tidak *Mati*.

### Saat thread selesai

Hasil dicatat ke katalog, juga bila semua tugasnya gagal (thread yang dibatalkan tidak mencatat hasilnya):

- hasil terakhir setiap test yang dijalankan (hasil setelah perubahan menang; yang hanya jalan di baseline menyimpan
  hasil itu tanpa hash), riwayat run (fase `baseline`, `after`, `manual`, `flaky`), dan snapshot test yang lolos;
- test baru masuk katalog dengan nomor berikutnya, modul dari peta kode, dan snapshot;
- keputusan `obsolete` (hanya bila ada tugas yang berhasil) dan karantina test yang tidak stabil.

Jawaban akhir memuat hasilnya di baris status (`unit test lolos (12)`, `unit test: 1 regresi`, …; regresi atau test baru
yang gagal membuat status *🟡 Selesai sebagian*) dan bagian **🧪 Unit test**: hanya test yang perlu perhatian (maks 10:
gagal, diperbaiki, sudah gagal sebelumnya, tidak stabil, dilewati beserta alasannya), test yang ditandai obsolete,
test yang dipulihkan, dan catatan (git, keputusan Tester). Test yang tetap lolos hanya dihitung. Detail lengkap ada di
kartu *Unit test* detail thread.

**Rollback** thread juga membatalkan perubahannya di katalog: test baru yang ditambahkan thread itu dihapus dari
katalog dan keputusan `obsolete`-nya dikembalikan ke *Aktif*.

Batasan saat ini: **🔁 Ulangi yang gagal** tidak menjalankan unit test (hanya build/reviewer); jalankan test dari
Proyek > Detail setelahnya.

## Panggilan function

AIT mencatat apa saja yang dipanggil tiap function, sedikit demi sedikit, hanya di kode yang benar-benar disentuh:

- **Pemicu**: function di baris yang dibaca planner atau tools node (`read_file`, file di dalam project saja), dan
  function yang diubah thread (blok baris yang berbeda dari isi sebelum thread), serta function yang ditanyakan
  planner lewat `function_calls` tetapi belum tercatat atau sudah berubah. Tidak ada scan seluruh project.
- **Pembaca**: node **Tools Node** aktif pertama (dengan node cadangannya). Tanpa Tools Node aktif, tidak ada yang
  dibaca. Satu panggilan model berisi beberapa function satu file (maks 20 function / ±16.000 karakter; function
  panjang dipotong di 8.000 karakter). Model menyebut panggilan, jenisnya (`function`, `method`, `http`, `view`,
  `sql`, `other`), dan barisnya; library/framework (jQuery DOM, LINQ, logging, …) diabaikan.
- **Pemeriksaan**: panggilan yang namanya tidak tertulis di baris yang disebut (±1 baris) dibuang; untuk `http`, bagian
  URL-nya harus ada di badan function. **Lokasi** deklarasi dicari AIT sendiri dari Struktur kode, bukan oleh model:
  file yang sama dulu, lalu class yang disebut (`clsKlaimDFBL.GetByDocNo` → file class itu, termasuk class partial),
  lalu nama yang unik di project. URL dicocokkan ke `{Controller}Controller.{Action}` (dua segmen terakhir, jadi area
  di depannya tidak masalah) atau ke file script dengan path itu. Yang ragu dibiarkan *belum ditemukan*.
- **Hemat**: function yang isinya sama dengan saat terakhir dibaca tidak dikirim lagi; yang gagal dicoba lagi paling
  cepat 1 jam kemudian. Antrean diproses satu file per waktu di belakang; planner dan executor tidak menunggu.
- Hasil disimpan di database lokal (tabel `CodeFunctionScans` dan `CodeFunctionCalls`), mengikuti file clone di mesin
  ini; tampil di Proyek → detail → *Struktur kode*.
- **Dipakai planner**: `function_calls` memberi panggilan sebuah function beserta pemanggilnya yang tercatat, dan
  `code_outline` menandai function yang sudah punya catatan dengan `[calls: N]`. Planner bisa mengikuti alur
  (layar → endpoint → action → logic) tanpa membaca setiap file di jalurnya, lalu memastikan dengan kode. Makin sering
  project dikerjakan lewat AIT, makin lengkap catatannya.
- **Panggilan terbaru tanpa antrean model**: gunakan `find_calls` untuk pemanggil langsung di C#/JS/TS. Hasilnya
  tidak mencakup pemanggilan tidak langsung melalui delegate, reflection, atau target yang ditentukan saat runtime.
  Gunakan `find_references` untuk penggunaan yang bukan panggilan, dan `function_calls` untuk catatan alur lintas lapisan.

## Konteks sesi (Context Keeper)

Planner tidak membawa ingatan antar prompt: setiap prompt memulai planner baru. Supaya chat yang panjang tetap
nyambung tanpa mengirim seluruh percakapan, AIT menyimpan **ringkasan sesi** per thread:

1. Baris pertama setiap balasan orkestrasi adalah penanda ``**AIT** · `NamaProject` · thread `3f2a1b9c` `` (selalu
   dikirim, juga saat progres dimatikan). Penanda ini ikut tersimpan di chat CLI. Penanda lama
   ``**AIThread** · …`` dari balasan sebelum rename tetap dikenali.
2. Setelah thread selesai, Context Keeper menulis ringkasan sesi (tujuan, keputusan & batasan, log kerja per thread,
   fakta penting berupa penunjuk file, hal yang belum selesai) dan menyimpannya pada thread itu.
3. Di prompt berikutnya, proxy mencari penanda di history yang dikirim CLI, mengambil ringkasan dari thread
   terbaru yang punya ringkasan, dan memberikannya ke planner beserta pesan setelah thread itu saja.

Karena yang dipakai selalu penanda yang masih ada di chat, konteks otomatis mengikuti chat: setelah *rewind* atau
edit pesan, ringkasan kembali ke thread terakhir yang tersisa; `/clear` atau chat baru mulai dari kosong; resume sesi
lama memulihkan ringkasannya. Pencarian dibatasi ke project yang sama dan thread 60 hari terakhir.

- **Model**: node *Context Keeper* aktif dengan prioritas terkecil; tanpa node itu dipakai Wrapper. Tanpa keduanya,
  atau bila modelnya gagal, thread baru dicatat apa adanya di bagian *Not yet summarized* dan dirangkum pada
  pembaruan berikutnya.
- **Mencegah ringkasan melenceng**: ringkasan biasanya diperbarui dari ringkasan sebelumnya, tetapi setiap thread ke-8
  (dan setiap kali ringkasan sebelumnya tidak berasal dari thread tepat sebelumnya) disusun ulang dari catatan
  maksimal 15 thread terakhir di database.
- **Detail tidak hilang**: planner bisa memanggil `read_thread` untuk catatan lengkap thread mana pun, dan
  ringkasan berisi penunjuk file, bukan isi file, sehingga planner membaca versi terbaru.
- **Hasil analisa ikut disimpan** (`ThreadRun.InvestigationJson`): selama merencanakan, AIT mencatat file yang dibaca
  planner beserta rentang barisnya (digabung, maks 40 file), lookup (`find_symbol`, `find_references`,
  `search_text`, `find_files`, `function_calls`, `find_calls` dengan awal hasilnya; `code_outline` tanpa hasil, maks 30), dan
  temuan sub agent `investigate` (maks 8). Catatan ini masuk ke brief prompt berikutnya di chat yang sama, file yang
  dibaca ikut di-outline, Context Keeper menjadikannya *Key facts*, dan `read_thread` menampilkannya. Pertanyaan
  lanjutan ("button A itu type apa?") jadi dijawab dari analisa sebelumnya; planner hanya membaca ulang rentang baris
  yang perlu dipastikan. Thread yang dilanjutkan setelah pertanyaan planner meneruskan catatan sebelum jeda.
- Ringkasan terbaru bisa dilihat di detail thread (panel *Konteks sesi dari Context Keeper*).

Untuk sesi Claude Code biasa (termasuk yang tidak lewat proxy), Context Keeper juga bisa menjembatani `/clear`
lewat hook resmi Claude Code — lihat [Context Keeper untuk /clear](03-integrasi-cli.md#context-keeper-untuk-clear).

## Skill pada node

Skill adalah instruksi siap pakai (folder dengan `SKILL.md`, gaya Claude Code / Agent Skills) yang membuat model
lebih mahir di satu jenis pekerjaan. AIT menyimpannya di **gudang skill** offline dan menempelkannya ke node.

1. **Menarik link** (menu Skill). Link dikenali lalu diunduh ke folder staging:
   - GitHub/GitLab sebagai arsip ZIP, tanpa perlu git. Link `/tree/<ref>/<folder>` hanya mengambil folder itu.
   - URL `.git` atau host git lain lewat `git clone --depth 1`, yang juga menjadi cadangan bila unduhan ZIP gagal.
   - File `.md` diambil apa adanya.
   - Halaman web: teks dan tautannya dibaca model.
2. **Skill Orchestrator memeriksa isinya**, memakai model yang dipilih di menu Skill (default: node Planner aktif).
   - Repository dengan `SKILL.md`: tiap skill diberi tag kata kunci, dan entri yang bukan skill dibuang.
   - Repository tanpa `SKILL.md`: model menunjuk file Markdown mana yang merupakan skill (mis. `agents/*.md`, aturan Cursor).
   - Halaman web: skill yang tertulis di halaman disimpan sebagai `SKILL.md`, dan hingga 5 repository yang ditautkan
     ditarik sebagai sumber turunan.
3. **Gudang** ada di `%LOCALAPPDATA%\AIThread\skills\<id sumber>` (ubah lewat `AIThread:SkillsDirectory`). Isi `SKILL.md`
   juga disimpan di database. *Sync* menarik ulang sumber; skill yang sama (folder + file) tetap terpasang di node,
   sedangkan skill yang hilang dari sumber dilepas dari node.
4. **Memilih skill untuk node** (modal Node → *Cari skill*). Kebutuhan yang Anda tulis dicocokkan oleh Skill
   Orchestrator dengan nama, deskripsi, dan tag semua skill (gudang besar disaring kata kunci dulu menjadi 150
   kandidat). Hasilnya maks 6 saran dengan alasan; saran dengan skor ≥ 0,6 sudah tercentang. Yang dipilih tampil sebagai
   chip dan tersimpan sebagai relasi node–skill (maks 10 per node), **bukan** teks di *Instruksi tambahan*.
   Lewat *Cari sendiri di gudang* pun sama: klik satu item untuk memasang/melepasnya, **Terapkan semua hasil** untuk
   memasang seluruh hasil pencarian sekaligus (dipotong di batas 10), dan **Lepas semua** untuk melepas semua chip.
5. **Saat runtime**, system prompt node berisi prompt peran, lalu *Additional instructions*, lalu bagian
   *Active skills*. Bagian itu memuat satu blok `<skill name="…" folder="…">` per skill, berisi isi lengkap
   `SKILL.md`, dan model diminta menerapkan workflow serta checklist skill tersebut. Total isi skill dibatasi
   *Batas karakter skill per node* (default 40.000, dibagi rata). Skill yang lebih panjang dipotong dengan penunjuk ke
   file lengkapnya. Planner juga diberi tahu folder skill, sehingga file pendukung (referensi, script, template) bisa
   ia baca dengan `read_file` dan ia lampirkan ke tugas sebagai `context` untuk executor. Ini berlaku untuk semua
   peran: Planner, Executor, Reviewer, Wrapper, dan Context Keeper.

## Batas keamanan

- Planner hanya bisa membaca; executor hanya bisa menulis file target tugasnya. Penulisan dibatasi ke root workspace
  dan tidak bisa menyentuh folder yang disembunyikan. Pembacaan planner boleh keluar root (path absolut), jadi ia dapat
  membaca file yang bisa dibaca akun yang menjalankan AIT, kecuali file kredensial (kunci, sertifikat, kunci SSH,
  `.npmrc`, `~/.aws`, user-secrets, data AIT), yang tidak pernah dibaca maupun ditulis. Permintaan "cek" ke folder lain
  hanya menghasilkan jawaban; mengubah file di luar root tidak didukung.
- **Secret disamarkan** sebelum teks apa pun dikirim ke model: isi file, prompt dan riwayat chat, output tool, respons
  aplikasi saat testing. Password, API key, token, JWT, private key, dan password di connection string diganti
  `{{AIT_SECRET:…}}`, lalu nilai aslinya dipasang kembali hanya saat executor menulis file (atau Tester memanggil
  aplikasi). Log, memory, wiki, dan export juga disimpan dalam bentuk tersamar. Detail dan batasannya ada di
  [Keamanan & privasi](12-keamanan.md).
- Perintah yang dijalankan AIT adalah **perintah build** project (tabel di
  [Verifikasi](#5-verifikasi-build-dan-reviewer)) dan **runner unit test** katalog, dengan program dan argumen tetap;
  model hanya memilih manifest di dalam root. Build menjalankan apa pun yang didefinisikan project itu sendiri (target MSBuild, script `build` di
  `package.json`, plugin Maven), jadi matikan *Build & verifikasi otomatis* untuk project yang tidak Anda percaya.
  Tidak ada perintah shell lain (install paket, migrasi). Pengecualiannya `git clone --depth 1` saat menarik
  sumber skill dari host git non-GitHub/GitLab (atau bila unduhan ZIP gagal). Clone ini memakai URL yang Anda tempel,
  tanpa prompt kredensial, dan folder `.git`-nya dibuang.
- **Auto Testing** menjalankan browser lewat Playwright (Edge/Chrome/Chromium dengan proses driver Node.js: `node` di
  `PATH`, atau diunduh sekali dari nodejs.org bila tidak ada) dan request HTTP — keduanya hanya ke alamat mesin ini (`localhost`, `127.0.0.1`, `[::1]`);
  URL lain ditolak, apa pun isi rencana atau jawaban model. Link yang diikuti halaman itu sendiri tidak dibatasi. Tester
  bertindak seperti pengguna aplikasi Anda: ia bisa membuat atau mengubah data lewat aplikasi itu, jadi nyalakan Auto
  Testing hanya untuk aplikasi yang berjalan dengan data pengembangan. Sertifikat HTTPS tidak diperiksa (sertifikat
  pengembangan localhost), dan request HTTP tester memakai akun Windows yang menjalankan AIT bila aplikasi meminta
  Windows Authentication. Password login testing hanya ada di memori AIT dan tidak dikirim ke model (lihat
  [Login](#login)).
- Isi skill masuk ke system prompt model node. Tarik skill hanya dari sumber yang Anda percaya, karena skill bisa
  mengarahkan perilaku model.
- AIT menulis ke folder mana pun yang dikirim sebagai working directory. Biarkan aplikasi hanya mendengarkan
  `localhost`, dan isi *Proxy API key* bila mesin dapat diakses orang lain.
- API key 9router disimpan terenkripsi dengan ASP.NET Core Data Protection.
