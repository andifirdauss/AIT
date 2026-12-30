(() => {
  'use strict';
  const { api, t, isEn, escapeHtml } = window.AIThread;

  // Setup also accepts CLI-only engines. This path specifically needs a provider behind 9router.
  const routerReady = s => s.isOnline && s.apiKeyValid !== false && s.modelCount > 0;
  const routerStatus = () => api.get('/api/router/status?refresh=true');
  const pipeline = () => api.get('/api/nodes/pipeline');

  async function cliStatus(cli, projectId, proxyBaseUrl) {
    const get = scope => {
      const query = new URLSearchParams({ scope, proxyBaseUrl });
      if (scope === 'Project') query.set('projectId', projectId);
      return api.get(`/api/cli/${encodeURIComponent(cli.id)}/status?${query}`);
    };
    const [global, project] = await Promise.all([
      get('Global'), cli.projectFile && projectId ? get('Project') : null
    ]);
    // Gemini reads the first .env only. A project URL also takes precedence over a global one.
    const overrides = project?.enabled || project?.currentBaseUrl || (cli.id === 'gemini-cli' && project?.fileExists);
    const active = project?.enabled ? 'Project' : global.enabled && !overrides ? 'Global' : null;
    return { Global: global, Project: project, active, overrides };
  }

  async function selectedCli({ cli, projectId }) {
    if (!cli) return false;
    const list = await api.get('/api/cli');
    const selected = list.clis.find(c => c.id === cli);
    return !!selected && !!(await cliStatus(selected, projectId, list.proxyBaseUrl)).active;
  }

  async function status(state) {
    const [router, model, cli] = await Promise.all([
      routerStatus().then(routerReady).catch(() => false),
      Promise.all([pipeline(), api.get('/api/nodes')]).then(([p, nodes]) => p.isReady &&
        nodes.some(n => n.isActive && n.role === 'Planner' && !/^cli:/i.test(n.model))).catch(() => false),
      selectedCli(state).catch(() => false)
    ]);
    return { router, model, cli };
  }

  const consent = text => `<label class="form-check mb-3">
    <input type="checkbox" class="form-check-input" name="consent" required>
    <span class="form-check-label">${text}</span></label>`;
  const submit = text => `<button type="submit" class="btn btn-primary">${text}</button>`;

  async function draw(id, host, state, done) {
    host.innerHTML = '<form><fieldset></fieldset><div class="small mt-2 text-break" role="status"></div></form>';
    const form = host.querySelector('form');
    const fields = form.querySelector('fieldset');
    const message = form.querySelector('[role="status"]');
    async function run(label, action) {
      if (fields.disabled) return;
      fields.disabled = true;
      message.classList.remove('text-danger');
      message.textContent = label;
      try {
        message.textContent = (await action()) || '';
      } catch (error) {
        message.classList.add('text-danger');
        message.textContent = error.message;
      } finally {
        fields.disabled = false;
      }
    }
    let saveAction;
    form.onsubmit = event => {
      event.preventDefault();
      if (!saveAction) return;
      return run(t('Memeriksa dan menyimpan…', 'Checking and saving…'), async () => {
        const patch = await saveAction();
        if (form.isConnected) await done(patch);
      });
    };
    const editor = { fields, inputs: form.elements, run, save(action) { saveAction = action; } };
    await run(t('Memuat…', 'Loading…'), () => ({ router: drawRouter, model: drawModel, cli: drawCli })[id](editor, state));
  }

  function dashboardUrl(value) {
    try {
      const url = new URL(value.trim().replace(/\/+$/, '').replace(/\/v1$/i, ''));
      if (['http:', 'https:'].includes(url.protocol) && !url.username && !url.password && !url.search && !url.hash) return url;
    } catch {
      // An address being typed may be incomplete.
    }
    return null;
  }

  async function drawRouter({ fields, inputs, run, save }) {
    const [settings, current] = await Promise.all([api.get('/api/settings'), routerStatus()]);
    fields.innerHTML = `<label class="form-label" for="basicRouterUrl">${t('Alamat 9router', '9router address')}</label>
      <input id="basicRouterUrl" class="form-control mb-2" type="url" name="address" required>
      <div class="mb-3" data-start>
        <button class="btn btn-outline-secondary" type="button">${t('Jalankan 9router', 'Start 9router')}</button>
        <div class="form-text">${t('AIT akan memasang 9router di komputer ini jika belum ada.', 'AIT will install 9router on this computer if needed.')}</div>
      </div>
      <p><a target="_blank" rel="noopener noreferrer">${t('Buka 9router', 'Open 9router')}</a> · ${t('Di menu Providers, masuk dengan akun AI Anda. Setelah terhubung, kembali ke sini.', 'Sign in with your AI account under Providers. When connected, return here.')}</p>
      <label class="form-label" for="basicRouterKey">${t('Kunci API', 'API key')}</label>
      <input id="basicRouterKey" class="form-control" type="password" name="key" autocomplete="new-password">
      <div class="form-text mb-3" data-key></div>
      ${consent(t('Kirim API key tersimpan ke alamat baru ini.', 'Send the saved API key to this new address.'))}
      ${submit(t('Uji dan simpan', 'Test and save'))}`;
    const link = fields.querySelector('a');
    const start = fields.querySelector('[data-start]');
    let saved = dashboardUrl(settings.nineRouterBaseUrl);
    let hasKey = settings.hasNineRouterApiKey;
    let online = current.isOnline;
    inputs.address.value = settings.nineRouterBaseUrl;
    function update() {
      const url = dashboardUrl(inputs.address.value);
      const changed = url?.href !== saved?.href;
      link.hidden = !url;
      if (url) link.href = url.href;
      start.hidden = online || changed || !url || !/^(localhost|127(?:\.\d+){3}|\[::1\])$/.test(url.hostname);
      fields.querySelector('[data-key]').textContent = hasKey
        ? t('Kosongkan untuk memakai API key tersimpan.', 'Leave blank to use the saved API key.')
        : t('Jika diperlukan, salin dari menu API Keys di 9router.', 'If required, copy it from API Keys in 9router.');
      inputs.consent.checked = false;
      inputs.consent.disabled = inputs.consent.parentElement.hidden = !url || !hasKey || !changed || !!inputs.key.value.trim();
    }
    inputs.address.oninput = inputs.key.oninput = update;
    update();
    start.querySelector('button').onclick = () => run(t('Menjalankan 9router…', 'Starting 9router…'), async () => {
      const result = await api.post('/api/router/start');
      if (!result.isOnline) throw new Error(result.message);
      online = true;
      update();
      return result.message;
    });
    save(async () => {
      const url = dashboardUrl(inputs.address.value);
      if (!url) throw new Error(t('Masukkan alamat HTTP atau HTTPS 9router.', 'Enter the HTTP or HTTPS address of 9router.'));
      const result = await api.post('/api/setup/router', { baseUrl: url.href, apiKey: inputs.key.value.trim() || null });
      if (!result.saved) {
        if (url.href === saved?.href) online = result.status.isOnline;
        update();
        throw new Error(result.message);
      }
      saved = url;
      online = result.status.isOnline;
      hasKey = result.status.hasApiKey;
      inputs.key.value = '';
      update();
      if (!routerReady(result.status)) throw new Error(result.status.error || result.message);
    });
  }

  async function drawModel({ fields, inputs, save }) {
    const [all, nodes] = await Promise.all([api.get('/api/router/models?refresh=true'), api.get('/api/nodes')]);
    const models = all.filter(m => !/^cli:/i.test(m.id.trim()));
    if (!models.length) throw new Error(t('Belum ada model. Hubungkan akun di 9router lalu buka kembali langkah ini.', 'No models yet. Connect an account in 9router, then reopen this step.'));

    // Match SetupService by name and role. Keep existing optional roles instead of turning any off.
    const named = { ToolsNode: 'Tools Node', ContextKeeper: 'Context Keeper' };
    const preset = role => nodes.find(n => n.role === role && n.name.toLowerCase() === `AIT ${named[role] || role}`.toLowerCase());
    const planner = preset('Planner');
    const selected = planner?.model;
    const enabled = role => {
      const node = preset(role);
      return node?.manualIsActive ?? node?.isActive;
    };
    const options = {
      toolsNode: enabled('ToolsNode') ?? !planner,
      contextKeeper: enabled('ContextKeeper') ?? !planner,
      reviewer: enabled('Reviewer') ?? false,
      tester: enabled('Tester') ?? false
    };
    fields.innerHTML = `<label class="form-label" for="basicModel">${t('Model dari 9router', 'Model from 9router')}</label>
      <select class="form-select mb-2" id="basicModel" name="model" required>
        <option value="">${t('Pilih model', 'Choose a model')}</option>
        ${models.map(m => `<option value="${escapeHtml(m.id)}"${m.id === selected ? ' selected' : ''}>${escapeHtml(m.id)}</option>`).join('')}
      </select>
      <p class="small text-secondary">${nodes.some(n => n.manualIsActive != null)
        ? t('Grup node aktif. Preset ini mengubah model node preset, bukan anggota atau prioritas grup.', 'A node group is active. This preset changes preset node models, not group membership or priorities.')
        : t('AIT memakai satu model untuk merencanakan, menjalankan, dan merangkum tugas di semua proyek.', 'AIT uses one model to plan, carry out and summarize tasks across all projects.')}</p>
      ${nodes.length ? consent(t('Saya setuju AIT membuat atau memperbarui node preset dan penugasan alat. Preset bisa diprioritaskan di atas node lain. Node buatan sendiri tidak diubah.', 'I agree to create or update preset nodes and tool assignments. Presets may take priority over other nodes. Custom nodes stay unchanged.')) : ''}
      ${submit(t('Terapkan model', 'Apply model'))}`;
    save(async () => {
      const model = inputs.model.value;
      await api.post('/api/setup/preset', { strongModel: model, cheapModel: model, ...options });
      const result = await pipeline();
      if (!result.isReady) throw new Error(result.issues.join(' ') || t('Node belum siap.', 'Nodes are not ready yet.'));
    });
  }

  async function drawCli({ fields, inputs, run, save }, { cli, projectId }) {
    const { clis, proxyBaseUrl } = await api.get('/api/cli');
    fields.innerHTML = `<label class="form-label" for="basicCli">${t('CLI yang Anda gunakan', 'The CLI you use')}</label>
      <select class="form-select mb-3" id="basicCli" name="cli" required>
        <option value="">${t('Pilih CLI', 'Choose a CLI')}</option>
        ${clis.map(c => `<option value="${escapeHtml(c.id)}"${c.id === cli ? ' selected' : ''}>${escapeHtml(c.name)}</option>`).join('')}
      </select>
      <div data-details></div>`;
    const details = fields.querySelector('[data-details]');
    async function load() {
      save(null);
      details.replaceChildren();
      const selected = clis.find(c => c.id === inputs.cli.value);
      if (!selected) return;
      const info = await cliStatus(selected, projectId, proxyBaseUrl);
      const project = t('Hanya proyek ini', 'This project only');
      const global = t('Global — semua proyek', 'Global — all projects');
      const scopeNote = info.overrides
        ? t('Pengaturan proyek ini mengesampingkan pengaturan global.', 'Project settings take precedence over global settings here.')
        : info.Project && info.Global.enabled ? t('Koneksi global sudah aktif. Menulis pengaturan proyek tidak mematikannya.', 'A global connection is already active. Writing project settings will not turn it off.') : '';
      details.innerHTML = `<p class="small text-secondary">${escapeHtml(selected.description)} ${escapeHtml(selected.note)}</p>
        <label class="form-label" for="basicScope">${t('Terapkan untuk', 'Apply to')}</label>
        <select id="basicScope" name="scope" class="form-select mb-2">
          ${info.Project ? `<option value="Project">${project}</option>` : ''}
          <option value="Global"${info.overrides ? ' disabled' : ''}>${global}</option>
        </select>
        ${scopeNote ? `<p class="small text-secondary">${scopeNote}</p>` : ''}
        <div data-target></div>`;
      if (info.active) inputs.scope.value = info.active;
      function target() {
        const scope = inputs.scope.value;
        const current = info[scope];
        const label = current.enabled ? t('Terhubung ke AIT', 'Connected to AIT')
          : current.currentBaseUrl ? t('Mengarah ke alamat lain', 'Points to another address') : t('Belum terhubung', 'Not connected yet');
        const destination = escapeHtml(proxyBaseUrl);
        const permission = scope === 'Project'
          ? (isEn ? `Allow AIT to set up ${destination} for this project only.` : `Izinkan AIT mengatur koneksi ke ${destination} untuk proyek ini saja.`)
          : (isEn ? `Allow AIT to set up ${destination} in the global CLI configuration for all projects.` : `Izinkan AIT mengatur koneksi ke ${destination} di konfigurasi global CLI untuk semua proyek.`);
        const configure = !current.enabled || current.adapter?.ready === false;
        details.querySelector('[data-target]').innerHTML = `<p class="small text-break">${label}<br>${escapeHtml(current.path)}</p>
          ${current.adapter ? `<p class="small text-break">${escapeHtml(current.adapter.message)}</p>` : ''}
          ${configure ? consent(permission) : ''}
          ${submit(configure ? t('Hubungkan ke AIT', 'Connect to AIT') : t('Gunakan CLI ini', 'Use this CLI'))}`;
        save(async () => {
          const applied = configure ? await api.put(`/api/cli/${encodeURIComponent(selected.id)}/toggle`, {
            scope, projectId: scope === 'Project' ? projectId : null, enabled: true, proxyBaseUrl
          }) : null;
          const connected = applied ? applied.enabled : (await cliStatus(selected, projectId, proxyBaseUrl)).active === scope;
          if (!connected) throw new Error(t('CLI belum terhubung. Periksa konfigurasinya.', 'CLI is not connected. Check its configuration.'));
          if (applied?.adapter) window.AIThread.toast(applied.adapter.message, applied.adapter.ready ? 'success' : 'warning');
          return { cli: selected.id };
        });
      }
      inputs.scope.onchange = target;
      target();
    }
    inputs.cli.onchange = () => run(t('Memeriksa CLI…', 'Checking CLI…'), load);
    await load();
  }

  window.AIThread.basicCli = { status, draw };
})();
