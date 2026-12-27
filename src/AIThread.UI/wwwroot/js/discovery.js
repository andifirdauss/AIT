(() => {
  'use strict';
  const { api, t, escapeHtml: esc, debounce, toast } = window.AIThread;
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
  const projects = new Map();
  let started = false, ready = false, prompted = false, pending = [], report, returnFocus, busy = false, revision = 0;
  let requestedId;
  const visible = () => dialog.classList.contains('show');
  const reviewing = row => row.status === 'pending' || row.status === 'missing';
  const action = (name, text, style = 'outline-secondary') =>
    `<button type="button" class="btn btn-sm btn-${style}" data-action="${name}">${text}</button>`;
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

  function edge(row, index) {
    const { sourceName, hint, depth, cycle, targetName, targetId, candidates, shared, shareContext } = row;
    const target = projects.get(targetId);
    const path = target?.rootPath || (candidates.length === 1 ? candidates[0].path : '');
    const evidence = hint.kind !== 'team' ? hint.evidence : hint.evidence === 'matched'
      ? t('Kontrak cocok', 'Matching contract') : t('Dikonfirmasi tim', 'Confirmed by team');
    const description = targetName || target?.name || (candidates.length
      ? `${t('Kandidat', 'Candidates')}: ${candidates.length}` : '');
    const color = row.status === 'linked' ? 'success' : reviewing(row) ? 'warning' : 'secondary';
    return `<details data-discovery-row="${index}">
      <summary><span class="discovery-edge">
        <span><span class="text-secondary">${esc(sourceName)} →</span> <strong>${esc(hint.name)}</strong></span>
        <span class="small text-secondary">${t('Tingkat', 'Depth')} ${depth}${cycle ? ' · ' + t('Siklus', 'Cycle') : ''}
          · ${esc(kinds[hint.kind] || hint.kind)} · ${esc(evidence)}</span>
        ${description ? `<span class="small">${esc(description)}</span>` : ''}
        ${path ? `<span class="small mono text-secondary">${esc(path)}</span>` : ''}
        ${hint.remote ? `<span class="small mono">${esc(hint.remote)}</span>` : ''}
        ${shareContext ? `<span class="small">${t('Konteks diizinkan', 'Context allowed')}</span>` : ''}
        ${shared ? `<span class="small">${t('Metadata dibagikan ke tim', 'Metadata shared with the team')}</span>` : ''}
      </span><span class="badge text-bg-${color}">${esc(statuses[row.status])}</span></summary>
      <div class="discovery-editor small"></div></details>`;
  }

  function localEditor(row, index) {
    const candidates = row.candidates.map((item, i) => `<label class="mb-2">
      <input type="radio" class="form-check-input me-1" name="candidate" value="${i}">
      <strong>${esc(item.name)}</strong> · ${item.projectId ? t('Terdaftar', 'Registered') : t('Folder lokal', 'Local folder')}
      · ${esc(item.reason)}${item.matches ? ` · ${t('Kecocokan', 'Matches')}: ${item.matches}` : ''}
      <span class="d-block mono text-secondary">${esc(item.path)}</span></label>`).join('');
    const registered = [...projects.values()].filter(p => p.id !== row.sourceId && p.exists);
    return `<form autocomplete="off">
      <p class="mb-2">${t('Pilih kandidat, proyek terdaftar, atau folder lokal. AIT hanya menghubungkan repositori yang Anda konfirmasi.', 'Choose a candidate, registered project or local folder. AIT only links the repository you confirm.')}</p>
      ${candidates}
      <label>${t('Proyek terdaftar', 'Registered project')}
        <select name="targetId" class="form-select form-select-sm mt-1">
          <option value="">${t('Pilih proyek…', 'Choose a project…')}</option>
          ${registered.map(p => `<option value="${p.id}">${esc(p.name)} · ${esc(p.rootPath)}</option>`).join('')}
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

  function render(data, previous) {
    report = data;
    el('Project').textContent = report.projectName;
    el('Root').textContent = projects.get(report.projectId)?.rootPath || '';
    const count = report.links.filter(reviewing).length;
    el('Summary').textContent = report.links.length
      ? `${t('Integrasi', 'Integrations')}: ${report.links.length} · ${statuses.pending}: ${count}. ${t('Buka baris untuk meninjau bukti dan memilih repositori.', 'Expand a row to review evidence and choose a repository.')}`
      : t('Belum ada integrasi yang terdeteksi. Pindai ulang untuk memeriksa kode lokal.', 'No integrations detected yet. Rescan to check local code.');
    el('Partial').hidden = !report.partial;
    later.hidden = !report.pending;
    renderLocations();
    el('Rows').innerHTML = report.links.map(edge).join('');
    el('Report').hidden = false;
    const index = previous ? report.links.findIndex(r => r.sourceId === previous.sourceId && r.hint.name === previous.hint.name) : -1;
    if (index >= 0) el('Rows').children[index].querySelector('summary').focus();
    else if (!previous && count === 1) el('Rows').children[report.links.findIndex(reviewing)].open = true;
  }

  el('Rows').addEventListener('toggle', event => {
    const item = event.target;
    if (!item.open || !item.hasAttribute('data-discovery-row')) return;
    const body = item.querySelector('.discovery-editor');
    const index = item.dataset.discoveryRow;
    if (!body.hasChildNodes()) body.innerHTML = editor(report.links[index], index);
  }, true);

  function choose(input) {
    const form = input.form;
    if (!form) return;
    // Consent belongs to the selected repository, not every future selection in this row.
    form.querySelectorAll('input[type=checkbox]').forEach(box => { box.checked = false; });
    if (input.name !== 'candidate') form.querySelectorAll('[name=candidate]').forEach(r => { r.checked = false; });
    if (input.name !== 'path') form.elements.path.value = '';
    if (input.name !== 'targetId') form.elements.targetId.value = '';
  }
  el('Rows').addEventListener('submit', event => event.preventDefault());
  el('Rows').addEventListener('input', ({ target }) => {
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

  async function request(button, section, row) {
    const key = button.dataset.action;
    const data = { action: key, sourceId: row?.sourceId ?? report.projectId, name: row?.hint.name ?? report.projectName };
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
      const candidate = radio && row.candidates[radio.value];
      const id = candidate?.projectId || value('targetId');
      if (id) data.targetId = id;
      else data.path = candidate?.path || value('path');
      if (!id && !data.path) throw new Error(t('Pilih satu repositori atau masukkan lokasi folder.', 'Choose one repository or enter a folder path.'));
      data.shareContext = checked('shareContext');
      data.shareTeam = checked('shareTeam');
      prompt = `${t('Hubungkan dan periksa repositori lokal ini?', 'Link and inspect this local repository?')}\n${row.sourceName} → ${row.hint.name}\n${candidate?.path || projects.get(id)?.rootPath || data.path}`;
      if (data.shareContext) prompt += '\n' + t('Izinkan penggunaan cuplikan memori.', 'Allow memory excerpts.');
      if (data.shareTeam) prompt += '\n' + t('Bagikan metadata ke registri tim.', 'Share metadata with the team registry.');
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
    const button = event.target.closest('[data-action]');
    if (!button) return;
    const section = button.closest('[data-discovery-row]');
    const row = section && report.links[section.dataset.discoveryRow];
    try {
      const body = await request(button, section, row);
      if (!body) return;
      working(true);
      status(body.action === 'clone' ? t('Mengklon…', 'Cloning…') : t('Memproses…', 'Working…'));
      const result = await api.post(`${endpoint}/${report.projectId}`, body);
      if (body.action === 'later') return modal.hide();
      if (body.action === 'workspace') el('Workspace').value = '';
      if (body.action === 'workspace' || body.action === 'search') dialog.querySelector('.discovery-picker')?.remove();
      if (body.action === 'link' || body.action === 'clone' || body.action === 'scan') {
        // The command succeeded even if the optional path lookup fails. Never suggest repeating a clone.
        try { await loadProjects(); } catch (error) { toast(error.message, 'warning'); }
      }
      working(false);
      if (visible()) {
        render(result, row);
        status(t('Laporan diperbarui.', 'Report updated.'));
        if (button.isConnected) button.focus();
      }
    } catch (error) {
      if (visible()) status(error.message, true);
      else toast(error.message, 'error');
    } finally {
      working(false);
      if (requestedId) next();
    }
  });

  async function open(id) {
    if (visible() && dialog.classList.contains('win-docked')) dialog.querySelector('.win-min').click();
    if (busy || (visible() && report?.projectId === id)) return;
    if (!visible()) returnFocus = document.activeElement;
    prompted = true;
    report = null;
    el('Queue').hidden = el('Report').hidden = later.hidden = true;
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
    const id = requestedId || (!prompted && (pending.includes(window.projectId) ? window.projectId : pending[0]));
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
    if (!ready || document.hidden || prompted) return;
    const current = ++revision;
    try {
      const ids = await api.get(endpoint);
      if (current !== revision) return;
      const dashboard = document.getElementById('dashboard');
      const currentProject = dashboard?.querySelector('[data-discovery-open]')?.dataset.discoveryOpen;
      pending = document.body.classList.contains('basic') ? ids.filter(id => !dashboard?.hidden && id === currentProject) : ids;
      next();
    } catch { /* Retry on the next discovery event or page visit. Manual opening reports errors. */ }
  }

  dialog.addEventListener('shown.bs.modal', () => el('Title').focus());
  dialog.addEventListener('hidden.bs.modal', () => {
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
  document.addEventListener('aithread:discovery', debounce(refresh));
  document.addEventListener('visibilitychange', () => { if (requestedId) next(); else refresh(); });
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
