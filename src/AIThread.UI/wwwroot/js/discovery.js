(() => {
  'use strict';
  const { api, t, isEn, escapeHtml: esc, debounce, toast, winFrame } = window.AIThread;
  const el = id => document.getElementById('discovery' + id);
  const dialog = el('Modal');
  const modal = bootstrap.Modal.getOrCreateInstance(dialog);
  const later = dialog.querySelector('[data-action="later"]');
  const endpoint = '/api/discovery';
  const statuses = {
    pending: t('Perlu ditinjau', 'Needs review'), linked: t('Terhubung', 'Linked'),
    remote: t('URL tersimpan', 'URL saved'), unavailable: t('Tanpa akses', 'No access'),
    external: t('Layanan eksternal', 'External service'), ignore: t('Diabaikan', 'Ignored'),
    missing: t('Tidak ditemukan', 'Missing')
  };
  const kinds = {
    config: t('Konfigurasi', 'Configuration'), project: t('Referensi proyek', 'Project reference'),
    topic: t('Topik pesan', 'Message topic'), submodule: 'Git submodule', team: t('Registri tim', 'Team registry'),
    http: 'HTTP', nuget: 'NuGet', npm: 'npm', openapi: 'OpenAPI', grpc: 'gRPC', compose: 'Docker Compose', ci: 'CI/CD'
  };
  const categories = {
    link: t('Hubungkan repositori', 'Link repository'), review: statuses.pending,
    external: t('Tandai eksternal', 'Mark as external'), ignore: t('Abaikan', 'Ignore'), unavailable: t('Tandai tanpa akses', 'Mark as unavailable')
  };
  const confidence = {
    high: t('Keyakinan tinggi', 'High confidence'), medium: t('Keyakinan sedang', 'Medium confidence'), low: t('Keyakinan rendah', 'Low confidence')
  };
  const origins = { tools: 'Tools Node', planner: 'Planner', local: t('Analisis lokal (AI tidak tersedia)', 'Local analysis (AI unavailable)') };
  const sites = {
    call: t('Panggilan HTTP', 'HTTP call'), route: t('Rute API', 'API route'), dto: 'DTO', config: kinds.config,
    client: t('Klien', 'Client'), external: t('Host publik', 'Public host'), internal: t('Internal', 'Internal'), spec: t('Spesifikasi', 'Specification')
  };
  const projects = new Map();
  let started = false, ready = false, pending = [], report, returnFocus, busy = false, revision = 0;
  let promptedDay, pendingDay, requestedId, pollTimer, editorId = 0;
  const today = () => new Date().setHours(0, 0, 0, 0);
  const visible = () => dialog.classList.contains('show');
  const reviewing = row => row.status === 'pending' || row.status === 'missing';
  const action = (name, text, style = 'outline-secondary', disabled = false) =>
    `<button type="button" class="btn btn-sm btn-${style}" data-action="${name}"${disabled ? ' disabled' : ''}>${text}</button>`;
  const check = (name, text) => `<label class="mt-2"><input type="checkbox" class="form-check-input" name="${name}">${text}</label>`;

  function status(text, error = false) {
    el('Status').classList.toggle('text-danger', error);
    el('Status').textContent = text;
  }

  function renderLocations() {
    const location = (path, label, allowed) => `<div class="mt-2" data-location="${esc(path)}">
      <span class="text-secondary">${label}</span>
      <div class="discovery-controls"><span class="mono">${esc(path)}</span>
        ${action('search', t('Cari sekali', 'Search once'))}
        ${allowed ? action('forget', t('Cabut izin', 'Revoke access'), 'outline-danger') : ''}
      </div></div>`;
    const { parent, workspaces } = report;
    el('Locations').innerHTML = (parent && !workspaces.includes(parent) ? location(parent, t('Folder induk', 'Parent folder'), false) : '') +
      workspaces.map(path => location(path, t('Diizinkan di mesin ini', 'Allowed on this machine'), true)).join('');
  }

  function suggestedTarget(row) {
    const id = row.advice?.targetId;
    return id && id !== row.sourceId && row.candidates.find(c => c.projectId === id);
  }

  function readyLink(row) {
    const advice = row.advice;
    return report.preferences?.enabled && !report.analyzing && row.status === 'pending' && !row.rejected &&
      advice?.category === 'link' && advice.confidence === 'high' &&
      !!advice.fingerprint && !!suggestedTarget(row) && projects.get(advice.targetId)?.exists;
  }

  function recommendation(row) {
    if (row.rejected) return `<p class="small text-secondary mb-1">${t('Saran ditolak. Anda tetap bisa memilih secara manual atau meminta analisis ulang.', 'Suggestion rejected. You can still choose manually or request another analysis.')}</p>`;
    const a = row.advice;
    if (!a) return '';
    const target = suggestedTarget(row);
    const source = projects.get(row.sourceId);
    const canAccept = a.category === 'link' ? target && projects.get(a.targetId)?.exists :
      row.status !== 'missing' && ['external', 'ignore', 'unavailable'].includes(a.category);
    const reason = t(a.reasonId, a.reasonEn) || a.reasonId || a.reasonEn;
    const evidence = a.evidence.map((site, i) => `<button type="button" class="btn btn-link btn-sm" data-evidence="${i}">
      ${esc(sites[site.kind] || site.kind)} · ${esc(projects.get(site.projectId)?.name || site.projectId)} · <span class="mono">${esc(site.path)}:${esc(site.line)}</span>
      ${site.contract ? `<span class="d-block mono text-secondary">${esc(site.contract)}</span>` : ''}</button>`).join('');
    return `<div class="discovery-advice small">
      <div class="discovery-controls"><strong>${t('Saran', 'Suggestion')}: ${esc(categories[a.category])}</strong>
        <span class="${a.confidence === 'high' ? 'text-success-emphasis' : 'text-warning-emphasis'}">${esc(confidence[a.confidence])}</span>
        <span class="text-secondary">${esc(origins[a.origin])}</span></div>
      ${target ? `<div>${t('Tujuan', 'Target')}: <strong>${esc(target.name)}</strong></div>
        ${source ? `<div class="mono text-secondary">${t('Sumber', 'Source')}: ${esc(source.rootPath)}</div>` : ''}
        <div class="mono text-secondary">${t('Tujuan', 'Target')}: ${esc(target.path)}</div>` : ''}
      ${reason ? `<p class="my-2">${esc(reason)}</p>` : ''}
      ${row.status === 'missing' && !canAccept ? `<p>${t('Putuskan hubungan lama sebelum mengubah status integrasi.', 'Unlink the previous repository before changing the integration status.')}</p>` : ''}
      ${evidence ? `<details class="discovery-evidence"><summary>${t('Lihat bukti analisis', 'View analysis evidence')} (${a.evidence.length})</summary>
        ${evidence}<div class="discovery-excerpt"></div></details>` : ''}
      <div class="discovery-controls mt-2">
        ${canAccept ? action('accept', categories[a.category], 'outline-primary', report.analyzing) : ''}
        ${action('reject', t('Tolak saran', 'Reject suggestion'), 'outline-secondary', report.analyzing)}
      </div></div>`;
  }

  async function excerpt(button, section, row) {
    const output = section.querySelector('.discovery-excerpt');
    const index = button.dataset.evidence;
    const query = new URLSearchParams({ sourceId: row.sourceId, name: row.hint.name, fingerprint: row.advice.fingerprint, index });
    output.dataset.index = index;
    output.textContent = t('Memuat cuplikan…', 'Loading excerpt…');
    try {
      const data = await api.get(`${endpoint}/${report.projectId}/evidence?${query}`);
      if (!output.isConnected || output.dataset.index !== index) return;
      const lines = data.lines.map((text, offset) => {
        const number = data.firstLine + offset;
        return `<span class="discovery-line"${number === data.line ? ' aria-current="true"' : ''}><span>${esc(number)}</span><code>${esc(text)}</code></span>`;
      }).join('');
      output.innerHTML = winFrame({ title: `${data.path}:${data.line}`, canClose: true,
        closeLabel: t('Tutup cuplikan', 'Close excerpt'), body: `<pre tabindex="0">${lines}</pre>` });
      output.firstElementChild.addEventListener('win:close', () => { output.replaceChildren(); button.focus(); });
      output.querySelector('pre').focus({ preventScroll: true });
      output.querySelector('[aria-current]')?.scrollIntoView({ block: 'nearest' });
    } catch (error) {
      if (output.dataset.index === index) output.textContent = error.message;
    }
  }

  function edge(row) {
    const { sourceName, hint, depth, cycle, targetName, targetId, candidates, shared, shareContext } = row;
    const target = projects.get(targetId);
    const path = target?.rootPath || (!row.advice && candidates.length === 1 ? candidates[0].path : '');
    const evidence = hint.kind !== 'team' ? hint.evidence : hint.evidence === 'matched'
      ? t('Kontrak cocok', 'Matching contract') : t('Dikonfirmasi tim', 'Confirmed by team');
    const description = targetName || target?.name || (candidates.length
      ? `${t('Kandidat', 'Candidates')}: ${candidates.length}` : '');
    const calls = (hint.sites || []).filter(site => site.kind === 'call' && site.contract);
    const selectable = readyLink(row);
    const color = row.status === 'linked' || selectable ? 'success' : reviewing(row) ? 'warning' : 'secondary';
    return `<div class="discovery-heading">
      ${selectable ? `<input type="checkbox" class="form-check-input" data-discovery-select aria-label="${t('Pilih', 'Select')} ${esc(sourceName)} → ${esc(hint.name)}">` : ''}
      <span class="discovery-edge">
        <span><span class="text-secondary">${esc(sourceName)} →</span> <strong>${esc(hint.name)}</strong></span>
        <span class="small text-secondary">${t('Tingkat', 'Depth')} ${esc(depth)}${cycle ? ' · ' + t('Siklus', 'Cycle') : ''}
          · ${esc(kinds[hint.kind] || hint.kind)} · ${esc(evidence)}</span>
        ${description ? `<span class="small">${esc(description)}</span>` : ''}
        ${path ? `<span class="small mono text-secondary">${esc(path)}</span>` : ''}
        ${hint.remote ? `<span class="small mono">${esc(hint.remote)}</span>` : ''}
        ${shareContext ? `<span class="small">${t('Konteks diizinkan', 'Context allowed')}</span>` : ''}
        ${shared ? `<span class="small">${t('Metadata dibagikan ke tim', 'Metadata shared with the team')}</span>` : ''}
      </span><span class="badge text-bg-${color}">${selectable ? t('Siap dikonfirmasi', 'Ready to confirm') : esc(statuses[row.status])}</span></div>
      ${calls.length ? `<details class="discovery-evidence small mt-2"><summary>${t('Panggilan HTTP terdeteksi', 'Detected HTTP calls')} (${calls.length})</summary>
        <ul class="mb-0 ps-3">${calls.map(site => `<li class="text-break"><code>${esc(site.contract)}</code> · ${esc(site.path)}:${esc(site.line)}</li>`).join('')}</ul></details>` : ''}
      ${recommendation(row)}`;
  }

  function localEditor(row, index) {
    const candidates = row.candidates.map(item => `<label class="mb-2">
      <input type="radio" class="form-check-input me-1" name="candidate" value="${esc(item.projectId)}" data-path="${esc(item.path)}">
      <strong>${esc(item.name)}</strong> · ${item.projectId ? t('Terdaftar', 'Registered') : t('Folder lokal', 'Local folder')}
      · ${esc(item.reason)}${item.matches ? ` · ${t('Kecocokan', 'Matches')}: ${esc(item.matches)}` : ''}
      <span class="d-block mono text-secondary">${esc(item.path)}</span></label>`).join('');
    const registered = [...projects.values()].filter(p => p.id !== row.sourceId && p.exists);
    return `<form autocomplete="off">
      <p class="mb-2">${t('Pilih kandidat, proyek terdaftar, atau folder lokal. AIT hanya menghubungkan repositori yang Anda konfirmasi.', 'Choose a candidate, registered project or local folder. AIT only links the repository you confirm.')}</p>
      ${candidates}
      <label>${t('Proyek terdaftar', 'Registered project')}
        <select name="targetId" class="form-select form-select-sm mt-1">
          <option value="">${t('Pilih proyek…', 'Choose a project…')}</option>
          ${registered.map(p => `<option value="${esc(p.id)}">${esc(p.name)} · ${esc(p.rootPath)}</option>`).join('')}
        </select></label>
      <label class="mt-2" for="discoveryPath${index}">${t('Folder repositori yang sudah ada', 'Existing repository folder')}</label>
      <div class="discovery-controls mt-1">
        <input type="text" class="form-control form-control-sm mono" name="path" id="discoveryPath${index}">
        <button type="button" class="btn btn-sm btn-outline-secondary" data-browse>${t('Telusuri…', 'Browse…')}</button>
      </div>
      ${check('shareContext', t('Izinkan Planner dan Knowledge Hub (MCP) memakai cuplikan memori proyek tujuan untuk proyek sumber. Tidak termasuk ekspor berkas.', 'Allow Planner and Knowledge Hub (MCP) to use excerpts from the target project’s memory for the source project. Excludes file exports.'))}
      ${report.teamAvailable ? check('shareTeam', t('Bagikan metadata integrasi yang disanitasi ke registri tim, tanpa lokasi lokal atau izin akses.', 'Share sanitized integration metadata with the team registry, without local paths or access permissions.')) : ''}
      <div class="mt-2">${action('link', t('Hubungkan', 'Link repository'), 'primary')}</div>
    </form>`;
  }

  function editor(row, index) {
    const { hint, shared } = row;
    const evidence = hint.contracts.length ? `<details class="mb-2"><summary>${t('Kontrak', 'Contracts')} (${hint.contracts.length})</summary>
      <ul class="mono">${hint.contracts.map(c => `<li>${esc(c)}</li>`).join('')}</ul></details>` : '';
    const localLink = row.status === 'linked' || row.status === 'missing';
    const revoke = `<div class="mt-2">
      ${shared && report.teamAvailable ? check('revokeTeam', t('Hapus juga metadata dari registri untuk seluruh tim.', 'Also remove registry metadata for the whole team.')) : ''}
      ${action('unlink', localLink ? t('Putuskan hubungan', 'Unlink') : t('Hapus pemetaan tim', 'Remove team mapping'), 'outline-danger')}</div>`;
    if (row.status === 'linked') return evidence + `<p>${t('Putuskan hubungan untuk mencabut izin konteks. Folder lokal tidak dihapus.', 'Unlink to revoke context access. The local folder will not be deleted.')}</p>` + revoke;
    const missing = row.status === 'missing';
    return evidence + localEditor(row, index) + `<details><summary>${missing ? t('Klon repositori publik', 'Clone a public repository') : t('Simpan URL Git atau klon repositori publik', 'Save Git URL or clone a public repository')}</summary>
      <label>${t('URL Git tanpa kata sandi atau token', 'Git URL without passwords or tokens')}
        <input class="form-control form-control-sm mono my-2" name="remote" autocomplete="off" maxlength="2048" value="${esc(hint.remote)}"></label>
      ${missing ? '' : action('remote', t('Simpan URL saja', 'Save URL only'))}
      <p class="mt-3 mb-1 text-secondary">${t('Klon hanya melalui HTTPS publik. Untuk repositori privat atau VPN, gunakan Git sendiri lalu pilih folder lokal.', 'Only public HTTPS cloning is supported. For private repositories or VPN access, use your own Git client, then choose the local folder.')}</p>
      <label>${t('Lokasi lengkap folder baru', 'Full path to a new folder')}<input class="form-control form-control-sm mono my-2" name="destination" autocomplete="off"></label>
      ${action('clone', t('Klon dan hubungkan', 'Clone and link'))}</details>
      ${missing ? '' : `<div class="discovery-controls mt-3">
        ${['unavailable', 'external', 'ignore'].filter(key => key !== row.status).map(key => action(key, key === 'ignore' ? t('Abaikan', 'Ignore') : statuses[key])).join('')}
      </div>`}${missing || (shared && report.teamAvailable) ? revoke : ''}`;
  }

  function syncSelection() {
    const boxes = el('Rows').querySelectorAll('[data-discovery-select]');
    const count = el('Rows').querySelectorAll('[data-discovery-select]:checked').length;
    el('All').checked = count > 0 && count === boxes.length;
    el('All').indeterminate = count > 0 && count < boxes.length;
    el('Batch').hidden = !boxes.length;
    el('Confirm').hidden = !count;
    el('Confirm').disabled = !!report.analyzing;
    el('Confirm').textContent = isEn ? `Confirm ${count} ${count === 1 ? 'link' : 'links'}` : `Konfirmasi ${count} integrasi`;
  }

  el('All').addEventListener('change', () => {
    for (const box of el('Rows').querySelectorAll('[data-discovery-select]')) box.checked = el('All').checked;
    syncSelection();
  });
  el('Enabled').addEventListener('change', () => { el('Options').disabled = !el('Enabled').checked; });

  function rowAnalysis() {
    return `<details class="discovery-recheck small">
      <summary>${t('Analisis ulang dengan catatan', 'Reanalyze with a note')}</summary>
      <label class="d-block">${t('Catatan untuk AI (opsional, tanpa kredensial)', 'Note to AI (optional, no credentials)')}
        <textarea name="note" rows="2" maxlength="1000" class="form-control form-control-sm my-2"></textarea>
      </label>${action('analyze', t('Analisis ulang integrasi ini', 'Reanalyze this integration'), 'outline-primary')}
    </details>`;
  }

  // Keep the manual form and note in place while the worker updates suggestions. Never
  // carry a selection over to a different proposal or a different source project.
  const rowKey = row => `${row.sourceId}:${row.hint.name}`;
  function renderRows(previous, changed, polling) {
    const list = el('Rows');
    const existing = new Map();
    if (previous) for (const section of list.children) {
      const row = previous.links[section.dataset.discoveryRow];
      existing.set(rowKey(row), { section, row });
    }
    else list.replaceChildren();
    let high = 0, review = 0, ignore = 0;
    report.links.forEach((row, index) => {
      const key = rowKey(row);
      const old = existing.get(key);
      existing.delete(key);
      let section = old?.section;
      if (!old || old.row.status !== row.status || old.row.targetId !== row.targetId) {
        section?.remove();
        section = document.createElement('article');
        section.innerHTML = `<div class="discovery-result"></div>
          <details class="discovery-manual small"><summary></summary><div class="discovery-editor"></div></details>`;
      }
      section.dataset.discoveryRow = index;
      if (list.children[index] !== section) list.insertBefore(section, list.children[index] || null);
      const selected = section.querySelector('[data-discovery-select]')?.checked;
      section.querySelector('.discovery-result').innerHTML = edge(row);
      for (const control of section.querySelectorAll('.discovery-advice [data-action]')) control.disabled = !!report.analyzing;
      const box = section.querySelector('[data-discovery-select]');
      if (box) {
        high++;
        box.checked = !!selected && old.row.advice.fingerprint === row.advice.fingerprint && old.row.advice.targetId === row.advice.targetId;
      } else if (row.status === 'pending' && row.advice?.category === 'ignore') ignore++;
      else if (reviewing(row)) review++;
      const manual = section.querySelector('.discovery-manual');
      manual.querySelector('summary').textContent = row.advice ? t('Ganti pilihan atau atur izin', 'Change choice or set permissions') :
        row.status === 'linked' ? t('Kelola hubungan', 'Manage link') : t('Tinjau dan pilih manual', 'Review and choose manually');
      if (!polling && !manual.hasAttribute('data-edited')) {
        manual.querySelector('.discovery-editor').innerHTML = manual.open ? editor(row, ++editorId) : '';
      }
      const recheck = section.querySelector('.discovery-recheck');
      if (report.preferences?.enabled && reviewing(row)) {
        if (!recheck) section.insertAdjacentHTML('beforeend', rowAnalysis());
        section.querySelector('[data-action="analyze"]').disabled = !!report.analyzing;
      } else recheck?.remove();
      if (changed && rowKey(changed) === key) manual.querySelector('summary').focus();
    });
    for (const { section } of existing.values()) section.remove();
    el('Total').textContent = report.links.length;
    el('High').textContent = high;
    el('Review').textContent = review;
    el('Ignore').textContent = ignore;
    syncSelection();
    if (!previous && review === 1 && !high && !ignore) {
      const index = report.links.findIndex(reviewing);
      if (!report.links[index].advice) list.children[index].querySelector('.discovery-manual').open = true;
    }
  }

  function render(data, changed, polling = false) {
    const previous = report;
    report = data;
    el('Project').textContent = report.projectName;
    el('Root').textContent = projects.get(report.projectId)?.rootPath || '';
    el('Empty').hidden = !!report.links.length;
    const unresolved = report.unresolvedHttp || [];
    el('Unresolved').hidden = !unresolved.length;
    el('UnresolvedCount').textContent = unresolved.length;
    el('UnresolvedRows').innerHTML = unresolved.map(site => `<li class="text-break">${esc(projects.get(site.projectId)?.name || site.projectId)} ·
      <code>${esc(site.path)}:${esc(site.line)}</code>${site.contract ? ` · ${esc(site.contract)}` : ''}</li>`).join('');
    el('Partial').hidden = !report.partial;
    const prefs = report.preferences;
    el('Mode').textContent = prefs?.enabled ? t('Aktif', 'On') : t('Nonaktif', 'Off');
    if (!polling && (!previous || !el('Settings').open)) {
      el('Enabled').checked = !!prefs?.enabled;
      el('Options').disabled = !el('Enabled').checked;
      el('OnChange').checked = prefs?.onChange ?? true;
      el('UseTeam').checked = prefs?.useTeam ?? true;
    }
    el('Analyze').hidden = !prefs?.enabled;
    el('Analyze').disabled = !!report.analyzing;
    el('Analysis').hidden = !report.analyzing;
    el('AnalysisError').hidden = !report.analysisError;
    el('AnalysisError').textContent = report.analysisError || '';
    later.hidden = !report.pending;
    renderLocations();
    renderRows(previous, changed, polling);
    el('Report').hidden = false;
    schedulePoll();
  }

  function schedulePoll() {
    clearTimeout(pollTimer);
    if (!visible() || !report?.analyzing || document.hidden) return;
    const current = report;
    pollTimer = setTimeout(async () => {
      if (busy) return schedulePoll();
      try {
        const data = await api.get(`${endpoint}/${current.projectId}`);
        if (current !== report || !visible()) return;
        if (busy || data.analyzing) return schedulePoll();
        render(data, null, true);
        status(t('Laporan diperbarui.', 'Report updated.'));
      } catch (error) {
        if (current !== report || !visible()) return;
        status(error.message, true);
        schedulePoll();
      }
    }, 2000);
  }

  el('Rows').addEventListener('toggle', event => {
    const item = event.target;
    if (!item.open || !item.classList.contains('discovery-manual')) return;
    const body = item.querySelector('.discovery-editor');
    const section = item.closest('[data-discovery-row]');
    if (!body.hasChildNodes()) body.innerHTML = editor(report.links[section.dataset.discoveryRow], ++editorId);
  }, true);

  function choose(input) {
    const form = input.form;
    if (!form) return;
    const manual = form.closest('.discovery-manual');
    manual.setAttribute('data-edited', '');
    const box = manual.parentElement.querySelector('[data-discovery-select]');
    if (box?.checked) { box.checked = false; syncSelection(); }
    // Consent belongs to the selected repository, not every future selection in this row.
    form.querySelectorAll('input[type=checkbox]').forEach(box => { box.checked = false; });
    if (input.name !== 'candidate') form.querySelectorAll('[name=candidate]').forEach(r => { r.checked = false; });
    if (input.name !== 'path') form.elements.path.value = '';
    if (input.name !== 'targetId') form.elements.targetId.value = '';
  }
  el('Rows').addEventListener('submit', event => event.preventDefault());
  el('Rows').addEventListener('input', ({ target }) => {
    if (target.matches('[data-discovery-select]')) return syncSelection();
    target.closest('.discovery-manual')?.setAttribute('data-edited', '');
    if (target.matches('[name=path],[name=candidate],[name=targetId]')) choose(target);
  });

  // Reuse the project browser's directory endpoint inline: choosing a folder here must never register it.
  async function browse(group, path) {
    const input = group.querySelector('input');
    const picker = document.createElement('div');
    picker.className = 'discovery-picker list-group';
    dialog.querySelector('.discovery-picker')?.remove();
    group.after(picker);
    picker.textContent = t('Memuat…', 'Loading…');
    try {
      const folder = await api.get('/api/projects/browse' + (path ? '?path=' + encodeURIComponent(path) : ''));
      if (!picker.isConnected) return;
      picker.replaceChildren();
      function add(label, handler) {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'list-group-item list-group-item-action';
        button.textContent = label;
        button.onclick = handler;
        picker.append(button);
      }
      if (folder.path) {
        add(`${t('Pilih', 'Choose')}: ${folder.path}`, () => {
          input.value = folder.path;
          choose(input);
          picker.remove();
          input.focus();
        });
        add(t('Naik satu folder', 'Parent folder'), () => browse(group, folder.parent));
      }
      for (const f of folder.folders) add(f.name, () => browse(group, f.path));
      picker.firstElementChild?.focus();
    } catch (error) {
      picker.textContent = error.message;
      if (path) {
        const root = document.createElement('button');
        root.type = 'button';
        root.className = 'btn btn-sm btn-outline-secondary';
        root.textContent = t('Pilih drive', 'Choose drive');
        root.onclick = () => browse(group, '');
        picker.append(root);
      }
    }
  }

  async function settingsRequest(button) {
    const enabled = el('Enabled').checked;
    const onChange = el('OnChange').checked;
    const useTeam = el('UseTeam').checked;
    const prompt = [report.projectName, projects.get(report.projectId)?.rootPath];
    if (enabled) {
      prompt.push(el('Consent').textContent,
        onChange ? t('Analisis otomatis saat kode berubah.', 'Reanalyze automatically on code changes.') : t('Analisis manual saja.', 'Manual analysis only.'),
        useTeam ? t('Sertakan rekomendasi tim jika tersedia.', 'Include available team recommendations.') : t('Tanpa rekomendasi tim.', 'Exclude team recommendations.'),
        t('Izinkan analisis tanpa menghubungkan proyek atau berbagi konteks dan metadata?', 'Allow analysis without linking projects or sharing context and metadata?'));
    } else prompt.push(t('Matikan analisis AI untuk proyek ini?', 'Disable AI analysis for this project?'));
    if (await window.AIThread.ui.confirmAction(prompt.join('\n\n'), button.textContent.trim()))
      return { enabled, onChange, useTeam, confirm: true };
  }

  async function batchRequest(button) {
    const selections = [];
    const summary = [];
    for (const box of el('Rows').querySelectorAll('[data-discovery-select]:checked')) {
      const row = report.links[box.closest('[data-discovery-row]').dataset.discoveryRow];
      if (!readyLink(row)) throw new Error(t('Saran berubah. Tinjau kembali laporan.', 'Suggestions changed. Review the report again.'));
      const { targetId, fingerprint } = row.advice;
      const target = suggestedTarget(row);
      selections.push({ sourceId: row.sourceId, name: row.hint.name, targetId, fingerprint });
      summary.push(`${row.sourceName} → ${row.hint.name} → ${target.name}\n${projects.get(row.sourceId)?.rootPath || row.sourceId}\n${target.path}`);
    }
    if (!selections.length) return;
    if (selections.length > 1024) throw new Error(t('Pilih paling banyak 1.024 integrasi sekaligus.', 'Select up to 1,024 links at a time.'));
    const prompt = t('Hubungkan dan periksa repositori berikut? Izin konteks dan berbagi metadata ke tim tetap nonaktif.', 'Link and inspect these repositories? Context access and team metadata sharing will stay off.');
    if (await window.AIThread.ui.confirmAction(`${prompt}\n\n${summary.join('\n\n')}`, button.textContent.trim()))
      return { selections, confirm: true };
  }

  async function request(button, section, row) {
    const action = button.dataset.action;
    if (action === 'settings') return settingsRequest(button);
    if (action === 'confirm') return batchRequest(button);
    if (action === 'analyze') return row ? { sourceId: row.sourceId, name: row.hint.name, note: section.querySelector('[name=note]').value.trim() } : {};
    const accepting = action === 'accept';
    const key = accepting ? row.advice.category : action;
    const data = { action: key, sourceId: row?.sourceId ?? report.projectId, name: row?.hint.name ?? report.projectName };
    if (accepting || key === 'reject') data.fingerprint = row.advice.fingerprint;
    const value = name => section.querySelector(`[name=${name}]`).value.trim();
    const checked = name => !!section.querySelector(`[name=${name}]`)?.checked;
    let prompt;
    if (key === 'workspace' || key === 'search' || key === 'forget') {
      data.path = key === 'workspace' ? el('Workspace').value.trim() : button.closest('[data-location]').dataset.location;
      if (!data.path) throw new Error(t('Pilih folder kerja.', 'Choose a workspace folder.'));
      if (key === 'workspace') prompt = t('Izinkan pencarian otomatis berikutnya di folder ini pada mesin ini?', 'Allow future automatic searches in this folder on this machine?');
      if (key === 'search') prompt = t('Cari repositori di dalam folder ini sekarang?', 'Search this folder for repositories now?');
    } else if (key === 'link') {
      const radio = section.querySelector('[name=candidate]:checked');
      const id = accepting ? row.advice.targetId : radio?.value || value('targetId');
      if (id) data.targetId = id;
      else data.path = radio?.dataset.path || value('path');
      if (!id && !data.path) throw new Error(t('Pilih satu repositori atau masukkan lokasi folder.', 'Choose one repository or enter a folder path.'));
      if (id && row.advice?.category === 'link' && row.advice.targetId === id) data.fingerprint = row.advice.fingerprint;
      data.shareContext = !accepting && checked('shareContext');
      data.shareTeam = !accepting && checked('shareTeam');
      const target = accepting ? suggestedTarget(row).path : projects.get(id)?.rootPath || radio?.dataset.path || data.path;
      prompt = `${t('Hubungkan dan periksa repositori lokal ini?', 'Link and inspect this local repository?')}\n${row.sourceName} → ${row.hint.name}\n${target}`;
      if (!data.shareContext && !data.shareTeam) prompt += '\n' + t('Tanpa izin konteks atau berbagi metadata ke tim.', 'No context access or team metadata sharing.');
      if (data.shareContext) prompt += '\n' + t('Izinkan penggunaan cuplikan memori.', 'Allow memory excerpts.');
      if (data.shareTeam) prompt += '\n' + t('Bagikan metadata ke registri tim.', 'Share metadata with the team registry.');
    } else if (key === 'reject') {
      prompt = `${row.sourceName} → ${row.hint.name}\n${t('Tolak saran ini tanpa mengabaikan integrasi? Anda tetap bisa memilih manual atau menganalisis ulang.', 'Reject this suggestion without ignoring the integration? You can still choose manually or reanalyze.')}`;
    } else if (accepting || row?.advice?.category === key && ['ignore', 'external', 'unavailable'].includes(key)) {
      data.fingerprint = row.advice.fingerprint;
      prompt = `${row.sourceName} → ${row.hint.name}\n${categories[key]}?`;
    } else if (key === 'remote' || key === 'clone') {
      data.remote = value('remote');
      if (!/^(?:https:\/\/[^\s@/?#]+\/|ssh:\/\/git@[^\s@/?#]+\/|git@[^\s@/?#]+:)[^\s@?#]+$/i.test(data.remote))
        throw new Error(t('Masukkan URL Git tanpa kredensial, parameter, atau fragmen.', 'Enter a Git URL without credentials, parameters or fragments.'));
      if (key === 'clone') {
        data.path = value('destination');
        if (!/^https:\/\//i.test(data.remote) || !data.path) throw new Error(t('Isi URL HTTPS publik dan lokasi folder baru.', 'Enter a public HTTPS URL and a new folder path.'));
        prompt = `${t('Unduh, daftarkan, dan hubungkan repositori publik ini tanpa berbagi konteks atau metadata?', 'Download, register and link this public repository without sharing context or metadata?')}\n${row.sourceName} → ${row.hint.name}\n${data.remote}`;
      }
    } else if (key === 'unlink') {
      data.shareTeam = checked('revokeTeam');
      if (!data.shareTeam && row.status !== 'linked' && row.status !== 'missing')
        throw new Error(t('Centang izin penghapusan metadata tim terlebih dahulu.', 'Select the checkbox to authorize removal of team metadata first.'));
      prompt = data.shareTeam ? t('Putuskan hubungan dan hapus metadata ini untuk seluruh tim?', 'Unlink and remove this metadata for the whole team?') : t('Putuskan hubungan lokal dan cabut izin konteks?', 'Unlink locally and revoke context access?');
    }
    if (prompt) {
      if (!await window.AIThread.ui.confirmAction(prompt + (data.path && key !== 'link' ? '\n' + data.path : ''), button.textContent.trim(), key === 'unlink')) return null;
      data.confirm = true;
    }
    return data;
  }

  async function loadProjects() {
    const list = await api.get('/api/projects');
    projects.clear();
    list.forEach(p => projects.set(p.id, p));
  }

  function working(active) {
    busy = active;
    el('Report').inert = active;
    el('Pending').disabled = active;
    later.disabled = active;
    dialog.setAttribute('aria-busy', String(active));
  }

  dialog.addEventListener('click', async event => {
    if (busy) return;
    const browseButton = event.target.closest('[data-browse]');
    if (browseButton) {
      const group = browseButton.closest('.discovery-controls');
      if (group.nextElementSibling?.matches('.discovery-picker')) group.nextElementSibling.remove();
      else browse(group, group.querySelector('input').value.trim() || report.parent);
      return;
    }
    const button = event.target.closest('[data-action],[data-evidence]');
    if (!button) return;
    const section = button.closest('[data-discovery-row]');
    const row = section && report.links[section.dataset.discoveryRow];
    if (button.hasAttribute('data-evidence')) return excerpt(button, section, row);
    const key = button.dataset.action;
    const route = ['settings', 'analyze', 'confirm'].includes(key) ? `/${key}` : '';
    busy = true;
    try {
      const body = await request(button, section, row);
      if (!body || !visible()) return;
      working(true);
      el('Confirm').disabled = true;
      status(body.action === 'clone' ? t('Mengklon…', 'Cloning…') : t('Memproses…', 'Working…'));
      const result = await api.post(`${endpoint}/${report.projectId}${route}`, body);
      if (body.action === 'later') {
        ++revision;
        pending = [];
        return modal.hide();
      }
      if (body.action === 'workspace') el('Workspace').value = '';
      if (body.action === 'workspace' || body.action === 'search') dialog.querySelector('.discovery-picker')?.remove();
      if (body.action === 'link' || body.action === 'clone' || body.action === 'scan') {
        // The command succeeded even if the optional path lookup fails. Never suggest repeating a clone.
        try { await loadProjects(); } catch (error) { toast(error.message, 'warning'); }
      }
      working(false);
      if (visible()) {
        if (key === 'settings') el('Settings').open = false;
        if (key === 'analyze' && row) section.querySelector('[name=note]').value = '';
        render(result, row);
        status(result.analyzing ? el('Analysis').textContent : t('Laporan diperbarui.', 'Report updated.'));
        if (key === 'settings') el('Settings').querySelector('summary').focus();
        else if (key === 'confirm') el('Title').focus();
        else if (button.isConnected && !button.disabled) button.focus();
      }
    } catch (error) {
      if (visible()) status(error.message, true);
      else toast(error.message, 'error');
    } finally {
      el('Confirm').disabled = !!report?.analyzing;
      working(false);
      if (requestedId) next();
    }
  });

  async function open(id) {
    if (visible() && dialog.classList.contains('win-docked')) dialog.querySelector('.win-min').click();
    if (busy || (visible() && report?.projectId === id)) return;
    if (!visible()) returnFocus = document.activeElement;
    promptedDay = today();
    clearTimeout(pollTimer);
    report = null;
    el('Queue').hidden = el('Report').hidden = later.hidden = el('Confirm').hidden = true;
    el('Settings').open = false;
    el('Workspace').value = '';
    el('Search').open = false;
    dialog.querySelector('.discovery-picker')?.remove();
    working(true);
    status(t('Memuat integrasi…', 'Loading integrations…'));
    modal.show();
    try {
      const [data] = await Promise.all([api.get(`${endpoint}/${encodeURIComponent(id)}`), loadProjects()]);
      if (!visible()) return;
      render(data);
      if (pending.length > 1 && pending.includes(id)) {
        el('Pending').innerHTML = pending.map(key => {
          const p = projects.get(key);
          return `<option value="${esc(key)}">${p ? `${esc(p.name)} · ${esc(p.rootPath)}` : esc(key)}</option>`;
        }).join('');
        el('Pending').value = id;
        el('Queue').hidden = false;
      }
      status('');
    } catch (error) {
      status(error.message, true);
    } finally {
      working(false);
      if (requestedId) next();
    }
  }

  function next() {
    if (!started || busy || document.hidden) return;
    const day = today();
    const id = requestedId || (!visible() && pendingDay === day && promptedDay !== day &&
      (pending.includes(window.projectId) ? window.projectId : pending[0]));
    if (!id) return;
    const active = document.querySelector('.modal.show');
    if (active && active !== dialog) {
      if (requestedId && active.classList.contains('win-docked')) bootstrap.Modal.getInstance(active).hide();
      return;
    }
    if (!active && document.querySelector('.modal-backdrop')) return;
    requestedId = null;
    open(id);
  }

  async function refresh() {
    const day = today();
    if (!ready || document.hidden || promptedDay === day) return;
    const current = ++revision;
    try {
      const ids = await api.get(endpoint);
      if (current !== revision || day !== today()) return;
      pendingDay = day;
      const dashboard = document.getElementById('dashboard');
      const currentProject = dashboard?.querySelector('[data-discovery-open]')?.dataset.discoveryOpen;
      pending = document.body.classList.contains('basic') ? ids.filter(id => !dashboard?.hidden && id === currentProject) : ids;
      next();
    } catch { /* Retry on the next discovery event or page visit. Manual opening reports errors. */ }
  }

  function checkTomorrow() {
    setTimeout(() => {
      refresh();
      checkTomorrow();
    }, new Date().setHours(24, 0, 0, 0) - Date.now());
  }
  checkTomorrow();

  dialog.addEventListener('keydown', event => {
    if (event.key !== 'Escape') return;
    const maximized = dialog.querySelector('.discovery-excerpt .win-maximized');
    if (maximized) {
      event.stopImmediatePropagation();
      maximized.querySelector('.win-max').click();
    }
  }, true);
  dialog.addEventListener('shown.bs.modal', () => el('Title').focus());
  dialog.addEventListener('hidden.bs.modal', () => {
    clearTimeout(pollTimer);
    el('Rows').replaceChildren();
    if (returnFocus?.isConnected) returnFocus.focus({ preventScroll: true });
    returnFocus = null;
  });
  document.addEventListener('show.bs.modal', event => {
    if (event.target === dialog || event.defaultPrevented || !visible()) return;
    returnFocus = null;
    modal.hide();
  });
  document.addEventListener('hidden.bs.modal', () => queueMicrotask(next));
  document.addEventListener('aithread:startup-ready', () => { started = true; next(); });
  document.addEventListener('aithread:discovery-dashboard', () => { started = ready = true; refresh(); });
  document.addEventListener('aithread:repo-notice-ready', () => { ready = true; refresh(); });
  document.addEventListener('aithread:discovery', debounce(async () => {
    if (!visible() || !report?.preferences?.enabled) return refresh();
    if (busy || report.analyzing || document.hidden) return;
    const current = report;
    try {
      const data = await api.get(`${endpoint}/${current.projectId}`);
      if (!busy && visible() && report === current && (data.analyzing || JSON.stringify(data.links) !== JSON.stringify(current.links)))
        render(data, null, true);
    } catch (error) {
      if (visible() && current === report) status(error.message, true);
    }
  }, 500));
  document.addEventListener('visibilitychange', () => {
    if (requestedId) next();
    else if (visible()) schedulePoll();
    else refresh();
  });
  el('Pending').addEventListener('change', event => open(event.target.value));
  function requestOpen(id) {
    requestedId = id;
    next();
  }
  document.addEventListener('click', event => {
    const button = event.target.closest('[data-discovery-open]');
    if (button) requestOpen(button.dataset.discoveryOpen);
  });
  window.AIThread.discovery = { open: requestOpen };
})();
