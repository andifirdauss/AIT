(() => {
  'use strict';
  const { isEn, t, api, toast, escapeHtml, fmt, initThreadList, debounce, stream, renderRouterPill, routerKeyState, renderSetupStatus } = window.AIThread;

  const levelOrder = { Debug: 0, Info: 1, Success: 2, Warning: 3, Error: 4 };
  const maxLogLines = 300;
  let logPaused = false;
  let setupStatus;
  let summary = null;
  let router = null;
  let summaryRequest = 0;
  let setupRequest = 0;
  let lastNotices = '';

  const el = id => document.getElementById(id);
  const readinessStatus = el('readinessStatus');
  const readinessNotices = el('dashboardNotices');

  function renderReadiness() {
    const pending = setupStatus?.steps.filter(step => step.required && !step.done) ?? [];
    const hasPending = pending.length > 0;
    const routerIssue = router && (!router.isOnline || router.apiKeyValid === false || router.modelCount === 0);
    let status = setupStatus === undefined ? t('Sedang memeriksa kesiapan…', 'Checking readiness…')
      : t('Status kesiapan belum diketahui', 'Readiness unknown');
    if (hasPending) {
      const steps = pending.map(step => step.title).join(', ');
      status = isEn ? `Setup incomplete. Remaining steps: ${steps}.` : `Penyiapan belum selesai. Langkah tersisa: ${steps}.`;
    } else if (setupStatus?.isComplete && summary) {
      status = !summary.pipeline.isReady ? t('Penyiapan selesai. Pipeline orkestrasi belum siap.', 'Setup complete. The orchestration pipeline is not ready.')
        : summary.databaseConnected && router && !routerIssue ? t('Penyiapan selesai. Pipeline siap.', 'Setup complete. Pipeline ready.')
          : t('Penyiapan selesai', 'Setup complete');
    }
    if (readinessStatus.textContent !== status) readinessStatus.textContent = status;
    el('dashboardSetup').classList.toggle('d-none', !hasPending);
    el('dashboardCapture').classList.toggle('btn-primary', !hasPending);
    el('dashboardCapture').classList.toggle('btn-outline-secondary', hasPending);

    const notices = [];
    if (routerIssue) {
      const problem = !router.isOnline ? t('9router tidak terhubung.', '9router is unreachable.')
        : router.apiKeyValid === false ? `9router: ${routerKeyState(router)[0]}.`
          : t('9router belum memiliki model.', '9router has no models.');
      notices.push(`${problem} ${t('Permintaan model melalui 9router terdampak.', 'Model requests routed through 9router are affected.')}`);
    }
    if (summary && !summary.databaseConnected) {
      notices.push(t('Basis data tidak terhubung. Riwayat thread tidak dapat dimuat.', 'The database is unreachable. Thread history cannot load.'));
    }
    if (summary?.memory.shortOffline) {
      notices.push(t('Memori jangka pendek memakai salinan lokal sampai sinkronisasi berhasil.', 'Short memory is using a local copy until sync succeeds.'));
    } else if (summary && !summary.redisConnected) {
      notices.push(t('Memori jangka pendek tidak terhubung. Memori baru diarahkan ke memori jangka panjang.', 'Short memory is unreachable. New memories are routed to long memory.'));
    }
    if (summary?.memory.longOffline) {
      notices.push(t('Memori jangka panjang memakai salinan lokal.', 'Long memory is using a local copy.'));
    }
    if (summary?.databaseConnected && !summary.pipeline.isReady && summary.pipeline.issues.length) {
      notices.push(`${t('Kesiapan pipeline', 'Pipeline readiness')}: ${summary.pipeline.issues.join(' ')}`);
    }
    const lines = notices.map(message => `<li>${escapeHtml(message)}</li>`).join('');
    if (lastNotices !== lines) {
      lastNotices = lines;
      readinessNotices.innerHTML = lines;
    }
    el('dashboardAttention').classList.toggle('d-none', notices.length === 0);
    el('btnRecheckRouter').classList.toggle('d-none', !routerIssue);
  }

  document.addEventListener('aithread:setup-status', event => {
    setupStatus = event.detail;
    renderReadiness();
  });

  function setState(prefix, ok, text, detail, warn = false) {
    el(`${prefix}Dot`).className = `status-dot ${ok ? (warn ? 'warn' : 'ok') : 'err'}`;
    el(`${prefix}State`).textContent = text;
    el(`${prefix}Detail`).textContent = detail || ' ';
  }

  function renderRouter(status) {
    if (!status) {
      if (!router) setState('router', true, t('Belum dicek', 'Not checked yet'), '', true);
      return;
    }
    if (router && status.checkedAt < router.checkedAt) return;
    router = status;
    const [keyText, keyWarn] = routerKeyState(status);
    setState('router', status.isOnline, status.isOnline ? (keyWarn ? t('Online · cek API key', 'Online · check the API key') : 'Online') : 'Offline',
      status.isOnline
        ? `${status.latencyMs} ms · ${status.modelCount} model · ${status.comboCount} combo · ${keyText}`
        : `${status.baseUrl} — ${status.error || t('tidak terhubung', 'not connected')}`,
      keyWarn);
    renderRouterPill(status);
    el('btnStartRouter').classList.toggle('d-none', status.isOnline);
  }

  // Can take minutes when 9router has to be installed first; the request waits until it answers or gives up.
  async function startRouter() {
    const button = el('btnStartRouter');
    button.disabled = true;
    button.textContent = (isEn ? 'Starting…' : 'Menyalakan…');
    try {
      const result = await api.post('/api/router/start');
      toast(result.message, result.isOnline ? 'success' : 'warning');
      await recheckRouter();
    } catch (error) {
      toast(error.message, 'error');
    } finally {
      button.disabled = false;
      button.textContent = t('Jalankan 9router', 'Start 9router');
    }
  }

  function renderSummary() {
    renderRouter(summary.router);
    const { shortOffline, longOffline } = summary.memory;
    setState('redis', summary.redisConnected || shortOffline, shortOffline ? t('Salinan lokal', 'Local copy') : summary.redisConnected ? t('Terhubung', 'Connected') : t('Tidak terhubung', 'Not connected'),
      shortOffline ? t('Perubahan disimpan lokal sampai sinkronisasi berhasil.', 'Changes are saved locally until sync succeeds.') : summary.redisConnected ? (isEn ? `${summary.memory.shortCount} active short memories · ${summary.memory.shortStore || ''}` : `${summary.memory.shortCount} short memory aktif · ${summary.memory.shortStore || ''}`) : t('Memory baru disimpan langsung ke long memory.', 'New memory is saved straight to long memory.'), shortOffline);
    setState('db', summary.databaseConnected, summary.databaseConnected ? t('Terhubung', 'Connected') : t('Tidak terhubung', 'Not connected'),
      !summary.databaseConnected ? t('Periksa ConnectionStrings:Default.', 'Check ConnectionStrings:Default.') : longOffline ? t('Long memory memakai salinan lokal.', 'Long memory is using the local copy.') : (isEn ? `${summary.memory.longCount} long memories · ${summary.threadsTotal} threads` : `${summary.memory.longCount} long memory · ${summary.threadsTotal} thread`), longOffline);

    const p = summary.pipeline;
    setState('pipeline', p.isReady, p.isReady ? (isEn ? 'Ready' : 'Siap') : t('Belum lengkap', 'Not complete yet'),
      p.issues.length ? p.issues.join(' ') : `${p.plannerCount} planner · ${p.executorCount} executor · ${p.wrapperCount} wrapper`,
      p.isReady && p.issues.length > 0);

    el('statToday').textContent = fmt.number(summary.threadsToday);
    el('statTotal').textContent = `${fmt.number(summary.threadsTotal)} total`;
    el('statActive').textContent = fmt.number(summary.activeThreads);
    el('statSuccess').textContent = summary.threadsTotal ? `${summary.successRate}%` : '–';
    el('statSpeedup').textContent = summary.averageSpeedup ? `${summary.averageSpeedup}x` : '–';
    el('statTokens').textContent = fmt.number(summary.tokensToday);
    el('statProjects').textContent = fmt.number(summary.projectCount);
    el('statMemory').textContent = (isEn ? `${summary.memory.shortCount} short · ${summary.memory.longCount} long memories` : `${summary.memory.shortCount} short · ${summary.memory.longCount} long memory`);
  }

  async function loadSummary() {
    const request = ++summaryRequest;
    try {
      const result = await api.get('/api/dashboard/summary');
      if (request !== summaryRequest) return;
      summary = result;
      renderSummary();
    } catch (error) {
      if (request !== summaryRequest) return;
      summary = null;
      toast(error.message, 'error');
    }
    renderReadiness();
  }

  async function refreshSetup() {
    const request = ++setupRequest;
    try {
      const result = await api.get('/api/setup/status');
      if (request === setupRequest) renderSetupStatus(result);
    } catch {
      if (request === setupRequest && setupStatus === undefined) {
        setupStatus = null;
        renderReadiness();
      }
    }
  }

  async function recheckRouter() {
    const buttons = [el('btnRefreshRouter'), el('btnRecheckRouter')];
    if (buttons[0].disabled) return;
    buttons.forEach(button => { button.disabled = true; });
    try {
      renderRouter(await api.get('/api/router/status?refresh=true'));
      renderReadiness();
      await refreshSetup();
    } catch (error) {
      toast(error.message, 'error');
    } finally {
      buttons.forEach(button => { button.disabled = false; });
    }
  }

  const fixtureMode = el('threadFixtureMode');
  const fixtureRows = fixtureMode ? JSON.parse(el('threadFixtureRows').textContent) : null;
  if (fixtureMode) {
    const mode = new URLSearchParams(location.search).get('threadData');
    if ([...fixtureMode.options].some(option => option.value === mode)) fixtureMode.value = mode;
    fixtureMode.addEventListener('change', () => {
      const url = new URL(location.href);
      if (fixtureMode.value === 'live') url.searchParams.delete('threadData');
      else url.searchParams.set('threadData', fixtureMode.value);
      history.replaceState(null, '', url);
      loadThreads(true);
    });
  }

  const loadThreads = initThreadList(async search => {
    if (fixtureMode && fixtureMode.value !== 'live') {
      const limit = { worst: 25, empty: 0, one: 1, many: 100 }[fixtureMode.value];
      const rows = fixtureRows.slice(0, limit);
      const query = search.toLowerCase();
      return {
        live: false,
        rows: query ? rows.filter(({ id, projectName, prompt }) => id.startsWith(query)
          || projectName?.toLowerCase().includes(query) || prompt.toLowerCase().includes(query)) : rows
      };
    }
    return { rows: await api.get(search ? `/api/threads?take=100&search=${encodeURIComponent(search)}` : '/api/threads?take=25') };
  }, t('Belum ada thread', 'No threads yet'));

  function logLine(entry) {
    const threadLink = entry.threadId ? ` <a href="/Thread/Detail/${entry.threadId}" class="small">thread</a>` : '';
    return `<div class="log-line level-${entry.level}" data-level="${entry.level}">
      <span class="log-time">${fmt.time(entry.createdAt)}</span>
      <span class="log-category">${escapeHtml(entry.category)}</span>
      <span class="log-message">${escapeHtml(entry.message)}${threadLink}</span>
    </div>`;
  }

  function levelVisible(level) {
    return levelOrder[level] >= levelOrder[el('logLevel').value];
  }

  async function loadLogs() {
    const panel = el('logPanel');
    try {
      const logs = await api.get(`/api/dashboard/logs?take=200&minLevel=${el('logLevel').value}`);
      panel.innerHTML = logs.length ? logs.map(logLine).join('') : t('<div class="empty-state">Belum ada log.</div>', '<div class="empty-state">No log yet.</div>');
    } catch (error) {
      panel.innerHTML = `<div class="empty-state text-danger">${escapeHtml(error.message)}</div>`;
    }
  }

  function appendLog(entry) {
    if (logPaused || !levelVisible(entry.level)) return;
    const panel = el('logPanel');
    panel.querySelector('.empty-state')?.remove();
    panel.insertAdjacentHTML('afterbegin', logLine(entry));
    while (panel.children.length > maxLogLines) panel.lastElementChild.remove();
  }

  const refreshThreads = debounce(loadThreads, 400);
  const refreshSummary = debounce(loadSummary, 800);
  const refreshReadiness = debounce(() => { refreshSummary(); refreshSetup(); }, 400);

  el('logLevel').addEventListener('change', loadLogs);
  // Red window button: empty the view; new entries keep arriving.
  el('logWindow').addEventListener('win:close', () => {
    el('logPanel').innerHTML = t('<div class="empty-state">Log dikosongkan. Log baru akan muncul di sini.</div>', '<div class="empty-state">Log cleared. New log lines will show up here.</div>');
  });
  el('btnPauseLog').addEventListener('click', event => {
    logPaused = !logPaused;
    event.target.textContent = logPaused ? t('Lanjutkan', 'Resume') : t('Jeda', 'Pause');
  });
  el('btnStartRouter').addEventListener('click', startRouter);
  el('btnRefreshRouter').addEventListener('click', recheckRouter);
  el('btnRecheckRouter').addEventListener('click', recheckRouter);

  loadSummary();
  refreshSetup();
  loadThreads();
  loadLogs();

  stream('types=log,router,thread.created,thread.updated,memory,project,node', {
    'log': payload => appendLog(payload.data),
    'router.status': payload => {
      const previous = router;
      renderRouter(payload.data);
      renderReadiness();
      if (previous && (previous.isOnline !== router.isOnline || previous.apiKeyValid !== router.apiKeyValid
        || (previous.modelCount === 0) !== (router.modelCount === 0))) refreshReadiness();
    },
    'thread.created': () => { refreshThreads(); refreshSummary(); },
    'thread.updated': () => { refreshThreads(); refreshSummary(); },
    'memory.changed': refreshSummary,
    'memory.extracted': window.AIThread.memoryToast,
    'project.changed': refreshReadiness,
    'node.changed': refreshReadiness
  });
})();
