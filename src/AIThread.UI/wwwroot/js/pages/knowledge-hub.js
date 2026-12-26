// Shared by Setup (project picker) and Project detail (fixed project).
(() => {
  'use strict';
  const { api, toast, recoveryError, escapeHtml: esc, fmt, t, isEn, debounce } = window.AIThread;
  const el = id => document.getElementById(id);
  const picker = el('hubProject');
  const controls = el('hubControls');
  const context = el('hubContext');
  const report = el('hubReport');
  const options = { cursor: el('hubCursor'), claude: el('hubClaude'), codex: el('hubCodex'), files: el('hubFiles'), notifications: el('hubNotifications') };
  const clients = { cursor: 'Cursor', claude: 'Claude Desktop', codex: 'Codex Desktop' };
  let projectId = '';
  let state = null;
  let revision = 0;
  let busy = false;
  let refreshPending = false;
  const path = () => `/api/hub/${projectId}`;

  function message(id, text) {
    el(id).textContent = text;
    el(id).hidden = !text;
  }

  function badge(text, active = false) {
    el('hubState').textContent = text;
    el('hubState').className = `badge text-bg-${active ? 'success' : 'secondary'}`;
  }

  function clearContext() {
    context.value = '';
    el('hubCopy').disabled = true;
  }

  function clearManual() {
    clearContext();
    el('hubQuery').value = '';
    report.value = '';
    el('hubManual').open = false;
  }

  function selectProject(id) {
    if (id && id === projectId) return;
    ++revision;
    projectId = id;
    state = null;
    controls.hidden = controls.disabled = true;
    clearManual();
    message('hubError', '');
    message('hubWarnings', '');
    badge(id ? t('Memuat…', 'Loading…') : t('Pilih project', 'Choose project'));
    if (id) refresh();
  }

  function setProjects(projects) {
    const label = projects.length ? t('Pilih project…', 'Choose project…') : t('Daftarkan folder untuk memulai', 'Register a folder to start');
    picker.replaceChildren(new Option(label, ''), ...projects.map(p => new Option(`${p.name} · ${p.rootPath}`, p.id)));
    // Never move consent to another project automatically when the selected one disappears.
    picker.value = projects.some(p => p.id === projectId) ? projectId : !projectId && projects.length === 1 ? projects[0].id : '';
    picker.disabled = busy || !projects.length;
    selectProject(picker.value);
  }

  function projectsFailed(error) {
    selectProject('');
    picker.replaceChildren();
    picker.disabled = true;
    message('hubError', recoveryError(error, t('Daftar Knowledge Hub tidak dapat dimuat.', 'Knowledge Hub projects could not be loaded.'), t('Periksa koneksi, lalu coba lagi.', 'Check the connection, then try again.')));
  }

  function filesHtml(files) {
    return files.length ? `<ul class="hub-files mono mb-1">${files.map(file => `<li>${esc(file)}</li>`).join('')}</ul>` : '';
  }

  function changeHtml(change) {
    return `<article class="hub-item">
      <div class="text-secondary">${fmt.dateTime(change.createdAt)}</div>
      ${filesHtml(change.files)}
      ${change.commit ? `<div>Commit: <code>${esc(change.commit)}</code></div>` : ''}
      <div>changeId: <code>${esc(change.id)}</code></div>
    </article>`;
  }

  const destination = item => item.business ? t('Wiki bisnis', 'Business wiki') : t('Memory project', 'Project memory');

  function reportHtml(item) {
    const fileProof = item.codeVerified ? t('Perubahan file terverifikasi', 'File changes verified') : t('Perubahan file belum terverifikasi', 'File changes unverified');
    const commitProof = item.committed ? t('Commit terverifikasi', 'Commit verified') : t('Tanpa bukti commit', 'No commit evidence');
    const tests = item.testVerified ? t('Test terverifikasi', 'Verified tests') : t('Test dilaporkan, belum terverifikasi', 'Self-reported tests, unverified');
    return `<article class="hub-item">
      <div class="d-flex flex-wrap align-items-baseline gap-2">
        <strong>${esc(item.module)}</strong><span class="badge text-bg-primary">${destination(item)}</span>
        <span class="text-secondary">${t('Sumber', 'Source')}: ${esc(item.source)} · ${fmt.dateTime(item.createdAt)}</span>
      </div>
      <p class="hub-text my-2">${esc(item.summary)}</p>
      ${item.keywords.length ? `<div>${t('Kata kunci', 'Keywords')}: ${esc(item.keywords.join(', '))}</div>` : ''}
      ${filesHtml(item.files)}
      ${item.changeId ? `<div>changeId: <code>${esc(item.changeId)}</code></div>` : ''}
      <div>${fileProof} · ${commitProof}${item.commit ? `: <code>${esc(item.commit)}</code>` : ''}</div>
      <div class="hub-text ${item.testVerified ? 'text-success-emphasis' : 'text-secondary'}">${item.tests || item.testVerified ? `${tests}: ${esc(item.tests)}` : t('Tidak ada laporan test.', 'No tests reported.')}</div>
      <div class="d-flex flex-wrap gap-2 mt-2">
        <button class="btn btn-sm btn-outline-success" type="button" data-hub-approve="${esc(item.id)}">${t('Setujui', 'Approve')} · ${destination(item)}</button>
        <button class="btn btn-sm btn-outline-danger" type="button" data-hub-reject="${esc(item.id)}">${t('Tolak', 'Reject')}</button>
      </div>
    </article>`;
  }

  function render(next, resetOptions = false) {
    // Preserve unsaved checkbox edits when a desktop report arrives.
    for (const [key, box] of Object.entries(options)) {
      if (resetOptions || state?.enabled !== next.enabled || box.checked === state[key]) box.checked = next[key];
    }
    state = next;
    controls.hidden = false;
    controls.disabled = busy;
    badge(next.enabled ? t('Aktif', 'Enabled') : t('Nonaktif', 'Disabled'), next.enabled);
    message('hubWarnings', next.warnings.join('\n'));
    el('hubActivity').textContent = next.lastActivity ? `${fmt.dateTime(next.lastActivityAt)} · ${next.lastActivity}` : '';
    el('hubSave').textContent = next.enabled ? t('Simpan pilihan', 'Save options') : t('Setuju & aktifkan Hub', 'Agree & enable Hub');
    el('hubWorkspace').hidden = el('hubDisable').hidden = !next.enabled;
    const links = Object.entries(clients).filter(([key]) => next[key]).map(([key, name]) =>
      `${name}: ${next[`${key}Linked`] ? t('MCP terkonfigurasi', 'MCP configured') : t('Belum terhubung', 'Not linked')}`);
    if (next.files) links.push(next.filesReady ? t('Pertukaran file siap', 'File exchange ready') : t('Pertukaran file tertahan', 'File exchange blocked'));
    message('hubLinks', links.join(' · '));
    el('hubFileHelp').hidden = !next.filesReady;
    if (!next.enabled) clearManual();
    const pending = next.reports.filter(item => item.status === 'Pending');
    el('hubReportCount').textContent = fmt.number(pending.length);
    el('hubChangeCount').textContent = fmt.number(next.changes.length);
    el('hubReports').innerHTML = pending.length ? pending.map(reportHtml).join('') : t('Tidak ada laporan menunggu.', 'No reports pending.');
    el('hubChanges').innerHTML = next.changes.length ? next.changes.map(changeHtml).join('') : t('Tidak ada perubahan menunggu.', 'No changes pending.');
  }

  async function refresh() {
    if (!projectId) return;
    if (busy) {
      refreshPending = true;
      return;
    }
    const request = ++revision;
    try {
      const next = await api.get(path());
      if (request !== revision) return;
      message('hubError', '');
      render(next);
    } catch (error) {
      if (request !== revision) return;
      if (!state) badge(t('Gagal memuat', 'Load failed'));
      message('hubError', recoveryError(error, t('Knowledge Hub tidak dapat dimuat.', 'Knowledge Hub could not be loaded.'), t('Periksa koneksi, lalu tekan Muat ulang.', 'Check the connection, then press Refresh.')));
    }
  }

  // Serialize mutations and context reads; invalidate older state reads.
  async function run(action) {
    if (busy || !state) return;
    const request = ++revision;
    busy = controls.disabled = el('hubRefresh').disabled = true;
    if (picker) picker.disabled = el('hubBrowse').disabled = true;
    message('hubError', '');
    try {
      const result = await action(path());
      if (request === revision && result) render(result.state, result.resetOptions);
    } catch (error) {
      if (request === revision) {
        const detail = recoveryError(error, t('Perubahan Knowledge Hub tidak tersimpan.', 'Knowledge Hub changes were not saved.'), t('Periksa koneksi, lalu coba lagi.', 'Check the connection, then try again.'));
        message('hubError', detail);
        toast(detail, 'error');
      }
    } finally {
      busy = el('hubRefresh').disabled = false;
      controls.disabled = !state;
      if (picker) {
        el('hubBrowse').disabled = false;
        picker.disabled = picker.options.length < 2;
      }
      if (refreshPending) {
        refreshPending = false;
        refresh();
      }
    }
  }

  function configure(disable) {
    run(async url => {
      const values = Object.fromEntries(Object.entries(options).map(([key, box]) => [key, box.checked]));
      const next = disable ? await api.del(url) : await api.put(url, values);
      document.dispatchEvent(new Event('aithread:hub-changed'));
      toast(t('Pengaturan Hub tersimpan. Mulai ulang klien yang terpengaruh.', 'Hub settings saved. Restart affected clients.'), next.warnings.length ? 'warning' : 'success');
      return { state: next, resetOptions: true };
    });
  }

  el('hubTest').addEventListener('click', () => run(async url => {
    const result = await api.post(`${url}/test`, Object.fromEntries(Object.entries(options).map(([key, box]) => [key, box.checked])));
    toast(result.success ? t('Koneksi siap.', 'Connection ready.') : result.warnings.join(' '), result.success ? 'success' : 'warning');
  }));
  el('hubPreview').addEventListener('click', () => run(async url => {
    const result = await api.post(`${url}/preview`, Object.fromEntries(Object.entries(options).map(([key, box]) => [key, box.checked])));
    const target = el('hubPreviewResult');
    target.innerHTML = `<strong>${t('Perubahan yang akan dipakai', 'Changes to apply')}</strong><br>${t('File', 'Files')}: ${result.files.length ? result.files.map(esc).join(', ') : t('Tidak ada file', 'No files')}<br>${t('Pengaturan', 'Settings')}: ${result.settings.length ? result.settings.map(esc).join(', ') : t('Tidak ada pengaturan', 'No settings')}<br>${t('Cadangan lokal', 'Local backup')}: ${result.backupAvailable ? t('tersedia', 'available') : t('belum ada', 'not found')}`;
    target.hidden = false;
  }));
  el('hubSave').addEventListener('click', () => configure(false));
  el('hubDisable').addEventListener('click', () => configure(true));
  el('hubRefresh').addEventListener('click', () => {
    if (picker && !projectId) document.dispatchEvent(new Event('aithread:hub-reload-projects'));
    else refresh();
  });
  el('hubReports').addEventListener('click', event => {
    const button = event.target.closest('button');
    if (!button || busy) return;
    const { hubApprove, hubReject } = button.dataset;
    const item = state.reports.find(r => r.id === (hubApprove || hubReject));
    const action = hubApprove ? 'approve' : 'reject';
    const question = hubApprove ? t('Simpan laporan ke', 'Save report to') : t('Tolak laporan untuk', 'Reject report for');
    if (!confirm(`${question} ${destination(item)} · ${state.projectName} · ${item.module}?`)) return;
    run(async url => {
      const next = await api.post(`${url}/reports/${item.id}/${action}`);
      toast(hubApprove ? t('Laporan disetujui.', 'Report approved.') : t('Laporan ditolak.', 'Report rejected.'));
      return { state: next };
    });
  });

  el('hubQuery').addEventListener('input', clearContext);
  el('hubLoadContext').addEventListener('click', () => run(async url => {
    clearContext();
    const query = new URLSearchParams({ query: el('hubQuery').value.trim() });
    const text = await api.get(`${url}/context?${query}`);
    if (url !== path()) return;
    context.value = text;
    el('hubCopy').disabled = !text;
  }));
  el('hubCopy').addEventListener('click', async () => {
    const text = context.value;
    el('hubCopy').disabled = true;
    try {
      await navigator.clipboard.writeText(text);
      toast(t('Konteks disalin.', 'Context copied.'));
    } catch {
      if (text !== context.value) return;
      context.focus();
      context.select();
      toast(t('Salin teks terpilih secara manual.', 'Copy the selected text manually.'), 'warning');
    } finally {
      if (text === context.value) el('hubCopy').disabled = !context.value;
    }
  });
  el('hubSubmit').addEventListener('click', () => run(async url => {
    let body;
    try {
      body = JSON.parse(report.value);
    } catch {
      throw new Error(t('Tempel satu objek JSON yang valid.', 'Paste one valid JSON object.'));
    }
    if (typeof body?.module !== 'string' || !body.module.trim() || typeof body.summary !== 'string' || !body.summary.trim())
      throw new Error(t('Isi module dan summary pada laporan JSON.', 'Provide module and summary in the JSON report.'));
    await api.post(`${url}/reports`, body);
    if (url !== path()) return;
    report.value = '';
    toast(t('Laporan dikirim untuk ditinjau.', 'Report submitted for review.'));
    refreshPending = true;
  }));

  const reload = debounce(refresh, 300);
  document.addEventListener('aithread:hub-notice', event => {
    if (event.detail.projectId === projectId) reload();
  });
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden && projectId) reload();
  });
  if (picker) {
    window.AIThread.knowledgeHub = { setProjects, projectsFailed };
    picker.addEventListener('change', () => selectProject(picker.value));
  } else selectProject(window.projectId);
})();
