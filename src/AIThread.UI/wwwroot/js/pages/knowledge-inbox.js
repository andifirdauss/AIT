(() => {
  'use strict';
  const { api, lang, locale, t, fmt, ui, repoMemoryReview, escapeHtml: esc, recoveryError } = window.AIThread;
  const byId = id => document.getElementById(id);
  const inbox = byId('knowledgeInbox');
  const projectFilter = byId('inboxProject');
  const moduleFilter = byId('inboxModule');
  const refresh = byId('inboxRefresh');
  const heading = byId('inboxHeading');
  const error = byId('inboxError');
  const empty = byId('inboxEmpty');
  const rows = byId('inboxRows');
  const pager = ui.pager('inboxPager', renderPage, 15);
  let projects = [];
  let request = 0;

  function renderPage(items) {
    rows.replaceChildren();
    for (const { project, group } of items) {
      const row = document.createElement('article');
      row.className = 'list-group-item py-3';
      const label = group ? t('Tinjau', 'Review') : t('Selesaikan draf', 'Finish draft');
      const note = group ? esc(group.example) : t('Semua temuan sudah ditinjau. Periksa keputusan akhir Anda.', 'All findings reviewed. Check your final decisions.');
      row.innerHTML = `<div><strong>${esc(project.projectName)}</strong>
          ${group ? `<div class="small text-body-secondary">${esc(group.module)}</div>` : ''}</div>
        <div>${note}${group?.reason ? `<div class="small text-body-secondary mt-1">${t('Alasan: ', 'Reason: ')}${esc(group.reason)}</div>` : ''}</div>
        <div class="d-flex flex-wrap gap-3 align-items-center justify-content-between">
          ${group ? `<span class="small text-warning-emphasis">${t('Perlu ditinjau: ', 'Needs review: ')}${fmt.number(group.pendingCount)}</span>` : ''}
          <button type="button" class="btn btn-sm btn-outline-primary" data-inbox-review>${label}</button>
        </div>`;
      const button = row.querySelector('button');
      const module = group?.module || '';
      button.dataset.project = project.projectId;
      button.dataset.module = module;
      button.setAttribute('aria-label', [label, project.projectName, module].filter(Boolean).join(' · '));
      button.onclick = () => repoMemoryReview.open(project.projectId, project.projectName, () => load(button), module);
      rows.append(row);
    }
  }

  function filter(reset = true) {
    const pending = [], ready = [];
    for (const project of projects) {
      if (!project.hasDraft || (projectFilter.value && project.projectId !== projectFilter.value)) continue;
      if (!project.modules.length && !moduleFilter.value) ready.push({ project });
      for (const group of project.modules) {
        if (!moduleFilter.value || group.module === moduleFilter.value) pending.push({ project, group });
      }
    }
    empty.hidden = !!(pending.length || ready.length);
    if (!empty.hidden) empty.textContent = projectFilter.value || moduleFilter.value
      ? t('Tidak ada draf yang cocok dengan filter ini.', 'No drafts match these filters.')
      : t('Tidak ada draf yang perlu ditindaklanjuti.', 'No drafts need attention.');
    pager.set(pending.concat(ready), reset);
  }

  function updateModules() {
    const selected = moduleFilter.value;
    const modules = new Set();
    for (const project of projects) {
      if (projectFilter.value && project.projectId !== projectFilter.value) continue;
      for (const group of project.modules) if (group.module) modules.add(group.module);
    }
    moduleFilter.replaceChildren(new Option(t('Semua modul', 'All modules'), ''));
    for (const module of [...modules].sort((a, b) => a.localeCompare(b, locale))) {
      moduleFilter.add(new Option(module, module, false, selected === module));
    }
  }

  async function load(origin) {
    const current = ++request;
    refresh.disabled = true;
    error.hidden = true;
    try {
      const result = await api.get('/api/knowledge-inbox?language=' + lang);
      if (current !== request) return;
      const { summary } = result;
      byId('inboxSummary').textContent = t('Semua proyek: ', 'All projects: ') + fmt.number(summary.projectCount)
        + t(' · Pemindaian terakhir tiap proyek · Diperbarui ', ' · Latest scan per project · Updated ') + fmt.time(new Date());
      for (const stat of inbox.querySelectorAll('[data-inbox-count]')) stat.textContent = fmt.number(summary[stat.dataset.inboxCount]);
      projects = result.projects;
      const selected = projectFilter.value;
      projectFilter.replaceChildren(new Option(t('Semua proyek', 'All projects'), ''));
      for (const project of projects) {
        projectFilter.add(new Option(project.projectName, project.projectId, false, selected === project.projectId));
      }
      updateModules();
      filter(false);
      inbox.hidden = false;
      if (origin && document.activeElement === document.body) {
        const buttons = [...rows.querySelectorAll('[data-inbox-review]')];
        const sameProject = button => button.dataset.project === origin.dataset.project;
        const target = buttons.find(b => sameProject(b) && b.dataset.module === origin.dataset.module) || buttons.find(sameProject);
        (target || heading).focus();
      }
    } catch (reason) {
      if (current !== request) return;
      error.textContent = recoveryError(reason, t('Kotak masuk belum dapat diperbarui.', 'Could not refresh the inbox.'),
        t('Periksa koneksi lalu pilih Perbarui.', 'Check the connection and select Refresh.'));
      error.hidden = false;
      if (inbox.hidden) byId('inboxSummary').textContent = '';
      if (origin?.isConnected) origin.focus();
    } finally {
      if (current === request) refresh.disabled = false;
    }
  }

  moduleFilter.onchange = () => filter();
  projectFilter.onchange = () => { updateModules(); filter(); };
  refresh.onclick = () => load();
  byId('inboxPager').addEventListener('click', event => {
    if (event.target.closest('button')) heading.scrollIntoView({ block: 'start' });
  });
  byId('repoMemoryNotice').addEventListener('hidden.bs.modal', () => load());
  load();
})();
