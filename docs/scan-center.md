# Pusat pemindaian

[English](en/scan-center.md) · [Memori proyek](06-memory.md)

Pilih **Pindai cepat** atau **Pindai mendalam** untuk memasukkan proyek ke antrean AIT. Setelah permintaan diterima, popup dan peramban boleh ditutup. AIT harus tetap berjalan. Semua tab memakai antrean yang sama pada server AIT ini. Proyek diproses satu per satu sesuai urutan masuk.

- **Hentikan** membatalkan pekerjaan yang masih mengantre. Untuk pekerjaan yang berjalan, tunggu hingga status berhenti. Jika pemindaian sudah selesai saat permintaan diterima, hasilnya tetap ada.
- **Lanjutkan** memasukkan proyek kembali di akhir antrean dengan mode yang sama. AIT memakai checkpoint yang masih sesuai. Kelompok file yang belum tuntas mungkin diproses ulang. Bila lokasi proyek atau identitas repo berubah saat mengantre, AIT tidak mengalihkan pekerjaan ke target baru. Periksa proyek sebelum memulai lagi.
- Jika AIT dimulai ulang, pekerjaan yang belum selesai ditandai berhenti, **bukan** dijalankan otomatis. Lanjutkan hanya proyek yang masih perlu dipindai. Jika pemindaian gagal, periksa checkout Git lokal, akses repo dan node AI aktif.
- **Selesai** berarti pemindaian selesai, bukan bukti bahwa hasil sudah terbit. [Tinjau draf](06-memory.md) sebelum menerbitkannya.

## Kotak masuk pengetahuan

Buka **Memori → Kotak masuk pengetahuan** (`/KnowledgeInbox`) atau **Buka kotak masuk** pada satu kartu di dasbor Basic. Ringkasan menghitung temuan dari pemindaian terakhir setiap proyek, termasuk yang diproses otomatis dan yang tidak berubah. Filter proyek dan modul hanya menyaring daftar di bawahnya. **Perlu ditinjau** berarti temuan yang belum diputuskan atau sudah diedit dan menunggu persetujuan ulang.

Pilih **Tinjau** untuk membuka modul, membaca alasan dan memeriksa sumber. Menutup tinjauan mengembalikan Anda ke daftar. Draf yang semua temuannya sudah diputuskan tetap tersedia lewat **Selesaikan draf**. Penerbitan berlaku untuk semua modul dalam draf, bukan hanya modul yang terlihat. Dalam mode observasi, ubah kebijakan di **Pengaturan otomasi** jika ingin menerbitkan, atau tolak semua temuan dan selesaikan tanpa menerbitkan.

Membuka kotak masuk tidak memulai pemindaian atau menerbitkan draf. Untuk memindai manual, pilih **Pindai repositori**. Bila ada temuan yang perlu ditinjau, web dapat menampilkan pengingat singkat tanpa membuka jendela pemindaian. Pengingat web dan CLI berbagi satu batas untuk semua proyek di server AIT yang sama: paling sering sekali setiap delapan jam, termasuk setelah AIT dimulai ulang.

`GET /api/knowledge-inbox?language=id` mengembalikan ringkasan dan daftar proyek dengan contoh per modul yang perlu ditinjau. `GET /api/knowledge-inbox/summary` hanya mengembalikan hitungan. `POST /api/knowledge-inbox/reminder` (JSON `{}`) memakai jatah pengingat bila ada temuan tertunda dan mengembalikan ringkasan, atau `null` bila tidak perlu mengingatkan. Gunakan GET untuk membaca tanpa memakai jatah.

## API

Semua rute berikut mendukung `?language=id` atau `?language=en`. Respons memakai `{success, data, message}`. Hanya `POST /enqueue` memerlukan isi permintaan.

| Metode | Rute | Data |
|---|---|---|
| GET | `/api/scan-center` | Daftar pekerjaan terakhir per proyek, dari yang paling awal masuk |
| POST | `/api/scan-center/enqueue` | `{projectIds, mode}` memasukkan pilihan sebagai satu kelompok berurutan dan mengembalikan daftar pekerjaan |
| POST | `/api/scan-center/{projectId}/quick` | Mulai atau lanjutkan pemindaian cepat |
| POST | `/api/scan-center/{projectId}/deep` | Mulai atau lanjutkan pemindaian mendalam |
| POST | `/api/scan-center/{jobId}/stop` | Hentikan percobaan ini, bukan percobaan berikutnya |

POST mengembalikan satu pekerjaan: `id`, `projectId`, `mode` (`quick` atau `deep`), `state` (`queued`, `running`, `stopping`, `stopped`, `completed`, `failed`), waktu UTC `queuedAt`, `startedAt` dan `finishedAt` bila diketahui, serta `message` bila gagal. Permintaan yang sama saat mengantre atau berjalan mengembalikan pekerjaan aktif. Mode lain atau permintaan selama penghentian ditolak. Setelah berhenti, permintaan baru mendapat ID baru.

Lihat nama proyek, alasan pemindaian tertahan, progres file dan status draf lewat `GET /api/repo-memory` dengan mencocokkan `projectId`. Pemindaian langsung di `/api/repo-memory` bukan pekerjaan antrean. Riwayat lokal di `%LOCALAPPDATA%\AIThread\scan-center\jobs.json` tidak menyimpan path proyek, cuplikan kode atau pesan galat mentah. Riwayat ini terpisah dari checkpoint pemindaian.
