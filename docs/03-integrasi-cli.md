# 3. Integrasi CLI

AIT tidak terikat ke satu CLI coding. CLI apa pun yang base URL-nya bisa diganti dapat memakai AIT, selama ia
mengirim salah satu dari empat format request di bawah. 9router menerjemahkannya ke provider mana pun (Claude, GPT,
Gemini, …), jadi model yang dipakai tidak harus sama dengan "bahasa" CLI-nya:

| Format | Endpoint AIT | CLI contoh |
|---|---|---|
| Anthropic Messages | `POST /v1/messages` | Claude Code, oh-my-pi (`anthropic-messages`), opencode (`@ai-sdk/anthropic`) |
| OpenAI Chat Completions | `POST /v1/chat/completions` | Qwen Code, Cursor, Continue, oh-my-pi (`openai-completions`) |
| OpenAI Responses | `POST /v1/responses` | Codex CLI |
| Gemini native | `POST /v1beta/models/{model}:generateContent` dan `:streamGenerateContent` | Gemini CLI |

Aturan orkestrasi sama untuk semua CLI: request diorkestrasi bila membawa `tools`, pesan terakhirnya dari user (bukan
hasil tool), dan sesinya berasal dari sebuah project, yaitu folder yang berisi `.git` atau file build (`.sln`,
`pom.xml`, `package.json`, `go.mod`, dst.; lihat [Cek sesi](07-cara-kerja.md#2-cek-sesi-project-atau-bukan)).
Balasannya dikirim dalam format CLI itu sendiri (stream maupun non-stream). Request lain, termasuk semua prompt dari
sesi di luar project (folder kosong, folder catatan, dll.), diteruskan ke endpoint 9router yang sama dengan model
passthrough, sehingga CLI tetap bekerja seperti biasa di sana, tanpa memory.

Nama model yang dikirim CLI diabaikan pada passthrough dan tampil apa adanya pada balasan orkestrasi; model yang
sebenarnya dipakai ditentukan Pengaturan *Passthrough model* dan Node.

## Tugas Saya di terminal

`aithread task add "Cek export invoice yang gagal"` langsung menyimpan catatan tanpa model AI. Jika AIT tidak berjalan, catatan disimpan di penyimpanan lokal yang sama tanpa pengelompokan. Saat AIT berjalan, folder yang dikenali dapat mengisi repo dan proyek; AIT tidak menebak proyek yang ambigu.

`aithread chat` interaktif menampilkan jumlah tugas belum selesai pada prompt. Untuk omp dan OpenCode v2, aktifkan **Full AIT** dan buka ulang CLI. Pengingat ini tidak menampilkan judul, tidak muncul saat jumlah nol, dan tidak masuk ke output headless atau model. CLI tanpa adapter interaktif tidak menampilkan pengingat.

## Lewat menu CLI

Cara yang disarankan. Menu **CLI** punya kartu untuk Claude Code, oh-my-pi, Codex CLI, Gemini CLI, opencode, dan
Qwen Code; switch *Global* yang sama juga ada di Penyiapan → langkah *Arahkan CLI coding ke AIT*. Semua kartu bekerja
sama: AIT hanya menulis/menghapus entri miliknya, backup file asli disimpan sekali sebagai `*.aithread-backup`, dan
file yang hanya berisi entri AIT dihapus saat switch dimatikan. Bila *Proxy API key* diisi, nilainya ikut ditulis
(kosong = `aithread-local`). URL proxy yang ditulis diatur di kolom *URL proxy AIT* di bagian atas halaman; *Yang akan
ditulis* menampilkan pratinjaunya.

| CLI | File | Scope | Cara memakai |
|---|---|---|---|
| [Claude Code](#claude-code) | `~/.claude/settings.json`, atau `<project>/.claude/settings.local.json` | global + per project | buka sesi baru |
| [Codex CLI](#codex-cli) | `~/.codex/config.toml` (atau `$CODEX_HOME`) | global | `codex --profile aithread` (`-p aithread`); `codex` biasa tetap memakai provider aslinya |
| [Gemini CLI](#gemini-cli) | `~/.gemini/.env`, atau `<project>/.gemini/.env` | global + per project | pilih *Use Gemini API Key* di `/auth` |
| [opencode](#opencode) | `~/.config/opencode/opencode.json` (atau `opencode.jsonc` yang sudah ada) | global | pilih `aithread/aithread` lewat `/models` |
| [Qwen Code](#qwen-code) | `~/.qwen/settings.json` | global | pilih model *AIT* lewat `/model` |
| [oh-my-pi](#oh-my-pi) | `~/.omp/agent/models.yml` | global | pilih model `AIT/AIThread` lewat `/model` |

Menyalakan Claude Code atau Gemini CLI secara global meminta konfirmasi, karena semua sesinya ikut lewat AIT. CLI yang
tidak punya kartu tetap bisa dipakai: arahkan base URL-nya ke AIT secara manual (lihat [CLI lain](#cli-lain)).

## Claude Code

Claude Code membaca variabel lingkungan dari blok `env` di `settings.json`. AIT memakai tiga (plus satu
opsional) variabel:

| Variabel | Nilai | Fungsi |
|---|---|---|
| `ANTHROPIC_BASE_URL` | `http://localhost:5225` | Semua request Claude Code dikirim ke AIT, bukan ke Anthropic. |
| `ANTHROPIC_AUTH_TOKEN` | Proxy API key, atau `aithread-local` bila kosong | Dikirim sebagai `Authorization: Bearer`. Kredensial Anthropic Anda tidak ikut terkirim ke proxy. |
| `API_TIMEOUT_MS` | `1800000` (30 menit) | Satu thread bisa memakan beberapa menit; default Claude Code (10 menit) bisa terlalu pendek. |
| `ANTHROPIC_CUSTOM_HEADERS` | `X-AIThread-Project: <folder root project>` | Hanya untuk cakupan per project. Mengikat sesi ke project yang tepat. |

### Per project

Hanya sesi Claude Code yang dibuka di project tersebut yang melewati AIT.

1. **Project** → *Telusuri…* → cari folder project (navigasi folder atau *Scan* sub-folder; folder project bertanda
   stack atau <kbd>git</kbd>) → centang → *Daftarkan terpilih*. Bisa juga menempel path folder di kolom lalu *Daftarkan*.
   Project juga terdaftar otomatis pada prompt pertama yang datang dari sesi di folder project.
2. Paling cepat: di tabel **Project**, nyalakan switch kolom **AIT** pada project tersebut (matikan untuk
   mengembalikan). Switch memakai URL proxy default (alamat http aplikasi).
3. Atau lewat menu **CLI** → kartu *Claude Code* → nyalakan switch project di daftar *Per project*.
4. Buka sesi Claude Code baru di project itu agar berlaku.

File yang ditulis: `<folder project>/.claude/settings.local.json`, dengan folder project = folder root project
(tertera di kotak status). `settings.local.json` adalah pengaturan lokal Claude Code dan biasanya di-*gitignore*.

> Claude Code membaca `.claude/settings.local.json` dari folder tempat Anda menjalankannya. Jika Anda biasa membuka
> Claude Code di sub-folder project atau di folder lain, gunakan [cara manual](#manual) dan letakkan file di
> folder tersebut.

### Global

Semua sesi Claude Code di komputer ini melewati AIT. Di menu **CLI**, nyalakan switch *Global* pada kartu Claude
Code (ada konfirmasi). File yang ditulis: `%USERPROFILE%\.claude\settings.json`. Sesi di luar project tetap
diteruskan apa adanya, seperti dijelaskan di awal bab ini.

### Status yang ditampilkan

| Status | Arti |
|---|---|
| ✓ Claude Code sudah diarahkan ke AIT | `ANTHROPIC_BASE_URL` di file sama dengan URL proxy. |
| `ANTHROPIC_BASE_URL saat ini: … (bukan AIT)` | File mengarah ke tempat lain (mis. langsung ke 9router). *Terapkan* akan menimpanya. |
| Belum diarahkan | Belum ada `ANTHROPIC_BASE_URL`. |

Sebelum perubahan pertama, file asli dibackup **sekali** sebagai `settings.json.aithread-backup` /
`settings.local.json.aithread-backup`. Kunci lain di file (model, hooks, dll.) tidak diubah, dan
`ANTHROPIC_CUSTOM_HEADERS` milik Anda sendiri tidak ditimpa.

AIT juga menambahkan aturan `permissions.deny` untuk file kredensial (`Read(//**/*.pem)`, `Read(//**/.npmrc)`,
`Read(~/.ssh/**)`, `Read(~/.aws/**)`, dll.), sehingga Claude Code sendiri tidak membacanya. Aturan permission milik Anda
tidak disentuh. Daftar lengkapnya ada di [Keamanan & privasi](12-keamanan.md#file-kredensial-yang-diblokir).

### Manual

Tambahkan ke `.claude/settings.local.json` di folder tempat Anda menjalankan `claude`
(atau ke `~/.claude/settings.json` untuk global):

```json
{
  "env": {
    "ANTHROPIC_BASE_URL": "http://localhost:5225",
    "ANTHROPIC_AUTH_TOKEN": "aithread-local",
    "API_TIMEOUT_MS": "1800000",
    "ANTHROPIC_CUSTOM_HEADERS": "X-AIThread-Project: D:\\Source\\MyApp"
  }
}
```

- Ganti `aithread-local` dengan Proxy API key bila Anda mengisinya di Pengaturan.
- `ANTHROPIC_CUSTOM_HEADERS` opsional. Tanpa header ini, AIT menentukan project dari working directory sesi
  (folder itu atau folder induknya). Alternatif lain: `X-AIThread-Cwd: <folder>` untuk menetapkan working directory.
  Header lama `X-AIThread-Solution` (path `.sln`) tetap diterima; foldernya dipakai sebagai petunjuk project.

Untuk mengembalikan secara manual, hapus kunci-kunci di atas (dan header `X-AIThread-Project`, atau
`X-AIThread-Solution` dari versi lama), atau pulihkan dari file `*.aithread-backup`.

### Context Keeper untuk /clear

Sesi Claude Code yang panjang mahal karena **setiap request membaca ulang seluruh konteks**. `/clear` membuat konteks
kecil lagi, tetapi alurnya hilang. Hook ini menjembatani keduanya, dan berlaku untuk **semua** sesi Claude Code di
cakupannya — termasuk sesi yang tidak diarahkan ke proxy AIT:

1. Anda menjalankan `/clear`. Hook `SessionEnd` (reason `clear`) mengirim lokasi transcript sesi lama ke AIT,
   yang langsung membalas lalu bekerja di latar.
2. AIT meringkas transcript: prompt Anda, teks balasan, satu baris per tool call, error tool, dan ringkasan
   `/compact` (hasil tool, thinking, dan sub-agent dilewati; maks 60.000 karakter). Context Keeper (node Context
   Keeper, atau Wrapper) menulis ringkasan sesi dari situ, berikut ringkasan yang dipakai sesi lama itu sendiri.
3. Hook `SessionStart` (source `clear`) sesi baru di folder yang sama menunggu ringkasan (maks ±40 detik) dan
   menyisipkannya sebagai `additionalContext`. Claude Code melanjutkan dari ringkasan itu dengan konteks yang kecil.

`/clear` berikutnya membangun ringkasan dari ringkasan sebelumnya plus sesi terbaru, jadi alur tetap tersambung.

**Memasang**: **CLI → kartu Claude Code → Hook: Context Keeper /clear & pemulih secret** → pilih cakupan (Global
disarankan agar berlaku di semua project) → **Pasang hook**. Yang ditulis ke file settings (hook lain milik Anda tidak
disentuh):

```json
{
  "hooks": {
    "SessionEnd": [
      { "matcher": "clear", "hooks": [ { "type": "http", "url": "http://localhost:5225/api/hooks/claude/session-end", "timeout": 5 } ] }
    ],
    "SessionStart": [
      { "matcher": "clear", "hooks": [ { "type": "http", "url": "http://localhost:5225/api/hooks/claude/session-start", "timeout": 60 } ] }
    ],
    "PreToolUse": [
      { "matcher": "Edit|MultiEdit|Write|NotebookEdit|Bash", "hooks": [ { "type": "http", "url": "http://localhost:5225/api/hooks/claude/pre-tool-use", "timeout": 10 } ] }
    ]
  }
}
```

Hook `PreToolUse` adalah **pemulih secret**. Model hanya melihat secret sebagai `{{AIT_SECRET:…}}`
([Keamanan & privasi](12-keamanan.md)). Sebelum Claude Code menjalankan Edit/Write/Bash yang berisi placeholder, AIT
menggantinya dengan nilai asli, dan Claude Code tetap meminta konfirmasi Anda. Placeholder yang tidak dikenali AIT
menghentikan tool tersebut, supaya tidak tertulis ke file apa adanya. Hook yang dipasang oleh versi lama (tanpa
`PreToolUse`) ditandai *versi lama*; klik **Pasang hook** lagi untuk memperbaruinya.

Hook berlaku untuk sesi Claude Code yang dibuka setelah dipasang. **Lepas hook** menghapus entri AIT saja.

Catatan:

- Setelah `/clear`, Claude Code menunggu ringkasan (biasanya beberapa detik, tergantung model Context Keeper). Bila
  AIT mati atau ringkasan belum selesai dalam 40 detik, sesi baru tetap dimulai tanpa ringkasan.
- Sesi lama dan baru dicocokkan lewat working directory. Bila dua sesi di folder yang sama di-`/clear` pada saat
  bersamaan, ringkasan bisa tertukar.
- Isi transcript (versi ringkas) dikirim ke model Context Keeper lewat 9router. AIT hanya mau membaca transcript
  di dalam `~/.claude/projects`.
- Ringkasan otomatis `/compact` bawaan Claude Code tidak diganti; hook ini hanya bekerja pada `/clear`.

### Catatan Claude Code

- Selama diarahkan ke AIT, sesi Claude Code itu **tidak** memakai akun Anthropic Anda; semua model berasal dari
  9router.
- Usage yang dikembalikan untuk jawaban orkestrasi adalah estimasi ukuran konteks, dilaporkan sebagai
  `cache_read_input_tokens` (`input_tokens` = 0). Claude Code tetap menghitung sisa konteks dengan benar, sementara
  pelacak biaya yang membaca transcript (burn rate, ccusage, dll.) tidak menghitungnya sebagai input Opus penuh.
- Environment variable sistem dengan nama yang sama bisa bertabrakan dengan pengaturan ini. Jika hasil tidak sesuai,
  periksa `ANTHROPIC_BASE_URL` di environment Windows Anda.
- Claude Code (Node.js) tidak mempercayai sertifikat development ASP.NET Core; pakai URL proxy **http**.

## Codex CLI

Codex tidak mengizinkan provider di `.codex/config.toml` project, jadi hanya global. Blok ini ditambahkan di akhir
file (Codex hanya memakai `wire_api = "responses"`; `stream_idle_timeout_ms` dipanjangkan karena thread orkestrasi
bisa diam beberapa menit):

```toml
# >>> AIThread (dikelola otomatis, lepas lewat menu CLI) >>>
[model_providers.aithread]
name = "AIT"
base_url = "http://localhost:5225/v1"
wire_api = "responses"
experimental_bearer_token = "aithread-local"   # Proxy API key bila diisi
stream_idle_timeout_ms = 1800000

[profiles.aithread]
model_provider = "aithread"
# <<< AIThread <<<
```

- Jalankan `codex --profile aithread` (`-p aithread`) agar sesi lewat AIT; `codex` biasa tetap memakai provider
  aslinya.
- AIT menolak menulis bila sudah ada `[model_providers.aithread]` / `[profiles.aithread]` buatan Anda, atau bila
  `model_providers`/`profiles` ditulis sebagai inline table (`model_providers = { ... }`).
- Codex harus memakai HTTP biasa (bukan WebSocket) ke provider ini; itu default untuk provider kustom.

## Gemini CLI

AIT menulis dua variabel di `.gemini/.env`, global atau per project (HTTP diizinkan karena `localhost`):

```dotenv
# >>> AIThread (dikelola otomatis, lepas lewat menu CLI) >>>
GOOGLE_GEMINI_BASE_URL="http://localhost:5225"
GEMINI_API_KEY="aithread-local"
# <<< AIThread <<<
```

- Base URL hanya berlaku dengan autentikasi *Gemini API Key*; login Google tidak lewat AIT.
- Gemini CLI hanya membaca **satu** `.env`: yang pertama ditemukan dari folder kerja ke atas (`.gemini/.env` lalu
  `.env`), baru `~/.gemini/.env`. Project yang punya `.env` sendiri di root menutupi switch global — pakai switch
  per project untuk project itu. Variabel lingkungan sistem dengan nama sama juga menang atas `.env`.
- AIT menolak menulis bila file sudah berisi `GEMINI_API_KEY` atau `GOOGLE_GEMINI_BASE_URL` buatan Anda; jadikan
  komentar dulu.
- `.gemini/.env` per project berisi Proxy API key — pastikan tidak ikut di-commit.
- Endpoint Gemini hanya `generateContent` dan `streamGenerateContent` (`countTokens` dll. tidak diproxy), dan stream
  Gemini selalu berformat SSE (`alt=sse`, yang dipakai Gemini CLI).

## opencode

Provider `aithread` (format Anthropic lewat `@ai-sdk/anthropic`) ditambahkan ke `provider` di `opencode.json` global,
dengan `timeout: false` agar thread panjang tidak diputus. Hanya global, karena `opencode.json` project biasanya
di-commit. AIT menolak menulis bila file berisi komentar (tidak bisa ditulis ulang tanpa menghapusnya) atau sudah
punya provider `aithread` buatan Anda. Pilih `aithread/aithread` lewat `/models`.

## Qwen Code

Model `aithread` (OpenAI-compatible, `baseUrl` = `<proxy>/v1`) ditambahkan ke `modelProviders.openai` beserta
`env.AITHREAD_API_KEY`, dengan `generationConfig.timeout` 30 menit. Hanya global, karena Qwen Code mengganti (bukan
menggabung) `modelProviders` dari settings project. Aturan komentar dan id yang sudah dipakai sama dengan opencode.
Batas umur stream bawaan Qwen Code (15 menit, `QWEN_STREAM_MAX_LIFETIME_MS`) tetap berlaku. Pilih model *AIT* lewat
`/model`.

## oh-my-pi

Nyalakan switch *Global* pada kartu *oh-my-pi (omp) — provider AIT*. AIT menambah satu provider di
`~/.omp/agent/models.yml` (hanya global; omp tidak punya `models.yml` per project), tanpa menyentuh provider lain:

```yaml
# >>> AIThread (dikelola otomatis, lepas lewat menu CLI) >>>
providers:
  AIT:
    baseUrl: "http://localhost:5225"
    api: anthropic-messages
    apiKey: "aithread-local"        # Proxy API key bila diisi di Setting
    models:
      - id: AIThread
        name: AIThread
        contextWindow: 1000000
        maxTokens: 32000
# <<< AIThread <<<
```

- Pilih model `AIT/AIThread` lewat `/model` di omp (atau `omp --model AIT/AIThread`); status bar omp menampilkan
  `AIThread`. Provider Anthropic asli tetap tersedia, jadi Anda bisa berpindah per sesi.
- Blok lama dari versi sebelumnya (provider `aithread/aithread`) tampil belum aktif di menu CLI; nyalakan switch
  *Global* lagi untuk menggantinya dengan `AIT/AIThread`.
- Bila `models.yml` sudah punya `providers:`, entri `AIT` disisipkan di bawahnya dengan indentasi yang sama.
  AIT menolak menulis bila `providers` berbentuk satu baris (`providers: { ... }`), bila sudah ada provider
  `AIT` buatan Anda, atau bila masih ada `models.json` lama yang belum dimigrasi omp.
- Apply ulang dan Revert hanya mengganti atau menghapus entri yang dikelola AIT. Provider lain, termasuk 9router,
  tetap dipertahankan meski berada di antara penanda blok lama. Jika penanda blok tidak lengkap atau entri AIT
  ambigu, konfigurasi dibiarkan utuh.
- Project tetap dikenali dari working directory yang dikirim omp di setiap request.
- Diuji dengan omp 18.4.4: omp mengirim `POST <baseUrl>/v1/messages?beta=true` dengan `Authorization: Bearer <apiKey>`.
  Nilai `apiKey` yang sama dengan nama environment variable diganti isi variabel itu.

## CLI lain

CLI tanpa kartu (Cursor, Continue, dll.) cukup diarahkan ke endpoint AIT yang sesuai formatnya (tabel di awal bab)
dengan Proxy API key, atau `aithread-local`, sebagai bearer token. Beri timeout yang panjang (±30 menit), karena
satu thread bisa memakan beberapa menit.

**Membantu AIT mengenali sesi.** Working directory dicari dari header `X-AIThread-Cwd`, lalu dari teks request:
`Primary working directory:` (Claude Code), `<cwd>…</cwd>` (Codex), `I'm currently working in the directory:`
(Gemini CLI), atau `Current working directory:` / `Working directory:` / `Current directory:` / `cwd:`. Bila CLI Anda
tidak mengirim salah satunya, set header `X-AIThread-Cwd` (atau `X-AIThread-Project`). Id sesi dibaca dari header
`X-AIThread-Session`, `x-claude-code-session-id`, `session_id` (Codex) atau `x-session-id`, dari `prompt_cache_key`
(OpenAI), atau dari `metadata.user_id`; tanpa id sesi, keputusan project diingat per working directory.

## Chat terminal (`aithread chat`)

Tanpa CLI coding sama sekali: `aithread chat` (atau `AIThread.exe chat`) membuka chat di terminal yang langsung
menjalankan pipeline AIT. `aithread` tanpa argumen tetap membuka menu.

```
aithread chat [--project <nama|path>] [--port <n>] [-c | -r [id]] [-p "<prompt>"] [-y]
```

- **Project**: `--project` berisi nama project terdaftar atau folder di dalamnya. Tanpa `--project`, dipakai project
  terdaftar yang root-nya memuat folder saat ini (yang terdalam); bila tidak ada, chat menampilkan daftar untuk dipilih.
- **Server**: chat memakai instance AIT yang berjalan di port itu (`--port`, bawaan port menu). Bila belum berjalan,
  AIT dijalankan di tray seperti `aithread tray` dan ditunggu sampai 30 detik. Chat tidak pernah menjalankan server di
  prosesnya sendiri.
- **Thread dan sesi**: setiap prompt menjadi satu thread dengan sumber *Dasbor*, dan semua prompt satu chat masuk ke
  satu **sesi** (`chat:<id>`, id pendeknya tampil di banner). Planner membaca giliran sebelumnya di sesi itu: ringkasan
  context keeper terakhir ditambah giliran sesudahnya. Pertanyaan planner yang menunggu jawaban dijawab cukup dengan
  mengetik prompt berikutnya, dan thread yang sama berlanjut.
- **Melanjutkan sesi** (seperti `--continue`/`--resume` di oh-my-pi): `aithread chat -c` melanjutkan sesi terakhir
  project ini (sesi baru bila belum ada); `-r <id>` melanjutkan sesi itu (id pendek atau awalannya); `-r` saja membuka
  daftar sesi untuk dipilih. Di dalam chat: `/resume [id]` pindah ke sesi lain, `/new` memulai sesi baru, dan
  `/project` juga memulai sesi baru. Saat dilanjutkan, chat menampilkan 5 prompt terakhir sesi beserta hasilnya. Mode
  `-p` juga memakai sesi: baris pertamanya menyebut id sesi, jadi `-p` berikutnya bisa memakai `-c` atau `-r <id>`.
- **[Progres](04-penggunaan.md#membaca-output-di-cli)**: satu panel sementara menampilkan tahap, durasi, dan linimasa. Saat selesai, jawaban dan hasil pemeriksaan tetap terbaca. Gunakan `/progress` di sesi ini untuk melihat kembali riwayat tanpa mengirim prompt.
- **Izin**: aturannya sama dengan Dasbor. Thread berhenti hanya bila planner meminta izin, mis. menulis di luar
  folder project, menjalankan perintah, atau commit/push. Di bawah kartu izin muncul daftar pilihan yang dipilih
  dengan `↑`/`↓` lalu `Enter`. Pilihan juga bisa langsung dengan hurufnya: `y` sekali, `a` selalu, `p` selalu untuk
  pola, `s` selalu untuk semua perintah, dan `n` tolak; angka `1`–`5` seperti di CLI juga bisa. Pilihan terakhir
  (*Nanti*) atau `Esc` membiarkan izin menunggu untuk dijawab di halaman thread. Bila halaman thread menjawab lebih dulu, kartu ditutup
  dan chat mengikuti thread lanjutannya.

**Tombol di prompt:** `Enter` mengirim. Baris baru dibuat dengan `Shift+Enter`, `Alt+Enter`, `Ctrl+J`, atau `\` di
akhir baris; teks yang di-paste tetap menjadi satu prompt. Paste lebih dari 10 baris atau 1000 karakter dilipat menjadi
penanda `[Paste #N, +L lines]` / `[Paste #N, C chars]` (batas yang sama dengan oh-my-pi) yang dihapus sebagai satu
kesatuan; saat dikirim, penanda diganti lagi dengan teks aslinya. `↑`/`↓` membuka riwayat. `Esc` mengosongkan input, dan
`Ctrl+C` di prompt kosong keluar dari chat.
**Saat thread berjalan:** tekan `Ctrl+C` dua kali untuk membatalkan thread, `Esc` untuk melepas (thread lanjut di latar
belakang), atau ketik `/progress` lalu `Enter`. Di riwayat, gunakan `↑`/`↓` untuk menggulir dan `Esc` untuk menutup tanpa melepas thread.

**Daftar perintah.** Mengetik `/` di awal prompt membuka daftar perintah beserta deskripsinya, dan daftar itu tersaring
sambil mengetik (`/pro` menampilkan `/project` dan `/progress`). `↑`/`↓` memilih, `Tab` melengkapi nama perintah, `Enter` menjalankan perintah
terpilih, dan `Esc` menutup daftar. Teks diawali `/` yang tidak cocok dengan perintah mana pun dikirim sebagai prompt
biasa.

| Perintah | Fungsi |
|---|---|
| `/help` | bantuan perintah dan tombol |
| `/project [nama]` | ganti project (tanpa nama: pilih dari daftar) |
| `/cancel` | batalkan thread terakhir yang masih berjalan |
| `/retry` | jalankan ulang tugas yang gagal dari thread terakhir |
| `/open` | buka halaman thread terakhir di browser |
| `/progress` | lihat progres thread AIT yang aktif atau terakhir di sesi ini |
| `/clear` | hapus lampiran gambar |
| `/resume [id]` | lanjutkan sesi chat lain (tanpa id: pilih dari daftar) |
| `/new` | mulai sesi chat baru |
| `/exit` (juga `/quit`) | keluar |

**Gambar.** `Alt+V` melampirkan gambar dari clipboard Windows: gambar hasil screenshot/browser, atau file gambar yang
di-copy di Explorer. Mengetik `@path/gambar.png` lalu spasi atau `Enter` melampirkan file; path relatif terhadap folder
saat ini, dan path berspasi ditulis `@"C:\My Shots\a.png"`. File gambar yang **di-drag ke terminal**, atau teks yang
di-paste dan isinya hanya path file gambar yang ada, juga langsung menjadi lampiran. Teks yang sekadar menyebut sebuah
gambar tetap menjadi teks.

`Ctrl+V` di chat menempelkan gambar bila clipboard berisi gambar, dan teks bila tidak. Namun Windows Terminal dan
terminal VS Code memakai `Ctrl+V` untuk paste teks sendiri, sehingga tombolnya tidak sampai ke chat; bila clipboard
hanya berisi gambar, tidak ada yang terjadi. Agar `Ctrl+V` melayani gambar juga, teruskan tombol itu ke aplikasi:

- **Windows Terminal** (`settings.json`, bagian `actions`): `{ "command": "unbound", "keys": "ctrl+v" }`. PowerShell
  tetap bisa paste dengan `Ctrl+V` karena PSReadLine membaca clipboard sendiri; cmd.exe tidak.
- **VS Code** (`keybindings.json`):
  `{ "key": "ctrl+v", "command": "workbench.action.terminal.sendSequence", "args": { "text": "\u0016" }, "when": "terminalFocus" }`. Setiap lampiran menyisipkan `[Image #N]` di posisi kursor, dan
daftarnya tampil di bawah input. Menghapus penanda ikut menghapus lampirannya. Saat dikirim, penanda dinomori ulang
sesuai urutan kemunculan, sehingga `[Image #N]` sama dengan Image N yang dilihat planner. Token `@` yang bukan file
gambar (mis. `@src/A.cs`) tetap menjadi teks.

| Aturan | Batas |
|---|---|
| Jumlah | maks 6 gambar per prompt |
| Ukuran | maks 6 MB per gambar |
| Format | png, jpg/jpeg, gif, webp, dicek dari isi file (bukan dari nama) |

Gambar yang melanggar aturan ditolak dengan pesan dan tidak dilampirkan.

**Tanpa interaksi (`-p`).** `aithread chat -p "perbaiki typo di README" --project AIT` menjalankan satu prompt untuk
skrip/CI. Token `@path` gambar di prompt ikut dilampirkan. Progress dicetak sebagai teks polos ke stdout dan error ke
stderr, lalu jawaban dicetak di akhir. `Ctrl+C` membatalkan thread dan menunggu sampai thread berhenti. `-y` menjawab
permintaan izin dengan *sekali*.

| Exit code | Arti |
|---|---|
| 0 | thread selesai |
| 1 | thread gagal/dibatalkan, atau server tidak bisa dijalankan |
| 2 | argumen salah, atau project tidak ditemukan |
| 3 | thread menunggu izin dan `-y` tidak dipakai (thread dibiarkan menunggu; link halamannya dicetak) |

**Perintah untuk skrip dan agen AI.** `-p -` membaca prompt dari stdin, sehingga prompt panjang tidak terkena batas
kutip dan panjang shell. Perintah di bawah menerima `--json` dan mencetak satu dokumen JSON di stdout:

| Perintah | Fungsi |
|---|---|
| `aithread chat -p - --detach --json` | mulai thread lalu langsung keluar, mencetak `threadId`, `session`, `url`. Thread tetap jalan di server walau prosesnya berakhir |
| `aithread thread wait <id> [--timeout s]` | tunggu thread (bawaan 240 detik; langkah commit/push bisa menambah sampai 60 detik). Exit 0 selesai, 1 gagal/batal, 3 menunggu izin/jawaban (`waitingFor`), 4 masih berjalan, jalankan lagi |
| `aithread thread approve <id> once\|always\|deny` | jawab permintaan izin |
| `aithread doctor [--start]` | prasyarat, server, setup, project folder ini, dan langkah berikutnya (`fixes`) |
| `aithread setup auto` | buat node dari CLI resmi yang terpasang (Claude Code → Gemini CLI → Codex). Dilewati bila node sudah lengkap |
| `aithread project add [path]` | daftarkan folder sebagai project |

Karena menunggu dilakukan dalam langkah pendek yang bisa diulang, cara ini berlaku untuk CLI apa pun, termasuk yang
tool shell-nya punya batas waktu atau tidak bisa menjalankan perintah di background.

## Plugin Claude Code (AIT sebagai skill)

Claude Code tetap memakai model yang Anda pilih. Agar hook dapat meminta agen mendelegasikan perubahan kode ke AIT,
aktifkan **Pengaturan → Proxy & orkestrasi → Delegasi otomatis dari CLI**. Bawaannya **mati**, juga setelah upgrade
bila Anda belum mengaktifkannya. Pengaturan ini berlaku di komputer ini untuk semua hook CLI AIT, bukan untuk
provider/proxy AIT yang Anda pilih sendiri atau perintah `aithread chat`. Bila sesi sudah lewat proxy AIT, hook diam.

```
/plugin marketplace add andifirdauss/AIT
/plugin install aithread@aithread
```

Isi plugin ada di `integrations/claude-plugin/aithread`: skill `aithread-orchestrator` dan satu hook.

- **Saat aktif:** untuk permintaan perubahan kode, agen dapat mengirim brief dengan `aithread chat` tanpa konfirmasi
  per permintaan. Hook juga dapat menolak edit langsung pada file proyek yang siap. Kartu izin yang muncul *setelah*
  thread dimulai tetap harus dijawab developer; plugin tidak memakai `-y`.
- **Saat mati atau AIT tidak bisa dihubungi:** hook versi baru tidak menyisipkan instruksi, menyarankan instalasi,
  atau menghalangi edit. `aithread skill off [path]` mengecualikan proyek; `aithread skill on [path]` menghapus
  pengecualian itu, bukan menyalakan pengaturan global.
- **Setelah upgrade:** versi server baru membuat hook lama diam saat tersambung dan pengaturan mati. Perbarui plugin
  Claude Code atau jalankan kembali `aithread skill install <cli>` (atau `all`) untuk memperbarui salinan skill dan hook
  lama, termasuk agar hook lama tidak menyarankan AIT saat server offline. Buka ulang sesi CLI setelah itu.

Batasan:

- Hanya Windows x64. Di sistem lain plugin diam.
- `Bash` tidak diblokir, jadi larangan menulis file lewat shell hanya berupa instruksi di skill.
- SQL Server LocalDB tidak ikut npm. `doctor` menyebut cara memasangnya, dan langkah ini dikerjakan developer.
- Tanpa CLI resmi yang sudah login, 9router perlu dihubungkan di halaman Setup karena API key diketik di sana.
- Node `cli:` tetap dibatasi 180 detik tanpa output, yang paling terasa pada Codex karena jawabannya tidak bertahap.

### CLI lain

Skill dan hook yang sama tersedia untuk CLI lain dengan satu perintah, yang tidak butuh AIT terpasang lebih dulu:

```
npx -y aithread skill install all      # CLI yang pernah dipakai di komputer ini
npx -y aithread skill install gemini   # atau satu per satu: codex, gemini, opencode, qwen, omp
aithread skill uninstall gemini        # melepas lagi; hook buatan Anda tidak disentuh
```

| CLI | Skill | Paksaan edit file | Catatan |
|---|---|---|---|
| Codex CLI | `~/.agents/skills` | hook `apply_patch` di `~/.codex/hooks.json` | Hook baru harus disetujui: buka Codex, `/hooks`, setujui dua hook AIT. Sebelum itu hanya skill yang aktif |
| Gemini CLI | `~/.agents/skills` | hook `write_file`/`replace` di `~/.gemini/settings.json` | |
| opencode | `~/.agents/skills` | plugin `~/.config/opencode/plugins/aithread.js` | Pilihan native di terminal interaktif v2; versi v1 tetap memakai teks |
| Qwen Code | `~/.qwen/skills` | hook `write_file`/`edit` di `~/.qwen/settings.json` | |
| oh-my-pi | `~/.omp/agent/skills` | ekstensi `~/.omp/agent/extensions/aithread.ts` | Pilihan native di terminal interaktif |

Perilakunya sama dengan plugin Claude Code, termasuk konfirmasi sekali, `aithread skill off`, dan batasan di atas. File
konfigurasi yang berisi komentar tidak ditulis; AIT melaporkannya. File lama disimpan sebagai `*.aithread-backup`.
Untuk CLI selain omp dan OpenCode, ulangi `skill install` setelah memperbarui AIT agar skill dan hook ikut diperbarui.

#### Progres di CLI lain

Aktifkan **Full AIT** di komputer ini lewat menu CLI atau Penyiapan. Setelah provider tersimpan, AIT memeriksa versi CLI dan memasang adapter omp 19+ atau OpenCode v1/v2. Buka ulang CLI dan pilih model AIT. Jika versi tidak dikenali atau adapter dilindungi, provider tetap tersimpan; ikuti petunjuk pada kartu. Aktivasi ulang memeriksa adapter lagi dan tidak mengubah pilihan delegasi otomatis atau pengecualian proyek. Mematikan Full AIT melepas provider saja.

Saat server menyala, AIT memperbarui adapter terpasang yang dikenali, kompatibel, dan tidak diubah sendiri setelah mencadangkannya. Periksa status lewat `aithread doctor` atau `aithread doctor --json`. Untuk memakai adapter tanpa mengganti provider, jalankan `aithread skill install omp` atau `aithread skill install opencode`.

Jika file lama tidak dikenali atau telah diedit, periksa dulu perbedaannya. Jalankan `aithread skill repair omp` hanya untuk menyetujui pencadangan dan penggantian. `aithread skill rollback omp` memulihkan cadangan dan menjeda pembaruan sampai `aithread skill install omp`. Untuk OpenCode, ganti `omp` dengan `opencode`. Cadangan berada di `%LOCALAPPDATA%\AIThread\agent\adapters`.

Adapter interaktif yang kompatibel menampilkan panel dan menyediakan `/progress` di sesi itu. Ini berlaku untuk thread yang dimulai melalui proxy AIT atau didelegasikan lewat skill dari provider lain. Percakapan tanpa thread AIT dan permintaan *passthrough* tidak memunculkan panel. Tanpa adapter, gunakan ringkasan teks dan halaman thread.

Setelah membuka ulang CLI, jalankan `aithread doctor`. Bukti termuat berarti adapter sudah melapor, bukan berarti panel sudah menerima progres. Mulai satu thread AIT, lalu cek lagi. Bukti koneksi memerlukan peristiwa progres dari server lokal; setelah lima menit bukti menjadi kedaluwarsa. Di omp dan OpenCode v2 yang kompatibel, permintaan izin bisa muncul sebagai pilihan interaktif. **Izinkan selalu** hanya untuk target yang ditampilkan. Izin semua perintah proyek memerlukan konfirmasi terpisah di **Opsi lanjutan**.

Panel memerlukan AIT lokal. Adapter mengikuti alamat proxy atau URL thread yang dikembalikan oleh perintah delegasi, bukan thread terbaru di folder itu. Acuan kompatibilitas: omp 19.8.14 dan OpenCode 2.4.6. OpenCode v1 dan klien tanpa dukungan panel interaktif tetap menerima teks statis. Tekan `Esc` untuk menutup riwayat tanpa menghentikan pekerjaan.

#### Pertanyaan planner dengan pemilih bawaan

> Setelah Full AIT memasang adapter, buka ulang CLI dan pilih model AIT.

Di terminal interaktif oh-my-pi dan opencode, pertanyaan planner dengan 2–4 opsi bisa dijawab lewat menu pilihan bawaan. Pilih dengan panah dan Enter, atau masukkan jawaban sendiri. AIT melanjutkan thread yang sama. Jika menu dibatalkan, Anda masih bisa membalas dengan nomor opsi atau teks di sesi yang sama selama pertanyaan belum kedaluwarsa.

Tanpa adapter atau UI interaktif yang kompatibel, AIT tetap menampilkan pilihan bernomor. Permintaan izin tetap memakai alur persetujuan yang ada.

**Rencana berikutnya:** integrasikan pemilih Claude Code dan Codex setelah jawaban dari antarmuka masing-masing terbukti bisa kembali ke thread AIT yang sama. Gunakan kembali menu terminal `aithread chat` untuk pertanyaan planner, lalu evaluasi dukungan Gemini CLI dan Qwen Code.

## CLI resmi sebagai mesin model (tanpa 9router)

Untuk developer yang tidak punya akses login provider di 9router, misalnya karena akun perusahaannya diloginkan
atasan langsung di CLI resmi. AIT menjalankan CLI resmi itu di belakang sebagai *model* node. Orkestrasi tetap
milik AIT: planner, executor, reviewer, tester, wrapper, dan memory. Hasilnya, pencatatan tetap utuh: thread, tugas,
`ThreadFileSnapshot`, rollback, memory, status git, dan wiki bisnis.

| CLI | Model node | Model di pemilih | Login oleh pemilik akun |
|---|---|---|---|
| Claude Code | `cli:claude:<model>` | `opus`, `sonnet`, `haiku`, `fable` | `claude` → `/login` |
| Codex CLI | `cli:codex[:<model>]` | `cli:codex` (model bawaan Codex) | `codex login` |
| Gemini CLI | `cli:gemini:<model>` | `auto`, `pro`, `flash`, `flash-lite` | `gemini` → `/auth` (mis. *Login with Google*) |
| Antigravity CLI | `cli:agy:<model>` | daftar `agy models` milik akun itu (mis. `gemini-3.8-flash-high`, `claude-opus-4-6-thinking`) | `agy` → login dengan akun Google |

- **Model node:** alias mengikuti model terbaru provider; nama lengkap yang dikenal CLI itu juga bisa, mis.
  `cli:claude:claude-sonnet-5` atau `cli:codex:<nama model>`. CLI yang terpasang tampil di pemilih model menu Node
  dan preset Setup, di grup **Claude Code (CLI)**, **Codex (CLI)**, **Gemini (CLI)**, atau **Antigravity (CLI)**.
- **Setup:** pilih model CLI di preset node, mis. model kuat `cli:claude:opus` dan model murah `cli:claude:haiku`
  (atau `cli:gemini:pro` + `cli:gemini:flash`). Bila semua node aktif memakai `cli:`, langkah *Hubungkan 9router*
  dianggap selesai (tidak diperlukan).
- **Login:** memakai login yang sudah ada di komputer itu. AIT tidak pernah membaca, menyalin, atau meneruskan
  kredensial. Pemakaian tercatat di akun itu seperti pemakaian CLI biasa, dan kebijakan *managed* perusahaan tetap
  berlaku.
- **Cara jalan:** setiap panggilan model adalah satu proses CLI tanpa status di folder kerja kosong
  `%LOCALAPPDATA%\AIThread\cli-work`, dengan system prompt dari agent AIT. Prompt sudah disamarkan oleh `SecretGuard`
  sebelum dikirim.
  - **Claude Code:** `claude -p` stream-json; tool bawaan mati (`--tools ""`), tanpa MCP, skill, maupun sesi
    tersimpan; `--setting-sources local`, sehingga `~/.claude/settings.json` (hook dan `ANTHROPIC_BASE_URL` ke AIT)
    serta `CLAUDE.md` tidak ikut.
  - **Codex CLI:** `codex exec --json --ephemeral --sandbox read-only`; shell dan web search mati, `AGENTS.md` tidak
    dibaca, system prompt lewat `model_instructions_file`; `--ignore-user-config` sehingga `config.toml` user (MCP,
    profile `aithread`) tidak ikut, sedangkan login (`auth.json`) dan config *managed* tetap berlaku. Gambar ikut
    lewat `--image`. Codex mengirim jawaban utuh (tidak per potongan).
  - **Gemini CLI:** `gemini --output-format stream-json`, prompt lewat stdin, system prompt lewat `GEMINI_SYSTEM_MD`;
    `.gemini/settings.json` di folder kerja menolak semua tool (`tools.core` kosong), tanpa MCP, extension, maupun
    `GEMINI.md`. Gambar tidak bisa dikirim lewat Gemini CLI: model diberi catatan bahwa ada gambar yang tidak ikut.
  - **Antigravity CLI (`agy`):** `agy --input-format stream-json --output-format stream-json --disable-slash-commands
    --agent ait`. Agen workspace `.agents/agents/ait/agent.md` di folder kerja punya daftar tool kosong
    (`tools: []`) dan `commandExecutionPolicy: off`, dan isi Markdown-nya adalah system prompt agent AIT. Sebagai
    cadangan, `--settings` menolak semua aksi izin (`command(*)`, `read_file(*)`, `write_file(*)`, `read_url(*)`,
    `execute_url(*)`, `mcp(*)`). Input hanya teks, jadi gambar diganti catatan. Model Gemini sesekali tetap mengirim
    *function call* native yang ditolak agy; panggilan itu langsung diulang, paling banyak 3 kali. agy menyimpan
    setiap panggilan sebagai percakapan, jadi AIT menghapus percakapan milik panggilannya sendiri
    (`conversations/<id>.db`, `brain/<id>/`) setelah selesai.
- **Pencegah loop:** base URL loopback (alamat AIT sendiri, yang dipasang menu CLI) tidak dipakai CLI node:
  `ANTHROPIC_BASE_URL` / `OPENAI_BASE_URL` loopback dibuang dari environment; untuk Codex, `config.toml` yang
  `profile`/`model_provider` tingkat atasnya `aithread` selalu dilewati; untuk Gemini, bila `.gemini/.env` yang akan
  dibaca CLI (atau environment) menunjuk ke AIT, `GOOGLE_GEMINI_BASE_URL` diisi endpoint resmi Google. Dari `.env`
  itu AIT hanya membaca kunci base URL.
- **Tool planner/tools node/tester:** CLI tidak punya function calling untuk AIT. Daftar tool ditulis di system prompt,
  lalu model menjawab dengan blok `<tool_call name="…">{json}</tool_call>`, yang diubah AIT menjadi tool call biasa.
- **Error:** belum login, model tidak tersedia, atau batas pemakaian tercapai menjadi error yang sama seperti 9router.
  Akibatnya retry dan node cadangan (`FallbackNodeId`) tetap bekerja; boleh juga mencampur node CLI (dari CLI mana
  pun) dan node 9router.
- **CLI diarahkan ke AIT (menu CLI, global atau per project):** tidak terjadi loop (lihat *Pencegah loop*).
  - Request yang diorkestrasi masuk ke pipeline seperti biasa.
  - Request passthrough (judul sesi, ringkasan, `/compact`, sesi di luar project) dijawab lewat CLI bila model
    passthrough adalah `cli:`. Jawabannya dikirim dalam format klien (Anthropic/OpenAI/Gemini, JSON atau stream).
  - Jawaban passthrough itu **hanya teks**: tool klien tidak ditawarkan. Tool call dan hasil tool yang sudah ada di
    percakapan ikut sebagai teks, dan model diberi tahu bahwa tool tidak tersedia. Sesi di luar project bisa diajak
    bicara, tapi tidak bisa mengubah file; daftarkan project-nya agar diorkestrasi.
  - `count_tokens` memakai estimasi.
- **Batasan:** `Temperature`/`MaxTokens` node diabaikan. Tidak ada prompt cache antar panggilan, karena seluruh
  percakapan dikirim ulang setiap panggilan. Codex dan Gemini CLI butuh versi yang mendukung flag di atas (versi
  terbaru); bila CLI menolak sebuah flag, pesan errornya tampil di uji node. Antigravity CLI diuji dengan `agy` 1.5.2;
  agy tetap menambahkan konteks lingkungannya sendiri, sekitar 2.000 token input per panggilan.

Opsi di `appsettings.json`, section `AIThread:ClaudeCli`, `AIThread:CodexCli`, `AIThread:GeminiCli`, dan
`AIThread:AntigravityCli`:

| Kunci | Bawaan | Arti |
|---|---|---|
| `Path` | kosong | executable, shim npm (`.cmd`), atau file JS paket. Kosong = PATH → (Claude Code: `%USERPROFILE%\.local\bin`; agy: `%LOCALAPPDATA%\agy\bin`) → shim npm di `%APPDATA%\npm` |
| `MaxProcesses` | `4` | proses CLI itu yang berjalan bersamaan di mesin ini (semua node) |
| `BackgroundProcesses` | `1` | dari `MaxProcesses`, berapa yang boleh dipakai pekerjaan latar belakang sekaligus (rangkuman commit, wiki bisnis, memory, scan panggilan function, impor skill). Sisanya selalu tersedia untuk thread (planner, executor, tools node) |
| `ClaudeCli:WarmProcesses` | `4` | proses Claude Code yang disiapkan sebelum dipakai, satu per model + system prompt, agar panggilan berikutnya tidak menunggu CLI start. Berhenti sendiri setelah 90 detik tidak dipakai. `0` = mati |
| `ClaudeCli:SettingSources` | `local` | nilai `--setting-sources`. Isi `user` bila konfigurasi perusahaan (mis. Bedrock) ada di settings user |
| `CodexCli:IgnoreUserConfig` | `true` | `--ignore-user-config`. Isi `false` bila provider perusahaan ada di `config.toml` user (profile `aithread` tetap dilewati) |
| `AntigravityCli:DeleteConversations` | `true` | hapus percakapan agy yang dibuat panggilan AIT, langsung setelah setiap panggilan |

Status CLI yang terdeteksi: `GET /api/router/cli`.

## Verifikasi

1. **Buka sesi baru** di CLI tersebut — konfigurasi hanya dibaca saat sesi dimulai. Untuk Codex jalankan
   `codex --profile aithread`; di oh-my-pi, opencode, dan Qwen Code pilih model AIT.
2. Ketik prompt sederhana, mis. "jelaskan struktur project ini".
3. Jawaban harus diawali baris seperti:

   ```
   **AIT** · `MyApp` · thread `5e469b54`
   🧠 Planner `…` menganalisis project & menyusun rencana…
   ```

4. Di Dasbor AIT muncul thread baru dan log `Thread baru dari CLI · MyApp`.

Jika jawaban datang tanpa baris `**AIT**`, lihat [Troubleshooting](08-troubleshooting.md#cli-tidak-melewati-ait).

## Mengembalikan

- UI: menu **CLI** → matikan switch yang sama (untuk Claude Code juga bisa lewat switch **AIT** di tabel Project).
  Hanya entri AIT yang dihapus — untuk Claude Code: `ANTHROPIC_BASE_URL`, `ANTHROPIC_AUTH_TOKEN`, `API_TIMEOUT_MS`,
  header `X-AIThread-Project`/`X-AIThread-Solution`, dan aturan `permissions.deny` yang ditambahkan AIT; isi lain
  dibiarkan.
- Manual: hapus entri AIT (blok bertanda `AIThread` di Codex, Gemini CLI, dan oh-my-pi), atau pulihkan dari file
  `*.aithread-backup`.

Buka sesi CLI baru setelahnya.

## Catatan

- Mematikan *Orkestrasi aktif* di Pengaturan tidak perlu mengubah konfigurasi CLI: CLI tetap lewat AIT, tetapi
  request-nya diteruskan langsung ke 9router sehingga CLI bekerja sebagai agen biasa.
- Thread dari semua CLI ini tampil dengan sumber *CLI* di Dasbor dan Telegram.
