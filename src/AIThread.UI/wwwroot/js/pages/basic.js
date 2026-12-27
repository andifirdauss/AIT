(() => {
  'use strict';
  const { t, isEn, api, toast, recoveryError, escapeHtml: esc, basicCli, basicDashboard, projectBrowser } = window.AIThread;
  const el = id => document.getElementById(id);
  const memoryUrl = '/api/settings/memory-storage';
  const key = 'aithread.basic';
  const steps = {
    profile: [t('Kenalkan diri', 'Your profile'), t('Nama untuk catatan proyek dan izin akses.', 'Set a name for project notes and review privacy.')],
    project: [t('Pilih proyek', 'Choose a project'), t('Pilih folder tempat Anda bekerja.', 'Choose the folder you work in.')],
    memory: [t('Memori proyek', 'Project memory'), t('Simpan pengetahuan di komputer ini.', 'Keep project knowledge on this computer.')],
    desktop: [t('Hubungkan aplikasi', 'Connect your app'), t('Beri AI akses ke konteks proyek ini.', 'Give your AI context for this project.')],
    router: [t('Masuk ke 9router', 'Sign in to 9router'), t('Hubungkan akun AI Anda.', 'Connect your AI account.')],
    model: [t('Pilih model AI', 'Choose an AI model'), t('Satu model untuk semua tahap tugas.', 'Use one model for every stage of a task.')],
    cli: [t('Hubungkan CLI', 'Connect your CLI'), t('Pilih alat yang Anda pakai di terminal.', 'Choose the tool you use in your terminal.')]
  };
  const icon = name => `<svg class="b-icon" aria-hidden="true"><use href="#b-${name}"/></svg>`;
  const appLabels = { claude: 'Claude Desktop', codex: 'Codex', cursor: 'Cursor', files: t('File proyek', 'Project files') };
  let state;
  try { state = JSON.parse(localStorage.getItem(key)); } catch { /* use in-memory navigation */ }
  if (!state || typeof state !== 'object') state = {};
  let page, data, revision = 0, returnPage, stopDashboard;
  const pages = ['language', 'welcome', 'choice', 'setup', 'editor', 'dashboard'];
  function remember(patch) {
    Object.assign(state, patch);
    try { localStorage.setItem(key, JSON.stringify(state)); } catch { /* the current session still works */ }
  }
  function showError(error, retry) {
    const box = el('basicError');
    box.textContent = recoveryError(error, t('AIT tidak dapat memuat langkah ini.', 'AIT could not load this step.'), t('Periksa koneksi, lalu coba lagi.', 'Check the connection, then try again.'));
    if (retry) {
      const button = document.createElement('button');
      button.textContent = t('Coba lagi', 'Try again');
      button.onclick = retry;
      box.append(button);
    }
    box.hidden = false;
  }
  const loading = `<p class="text-center muted" role="status">${t('Memeriksa kesiapan…', 'Checking your setup…')}</p>`;
  const order = () => ['profile', 'project', 'memory', ...(state.path === 'cli' ? ['router', 'model', 'cli'] : ['desktop'])];
  const disabled = value => value ? 'disabled' : '';
  const read = id => el(id).value.trim();
  function show(name) {
    ++revision;
    stopDashboard?.();
    stopDashboard = null;
    if (page === 'editor') el('editor').replaceChildren();
    if (page === 'dashboard') el('dashboard').replaceChildren();
    page = name;
    for (const id of pages) el(id).hidden = id !== name;
    el('basicError').hidden = true;
    el('basicBack').hidden = name === 'dashboard' || name === 'language' && !returnPage;
    el('securityNoticeOpen').hidden = name === 'language' || name === 'welcome';
    el('changeLanguage').hidden = name === 'language' || name === 'editor';
    el('basicProgress').hidden = name === 'dashboard';
    [...el('basicProgress').children].forEach((dot, i) => dot.classList.toggle('current', i === Math.min(3, pages.indexOf(name))));
    el('basicMain').focus({ preventScroll: true });
    window.scrollTo(0, 0);
  }
  async function go(name) {
    if (!['desktop', 'cli'].includes(state.path) && ['setup', 'dashboard', 'editor'].includes(name)) name = 'choice';
    if (name === 'editor' && !state.step) name = 'setup';
    show(name);
    remember({ page: name });
    if (!['setup', 'dashboard', 'editor'].includes(name)) return;
    if (name !== 'editor') el(name).innerHTML = loading;
    const request = revision;
    try {
      const current = await load();
      if (revision !== request) return;
      data = current;
      if (name === 'dashboard' && !data.project) return go('setup');
      if (name === 'dashboard') {
        stopDashboard = basicDashboard.open(el(name), data, () => go('setup'));
      } else if (name === 'editor') {
        edit(state.step);
      } else grid();
    } catch (error) {
      if (revision !== request) return;
      el(name).replaceChildren();
      showError(error, () => go(name));
    }
  }
  el('changeLanguage').onclick = () => { returnPage = page; show('language'); };
  el('basicBack').onclick = () => {
    const target = page === 'language' ? returnPage : pages[pages.indexOf(page) - 1];
    returnPage = null;
    go(target);
  };
  for (const button of document.querySelectorAll('[data-language]')) {
    button.onclick = async () => {
      const language = button.dataset.language;
      el('language').inert = true;
      try {
        await api.put('/api/settings/language', { language });
        const next = returnPage || 'welcome';
        returnPage = null;
        if (language === document.documentElement.lang) return go(next);
        remember({ page: next });
        location.reload();
      } catch (error) { showError(error, () => go('language')); }
      finally { el('language').inert = false; }
    };
  }
  el('welcomeNext').onclick = () => go('choice');
  for (const button of document.querySelectorAll('[data-path]')) {
    button.onclick = () => { remember({ path: button.dataset.path }); go('setup'); };
  }

  function storageInfo(storage) {
    const levels = ['short', 'long', 'business'];
    const local = levels.every(level => {
      const { provider, database } = storage[level + 'Memory'];
      if (provider === 'Sqlite') return /^[A-Za-z]:[\\/]/.test(database);
      return provider === 'Default' && document.body.dataset[level === 'short' ? 'localCache' : 'localDb'] === 'yes';
    });
    const live = levels.every(level => storage[level + 'Status'].connected);
    const available = levels.every(level => {
      const status = storage[level + 'Status'];
      return status.connected || status.localReplica;
    });
    return { local, live, available };
  }

  async function load() {
    const { path, projectId } = state;
    const [security, profile, projects, storage, cli] = await Promise.all([
      api.get('/api/security'), api.get('/api/business/settings'), api.get('/api/projects'),
      api.get(memoryUrl), path === 'cli' ? basicCli.status(state) : null
    ]);
    const project = projects.find(p => p.id === projectId && p.exists);
    const hub = path === 'desktop' && project ? await api.get(`/api/hub/${project.id}`) : null;
    const links = hub?.enabled ? Object.keys(appLabels).filter(k => hub[k === 'files' ? 'filesReady' : k + 'Linked']) : [];
    const memory = storageInfo(storage);
    const name = profile.developerName || profile.gitUserName;
    const ready = {
      profile: !!name && !!security.noticeAcknowledgedAt,
      project: !!project, memory: memory.available, ...cli
    };
    if (!cli) ready.desktop = !!links.length && Object.keys(appLabels).every(k => !hub[k] || links.includes(k));
    return { path, project, projects, name, profile, security, memory, hub, ready, apps: links.map(k => appLabels[k]).join(', ') };
  }

  function grid() {
    const { ready, project, name, memory, apps } = data;
    const list = order();
    const next = list.find(id => !ready[id]);
    const total = list.length;
    const count = list.filter(id => ready[id]).length;
    const progress = isEn ? `${count} of ${total} steps complete` : `${count} dari ${total} langkah selesai`;
    const columns = total <= 4 ? 2 : Math.ceil(total / 2);
    const info = {
      profile: ready.profile ? name : null,
      project: project?.name,
      desktop: apps,
      memory: !memory.available ? t('Penyimpanan belum tersedia.', 'Storage is unavailable.')
        : !memory.live ? t('Salinan lokal tersedia saat offline.', 'A local copy is available offline.')
        : memory.local ? t('Tersimpan di komputer ini.', 'Stored on this computer.')
        : t('Penyimpanan lama tetap digunakan.', 'Keeping your existing storage.')
    };
    const cards = list.map((id, index) => {
      const blocked = id === 'desktop' && !(ready.project && ready.profile && ready.memory) || id === 'model' && !ready.router || id === 'cli' && !(ready.project && ready.model && ready.router && ready.profile && ready.memory);
      const label = blocked ? t('Selesaikan langkah sebelumnya', 'Finish the earlier steps') : ready[id] ? t('Selesai', 'Done') : t('Siapkan', 'Set up');
      return `<button data-step="${id}" class="step-card ${id === next ? 'next' : ready[id] ? 'ready' : ''}" ${disabled(blocked)}>
        <span class="step-card-top"><span class="b-tile">${icon(id)}</span><small>${String(index + 1).padStart(2,'0')}</small></span>
        <strong>${steps[id][0]}</strong><span class="step-summary" title="${esc(info[id] || steps[id][1])}">${esc(info[id] || steps[id][1])}</span>
        <span class="step-state">${label}${blocked ? '' : icon(ready[id] ? 'check' : 'arrow')}</span></button>`;
    }).join('');
    el('setup').innerHTML = `<div class="step-header"><div><h1>${next ? t('Siapkan AIT', 'Set up AIT') : t('Semua sudah siap', 'You’re all set')}</h1>
      <p>${state.path === 'cli' ? '9router + CLI' : t('Memori untuk AI desktop', 'Memory for desktop AI')}</p></div>
      <button class="text-action" id="changePath">${t('Ganti cara kerja', 'Change workflow')}</button></div>
      <div class="step-grid" style="--columns:${columns}">${cards}</div>
      <div class="step-footer"><div class="progress-info"><label for="stepsDone">${progress}</label><progress id="stepsDone" value="${count}" max="${total}"></progress></div>
      <div class="action-row"><button id="checkSetup" class="text-action">${t('Periksa lagi', 'Check again')}</button>
      <button id="basicNext" class="btn btn-primary">${next ? t('Lanjutkan', 'Continue') : t('Buka dasbor', 'Open dashboard')} ${icon('arrow')}</button></div></div>`;
    if (project) {
      const offer = document.createElement('div');
      offer.hidden = true;
      el('setup').querySelector('.step-footer').before(offer);
      window.AIThread.learningOffer(offer, [project]);
    }
    el('changePath').onclick = () => go('choice');
    el('checkSetup').onclick = () => go('setup');
    el('basicNext').onclick = () => next ? edit(next) : go('dashboard');
    for (const card of el('setup').querySelectorAll('[data-step]')) card.onclick = () => edit(card.dataset.step);
  }

  function edit(id) {
    remember({ page: 'editor', step: id });
    show('editor');
    const list = order();
    el('editor').innerHTML = `<div class="basic-surface"><div class="eyebrow">${t('Langkah', 'Step')} ${list.indexOf(id) + 1} / ${list.length}</div>
      <h1>${steps[id][0]}</h1><div id="stepForm"></div></div>`;
    const host = el('stepForm');
    const done = async patch => {
      if (!host.isConnected) return;
      remember({ step: null, ...(patch || {}) });
      await go('setup');
    };
    el('editor').setAttribute('aria-label', steps[id][0]);
    const editor = { profile, project, memory, desktop }[id];
    if (!editor) return basicCli.draw(id, host, state, done);
    const form = document.createElement('form');
    host.append(form);
    const save = editor(form);
    if (!save) return;
    form.onsubmit = async event => {
      event.preventDefault();
      el('basicError').hidden = true;
      form.inert = true;
      el('basicBack').disabled = true;
      try { await done(await save()); }
      catch (error) { if (host.isConnected) showError(error); }
      finally { form.inert = false; el('basicBack').disabled = false; }
    };
  }
  const submit = label => `<button type="submit" class="btn btn-primary">${label}</button>`;
  function profile(form) {
    const security = data.security;
    form.innerHTML = `<label class="form-label" for="basicName">${t('Nama Anda', 'Your name')}</label>
      <input class="form-control" id="basicName" maxlength="200" required autocomplete="name" value="${esc(data.name || data.profile.effectiveDeveloperName)}">
      <p class="form-text">${t('Nama ini ditampilkan pada catatan yang Anda setujui.', 'This name appears on the notes you approve.')}</p>
      <div class="hint ${security.maskingEnabled ? '' : 'caution'}">${security.maskingEnabled ? t('AIT menyamarkan data sensitif yang dikenali. Selalu periksa apa yang Anda bagikan.', 'AIT masks secrets it recognizes. Always check what you share.') : t('Penyamaran data sensitif nonaktif. Periksa privasi sebelum berbagi.', 'Secret masking is off. Review privacy settings before sharing.')}
      ${t('Konteks proyek dapat dikirim ke penyedia AI. Gunakan hanya layanan yang diizinkan organisasi Anda.', 'Project context may reach the AI provider. Use only services your organization allows.')}
      <button class="text-action" type="button" id="readPrivacy">${t('Baca tentang privasi', 'Read about privacy')}</button></div>
      ${submit(t('Saya mengerti, simpan', 'I understand, save'))}`;
    el('readPrivacy').onclick = () => el('securityNoticeOpen').click();
    return async () => {
      const name = read('basicName');
      if (data.name !== name) await api.put('/api/business/developer', { name });
      if (!security.noticeAcknowledgedAt) await api.post('/api/security/acknowledge');
    };
  }

  function project(form) {
    form.innerHTML = `<p class="muted">${t('Pilih proyek yang sudah terdaftar atau tambahkan folder tepercaya.', 'Select a registered project or add a trusted folder.')}</p>
      <label for="basicProject" class="form-label">${t('Proyek di AIT', 'Projects in AIT')}</label>
      <select id="basicProject" class="form-select mb-3"></select>
      <label for="basicPath" class="form-label">${t('Folder baru', 'New folder')}</label>
      <input id="basicPath" class="form-control" placeholder="C:\\Projects\\MyApp">
      <div class="action-row mt-4"><button class="btn btn-outline-secondary" type="button" id="basicBrowse">${t('Telusuri folder', 'Browse folders')}</button>${submit(t('Gunakan proyek', 'Use project'))}</div>`;
    const picker = el('basicProject');
    const folder = el('basicPath');
    function populate(projects, selected) {
      picker.replaceChildren(new Option(t('Pilih proyek…', 'Choose a project…'), ''));
      for (const p of projects) {
        const option = new Option(`${p.name} · ${p.rootPath}`, p.id);
        option.disabled = !p.exists;
        picker.add(option);
      }
      picker.value = selected || '';
      folder.required = !picker.value;
    }
    populate(data.projects, data.project?.id);
    picker.onchange = () => { folder.value = ''; folder.required = !picker.value; };
    folder.oninput = () => { if (folder.value) picker.value = ''; folder.required = !picker.value; };
    el('basicBrowse').onclick = () => projectBrowser.open({ startPath: folder.value.trim(), onRegistered: async () => {
      const projects = await api.get('/api/projects').catch(error => { toast(recoveryError(error, t('Daftar proyek tidak dapat diperbarui.', 'The project list could not be refreshed.'), t('Periksa koneksi, lalu buka kembali pemilih folder.', 'Check the connection, then reopen the folder picker.')), 'error'); return null; });
      if (!projects || !form.isConnected) return;
      const added = projects.filter(p => !data.projects.some(old => p.id === old.id));
      data.projects = projects;
      folder.value = '';
      populate(projects, added.length === 1 ? added[0].id : null);
      bootstrap.Modal.getInstance(el('browseModal')).hide();
    }});
    return async () => {
      const id = picker.value || (await api.post('/api/projects', { path: folder.value.trim() })).id;
      return { projectId: id };
    };
  }

  function memory(form) {
    const { local, live, available } = data.memory;
    form.innerHTML = `<p>${local ? t('AIT menyimpan catatan kerja, memori jangka panjang, dan wiki bisnis di komputer ini. Tidak perlu menyiapkan server.', 'AIT keeps working notes, long-term memory and your business wiki on this computer. No server setup needed.')
      : t('AIT sudah memiliki pengaturan penyimpanan khusus. Beralih ke Basic tidak mengubahnya.', 'AIT already has custom storage. Switching to Basic leaves it in place.')}</p>
      ${!live ? `<div class="hint caution">${available ? t('Koneksi terputus. Anda bisa bekerja dengan salinan lokal.', 'You can keep working with an offline copy.') : t('Penyimpanan belum tersedia. Periksa koneksi atau pilih penyimpanan lokal.', 'Storage is unavailable. Check your connection or choose local storage.')}</div>` : ''}
      ${!local || !available ? `<div class="hint">${t('Beralih ke penyimpanan lokal berlaku untuk semua proyek. AIT mencoba menyalin data yang tersedia. Data lama tetap di tempatnya, tetapi sinkronisasi tim berhenti.', 'Local storage applies to all projects. AIT tries to copy available data. The original data stays in place, but team sync stops.')}</div>
        <label class="form-check mb-3"><input class="form-check-input" type="checkbox" required>${t('Saya setuju mengganti penyimpanan untuk semua proyek.', 'I agree to change storage for all projects.')}</label>` : ''}
      <div class="action-row">${!local || !available ? submit(t('Gunakan penyimpanan lokal', 'Use local storage')) : ''}
      <button type="button" id="keepStorage" class="btn btn-outline-secondary">${available ? t('Pertahankan pengaturan', 'Keep settings') : t('Periksa lagi', 'Check again')}</button></div>`;
    el('keepStorage').onclick = () => go('setup');
    if (local && available) return;
    return async () => {
      const store = { provider: 'Sqlite' };
      const result = await api.put(memoryUrl, { shortMemory: store, longMemory: store, businessMemory: store, copyExistingData: true });
      for (const warning of result.warnings) toast(warning, 'warning');
    };
  }

  function desktop(form) {
    const { hub, project } = data;
    const tips = {
      claude: t('Tambahkan proyek ke pengaturan Claude Desktop.', 'Add the project to Claude Desktop settings.'),
      codex: t('Tambahkan koneksi di .codex/config.toml untuk proyek tepercaya ini. Klien Codex lain juga dapat menggunakannya.', 'Add a connection in .codex/config.toml for this trusted project. Other Codex clients may use it too.'),
      cursor: t('Pasang koneksi, aturan proyek, dan notifikasi awal prompt.', 'Set up the connection, project rules and prompt notifications.'),
      files: t('Tanpa konektor: AIT menyimpan konteks tanpa enkripsi di .aithread/context dan membaca laporan di .aithread/inbox. Jangan masukkan ke Git.', 'Without a connector: AIT writes unencrypted context in .aithread/context and reads reports in .aithread/inbox. Keep these files out of Git.')
    };
    form.innerHTML = `<p>${t('Pilih aplikasi yang boleh membaca memori dan mengusulkan catatan untuk', 'Choose apps that may read memory and propose notes for')} <strong>${esc(project.name)}</strong>. ${t('Login Anda tidak berubah.', 'Your sign-in stays as it is.')}</p>
      ${Object.entries(appLabels).map(([id, label]) => `<label class="choice-check"><input class="form-check-input" type="checkbox" name="${id}" ${hub.enabled && hub[id] ? 'checked' : ''}><span>${label}<small>${tips[id]}</small></span></label>`).join('')}
      <p class="form-text">${t('AIT memantau perubahan file proyek. Laporan perlu persetujuan Anda sebelum masuk ke memori. Setelah menyimpan, buka kembali aplikasi Anda.', 'AIT watches project files. Reports need your approval before they enter memory. Reopen your app after saving.')}</p>
      ${hub.warnings.map(w => `<p class="hint caution">${esc(w)}</p>`).join('')}
      ${submit(t('Setuju dan hubungkan', 'Agree and connect'))}`;
    return async () => {
      const selected = Object.fromEntries(Object.keys(appLabels).map(id => [id, form.elements[id].checked]));
      if (!Object.values(selected).some(Boolean)) throw new Error(t('Pilih aplikasi atau file proyek.', 'Choose an app or project files.'));
      const result = await api.put(`/api/hub/${project.id}`, {
        ...selected, notifications: !hub.enabled || hub.notifications,
        desktopBudgetTokens: hub.desktopBudgetTokens, fileBudgetChars: hub.fileBudgetChars, autoRefresh: hub.autoRefresh
      });
      if (!Object.keys(selected).every(k => !selected[k] || result[k === 'files' ? 'filesReady' : k + 'Linked'])) {
        throw new Error(result.warnings.join(' ') || t('Satu atau beberapa koneksi belum siap.', 'One or more connections are not ready.'));
      }
      for (const notice of result.warnings) toast(notice, 'info');
    };
  }
  go(pages.includes(state.page) ? state.page : 'language');
})();
