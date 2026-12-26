// Business memory: project selection and wiki navigation belong to business.js. Read the catalog only on demand.
(() => {
  'use strict';
  const { api, t, isEn, escapeHtml: esc, fmt, debounce } = window.AIThread;
  const el = id => document.getElementById(id);
  const panel = el('bizRules');
  const project = el('bizProject');
  const list = el('bizRuleList');
  const status = el('bizRuleStatus');
  const url = () => `/api/business/projects/${project.value}/rules`;
  const loading = t('Memuat…', 'Loading…');
  const absent = t('Aturan tidak ada di versi ini.', 'Rule absent from this version.');
  const duplicate = t('ID ganda di halaman ini. Perbaiki ID sebelum menautkan bukti.', 'Duplicate ID on this page. Fix the ID before linking evidence.');
  const none = t('Tidak ada', 'None');
  let generation = 0;
  let offset = 0;
  const pageSize = 50;

  async function load(skip = 0) {
    const request = ++generation;
    list.replaceChildren();
    el('bizRulePager').classList.add('d-none');
    if (!panel.open) return;
    if (!project.value) {
      status.textContent = t('Pilih project terlebih dahulu.', 'Select a project first.');
      return;
    }
    status.textContent = loading;
    const params = new URLSearchParams({ search: el('bizRuleSearch').value.trim(),
      uncovered: el('bizRuleUncovered').checked, includeArchived: el('bizRuleArchived').checked, skip });
    try {
      const { rules, total } = await api.get(`${url()}?${params}`);
      if (request !== generation) return;
      if (skip && !rules.length) return load();
      offset = skip;
      if (!total) {
        status.textContent = t('Tidak ada aturan bernomor yang cocok.', 'No matching numbered rules.');
        return;
      }
      const range = `${skip + 1}–${skip + rules.length}`;
      status.textContent = isEn ? `${range} of ${total} rules` : `${range} dari ${total} aturan`;
      el('bizRulePager').classList.toggle('d-none', total <= pageSize);
      el('bizRulePrevious').disabled = !skip;
      el('bizRuleNext').disabled = skip + rules.length >= total;
      for (const rule of rules) {
        const item = document.createElement('details');
        item.className = 'list-group-item';
        const tests = rule.activeTests.length ? esc(rule.activeTests.join(', ')) : t('Tanpa tautan test aktif', 'No active test linked');
        const badge = rule.duplicate ? t('ID ganda', 'Duplicate ID') : tests;
        item.innerHTML = `<summary><strong>${esc(rule.ruleId)}</strong> · ${esc(rule.module)} · ${esc(rule.title)} v${rule.version}
          ${rule.archived ? `<span class="badge text-bg-secondary">${t('Arsip', 'Archived')}</span>` : ''}
          <span class="badge text-wrap ${rule.activeTests.length ? 'text-bg-secondary' : 'text-bg-warning'}">${badge}</span>
          <div class="text-truncate">${esc(rule.text)}</div></summary><div class="mt-2"></div>`;
        const body = item.lastElementChild;
        item.addEventListener('toggle', async () => {
          if (!item.open || body.childNodes.length || request !== generation) return;
          body.textContent = loading;
          try {
            const detail = await api.get(`${url()}/${rule.pageId}/${encodeURIComponent(rule.ruleId)}`);
            if (request !== generation) return;
            body.innerHTML = render(detail);
          } catch (error) {
            body.innerHTML = `<span class="text-danger">${esc(error.message)}</span>`;
          }
        });
        list.append(item);
      }
    } catch (error) {
      if (request === generation) status.innerHTML = `<span class="text-danger">${esc(error.message)}</span>`;
    }
  }

  function tests(rows) {
    const results = { Passed: t('lolos', 'passed'), Failed: t('gagal', 'failed'), Error: t('galat', 'error'),
      NotFound: t('tidak ditemukan', 'not found'), Skipped: t('dilewati', 'skipped'), Unknown: t('belum diketahui', 'unknown') };
    return rows.map(row => `<div><a href="/Project/Detail/${project.value}#unitTestCard">${esc(row.number)}</a> ${esc(row.title)}
      <code>${esc(row.testFile)} · ${esc(row.method)}</code> (${t('terakhir', 'last')}: ${esc(results[row.lastResult] || row.lastResult)})</div>`).join('') || none;
  }

  function link(row) {
    const kinds = { file: t('File', 'File'), function: t('Fungsi', 'Function'), endpoint: 'Endpoint', table: t('Tabel', 'Table'), column: t('Kolom', 'Column') };
    const code = row.kind === 'file' || row.kind === 'function';
    const target = row.path
      ? `<button type="button" class="btn btn-link btn-sm p-0" data-outline="${esc(row.path)}" data-line="${row.line || ''}">${esc(row.path)}${row.line ? ':' + row.line : ''}</button><div></div>`
      : code ? t('Lokasi belum terkonfirmasi', 'Location unconfirmed') : '';
    return `<div>${kinds[row.kind]}: <code>${esc(row.value)}</code> ${target}</div>`;
  }

  const gitStates = {
    Uncommitted: t('Belum di-commit', 'Uncommitted'), Staged: t('Di staging', 'Staged'), Committed: t('Sudah di-commit', 'Committed'),
    ModifiedOutside: t('Diubah di luar AIT', 'Modified outside AIT'), Discarded: t('Dibuang', 'Discarded'),
    OnOtherBranch: t('Di branch lain', 'On another branch'), Pushed: t('Sudah di-push', 'Pushed'),
    Stashed: t('Di stash', 'Stashed'), Lost: t('Hilang', 'Lost')
  };

  function source(row) {
    const origin = row.ingested ? `commit · ${esc(row.threadId)}` : `<a href="/Thread/Detail/${row.threadId}">${esc(row.threadId)}</a>`;
    const commits = row.commits.map(commit => `<code>${esc(commit)}</code>`).join(', ');
    return `<div>${origin} · ${esc(gitStates[row.state] || t('Git belum diketahui', 'Git unknown'))} ${commits}</div>`;
  }

  function render(detail) {
    const { rule, environments, tests: linked, candidates, links, history } = detail;
    const kinds = { Ai: 'AI', Manual: t('manual', 'manual'), Restore: t('dipulihkan', 'restored') };
    const text = row => row.duplicate ? duplicate : esc(row.text || absent);
    const env = environments.map(e => `<div><strong>${esc(e.name)}</strong> <code>${esc(e.ref)}</code> · ${e.version == null
      ? t('Belum ada revisi yang memenuhi syarat', 'No eligible revision yet') : `v${e.version} · ${text(e)}`}</div>`).join('');
    const versions = history.map(r => `<li class="mb-2"><strong>v${r.version} · ${esc(r.title)}</strong> · ${esc(kinds[r.editKind])} · ${esc(r.author || '–')} · ${fmt.dateTime(r.createdAt)}
        <div>${text(r)}</div>${r.sources.map(source).join('')}</li>`).join('');
    return `<div>${text(rule)}</div>
      <button type="button" class="btn btn-link btn-sm ps-0" data-rule-page="${rule.pageId}">${t('Buka halaman kerja', 'Open working page')} · ${esc(rule.title)}</button>
      <div class="fw-semibold mt-2">${t('Referensi tertulis · lokasi di clone ini', 'Written references · locations in this clone')}</div>${links.map(link).join('') || none}
      <div class="fw-semibold mt-2">${t('Test aktif tertaut · bukan bukti cakupan atau kelulusan', 'Linked active tests · not proof of coverage or passing')}</div>${tests(linked)}
      ${rule.missingTests.length ? `<div class="text-warning-emphasis">${t('Tidak aktif atau tidak ditemukan', 'Inactive or missing')}: ${esc(rule.missingTests.join(', '))}</div>` : ''}
      <div class="fw-semibold mt-2">${t('Kandidat dari ID, file, fungsi, atau modul · belum dikonfirmasi', 'Candidates from ID, file, function or module · unconfirmed')}</div>${tests(candidates)}
      <div class="fw-semibold mt-2">${t('Revisi wiki per ref Git terdaftar', 'Wiki revisions per registered Git ref')}</div>
      <div class="text-secondary">${t('Revisi manual dan sumber tanpa pelacakan Git tidak memerlukan bukti di ref. Ini bukan status deployment.', 'Manual revisions and untracked sources require no ref evidence. This is not deployment status.')}</div>
      ${env || t('Belum ada environment terdaftar.', 'No registered environments.')}
      <details class="mt-2"><summary>${t('Riwayat aturan · sumber per revisi halaman', 'Rule history · sources per page revision')}</summary><ul class="mt-2">${versions}</ul></details>`;
  }

  list.addEventListener('click', async event => {
    const page = event.target.closest('[data-rule-page]');
    if (page) {
      const env = el('bizEnv');
      if (env.value !== 'work') {
        env.value = 'work';
        env.dispatchEvent(new Event('change'));
      }
      el('bizFilter').value = '';
      el('bizFilter').dispatchEvent(new Event('input'));
      const open = () => el('bizPages').querySelector(`[data-page="${page.dataset.rulePage}"]`);
      const show = () => {
        const target = open();
        if (target) {
          target.click();
          el('bizMain').scrollIntoView({ block: 'start' });
        }
      };
      if (open()) show();
      else {
        const request = generation;
        const observer = new MutationObserver(() => {
          observer.disconnect();
          if (request === generation) show();
        });
        observer.observe(el('bizPages'), { childList: true });
      }
      return;
    }
    const button = event.target.closest('[data-outline]');
    if (!button) return;
    const output = button.nextElementSibling;
    if (output.textContent) { output.hidden = !output.hidden; return; }
    output.textContent = loading;
    try {
      const file = await api.get(`/api/projects/${project.value}/structure/file?path=${encodeURIComponent(button.dataset.outline)}`);
      const members = file.types.flatMap(type => type.members.map(m => ({ ...m, name: `${type.name}.${m.name}` }))).concat(file.functions);
      const matches = members.filter(m => !button.dataset.line || m.line === Number(button.dataset.line));
      output.innerHTML = matches.map(m => `<div><code>${m.line} · ${esc(m.name)} ${esc(m.signature || '')}</code></div>`).join('')
        || t('Tidak ada deklarasi di hasil scan.', 'No declarations in the scan.');
    } catch (error) { output.textContent = error.message; }
  });

  panel.addEventListener('toggle', () => load());
  project.addEventListener('change', () => load());
  new MutationObserver(() => load()).observe(project, { childList: true });
  el('bizRuleSearch').addEventListener('input', debounce(() => load(), 250));
  for (const id of ['bizRuleUncovered', 'bizRuleArchived']) el(id).addEventListener('change', () => load());
  el('bizRuleRefresh').addEventListener('click', () => load(offset));
  el('bizRulePrevious').addEventListener('click', () => load(Math.max(0, offset - pageSize)));
  el('bizRuleNext').addEventListener('click', () => load(offset + pageSize));
  // business.js refreshes the overview on saves, restores and shared business.changed events.
  new MutationObserver(debounce(() => { if (panel.open) load(offset); }, 300)).observe(el('bizInfo'), { childList: true });
})();
