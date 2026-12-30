(() => {
  'use strict';
  const { isEn, t, api, toast, escapeHtml, fmt, statusBadge, stream, debounce } = window.AIThread;
  const el = id => document.getElementById(id);
  const roles = ['Planner', 'ToolsNode', 'Executor', 'Reviewer', 'Tester', 'Wrapper', 'ContextKeeper'];
  const roleLabels = { ContextKeeper: 'Context Keeper', ToolsNode: 'Tools Node' };
  const defaults = {
    Planner: { maxTokens: 16384, concurrency: 2, temperature: 0.2 },
    ToolsNode: { maxTokens: 4096, concurrency: 4, temperature: 0.1 },
    Executor: { maxTokens: 8192, concurrency: 6, temperature: 0.1 },
    Reviewer: { maxTokens: 4096, concurrency: 2, temperature: 0.1 },
    Tester: { maxTokens: 4096, concurrency: 1, temperature: 0.1 },
    Wrapper: { maxTokens: 4096, concurrency: 4, temperature: 0.3 },
    ContextKeeper: { maxTokens: 4096, concurrency: 2, temperature: 0.2 }
  };
  // Planner tools a tools node can run instead (PlannerTools.Delegable), with what they cost the planner.
  const delegableTools = [
    ['list_directory', t('daftar isi folder', 'list folder contents')],
    ['find_files', t('cari file dengan glob', 'find files by glob')],
    ['search_text', t('cari teks — hasil bisa panjang', 'search text — results can be long')],
    ['find_symbol', t('cari deklarasi', 'find declarations')],
    ['find_references', t('cari pemakaian — hasil bisa panjang', 'find usages — results can be long')],
    ['read_file', t('baca file — paling boros token', 'read a file — uses the most tokens')],
    ['search_memory', t('cari label memory', 'search memory labels')],
    ['read_memory', t('baca isi memory / wiki', 'read memory / wiki content')],
    ['read_thread', t('baca thread sebelumnya', 'read an earlier thread')],
    ['git_status', t('file yang belum di-commit (hanya repo git)', 'uncommitted files (git repos only)')],
    ['git_diff', t('diff perubahan — hasil bisa panjang', 'diff of changes — results can be long')],
    ['git_log', t('riwayat commit', 'commit history')],
    ['git_show', t('isi satu commit — hasil bisa panjang', 'content of one commit — results can be long')],
    ['git_blame', t('commit terakhir per baris', 'last commit per line')],
    ['run_build', t('build proyek & daftar error', 'build the project & list errors')],
    ['run_command', t('perintah baca saja (curl GET localhost, git, versi) — planner tetap memegangnya untuk yang butuh izin', 'read-only commands (curl GET localhost, git, versions) — the planner keeps it for those that need permission')],
    ['web_fetch', t('baca halaman web/API (GET) — host luar hanya yang sudah diizinkan', 'read a web page/API (GET) — outside hosts only when already allowed')]
  ];
  const nodes = new Map();
  let activeGroup = null;
  let nodeRevision = 0;
  const health = new Map();
  const healthLabels = {
    unknown: [t('Belum diuji', 'Not checked'), 'secondary'], healthy: [t('Sehat', 'Healthy'), 'success'],
    login: [t('Perlu akses', 'Access needed'), 'danger'], degraded: [t('Terganggu', 'Degraded'), 'warning'],
    cooldown: [t('Dijeda', 'Paused'), 'warning'], checking: [t('Memeriksa', 'Checking'), 'info'],
    ready: [t('Siap dicoba lagi', 'Ready to retry'), 'info']
  };
  const reasons = {
    routerKey: t('Periksa API key 9router di Pengaturan, lalu klik Test.', 'Check the 9router API key in Settings, then click Test.'),
    login: t('Periksa login provider atau CLI, lalu klik Test.', 'Check the provider or CLI login, then click Test.'),
    timeout: t('Batas waktu', 'Timeout'), rateLimit: t('Batas pemakaian', 'Rate limit'),
    unavailable: t('Layanan tidak tersedia', 'Service unavailable'), connection: t('Gangguan koneksi', 'Connection failure')
  };

  function healthRow(model) {
    if (!model) return '';
    return `<div class="small mt-1" data-health="${escapeHtml(model)}">${healthText(model)}</div>`;
  }

  function healthText(model) {
    const h = health.get(model.toLowerCase());
    const ready = h?.status === 'cooldown' && Date.parse(h.retryAt) <= Date.now();
    const status = ready ? 'ready' : h?.status || 'unknown';
    const [label, color] = healthLabels[status];
    const badge = `<span class="badge text-bg-${color}">${label}</span>`;
    if (status === 'unknown') return badge;
    const success = `${t('Terakhir berhasil', 'Last success')}: ${fmt.dateTime(h.lastSuccess)}`;
    const failure = h.consecutiveFailures ? `${t('Gagal beruntun', 'Consecutive failures')}: ${h.consecutiveFailures} · ${fmt.dateTime(h.lastFailure)}` : '';
    const retry = status === 'cooldown' ? `${t('Coba lagi mulai', 'Retry from')} ${fmt.dateTime(h.retryAt)}` : '';
    return `${badge} <span class="text-secondary">${[reasons[h.reason], retry, failure, success].filter(Boolean).join(' · ')}</span>`;
  }

  function updateHealth(model, state) {
    const key = model.toLowerCase();
    health.set(key, state);
    for (const row of document.querySelectorAll('[data-health]')) {
      if (row.dataset.health.toLowerCase() === key) row.innerHTML = healthText(model);
    }
  }

  let healthRevision = 0;
  async function loadHealth() {
    const revision = ++healthRevision;
    try {
      const snapshot = await api.get('/api/nodes/health');
      if (revision !== healthRevision) return;
      health.clear();
      for (const [model, state] of Object.entries(snapshot)) health.set(model.toLowerCase(), state);
      for (const row of document.querySelectorAll('[data-health]')) row.innerHTML = healthText(row.dataset.health);
    } catch (error) {
      toast(error.message, 'error');
    }
  }
  let models = [];
  let modelsLoaded = false;

  const modal = bootstrap.Modal.getOrCreateInstance(el('nodeModal'));

  // Open by default; once someone folds the guide it stays folded on this browser.
  const guide = el('nodeGuide');
  try {
    if (localStorage.getItem('aithread.nodeGuide') === 'closed') guide.open = false;
  } catch {
    // Storage unavailable: keep the default.
  }
  guide.addEventListener('toggle', () => {
    try {
      localStorage.setItem('aithread.nodeGuide', guide.open ? 'open' : 'closed');
    } catch {
      // Not remembered; harmless.
    }
  });

  // Every line is single-line (long names/models are truncated, full text in the tooltip) so all cards share one
  // height and line up across the role columns.
  function nodeCardBody(n) {
    const prompt = n.systemPrompt
      ? ` · <span title="${escapeHtml(n.systemPrompt)}">📝 instruksi</span>`
      : '';
    const names = (n.skills || []).map(s => s.name);
    for (const skill of n.groupSkills || []) names.push(`${skill.name} (${t('grup', 'group')})`);
    const skills = names.length
      ? ` · <span title="${escapeHtml(names.join(', '))}">${t('Skill', 'Skills')}: ${names.length}</span>`
      : '';
    const fallback = n.fallbackNodeName
      ? (isEn ? ` · <span title="Fallback node: ${escapeHtml(n.fallbackNodeName)}">↪ ${escapeHtml(n.fallbackNodeName)}</span>` : ` · <span title="Node cadangan: ${escapeHtml(n.fallbackNodeName)}">↪ ${escapeHtml(n.fallbackNodeName)}</span>`)
      : '';
    return `${nodeCardHead(n)}
        <div class="small text-secondary mt-1 text-truncate">
          ${t('Prioritas', 'Priority')} ${n.priority}${skills} · temp ${n.temperature ?? 'default'} · ${fmt.number(n.maxTokens)} ${t('token', 'tokens')} · ${n.maxConcurrency} ${t('paralel', 'parallel')}${prompt}${delegationBadge(n)}${directReadBadge(n)}${testingBadge(n)}${fallback}
        </div>`;
  }

  // The tester Auto Testing uses: the active one with the smallest priority (NodeService.GetActiveAsync order).
  const activeTester = () => [...nodes.values()].filter(t => t.role === 'Tester' && t.isActive)
    .sort((a, b) => a.priority - b.priority || a.name.localeCompare(b.name))[0];

  // Planner with Auto Testing: tested by the active tester, if there is one.
  function testingBadge(n) {
    if (n.role !== 'Planner' || !n.autoTesting) return '';
    const tester = activeTester();
    return tester
      ? (isEn ? ` · <span title="Auto Testing: changes are tested by ${escapeHtml(tester.name)} (${escapeHtml(tester.model)}) after verification.">🧪 auto test</span>` : ` · <span title="Auto Testing: perubahan dites oleh ${escapeHtml(tester.name)} (${escapeHtml(tester.model)}) setelah verifikasi.">🧪 auto test</span>`)
      : t(' · <span class="text-warning" title="Auto Testing menyala, tetapi belum ada node Tester aktif — testing dilewati.">🧪 tanpa tester</span>', ' · <span class="text-warning" title="Auto Testing is on, but there is no active Tester node yet — testing is skipped.">🧪 no tester</span>');
  }

  // Planner that reads for itself, and how much of its reading budget it may use.
  function directReadBadge(n) {
    if (n.role !== 'Planner' || !n.directRead) return '';
    return isEn
      ? ` · <span title="The planner reads directly up to ${n.directReadPercent}% of its budget, then through the tools node.">📖 ${n.directReadPercent}%</span>`
      : ` · <span title="Planner membaca langsung sampai ${n.directReadPercent}% anggarannya, sesudah itu lewat tools node.">📖 ${n.directReadPercent}%</span>`;
  }

  // Planner: the tools it hands to tools nodes. Tools node: the planners that use it.
  const delegationIcon = '<svg class="app-icon" aria-hidden="true"><use href="#icon-delegation"></use></svg>';

  function delegationBadge(n) {
    if (n.toolDelegations?.length) {
      const detail = n.toolDelegations
        .map(d => `${d.tool} → ${d.toolsNodeName}${d.toolsNodeActive ? '' : t(' (nonaktif: dijalankan planner)', ' (off: run by the planner)')}`)
        .join('\n');
      return ` · <span title="${escapeHtml(detail)}">${delegationIcon} ${t(`${n.toolDelegations.length} tool didelegasikan`, `${n.toolDelegations.length} delegated ${n.toolDelegations.length === 1 ? 'tool' : 'tools'}`)}</span>`;
    }
    if (n.role !== 'ToolsNode') return '';
    const users = [...nodes.values()]
      .map(p => ({ name: p.name, tools: (p.toolDelegations || []).filter(d => d.toolsNodeId === n.id).map(d => d.tool) }))
      .filter(p => p.tools.length);
    if (!users.length) return ` · <span title="${t('Belum ada planner yang mendelegasikan tool ke node ini (Edit node Planner).', 'No planner delegates tools to this node yet (edit the Planner node).')}">${delegationIcon} ${t('Belum dipakai', 'Not used yet')}</span>`;
    const detail = users.map(p => `${p.name}: ${p.tools.join(', ')}`).join('\n');
    return ` · <span title="${escapeHtml(detail)}">${delegationIcon} ${t(`${users.length} planner`, `${users.length} ${users.length === 1 ? 'planner' : 'planners'}`)}</span>`;
  }

  function nodeCardHead(n) {
    return (isEn ? `<div class="d-flex justify-content-between align-items-start gap-2">
          <div class="node-card-title">
            <div class="fw-semibold text-truncate" title="${escapeHtml(n.name)}">${escapeHtml(n.name)}
              ${n.isActive ? '' : '<span class="badge text-bg-secondary">off</span>'}</div>
            <div class="mono small text-truncate" title="${escapeHtml(n.model)}">${escapeHtml(n.model)}</div>
          </div>
          <div class="btn-group btn-group-sm flex-shrink-0">
            <button type="button" class="btn btn-outline-secondary" data-test="${n.id}">Test</button>
            <button type="button" class="btn btn-outline-secondary" data-edit="${n.id}">Edit</button>
            <button type="button" class="btn btn-outline-danger" data-delete="${n.id}">Delete</button>
          </div>
        </div>` : `<div class="d-flex justify-content-between align-items-start gap-2">
          <div class="node-card-title">
            <div class="fw-semibold text-truncate" title="${escapeHtml(n.name)}">${escapeHtml(n.name)}
              ${n.isActive ? '' : '<span class="badge text-bg-secondary">nonaktif</span>'}</div>
            <div class="mono small text-truncate" title="${escapeHtml(n.model)}">${escapeHtml(n.model)}</div>
          </div>
          <div class="btn-group btn-group-sm flex-shrink-0">
            <button type="button" class="btn btn-outline-secondary" data-test="${n.id}">Test</button>
            <button type="button" class="btn btn-outline-secondary" data-edit="${n.id}">Edit</button>
            <button type="button" class="btn btn-outline-danger" data-delete="${n.id}">Hapus</button>
          </div>
        </div>`);
  }

  function nodeCard(n) {
    return `<div class="card node-card role-${n.role} mb-2 ${n.isActive ? '' : 'inactive'}">
      <div class="card-body py-2">
        ${nodeCardBody(n)}
        ${healthRow(n.model)}
        <div class="small mt-1" data-test-result="${n.id}"></div>
      </div>
    </div>`;
  }

  // The empty slot holds an invisible sample card so it is exactly as tall as a real one.
  function emptyCard(role) {
    const sample = { name: '-', model: '-', isActive: true, temperature: 0, maxTokens: 0, maxConcurrency: 0, priority: 0 };
    return (isEn ? `<div class="card node-card node-empty mb-2">
      <div class="card-body py-2">
        <div class="node-empty-sample" aria-hidden="true">${nodeCardBody(sample)}${healthRow(sample.model)}</div>
        <div class="node-empty-label small">No ${escapeHtml((roleLabels[role] || role).toLowerCase())} yet.</div>
      </div>
    </div>` : `<div class="card node-card node-empty mb-2">
      <div class="card-body py-2">
        <div class="node-empty-sample" aria-hidden="true">${nodeCardBody(sample)}${healthRow(sample.model)}</div>
        <div class="node-empty-label small">Belum ada ${escapeHtml((roleLabels[role] || role).toLowerCase())}.</div>
      </div>
    </div>`);
  }

  async function loadNodes() {
    const revision = ++nodeRevision;
    try {
      const [list, groups] = await Promise.all([api.get('/api/nodes'), api.get('/api/nodes/groups')]);
      if (revision !== nodeRevision) return;
      nodes.clear();
      list.forEach(n => nodes.set(n.id, n));
      activeGroup = groups.find(group => group.isActive);
      window.AIThread.nodeGroups.render(list, groups);
      document.dispatchEvent(new Event('nodes:loaded'));
      for (const role of roles) {
        const ofRole = list.filter(n => n.role === role);
        el(`nodes-${role}`).innerHTML = ofRole.length
          ? ofRole.map(nodeCard).join('')
          : emptyCard(role);
      }
    } catch (error) {
      toast(error.message, 'error');
    }
    loadPipeline();
    // "Automatic" task models follow the active planner.
    renderTasks();
  }

  async function loadPipeline() {
    try {
      const p = await api.get('/api/nodes/pipeline');
      const alert = el('pipelineAlert');
      alert.classList.remove('d-none', 'alert-success', 'alert-warning');
      alert.classList.add(p.isReady && !p.issues.length ? 'alert-success' : 'alert-warning');
      alert.innerHTML = p.isReady && !p.issues.length
        ? (isEn ? `Pipeline ready: ${p.plannerCount} planner · ${p.executorCount} executor · ${p.wrapperCount} wrapper.` : `Pipeline siap: ${p.plannerCount} planner · ${p.executorCount} executor · ${p.wrapperCount} wrapper.`)
        : `<strong>${p.isReady ? t('Pipeline siap, dengan catatan:', 'Pipeline ready, with notes:') : t('Pipeline belum lengkap:', 'Pipeline not complete yet:')}</strong> ${p.issues.map(escapeHtml).join(' ')}`;
    } catch {
      // Shown by the node load error already.
    }
  }

  async function loadModels(refresh = false) {
    try {
      models = await api.get(`/api/router/models${refresh ? '?refresh=true' : ''}`);
      modelsLoaded = true;
      if (refresh) toast((isEn ? `${models.length} models loaded from 9router.` : `${models.length} model dimuat dari 9router.`), 'info');
    } catch (error) {
      models = [];
      modelsLoaded = false;
      if (refresh) toast((isEn ? `Could not load the 9router models: ${error.message}` : `Model 9router gagal dimuat: ${error.message}`), 'error');
    }
  }

  function groupOf(m) {
    return m.isCombo ? 'Combo' : (m.ownedBy || t('Lainnya', 'Other'));
  }

  // Every term must match the model id, its label, or its provider. Keep automatic before combos and providers.
  function filterModels(choices, query) {
    const terms = query.toLowerCase().split(/\s+/).filter(Boolean);
    return choices.filter(m => {
      const haystack = `${m.id} ${m.label || groupOf(m)}`.toLowerCase();
      return terms.every(term => haystack.includes(term));
    }).sort((a, b) => Number(!b.id) - Number(!a.id)
      || Number(Boolean(b.isCombo)) - Number(Boolean(a.isCombo))
      || groupOf(a).localeCompare(groupOf(b)));
  }

  function modelCombo(input, choices, noMatches) {
    const list = el(input.getAttribute('aria-controls'));
    let visible = [];
    let active = -1;

    function setActive(index) {
      active = index;
      const items = list.querySelectorAll('[role="option"]');
      items.forEach((item, i) => {
        item.classList.toggle('active', i === active);
        item.setAttribute('aria-selected', String(i === active));
      });
      if (items[active]) {
        input.setAttribute('aria-activedescendant', items[active].id);
        items[active].scrollIntoView({ block: 'nearest' });
      } else input.removeAttribute('aria-activedescendant');
    }

    function open(searching = false) {
      const options = choices();
      if (!options.length) return;
      const query = input.value.trim();
      visible = filterModels(options, !searching && options.some(m => m.id === query) ? '' : query);
      let lastGroup = null;
      list.innerHTML = visible.length ? visible.map((m, i) => {
        const group = m.id ? groupOf(m) : null;
        const heading = group && group !== lastGroup ? `<h6 class="dropdown-header">${escapeHtml(group)}</h6>` : '';
        lastGroup = group;
        const detail = m.note || (m.contextLength ? `${Math.round(m.contextLength / 1000)}k ctx` : '');
        const extra = detail ? `<span class="text-secondary small ms-2">${escapeHtml(detail)}</span>` : '';
        return `${heading}<button type="button" class="dropdown-item mono small" role="option" id="${list.id}-${i}" data-index="${i}">${escapeHtml(m.label || m.id)}${extra}</button>`;
      }).join('') : `<div class="dropdown-item-text small text-secondary">${escapeHtml(noMatches(query))}</div>`;
      list.classList.add('show');
      input.setAttribute('aria-expanded', 'true');
      const exact = visible.findIndex(m => m.id === query);
      setActive(searching && exact < 0 && visible.length ? 0 : exact);
    }

    function close() {
      list.classList.remove('show');
      input.setAttribute('aria-expanded', 'false');
      input.removeAttribute('aria-activedescendant');
    }

    function choose(index) {
      const model = visible[index];
      if (!model) return;
      input.value = model.id;
      input.setCustomValidity('');
      close();
      input.dispatchEvent(new Event('change', { bubbles: true }));
    }

    input.addEventListener('focus', () => {
      if (!input.hasAttribute('aria-invalid')) open();
    });
    input.addEventListener('click', () => open());
    input.addEventListener('input', () => {
      input.setCustomValidity('');
      open(true);
    });
    input.addEventListener('blur', close);
    input.addEventListener('keydown', event => {
      const isOpen = list.classList.contains('show');
      if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
        event.preventDefault();
        if (!isOpen) open();
        if (!visible.length) return;
        const next = event.key === 'ArrowDown' ? active + 1 : active < 0 ? visible.length - 1 : active - 1;
        setActive((next + visible.length) % visible.length);
      } else if (event.key === 'Enter' && isOpen && active >= 0) {
        event.preventDefault();
        choose(active);
      } else if (event.key === 'Escape' && isOpen) {
        event.preventDefault();
        event.stopPropagation();
        close();
      }
    });
    // Keep focus on the input until the list choice is made.
    list.addEventListener('mousedown', event => event.preventDefault());
    list.addEventListener('click', event => {
      const item = event.target.closest('[data-index]');
      if (item) choose(Number(item.dataset.index));
    });

    return selected => {
      input.value = selected || '';
      input.setCustomValidity('');
      close();
    };
  }

  // The pipeline editor accepts free text even when an id is missing from 9router.
  const modelInput = el('nodeModel');
  const resetModel = modelCombo(modelInput, () => models, query => isEn
    ? `No matching model — id "${query}" will be used as it is.`
    : `Tidak ada model cocok — id "${query}" akan dipakai apa adanya.`);

  function renderModelOptions(selected) {
    resetModel(selected);
    if (!modelsLoaded || models.length === 0) {
      modelInput.placeholder = t('Model tidak termuat — ketik id model, mis. cc/claude-sonnet-5', 'Models not loaded — type a model id, e.g. cc/claude-sonnet-5');
      el('modelHint').textContent = t('9router tidak dapat dihubungi — isi id model manual.', '9router cannot be reached — fill in the model id by hand.');
      return;
    }
    modelInput.placeholder = t('Cari model atau combo, mis. "sonnet" atau "combo"…', 'Search a model or combo, e.g. "sonnet" or "combo"…');
    const unknown = selected && !models.some(m => m.id === selected) ? t(' Model saat ini tidak ada di 9router.', ' The current model is not in 9router.') : '';
    el('modelHint').textContent = (isEn ? `${models.length} models available (${models.filter(m => m.isCombo).length} combo). 9router combos fall back across providers automatically.${unknown}` : `${models.length} model tersedia (${models.filter(m => m.isCombo).length} combo). Combo 9router otomatis fallback antar provider.${unknown}`);
  }

  // Nodes of the same role, except the one being edited; inactive ones are listed too (pure backups).
  function renderFallbackOptions(selected) {
    const id = el('nodeId').value;
    const role = el('nodeRole').value;
    const candidates = [...nodes.values()].filter(n => n.role === role && n.id !== id);
    el('nodeFallback').innerHTML = t('<option value="">Tidak ada</option>', '<option value="">None</option>') + candidates
      .map(n => `<option value="${n.id}" ${n.id === selected ? 'selected' : ''}>${escapeHtml(n.name)} — ${escapeHtml(n.model)}${n.isActive ? '' : t(' (nonaktif)', ' (off)')}</option>`)
      .join('');
  }

  // Only planners test their plans; the hint says which tester would run them.
  function renderAutoTesting(checked) {
    const isPlanner = el('nodeRole').value === 'Planner';
    el('nodeAutoTestingBox').classList.toggle('d-none', !isPlanner);
    el('nodeAutoTesting').checked = checked;
    const tester = activeTester();
    el('nodeAutoTestingHint').innerHTML = tester
      ? (isEn ? `Tester in use: <strong>${escapeHtml(tester.name)}</strong> <span class="mono">${escapeHtml(tester.model)}</span>.` : `Tester yang dipakai: <strong>${escapeHtml(tester.name)}</strong> <span class="mono">${escapeHtml(tester.model)}</span>.`)
      : t('<span class="text-warning">Belum ada node Tester aktif. Tambahkan node ber-role Tester dulu; tanpa itu testing dilewati.</span>', '<span class="text-warning">No active Tester node yet. Add a node with the Tester role first; without it testing is skipped.</span>');
  }

  // Only planners read for themselves; the limit means nothing while the switch is off.
  function renderDirectRead(checked, percent) {
    const isPlanner = el('nodeRole').value === 'Planner';
    el('nodeDirectReadBox').classList.toggle('d-none', !isPlanner);
    el('nodeDirectRead').checked = checked;
    el('nodeDirectReadPercent').value = percent;
    el('nodeDirectReadPercent').disabled = !isPlanner || !checked;
  }

  el('nodeDirectRead').addEventListener('change', () => {
    el('nodeDirectReadPercent').disabled = !el('nodeDirectRead').checked;
  });

  // One select per delegable tool; only planners delegate. Keeps the choices made in the form when re-rendered.
  function renderDelegations(selected) {
    const isPlanner = el('nodeRole').value === 'Planner';
    el('nodeDelegationBox').classList.toggle('d-none', !isPlanner);
    if (!isPlanner) return;

    const chosen = new Map((selected || []).map(d => [d.tool, d.toolsNodeId]));
    const toolsNodes = [...nodes.values()].filter(n => n.role === 'ToolsNode');
    // Same list as every row, so one pick can be pushed to all rows at once.
    const allOptions = `<option value="">${isEn ? 'Planner itself' : 'Planner langsung'}</option>` + toolsNodes
      .map(n => `<option value="${n.id}">${escapeHtml(n.name)} — ${escapeHtml(n.model)}${n.isActive ? '' : t(' (nonaktif)', ' (off)')}</option>`)
      .join('');
    el('nodeDelegations').innerHTML = delegableTools.map(([tool, note]) => {
      const current = chosen.get(tool) || '';
      const options = toolsNodes
        .map(n => `<option value="${n.id}" ${n.id === current ? 'selected' : ''}>${escapeHtml(n.name)} — ${escapeHtml(n.model)}${n.isActive ? '' : t(' (nonaktif)', ' (off)')}</option>`)
        .join('');
      return `<div class="col-md-6">
          <label class="d-flex align-items-center gap-2 small mb-0" for="delegate-${tool}">
            <span class="mono text-nowrap" style="min-width: 9.5rem">${tool}</span>
            <select class="form-select form-select-sm" id="delegate-${tool}" data-delegate="${tool}" title="${escapeHtml(note)}" ${toolsNodes.length ? '' : 'disabled'}>
              <option value="">${isEn ? 'Planner itself' : 'Planner langsung'}</option>${options}
            </select>
          </label>
          <div class="text-secondary" style="font-size: .75rem; margin-left: 10rem">${escapeHtml(note)}</div>
        </div>`;
    }).join('');
    const all = el('nodeDelegationAll');
    all.innerHTML = allOptions;
    all.disabled = !toolsNodes.length;
    // Re-rendering rebuilds the options, so the pick is restored by value; a target that is gone falls back to none.
    const preferred = all.dataset.value !== undefined ? all.dataset.value : chosen.get('read_file') ?? '';
    all.value = [...all.options].some(o => o.value === preferred) ? preferred : '';
    el('btnApplyAllDelegations').disabled = !toolsNodes.length;
    el('nodeDelegationHint').textContent = toolsNodes.length
      ? t('Saran hemat: read_file, search_text, find_references, git_diff dan git_show (output terbesar) ke tools node; find_symbol, list_directory dan git_status murah dibiarkan di planner.', 'Thrifty choice: read_file, search_text, find_references, git_diff and git_show (the largest output) to the tools node; the cheap find_symbol, list_directory and git_status stay with the planner.')
      : t('Belum ada node Tools Node. Tambahkan node ber-role Tools Node (model murah) dulu, lalu pilih di sini.', 'No Tools Node yet. Add a node with the Tools Node role (a cheap model) first, then choose it here.');
  }

  function readDelegations() {
    return [...el('nodeDelegations').querySelectorAll('select[data-delegate]')]
      .filter(select => select.value)
      .map(select => ({ tool: select.dataset.delegate, toolsNodeId: select.value }));
  }

  // Bulk pick: remember the choice by value across re-renders, then push it to every row at once.
  el('nodeDelegationAll').addEventListener('change', () => {
    el('nodeDelegationAll').dataset.value = el('nodeDelegationAll').value;
  });

  el('btnApplyAllDelegations').addEventListener('click', () => {
    const value = el('nodeDelegationAll').value;
    [...el('nodeDelegations').querySelectorAll('select[data-delegate]')].forEach(select => {
      select.value = value;
    });
    toast(value
      ? t('Delegasi semua tool diperbarui. Klik Simpan untuk menyimpan.', 'All tool delegations updated. Click Save to store them.')
      : t('Semua tool kembali dijalankan planner. Klik Simpan untuk menyimpan.', 'All tools are back with the planner. Click Save to store them.'));
  });

  const nodeForm = el('nodeForm');
  const nodeValidation = window.AIThread.ui.formValidation(nodeForm);
  const nodeParameters = el('nodeParameters');
  const nodeParameterValues = el('nodeParameterValues');
  const parameterFields = [
    [el('nodeTemperature'), t('Temperatur', 'Temperature')],
    [el('nodeMaxTokens'), t('Maks token', 'Max tokens')],
    [el('nodeConcurrency'), t('Maks paralel', 'Max parallel')],
    [el('nodePriority'), t('Prioritas', 'Priority')]
  ];

  function renderParameterValues() {
    nodeParameterValues.textContent = parameterFields.map(([field, label]) => {
      if (!field.validity.valid) return `${label}: —`;
      const value = field.id === 'nodeTemperature' ? field.value || t('bawaan', 'default') : fmt.number(field.value);
      return `${label}: ${value}`;
    }).join(' · ');
  }
  nodeParameters.addEventListener('input', renderParameterValues);

  function applyRoleDefaults(role) {
    const d = defaults[role];
    el('nodeMaxTokens').value = d.maxTokens;
    el('nodeConcurrency').value = d.concurrency;
    el('nodeTemperature').value = d.temperature;
  }

  async function openModal(node, role = 'Executor') {
    if (!modelsLoaded) await loadModels();
    el('nodeId').value = node?.id || '';
    window.AIThread.nodePromptInspector(node?.id);
    el('nodeName').value = node?.name || '';
    el('nodeRole').value = node?.role || role;
    el('nodePriority').value = node?.manualPriority ?? node?.priority ?? 100;
    const override = el('nodeGroupOverride');
    override.hidden = !activeGroup;
    if (activeGroup) override.textContent = isEn
      ? `Group “${activeGroup.name}” controls activation and priority. The Active and Priority fields here only affect manual mode. Other edits apply to every group using this node.`
      : `Grup “${activeGroup.name}” mengatur node aktif dan prioritas. Kolom Aktif dan Prioritas di sini hanya untuk mode manual. Perubahan lain berlaku di semua grup yang memakai node ini.`;
    sharedSkills = activeGroup && node?.isActive ? activeGroup.skills : [];
    el('nodeSystemPrompt').value = node?.systemPrompt || '';
    nodeSkills = (node?.skills || []).map(s => ({ ...s }));
    el('nodeSkillPrompt').value = '';
    el('nodeSkillSuggestions').innerHTML = '';
    el('nodeSkillSearch').value = '';
    searchResults = [];
    el('nodeSkillSearchResults').classList.remove('show');
    el('nodeSkillSearchResults').innerHTML = '';
    renderSkillChips();
    el('nodeActive').checked = node?.manualIsActive ?? node?.isActive ?? true;
    if (node) {
      el('nodeMaxTokens').value = node.maxTokens;
      el('nodeConcurrency').value = node.maxConcurrency;
      el('nodeTemperature').value = node.temperature ?? '';
    } else {
      applyRoleDefaults(el('nodeRole').value);
    }
    renderModelOptions(node?.model || '');
    const fallbackId = node?.fallbackNodeId || '';
    renderFallbackOptions(fallbackId);
    updateFallbackAllButton();
    delete el('nodeDelegationAll').dataset.value;
    renderDelegations(node?.toolDelegations || []);
    renderDirectRead(node?.directRead ?? false, node?.directReadPercent ?? 100);
    renderAutoTesting(node?.autoTesting ?? false);
    nodeParameters.open = false;
    nodeValidation.reset();
    renderParameterValues();
    el('nodeModalTitle').textContent = node
      ? (isEn ? `Edit node · ${node.name}` : `Ubah node · ${node.name}`)
      : t('Tambah node', 'Add node');
    modal.show();
  }

  el('nodeModal').addEventListener('hidden.bs.modal', () => window.AIThread.nodePromptInspector());

  // The bulk fallback needs at least one sibling of the role to hand the choice to.
  function updateFallbackAllButton() {
    el('btnFallbackAll').disabled = ![...nodes.values()].some(n => n.id !== el('nodeId').value && n.role === el('nodeRole').value);
  }

  el('nodeRole').addEventListener('change', () => {
    if (!el('nodeId').value) {
      applyRoleDefaults(el('nodeRole').value);
      renderParameterValues();
    }
    renderFallbackOptions(el('nodeFallback').value);
    updateFallbackAllButton();
    renderDelegations(readDelegations());
    renderDirectRead(el('nodeDirectRead').checked, el('nodeDirectReadPercent').value);
    renderAutoTesting(el('nodeAutoTesting').checked);
  });

  // The form as the API expects it; the bulk fallback saves through the same shape.
  function nodeBody() {
    const temperature = el('nodeTemperature').value;
    return {
      name: el('nodeName').value.trim(),
      role: el('nodeRole').value,
      model: modelInput.value.trim(),
      temperature: temperature === '' ? null : Number(temperature),
      maxTokens: Number(el('nodeMaxTokens').value),
      maxConcurrency: Number(el('nodeConcurrency').value),
      priority: Number(el('nodePriority').value),
      systemPrompt: el('nodeSystemPrompt').value.trim() || null,
      isActive: el('nodeActive').checked,
      skillIds: nodeSkills.map(s => s.id),
      fallbackNodeId: el('nodeFallback').value || null,
      toolDelegations: el('nodeRole').value === 'Planner' ? readDelegations() : [],
      autoTesting: el('nodeRole').value === 'Planner' && el('nodeAutoTesting').checked,
      directRead: el('nodeRole').value === 'Planner' && el('nodeDirectRead').checked,
      directReadPercent: Number(el('nodeDirectReadPercent').value || 100)
    };
  }

  function saveNode(id) {
    return id ? api.put(`/api/nodes/${id}`, nodeBody()) : api.post('/api/nodes', nodeBody());
  }

  nodeForm.addEventListener('submit', async event => {
    event.preventDefault();
    if (!await nodeValidation.validate()) return;
    try {
      await saveNode(el('nodeId').value);
      modal.hide();
      toast(t('Node tersimpan.', 'Node saved.'));
      loadNodes();
    } catch (error) {
      toast(error.message, 'error');
    }
  });

  // The role-wide fallback touches the other nodes, so it is its own action: it saves the node first (its own fallback
  // included), then hands that choice to every sibling of the role. Nothing is stored when a chain would loop.
  el('btnFallbackAll').addEventListener('click', async () => {
    if (!await nodeValidation.validate()) return;
    const button = el('btnFallbackAll');
    const id = el('nodeId').value;
    const role = el('nodeRole').value;
    const select = el('nodeFallback');
    const fallbackNodeId = select.value || null;
    const target = fallbackNodeId ? select.selectedOptions[0].textContent.trim() : '';
    button.disabled = true;
    try {
      const saved = await saveNode(id);
      el('nodeId').value = saved.id;
      const changed = await api.put(`/api/nodes/${saved.id}/fallback`, { fallbackNodeId });
      toast(changed
        ? (target
          ? (isEn ? `${changed} nodes of the ${role} role now fall back to ${target}.` : `${changed} node ber-role ${role} kini memakai ${target} sebagai cadangan.`)
          : (isEn ? `The fallback was dropped from ${changed} nodes of the ${role} role.` : `Cadangan dilepas dari ${changed} node ber-role ${role}.`))
        : t('Tidak ada node lain yang perlu diubah.', 'No other node needed a change.'));
      loadNodes();
    } catch (error) {
      toast(error.message, 'error');
    } finally {
      button.disabled = false;
    }
  });

  document.querySelector('.node-columns').addEventListener('click', async event => {
    const button = event.target.closest('button');
    if (!button) return;

    if (button.dataset.edit) {
      openModal(nodes.get(button.dataset.edit));
    } else if (button.dataset.delete) {
      const node = nodes.get(button.dataset.delete);
      if (!await window.AIThread.ui.confirmAction((isEn ? `Delete node "${node.name}"?` : `Hapus node "${node.name}"?`), t('Hapus', 'Delete'), true)) return;
      try {
        await api.del(`/api/nodes/${node.id}`);
        toast(t('Node dihapus.', 'Node deleted.'));
        loadNodes();
      } catch (error) {
        toast(error.message, 'error');
      }
    } else if (button.dataset.test) {
      await testModel(button);
    }
  });

  async function testModel(button) {
      const id = button.dataset.test;
      const target = button.closest('.node-card').querySelector('[data-test-result]');
      target.innerHTML = (isEn ? '<span class="text-secondary">Testing…</span>' : '<span class="text-secondary">Menguji…</span>');
      button.disabled = true;
      try {
        const r = await api.post(`/api/nodes/${id}/test`);
        target.innerHTML = r.success
          ? (isEn ? `<span class="text-success">✓ ${fmt.ms(r.latencyMs)} · ${r.tokens} tokens · reply: "${escapeHtml((r.reply || '').substring(0, 60))}"</span>` : `<span class="text-success">✓ ${fmt.ms(r.latencyMs)} · ${r.tokens} token · balasan: "${escapeHtml((r.reply || '').substring(0, 60))}"</span>`)
          : `<span class="text-danger">✕ ${escapeHtml(r.error)}</span>`;
      } catch (error) {
        target.innerHTML = `<span class="text-danger">✕ ${escapeHtml(error.message)}</span>`;
      } finally {
        button.disabled = false;
        await loadHealth();
      }
  }

  // --- Benchmark: recorded Planner timings and an opt-in synthetic estimate ---

  const benchmarkModal = bootstrap.Modal.getOrCreateInstance(el('benchmarkModal'));

  const workKinds = {
    singleEdit: t('Edit satu file', 'Single-file edit'), apiUi: t('API + UI (perkiraan)', 'API + UI (inferred)'),
    other: t('Perubahan lain', 'Other change'), answer: t('Tanpa edit', 'No edits')
  };

  function usageTable(usage) {
    const head = [t('Peran', 'Role'), 'Model', t('Jawaban', 'Replies'), 'Token', 'Cache', t('Waktu jawaban', 'Reply time'),
      t('Antrean node', 'Node queue'), 'Fallback', t('Koreksi edit', 'Edit retries')];
    return `<div class="table-responsive"><table class="table table-sm small mb-1 align-middle">
      <thead><tr>${head.map(h => `<th>${h}</th>`).join('')}</tr></thead><tbody>${usage.map(u => `<tr>
        <td>${escapeHtml(roleLabels[u.role] || u.role)}</td><td class="mono text-break">${escapeHtml(u.model)}</td>
        <td>${fmt.number(u.replies)}</td><td>${fmt.number(u.tokens)}</td><td>${fmt.number(u.cachedTokens)}</td>
        <td>${fmt.ms(u.answerMs)}</td><td>${fmt.ms(u.queueMs)}</td><td>${fmt.number(u.fallbacks)}</td><td>${fmt.number(u.corrections)}</td>
      </tr>`).join('')}</tbody></table></div>`;
  }

  function workflowDetails(w, usage, succeeded) {
    if (!w) return '';
    const path = w.path === 'fast' ? t('Cepat', 'Fast') : w.path === 'standard' ? t('Standar', 'Standard')
      : w.path === 'deep' ? t('Mendalam', 'Deep') : '–';
    const tokens = usage.reduce((sum, row) => sum + row.tokens, 0);
    const tokensPerTask = succeeded > 0 && tokens > 0
      ? `${fmt.number(tokens / succeeded)} (${fmt.number(tokens)} / ${fmt.number(succeeded)})` : '–';
    return `<div class="small my-2" data-workflow-metrics>
      <div><strong>${t('Alur kerja', 'Workflow')}</strong>: ${path}
        · ${t('Mulai tugas pertama', 'First task start')}: ${fmt.ms(w.firstExecutionMs)}
        · ${t('Jalur kritis tugas', 'Task critical path')}: ${fmt.ms(w.criticalPathMs)}
        · ${t('Total waktu slot menganggur', 'Total idle slot time')}: ${fmt.ms(w.idleSlotMs)}</div>
      <div>${t('Baca yang bisa digunakan ulang', 'Eligible reads')}: ${fmt.number(w.toolReads)}
        · ${t('Baca ulang yang dihindari', 'Duplicate reads avoided')}: ${fmt.number(w.reusedToolReads)}
        · ${t('Karakter konteks yang digunakan ulang', 'Context characters reused')}: ${fmt.number(w.reusedContextChars)}</div>
      <div>${t('Token tercatat (semua peran) per tugas berhasil', 'Recorded tokens (all roles) per successful task')}: ${tokensPerTask}</div>
      <div class="text-secondary">${t('Karakter menghitung konteks yang digunakan ulang, bukan token yang dihemat atau biaya. Waktu slot dijumlahkan antar-slot; waktu mulai tidak mencakup jeda menunggu balasan.', 'Characters count reused context, not saved tokens or charges. Idle time is summed across slots; time to first task excludes pauses for replies.')}</div>
    </div>`;
  }

  function measurementRow(m) {
    if (!m) return '';
    const verdict = m.firstPass == null ? t('tanpa hasil pemeriksaan', 'no conclusive check')
      : m.firstPass ? t('lolos pertama', 'first pass') : t('tidak lolos pertama', 'not first pass');
    const kind = workKinds[m.kind] || t('Tidak diketahui', 'Unknown');
    return `<tr><td colspan="9" class="pt-0"><details class="planner-benchmark-measurement"><summary class="small text-secondary">
      ${kind}${m.tasks ? ` · ${m.succeeded}/${m.tasks} ${t('tugas', 'tasks')} · ${verdict} · ${t('putaran perbaikan', 'fix rounds')}: ${m.fixRounds}` : ''}
      · ${t('Rincian per model', 'Model breakdown')}</summary>
      <div class="small my-2">${t('Jawaban awal', 'Initial answer')}: ${fmt.ms(m.answerMs)} · ${t('Sebelum Planner', 'Before Planner')}: ${fmt.ms(m.beforePlannerMs)}
        · Brief: ${fmt.ms(m.briefMs)} · ${t('Baca indeks long / wiki', 'Long / wiki index reads')}: ${m.longReads} / ${m.businessReads}</div>
      ${workflowDetails(m.workflow, m.usage, m.succeeded)}
      ${usageTable(m.usage)}</details></td></tr>`;
  }

  function renderChangeBenchmark(report) {
    const result = el('changeBenchmarkResult');
    const counts = isEn ? `${report.samples} changes · ${report.unmatched} unmatched` : `${report.samples} perubahan · ${report.unmatched} tanpa pasangan`;
    if (!report.comparisons.length) {
      result.textContent = `${counts}. ${t('Belum ada pasangan yang bisa dibandingkan.', 'No comparable pairs yet.')}`;
      return;
    }
    result.innerHTML = `<p class="small">${counts}. ${t('Lolos pertama dihitung per perubahan yang diperiksa. Waktu dan token di tabel utama adalah rata-rata per perubahan; rincian model adalah total.', 'First pass is per inspected change. Times and tokens in the main table are averages per change; model breakdowns show totals.')}</p>`
      + report.comparisons.map(group => `<details class="mb-2"><summary>${workKinds[group.kind]} · ${t('Kasus', 'Case')} <code>${escapeHtml(group.caseKey.slice(0, 10))}</code></summary>
        <div class="table-responsive"><table class="table table-sm align-middle small mt-2"><thead><tr>
          <th>${t('Konfigurasi', 'Configuration')}</th><th>${t('Lolos pertama', 'First pass')}</th><th>${t('Tanpa hasil', 'Unchecked')}</th>
          <th>${t('Putaran perbaikan', 'Fix rounds')}</th><th>${t('Antrean node', 'Node queue')}</th><th>${t('Jawaban awal', 'Initial answer')}</th><th>Token</th>
        </tr></thead><tbody>${group.configurations.map(c => {
          const n = c.threadIds.length;
          const average = field => Math.round(c.usage.reduce((sum, u) => sum + u[field], 0) / n);
          const rate = c.checked ? `${fmt.number(Math.round(1000 * c.passedFirst / c.checked) / 10)}% (${c.passedFirst}/${c.checked})` : '—';
          const models = c.usage.filter(u => u.role === 'Planner' || u.role === 'Executor').map(u => escapeHtml(u.model));
          return `<tr><td class="text-break"><code>${escapeHtml(c.configuration.slice(0, 10))}</code><br>${models.join(' · ')}</td>
            <td class="fw-semibold text-nowrap">${rate}</td><td>${c.unchecked}</td><td>${fmt.number(c.fixRounds / n)}</td>
            <td>${fmt.ms(average('queueMs'))}</td><td>${fmt.ms(Math.round(c.averageAnswerMs))}</td><td>${fmt.number(average('tokens'))}</td></tr>
            <tr><td colspan="7" class="pt-0"><details><summary>${t('Rincian model dan thread', 'Models and threads')} (${n})</summary>
              ${usageTable(c.usage)}${c.threadIds.map(id => `<a class="me-2 mono" href="/Thread/Detail/${encodeURIComponent(id)}">${escapeHtml(id.slice(0, 8))}</a>`).join('')}</details></td></tr>`;
        }).join('')}</tbody></table></div></details>`).join('');
  }

  function renderPlannerBenchmark(threads) {
    document.dispatchEvent(new CustomEvent('benchmark:loaded', { detail: { threads, nodes: [...nodes.values()] } }));
    const result = el('plannerBenchmarkResult');
    if (!threads.length) {
      result.textContent = t('Belum ada thread dengan rincian waktu Planner. Selesaikan satu thread, lalu muat ulang riwayat.', 'No threads with detailed Planner timings yet. Finish a thread, then reload the history.');
      return;
    }

    const rows = threads.map(s => `<tr>
      <td class="text-nowrap"><a class="mono" href="/Thread/Detail/${encodeURIComponent(s.threadId)}">${escapeHtml(s.threadId.slice(0, 8))}</a>
        <div class="small text-secondary">${fmt.dateTime(s.completedAt)}</div>${statusBadge(s.status)}</td>
      <td class="small mono text-break">${escapeHtml(s.model)}</td>
      <td class="text-nowrap">${fmt.number(s.turns)}</td>
      <td class="text-nowrap">${fmt.number(s.tokens)}</td>
      <td class="text-nowrap fw-semibold">${fmt.ms(s.planningMs)}</td>
      <td class="text-nowrap">${fmt.ms(s.modelMs)}</td>
      <td class="text-nowrap">${fmt.ms(s.toolMs)}</td>
      <td class="text-nowrap">${fmt.ms(s.queueMs)}</td>
      <td class="text-nowrap">${fmt.ms(s.totalMs)}</td>
    </tr>${measurementRow(s.measurement)}`).join('');

    result.innerHTML = `<div class="table-responsive planner-benchmark-scroll">
      <table class="table table-sm align-middle">
        <thead><tr>
          <th>${t('Thread', 'Thread')}</th><th>${t('Model terakhir', 'Last model')}</th>
          <th>${t('Giliran', 'Turns')}</th><th>${t('Token Planner', 'Planner tokens')}</th>
          <th>${t('Total Planner', 'Planner total')}</th><th>${t('Waktu model', 'Model time')}</th>
          <th>${t('Waktu tool', 'Tool time')}</th><th>${t('Antrean Planner', 'Planner queue')}</th>
          <th>${t('Total thread', 'Thread total')}</th>
        </tr></thead>
        <tbody>${rows}</tbody>
      </table>
    </div>
    <p class="small text-secondary mb-0">${t('Waktu model mencakup waktu menunggu respons, bukan reasoning saja. Waktu tool mencakup Tools Node. Total Planner bisa mencakup pekerjaan lain; durasi tercatat tidak memasukkan waktu menunggu jawaban Anda.', 'Model time includes waiting for the response, not just reasoning. Tool time includes Tools Nodes. The Planner total can include other work; recorded durations exclude time waiting for your reply.')}
      ${t('Rincian sampai jawaban awal, tanpa pengulangan manual. Antrean node dijumlahkan, termasuk waktu paralel. Cache bagian dari token. Model router bukan identitas provider atau tagihan.', 'Breakdowns stop at the initial answer, excluding manual retries. Node waits are summed, including parallel waits. Cached tokens are part of the total. Router models do not identify providers or charges.')}</p>`;
  }

  async function loadPlannerBenchmark() {
    el('plannerBenchmarkPane').hidden = false;
    el('syntheticBenchmarkPane').hidden = true;
    const button = el('btnPlannerBenchmark');
    if (button.disabled) return;
    button.disabled = true;
    const result = el('plannerBenchmarkResult');
    const comparison = el('changeBenchmarkResult');
    comparison.textContent = result.textContent = t('Memuat riwayat…', 'Loading history…');
    try {
      await Promise.all([
        api.get('/api/nodes/benchmark/planner-threads').then(renderPlannerBenchmark).catch(error => { result.textContent = error.message; }),
        api.get('/api/nodes/benchmark/changes').then(renderChangeBenchmark).catch(error => { comparison.textContent = error.message; })
      ]);
    } finally {
      button.disabled = false;
    }
  }

  function benchmarkStage(s) {
    const failed = s.failed > 0 ? ` <span class="text-danger" title="${escapeHtml(s.error || '')}">${isEn ? `${s.failed} failed` : `${s.failed} gagal`}</span>` : '';
    const unstable = s.unstable ? ` <span class="badge text-bg-warning">${t('tidak stabil', 'unstable')}</span>` : '';
    const slow = s.isBottleneck ? ` <span class="badge text-bg-danger">${t('porsi terbesar', 'largest share')}</span>` : '';
    return `<tr>
        <td>
          <div class="fw-semibold">${escapeHtml(s.nodeName)}${slow}${unstable}</div>
          <div class="small text-secondary mono text-break">${escapeHtml(roleLabels[s.role] || s.role)} · ${escapeHtml(s.model)} · ${fmt.number(s.contextTokens)} token</div>
        </td>
        <td class="text-nowrap">${s.calls}×</td>
        <td class="text-nowrap" title="${s.minMs == null ? '' : `${fmt.ms(s.minMs)} – ${fmt.ms(s.maxMs)}`}">${s.medianMs == null ? '—' : fmt.ms(s.medianMs)}${failed}</td>
        <td class="text-nowrap">${s.estimatedMs == null ? '—' : fmt.ms(s.estimatedMs)}</td>
        <td style="min-width: 6rem">
          <div class="progress" role="progressbar" aria-valuenow="${s.sharePercent}" aria-valuemin="0" aria-valuemax="100" title="${s.sharePercent}%">
            <div class="progress-bar ${s.isBottleneck ? 'bg-danger' : ''}" style="width: ${s.sharePercent}%"></div>
          </div>
        </td>
      </tr>`;
  }

  function renderBenchmark(r) {
    const summary = r.bottleneckNode
      ? (isEn
        ? `One small change: about <strong>${fmt.ms(r.estimatedMs)}</strong> of model time. Largest estimated share: <strong>${escapeHtml(r.bottleneckNode)}</strong>.`
        : `Satu perubahan kecil: sekitar <strong>${fmt.ms(r.estimatedMs)}</strong> waktu model. Porsi perkiraan terbesar: <strong>${escapeHtml(r.bottleneckNode)}</strong>.`)
      : t('Tidak ada node yang berhasil diukur.', 'No node could be measured.');
    const table = r.stages.length ? `<div class="table-responsive">
        <table class="table table-sm align-middle">
          <thead><tr>
            <th>Node</th>
            <th>${t('Panggilan', 'Calls')}</th>
            <th>${t('Median', 'Median')}</th>
            <th>${t('Perkiraan', 'Estimate')}</th>
            <th>${t('Porsi', 'Share')}</th>
          </tr></thead>
          <tbody>${r.stages.map(benchmarkStage).join('')}</tbody>
        </table>
      </div>
      <div class="form-text mb-3">${isEn ? `${r.samplesPerModel} calls per model and context size. Nodes with the same model and context size are measured once.` : `${r.samplesPerModel} panggilan per model dan ukuran konteks. Node dengan model dan ukuran konteks yang sama diukur sekali.`}</div>` : '';
    el('benchmarkResult').innerHTML = `<p>${summary}</p>${table}
      <div class="fw-semibold small mb-1">${t('Tips', 'Tips')}</div>
      <ul class="small mb-0">${r.tips.map(tip => `<li>${escapeHtml(tip)}</li>`).join('')}</ul>`;
  }

  async function runBenchmark() {
    el('plannerBenchmarkPane').hidden = true;
    el('syntheticBenchmarkPane').hidden = false;
    el('btnBenchmarkAgain').disabled = true;
    el('benchmarkResult').innerHTML = `<div class="d-flex align-items-center gap-2 text-secondary"><span class="spinner-border spinner-border-sm" aria-hidden="true"></span> ${t('Mengukur node, bisa sampai beberapa menit kalau modelnya lambat…', 'Measuring the nodes, this can take a few minutes when the models are slow…')}</div>`;
    try {
      renderBenchmark(await api.post('/api/nodes/benchmark'));
    } catch (error) {
      el('benchmarkResult').innerHTML = `<div class="text-danger">✕ ${escapeHtml(error.message)}</div>`;
    } finally {
      el('btnBenchmarkAgain').textContent = t('Ulangi tes sintetis', 'Run synthetic test again');
      el('btnBenchmarkAgain').disabled = false;
    }
  }

  el('btnBenchmark').addEventListener('click', () => {
    benchmarkModal.show();
    loadPlannerBenchmark();
  });
  el('btnPlannerBenchmark').addEventListener('click', loadPlannerBenchmark);
  el('btnBenchmarkAgain').addEventListener('click', runBenchmark);

  // --- Skills: suggested by the skill orchestrator, picked by the user, saved as part of the node ---

  const maxSkills = 10;
  let nodeSkills = [];
  let sharedSkills = [];

  function addPersonalSkills(candidates) {
    const effective = new Set([...sharedSkills, ...nodeSkills].map(s => s.id));
    let added = 0;
    for (const skill of candidates) {
      if (nodeSkills.some(s => s.id === skill.id)) continue;
      if (!effective.has(skill.id) && effective.size >= maxSkills) continue;
      effective.add(skill.id);
      nodeSkills.push({ id: skill.id, name: skill.name, description: skill.description, sourceName: skill.sourceName });
      added++;
    }
    if (added < candidates.length) toast(t('Maksimal 10 skill unik per node, termasuk skill grup.', 'Up to 10 unique skills per node, including group skills.'), 'info');
    return added;
  }
  let suggestions = [];

  // Bulk buttons follow the two lists they act on: the attached chips and the visible search results.
  function updateSkillBulkButtons() {
    el('btnDetachAllSkills').disabled = !nodeSkills.length;
    el('btnApplyAllSkills').disabled = !searchResults.length;
  }

  function renderSkillChips() {
    const inherited = el('nodeInheritedSkills');
    inherited.hidden = !sharedSkills.length;
    if (sharedSkills.length) inherited.textContent = t('Skill dari grup (diatur di grup, tanpa duplikat): ', 'Group skills (managed in the group, duplicates skipped): ') + sharedSkills.map(s => s.name).join(', ');
    el('nodeSkillChips').innerHTML = nodeSkills.length
      ? nodeSkills.map((s, i) => `<span class="badge rounded-pill text-bg-primary d-inline-flex align-items-center gap-1" title="${escapeHtml(s.description || '')}">
          🧩 ${escapeHtml(s.name)}
          <button type="button" class="btn-close btn-close-white" style="font-size: .55rem" data-remove-skill="${i}" aria-label="Lepas ${escapeHtml(s.name)}"></button>
        </span>`).join('')
      : t('<span class="small text-secondary">Belum ada skill pribadi.</span>', '<span class="small text-secondary">No personal skills yet.</span>');
    updateSkillBulkButtons();
  }

  el('nodeSkillChips').addEventListener('click', event => {
    const button = event.target.closest('[data-remove-skill]');
    if (!button) return;
    nodeSkills.splice(Number(button.dataset.removeSkill), 1);
    renderSkillChips();
    if (el('nodeSkillSearchResults').classList.contains('show')) renderSearchResults();
  });

  // Bulk detach: the whole chip list goes at once; nothing is stored until Save.
  el('btnDetachAllSkills').addEventListener('click', () => {
    if (!nodeSkills.length) return;
    const count = nodeSkills.length;
    nodeSkills = [];
    renderSkillChips();
    if (el('nodeSkillSearchResults').classList.contains('show')) renderSearchResults();
    toast(isEn ? `${count} skills detached. Click Save to store the node.` : `${count} skill dilepas. Klik Simpan untuk menyimpan node.`);
  });

  // --- Manual search: dropdown over the skill store, matching name, description, tags, source and SKILL.md content ---

  const maxSearchResults = 50;
  let searchResults = [];
  let searchTerms = [];
  let searchSeq = 0;

  function highlight(text, terms) {
    const safe = escapeHtml(text || '');
    if (!terms.length) return safe;
    const pattern = terms.map(t => escapeHtml(t).replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|');
    return safe.replace(new RegExp(`(${pattern})`, 'gi'), '<mark class="px-0">$1</mark>');
  }

  function renderSearchResults(message) {
    const target = el('nodeSkillSearchResults');
    if (message) {
      target.innerHTML = `<div class="dropdown-item-text small text-secondary">${message}</div>`;
    } else if (!searchResults.length) {
      target.innerHTML = searchTerms.length
        ? t('<div class="dropdown-item-text small text-secondary">Tidak ada skill yang cocok.</div>', '<div class="dropdown-item-text small text-secondary">No matching skill.</div>')
        : t('<div class="dropdown-item-text small text-secondary">Gudang skill kosong. Tambahkan sumber di menu <a href="/Skill">Skill</a>.</div>', '<div class="dropdown-item-text small text-secondary">The skill store is empty. Add a source in the <a href="/Skill">Skill</a> menu.</div>');
    } else {
      const shown = searchResults.slice(0, maxSearchResults);
      target.innerHTML = shown.map((s, i) => {
        const attached = nodeSkills.some(n => n.id === s.id);
        return `<button type="button" class="dropdown-item text-wrap border-bottom py-2 ${attached ? 'active' : ''}" data-search-result="${i}">
          <span class="fw-semibold">${attached ? '✓ ' : ''}${highlight(s.name, searchTerms)}</span>
          <span class="small text-secondary">· ${escapeHtml(s.sourceName)}${attached ? t(' · terpasang (klik untuk melepas)', ' · attached (click to detach)') : ''}</span>
          <span class="d-block small">${highlight(s.description, searchTerms)}</span>
          ${s.snippet ? (isEn ? `<span class="d-block small text-secondary fst-italic">content: ${highlight(s.snippet, searchTerms)}</span>` : `<span class="d-block small text-secondary fst-italic">isi: ${highlight(s.snippet, searchTerms)}</span>`) : ''}
        </button>`;
      }).join('') + (searchResults.length > shown.length
        ? (isEn ? `<div class="dropdown-item-text small text-secondary">${searchResults.length - shown.length} more skills — narrow the keywords.</div>` : `<div class="dropdown-item-text small text-secondary">${searchResults.length - shown.length} skill lain — persempit kata kunci.</div>`)
        : '');
    }
    updateSkillBulkButtons();
    target.classList.add('show');
  }

  async function searchSkills() {
    const query = el('nodeSkillSearch').value.trim();
    const seq = ++searchSeq;
    renderSearchResults((isEn ? 'Searching…' : 'Mencari…'));
    try {
      const results = await api.get(`/api/skills${query ? `?query=${encodeURIComponent(query)}` : ''}`);
      if (seq !== searchSeq) return;
      searchResults = results;
      searchTerms = query.split(/\s+/).filter(Boolean);
      renderSearchResults();
    } catch (error) {
      if (seq === searchSeq) renderSearchResults(`<span class="text-danger">${escapeHtml(error.message)}</span>`);
    }
  }

  function closeSearch() {
    el('nodeSkillSearchResults').classList.remove('show');
  }

  el('nodeSkillSearch').addEventListener('input', debounce(searchSkills, 250));
  el('nodeSkillSearch').addEventListener('focus', searchSkills);
  el('nodeSkillSearch').addEventListener('keydown', event => {
    if (event.key === 'Escape' && el('nodeSkillSearchResults').classList.contains('show')) {
      event.preventDefault();
      event.stopPropagation();
      closeSearch();
    } else if (event.key === 'Enter') {
      event.preventDefault();
    }
  });
  el('nodeSkillSearchResults').addEventListener('mousedown', event => event.preventDefault());
  el('nodeSkillSearchResults').addEventListener('click', event => {
    const item = event.target.closest('[data-search-result]');
    if (!item) return;
    const skill = searchResults[Number(item.dataset.searchResult)];
    const index = nodeSkills.findIndex(n => n.id === skill.id);
    if (index >= 0) {
      nodeSkills.splice(index, 1);
    } else if (!addPersonalSkills([skill])) return;
    renderSkillChips();
    renderSearchResults();
  });

  // Bulk attach: every visible search result joins the node, up to the per-node limit.
  el('btnApplyAllSkills').addEventListener('click', event => {
    // The rows must stay visible to show their ✓ marks, so the document listener that closes the dropdown is skipped.
    event.stopPropagation();
    const fresh = searchResults.filter(s => !nodeSkills.some(n => n.id === s.id));
    if (!fresh.length) return toast(t('Semua hasil pencarian sudah terpasang.', 'Every search result is already attached.'), 'info');
    const added = addPersonalSkills(fresh);
    if (!added) return;
    renderSkillChips();
    renderSearchResults();
    toast(isEn ? `${added} skills attached. Click Save to store the node.` : `${added} skill terpasang. Klik Simpan untuk menyimpan node.`);
  });
  document.addEventListener('click', event => {
    if (!el('nodeSkillSearchBox').contains(event.target)) closeSearch();
  });

  function renderSuggestions() {
    const target = el('nodeSkillSuggestions');
    if (!suggestions.length) {
      target.innerHTML = t('<div class="small text-secondary">Tidak ada skill di gudang yang cocok. Coba tulis kebutuhan dengan kata lain, atau tambahkan sumber skill di menu <a href="/Skill">Skill</a>.</div>', '<div class="small text-secondary">No skill in the store matches. Try describing the need in other words, or add a skill source in the <a href="/Skill">Skill</a> menu.</div>');
      return;
    }
    const items = suggestions.map((s, i) => {
      const attached = nodeSkills.some(n => n.id === s.id);
      return `<label class="list-group-item d-flex gap-2 align-items-start">
        <input class="form-check-input mt-1" type="checkbox" data-suggestion="${i}" ${s.recommended || attached ? 'checked' : ''} ${attached ? 'disabled' : ''} />
        <span>
          <span class="fw-semibold">${escapeHtml(s.name)}</span>
          <span class="small text-secondary">· ${escapeHtml(s.sourceName)} · cocok ${Math.round(s.score * 100)}%${attached ? t(' · sudah terpasang', ' · already attached') : ''}</span>
          <span class="d-block small">${escapeHtml(s.reason || s.description)}</span>
        </span>
      </label>`;
    }).join('');
    target.innerHTML = (isEn ? `<div class="list-group list-group-flush border rounded mb-2">${items}</div>
      <div class="d-flex justify-content-end gap-2">
        <button type="button" class="btn btn-outline-secondary btn-sm" id="btnDismissSkills">Close</button>
        <button type="button" class="btn btn-primary btn-sm" id="btnApplySkills">Apply chosen skills</button>
      </div>` : `<div class="list-group list-group-flush border rounded mb-2">${items}</div>
      <div class="d-flex justify-content-end gap-2">
        <button type="button" class="btn btn-outline-secondary btn-sm" id="btnDismissSkills">Tutup</button>
        <button type="button" class="btn btn-primary btn-sm" id="btnApplySkills">Terapkan skill terpilih</button>
      </div>`);
  }

  el('btnSuggestSkills').addEventListener('click', async () => {
    const prompt = el('nodeSkillPrompt').value.trim();
    if (!prompt) {
      el('nodeSkillPrompt').focus();
      return toast(t('Tulis dulu kebutuhan node, mis. "aku butuh kamu bisa menjadi engineer yang handal".', 'Describe what the node needs first, e.g. "I need you to be a reliable engineer".'), 'info');
    }
    const button = el('btnSuggestSkills');
    button.disabled = true;
    el('nodeSkillSuggestions').innerHTML = t('<div class="small text-secondary">Skill Orchestrator sedang mencari di gudang skill…</div>', '<div class="small text-secondary">The Skill Orchestrator is searching the skill store…</div>');
    try {
      suggestions = await api.post('/api/skills/suggest', { prompt, role: el('nodeRole').value });
      renderSuggestions();
    } catch (error) {
      suggestions = [];
      el('nodeSkillSuggestions').innerHTML = `<div class="small text-danger">${escapeHtml(error.message)}</div>`;
    } finally {
      button.disabled = false;
    }
  });

  el('nodeSkillSuggestions').addEventListener('click', event => {
    if (event.target.id === 'btnDismissSkills') {
      suggestions = [];
      el('nodeSkillSuggestions').innerHTML = '';
    } else if (event.target.id === 'btnApplySkills') {
      const picked = Array.from(el('nodeSkillSuggestions').querySelectorAll('input[data-suggestion]:checked:not(:disabled)'))
        .map(input => suggestions[Number(input.dataset.suggestion)]);
      const added = addPersonalSkills(picked);
      renderSkillChips();
      suggestions = [];
      el('nodeSkillSuggestions').innerHTML = added
        ? t('<div class="small text-success">Skill ditempel. Klik Simpan untuk menyimpan node.</div>', '<div class="small text-success">Skills attached. Click Save to save the node.</div>')
        : '';
    }
  });

  // --- Background task models: the wiki writer and the Skill Orchestrator. Saved through the same settings API as the
  // Setting menu, so both places show one choice. ---
  const taskModal = bootstrap.Modal.getOrCreateInstance(el('taskModal'));
  const tasks = { wiki: null, skill: null };
  const taskModel = el('taskModel');
  let taskChoices = [];
  const resetTaskModel = modelCombo(taskModel, () => taskChoices, () => t('Tidak ada model yang cocok.', 'No matching models.'));

  // The planner an empty task model falls back to (BusinessMemoryWriter/SkillAi.ResolveModelAsync).
  const activePlanner = () => [...nodes.values()].filter(n => n.role === 'Planner' && n.isActive)
    .sort((a, b) => a.priority - b.priority || a.name.localeCompare(b.name))[0];

  function taskModelLine(model) {
    if (model) return `<div class="mono small text-truncate" title="${escapeHtml(model)}">${escapeHtml(model)}</div>`;
    const planner = activePlanner();
    const text = planner
      ? (isEn ? `automatic → ${planner.model}` : `otomatis → ${planner.model}`)
      : t('otomatis — belum ada node Planner aktif', 'automatic — no active Planner node yet');
    return `<div class="mono small text-truncate ${planner ? 'text-secondary' : 'text-warning'}" title="${escapeHtml(text)}">${escapeHtml(text)}</div>`;
  }

  function taskCard(kind, role, name, model, detail, isActive, link) {
    return `<div class="card node-card role-${role} mb-2 ${isActive ? '' : 'inactive'}">
      <div class="card-body py-2">
        <div class="d-flex justify-content-between align-items-start gap-2">
          <div class="node-card-title">
            <div class="fw-semibold text-truncate" title="${escapeHtml(name)}">${escapeHtml(name)}
              ${isActive ? '' : `<span class="badge text-bg-secondary">${t('nonaktif', 'off')}</span>`}</div>
            ${taskModelLine(model)}
          </div>
          <div class="btn-group btn-group-sm flex-shrink-0">
            ${link ? `<a class="btn btn-outline-secondary" href="${link.href}">${link.label}</a>` : ''}
            <button type="button" class="btn btn-outline-secondary" data-test="background/${kind}">Test</button>
            <button type="button" class="btn btn-outline-secondary" data-task-edit="${kind}">Edit</button>
          </div>
        </div>
        <div class="small text-secondary mt-1 text-truncate" title="${escapeHtml(detail)}">${escapeHtml(detail)}</div>
        ${healthRow(model || activePlanner()?.model)}
        <div class="small mt-1" data-test-result></div>
      </div>
    </div>`;
  }

  function renderTasks() {
    const loading = t('<div class="small text-secondary">Memuat…</div>', '<div class="small text-secondary">Loading…</div>');
    const wiki = tasks.wiki;
    el('task-wiki').innerHTML = wiki
      ? taskCard('wiki', 'WikiWriter', t('Penulis wiki bisnis', 'Business wiki writer'), wiki.model,
        (wiki.enabled
          ? (isEn ? `automatic every ${wiki.intervalHours} h` : `otomatis tiap ${wiki.intervalHours} jam`)
          : t('otomatis mati — Perbarui sekarang di menu Memori tetap bisa', 'automatic off — Update now in the Memory menu still works'))
          + (wiki.effectiveDeveloperName ? ` · ${wiki.effectiveDeveloperName}` : ''),
        wiki.enabled, null)
      : loading;
    const skill = tasks.skill;
    const skilled = [...nodes.values()].filter(n => n.skills?.length || n.groupSkills?.length).length;
    el('task-skill').innerHTML = skill
      ? taskCard('skill', 'SkillOrchestrator', 'Skill Orchestrator', skill.model,
        isEn
          ? `${fmt.number(skill.maxPromptChars)} skill characters per node · ${skilled} nodes use skills`
          : `batas ${fmt.number(skill.maxPromptChars)} karakter skill per node · ${skilled} node memakai skill`,
        true, { href: '/Skill', label: t('Gudang', 'Store') })
      : loading;
  }

  async function loadTasks() {
    try {
      [tasks.wiki, tasks.skill] = await Promise.all([api.get('/api/business/settings'), api.get('/api/skills/settings')]);
    } catch (error) {
      toast(error.message, 'error');
    }
    renderTasks();
  }

  async function openTaskModal(kind) {
    const s = tasks[kind];
    if (!s) return;
    if (!modelsLoaded) await loadModels();
    const isWiki = kind === 'wiki';
    el('taskKind').value = kind;
    el('taskModalTitle').textContent = isWiki ? 'Wiki Writer' : 'Skill Orchestrator';

    const planner = activePlanner();
    const automatic = planner
      ? (isEn ? `Automatic — the Planner node model (${planner.model})` : `Otomatis — model node Planner (${planner.model})`)
      : t('Otomatis — model node Planner', 'Automatic — the Planner node model');
    taskChoices = [{ id: '', label: automatic }];
    if (s.model && !models.some(m => m.id === s.model)) taskChoices.push({ id: s.model });
    taskChoices.push(...models);
    taskModel.placeholder = automatic;
    resetTaskModel(s.model);
    el('taskModelHint').textContent = !modelsLoaded
      ? t('9router tidak dapat dihubungi — hanya model tersimpan yang bisa dipilih.', '9router cannot be reached — only the saved model can be chosen.')
      : isWiki
        ? t('Model yang teliti dan bisa membaca gambar (untuk screenshot), mis. model planner.', 'A careful model that can read images (for screenshots), e.g. the planner model.')
        : t('Pilih model yang pandai menilai, mis. model planner. Dipakai saat menarik link dan saat mencari skill untuk node.', 'Choose a model that judges well, e.g. the planner model. Used when pulling links and when finding skills for a node.');

    el('taskWikiFields').classList.toggle('d-none', !isWiki);
    el('taskSkillFields').classList.toggle('d-none', isWiki);
    if (isWiki) {
      el('taskWikiEnabled').checked = s.enabled;
      el('taskWikiInterval').value = s.intervalHours;
      el('taskWikiDeveloper').value = s.developerName || '';
      el('taskWikiDeveloper').placeholder = s.gitUserName || s.effectiveDeveloperName || '';
    } else {
      el('taskSkillMaxChars').value = s.maxPromptChars;
    }
    taskModal.show();
  }

  // Saved from the first-run popup while this page is open.
  document.addEventListener('aithread:developer-name', event => {
    tasks.wiki = event.detail;
    renderTasks();
  });

  el('taskColumns').addEventListener('click', event => {
    const button = event.target.closest('button');
    if (button?.dataset.taskEdit) openTaskModal(button.dataset.taskEdit);
    if (button?.dataset.test) testModel(button);
  });

  el('taskForm').addEventListener('submit', async event => {
    event.preventDefault();
    const model = taskModel.value.trim();
    if (!taskChoices.some(m => m.id === model)) {
      taskModel.setCustomValidity(t('Pilih model dari daftar, atau kosongkan untuk memakai Planner.', 'Choose a model from the list, or clear the field to use the Planner.'));
      taskModel.reportValidity();
      return;
    }
    try {
      if (el('taskKind').value === 'wiki') {
        tasks.wiki = await api.put('/api/business/settings', {
          enabled: el('taskWikiEnabled').checked,
          intervalHours: Number(el('taskWikiInterval').value),
          model: model || null,
          developerName: el('taskWikiDeveloper').value.trim() || null
        });
        toast(t('Pengaturan business memory tersimpan.', 'Business memory settings saved.'));
      } else {
        tasks.skill = await api.put('/api/skills/settings', { model: model || null, maxPromptChars: Number(el('taskSkillMaxChars').value) });
        toast(t('Pengaturan Skill tersimpan.', 'Skill settings saved.'));
      }
      taskModal.hide();
      renderTasks();
    } catch (error) {
      toast(error.message, 'error');
    }
  });

  document.addEventListener('nodegroups:changed', loadNodes);
  el('btnAddNode').addEventListener('click', () => openModal(null));
  el('btnRefreshModels').addEventListener('click', () => loadModels(true));

  loadNodes();
  loadModels();
  loadTasks();
  // A pulled or deleted skill source can add or remove skills from nodes.
  const source = stream('types=node', {
    'node.changed': debounce(loadNodes, 300),
    'node.health': ({ data }) => {
      healthRevision++;
      updateHealth(data.model, data.health);
    }
  });
  loadHealth();
  source.addEventListener('open', loadHealth);
  // The next request probes the model, not this timer. No background token use.
  setInterval(() => {
    for (const [model, state] of health) {
      if (state.status === 'cooldown' && Date.parse(state.retryAt) <= Date.now())
        updateHealth(model, { ...state, status: 'ready' });
    }
  }, 1000);
})();
