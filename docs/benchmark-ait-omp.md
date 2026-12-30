# Benchmark berpasangan: AIT lewat OMP vs OMP langsung

[English](en/benchmark-ait-omp.md)

[`scripts/benchmark-ait-omp.py`](../scripts/benchmark-ait-omp.py) membandingkan dua alur headless Windows dengan kode sintetis. Tiap jalur mendapat workspace baru di luar checkout dengan file identik byte demi byte. Laporan mencatat prompt lengkap, hash file, cakupan edit, dan urutan.

## Cek luring

Butuh Python 3.9+ tanpa paket tambahan. Perintah ini tidak menjalankan OMP/AIT, menghubungi server, atau meminta model:

```powershell
python scripts/benchmark-ait-omp.py --self-test
python scripts/benchmark-ait-omp.py --pairs 2 --first direct
python scripts/benchmark-ait-omp.py --fixture equal-rule --pairs 4
```

Uji mandiri meliputi implementasi benar dan parsial, pemeriksaan perilaku dan cakupan secara terpisah, klasifikasi model/thread, salah rute, pergantian listener (termasuk PID yang dipakai ulang), respons tidak sehat, dan penghentian percobaan setelah rute gagal. Tanpa opsi mode, keluaran hanya rencana JSON (`dry_run`), bukan pengukuran.

## Jalankan lab AIT persisten

Gunakan `AIThread.exe` terbitan Windows dan SQL Server LocalDB. Gunakan akun uji atau VM tersendiri untuk mengisolasi filesystem: database dan Redis lab terpisah, tetapi beberapa file AIT masih berada di profil pengguna yang sama, dan kode hasil edit tidak berjalan di sandbox. Jangan pakai checkout produksi, menjalankan pekerjaan lain pada lab, atau mengaktifkan publikasi otomatis maupun penyimpanan eksternal.

Kenali PID listener 9router yang **sudah berjalan** di port `20128`. Perintah baca ini menampilkan kandidat listener; pilih listener 9router yang dimaksud, bukan proses lain:

```powershell
Get-NetTCPConnection -State Listen -LocalPort 20128 | Select-Object LocalAddress, LocalPort, OwningProcess
python scripts/benchmark-ait-omp.py --start-lab 'C:\path\to\AIThread.exe' --router-pid $routerPid
```

Isi `$routerPid` dengan PID terverifikasi sebelum menjalankan launcher. Launcher menolak mulai jika listener loopback tidak ditemukan atau ambigu, PID berbeda, atau `GET http://127.0.0.1:20128/api/health` tidak mengembalikan HTTP 200 dengan JSON `ok: true`. Pemeriksaan tidak memakai proxy, mengikuti redirect, atau mengirim kredensial. Launcher tidak menginstal, menjalankan, menghentikan, atau mengubah konfigurasi 9router. Proses anak AIT menonaktifkan `AutoStart`, `AutoInstall`, dan `StopOnExit` di environment-nya sendiri; default produksi tetap sama. Lab berjalan di terminal itu sampai dihentikan dengan Ctrl+C. Data lab tersimpan di database LocalDB `AITBenchmarkLab` dan Redis embedded pada `16379`, dengan data Redis di `%LOCALAPPDATA%\AITBenchmarkLab\redis`. Port HTTP lab bawaan `15225`; jika diubah, pakai `--ait-port` yang sama pada kedua perintah. Port 9router tidak berubah.

Di UI **lab** `http://127.0.0.1:15225`, aktifkan orkestrasi dan atur role aktif serta model fallback-nya. Biarkan URL router pada `http://localhost:20128` atau `http://127.0.0.1:20128`, gunakan penyimpanan memory bawaan, dan aktifkan Business Memory untuk `equal-rule`. Gunakan ID model 9router, bukan mesin `cli:`. Jangan isi kunci proxy AIT lab. Jika router yang sudah berjalan mewajibkan kunci, atur autentikasi AIT lewat UI lab dan berikan **nama variabel environment saja** ke `--direct-key-env NAME`; nilainya hanya diteruskan ke proses OMP langsung, tidak ditulis ke konfigurasi buatan skrip atau laporan. Jangan menonaktifkan autentikasi router demi benchmark. Salin PID lab dari launcher ke `$labPid` pada terminal pengukuran.

## Pengukuran dengan model (opt-in)

```powershell
python scripts/benchmark-ait-omp.py --live --fixture equal-rule --pairs 4 --first ait --lab-pid $labPid --router-pid $routerPid --ait-config 'Server BUILD; role/fallback MODEL; verifikasi/testing SETTINGS; reasoning/context SETTINGS' > "$env:TEMP/ait-omp-report.json"
```

`--live` bisa memakai kuota atau menimbulkan biaya. Jangan isi `--ait-config` dengan kredensial. Samakan model role AIT dan model langsung bila sesuai tujuan; jika tidak, hasil membandingkan **dua konfigurasi alur**, bukan overhead AIT saja. Selector langsung bawaan `9router/cx/gpt-6.2-sol[1m]`; ganti dengan `--direct-model 9router/MODEL`. OMP dicari di `PATH` atau lewat `--omp`. Kedua jalur memakai konfigurasi OMP sementara dengan URL loopback tertentu, tanpa sesi, skill, extension, file konteks project, atau rules, serta hanya tool read/edit/write. Hanya AIT yang mendaftarkan project, lewat REST tanpa bootstrap CLI. Pasangan berjalan serial dengan jalur awal bergantian; pilih jumlah genap agar seimbang. Batas waktu bawaan 300 detik per jalur (`--timeout-seconds`).

- **`simple` (bawaan):** kedua jalur mendapat tugas dan prompt normalisasi tag yang sama; hanya `tags.py` yang boleh berubah.
- **`equal-rule`:** kedua jalur menerapkan kebijakan ongkir yang sama di `shipping.py` dan `checkout.py`. AIT mendapat petunjuk ke halaman Business Memory khusus project yang dibuat lewat `POST /api/business/pages` dan dibaca ulang untuk memverifikasi isinya; OMP langsung mendapat teks aturan persis sama di prompt-nya. Aturan tidak ada di file awal. Dua file Python lolos kompilasi sebelum percobaan, tetapi perilaku awal belum benar. Tujuh kasus menguji ongkir, total, ambang, dan diskon; pemeriksaan cakupan terpisah menolak edit manifest dan file lain. Ini membandingkan dua cara memberi informasi yang sama, bukan manfaat memiliki informasi dibanding tidak memilikinya. `ait_wiki_seed` mencatat ID/versi seed, bukan bukti planner membacanya.

Harness mencatat port, PID, dan waktu mulai proses router pada pra-cek, sebelum/sesudah setiap percobaan, dan setelah benchmark selesai normal. Harness memeriksa identitas lab AIT, pemilik listener Redis embedded, dan URL router yang tersimpan. Saat endpoint tidak sehat, identitas berubah, atau rute tidak cocok, benchmark gagal dan sisa percobaan dibatalkan. Ini pemeriksaan di batas percobaan, bukan pelacakan jaringan terus-menerus. Harness tidak memberi persetujuan, commit, atau publikasi. Harness mencoba membatalkan thread aktif dan menghapus project sementara. Jika cleanup tidak bisa dipastikan, percobaan berhenti, `cleanup: retained` dicatat beserta path; jangan hapus workspace selagi thread masih aktif.

## Membaca hasil

- `passed` membutuhkan terminasi normal OMP dengan provider/model yang diharapkan serta hasil lulus untuk `behavior` dan `workspace_scope`. Jalur AIT juga membutuhkan tepat satu thread CLI selesai di project sementara, tanpa permintaan tertunda atau kegagalan task/check. Satu pengecualian cakupan: `.agents/mcp_config.json` berisi satu entri AIT untuk project percobaan yang terverifikasi oleh Knowledge Hub, tanpa file lain di `.agents`.
- Exit `0` OMP saja tidak cukup. Percobaan yang dijeda, tidak selesai, kehabisan waktu, gagal sebagian, salah rute, atau tidak terverifikasi tidak dihitung sukses. `preflight_error` berarti belum ada percobaan; `routing_guard_failed`/`halted_for_routing` berarti laporan tidak valid sebagai perbandingan lengkap. Harness mengembalikan kode `1` pada kondisi itu, percobaan gagal, atau cleanup belum selesai.
- `omp_seconds` adalah waktu dari OMP diluncurkan hingga keluar/dihentikan. Durasi pendaftaran project, seed wiki, cek rute, acceptance, dan cleanup tidak masuk. `ait_seconds` adalah waktu server, bukan pembanding langsung waktu OMP. Ringkasan menampilkan jumlah per status dan median, termasuk `AIT − langsung` hanya untuk pasangan yang keduanya sukses; laporkan jumlah pasangan yang dicoba dan yang sukses bersama latensinya.

Fallback, kuota, cache, kebijakan tool, dan beban server bisa memengaruhi hasil. Fixture kecil ini tidak mewakili semua repo atau alur interaktif. Tidak ada hasil live bawaan.
