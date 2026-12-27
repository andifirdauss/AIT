(() => {
  'use strict';
  const { api, escapeHtml: esc, t, debounce, ui, fmt } = window.AIThread;
  const id = window.projectId;
  const url = `/api/projects/${id}/repo-intelligence`;
  const el = name => document.getElementById('repo' + name);
  const view = el('View'), search = el('Search'), results = el('Results');
  const names = new Map([[id, t('Project ini', 'This project')]]);
  const selected = new Set([id]);
  const pageSize = 12;
  let report, incoming, rows, focus = null, page = 0;

  function status(message, error = false) {
    el('Status').textContent = message;
    el('Status').classList.toggle('text-danger', error);
  }

  let loading = false;
  el('Choices').addEventListener('toggle', async () => {
    if (!el('Choices').open || loading || el('Projects').querySelector('input')) return;
    loading = true;
    el('Projects').textContent = t('Memuat…', 'Loading…');
    try {
      const projects = await api.get(`${url}/projects`);
      const counts = new Map();
      for (const project of projects) counts.set(project.name, (counts.get(project.name) || 0) + 1);
      for (const project of projects) {
        const suffix = counts.get(project.name) > 1 ? ` · ${project.id.slice(0, 8)}` : '';
        names.set(project.id, (project.name || project.id) + suffix);
      }
      el('Projects').innerHTML = projects.filter(p => p.id !== id).map(p =>
        `<label class="d-flex gap-2 py-1 text-break"><input type="checkbox" class="form-check-input flex-shrink-0" value="${esc(p.id)}">${esc(names.get(p.id))}</label>`
      ).join('') || t('Tidak ada project lain.', 'No other projects.');
    } catch (error) {
      el('Projects').textContent = error.message;
    } finally { loading = false; }
  });

  el('Projects').addEventListener('change', ({ target }) => {
    if (target.checked) selected.add(target.value);
    else selected.delete(target.value);
    for (const box of el('Projects').querySelectorAll('input')) box.disabled = !box.checked && selected.size >= 5;
    el('Selection').textContent = selected.size === 1 ? t('Hanya project ini', 'This project only')
      : Array.from(selected, key => names.get(key)).join(' · ');
    el('Report').hidden = true;
    status('');
  });

  el('Linked').addEventListener('click', async () => {
    if (loading) return;
    el('Scope').disabled = true;
    try {
      const graph = await api.get(`/api/discovery/${id}`);
      const linked = new Set(graph.links.filter(edge => edge.status === 'linked' && edge.targetId !== id).map(edge => edge.targetId));
      const inputs = [...el('Projects').querySelectorAll('input')];
      const chosen = inputs.filter(box => linked.has(box.value));
      if (chosen.length !== linked.size || chosen.length > 4 || !chosen.length) {
        status(!linked.size ? t('Belum ada proyek terhubung.', 'No linked projects yet.')
          : chosen.length !== linked.size ? t('Muat ulang untuk melihat proyek yang baru terdaftar.', 'Reload to see newly registered projects.')
          : t('Ada lebih dari empat proyek terhubung. Pilih hingga empat secara manual.', 'More than four linked projects. Select up to four manually.'), true);
        return;
      }
      for (const input of inputs) {
        input.checked = linked.has(input.value);
        input.dispatchEvent(new Event('change', { bubbles: true }));
      }
    } catch (error) { status(error.message, true); }
    finally { el('Scope').disabled = false; }
  });

  el('Analyze').addEventListener('click', async () => {
    el('Scope').disabled = true;
    el('Report').hidden = true;
    status(t('Membaca kode…', 'Reading code…'));
    try {
      report = await api.post(url, { projectIds: [...selected] });
      incoming = new Map();
      for (const edge of report.edges) {
        if (!incoming.has(edge.to)) incoming.set(edge.to, []);
        incoming.get(edge.to).push(edge);
      }
      el('Coverage').textContent = report.coverage.map(c =>
        `${names.get(c.projectId)}: ${c.files.toLocaleString()} ${t('berkas', c.files === 1 ? 'file' : 'files')}${c.partial ? t(' (sebagian)', ' (partial)') : ''}`
      ).join(' · ');
      const incomplete = report.limited || report.coverage.some(c => c.partial);
      status(incomplete ? t('Hasil sebagian. Ada berkas yang tidak terbaca atau batas analisis tercapai.',
        'Partial results. Some files could not be read or an analysis limit was reached.') : '', incomplete);
      focus = null;
      search.value = '';
      view.value = 'flows';
      el('Report').hidden = false;
      filter();
    } catch (error) { status(error.message, true); }
    finally { el('Scope').disabled = false; }
  });

  function site(index, line) {
    const s = report.sites[index];
    const label = s.layer === 'Service' ? t('Layanan', 'Service') : s.layer;
    return `<button type="button" data-node="${index}" class="btn btn-link p-0 text-start text-break" style="white-space:normal">
      <span class="text-secondary small">${esc(label)}</span> ${esc(s.symbol)}</button>
      <span class="text-secondary">${esc(names.get(s.projectId))} · <span class="mono">${esc(s.file)}:${line ?? s.line}</span></span>`;
  }

  // One shortest incoming chain per caller. Cycles and repeated references do not inflate the count.
  function impact(start) {
    const queue = [start], visited = new Set(queue), paths = [];
    for (let i = 0; i < queue.length; i++) {
      for (const edge of incoming.get(queue[i]) || []) {
        if (visited.has(edge.from)) continue;
        visited.add(edge.from);
        queue.push(edge.from);
        paths.push(edge);
      }
    }
    return paths;
  }

  function filter() {
    if (!report || el('Report').hidden) return;
    page = 0;
    const query = search.value.trim().toLowerCase();
    const match = index => {
      if (!query) return true;
      const s = report.sites[index];
      return `${s.symbol} ${s.file} ${names.get(s.projectId)} ${s.layer}`.toLowerCase().includes(query);
    };
    let explanation;
    el('Focus').replaceChildren();
    switch (view.value) {
      case 'flows':
        explanation = t('Contoh alur berdasarkan panggilan di kode, bukan aktivitas pengguna. Pilih simbol untuk melihat dampak perubahan.',
          'Sample paths based on code references, not user activity. Select a symbol to see change impact.');
        rows = report.flows.filter(path => path.some(match));
        break;
      case 'candidates':
        explanation = t('Tidak ditemukan pemanggil yang jelas di kode terpilih. Periksa klien eksternal, pemanggilan dinamis, dan cakupan analisis sebelum menghapus kode.',
          'No clear callers found in the selected code. Check external clients, dynamic calls and scan coverage before removing code.');
        rows = report.candidates.filter(match);
        break;
      case 'cross':
        explanation = t('Panggilan antarproject berdasarkan kecocokan unik rute atau simbol. Sertakan project lain lalu analisis lagi untuk membandingkan.',
          'Calls between projects inferred from unique routes or symbols. Include other projects and analyze again to compare.');
        rows = report.edges.filter(e => report.sites[e.from].projectId !== report.sites[e.to].projectId && (match(e.from) || match(e.to)));
        break;
      case 'impact':
        if (focus === null) {
          explanation = t('Pilih simbol untuk melihat pemanggil langsung dan tidak langsung yang mungkin terdampak.',
            'Choose a symbol to see direct and indirect callers that may be affected.');
          rows = report.sites.map((_, index) => index).filter(match);
        } else {
          explanation = t('Pemanggil yang mungkin terdampak, dari yang terdekat. Nomor baris menunjukkan lokasi panggilan.',
            'Potentially affected callers, nearest first. Line numbers indicate call sites.');
          el('Focus').innerHTML = `${site(focus)} <button class="btn btn-sm btn-outline-secondary" type="button" data-clear>${t('Pilih ulang', 'Choose another')}</button>`;
          rows = impact(focus).filter(e => match(e.from));
        }
        break;
    }
    el('Explanation').textContent = explanation;
    render();
  }

  function render() {
    const start = page * pageSize, end = Math.min(start + pageSize, rows.length);
    el('Count').textContent = rows.length ? `${start + 1}–${end} / ${rows.length.toLocaleString()}` : t('Tidak ada hasil yang cocok.', 'No matching results.');
    el('Previous').disabled = !page;
    el('Next').disabled = end >= rows.length;
    results.innerHTML = rows.slice(start, end).map(row => {
      let content;
      if (Array.isArray(row)) content = `<ol class="mb-0 ps-4">${row.map(n => `<li>${site(n)}</li>`).join('')}</ol>`;
      else if (typeof row === 'number') content = site(row);
      else content = `${site(row.from, row.line)} <span class="text-secondary">${t('merujuk ke', 'references')}</span> ${site(row.to)}`;
      return `<div class="border-top py-2">${content}</div>`;
    }).join('');
    results.scrollTop = 0;
  }

  el('Previous').onclick = () => { page--; render(); };
  el('Next').onclick = () => { page++; render(); };
  search.addEventListener('input', debounce(filter));
  view.onchange = () => { focus = null; search.value = ''; filter(); };
  el('Report').addEventListener('click', event => {
    const button = event.target.closest('button[data-node], button[data-clear]');
    if (!button) return;
    focus = button.hasAttribute('data-clear') ? null : Number(button.dataset.node);
    view.value = 'impact';
    search.value = '';
    filter();
    search.focus();
  });

  // Impact has its own scope: graph selections can include unrelated projects and do not grant access here.
  const impactUrl = `${url}/impact`;
  const choices = el('ContractChoices'), scope = el('ContractScope'), commit = el('Commit');
  const contractReport = el('ContractReport'), contractSearch = el('ContractSearch');
  const unavailable = t('Belum diperiksa: checkout lokal tidak tersedia atau tidak dapat dibaca.',
    'Not checked: local checkout unavailable or unreadable.');
  const actions = { added: t('Ditambahkan', 'Added'), removed: t('Dihapus', 'Removed'), changed: t('Diubah', 'Modified') };
  const kinds = { api: 'API', dto: 'DTO', topic: t('Topik', 'Topic') };
  const selection = () => [...choices.querySelectorAll('input:checked')].map(box => box.value);
  const repoName = project => `${project.name}${project.id ? ` · ${project.id.slice(0, 8)}` : ''}`;
  function contractStatus(message, error = false) {
    el('ContractStatus').textContent = message;
    el('ContractStatus').classList.toggle('text-danger', error);
  }
  function changed() {
    const limit = selection().length >= 4;
    for (const box of choices.querySelectorAll('input')) box.disabled = !box.checked && limit;
    commit.disabled = el('CommitField').hidden = el('ContractSource').value !== 'commit';
    contractReport.hidden = true;
    contractStatus('');
  }
  async function loadChoices() {
    if (scope.disabled) return;
    scope.disabled = true;
    contractReport.hidden = true;
    contractStatus('');
    choices.textContent = t('Memuat…', 'Loading…');
    try {
      const list = await api.get(impactUrl);
      choices.innerHTML = list.map(p => p.id
        ? `<label class="d-flex gap-2 py-1"><input class="form-check-input flex-shrink-0" type="checkbox" value="${esc(p.id)}"><span>${esc(p.name)} <span class="text-secondary">· ${esc(p.id.slice(0, 8))}</span></span></label>`
        : `<div class="text-secondary py-1">${esc(p.name)} · ${unavailable}</div>`).join('')
        || t('Belum ada tautan langsung. Hubungkan proyek di Integrasi proyek untuk memeriksa referensi.',
          'No direct links yet. Connect projects in Project integrations to check references.');
      changed();
    } catch (error) { choices.textContent = ''; contractStatus(error.message, true); }
    finally { scope.disabled = false; }
  }
  el('Contracts').addEventListener('toggle', () => { if (el('Contracts').open && !choices.textContent) loadChoices(); });
  el('ContractRefresh').onclick = loadChoices;
  scope.addEventListener('change', changed);
  commit.addEventListener('input', changed);

  const location = item => `<span class="mono text-break">${esc(item.file)}:${item.line}</span>`;
  const contracts = ui.dataTable({ footer: 'repoContractPager', search: contractSearch, pageSize: 8,
    fields: row => [row.name, kinds[row.kind], row.file, ...row.matches.flatMap(({ project, hit }) =>
      [project.name, hit.test?.file, hit.test?.number, ...hit.references.map(r => r.file)])],
    render(items) {
      el('ContractRows').innerHTML = items.map(row => `<div class="border-top py-2">
        <div>${kinds[row.kind]} · ${actions[row.action]} · <strong class="mono">${esc(row.name)}</strong></div>
        <div class="text-secondary">${location(row)}</div>
        ${row.matches.map(({ project, hit }) => `<div class="mt-2 ps-2 border-start">
          <span class="fw-medium">${esc(repoName(project))}</span> · ${hit.status === 'verified'
            ? `<span class="text-success">${t('Terverifikasi lewat tes', 'Verified by test')}</span>`
            : t('Terdeteksi di kode', 'Detected in code')}
          ${hit.references.map(ref => `<div>${location(ref)}</div>`).join('')}
          ${hit.test ? `<div>${esc(hit.test.number)} · ${esc(fmt.dateTime(hit.test.runAt))} · ${location(hit.test)}</div>` : ''}
        </div>`).join('') || `<div class="mt-1 text-secondary">${t('Belum ada bukti dari proyek yang diperiksa.', 'No evidence from the projects checked.')}</div>`}
      </div>`).join('') || t('Tidak ada hasil yang cocok.', 'No matching results.');
    }
  });

  el('ContractForm').addEventListener('submit', async event => {
    event.preventDefault();
    if (scope.disabled) return;
    const projectIds = selection();
    const revision = commit.disabled ? null : commit.value.trim();
    contractReport.hidden = true;
    scope.disabled = true;
    contractStatus(t('Memeriksa perubahan kontrak…', 'Checking contract changes…'));
    try {
      const data = await api.post(impactUrl, { projectIds, commit: revision });
      const items = data.changes.map(change => ({ ...change, matches: [] }));
      const summary = [data.commit ? `Commit ${data.commit.slice(0, 12)}` : t('Belum di-commit', 'Working tree'),
        items.length ? `${t('Kontrak berubah', 'Contract changes')}: ${fmt.number(items.length)}`
          : t('Tidak ada perubahan kontrak yang terdeteksi.', 'No contract changes detected.')];
      if (data.partial) summary.push(t('Cakupan perubahan sebagian.', 'Partial change coverage.'));
      if (items.length && !projectIds.length) summary.push(t('Belum ada proyek terkait yang dipilih.', 'No related projects selected.'));
      contractStatus(summary.join(' · '));
      if (!items.length) {
        for (const project of data.repositories) {
          if (project.status === 'unavailable') summary.push(`${repoName(project)}: ${unavailable}`);
        }
        contractStatus(summary.join(' · '));
        return;
      }
      el('ContractCoverage').innerHTML = data.repositories.map(project => {
        for (const hit of project.findings) items[hit.change].matches.push({ project, hit });
        const detail = project.status === 'unavailable' ? unavailable
          : `${t('File', 'Files')}: ${fmt.number(project.files)} · ${t('Kontrak cocok', 'Matching contracts')}: ${fmt.number(project.findings.length)}`;
        const note = project.partial ? t('Sebagian: batas tercapai, file atau hasil tes tidak dapat dibaca.',
          'Partial: limit reached or files or test results unreadable.') : '';
        return `<div>${esc(repoName(project))} · ${detail} ${note}</div>`;
      }).join('');
      contractSearch.value = '';
      contracts.set(items, true);
      contractReport.hidden = false;
    } catch (error) { contractStatus(error.message, true); }
    finally { scope.disabled = false; }
  });
})();
