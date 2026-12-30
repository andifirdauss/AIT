(() => {
  'use strict';
  const { isEn, t, api, toast, escapeHtml, winFrame } = window.AIThread;
  const el = id => document.getElementById(id);

  const settings = el('cliSettings');
  const cardsBox = el('cliCards');
  const proxy = el('proxyUrl');
  const saveStatus = el('cliSaveStatus');
  const hubPath = '/api/hub/clients';
  const CLAUDE = 'claude-code';
  const hubModes = {
    knowledge: {
      name: 'Knowledge Hub',
      description: t('Baca pengetahuan proyek dan kirim laporan untuk ditinjau.', 'Read project knowledge and submit reports for review.')
    },
    database: {
      name: 'Database Hub',
      description: t('Baca skema, profil, dan sampel dari database yang diizinkan. Tidak dapat menulis.', 'Read schemas, profiles, and samples from allowed databases. No write access.')
    }
  };
  const cards = new Map();
  let projects = [];
  let projectsError;
  let legacyHub = false;

  // Card header logos keyed by integration id: product marks from LobeHub icons (MIT, @lobehub/icons-static-svg@1.95.1)
  // and oh-my-pi's own assets/icon.svg (MIT). Gradient ids are prefixed cli-logo- so they stay unique on the page; an
  // integration without a logo gets the first letter of its name in its brand color (site.css .cli-card[data-cli-brand]).
  const LOGOS = {
    'claude-code': '<svg viewBox="0 0 24 24" aria-hidden="true"><path fill="#D97757" fill-rule="evenodd" d="M20.998 10.949H24v3.102h-3v3.028h-1.487V20H18v-2.921h-1.487V20H15v-2.921H9V20H7.488v-2.921H6V20H4.487v-2.921H3V14.05H0V10.95h3V5h17.998v5.949zM6 10.949h1.488V8.102H6v2.847zm10.51 0H18V8.102h-1.49v2.847z"/></svg>',
    'oh-my-pi-provider': '<svg viewBox="0 0 120 90" aria-hidden="true"><rect x="10" y="8" width="100" height="12" rx="2" fill="currentColor"/><rect x="25" y="20" width="12" height="62" rx="2" fill="currentColor"/><rect x="75" y="20" width="12" height="45" rx="2" fill="currentColor"/><rect x="71" y="55" width="20" height="16" rx="3" fill="#f97316"/><rect x="76" y="59" width="3" height="8" rx="1" fill="#0d0d0d"/><rect x="82" y="59" width="3" height="8" rx="1" fill="#0d0d0d"/><circle cx="18" cy="14" r="2" fill="#f97316" opacity=".8"/><circle cx="102" cy="14" r="2" fill="#f97316" opacity=".8"/></svg>',
    codex: '<svg viewBox="0 0 24 24" aria-hidden="true"><defs><linearGradient id="cli-logo-codex" gradientUnits="userSpaceOnUse" x1="12" x2="12" y1="0" y2="24"><stop stop-color="#B1A7FF"/><stop offset=".5" stop-color="#7A9DFF"/><stop offset="1" stop-color="#3941FF"/></linearGradient></defs><path fill="url(#cli-logo-codex)" fill-rule="evenodd" d="M8.086.457a6.105 6.105 0 013.046-.415c1.333.153 2.521.72 3.564 1.7a.117.117 0 00.107.029c1.408-.346 2.762-.224 4.061.366l.063.03.154.076c1.357.703 2.33 1.77 2.918 3.198.278.679.418 1.388.421 2.126a5.655 5.655 0 01-.18 1.631.167.167 0 00.04.155 5.982 5.982 0 011.578 2.891c.385 1.901-.01 3.615-1.183 5.14l-.182.22a6.063 6.063 0 01-2.934 1.851.162.162 0 00-.108.102c-.255.736-.511 1.364-.987 1.992-1.199 1.582-2.962 2.462-4.948 2.451-1.583-.008-2.986-.587-4.21-1.736a.145.145 0 00-.14-.032c-.518.167-1.04.191-1.604.185a5.924 5.924 0 01-2.595-.622 6.058 6.058 0 01-2.146-1.781c-.203-.269-.404-.522-.551-.821a7.740 7.740 0 01-.495-1.283 6.110 6.110 0 01-.017-3.064.166.166 0 00.008-.074.115.115 0 00-.037-.064 5.958 5.958 0 01-1.380-2.202 5.196 5.196 0 01-.333-1.589 6.915 6.915 0 01.188-2.132c.450-1.484 1.309-2.648 2.577-3.493.282-.188.550-.334.802-.438.286-.120.573-.220.861-.304a.129.129 0 00.087-.087A6.016 6.016 0 015.635 2.310C6.315 1.464 7.132.846 8.086.457zm-.804 7.850a.848.848 0 00-1.473.842l1.694 2.965-1.688 2.848a.849.849 0 001.460.864l1.940-3.272a.849.849 0 00.007-.854l-1.940-3.393zm5.446 6.240a.849.849 0 000 1.695h4.848a.849.849 0 000-1.696h-4.848z"/></svg>',
    'gemini-cli': '<svg viewBox="0 0 24 24" aria-hidden="true"><defs><linearGradient id="cli-logo-gemini" gradientUnits="userSpaceOnUse" x1="24" x2="0" y1="6.587" y2="16.494"><stop stop-color="#EE4D5D"/><stop offset=".328" stop-color="#B381DD"/><stop offset=".476" stop-color="#207CFE"/></linearGradient></defs><path fill="url(#cli-logo-gemini)" d="M0 4.391A4.391 4.391 0 014.391 0h15.217A4.391 4.391 0 0124 4.391v15.217A4.391 4.391 0 0119.608 24H4.391A4.391 4.391 0 010 19.608V4.391z"/><path fill="#1E1E2E" fill-rule="evenodd" d="M19.74 1.444a2.816 2.816 0 012.816 2.816v15.48a2.816 2.816 0 01-2.816 2.816H4.26a2.816 2.816 0 01-2.816-2.816V4.26A2.816 2.816 0 014.26 1.444h15.48zM7.236 8.564l7.752 3.728-7.752 3.727v2.802l9.557-4.596v-3.866L7.236 5.763v2.801z"/></svg>',
    opencode: '<svg viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" fill-rule="evenodd" d="M16 6H8v12h8V6zm4 16H4V2h16v20z"/></svg>',
    'qwen-code': '<svg viewBox="0 0 24 24" aria-hidden="true"><defs><linearGradient id="cli-logo-qwen" x1="0%" x2="100%" y1="0%" y2="0%"><stop offset="0%" stop-color="#6336E7"/><stop offset="100%" stop-color="#6F69F7"/></linearGradient></defs><path fill="url(#cli-logo-qwen)" d="M12.604 1.34c.393.69.784 1.382 1.174 2.075a.18.18 0 00.157.091h5.552c.174 0 .322.11.446.327l1.454 2.57c.19.337.24.478.024.837-.26.43-.513.864-.76 1.3l-.367.658c-.106.196-.223.28-.04.512l2.652 4.637c.172.301.111.494-.043.77-.437.785-.882 1.564-1.335 2.34-.159.272-.352.375-.68.37-.777-.016-1.552-.01-2.327.016a.099.099 0 00-.081.05 575.097 575.097 0 01-2.705 4.74c-.169.293-.38.363-.725.364-.997.003-2.002.004-3.017.002a.537.537 0 01-.465-.271l-1.335-2.323a.09.09 0 00-.083-.049H4.982c-.285.03-.553-.001-.805-.092l-1.603-2.77a.543.543 0 01-.002-.54l1.207-2.12a.198.198 0 000-.197 550.951 550.951 0 01-1.875-3.272l-.79-1.395c-.16-.31-.173-.496.095-.965.465-.813.927-1.625 1.387-2.436.132-.234.304-.334.584-.335a338.3 338.3 0 012.589-.001.124.124 0 00.107-.063l2.806-4.895a.488.488 0 01.422-.246c.524-.001 1.053 0 1.583-.006L11.704 1c.341-.003.724.032.9.34zm-3.432.403a.06.06 0 00-.052.03L6.254 6.788a.157.157 0 01-.135.078H3.253c-.056 0-.07.025-.041.074l5.81 10.156c.025.042.013.062-.034.063l-2.795.015a.218.218 0 00-.2.116l-1.32 2.31c-.044.078-.021.118.068.118l5.716.008c.046 0 .08.02.104.061l1.403 2.454c.046.081.092.082.139 0l5.006-8.76.783-1.382a.055.055 0 01.096 0l1.424 2.53a.122.122 0 00.107.062l2.763-.02a.04.04 0 00.035-.02.041.041 0 000-.04l-2.9-5.086a.108.108 0 010-.113l.293-.507 1.12-1.977c.024-.041.012-.062-.035-.062H9.2c-.059 0-.073-.026-.043-.077l1.434-2.505a.107.107 0 000-.114L9.225 1.774a.06.06 0 00-.053-.031zm6.29 8.02c.046 0 .058.02.034.06l-.832 1.465-2.613 4.585a.056.056 0 01-.05.029.058.058 0 01-.05-.029L8.498 9.841c-.02-.034-.01-.052.028-.054l.216-.012 6.722-.012z"/></svg>'
  };
  const logoHtml = (name, brand) => `<span class="cli-logo" aria-hidden="true">${LOGOS[brand] || `<span class="cli-logo-text">${escapeHtml(name.charAt(0))}</span>`}</span>`;
  const proxyUrl = () => proxy.value.trim();
  const query = params => new URLSearchParams(params).toString();
  const loading = t('Memuat status…', 'Loading status…');
  const warning = message => `<div class="alert alert-warning small mt-2 mb-2" role="status">${escapeHtml(message)}</div>`;
  const fullPath = card => `/api/cli/${encodeURIComponent(card.cli.id)}`;

  async function load() {
    const [cliList, projectList, hubList, hubSettings] = await Promise.allSettled([
      api.get('/api/cli'), api.get('/api/projects'), api.get(hubPath), api.get('/api/hub/settings')
    ]);
    const clis = cliList.value?.clis ?? [];
    const cliById = new Map(clis.map(cli => [cli.id, cli]));
    const paired = new Set();
    for (const { id, name, fullCliId } of hubList.value ?? []) {
      cards.set(id, { id, name, fullCliId, cli: cliById.get(fullCliId) });
      if (fullCliId) paired.add(fullCliId);
    }
    for (const cli of clis) {
      if (!paired.has(cli.id)) cards.set(cli.id, { id: cli.id, name: cli.name, fullCliId: cli.id, cli });
    }
    projects = projectList.value ?? [];
    projectsError = projectList.reason;
    legacyHub = !!hubSettings.value?.legacyEnabled;
    el('cliLegacyHub').hidden = !legacyHub;
    proxy.value = cliList.value?.proxyBaseUrl ?? '';
    el('cliLoadErrors').innerHTML = [
      [cliList, t('Full AIT belum dapat dimuat.', 'Could not load Full AIT.')],
      [hubList, t('Akses Hub belum dapat dimuat.', 'Could not load Hub access.')]
    ].filter(([result]) => result.status === 'rejected')
      .map(([result, label]) => warning(`${label} ${result.reason.message}`)).join('');
    cardsBox.innerHTML = cards.size
      ? Array.from(cards.values(), cardShell).join('')
      : `<div class="col-12 text-secondary small">${t('Tidak ada klien yang dapat ditampilkan.', 'No clients to display.')}</div>`;
    renderHub(hubList.value ?? []);
    settings.disabled = false;
    refreshProxy();
  }

  function switchHtml(id, attributes, checked = false, disabled = false) {
    return `<div class="form-check form-switch mb-0 flex-shrink-0">
      <input class="form-check-input" type="checkbox" role="switch" id="${id}" ${attributes}${checked ? ' checked' : ''}${disabled ? ' disabled' : ''}>
    </div>`;
  }

  function modeRow(card, mode, label, description, detail = '') {
    const id = escapeHtml(card.id);
    const control = `sw-${id}-${mode}`;
    return `<div class="d-flex align-items-start justify-content-between gap-2 py-2 border-bottom">
      <div>
        <label class="fw-semibold" id="${control}-label" for="${control}">${label}</label>
        <div class="small text-body-secondary" id="${control}-help">${description}</div>
        ${detail}
      </div>
      ${switchHtml(control, `data-client="${id}" data-mode="${mode}" aria-labelledby="${control}-label cli-name-${id}" aria-describedby="${control}-help"`, false, true)}
    </div>`;
  }

  function cardShell(card) {
    const cli = card.cli;
    const id = escapeHtml(card.id);
    const fullHelp = !card.fullCliId
      ? t('Proxy Full AIT tidak didukung untuk klien ini.', 'The Full AIT proxy is not supported for this client.')
      : !cli
        ? t('Konfigurasi proxy belum dapat dimuat.', 'Could not load the proxy configuration.')
        : cli.id === 'codex'
          ? t('Global: pasang profil proxy untuk Codex CLI saja, bukan Codex Desktop.', 'Global: add the proxy profile for Codex CLI only, not Codex Desktop.')
          : cli.projectFile
            ? t('Global: gunakan proxy AIT di perangkat ini. Untuk pengaturan per proyek, buka rincian.', 'Global: use the AIT proxy on this device. For per-project settings, open the details.')
            : t('Global: tambahkan proxy AIT sebagai pilihan. Penyedia bawaan tetap tersedia.', 'Global: add the AIT proxy as an option. The original provider remains available.');
    return `<div class="col-md-6 col-xl-4">
      <section class="card h-100 cli-card" data-cli-brand="${id}" aria-labelledby="cli-name-${id}">
        <div class="card-header d-flex align-items-center gap-2">
          ${logoHtml(card.name, cli?.id || card.id)}
          <h2 class="h6 mb-0" id="cli-name-${id}">${escapeHtml(card.name)}</h2>
        </div>
        <div class="card-body pt-2">
          ${modeRow(card, 'full', 'Full AIT', fullHelp, cli ? `<div id="cli-state-${id}" class="cli-global-status small mt-1" role="status">${escapeHtml(loading)}</div>` : '')}
          ${Object.entries(hubModes).map(([mode, { name, description }]) => modeRow(card, mode, name, description)).join('')}
          ${cli ? `<div class="mt-2">${sectionHtml(`cli-full-${id}`, t('Rincian Full AIT', 'Full AIT details'),
            `<fieldset id="cli-config-${id}" aria-labelledby="sw-${id}-full-label" disabled>${escapeHtml(loading)}</fieldset>`)}
          ${cli.id === CLAUDE ? sectionHtml('cli-hooks', t('Hook: Context Keeper <span class="mono">/clear</span> &amp; pemulih secret', 'Hooks: Context Keeper <span class="mono">/clear</span> &amp; secret restorer'), hooksShell()) : ''}</div>` : ''}
        </div>
      </section>
    </div>`;
  }

  function sectionHtml(id, title, body) {
    return `<details class="cli-section border rounded mb-2" id="${id}">
      <summary class="small fw-semibold px-2 py-1">${title}</summary>
      <div class="px-2 pb-2">${body}</div>
    </details>`;
  }

  function renderHub(clients) {
    const byId = new Map(clients.map(client => [client.id, client]));
    for (const { id } of cards.values()) {
      const client = byId.get(id);
      for (const mode of Object.keys(hubModes)) {
        const input = el(`sw-${id}-${mode}`);
        input.checked = !!client?.[mode];
        input.disabled = !client || legacyHub;
        el(`sw-${id}-${mode}-help`).textContent = client ? hubModes[mode].description
          : t('Akses Hub tidak tersedia untuk klien ini.', 'Hub access is unavailable for this client.');
      }
    }
  }

  function stateHtml(enabled, currentBaseUrl, error) {
    if (error) return `<span class="text-danger small">${escapeHtml(error)}</span>`;
    if (enabled) return `<span class="badge text-bg-success">${t('Aktif', 'On')}</span>`;
    if (currentBaseUrl) return `<span class="badge text-bg-warning" title="${escapeHtml(currentBaseUrl)}">${t('Mengarah ke alamat lain', 'Points to another address')}</span>`;
    return `<span class="badge text-bg-secondary">${t('Nonaktif', 'Off')}</span>`;
  }

  function projectRows(card, statuses) {
    const byProject = new Map(statuses.map(status => [status.projectId, status]));
    const id = escapeHtml(card.id);
    const rows = projects.map(project => {
      const { name, rootPath, exists } = project;
      const status = byProject.get(project.id);
      const projectId = escapeHtml(project.id);
      const label = escapeHtml(isEn ? `Full AIT — ${card.name} in ${name}` : `Full AIT — ${card.name} di ${name}`);
      const statusId = `cli-project-state-${id}-${projectId}`;
      return `<tr>
        <td>${switchHtml(`sw-${id}-project-${projectId}`, `data-client="${id}" data-mode="full" data-project="${projectId}" aria-label="${label}" aria-describedby="${statusId}"`, status?.enabled, !exists || !status || !!status.error)}</td>
        <td class="text-break">${escapeHtml(name)}<div class="small text-secondary mono">${escapeHtml(status?.path || rootPath)}</div></td>
        <td class="text-end" id="${statusId}">${!exists
          ? stateHtml(false, null, t('Folder tidak ada', 'Folder missing'))
          : !status ? stateHtml(false, null, t('Status tidak tersedia', 'Status unavailable'))
            : stateHtml(status.enabled, status.currentBaseUrl, status.error)}</td>
      </tr>`;
    }).join('');
    return projects.length ? `<div class="small fw-semibold mt-2">${t('Per proyek', 'Per project')}</div>
      <div class="table-responsive mb-2"><table class="table table-sm align-middle mb-0"><tbody>${rows}</tbody></table></div>`
      : `<p class="small text-secondary">${t('Belum ada proyek terdaftar. Daftarkan di menu Proyek.', 'No project registered yet. Register one in the Project menu.')}</p>`;
  }

  function fullDetails(card, global, projectResult) {
    const cli = card.cli;
    const projectPanel = !cli.projectFile
      ? `<p class="small text-secondary mb-2">${t('Full AIT hanya tersedia secara global untuk CLI ini.', 'Full AIT is global-only for this CLI.')}</p>`
      : projectsError || projectResult.status === 'rejected'
        ? warning(`${t('Status per proyek belum dapat dimuat.', 'Could not load per-project status.')} ${(projectsError || projectResult.reason).message}`)
        : projectRows(card, projectResult.value);
    return `<p class="small text-secondary mb-2">${escapeHtml(cli.description)}</p>
      <div class="small text-secondary mono text-break mb-2">${escapeHtml(global.path)}</div>
      ${projectPanel}
      ${winFrame({
        id: `cli-preview-${card.id}`,
        title: isEn ? `What will be written · ${global.path}` : `Yang akan ditulis · ${global.path}`,
        minimized: true,
        className: 'mb-2',
        body: `<pre class="code-block">${escapeHtml(global.preview)}</pre>`
      })}
      ${cli.note ? `<p class="small text-secondary mb-0">${escapeHtml(cli.note)}</p>` : ''}`;
  }

  async function refreshFull(card, activation) {
    const revision = card.statusRevision = (card.statusRevision ?? 0) + 1;
    const input = el(`sw-${card.id}-full`);
    const box = el(`cli-config-${card.id}`);
    const state = el(`cli-state-${card.id}`);
    input.disabled = box.disabled = true;
    state.textContent = loading;
    const baseUrl = proxyUrl();
    const url = fullPath(card);
    const [global, statuses] = await Promise.allSettled([
      api.get(`${url}/status?${query({ scope: 'Global', proxyBaseUrl: baseUrl })}`),
      card.cli.projectFile && !projectsError ? api.get(`${url}/projects?${query({ proxyBaseUrl: baseUrl })}`) : null
    ]);
    if (revision !== card.statusRevision) return;
    if (global.status === 'rejected') {
      state.innerHTML = stateHtml(false, null, t('Status tidak tersedia', 'Status unavailable'));
      box.innerHTML = warning(global.reason.message);
      return;
    }
    input.checked = global.value.enabled;
    const activeProjects = statuses.value?.filter(status => status.enabled).length ?? 0;
    const projectState = activeProjects === 1 ? t('1 proyek aktif', '1 project on')
      : (isEn ? `${activeProjects} projects on` : `${activeProjects} proyek aktif`);
    state.innerHTML = `Global: ${stateHtml(global.value.enabled, global.value.currentBaseUrl)}${activeProjects ? ` · ${projectState}` : ''}`;
    const adapter = activation ?? global.value.adapter;
    if (adapter) {
      const note = document.createElement('div');
      note.className = `mt-1 text-break ${adapter.ready ? 'text-body-secondary' : 'text-warning-emphasis'}`;
      note.textContent = adapter.message;
      state.append(note);
    }
    box.innerHTML = fullDetails(card, global.value, statuses);
    input.disabled = box.disabled = false;
  }

  function refreshProxy() {
    for (const card of cards.values()) if (card.cli) refreshFull(card);
    refreshHooks();
  }

  async function save(control, action) {
    if (settings.disabled) return;
    const restoreFocus = document.activeElement === control;
    // Proxy, Hub, and hooks can write to the same client configuration. Hold the lock through confirmation and reload.
    settings.disabled = true;
    saveStatus.textContent = t('Menunggu perubahan pengaturan selesai.', 'Waiting for the settings change to finish.');
    try {
      await action();
    } catch (error) {
      toast(error.message, 'error');
    } finally {
      settings.disabled = false;
      saveStatus.textContent = '';
      if (restoreFocus && document.activeElement === document.body) el(control.id)?.focus({ preventScroll: true });
    }
  }

  async function saveFull(input, card, enabled) {
    const { cli } = card;
    const projectId = input.dataset.project || null;
    if (enabled) {
      const project = projectId && projects.find(item => item.id === projectId);
      const prompt = project
        ? (isEn ? `Use the AIT proxy for ${cli.name} in project “${project.name}”?` : `Gunakan proxy AIT untuk ${cli.name} di proyek “${project.name}”?`)
        : cli.projectFile
          ? (isEn ? `Enable Full AIT globally for ${cli.name}? Sessions using the global configuration will use the AIT proxy.` : `Aktifkan Full AIT secara global untuk ${cli.name}? Sesi yang memakai konfigurasi global akan menggunakan proxy AIT.`)
          : (isEn ? `Enable Full AIT globally for ${cli.name}?` : `Aktifkan Full AIT secara global untuk ${cli.name}?`);
      const detail = cli.adapter ? `${cli.description}\n\n${cli.note}` : cli.description;
      if (!await window.AIThread.ui.confirmAction(`${prompt}\n\n${detail}`, t('Aktifkan Full AIT', 'Enable Full AIT'))) return;
    }
    let result;
    try {
      result = await api.put(`${fullPath(card)}/toggle`, { scope: projectId ? 'Project' : 'Global', projectId, enabled, proxyBaseUrl: proxyUrl() });
      toast(enabled ? `${t('Konfigurasi Full AIT disimpan.', 'Full AIT configuration saved.')} ${result.adapter?.message ?? cli.note ?? ''}`.trim()
        : t('Konfigurasi Full AIT untuk cakupan ini dilepas. Buka sesi baru agar berlaku.', 'Full AIT configuration removed for this scope. Open a new session for it to apply.'),
        !enabled ? 'info' : result.adapter?.ready === false ? 'warning' : 'success');
    } finally {
      await refreshFull(card, result?.adapter);
      if (cli.id === CLAUDE) await refreshHooks();
    }
  }

  async function saveHub(card, mode, enabled) {
    const { name, description } = hubModes[mode];
    if (enabled) {
      const prompt = isEn ? `Enable ${name} for ${card.name} on this device?` : `Aktifkan ${name} untuk ${card.name} di perangkat ini?`;
      const config = t('AIT akan mengatur koneksi MCP untuk proyek terdaftar yang memenuhi syarat tanpa mengganti penyedia model klien.', 'AIT will configure MCP for eligible registered projects without changing the client’s model provider.');
      if (!await window.AIThread.ui.confirmAction(`${prompt}\n\n${config}\n${description}`, t('Aktifkan', 'Enable'))) return;
    }
    try {
      renderHub(await api.put(`${hubPath}/${encodeURIComponent(card.id)}`, { mode, enabled }));
    } catch (error) {
      const clients = await api.get(hubPath).catch(() => null);
      if (clients) renderHub(clients);
      throw error;
    }
    toast(enabled ? (isEn ? `${name} enabled for ${card.name}.` : `${name} diaktifkan untuk ${card.name}.`)
      : (isEn ? `${name} disabled for ${card.name}.` : `${name} dinonaktifkan untuk ${card.name}.`), enabled ? 'success' : 'info');
  }

  cardsBox.addEventListener('change', event => {
    const input = event.target.closest('input[data-client][data-mode]');
    if (!input) return;
    const { client, mode } = input.dataset;
    const enabled = input.checked;
    input.checked = !enabled;
    const card = cards.get(client);
    save(input, () => mode === 'full' ? saveFull(input, card, enabled) : saveHub(card, mode, enabled));
  });

  proxy.addEventListener('change', refreshProxy);

  // --- Claude Code: Context Keeper /clear hooks (independent of the proxy toggle) ---

  function hooksShell() {
    const options = ['<option value="">Global — ~/.claude/settings.json</option>']
      .concat(projects.filter(p => p.exists).map(p => `<option value="${escapeHtml(p.id)}">${escapeHtml(p.name)} — .claude/settings.local.json</option>`));
    const target = `<label class="visually-hidden" for="hooksTarget">${t('Cakupan hook Claude Code', 'Claude Code hook scope')}</label>
      <select class="form-select form-select-sm mb-2" id="hooksTarget">${options.join('')}</select>
      ${projectsError ? warning(t('Daftar proyek belum dapat dimuat.', 'Could not load the project list.')) : ''}
      <div class="alert small" id="hooksStatus" role="status">${escapeHtml(loading)}</div>`;
    return (isEn ? `<p class="small text-secondary">
        Official Claude Code HTTP hooks (<span class="mono">SessionEnd</span> + <span class="mono">SessionStart</span>). When you run
        <span class="mono">/clear</span>, AIT summarizes the old session and puts the summary into the new one. It also works for sessions
        <em>not</em> routed through the proxy.
      </p>
      <p class="small text-secondary">
        The <span class="mono">PreToolUse</span> hook restores secrets: the model only sees the placeholder <span class="mono">{{AIT_SECRET:…}}</span>,
        and before Claude Code runs Edit/Write/Bash, AIT replaces that placeholder with the real value (you are still asked to confirm).
        Placeholders it does not know are refused, so they are never written to a file as they are.
      </p>
      ${target}
      ${winFrame({
        id: 'cli-hooks-preview',
        title: 'Hook block that will be written',
        minimized: true,
        className: 'mb-2',
        body: '<pre class="code-block" id="hooksPreview"></pre>'
      })}
      <div class="d-flex gap-2">
        <button type="button" class="btn btn-primary btn-sm" id="btnApplyHooks">Install hooks</button>
        <button type="button" class="btn btn-outline-danger btn-sm" id="btnRevertHooks">Remove hooks</button>
      </div>
      <p class="small text-secondary mt-2 mb-0">
        After <span class="mono">/clear</span>, Claude Code waits at most about 40 seconds for the summary. AIT must be running;
        if it is not, the new session still starts, without a summary.
      </p>` : `<p class="small text-secondary">
        Hook HTTP resmi Claude Code (<span class="mono">SessionEnd</span> + <span class="mono">SessionStart</span>). Saat Anda menjalankan
        <span class="mono">/clear</span>, AIT meringkas sesi lama dan menyisipkannya ke sesi baru. Berlaku juga untuk sesi yang
        <em>tidak</em> diarahkan ke proxy.
      </p>
      <p class="small text-secondary">
        Hook <span class="mono">PreToolUse</span> memulihkan secret: model hanya melihat placeholder <span class="mono">{{AIT_SECRET:…}}</span>,
        dan sebelum Claude Code menjalankan Edit/Write/Bash, AIT mengganti placeholder itu dengan nilai aslinya (Anda tetap diminta konfirmasi).
        Placeholder yang tidak dikenali akan ditolak, supaya tidak tertulis ke file apa adanya.
      </p>
      ${target}
      ${winFrame({
        id: 'cli-hooks-preview',
        title: 'Blok hook yang akan ditulis',
        minimized: true,
        className: 'mb-2',
        body: '<pre class="code-block" id="hooksPreview"></pre>'
      })}
      <div class="d-flex gap-2">
        <button type="button" class="btn btn-primary btn-sm" id="btnApplyHooks">Pasang hook</button>
        <button type="button" class="btn btn-outline-danger btn-sm" id="btnRevertHooks">Lepas hook</button>
      </div>
      <p class="small text-secondary mt-2 mb-0">
        Setelah <span class="mono">/clear</span>, Claude Code menunggu ringkasan maksimal ±40 detik. AIT harus berjalan;
        bila tidak, sesi baru tetap dimulai tanpa ringkasan.
      </p>`);
  }

  const hooksTarget = () => el('hooksTarget')?.value || '';
  const hooksBody = () => ({
    scope: hooksTarget() ? 'Project' : 'User',
    projectId: hooksTarget() || null,
    proxyBaseUrl: proxyUrl(),
    timeoutMs: null
  });

  function renderHooks(status) {
    const box = el('hooksStatus');
    box.classList.remove('alert-success', 'alert-secondary', 'alert-warning');
    if (status.installed) {
      box.classList.add('alert-success');
      box.innerHTML = (isEn ? `✓ /clear hook and secret restorer installed.<br><span class="mono">${escapeHtml(status.path)}</span>` : `✓ Hook /clear dan pemulih secret terpasang.<br><span class="mono">${escapeHtml(status.path)}</span>`);
    } else if (status.installedBaseUrl) {
      box.classList.add('alert-warning');
      box.innerHTML = (isEn ? `Hook of an older version or to another address: <span class="mono">${escapeHtml(status.installedBaseUrl)}</span> — install again to update it.<br><span class="mono">${escapeHtml(status.path)}</span>` : `Hook versi lama atau ke alamat lain: <span class="mono">${escapeHtml(status.installedBaseUrl)}</span> — pasang ulang untuk memperbarui.<br><span class="mono">${escapeHtml(status.path)}</span>`);
    } else {
      box.classList.add('alert-secondary');
      box.innerHTML = (isEn ? `Not installed: <span class="mono">${escapeHtml(status.path)}</span>` : `Belum terpasang: <span class="mono">${escapeHtml(status.path)}</span>`);
    }
    el('hooksPreview').textContent = status.previewJson;
  }

  let hooksRevision = 0;
  async function refreshHooks() {
    const box = el('hooksStatus');
    if (!box) return;
    const revision = ++hooksRevision;
    const apply = el('btnApplyHooks');
    const revert = el('btnRevertHooks');
    apply.disabled = revert.disabled = true;
    box.className = 'alert alert-secondary small';
    box.textContent = loading;
    el('hooksPreview').textContent = '';
    const body = hooksBody();
    const params = { scope: body.scope, baseUrl: body.proxyBaseUrl };
    if (body.projectId) params.projectId = body.projectId;
    try {
      const status = await api.get(`/api/settings/claude/hooks?${query(params)}`);
      if (revision === hooksRevision) renderHooks(status);
    } catch (error) {
      if (revision === hooksRevision) {
        box.className = 'alert alert-warning small';
        box.textContent = error.message;
      }
    } finally {
      if (revision === hooksRevision) apply.disabled = revert.disabled = false;
    }
  }

  cardsBox.addEventListener('change', event => {
    if (event.target.id === 'hooksTarget') refreshHooks();
  });

  cardsBox.addEventListener('click', event => {
    const button = event.target.closest('#btnApplyHooks, #btnRevertHooks');
    if (!button) return;
    const apply = button.id === 'btnApplyHooks';
    save(button, async () => {
      renderHooks(await api.post(`/api/settings/claude/hooks/${apply ? 'apply' : 'revert'}`, hooksBody()));
      toast(apply ? t('Hook /clear terpasang. Berlaku untuk sesi Claude Code berikutnya.', '/clear hook installed. It applies to the next Claude Code sessions.') : t('Hook /clear AIT dilepas.', 'AIT /clear hook removed.'), apply ? 'success' : 'info');
    });
  });

  load();
})();
