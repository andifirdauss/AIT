(() => {
  const modal = document.getElementById('activityModal');
  if (!modal) return;

  const ait = window.AIThread;
  const { t, isEn, toDate, fmt } = ait;
  const operations = {
    SyncShortMemory: t('Sinkronisasi short memory', 'Sync short memory'),
    SyncLongMemory: t('Sinkronisasi long memory', 'Sync long memory'),
    ScanRepository: t('Pemindaian repositori', 'Repository scan'),
    DeepScanRepository: t('Pemindaian mendalam repositori', 'Deep repository scan'),
    CheckModules: t('Pemeriksaan modul ganda', 'Duplicate module check'),
    RelabelMemory: t('Pelabelan ulang memori', 'Memory relabeling'),
    ExtractMemory: t('Ekstraksi memori dari thread', 'Thread memory extraction'),
    DigestWiki: t('Perangkuman thread ke wiki bisnis', 'Business wiki summary'),
    ScanIntegrations: t('Pemindaian integrasi proyek', 'Project integration scan'),
    AnalyzeIntegrations: t('Analisis integrasi proyek', 'Project integration analysis'),
    AnalyzeTask: t('Analisis tugas', 'Task analysis'),
    BenchmarkNodes: t('Benchmark node', 'Node benchmark'),
    CallNode: t('Panggilan model node', 'Node model call'),
    RunThread: t('Eksekusi thread', 'Thread execution'),
    ImportSkill: t('Impor skill', 'Skill import'),
    SaveReview: t('Simpan tinjauan memori', 'Save memory review'),
    SaveMemory: t('Simpan memori', 'Save memory'),
    DeleteMemory: t('Hapus memori', 'Delete memory'),
    PromoteMemory: t('Pindah ke long memory', 'Move to long memory'),
    ImportMemory: t('Pemrosesan impor memori', 'Memory import processing'),
    ConsolidateMemory: t('Konsolidasi memori', 'Memory consolidation'),
    QueueRelabel: t('Permintaan pelabelan ulang', 'Relabel request'),
    SaveModule: t('Simpan modul', 'Save module'),
    MergeModules: t('Penggabungan modul', 'Module merge'),
    UndoMerge: t('Pembatalan penggabungan modul', 'Undo module merge'),
    RejectMerge: t('Penolakan saran penggabungan', 'Reject merge suggestion'),
    RestoreMemory: t('Pemulihan versi memori', 'Restore memory revision'),
    SaveWiki: t('Simpan halaman wiki', 'Save wiki page'),
    DeleteWiki: t('Hapus halaman wiki', 'Delete wiki page'),
    RestoreWiki: t('Pemulihan versi wiki', 'Restore wiki revision'),
    PreviewWiki: t('Pratinjau wiki bisnis', 'Business wiki preview'),
    UploadWiki: t('Unggah aset wiki', 'Upload wiki asset'),
    WikiSettings: t('Pengaturan wiki bisnis', 'Business wiki settings'),
    SetupRouter: t('Penyiapan 9router', 'Set up 9router'),
    SetupPreset: t('Penerapan preset node', 'Apply node preset'),
    ImportSetup: t('Pemrosesan profil penyiapan', 'Process setup profile'),
    ToggleCli: t('Perubahan integrasi CLI', 'Change CLI integration'),
    SaveSettings: t('Simpan pengaturan', 'Save settings'),
    TestRouter: t('Uji koneksi 9router', 'Test 9router connection'),
    ClaudeSettings: t('Konfigurasi Claude Code', 'Configure Claude Code'),
    SaveStorage: t('Simpan penyimpanan memori', 'Save memory storage settings'),
    ResolveConflict: t('Penyelesaian konflik memori', 'Resolve memory conflict'),
    TestStorage: t('Uji penyimpanan memori', 'Test memory storage'),
    SaveDelegation: t('Simpan delegasi CLI', 'Save CLI delegation'),
    SaveGit: t('Simpan pengaturan Git', 'Save Git settings'),
    IngestCommits: t('Pemrosesan commit Git', 'Process Git commits'),
    FetchGit: t('Pengambilan data Git', 'Fetch Git changes'),
    RefreshGit: t('Pemeriksaan status Git', 'Check Git status'),
    Environments: t('Pembaruan environment', 'Update environments'),
    RegisterProject: t('Pendaftaran proyek', 'Project registration'),
    SetProjectKey: t('Simpan project key', 'Save project key'),
    MapCode: t('Pemetaan kode proyek', 'Project code mapping'),
    DeleteProject: t('Hapus proyek', 'Delete project'),
    ConfigureIntegrations: t('Konfigurasi integrasi proyek', 'Configure project integrations'),
    QueueIntegrations: t('Permintaan analisis integrasi', 'Request integration analysis'),
    SelectDatabase: t('Pemilihan database proyek', 'Project database selection'),
    RestoreDatabase: t('Pemulihan database proyek', 'Restore project database'),
    SaveNode: t('Simpan konfigurasi node', 'Save node settings'),
    DeleteNode: t('Hapus node', 'Delete node'),
    TestNode: t('Uji model node', 'Test node model'),
    ConfigureGroup: t('Konfigurasi grup node', 'Configure node group'),
    SaveSkillSettings: t('Simpan pengaturan skill', 'Save skill settings'),
    QueueSkill: t('Permintaan impor skill', 'Request skill import'),
    DeleteSkillSource: t('Hapus sumber skill', 'Delete skill source'),
    SuggestSkill: t('Pencarian saran skill', 'Find skill suggestions'),
    CaptureTask: t('Pencatatan tugas', 'Capture task'),
    UpdateTask: t('Pembaruan tugas', 'Update task'),
    SaveTaskSettings: t('Simpan pengaturan tugas', 'Save task settings'),
    QueueAnalysis: t('Permintaan analisis tugas', 'Request task analysis'),
    StartTask: t('Permintaan eksekusi tugas', 'Request task execution')
  };
  const areas = {
    dashboard: t('Dasbor', 'Dashboard'),
    myTasks: t('Tugas Saya', 'My Tasks'),
    project: t('Proyek', 'Project'),
    memory: t('Memori · Short & long memory', 'Memory · Short & long memory'),
    businessMemory: t('Memori · Business memory', 'Memory · Business memory'),
    setup: t('Penyiapan', 'Setup'),
    node: t('Node', 'Node'),
    skill: t('Skill', 'Skill'),
    cli: t('CLI / Desktop AI', 'CLI / Desktop AI'),
    setting: t('Pengaturan', 'Setting')
  };

  const badge = document.getElementById('activityBadge');
  const status = document.getElementById('activityStatus');
  const empty = document.getElementById('activityEmpty');
  const log = document.getElementById('activityLog');
  const running = document.getElementById('activityRunning');
  const recent = document.getElementById('activityRecent');
  const ended = document.getElementById('activityEnded');
  const body = modal.querySelector('.modal-body');
  const retention = 60_000;
  let jobs = new Map();
  let rows = [];
  let state = 'loading';
  let timer;

  function duration(ms) {
    const seconds = Math.floor(Math.max(0, ms) / 1000);
    if (!seconds) return t('<1 dtk', '<1s');
    if (seconds < 60) return isEn ? `${seconds}s` : `${seconds} dtk`;
    const minutes = Math.floor(seconds / 60);
    const rest = String(seconds % 60).padStart(2, '0');
    return isEn ? `${minutes} min ${rest}s` : `${minutes} mnt ${rest} dtk`;
  }

  function syncSummary(count) {
    badge.textContent = count || '';
    badge.hidden = count === 0;
    empty.hidden = state !== 'ready' || count > 0;
    const text = state === 'ready' ? (isEn ? `Running (${count})` : `Berjalan (${count})`)
      : state === 'loading' ? t('Memuat aktivitas…', 'Loading activity…')
      : t('Koneksi terputus. Menyambungkan kembali…', 'Connection lost. Reconnecting…');
    if (status.textContent !== text) status.textContent = text;
  }

  function makeRow(job) {
    const row = document.createElement('li');
    row.className = 'activity-row';
    const name = document.createElement('div');
    name.className = 'activity-name';
    name.textContent = Object.hasOwn(operations, job.operation) ? operations[job.operation] : t('Aktivitas lain', 'Other activity');
    const menus = job.areas.filter(area => Object.hasOwn(areas, area)).map(area => areas[area]);
    if (menus.length) {
      const detail = document.createElement('div');
      detail.className = 'small text-body-secondary';
      detail.textContent = menus.join(' · ');
      name.append(detail);
    }
    const time = document.createElement('div');
    time.className = 'activity-time small';
    row.append(name, time);
    const elapsed = document.createElement('div');
    time.append(elapsed);
    let age;
    if (job.endedAt !== null) {
      elapsed.textContent = duration(job.endedAt - job.startedAt);
      age = document.createElement('div');
      age.className = 'text-body-secondary';
      time.append(age);
    }
    rows.push({ job, row, elapsed, age });
    return row;
  }

  function tick() {
    const now = Date.now();
    // Finished rows are last, with the oldest at the end.
    while (rows.length) {
      const { job, row } = rows[rows.length - 1];
      if (job.endedAt === null || now - job.endedAt < retention) break;
      row.remove();
      jobs.delete(job.id);
      rows.pop();
    }
    for (const { job, elapsed, age } of rows) {
      const text = age ? fmt.relative(job.endedAt) : duration(now - job.startedAt);
      const target = age || elapsed;
      if (target.textContent !== text) target.textContent = text;
    }
    recent.hidden = !ended.firstElementChild;
  }

  function render() {
    const scroll = body.scrollTop;
    const active = [], finished = [];
    for (const job of jobs.values()) (job.endedAt === null ? active : finished).push(job);
    active.sort((a, b) => a.startedAt - b.startedAt || a.id - b.id);
    finished.sort((a, b) => b.endedAt - a.endedAt || a.id - b.id);
    rows = [];
    running.replaceChildren(...active.map(makeRow));
    running.hidden = active.length === 0;
    ended.replaceChildren(...finished.map(makeRow));
    tick();
    body.scrollTop = scroll;
  }

  function update(data) {
    jobs = new Map(data.map(job => [job.id, {
      ...job, startedAt: toDate(job.startedAt), endedAt: toDate(job.endedAt)
    }]));
    state = 'ready';
    let count = 0;
    for (const job of jobs.values()) if (job.endedAt === null) count++;
    syncSummary(count);
    if (timer !== undefined) render();
  }

  function flashLog(visible) {
    log.hidden = !visible;
  }

  function reset() {
    jobs.clear();
    state = 'disconnected';
    flashLog(false);
    syncSummary(0);
    if (timer !== undefined) render();
  }

  modal.addEventListener('shown.bs.modal', () => {
    render();
    timer = setInterval(tick, 1000);
  });
  modal.addEventListener('hidden.bs.modal', () => {
    clearInterval(timer);
    timer = undefined;
  });
  ait.activityPanel = { update, reset, flashLog };
})();
