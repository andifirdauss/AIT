# Alur planner ke eksekutor

Ringkasan alur satu thread AIT, dari prompt masuk sampai hasil keluar. Rujukan kode ada di setiap bagian; pembahasan panjangnya di [07-cara-kerja.md](07-cara-kerja.md).

<ol class="docs-flow" role="list">
  <li><strong>ThreadOrchestrator menyiapkan brief</strong><div>Sertakan peta kode, memory, tes terkait, serta perubahan workspace dan sesi.</div></li>
  <li><strong>PlannerAgent menyelidiki dan menyusun rencana</strong><div>Gunakan tool langsung sesuai anggaran atau delegasikan penyelidikan ke Tools Node.</div></li>
  <li><strong>PlanStream menerima batch pasti</strong><div>Jika eksekusi selama planning aktif, Executor mulai mengerjakan batch itu. Hasilnya kembali ke Planner pada giliran berikutnya.</div></li>
  <li><strong>Planner mengirim rencana akhir</strong><div>Gabungkan dengan batch awal dan validasi dependensi. Jika perlu jawaban atau izin developer, jeda thread.</div></li>
  <li><strong>ExecutionEngine menjalankan tugas tersisa</strong><div>Siapkan baseline sebelum file berubah. Jalankan tugas siap sesuai dependensi dan kapasitas, lalu kumpulkan hasilnya.</div></li>
  <li><strong>VerificationStage memeriksa hasil</strong><div>Build, review, unit test, dan perbaikan sesuai konfigurasi. Setelah itu, lanjutkan testing, ringkasan, memory, dan publikasi jika diminta dan disetujui.</div></li>
</ol>

## 1. Persiapan

`ThreadOrchestrator.ExecuteAsync` (`ThreadOrchestrator/ThreadOrchestrator.ExecuteAsync.cs:37-78`).

- Node planner aktif (`NodeRole.Planner`); fallback chain lewat `AiNode.FallbackNodeId` bila rate limit atau mati. Tanpa node planner → `OrchestrationException`.
- Brief dibangun `PlannerAgent.BuildBriefAsync`: code map, module memory, unit test terkait, endpoint dari kode, akun uji, database, `OutsideChanges` (perubahan di luar AIT), `SessionChanges` (perubahan thread sebelumnya di chat ini).
- `PlanStream` dibuat, satu per run. `FileJournal` mencatat setiap tulisan supaya thread bisa di-rollback.
- `WorkspaceScope` menetapkan root project; izin tulis di luar root lewat `Approvals`.

## 2. Loop planner

`PlannerAgent.RunAsync` (`PlannerAgent/PlannerAgent.RunAsync.cs:31-145`).

Tiap giliran: model menjawab, tool call dijalankan **paralel** dengan `Task.WhenAll`. Daftar tool tetap sama sepanjang run agar prompt cache provider tetap cocok; hanya planner yang mengabaikan pesan "submit sekarang" yang dapat satu giliran tambahan berisi `submit_plan` saja.

- Tool baca dijalankan `PlannerToolRunner.RunAsync`.
- Tool yang didelegasikan (`AiNode.ToolDelegations`) hilang dari daftar planner dan diganti `investigate` → `ToolsNodeAgent` (node lebih murah) mengembalikan temuan + `excerpts`, yaitu rentang baris yang disalin AIT sendiri dari file.
- `run.DirectRead` mengizinkan planner membaca sendiri, dibatasi budget karakter `DirectReadChars`.
- Giliran planner mengambil slot CLI lewat `CliSlots.Priority()` agar tidak kalah dari eksekutor task yang sudah di-commit.
- `ask_user` dan izin developer → planner **pause**. `PlannerConversation` disimpan; jawaban developer melanjutkan lewat `ResumeAsync` / `ResumeApprovalAsync`.
- Balasan tanpa tool call = `DirectAnswer`; rencana berbentuk JSON di teks tetap dicoba di-parse (`ThreadPlan.TryParseFromText`).

<ol class="docs-flow" role="list">
  <li><strong>Periksa balasan Planner</strong>
    <ul class="docs-flow-branches" role="list">
      <li><strong>Tanpa tool call:</strong> validasi rencana yang dikirim sebagai teks jika ada. Jika belum ada rencana atau jawaban yang dapat diterima, minta <code>submit_plan</code>.</li>
      <li><strong>Ada tool call:</strong> jalankan tool yang dapat diproses secara paralel, lalu periksa hasilnya.</li>
    </ul>
  </li>
  <li><strong>Jika tool berjalan, periksa hasilnya</strong>
    <ul class="docs-flow-branches" role="list">
      <li><strong>Pertanyaan atau izin:</strong> simpan <code>PlannerConversation</code> dan jeda untuk menunggu developer.</li>
      <li><strong><code>commit_tasks</code>:</strong> validasi dan gabungkan batch. Kirim ke eksekusi awal jika fitur aktif, lalu teruskan planning.</li>
      <li><strong><code>submit_plan</code>:</strong> validasi rencana akhir. Tanpa rencana yang diterima atau jeda, lanjutkan ke giliran Planner berikutnya sesuai anggaran.</li>
    </ul>
  </li>
</ol>

## 3. `commit_tasks`

`PlannerAgent.CommitTasksAsync`, `PlanStream` (`PlanStream.cs`).

Batch tugas pasti sebelum rencana penuh.

- Validasi kumulatif `PlanValidator.Validate` dengan `Existence` (keberadaan file saat batch di-commit) dan `earlier` (id batch lama). Kontrak hanya boleh bertambah; id tugas yang sudah di-commit ditolak.
- Tugas pada file yang sama diberi `PlanTask.After`, yaitu menunggu tugas batch lama **selesai dalam keadaan apa pun**. Ini beda dari `DependsOn`, yang kalau gagal membuat tugas berikutnya di-skip; `After` justru sering tugas yang memperbaiki.
- Bila `AIThread:EarlyExecution` aktif (`PlanStream.ExecutesEarly`), batch langsung masuk `ExecutionFeed` dan `ExecutionEngine` mulai bekerja selagi planner meneruskan perencanaan.
- Hasilnya dibaca planner di giliran berikutnya sebagai bagian brief `# Committed task results` (`PlanStream.ResultsNote`).
- Planner berhenti karena pertanyaan atau kegagalan → `DrainAsync()` menyelesaikan tugas yang sudah dikirim dulu, supaya tidak ada file berubah setelah thread berhenti atau saat menunggu developer.

## 4. `submit_plan`

`PlannerAgent.SubmitPlanAsync` + `PlannerAgent.ValidateFinalAsync` (`PlannerAgent/PlannerAgent.ValidateFinalAsync.cs:8-25`).

1. `ThreadPlan.TryParse`; rencana tidak valid → pesan error, planner revisi.
2. `submitted.RestorePaths` mengembalikan path yang ter-mask menjadi nama asli.
3. Merge dengan `PlanStream.Committed`, lalu `PlanValidator.Validate` dengan `Existence` dan `CommittedIds`.
4. Bila valid, `stream.Order(merged)` menambahkan `After` untuk tugas baru pada file yang sama.
5. Folder di luar root project: dicek izin lewat `Approvals.UseAsync`. Belum ada izin → pause `PlannerQuestion.ForApproval` (kartu izin: sekali, selalu, atau selalu untuk pola), dan rencana disimpan di dalam permintaan izin.
6. `plan.Tasks.Count == 0` → jawaban langsung (`answer`) atau `TestOnlyAsync` bila hanya ingin menguji perilaku yang ada.

## 5. Serah terima ke eksekutor

`ThreadOrchestrator.ExecuteAsync:186-207`.

- `ReportPlanAsync` menampilkan ringkasan rencana ke progress.
- `stream.PrepareFinalAsync(plan, token)`:
  - `ThreadTask` dibuat untuk tugas yang belum pernah dikirim (`Recorder.CreateTasksAsync`).
  - `beforeRun` dijalankan: baseline unit test untuk bagian rencana yang belum, **sebelum** file berubah.
  - `FeedBatch` final disimpan (belum dikirim).
- `stream.RunAsync()`: batch final masuk feed, feed ditutup (`Complete()`), lalu `ExecutionEngine.RunAsync` dijalankan dan ditunggu.

## 6. ExecutionEngine

`ExecutionEngine.RunAsync` (`ExecutionEngine/ExecutionEngine.RunAsync.cs:10-98`).

- Konsumen channel: batch baru bisa datang selama run, karena early execution masih mengalir dari planner.
- Scheduler: tugas dianggap siap bila `DependsOn` dan `After` sudah selesai. `DependsOn` yang gagal → `SkipAsync`; `After` yang gagal → tetap dijalankan.
- Paralelisme: `SemaphoreSlim(MaxParallelTasks)` global, ditambah `limiter.AcquireAsync(node)` per node. Node dipilih `PickExecutor`.
- `Move`, `Extract`, dan `Delete` (`PlanTask.IsFileOperation`) dikerjakan AIT sendiri lewat `FileOperations`, tanpa model sama sekali.
- Tugas model: `ExecutorAgent.ExecuteAsync` mengirim system prompt + isi file awal + instruksi, lalu mem-parse blok edit dengan `EditBlockParser`. Satu blok rusak membatalkan seluruh output; percobaan diulang sampai `ExecutorMaxRetries`; gagal semua → `RecordFailure` menyimpan insiden berisi output mentah tiap percobaan.
- Setiap hasil dicatat ke `ExecutionFeed.Report` dan bisa dibaca planner (`TakeFinished`), serta ditulis ke `ThreadTask`.
- Keluaran: `ExecutionSummary` berisi wall time, sum durasi, dan token.

## 7. Verifikasi dan seterusnya

`VerificationStage.RunAsync`:

- Build dijalankan sementara reviewer sudah membaca diff; hanya build yang gagal membuat reviewer membaca ulang.
- Unit test dijalankan pada build yang lolos; regresi ditriase `TesterAgent.TriageAsync`, dan setelah putaran perbaikan test gagal triase pindah ke node Reviewer.
- Masalah menjadi fix task `V<round>-<m>` lewat `FixTaskFactory` (temuan reviewer dengan `"create": true` → tugas membuat file), dijalankan `ExecutionEngine` lagi, maksimum `MaxFixRounds`.
- Setelah itu: testing (`TesterAgent`), wrapper, `MemoryExtractor`, dan opsional publish (`GitPublisher`).
