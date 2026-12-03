# Alur planner ke eksekutor

Ringkasan alur satu thread AIT, dari prompt masuk sampai hasil keluar. Rujukan kode ada di setiap bagian; pembahasan panjangnya di [07-cara-kerja.md](07-cara-kerja.md).

```mermaid
sequenceDiagram
    participant TO as ThreadOrchestrator
    participant PA as PlannerAgent
    participant TN as ToolsNodeAgent
    participant PS as PlanStream
    participant EX as ExecutionEngine
    participant EA as ExecutorAgent
    participant VS as VerificationStage

    TO->>TO: brief (codeMap, memory, unit test, outside/session changes)
    loop sampai submit_plan (PlannerMaxSteps)
        PA->>PA: model + tool call
        PA->>TN: investigate(tool yang didelegasikan) → temuan + excerpts
        PA->>PA: read_file / search / list / git langsung (budget karakter)
        PA->>PS: commit_tasks(batch) → validasi + merge
        PS->>EX: FeedBatch (bila EarlyExecution)
        EX->>EA: tugas berjalan selagi planner lanjut
        PA->>PS: TakeFinished() → "# Committed task results"
    end
    PA->>PA: submit_plan → ValidateFinalAsync (merge batch + After)
    PA-->>TO: PlanningResult(plan) atau Pause(ask_user / izin)
    TO->>PS: PrepareFinalAsync (ThreadTask sisa + baseline unit test)
    TO->>PS: RunAsync()
    PS->>EX: FeedBatch final + Complete()
    EX->>EA: paralel (MaxParallelTasks, DependsOn / After)
    EX-->>TO: ExecutionSummary
    TO->>VS: build + reviewer + unit test + putaran fix V<n>-<m>
    TO->>TO: testing (Tester) → wrapper → MemoryExtractor → publish
```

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

```mermaid
flowchart TD
    A["Balasan planner"] --> B{"Ada tool call?"}
    B -- tidak --> C{"JSON rencana valid di teks?"}
    C -- ya --> D["SubmitPlanAsync"]
    C -- tidak --> E["Nudge, minta submit_plan"]
    B -- ya --> F["Jalankan tool paralel"]
    F --> G{"Ada ask_user / izin?"}
    G -- ya --> H["Pause, simpan PlannerConversation"]
    G -- tidak --> I{"Ada commit_tasks?"}
    I -- ya --> J["Validasi + merge + FeedBatch"]
    I -- tidak --> K{"Ada submit_plan?"}
    J --> K
    K -- ya --> D
    K -- tidak --> A
```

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
