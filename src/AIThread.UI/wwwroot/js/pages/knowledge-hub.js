// Machine-wide Hub settings and selected-project activity.
(() => {
  'use strict';
  const { api, toast, recoveryError, escapeHtml: esc, fmt, t, debounce } = window.AIThread;
  const el = id => document.getElementById(id);
  const picker = el('hubProject');
  const controls = el('hubControls');
  const settings = el('hubSettings');
  const settingsPath = '/api/hub/settings';
  const initialUrl = new URL(location.href);
  let initialProject = initialUrl.searchParams.get('projectId')?.toLowerCase();
  let settingsState = null;
  let settingsRevision = 0;
  let projectsRevision = 0;
  const context = el('hubContext');
  const report = el('hubReport');
  const options = { files: el('hubFiles'), notifications: el('hubNotifications'), autoRefresh: el('hubAutoRefresh') };
  let clients = [];
  const inbox = el('hubInboxItems');
  const budgets = { desktopBudgetTokens: el('hubDesktopBudget'), fileBudgetChars: el('hubFileBudget') };
  for (const input of [...Object.values(options), ...Object.values(budgets)]) input.addEventListener('input', clearResults);
  let projectId = '';
  let state = null;
  let revision = 0;
  let busy = false;
  let refreshPending = false;
  const path = (id = projectId) => `/api/hub/${id}`;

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
    if (id === projectId) return;
    ++revision;
    projectId = id;
    state = null;
    clearResults();
    controls.hidden = controls.disabled = true;
    clearManual();
    message('hubError', '');
    message('hubWarnings', '');
    el('hubProjectLoading').hidden = !id;
    if (id) refresh();
  }

  function updateControls() {
    settings.disabled = busy || !settingsState;
    controls.disabled = busy || !state;
    el('hubTest').disabled = el('hubPreview').disabled = !settingsState;
    el('hubRefresh').disabled = el('hubBrowse').disabled = inbox.disabled = busy;
    picker.disabled = busy || picker.options.length < 2;
  }

  async function loadProjects() {
    const request = ++projectsRevision;
    try {
      const projects = await api.get('/api/projects');
      if (request !== projectsRevision) return;
      const label = projects.length ? t('Pilih proyek…', 'Choose project…') : t('Daftarkan folder untuk memulai', 'Register a folder to start');
      const requested = projectId || initialProject;
      const selected = projects.find(p => p.id.toLowerCase() === requested?.toLowerCase())?.id;
      picker.replaceChildren(new Option(label, ''), ...projects.map(p => new Option(`${p.name} · ${p.rootPath}`, p.id)));
      picker.value = selected || (!requested && projects.length === 1 ? projects[0].id : '');
      initialProject = null;
      if (!selected && requested) initialChange = '';
      updateControls();
      if (picker.value && picker.value === projectId) refresh();
      else selectProject(picker.value);
      message('hubProjectListError', !selected && requested ? t('Proyek yang diminta tidak ada dalam daftar proyek terdaftar.', 'The requested project is not in the registered project list.') : '');
    } catch (error) {
      if (request !== projectsRevision) return;
      message('hubProjectListError', recoveryError(error, t('Daftar Knowledge Hub tidak dapat dimuat.', 'Knowledge Hub projects could not be loaded.'), t('Periksa koneksi, lalu tekan Muat ulang.', 'Check the connection, then press Refresh.')));
    }
  }

  function renderSettings(next, reset = false) {
    for (const [key, box] of Object.entries(options)) {
      if (reset || !settingsState || box.checked === settingsState.options[key]) box.checked = next.options[key];
    }
    for (const [key, input] of Object.entries(budgets)) {
      if (reset || !settingsState || input.valueAsNumber === settingsState.options[key]) input.value = next.options[key];
    }
    settingsState = next;
    badge(next.enabled ? t('Aktif', 'Enabled') : next.legacyEnabled ? t('Koneksi lama aktif', 'Legacy connections active') : t('Nonaktif', 'Disabled'), next.enabled);
    el('hubLegacy').hidden = !next.legacyEnabled;
    el('hubDisable').hidden = !(next.enabled || next.legacyEnabled);
    el('hubSave').disabled = next.legacyEnabled;
    el('hubSave').textContent = next.enabled ? t('Simpan pengaturan Hub', 'Save Hub settings') : t('Aktifkan mode manual', 'Enable manual mode');
    updateControls();
  }

  async function loadSettings() {
    const request = ++settingsRevision;
    try {
      const [next, choices] = await Promise.all([api.get(settingsPath), api.get('/api/hub/clients')]);
      if (request !== settingsRevision) return;
      clients = choices;
      renderSettings(next);
      if (state) render(state);
      message('hubSettingsError', '');
    } catch (error) {
      if (request !== settingsRevision) return;
      if (!settingsState) badge(t('Gagal memuat', 'Load failed'));
      message('hubSettingsError', recoveryError(error, t('Pengaturan Hub tidak dapat dimuat.', 'Hub settings could not be loaded.'), t('Tekan Muat ulang.', 'Press Refresh.')));
    }
  }

  function filesHtml(files) {
    return files.length ? `<ul class="hub-files mono mb-1">${files.map(file => `<li>${esc(file)}</li>`).join('')}</ul>` : '';
  }

  function changeHtml(change) {
    return `<article class="hub-item" id="hub-change-${esc(change.id)}">
      <div class="text-secondary">${fmt.dateTime(change.createdAt)}</div>
      ${filesHtml(change.files)}
      ${change.commit ? `<div>Commit: <code>${esc(change.commit)}</code></div>` : ''}
      <div>changeId: <code>${esc(change.id)}</code></div>
      <button type="button" class="btn btn-sm btn-outline-primary mt-2" data-hub-draft="${esc(change.id)}">${t('Tulis laporan', 'Draft report')}</button>
    </article>`;
  }

  const destination = item => item.business ? t('Wiki bisnis', 'Business wiki') : t('Memory project', 'Project memory');

  function reportHtml(item, project) {
    const fileProof = item.codeVerified ? t('Perubahan file terverifikasi', 'File changes verified') : t('Perubahan file belum terverifikasi', 'File changes unverified');
    const commitProof = item.committed ? t('Commit terverifikasi', 'Commit verified') : t('Tanpa bukti commit', 'No commit evidence');
    const tests = item.testVerified ? t('Test terverifikasi', 'Verified tests') : t('Test dilaporkan, belum terverifikasi', 'Self-reported tests, unverified');
    return `<article class="hub-item" data-hub-project="${esc(project.projectId)}">
      ${project === state ? '' : `<a class="d-block mb-1" href="/Hub?projectId=${encodeURIComponent(project.projectId)}#hubProject">${esc(project.projectName)}</a>`}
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

  const stamp = at => `<time datetime="${esc(at)}">${fmt.dateTime(at)}</time>`;
  function diagnosticsHtml({ requests }) {
    const seen = new Set();
    const rows = requests.map(row => {
      const key = row.client;
      seen.add(key);
      return `<article class="hub-item"><strong>${esc(clients.find(client => client.id === key)?.name || row.client)}</strong> · <code>${esc(row.operation)}</code>
        <div>${t('Permintaan', 'Requests')}: ${fmt.number(row.count)} · ${t('Durasi total', 'Total duration')}: ${fmt.number(row.totalMilliseconds)} ms</div>
        ${t('Pertama', 'First')}: ${stamp(row.firstAt)} · ${t('Terakhir', 'Last')}: ${stamp(row.lastAt)}</article>`;
    });
    for (const { id, name } of clients.filter(client => client.knowledge)) {
      if (!seen.has(id)) rows.push(`<div class="hub-item">${esc(name)} · ${t('Belum ada permintaan teramati', 'No requests observed')}</div>`);
    }
    return rows.join('');
  }

  function timelineHtml({ items, total }) {
    const labels = { File: t('File', 'File'), Commit: 'Commit', Report: t('Laporan', 'Report'), Refresh: t('Pembaruan', 'Refresh'), Reminder: t('Pengingat', 'Reminder'), Request: t('Permintaan', 'Request') };
    if (!items.length) return `<li>${t('Belum ada aktivitas.', 'No activity yet.')}</li>`;
    const limit = items.length < total ? `<li>${t('Aktivitas terbaru', 'Latest events')}: ${fmt.number(items.length)} / ${fmt.number(total)}</li>` : '';
    return limit + items.map(item => {
      const kind = typeof item.kind === 'number' ? Object.keys(labels)[item.kind] : item.kind;
      return `<li>${stamp(item.at)} · <strong>${esc(labels[kind])}</strong> · ${esc(item.source)}<div class="hub-text">${esc(item.text)}</div></li>`;
    }).join('');
  }

  function summaryHtml(summary) {
    const statuses = { Approved: t('Disetujui', 'Approved'), Rejected: t('Ditolak', 'Rejected'), Pending: t('Menunggu', 'Pending') };
    return `<p>${t('Perubahan', 'Changes')}: ${fmt.number(summary.changes)} · ${t('Belum dilaporkan', 'Unreported')}: ${fmt.number(summary.unreportedChanges)} · ${t('Laporan', 'Reports')}: ${fmt.number(summary.reports)} · ${t('Menunggu tinjauan', 'Pending review')}: ${fmt.number(summary.pendingReports)} · Commit: ${fmt.number(summary.commits)}</p>
      ${summary.lastActivity ? `<p>${stamp(summary.lastActivityAt)} · ${esc(summary.lastActivity)}</p>` : ''}
      ${summary.files.length ? `<details><summary>${t('File yang berubah', 'Changed files')}</summary>${filesHtml(summary.files)}</details>` : ''}
      ${summary.commitsList.length ? `<details><summary>${t('Daftar commit', 'Commits')}</summary>${filesHtml(summary.commitsList)}</details>` : ''}
      ${summary.recentReports.map(r => `<article class="hub-item"><strong>${esc(r.module)}</strong> · ${statuses[r.status]} · ${stamp(r.createdAt)} · ${esc(r.source)} · ${destination(r)}<div class="hub-text">${esc(r.summary)}</div>${r.tests ? `<div class="hub-text text-secondary">${t('Test yang dilaporkan', 'Reported tests')}: ${esc(r.tests)}</div>` : ''}</article>`).join('')}`;
  }

  // Fetch potentially long histories only for expanded panels.
  function panel(id, target, endpoint, format) {
    const section = el(id);
    let sequence = 0;
    async function load() {
      if (!section.open || !state?.enabled) return;
      const snapshot = state;
      const request = ++sequence;
      const current = () => snapshot === state && request === sequence;
      el(target).textContent = t('Memuat…', 'Loading…');
      try {
        const data = await api.get(endpoint());
        if (current()) el(target).innerHTML = format(data);
      } catch (error) {
        if (current()) el(target).textContent = recoveryError(error, t('Data tidak dapat dimuat.', 'Could not load data.'), t('Tekan Muat ulang.', 'Press Refresh.'));
      }
    }
    section.addEventListener('toggle', load);
    return load;
  }

  const panels = [
    panel('hubSessions', 'hubSessionItems', () => `${path()}/summary`, summaryHtml),
    panel('hubHistory', 'hubTimeline', () => `${path()}/timeline?take=200`, timelineHtml),
    panel('hubConnections', 'hubDiagnostics', () => `${path()}/diagnostics`, diagnosticsHtml)
  ];

  let inboxRevision = 0;
  let inboxItems = [];
  function renderInbox() {
    if (el('hubInbox').open) inbox.innerHTML = inboxItems.map(item => reportHtml(item.report, item)).join('');
    else inbox.replaceChildren();
  }
  el('hubInbox').addEventListener('toggle', renderInbox);
  async function loadInbox() {
    const request = ++inboxRevision;
    try {
      const { items, pendingCount, generatedAt } = await api.get('/api/hub/inbox');
      if (request !== inboxRevision) return;
      el('hubInboxCount').textContent = fmt.number(pendingCount);
      const limit = items.length < pendingCount ? `${t('Ditampilkan', 'Showing')}: ${fmt.number(items.length)} / ${fmt.number(pendingCount)} · ` : '';
      message('hubInboxStatus', items.length ? `${limit}${t('Diperbarui', 'Updated')}: ${fmt.dateTime(generatedAt)}` : t('Tidak ada laporan menunggu.', 'No reports pending.'));
      inboxItems = items;
      renderInbox();
    } catch (error) {
      if (request !== inboxRevision) return;
      el('hubInboxCount').textContent = '';
      inboxItems = [];
      inbox.replaceChildren();
      message('hubInboxStatus', recoveryError(error, t('Kotak masuk gagal dimuat.', 'Inbox failed to load.'), t('Tekan Muat ulang.', 'Press Refresh.')));
    }
  }

  let initialChange = location.hash.startsWith('#hub-change-') ? location.hash.slice(1) : '';
  function render(next) {
    state = next;
    el('hubProjectLoading').hidden = true;
    for (const load of panels) load();
    controls.hidden = false;
    updateControls();
    message('hubWarnings', next.warnings.join('\n'));
    el('hubActivity').textContent = next.lastActivity ? `${fmt.dateTime(next.lastActivityAt)} · ${next.lastActivity}` : next.enabled ? '' : t('Hub belum aktif untuk proyek ini.', 'Hub is not active for this project.');
    el('hubWorkspace').hidden = !next.enabled;
    const mode = next.autoRefresh ? t('Otomatis aktif', 'Automatic preparation on') : t('Otomatis nonaktif', 'Automatic preparation off');
    const prepared = next.lastPreparedAt ? `${t('Terakhir disiapkan', 'Last prepared')}: ${fmt.dateTime(next.lastPreparedAt)}` : t('Belum disiapkan', 'Not prepared yet');
    message('hubPreparation', `${mode} · ${prepared} · ${t('Batas tersimpan', 'Saved limits')}: ${fmt.number(next.desktopBudgetTokens)} ${t('token', 'tokens')} / ${fmt.number(next.fileBudgetChars)} ${t('karakter', 'characters')}`);
    const linked = new Set(next.knowledgeClientsLinked);
    const links = clients.filter(client => client.knowledge || linked.has(client.id)).map(({ id, name }) =>
      `${name}: ${linked.has(id) ? t('MCP terkonfigurasi', 'MCP configured') : t('Belum terhubung', 'Not linked')}`);
    if (next.files) links.push(next.filesReady ? t('Pertukaran file siap', 'File exchange ready') : t('Pertukaran file tertahan', 'File exchange blocked'));
    message('hubLinks', links.join(' · '));
    el('hubFileHelp').hidden = !next.filesReady;
    if (!next.enabled) clearManual();
    const pending = next.reports.filter(item => item.status === 'Pending');
    el('hubReportCount').textContent = fmt.number(pending.length);
    el('hubChangeCount').textContent = fmt.number(next.changes.length);
    el('hubReports').innerHTML = pending.length ? pending.map(item => reportHtml(item, next)).join('') : t('Tidak ada laporan menunggu.', 'No reports pending.');
    el('hubChanges').innerHTML = next.changes.length ? next.changes.map(changeHtml).join('') : t('Tidak ada perubahan menunggu.', 'No changes pending.');
    message('hubReminder', next.changes.length ? t('Perubahan ini belum dilaporkan. Pilih Tulis laporan, lalu isi module dan summary.', 'These changes are unreported. Choose Draft report, then fill in module and summary.') : '');
    if (initialChange) {
      const target = next.enabled ? el(initialChange) : null;
      (target || picker).scrollIntoView({ block: 'center' });
      target?.querySelector('button').focus();
      initialChange = '';
    }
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
      el('hubProjectLoading').hidden = true;
      message('hubError', recoveryError(error, t('Knowledge Hub tidak dapat dimuat.', 'Knowledge Hub could not be loaded.'), t('Periksa koneksi, lalu tekan Muat ulang.', 'Check the connection, then press Refresh.')));
    }
  }

  // Serialize mutations and context reads; invalidate older state reads.
  async function run(action, targetId = projectId) {
    if (busy || !targetId) return;
    // Inbox actions can target another project, even before a project is selected.
    const request = targetId === projectId && state ? ++revision : revision;
    busy = true;
    updateControls();
    message('hubError', '');
    try {
      const result = await action(path(targetId));
      if (result) {
        if (request === revision && targetId === projectId) {
          ++revision;
          render(result.state);
        } else if (targetId === projectId) refreshPending = true;
        loadInbox();
      }
    } catch (error) {
      if (request === revision) {
        const detail = recoveryError(error, t('Perubahan Knowledge Hub tidak tersimpan.', 'Knowledge Hub changes were not saved.'), t('Periksa koneksi, lalu coba lagi.', 'Check the connection, then try again.'));
        message('hubError', detail);
        toast(detail, 'error');
      }
    } finally {
      busy = false;
      updateControls();
      if (refreshPending) {
        refreshPending = false;
        refresh();
      }
    }
  }

  function clearResults() {
    message('hubPreviewResult', '');
    message('hubCheckResult', '');
  }

  function readOptions() {
    if (!Object.values(budgets).every(input => input.reportValidity())) return null;
    const values = { ...settingsState.options, ...Object.fromEntries(Object.entries(options).map(([key, box]) => [key, box.checked])) };
    for (const [key, input] of Object.entries(budgets)) values[key] = input.valueAsNumber;
    return values;
  }

  function withSettings(action) {
    const values = readOptions();
    if (values) run(url => action(url, values));
  }

  async function configure(enabled) {
    if (!enabled && !await window.AIThread.ui.confirmAction(t('Cabut akses Knowledge Hub untuk semua proyek? Database Hub dan AIT penuh tidak berubah.', 'Revoke Knowledge Hub access for all projects? Database Hub and Full AIT stay unchanged.'), t('Nonaktifkan', 'Disable'), true)) return;
    if (busy || !settingsState) return;
    const values = enabled ? readOptions() : settingsState.options;
    if (!values) return;
    ++settingsRevision;
    ++revision;
    busy = true;
    updateControls();
    message('hubSettingsError', '');
    try {
      const next = await api.put(settingsPath, { enabled, options: values, preserveClients: true });
      clients = await api.get('/api/hub/clients');
      renderSettings(next, true);
      clearResults();
      clearContext();
      refreshPending = true;
      loadInbox();
      toast(t('Pengaturan Hub tersimpan. Mulai ulang klien yang terpengaruh.', 'Hub settings saved. Restart affected clients.'));
    } catch (error) {
      message('hubSettingsError', recoveryError(error, t('Pengaturan Hub belum dapat diterapkan.', 'Hub settings could not be applied.'), t('Muat ulang untuk memeriksa status, lalu coba lagi.', 'Refresh to check the status, then try again.')));
      refreshPending = true;
    } finally {
      busy = false;
      updateControls();
      if (refreshPending) {
        refreshPending = false;
        refresh();
      }
    }
  }

  el('hubTest').addEventListener('click', () => withSettings(async (url, values) => {
    const result = await api.post(`${url}/test`, values);
    if (url !== path()) return;
    message('hubCheckResult', [result.success ? t('Konfigurasi lolos pemeriksaan.', 'Configuration checks passed.') : t('Periksa konfigurasi.', 'Check configuration.'), ...result.warnings].join(' '));
  }));
  el('hubPreview').addEventListener('click', () => withSettings(async (url, values) => {
    const result = await api.post(`${url}/preview`, values);
    if (url !== path()) return;
    const target = el('hubPreviewResult');
    const warnings = result.warnings.map(esc);
    if (!result.canTest) warnings.push(t('Pemeriksaan belum tersedia untuk folder ini.', 'Configuration checks are unavailable for this folder.'));
    target.innerHTML = `<strong>${t('Perubahan yang akan dipakai', 'Changes to apply')}</strong><br>${t('File', 'Files')}: ${result.files.length ? result.files.map(esc).join(', ') : t('Tidak ada file', 'No files')}<br>${t('Pengaturan', 'Settings')}: ${result.settings.length ? result.settings.map(esc).join(', ') : t('Tidak ada pengaturan', 'No settings')}<br>${t('Cadangan lokal', 'Local backup')}: ${result.backupAvailable ? t('tersedia', 'available') : t('belum ada', 'not found')}`;
    if (warnings.length) target.innerHTML += `<br>${warnings.join('<br>')}`;
    target.hidden = false;
  }));
  el('hubSave').addEventListener('click', () => configure(true));
  el('hubDisable').addEventListener('click', () => configure(false));
  el('hubRefresh').addEventListener('click', () => {
    loadSettings();
    loadInbox();
    loadProjects();
  });
  el('hubBrowse').addEventListener('click', () => {
    document.querySelector('#knowledgeHub.win-maximized .win-max')?.click();
    window.AIThread.projectBrowser.open({ onRegistered: loadProjects });
  });
  el('hubPrepare').addEventListener('click', () => run(async url => {
    const next = await api.post(`${url}/prepare`);
    clearContext();
    toast(next.warnings.length ? t('Periksa peringatan persiapan konteks.', 'Check context preparation warnings.') : t('Konteks disiapkan.', 'Context prepared.'), next.warnings.length ? 'warning' : 'success');
    return { state: next };
  }));

  async function review(event) {
    const button = event.target.closest('[data-hub-approve], [data-hub-reject]');
    if (!button || busy) return;
    const { hubApprove, hubReject } = button.dataset;
    const id = hubApprove || hubReject;
    const targetId = button.closest('[data-hub-project]').dataset.hubProject;
    const fromInbox = event.currentTarget === inbox;
    const project = fromInbox ? inboxItems.find(row => row.projectId === targetId && row.report.id === id) : state;
    const item = fromInbox ? project.report : project.reports.find(r => r.id === id);
    const action = hubApprove ? 'approve' : 'reject';
    const question = hubApprove ? t('Simpan laporan ke', 'Save report to') : t('Tolak laporan untuk', 'Reject report for');
    if (!await window.AIThread.ui.confirmAction(`${question} ${destination(item)} · ${project.projectName} · ${item.module}?`, hubApprove ? t('Setujui', 'Approve') : t('Tolak', 'Reject'))) return;
    run(async url => {
      const next = await api.post(`${url}/reports/${item.id}/${action}`);
      if (targetId === projectId && hubApprove) clearContext();
      const reviewed = next.reports.find(row => row.id === item.id);
      if (reviewed?.status !== (hubApprove ? 'Approved' : 'Rejected')) {
        toast(t('Status laporan sudah berubah. Periksa ringkasan sesi project.', 'Report status changed. Check the project session summary.'), 'warning');
      } else {
        toast(hubApprove ? t('Laporan disetujui.', 'Report approved.') : t('Laporan ditolak.', 'Report rejected.'));
      }
      // Do not offer a second review while the refreshed inbox is in flight.
      inboxItems = inboxItems.filter(row => row.projectId !== targetId || row.report.id !== id);
      renderInbox();
      return { state: next };
    }, targetId);
  }
  inbox.addEventListener('click', review);
  el('hubReports').addEventListener('click', review);

  el('hubChanges').addEventListener('click', async event => {
    const button = event.target.closest('[data-hub-draft]');
    if (!button || busy) return;
    const selectedProject = projectId;
    const change = state.changes.find(item => item.id === button.dataset.hubDraft);
    if (report.value.trim() && !await window.AIThread.ui.confirmAction(t('Ganti draf laporan saat ini?', 'Replace the current report draft?'), t('Ganti draf', 'Replace draft'), true)) return;
    if (selectedProject !== projectId || !state?.enabled || busy) return;
    report.value = JSON.stringify({ changeId: change.id, module: '', summary: '', files: change.files,
      commit: change.commit || undefined, tests: '', business: false }, null, 2);
    el('hubManual').open = true;
    report.focus();
    const start = report.value.indexOf('""') + 1;
    report.setSelectionRange(start, start);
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
    loadInbox();
    refreshPending = true;
  }));

  const reload = debounce(refresh, 300);
  const reloadInbox = debounce(loadInbox, 300);
  loadSettings();
  loadProjects();
  loadInbox();
  document.addEventListener('aithread:hub-notice', event => {
    reloadInbox();
    if (event.detail.projectId === projectId) reload();
  });
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden) reloadInbox();
    if (!document.hidden && projectId) reload();
  });
  picker.addEventListener('change', () => {
    initialChange = '';
    message('hubProjectListError', '');
    const url = new URL(location.href);
    if (picker.value) url.searchParams.set('projectId', picker.value);
    else url.searchParams.delete('projectId');
    if (url.hash.startsWith('#hub-change-')) url.hash = '';
    history.replaceState(null, '', url);
    selectProject(picker.value);
  });
})();
