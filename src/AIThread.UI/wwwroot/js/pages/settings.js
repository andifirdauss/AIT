(() => {
  'use strict';
  const { locale, isEn, t, api, toast, escapeHtml, fmt, stream, debounce, renderRouterPill, routerKeyState } = window.AIThread;
  const { pager } = window.AIThread.ui;
  const el = id => document.getElementById(id);
  let settings = null;

  function fill(s) {
    settings = s;
    el('routerUrl').value = s.nineRouterBaseUrl;
    el('routerKey').value = '';
    el('routerKeyClear').checked = false;
    el('routerKeyHint').textContent = s.hasNineRouterApiKey
      ? (isEn ? `Stored encrypted: ${s.nineRouterApiKeyMasked}` : `Tersimpan terenkripsi: ${s.nineRouterApiKeyMasked}`)
      : t('Belum ada key. Salin dari dashboard 9router (menu API Keys) bila "Require API key" aktif.', 'No key yet. Copy it from the 9router dashboard (API Keys menu) when "Require API key" is on.');
    el('proxyKey').value = s.proxyApiKey || '';
    el('orchestrationEnabled').checked = s.orchestrationEnabled;
    el('streamProgress').checked = s.streamProgressToClient;
    el('plannerCanAsk').checked = s.plannerCanAsk;
    el('commandToolEnabled').checked = s.commandToolEnabled;
    el('commandTimeout').value = s.commandTimeoutSeconds;
    el('gitPublishEnabled').checked = s.gitPublishEnabled;
    el('webFetchEnabled').checked = s.webFetchEnabled;
    el('silentNotifications').checked = s.silentNotifications;
    el('earlyExecution').checked = s.earlyExecution;
    el('plannerMaxSteps').value = s.plannerMaxSteps;
    el('executorMaxRetries').value = s.executorMaxRetries;
    el('maxParallelTasks').value = s.maxParallelTasks;
    el('requestTimeout').value = s.requestTimeoutSeconds;
    el('buildEnabled').checked = s.buildEnabled;
    el('buildTimeout').value = s.buildTimeoutSeconds;
    el('maxFixRounds').value = s.maxFixRounds;
  }

  async function loadModels(selected) {
    const select = el('passthroughModel');
    let html = t('<option value="">Otomatis — model node Wrapper</option>', '<option value="">Automatic — the Wrapper node model</option>');
    try {
      const models = await api.get('/api/router/models');
      if (selected && !models.some(m => m.id === selected)) html += `<option value="${escapeHtml(selected)}">${escapeHtml(selected)}</option>`;
      html += models.map(m => `<option value="${escapeHtml(m.id)}">${m.isCombo ? '[combo] ' : ''}${escapeHtml(m.id)}</option>`).join('');
    } catch {
      if (selected) html += `<option value="${escapeHtml(selected)}">${escapeHtml(selected)}</option>`;
    }
    select.innerHTML = html;
    select.value = selected || '';
  }

  async function load() {
    try {
      const s = await api.get('/api/settings');
      fill(s);
      await Promise.all([loadModels(s.passthroughModel), showStoredStatus()]);
    } catch (error) {
      toast(error.message, 'error');
    }
  }

  // Status of the saved configuration, so a missing or rejected key is visible without pressing Test.
  async function showStoredStatus() {
    try {
      el('routerTestResult').innerHTML = routerResultHtml(await api.get('/api/router/status?refresh=true'), false);
    } catch {
      // Test koneksi remains available.
    }
  }

  function routerResultHtml(r, keyTypedButNotSaved) {
    if (!r.isOnline) return `<span class="text-danger">✕ Offline — ${escapeHtml(r.error || '')}</span>`;
    const [keyText, keyProblem] = routerKeyState(r);
    const key = keyProblem ? `<span class="text-danger">${keyText}</span>` : keyText;
    const unsaved = keyTypedButNotSaved && !keyProblem
      ? t(' · <span class="text-warning">key ini belum disimpan — klik Simpan pengaturan</span>', ' · <span class="text-warning">this key is not saved yet — click Save settings</span>')
      : '';
    return `<span class="text-success">✓ Online</span> · ${r.latencyMs} ms · ${r.modelCount} model · ${r.comboCount} combo · ${key}${unsaved}`;
  }

  el('btnTestRouter').addEventListener('click', async () => {
    el('routerTestResult').innerHTML = (isEn ? '<span class="text-secondary">Testing…</span>' : '<span class="text-secondary">Menguji…</span>');
    const typedKey = el('routerKey').value.trim() || null;
    try {
      const r = await api.post('/api/settings/test-router', { baseUrl: el('routerUrl').value.trim(), apiKey: typedKey });
      el('routerTestResult').innerHTML = routerResultHtml(r, typedKey !== null);
    } catch (error) {
      el('routerTestResult').innerHTML = `<span class="text-danger">${escapeHtml(error.message)}</span>`;
    }
  });

  el('btnGenerateKey').addEventListener('click', () => {
    const bytes = new Uint8Array(24);
    crypto.getRandomValues(bytes);
    el('proxyKey').value = 'ait-' + Array.from(bytes, b => b.toString(16).padStart(2, '0')).join('');
    toast(t('Key baru dibuat. Simpan pengaturan, lalu matikan dan aktifkan lagi CLI di menu CLI agar key baru tertulis.', 'New key created. Save the settings, then turn the CLI off and on again in the CLI menu so the new key is written.'), 'info');
  });

  // --- Tabs ---

  const tabButtons = Array.from(document.querySelectorAll('#settingTabs [data-bs-toggle="tab"]'));

  function showTab(name) {
    const button = tabButtons.find(b => b.dataset.tab === name);
    if (button) bootstrap.Tab.getOrCreateInstance(button).show();
  }

  // The Skill tab moved to its own menu; old /Setting#skills links land there.
  if (location.hash === '#skills') location.replace('/Skill');

  // The hash keeps the open tab across reloads and lets other pages link to e.g. /Setting#telegram.
  tabButtons.forEach(button => button.addEventListener('shown.bs.tab', () => {
    history.replaceState(null, '', `#${button.dataset.tab}`);
  }));
  showTab(location.hash.slice(1));

  // The form is novalidate because the browser cannot report an invalid field inside a hidden tab;
  // open that field's tab first, then let the browser show its message.
  function revealInvalidField(form) {
    const invalid = Array.from(form.elements).find(f => f.willValidate && !f.checkValidity());
    if (!invalid) return false;
    const pane = invalid.closest('.tab-pane');
    if (pane) showTab(tabButtons.find(b => b.dataset.bsTarget === `#${pane.id}`)?.dataset.tab);
    invalid.reportValidity();
    return true;
  }

  el('settingForm').addEventListener('submit', async event => {
    event.preventDefault();
    if (revealInvalidField(event.currentTarget)) return;
    const body = {
      nineRouterBaseUrl: el('routerUrl').value.trim(),
      nineRouterApiKey: el('routerKey').value.trim() || null,
      clearNineRouterApiKey: el('routerKeyClear').checked,
      proxyApiKey: el('proxyKey').value.trim() || null,
      passthroughModel: el('passthroughModel').value || null,
      orchestrationEnabled: el('orchestrationEnabled').checked,
      streamProgressToClient: el('streamProgress').checked,
      plannerCanAsk: el('plannerCanAsk').checked,
      plannerMaxSteps: Number(el('plannerMaxSteps').value),
      executorMaxRetries: Number(el('executorMaxRetries').value),
      maxParallelTasks: Number(el('maxParallelTasks').value),
      requestTimeoutSeconds: Number(el('requestTimeout').value),
      buildEnabled: el('buildEnabled').checked,
      buildTimeoutSeconds: Number(el('buildTimeout').value),
      maxFixRounds: Number(el('maxFixRounds').value),
      commandToolEnabled: el('commandToolEnabled').checked,
      commandTimeoutSeconds: Number(el('commandTimeout').value),
      gitPublishEnabled: el('gitPublishEnabled').checked,
      webFetchEnabled: el('webFetchEnabled').checked,
      silentNotifications: el('silentNotifications').checked,
      earlyExecution: el('earlyExecution').checked
    };
    try {
      fill(await api.put('/api/settings', body));
      toast(t('Pengaturan tersimpan.', 'Settings saved.'));
      try {
        // The save already re-checked 9router with the stored key; show that instead of the stale test result.
        const status = await api.get('/api/router/status');
        renderRouterPill(status);
        el('routerTestResult').innerHTML = routerResultHtml(status, false);
      } catch {
        el('routerTestResult').innerHTML = '';
      }
      await loadModels(settings.passthroughModel);
    } catch (error) {
      toast(error.message, 'error');
    }
  });

  // --- Penyimpanan memory ---

  const memoryPrefixes = ['stm', 'ltm', 'bzm'];
  const memoryLevels = { stm: 'Short', ltm: 'Long', bzm: 'Business' };
  const sqlFields = ['server', 'database', 'credentials', 'options'];
  const memoryProviders = {
    Default: {
      fields: [],
      help: {
        stm: t('Server Garnet (protokol Redis) yang berjalan di dalam AIT — tanpa instalasi apa pun.', 'A Garnet server (Redis protocol) running inside AIT — nothing to install.'),
        ltm: t('Tabel LongMemories di database utama AIT (ConnectionStrings:Default) — hanya di komputer ini.', 'The LongMemories table in the main AIT database (ConnectionStrings:Default) — on this computer only.'),
        bzm: t('Tabel BusinessPages di database utama AIT — hanya di komputer ini. Pilih database bersama agar wiki dibangun dari semua developer.', 'The BusinessPages table in the main AIT database — on this computer only. Choose a shared database so the wiki is built from every developer.')
      }
    },
    Redis: {
      fields: sqlFields, port: 6379, database: [(isEn ? 'Database (index, optional)' : 'Database (indeks, opsional)'), '0'], options: 'ssl=true',
      help: t('Redis, Valkey, atau server berprotokol Redis lain. Username hanya untuk ACL Redis 6+; kosongkan bila tidak dipakai.', 'Redis, Valkey or another Redis-protocol server. Username is only for Redis 6+ ACL; leave it empty when not used.')
    },
    SqlServer: {
      fields: sqlFields, port: 1433, database: ['Database', 'AIThreadMemory'], options: 'Encrypt=True',
      help: t('Username kosong = Windows authentication. Port kosong = port default; untuk named instance tulis host\\INSTANCE dan kosongkan port.', 'Empty username = Windows authentication. Empty port = default port; for a named instance write host\\INSTANCE and leave the port empty.')
    },
    PostgreSql: {
      fields: sqlFields, port: 5432, database: ['Database', 'aithread'], options: 'SSL Mode=Require',
      help: t('Database dibuat otomatis bila belum ada dan user punya hak CREATEDB.', 'The database is created automatically when missing and the user has the CREATEDB right.')
    },
    MySql: {
      fields: sqlFields, port: 3306, database: ['Database', 'aithread'], options: 'SslMode=Required',
      help: t('MySQL 8+. Database dibuat otomatis bila belum ada dan user punya hak CREATE.', 'MySQL 8+. The database is created automatically when missing and the user has the CREATE right.')
    },
    Oracle: {
      fields: sqlFields, port: 1521, database: ['Service name', 'FREEPDB1'], options: 'Pooling=false',
      help: t('Easy Connect host:port/service. Tabel dibuat di schema milik user yang login.', 'Easy Connect host:port/service. Tables are created in the schema of the logged-in user.')
    },
    Sqlite: {
      fields: ['database'], database: [(isEn ? 'Database file' : 'File database'), '%LOCALAPPDATA%\\AIThread\\memory.db'],
      help: t('File lokal, dibuat otomatis. Kosongkan untuk lokasi default. Cocok bila AIT hanya dipakai di satu komputer.', 'Local file, created automatically. Leave empty for the default location. Fits when AIT is used on one computer only.')
    }
  };
  let memoryStorage = null;

  const memEl = (prefix, name) => el(prefix + name);

  function applyMemoryProvider(prefix) {
    const provider = memEl(prefix, 'Provider').value;
    const info = memoryProviders[provider] || memoryProviders.Default;
    document.querySelectorAll(`.memory-store[data-prefix="${prefix}"] [data-field]`).forEach(field => {
      field.hidden = !info.fields.includes(field.dataset.field);
    });
    memEl(prefix, 'Help').textContent = typeof info.help === 'string' ? info.help : info.help[prefix];
    memEl(prefix, 'Port').placeholder = info.port ? String(info.port) : '';
    if (info.database) {
      memEl(prefix, 'DatabaseLabel').textContent = info.database[0];
      memEl(prefix, 'Database').placeholder = info.database[1];
    }
    memEl(prefix, 'Options').placeholder = info.options || '';
    memEl(prefix, 'OptionsHint').textContent = provider === 'Redis'
      ? (isEn ? 'StackExchange.Redis options, comma separated.' : 'Opsi StackExchange.Redis, dipisah koma.')
      : t('Keyword connection string, dipisah titik koma. Menimpa isian di atas.', 'Connection string keywords, separated by semicolons. They override the fields above.');
    memEl(prefix, 'TestResult').innerHTML = '';
  }

  function memoryStatusHtml(status) {
    const local = !status.connected && status.localReplica;
    const color = local || status.syncConflicts ? 'warning' : status.connected ? 'success' : 'danger';
    const label = local ? t('Salinan lokal', 'Local copy') : status.connected ? t('Terhubung', 'Connected') : t('Tidak terhubung', 'Not connected');
    return `<span class="badge text-bg-${color}">${label}</span> <span class="text-secondary">${escapeHtml(status.description)}</span>`;
  }

  function fillMemoryStorage(m) {
    memoryStorage = m;
    const stores = { stm: [m.shortMemory, m.shortStatus], ltm: [m.longMemory, m.longStatus], bzm: [m.businessMemory, m.businessStatus] };
    for (const prefix of memoryPrefixes) {
      const [store, status] = stores[prefix];
      memEl(prefix, 'Provider').value = store.provider;
      memEl(prefix, 'Host').value = store.host || '';
      memEl(prefix, 'Port').value = store.port ?? '';
      memEl(prefix, 'Database').value = store.database || '';
      memEl(prefix, 'Username').value = store.username || '';
      memEl(prefix, 'Password').value = '';
      memEl(prefix, 'PasswordClear').checked = false;
      memEl(prefix, 'PasswordHint').textContent = store.hasPassword ? t('Password tersimpan terenkripsi.', 'Password stored encrypted.') : t('Belum ada password tersimpan.', 'No password stored yet.');
      memEl(prefix, 'Options').value = store.options || '';
      memEl(prefix, 'Status').innerHTML = memoryStatusHtml(status);
      memEl(prefix, 'Status').title = memEl(prefix, 'Status').textContent;
      const notice = memEl(prefix, 'Sync');
      const details = [];
      if (status.localReplica && !status.connected) details.push(t('Sinkronisasi tertunda. AIT tetap membaca dan menyimpan memori di komputer ini. Periksa VPN atau izin akses.', 'Sync delayed. AIT still reads and saves memory on this computer. Check your VPN or permissions.'));
      if (status.syncConflicts) details.push(isEn ? `${status.syncConflicts} sync conflicts. Local and server changes have been kept separate.` : `${status.syncConflicts} konflik sinkronisasi. Perubahan lokal dan server disimpan terpisah.`);
      notice.hidden = !details.length;
      notice.textContent = details.join(' ');
      const trust = memEl(prefix, 'Trust');
      const labels = [status.sourceProvider, status.localLabel, status.serverLabel, status.mergedLabel].filter(Boolean);
      const when = status.lastSynchronizedAtUtc ? new Date(status.lastSynchronizedAtUtc).toLocaleString(locale) : t('Belum tersinkron', 'Not synchronized yet');
      trust.innerHTML = `<span>${escapeHtml(t('Sumber', 'Source'))}: ${escapeHtml(labels.join(' · ') || t('Tidak diketahui', 'Unknown'))}</span><span>${escapeHtml(t('Sinkron terakhir', 'Last sync'))}: ${escapeHtml(when)}</span>`;
      if (status.conflictDetails?.length) trust.innerHTML += `<span class="text-warning">${escapeHtml(t('Detail konflik', 'Conflict details'))}: ${escapeHtml(status.conflictDetails.join(', '))}</span>`;
      applyMemoryProvider(prefix);
    }
  }

  function memoryStoreBody(prefix) {
    const port = memEl(prefix, 'Port').value.trim();
    return {
      provider: memEl(prefix, 'Provider').value,
      host: memEl(prefix, 'Host').value.trim() || null,
      port: port ? Number(port) : null,
      database: memEl(prefix, 'Database').value.trim() || null,
      username: memEl(prefix, 'Username').value.trim() || null,
      password: memEl(prefix, 'Password').value || null,
      clearPassword: memEl(prefix, 'PasswordClear').checked,
      options: memEl(prefix, 'Options').value.trim() || null
    };
  }

  async function loadMemoryStorage() {
    try {
      fillMemoryStorage(await api.get('/api/settings/memory-storage'));
    } catch (error) {
      for (const prefix of memoryPrefixes) memEl(prefix, 'Status').innerHTML = `<span class="text-danger">${escapeHtml(error.message)}</span>`;
    }
  }

  memoryPrefixes.forEach(prefix => memEl(prefix, 'Provider').addEventListener('change', () => applyMemoryProvider(prefix)));

  document.querySelectorAll('[data-memory-test]').forEach(button => button.addEventListener('click', async () => {
    const prefix = button.dataset.memoryTest;
    const result = memEl(prefix, 'TestResult');
    result.innerHTML = (isEn ? '<span class="text-secondary">Testing…</span>' : '<span class="text-secondary">Menguji…</span>');
    button.disabled = true;
    try {
      const r = await api.post('/api/settings/memory-storage/test', {
        level: memoryLevels[prefix],
        store: memoryStoreBody(prefix)
      });
      result.innerHTML = r.success
        ? `<span class="text-success">✓ ${escapeHtml(r.message)}</span> <span class="text-secondary">· ${r.latencyMs} ms</span>`
        : `<span class="text-danger">✕ ${escapeHtml(r.message)}</span>`;
    } catch (error) {
      result.innerHTML = `<span class="text-danger">${escapeHtml(error.message)}</span>`;
    } finally {
      button.disabled = false;
    }
  }));

  el('memoryStorageForm').addEventListener('submit', async event => {
    event.preventDefault();
    const body = {
      shortMemory: memoryStoreBody('stm'),
      longMemory: memoryStoreBody('ltm'),
      businessMemory: memoryStoreBody('bzm'),
      copyExistingData: el('memoryCopyExisting').checked
    };
    const button = el('btnSaveMemoryStorage');
    button.disabled = true;
    button.textContent = t('Menguji & menyimpan…', 'Testing & saving…');
    try {
      const result = await api.put('/api/settings/memory-storage', body);
      fillMemoryStorage(result.settings);
      const copied = result.copiedShort + result.copiedLong + result.copiedBusiness > 0
        ? (isEn ? ` ${result.copiedShort} short, ${result.copiedLong} long memories & ${result.copiedBusiness} business pages copied.` : ` ${result.copiedShort} short, ${result.copiedLong} long memory & ${result.copiedBusiness} halaman bisnis disalin.`)
        : '';
      toast((isEn ? `Memory storage saved.${copied}` : `Penyimpanan memory tersimpan.${copied}`));
      result.warnings.forEach(warning => toast(warning, 'warning'));
    } catch (error) {
      toast(error.message, 'error');
    } finally {
      button.disabled = false;
      button.textContent = t('Simpan penyimpanan memory', 'Save memory storage');
    }
  });

  // --- Keamanan & privasi ---

  function fillSecurity(s) {
    el('secMasking').checked = s.maskingEnabled;
    el('secPassthrough').checked = s.passthroughMasking;
    el('secPassthrough').disabled = !s.maskingEnabled;
    const stat = (value, label) =>
      `<div class="security-stat"><div class="security-stat-value">${Number(value || 0).toLocaleString(locale)}</div><div class="small text-secondary">${escapeHtml(label)}</div></div>`;
    el('securityStats').innerHTML = [
      stat(s.masked, t('secret disamarkan sejak AIT berjalan', 'secrets masked since AIT started')),
      stat(s.knownSecrets, t('secret berbeda yang bisa dipasang kembali', 'distinct secrets that can be put back')),
      stat(s.restored, t('dipasang kembali saat menulis', 'put back when writing')),
      stat(s.blockedReads, t('akses file kredensial ditolak', 'reads of credential files blocked'))
    ].join('');
  }

  async function loadSecurity() {
    try {
      fillSecurity(await api.get('/api/security'));
    } catch (error) {
      toast(error.message, 'error');
    }
    loadSecrets();
  }

  // Detected secrets: the whitelist ("not secret") per machine. The real value is fetched only when asked for.
  let secretItems = [];

  function renderSecrets() {
    const filter = el('secretFilter').value.trim().toLowerCase();
    const items = filter ? secretItems.filter(s => s.label.toLowerCase().includes(filter)) : secretItems;
    el('secretCount').textContent = fmt.number(secretItems.length);
    if (items.length === 0) {
      el('secretRows').innerHTML = `<tr><td colspan="5" class="text-secondary small">${escapeHtml(secretItems.length
        ? t('Tidak ada yang cocok dengan pencarian.', 'Nothing matches the search.')
        : t('Belum ada nilai yang disamarkan sejak AIT berjalan.', 'No value has been masked since AIT started.'))}</td></tr>`;
      return;
    }
    el('secretRows').innerHTML = items.map(s => `
      <tr data-id="${escapeHtml(s.id)}">
        <td class="mono small">${escapeHtml(s.label)}${s.allowed ? ` <span class="badge text-bg-success">${escapeHtml(t('Bukan secret', 'Not secret'))}</span>` : ''}</td>
        <td class="mono small">
          <span data-secret-value>${escapeHtml(s.preview)}</span>
          <span class="text-secondary">· ${escapeHtml(isEn ? `${s.length} chars` : `${s.length} karakter`)}</span>
          <button type="button" class="btn btn-link btn-sm p-0 ms-1" data-secret-reveal>${escapeHtml(t('Tampilkan', 'Show'))}</button>
        </td>
        <td class="text-end">${fmt.number(s.count)}</td>
        <td class="small text-nowrap" title="${s.lastSeen ? escapeHtml(fmt.dateTime(s.lastSeen)) : ''}">${s.lastSeen ? escapeHtml(fmt.relative(s.lastSeen)) : '–'}</td>
        <td class="text-end text-nowrap">${s.allowed
          ? `<button type="button" class="btn btn-outline-secondary btn-sm" data-secret-disallow>${escapeHtml(t('Samarkan lagi', 'Mask again'))}</button>`
          : `<button type="button" class="btn btn-outline-primary btn-sm" data-secret-allow>${escapeHtml(t('Bukan secret', 'Not secret'))}</button>`}</td>
      </tr>`).join('');
  }

  async function loadSecrets() {
    try {
      secretItems = (await api.get('/api/security/secrets')).items;
      renderSecrets();
    } catch (error) {
      toast(error.message, 'error');
    }
  }

  el('secretFilter').addEventListener('input', debounce(renderSecrets, 150));
  el('btnSecretsRefresh').addEventListener('click', loadSecrets);

  el('secretRows').addEventListener('click', async event => {
    const row = event.target.closest('tr[data-id]');
    if (!row) return;
    const id = row.dataset.id;
    try {
      if (event.target.closest('[data-secret-reveal]')) {
        const shown = await api.get(`/api/security/secrets/${id}/value`);
        row.querySelector('[data-secret-value]').textContent = shown.value;
        event.target.closest('[data-secret-reveal]').remove();
      } else if (event.target.closest('[data-secret-allow]')) {
        if (!await window.AIThread.ui.confirmAction(t('Tandai nilai ini bukan secret? Nilai ini akan dikirim ke model apa adanya di mesin ini.', 'Mark this value as not secret? It will be sent to the model as it is on this machine.'), t('Izinkan', 'Allow'), true)) return;
        await api.post(`/api/security/secrets/${id}/allow`);
        toast(t('Ditandai bukan secret: nilai ini tidak disamarkan lagi.', 'Marked as not secret: this value is no longer masked.'));
        await loadSecrets();
      } else if (event.target.closest('[data-secret-disallow]')) {
        await api.del(`/api/security/secrets/${id}/allow`);
        toast(t('Nilai ini disamarkan lagi.', 'This value is masked again.'));
        await loadSecrets();
      }
    } catch (error) {
      toast(error.message, 'error');
    }
  });

  el('secMasking').addEventListener('change', () => { el('secPassthrough').disabled = !el('secMasking').checked; });

  el('securityForm').addEventListener('submit', async event => {
    event.preventDefault();
    const body = { maskingEnabled: el('secMasking').checked, passthroughMasking: el('secPassthrough').checked };
    if (!body.maskingEnabled && !await window.AIThread.ui.confirmAction(t('Matikan penyamaran secret? Isi file, prompt, dan output tool akan dikirim ke model apa adanya, termasuk password dan API key.', 'Turn secret masking off? File contents, prompts and tool output will be sent to the model as they are, passwords and API keys included.'), t('Nonaktifkan', 'Disable'), true)) return;
    try {
      fillSecurity(await api.put('/api/security', body));
      toast(t('Pengaturan keamanan tersimpan.', 'Security settings saved.'));
    } catch (error) {
      toast(error.message, 'error');
    }
  });

  el('btnSecurityExplain').addEventListener('click', () => {
    const modal = document.getElementById('securityNoticeOpen');
    if (modal) modal.click();
  });

  // --- Telegram ---

  const telegramStates = {
    Disabled: ['secondary', t('Nonaktif', 'Off')],
    Starting: ['info', (isEn ? 'Connecting…' : 'Menghubungkan…')],
    Running: ['success', t('Aktif', 'On')],
    Error: ['danger', (isEn ? 'Has problems' : 'Bermasalah')]
  };

  let telegramEmpty = '';
  const telegramChatPager = pager('telegramChatPager', rows => {
    el('telegramChatRows').innerHTML = rows.length ? rows.map(telegramChatRow).join('') : telegramEmpty;
  });

  function renderTelegram(t, keepForm) {
    if (!keepForm) {
      el('telegramEnabled').checked = t.enabled;
      el('telegramToken').value = '';
      el('telegramTokenClear').checked = false;
    }
    el('telegramTokenHint').textContent = t.hasBotToken
      ? (isEn ? `Stored encrypted: ${t.botTokenMasked}` : `Tersimpan terenkripsi: ${t.botTokenMasked}`)
      : (isEn ? 'No token yet. Create a bot with @BotFather (/newbot) and paste its token here.' : 'Belum ada token. Buat bot lewat @BotFather (/newbot) lalu tempel tokennya di sini.');

    const [color, label] = telegramStates[t.state] || ['secondary', t.state];
    const bot = t.botUsername
      ? ` <a class="mono" href="https://t.me/${encodeURIComponent(t.botUsername)}" target="_blank" rel="noopener">@${escapeHtml(t.botUsername)}</a>`
      : '';
    const polled = t.state === 'Running' && t.lastPollAt ? (isEn ? ` <span class="text-secondary">· last checked ${fmt.relative(t.lastPollAt)}</span>` : ` <span class="text-secondary">· cek terakhir ${fmt.relative(t.lastPollAt)}</span>`) : '';
    const error = t.error ? `<div class="text-danger mt-1">${escapeHtml(t.error)}</div>` : '';
    el('telegramState').innerHTML = `<span class="badge text-bg-${color}">${label}</span>${bot}${polled}${error}`;

    const start = t.botUsername ? (isEn ? `send <span class="mono">/start</span> to @${escapeHtml(t.botUsername)}` : `kirim <span class="mono">/start</span> ke @${escapeHtml(t.botUsername)}`) : (isEn ? 'enable the bot, then send <span class="mono">/start</span> to your bot' : 'aktifkan bot lalu kirim <span class="mono">/start</span> ke bot Anda');
    telegramEmpty = (isEn ? `<tr><td colspan="5" class="text-secondary small">No chat yet — ${start} from Telegram.</td></tr>` : `<tr><td colspan="5" class="text-secondary small">Belum ada chat — ${start} dari Telegram.</td></tr>`);
    telegramChatPager.set(t.chats);
  }

  function telegramChatRow(c) {
    const name = `${escapeHtml(c.displayName)}${c.username ? ` <span class="text-secondary">@${escapeHtml(c.username)}</span>` : ''}
      <div class="small text-secondary mono">ID ${escapeHtml(c.chatId)}</div>`;
    const status = c.isAllowed
      ? t('<span class="badge text-bg-success">Diizinkan</span>', '<span class="badge text-bg-success">Allowed</span>')
      : t('<span class="badge text-bg-warning">Menunggu izin</span>', '<span class="badge text-bg-warning">Waiting for approval</span>');
    const actions = c.isAllowed
      ? (isEn ? `<button type="button" class="btn btn-outline-danger btn-sm" data-tg-revoke="${c.id}">Revoke</button>` : `<button type="button" class="btn btn-outline-danger btn-sm" data-tg-revoke="${c.id}">Cabut</button>`)
      : (isEn ? `<button type="button" class="btn btn-primary btn-sm me-1" data-tg-allow="${c.id}">Allow</button>
         <button type="button" class="btn btn-outline-secondary btn-sm" data-tg-delete="${c.id}">Delete</button>` : `<button type="button" class="btn btn-primary btn-sm me-1" data-tg-allow="${c.id}">Izinkan</button>
         <button type="button" class="btn btn-outline-secondary btn-sm" data-tg-delete="${c.id}">Hapus</button>`);
    return `<tr>
      <td>${name}</td>
      <td>${status}</td>
      <td>${escapeHtml(c.activeProjectName || '–')}</td>
      <td class="text-nowrap small">${fmt.relative(c.lastMessageAt)}</td>
      <td class="text-end text-nowrap">${actions}</td>
    </tr>`;
  }

  // keepForm: a live refresh must not wipe a token the user is typing.
  async function loadTelegram(keepForm) {
    try {
      renderTelegram(await api.get('/api/telegram'), keepForm);
    } catch (error) {
      el('telegramState').innerHTML = `<span class="text-danger">${escapeHtml(error.message)}</span>`;
    }
  }

  el('telegramForm').addEventListener('submit', async event => {
    event.preventDefault();
    const body = {
      enabled: el('telegramEnabled').checked,
      botToken: el('telegramToken').value.trim() || null,
      clearBotToken: el('telegramTokenClear').checked
    };
    try {
      renderTelegram(await api.put('/api/telegram', body));
      toast(body.enabled ? t('Pengaturan Telegram tersimpan. Bot sedang dihubungkan…', 'Telegram settings saved. Connecting the bot…') : (isEn ? 'Telegram bot turned off.' : 'Bot Telegram dinonaktifkan.'));
    } catch (error) {
      toast(error.message, 'error');
    }
  });

  el('telegramChatRows').addEventListener('click', async event => {
    const button = event.target.closest('button[data-tg-allow], button[data-tg-delete], button[data-tg-revoke]');
    if (!button) return;
    const { tgAllow, tgDelete, tgRevoke } = button.dataset;
    if (tgRevoke && !await window.AIThread.ui.confirmAction(t('Cabut akses chat ini? Chat tidak bisa lagi mengirim prompt ke AIT.', 'Revoke the access of this chat? It can no longer send prompts to AIT.'), t('Cabut akses', 'Revoke'), true)) return;
    button.disabled = true;
    try {
      if (tgAllow) {
        await api.post(`/api/telegram/chats/${tgAllow}/allow`);
        toast(t('Chat diizinkan. Bot mengirim pesan konfirmasi ke chat tersebut.', 'Chat allowed. The bot sends a confirmation message to that chat.'));
      } else {
        await api.del(`/api/telegram/chats/${tgDelete || tgRevoke}`);
        toast(tgRevoke ? t('Akses chat dicabut.', 'Chat access revoked.') : t('Chat dihapus.', 'Chat deleted.'), 'info');
      }
      await loadTelegram(true);
    } catch (error) {
      button.disabled = false;
      toast(error.message, 'error');
    }
  });

  // One EventSource per page (site.js): every live feed of this page goes through this call.
  stream('types=telegram', {
    'telegram.changed': debounce(() => loadTelegram(true), 300)
  });

  load();
  loadMemoryStorage();
  loadSecurity();
  loadTelegram(false);
})();
