(() => {
  'use strict';
  const { api, t, isEn, toast, escapeHtml } = window.AIThread;
  const el = id => document.getElementById(id);
  const panel = el('executorRouting');
  const mode = el('routingMode');
  const project = el('routingProject');
  const evidence = el('routingEvidence');
  const endpoint = '/api/nodes/executor-routing';
  const labels = {
    frontend: t('Antarmuka', 'Frontend'), backend: 'Backend', sql: 'SQL', tests: t('Tes', 'Tests'), other: t('Lainnya', 'Other')
  };
  const checks = {
    review: t('review', 'review'), build: 'build', 'build+review': 'build + review',
    target: t('unit test tertarget', 'targeted unit test'), app: t('uji aplikasi', 'app test')
  };
  const reasons = {
    single: t('Perlu dua Executor aktif', 'Two active executors needed'),
    duplicate: t('Model aktif harus berbeda', 'Active models must differ'),
    sparse: t('Sampel sebanding belum cukup', 'Too few comparable samples'),
    unknown: t('Jenis tugas belum dapat dibandingkan', 'Task kind not comparable'),
    uncertain: t('Keunggulan belum meyakinkan', 'Uncertain advantage'),
    conflict: t('Hasil pemeriksaan berbeda pendapat', 'Conflicting checks'),
    health: t('Model belum siap', 'Model not ready'), full: t('Slot penuh', 'No free slots'),
    profile: t('Lihat profil tugas', 'See task profiles'),
    corrections: t('Lebih sering dikoreksi', 'More corrections'), rollback: t('Lebih sering dibatalkan', 'More rollbacks'),
    backup: t('Cadangan di luar kumpulan aktif', 'Backup outside active pool')
  };
  let savedMode;
  let busy = false;

  function controls(loading) {
    busy = loading;
    mode.disabled = loading || !savedMode;
    el('routingSave').disabled = mode.disabled || mode.value === savedMode;
    el('routingRefresh').disabled = loading;
    project.disabled = loading || !project.value;
  }

  function modelRows(kind) {
    const winner = kind.models.find(m => m.nodeId === kind.recommendedNodeId);
    const reason = reasons[winner?.unavailable ?? kind.reason];
    const recommendation = winner ? `<strong>${escapeHtml(winner.model)}</strong>
      <button type="button" class="btn btn-link btn-sm p-0" data-routing-edit="${escapeHtml(winner.nodeId)}">${t('Edit prioritas', 'Edit priority')}</button>` : '';
    const action = reason ? `${t('Kapasitas', 'Capacity')}: ${reason}`
      : kind.reason === 'fewerCorrections' ? t('Lebih sedikit koreksi', 'Fewer corrections')
      : kind.reason === 'tokens' ? t('Lebih hemat token', 'Lower token use')
      : kind.reason === 'finishEstimate' ? t('Estimasi lebih cepat', 'Faster estimate') : t('Unggul pada pemeriksaan pertama', 'First-pass advantage');
    const profile = kind.profile;
    const heading = profile ? `${escapeHtml(profile.language)} · ${escapeHtml(profile.stack)}<br>${profile.action === 'create' ? t('Buat', 'Create') : t('Ubah', 'Edit')} · ${profile.complexity === 'simple' ? t('ringan', 'simple') : profile.complexity === 'complex' ? t('kompleks', 'complex') : t('standar', 'standard')}` : labels[kind.kind];
    return kind.models.map((m, i) => `<tr>
      ${i === 0 ? `<th scope="rowgroup" rowspan="${kind.models.length}">${heading}</th>` : ''}
      <td class="text-break">${escapeHtml(m.model)}<div class="text-secondary">${escapeHtml(m.name)} ${reasons[m.unavailable] ?? ''}</div>
        ${profile ? `<div>${t('Thread', 'Threads')}: ${m.threads} · ${t('Koreksi', 'Corrections')}: ${m.corrected} · Rollback: ${m.rolledBack}</div>
        <div>${t('Lolos berbobot', 'Weighted pass rate')}: ${m.weightedPassRate == null ? '—' : Math.round(m.weightedPassRate * 100) + '%'} · ${t('Rata-rata', 'Mean')}: ${m.meanTokens ?? '—'} token · ${window.AIThread.fmt.ms(m.meanDurationMs)}</div>` : ''}</td>
      <td>${m.passed} / ${m.checked}</td><td>${m.unchecked}</td>
      <td>${m.compared ? `${m.comparedPassed} / ${m.compared} (${Math.round(100 * m.comparedPassed / m.compared)}%)` : '—'}
          <div class="text-secondary">${m.compared ? checks[kind.check] ?? '' : ''}</div></td>
      ${i === 0 ? `<td rowspan="${kind.models.length}">${recommendation}<div class="text-secondary">${action}</div></td>` : ''}
    </tr>`).join('');
  }

  function render(report) {
    const { days, historyLimit, minimumSamples, advantagePoints, snapshot } = report;
    if (!report.projectId) {
      evidence.textContent = t('Belum ada proyek.', 'No projects yet.');
      return;
    }
    if (!snapshot.kinds.some(k => k.models.length)) {
      evidence.textContent = t('Aktifkan node Executor untuk melihat riwayatnya.', 'Enable an executor to see its history.');
      return;
    }
    const policy = isEn
      ? `Up to ${historyLimit} completed threads from the last ${days} days, for this project and current executor configuration. At least ${minimumSamples} comparable threads per active model, a lead of ${advantagePoints} percentage points or more and non-overlapping 90% Wilson intervals.`
      : `Maksimal ${historyLimit} thread selesai dalam ${days} hari terakhir untuk proyek ini dan konfigurasi Executor saat ini. Minimal ${minimumSamples} thread sebanding per model aktif, unggul setidaknya ${advantagePoints} poin persentase dan interval Wilson 90% tidak bertumpuk.`;
    evidence.innerHTML = `<p class="text-secondary">${policy}</p>
      <div class="table-responsive"><table class="table table-sm align-middle">
        <thead><tr><th>${t('Jenis', 'Kind')}</th><th>${t('Model yang menjawab', 'Answering model')}</th>
          <th>${t('Lolos pertama / diperiksa', 'First pass / checked')}</th><th>${t('Tak dinilai', 'Unscored')}</th>
          <th>${t('Lolos / thread sebanding', 'Passed / comparable threads')}</th><th>${t('Saran & ketersediaan saat dimuat', 'Advice & availability at load')}</th></tr></thead>
        ${snapshot.kinds.map(k => `<tbody>${modelRows(k)}${(k.profiles || []).map(modelRows).join('')}</tbody>`).join('')}
      </table></div>
      <p class="text-secondary mb-1">${t('Dua kolom pertama setelah model menghitung tugas. Perbandingan memakai satu hasil per thread untuk jenis, model, dan pemeriksaan yang sama. Tabel menampilkan kelompok dengan dukungan terluas. Persetujuan bersama bukan bukti per file. Tugas tanpa pemeriksaan yang jelas atau dengan koreksi tidak diberi nilai. Riwayat ini bukan eksperimen terkontrol.', 'The first two columns after the model count tasks. Comparisons use one result per thread for the same kind, model and checks. The table shows the best-supported group. Joint approval is not per-file evidence. Unclear checks and corrected answers are not scored. History is not a controlled experiment.')}</p>
      <p class="text-secondary mb-0">${t('Jika memakai grup, ubah prioritas di editor grup. Angka lebih kecil menang jika slot kosong sama. Hanya mode Adaptif yang mengikuti saran secara otomatis. Periksa log aktivitas thread untuk keputusan saat tugas dimulai.', 'When using a group, change priorities in the group editor. Lower numbers win when free slots tie. Only Adaptive follows advice automatically. See thread activity for decisions at dispatch.')}</p>`;
  }

  async function load() {
    if (busy) return;
    controls(true);
    evidence.textContent = t('Memuat riwayat…', 'Loading history…');
    try {
      const report = await api.get(endpoint + (project.value ? `?projectId=${encodeURIComponent(project.value)}` : ''));
      if (!savedMode || mode.value === savedMode) mode.value = report.snapshot.mode;
      savedMode = report.snapshot.mode;
      project.replaceChildren(...report.projects.map(p => new Option(p.name, p.id, false, p.id === report.projectId)));
      render(report);
    } catch (error) {
      evidence.textContent = error.message;
    } finally {
      controls(false);
    }
  }

  el('routingForm').addEventListener('submit', async event => {
    event.preventDefault();
    if (busy || mode.value === savedMode) return;
    controls(true);
    try {
      savedMode = await api.put(endpoint, { mode: mode.value });
      toast(t('Mode pemilihan Executor disimpan.', 'Executor routing mode saved.'));
    } catch (error) {
      toast(error.message, 'error');
    } finally {
      controls(false);
    }
  });
  mode.addEventListener('change', () => controls(false));
  project.addEventListener('change', load);
  el('routingRefresh').addEventListener('click', load);
  panel.addEventListener('toggle', () => { if (panel.open) load(); });
  document.addEventListener('nodes:loaded', () => { if (panel.open) load(); });
  evidence.addEventListener('click', event => {
    const id = event.target.closest('[data-routing-edit]')?.dataset.routingEdit;
    if (!id) return;
    const edit = document.querySelector(`.node-columns [data-edit="${id}"]`);
    if (edit) edit.click();
    else toast(t('Daftar node berubah. Muat ulang halaman.', 'The node list changed. Reload the page.'), 'error');
  });
})();
