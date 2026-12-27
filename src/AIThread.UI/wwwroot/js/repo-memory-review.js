(() => {
  'use strict';
  const { api, lang, t, fmt, escapeHtml: esc, recoveryError, toast, ui } = window.AIThread;
  const dialog = document.getElementById('repoMemoryReview');
  const modal = bootstrap.Modal.getOrCreateInstance(dialog);
  const part = name => dialog.querySelector(`[data-review-${name}]`);
  const body = part('body');
  const list = part('list');
  const filter = document.getElementById('repoReviewModule');
  const approveAll = part('approve-all');
  const rejectAll = part('reject-all');
  const publish = part('publish');
  const error = part('error');
  const message = part('message');
  const summary = part('summary');
  const pager = ui.pager('repoReviewPager', drawPage, 15);
  const language = '?language=' + lang;
  const endpoint = id => `/api/repo-memory/${encodeURIComponent(id)}/draft`;
  const load = id => api.get(endpoint(id) + language);
  const pending = finding => finding.state === 'pending' || finding.state === 'edit';
  const states = {
    pending: t('Belum ditinjau', 'Pending'), edit: t('Diedit, perlu persetujuan', 'Edited, needs approval'),
    approve: t('Disetujui', 'Approved'), reject: t('Ditolak', 'Rejected')
  };
  let session;

  // Match equal lines in order, consuming each occurrence once. No quadratic matrix for large scans.
  function compare(group) {
    const left = group.current ? group.current.split(/\r?\n/) : [];
    const right = group.proposed ? group.proposed.split(/\r?\n/) : [];
    const positions = new Map();
    const matched = new Set();
    if (right.length) {
      for (let i = left.length - 1; i >= 0; i--) {
        if (!positions.has(left[i])) positions.set(left[i], []);
        positions.get(left[i]).push(i);
      }
    }
    let previous = -1;
    const line = (value, sign) => {
      const tone = sign === '+' ? 'bg-success-subtle' : sign === '-' ? 'bg-danger-subtle' : '';
      return `<div class="${tone}">${sign} ${esc(value)}</div>`;
    };
    const proposed = right.map(value => {
      const candidates = positions.get(value);
      while (candidates?.length && candidates.at(-1) <= previous) candidates.pop();
      if (!candidates?.length) return line(value, '+');
      previous = candidates.pop();
      matched.add(previous);
      return line(value, ' ');
    });
    const current = left.map((value, i) => line(value, right.length && !matched.has(i) ? '-' : ' '));
    const empty = group.findings.every(f => f.state === 'reject')
      ? t('Semua temuan ditolak. Versi saat ini dipertahankan.', 'All findings rejected. The current version is kept.')
      : t('Belum ada persetujuan. Versi saat ini belum berubah.', 'No approvals yet. The current version is unchanged.');
    const target = group.removal ? t('Usulan pemberitahuan di wiki', 'Proposed wiki notice') : t('Usulan dari temuan yang disetujui', 'Proposed from approved findings');
    return `<div class="repo-review-diff">
      <div><strong>${t('Memori saat ini', 'Current memory')}</strong><pre>${current.join('') || t('Belum ada memori.', 'No memory yet.')}</pre></div>
      <div><strong>${target}</strong><pre>${proposed.join('') || empty}</pre></div>
    </div>`;
  }

  function findingRow(finding, group) {
    const { state } = finding;
    const unknown = t('tidak diketahui', 'unknown');
    const value = text => text && text !== 'unknown' ? esc(text) : unknown;
    const source = finding.file ? `<code>${esc(finding.file)}:${esc(finding.line)}</code> · ` : '';
    const reject = `<button type="button" class="btn btn-sm btn-outline-danger" data-decision="reject" ${state === 'reject' ? 'disabled' : ''}>${t('Tolak', 'Reject')}</button>`;
    const actions = session.draft.stale ? '' : session.draft.observeOnly ? reject : `<div class="d-flex flex-wrap gap-1">
      <button type="button" class="btn btn-sm btn-outline-success" data-decision="approve" ${state === 'approve' ? 'disabled' : ''}>${t('Setujui', 'Approve')}</button>
      ${group.removal ? '' : `<button type="button" class="btn btn-sm btn-outline-secondary" data-decision="edit">${t('Edit', 'Edit')}</button>`}
      ${reject}
    </div>`;
    return `<article class="repo-review-row" tabindex="-1" data-finding="${esc(finding.id)}">
      <div><div class="pre-wrap">${esc(finding.text)}</div>
        ${finding.reason ? `<div class="small mt-1" data-review-reason>${t('Alasan: ', 'Reason: ')}${esc(finding.reason)}</div>` : ''}
        <div class="small text-body-secondary mt-1">${source}${esc(finding.commit.slice(0, 12))} · ${value(finding.model)} · ${t('Keyakinan: ', 'Confidence: ')}${value(finding.confidence)}</div>
      </div>
      <div class="repo-review-decision"><span class="small" data-state="${esc(state)}">${states[state]}</span>${actions}</div>
    </article>`;
  }

  function moduleHtml(index, findings) {
    const { draft } = session;
    const group = draft.modules[index];
    const count = group.findings.reduce((n, f) => n + Number(pending(f)), 0);
    const approve = draft.stale || draft.observeOnly || !count ? '' : `<button class="btn btn-sm btn-outline-primary" type="button" data-review-approve-module>${t('Setujui yang tertunda di modul ini', 'Approve pending in this module')} (${fmt.number(count)})</button>`;
    const removal = group.removal ? `<p class="small text-danger-emphasis mb-2">${t('Sumber modul lama tidak lagi tercakup dalam pemindaian. Jika disetujui dan diterbitkan, memori lama akan dihapus dan wiki otomatis akan menampilkan pemberitahuan pengganti.', 'The scan no longer covers the previous module sources. Approving and publishing will delete its old memory and replace the automatic wiki content with a notice.')}</p>` : '';
    const wiki = group.wiki == null ? '' : `<details class="small mt-2" data-preview="wiki"><summary>${t('Wiki saat ini', 'Current wiki')}</summary></details>`;
    const manual = group.manualWiki ? `<div class="small text-body-secondary mt-2">${t('Wiki diedit manual dan tidak akan ditimpa.', 'The manually edited wiki will not be overwritten.')}</div>` : '';
    return `<section class="repo-review-module" data-module="${index}">
      <header class="d-flex align-items-center flex-wrap justify-content-between gap-2 mb-2"><h6 class="m-0">${esc(group.module)}</h6>${approve}</header>
      ${removal}<details class="small" data-preview="diff"><summary>${t('Bandingkan versi saat ini dan usulan', 'Compare current and proposed versions')}</summary></details>${wiki}${manual}
      ${findings.map(f => findingRow(f, group)).join('')}
    </section>`;
  }

  function drawPage(items) {
    const groups = new Map();
    for (const { index, finding } of items) {
      if (!groups.has(index)) groups.set(index, []);
      groups.get(index).push(finding);
    }
    list.innerHTML = Array.from(groups, ([index, findings]) => moduleHtml(index, findings)).join('');
    for (const details of list.querySelectorAll('details')) {
      const group = session.draft.modules[details.closest('section').dataset.module];
      const key = `${details.dataset.preview}:${group.module}`;
      const expanded = session.expanded;
      details.ontoggle = () => {
        if (!details.open) { expanded.delete(key); return; }
        expanded.add(key);
        if (details.childElementCount === 1) {
          details.insertAdjacentHTML('beforeend', details.dataset.preview === 'diff' ? compare(group) : `<pre>${esc(group.wiki)}</pre>`);
        }
      };
      details.open = expanded.has(key);
    }
  }

  function showModules(reset) {
    const items = [];
    session.draft.modules.forEach((group, index) => {
      if (filter.value && filter.value !== group.module) return;
      for (const finding of group.findings) items.push({ index, finding });
    });
    approveAll.hidden = !!filter.value || session.draft.stale || session.draft.observeOnly;
    rejectAll.hidden = !!filter.value && !session.draft.stale;
    pager.set(items, reset);
  }

  function render(draft, reset) {
    session.draft = draft;
    const selected = reset ? session.module : filter.value;
    filter.replaceChildren(new Option(t('Semua modul', 'All modules'), ''));
    let approved = 0, rejected = 0, outstanding = 0;
    for (const group of draft.modules) {
      let count = 0;
      for (const finding of group.findings) {
        if (finding.state === 'approve') approved++;
        else if (finding.state === 'reject') rejected++;
        else count++;
      }
      outstanding += count;
      filter.add(new Option(`${group.module} (${fmt.number(count)})`, group.module, false, selected.toLowerCase() === group.module.toLowerCase()));
    }
    part('commit').textContent = draft.commit.slice(0, 12);
    part('commit').title = draft.commit;
    part('stale').hidden = !draft.stale;
    part('instructions').hidden = draft.observeOnly || draft.stale;
    part('observe').hidden = !draft.observeOnly || draft.stale;
    body.hidden = false;
    approveAll.disabled = !outstanding;
    rejectAll.disabled = !approved && !outstanding;
    publish.hidden = false;
    publish.disabled = !!outstanding || ((draft.stale || draft.observeOnly) && !!approved);
    publish.textContent = draft.stale || draft.observeOnly || (!approved && !outstanding) ? t('Selesaikan tanpa menerbitkan', 'Finish without publishing') : t('Terbitkan', 'Publish');
    summary.textContent = t('Semua modul · Tertunda: ', 'All modules · Pending: ') + fmt.number(outstanding)
      + t(' · Disetujui: ', ' · Approved: ') + fmt.number(approved) + t(' · Ditolak: ', ' · Rejected: ') + fmt.number(rejected);
    showModules(reset);
  }

  function failed(reason, label) {
    error.hidden = false;
    error.querySelector('p').textContent = recoveryError(reason, label, t('Muat ulang draf dan periksa perubahan terbaru.', 'Reload the draft and check the latest changes.'));
    part('reload').focus();
  }

  async function reload() {
    const current = session;
    error.hidden = publish.hidden = body.hidden = true;
    body.disabled = false;
    summary.textContent = part('commit').textContent = '';
    message.textContent = t('Memuat draf…', 'Loading draft…');
    try {
      const draft = await load(current.id);
      if (current !== session) return;
      message.textContent = draft ? '' : t('Tidak ada draf untuk proyek ini.', 'No draft for this project.');
      if (draft) render(draft, true);
    } catch (reason) {
      if (current !== session) return;
      message.textContent = '';
      failed(reason, t('Draf tidak dapat dimuat.', 'Could not load the draft.'));
    }
  }

  async function submit(operation, changes) {
    const current = session;
    const { id, draft } = current;
    const publishing = operation === 'publish';
    const focused = document.activeElement.closest('[data-finding]')?.dataset.finding;
    const previousSummary = summary.textContent;
    body.disabled = publish.disabled = error.hidden = true;
    summary.textContent = t('Menyimpan…', 'Saving…');
    try {
      const result = await api.post(`${endpoint(id)}/${operation}${language}`, { version: draft.version, ...changes });
      if (current !== session) return;
      if (publishing) {
        current.published = result;
        modal.hide();
        toast(current.hasApprovals ? t('Perubahan diterbitkan.', 'Changes published.') : t('Draf ditutup tanpa perubahan.', 'Draft closed without changes.'));
      } else {
        body.disabled = false;
        render(result, false);
        const target = focused ? list.querySelector(`[data-finding="${focused}"]`) : null;
        (target || filter).focus({ preventScroll: true });
      }
    } catch (reason) {
      if (current !== session) return;
      summary.textContent = previousSummary;
      failed(reason, publishing ? t('Draf belum dapat diselesaikan.', 'Could not finish the draft.') : t('Keputusan belum dapat disimpan.', 'Could not save the decision.'));
    }
  }

  const removalWarning = t('Termasuk penghapusan memori modul berikut saat diterbitkan: ', 'Publishing will delete memory for these modules: ');
  async function bulk(action, groups) {
    const approving = action === 'approve';
    const ids = [], removals = [];
    for (const group of groups) {
      const before = ids.length;
      for (const f of group.findings) if (approving ? pending(f) : f.state !== 'reject') ids.push(f.id);
      if (approving && group.removal && before !== ids.length) removals.push(group.module);
    }
    const scope = groups.length === 1 ? groups[0].module : t('Semua modul', 'All modules');
    const prompt = approving ? t('Setujui semua temuan yang tertunda, termasuk hasil edit? Temuan yang ditolak tetap ditolak.', 'Approve pending findings, including edits? Rejected findings stay rejected.')
      : t('Tolak semua temuan di seluruh draf, termasuk yang sudah disetujui?', 'Reject all findings across this draft, including previous approvals?');
    const warning = removals.length ? `\n${removalWarning}${removals.join(', ')}` : '';
    if (await ui.confirmAction(`${scope} · ${fmt.number(ids.length)}\n${prompt}${warning}`, approving ? t('Setujui', 'Approve') : t('Tolak semua', 'Reject all'), !approving || !!warning)) {
      await submit('review', { action, ids });
    }
  }

  list.addEventListener('click', async event => {
    const button = event.target.closest('button');
    if (!button || body.disabled) return;
    const group = session.draft.modules[button.closest('section').dataset.module];
    if (button.hasAttribute('data-review-approve-module')) return bulk('approve', [group]);
    const action = button.dataset.decision;
    const id = button.closest('[data-finding]').dataset.finding;
    const changes = { action, ids: [id] };
    if (action === 'edit') {
      let value = group.findings.find(f => f.id === id).text;
      const limit = t('Maksimal 800 karakter.', 'Maximum 800 characters.');
      do {
        const result = await ui.ask(`${limit} ${t('Setelah menyimpan, setujui hasil edit agar dapat diterbitkan.', 'After saving, approve your edit to include it in the publication.')}`, {
          title: t('Edit temuan', 'Edit finding'), label: t('Simpan', 'Save'), value
        });
        if (!result) return;
        value = result.value.trim();
      } while (value.length > 800);
      changes.text = value;
    } else if (action === 'approve' && group.removal && !await ui.confirmAction(removalWarning + group.module, t('Setujui penghapusan', 'Approve removal'), true)) return;
    await submit('review', changes);
  });
  approveAll.onclick = () => bulk('approve', session.draft.modules);
  rejectAll.onclick = () => bulk('reject', session.draft.modules);
  publish.onclick = async () => {
    const approved = session.draft.modules.filter(group => group.findings.some(f => f.state === 'approve'));
    const removals = approved.filter(group => group.removal).map(group => group.module);
    session.hasApprovals = !!approved.length;
    const prompt = approved.length ? t('Terbitkan temuan yang disetujui dari semua modul ke memori proyek dan wiki bisnis? Wiki yang diedit manual tetap dipertahankan.', 'Publish approved findings from all modules to project memory and the business wiki? Manually edited wiki pages are preserved.')
      : t('Tutup draf ini tanpa mengubah memori atau wiki?', 'Close this draft without changing memory or the wiki?');
    const warning = removals.length ? `\n${removalWarning}${removals.join(', ')}` : '';
    if (await ui.confirmAction(`${session.name}\n${prompt}${warning}`, publish.textContent, !!warning || !approved.length)) await submit('publish');
  };
  filter.onchange = () => {
    session.module = filter.value;
    showModules(true);
  };
  part('reload').onclick = reload;
  document.getElementById('repoReviewPager').addEventListener('click', event => {
    if (event.target.closest('button')) list.scrollIntoView({ block: 'start' });
  });
  dialog.addEventListener('shown.bs.modal', () => document.getElementById('repoReviewTitle').focus());
  dialog.addEventListener('hide.bs.modal', () => {
    if (dialog.contains(document.activeElement)) document.activeElement.blur();
  });
  dialog.addEventListener('hidden.bs.modal', () => {
    const closed = session;
    session = null;
    pager.set([]);
    filter.replaceChildren();
    closed.onClose(closed.published);
  });
  document.addEventListener('show.bs.modal', event => {
    if (event.target !== dialog && !event.defaultPrevented && session) modal.hide();
  });

  function open(id, name, onClose, module = '') {
    if (session?.id === id) {
      session.module = module;
      session.onClose = onClose;
      if (session.draft && !body.disabled && filter.value !== module) {
        filter.value = module;
        showModules(true);
      }
      if (dialog.classList.contains('win-docked')) dialog.querySelector('.modal-header').click();
      return;
    }
    if (session) modal.hide();
    session = { id, name, onClose, module, expanded: new Set() };
    part('project').textContent = name;
    reload();
    modal.show();
  }

  window.AIThread.repoMemoryReview = { open };
})();
