(() => {
  'use strict';
  const { api, fmt, t, escapeHtml: esc } = window.AIThread;
  const el = id => document.getElementById('workflow' + id);
  const base = '/api/nodes/benchmark';
  const thread = el('Thread'), first = el('A'), second = el('B'), live = el('Live'), mode = el('Mode');
  const consent = el('Consent'), confirm = el('Confirm'), ceiling = el('Ceiling');
  const reasons = {
    observe: t('Hanya mencatat hasil.', 'Recording outcomes only.'),
    pressure: t('Kurangi slot karena antrean atau pembatasan model.', 'Reduce slots due to queues or model throttling.'),
    sparse: t('Perlu enam eksekusi untuk menilai beban.', 'Six runs are needed to assess load.'),
    recover: t('Pemeriksaan stabil. Tambah satu slot.', 'Checks are stable. Add one slot.'),
    corrections: t('Koreksi sering terjadi. Tinjau profil Executor.', 'Frequent corrections. Review executor profiles.'),
    stable: t('Tidak perlu mengubah batas.', 'No limit change needed.'),
    regression: t('Kembalikan batas sebelumnya karena tingkat kelulusan turun.', 'Restore the previous limit after a drop in pass rate.'),
    manual: t('Diatur pengguna', 'User setting'), undo: t('Dibatalkan pengguna', 'Undone by user')
  };
  const decisions = {
    transform: t('Transformasi lokal', 'Local transformation'), composite: t('Gabungan', 'Composite'),
    skipped: t('Dilewati', 'Skipped'), fallback: t('Cadangan', 'Fallback'), advantage: t('Kualitas', 'Quality'),
    tokens: t('Hemat token', 'Token savings'), finishEstimate: t('Estimasi waktu', 'Time estimate'),
    fewerCorrections: t('Lebih sedikit koreksi', 'Fewer corrections'), single: t('Satu node', 'Single node'),
    delete: t('Hapus', 'Delete'), move: t('Pindah', 'Move'), extract: t('Ekstrak', 'Extract'),
    edit: t('Ubah', 'Edit'), create: t('Buat', 'Create')
  };
  const decision = s => decisions[s.decision] ?? t('Kapasitas', 'Capacity');
  const status = s => s === 'Succeeded' ? t('Berhasil', 'Succeeded') : s === 'Skipped' ? t('Dilewati', 'Skipped') : t('Gagal', 'Failed');
  let generation = 0;
  function reset() {
    generation++;
    consent.checked = false;
    el('Replay').replaceChildren();
    el('LiveResult').replaceChildren();
  }
  function options(nodes) {
    const eligible = nodes.filter(n => n.isActive && n.role === 'Executor' && !/^cli:/i.test(n.model));
    for (const select of [first, second]) select.replaceChildren(...eligible.map(n => new Option(`${n.name} · ${n.model}`, n.id)));
    second.selectedIndex = eligible.findIndex(n => n.model !== eligible[0].model);
    live.hidden = second.selectedIndex < 0;
    if (live.hidden) el('LiveResult').textContent = t('Perlu dua model Executor non-CLI aktif yang berbeda.', 'Two distinct active non-CLI executor models are required.');
  }
  document.addEventListener('benchmark:loaded', event => {
    reset();
    const runs = event.detail.threads.filter(r => r.measurement?.tasks !== 0);
    thread.replaceChildren(...runs.map(r => new Option(`${r.threadId.slice(0, 8)} · ${fmt.dateTime(r.completedAt)} · ${r.model}`, r.threadId)));
    el('NoRuns').hidden = runs.length > 0;
    el('Inputs').disabled = !runs.length;
    options(event.detail.nodes);
    if (el('Policy').open) policy('get');
  });
  thread.addEventListener('change', reset);
  document.getElementById('benchmarkModal').addEventListener('hidden.bs.modal', () => { consent.checked = confirm.checked = false; });
  for (const select of [first, second]) select.addEventListener('change', () => { consent.checked = false; el('LiveResult').replaceChildren(); });

  el('Simulation').addEventListener('submit', async event => {
    event.preventDefault();
    const target = el('Replay'), attempt = ++generation;
    target.textContent = t('Menyusun ulang jadwal…', 'Reconstructing the schedule…');
    try {
      const r = await api.get(`${base}/replay/${encodeURIComponent(thread.value)}?slots=${el('Slots').valueAsNumber}`);
      if (attempt !== generation) return;
      const rows = r.steps.map(s => `<tr><th>${esc(s.key)}</th><td>${esc(s.requires.join(', ') || '—')}</td><td>${esc(s.model || '—')} · ${esc(decision(s))}</td>
        <td>${status(s.status)}</td><td>${fmt.ms(s.startMs)}</td><td>${fmt.ms(s.endMs - s.startMs)}</td>
        ${r.legacy ? '' : `<td>${fmt.ms(s.startMs - s.readyMs)}</td><td>${fmt.ms(s.nodeWaitMs)}</td><td>${fmt.ms(s.backendWaitMs)}</td><td>${fmt.ms(s.generationMs)}</td><td>${fmt.ms(s.applyMs)}</td>`}</tr>`).join('');
      target.innerHTML = `<strong>${t('Terekam', 'Recorded')}: ${fmt.ms(r.recordedMs)} · ${t('Simulasi', 'Simulation')} (${r.slots}): ${fmt.ms(r.simulatedMs)}</strong>
        ${r.verificationMs == null ? '' : ` · ${t('Verifikasi terpisah', 'Separate verification')}: ${fmt.ms(r.verificationMs)}`}
        ${r.legacy ? `<p>${t('Rekaman lama: urutan dan dependensi direkonstruksi dari tugas tersimpan. Antrean tidak tersedia.', 'Legacy run: order and dependencies reconstructed from saved tasks. Queue times unavailable.')}</p>` : ''}
        <div class="table-responsive"><table class="table table-sm text-nowrap"><thead><tr><th>${t('Tugas', 'Task')}</th><th>${t('Prasyarat', 'Requires')}</th><th>Executor</th><th>Status</th><th>${t('Mulai', 'Start')}</th><th>${t('Durasi', 'Duration')}</th>
        ${r.legacy ? '' : `<th>${t('Tunggu slot', 'Slot wait')}</th><th>${t('Antrean node', 'Node queue')}</th><th>${t('Antrean CLI', 'CLI queue')}</th><th>${t('Model', 'Model')}</th><th>${t('Penerapan', 'Apply')}</th>`}</tr></thead><tbody>${rows}</tbody></table></div>`;
    } catch (error) { if (attempt === generation) target.textContent = error.message; }
  });

  live.addEventListener('submit', async event => {
    event.preventDefault();
    const target = el('LiveResult');
    if (first.value === second.value) { target.textContent = t('Pilih dua node berbeda.', 'Choose two different nodes.'); return; }
    const input = { threadId: thread.value, firstNodeId: first.value, secondNodeId: second.value, consent: consent.checked, maxTasks: 1 };
    consent.checked = false;
    const controls = [thread, ...live.elements];
    controls.forEach(e => e.disabled = true);
    target.textContent = t('Membandingkan dua model…', 'Comparing two models…');
    try {
      const report = await api.post(`${base}/compare-live`, input);
      target.innerHTML = report.nodes.map(n => `<div>${esc(n.model)} · ${t('Edit dapat diterapkan', 'Applicable edits')}: ${n.applicable}/${report.tasks} · ${t('Galat', 'Errors')}: ${n.errors} · ${fmt.ms(n.elapsedMs)} · ${fmt.number(n.tokens)} token</div>`).join('');
    } catch (error) { target.textContent = error.message; }
    finally { controls.forEach(e => e.disabled = false); }
  });

  function confirmMode() {
    confirm.checked = false;
    confirm.required = mode.value === 'auto';
    confirm.parentElement.hidden = !confirm.required;
  }
  mode.addEventListener('change', confirmMode);
  const policyName = p => [...mode.options].find(o => o.value === p.mode)?.text ?? '—';
  let busy = false;
  async function policy(action) {
    if (busy) return;
    busy = true;
    const target = el('Advice'), controls = el('PolicyForm').querySelector('fieldset');
    controls.disabled = true;
    try {
      const url = `${base}/optimizer`;
      const report = action === 'get' ? await api.get(url) : action === 'undo' ? await api.post(url + '/undo')
        : await api.put(url, { mode: mode.value, ceiling: ceiling.valueAsNumber, confirm: confirm.checked });
      mode.value = report.policy.mode;
      ceiling.max = report.maximum;
      ceiling.value = Math.min(report.policy.ceiling, report.maximum);
      confirmMode();
      el('Undo').disabled = !report.history.length || report.history[0].reason === 'undo';
      target.textContent = `${t('Slot efektif', 'Effective slots')}: ${report.effectiveLimit}/${report.maximum} · ${t('Sampel', 'Samples')}: ${report.samples} · ${t('Antrean panjang atau pembatasan', 'Long queues or throttling')}: ${report.pressureRuns} · ${t('Lolos pertama', 'First pass')}: ${report.passed}/${report.checked} · ${t('Koreksi', 'Corrections')}: ${report.corrected}. ${reasons[report.reason]} ${report.suggestedLimit == null ? '' : `(${report.suggestedLimit})`}`;
      el('History').innerHTML = report.history.length ? `<details><summary>${t('Riwayat kebijakan', 'Policy history')}</summary><ol>${report.history.map(h => `<li>${fmt.dateTime(h.at)} · ${esc(policyName(h.before))} (${h.previousLimit ?? '—'}) → ${esc(policyName(h.after))} (${h.limit ?? '—'}) · ${esc(reasons[h.reason])} · ${h.samples} ${t('sampel', 'samples')}</li>`).join('')}</ol></details>` : '';
    } catch (error) { target.textContent = error.message; }
    finally { busy = false; controls.disabled = !ceiling.value; }
  }
  el('Policy').addEventListener('toggle', () => { if (el('Policy').open) policy('get'); });
  el('PolicyForm').addEventListener('submit', event => { event.preventDefault(); policy('save'); });
  el('Undo').addEventListener('click', () => policy('undo'));
})();
