(() => {
  'use strict';
  const { isEn, t, api, toast, escapeHtml, fmt, stream, debounce, ui } = window.AIThread;
  let projects = [];
  const el = id => document.getElementById(id);

  function row(p) {
    const name = escapeHtml(p.name);
    const path = escapeHtml(p.rootPath);
    const local = p.keySource === 'Local';
    const source = { File: t('Kunci', 'Key'), Manual: 'Manual', GitRemote: 'Git' }[p.keySource] || t('Kunci', 'Key');
    const key = local ? t('Memori lokal · belum dibagikan', 'Local memory · not shared') : `${source}: ${p.key}`;
    const missing = p.exists ? '' : `<span class="badge text-bg-warning">${t('Folder hilang', 'Folder missing')}</span>`;
    const stacks = p.stacks.map(s => `<span>${escapeHtml(s)}</span>`).join('');
    return `<tr data-href="/Project/Detail/${p.id}">
      <td class="project-identity">
        <div class="d-flex align-items-center flex-wrap gap-2"><a href="/Project/Detail/${p.id}" class="fw-semibold link-body-emphasis">${name}</a>${missing}</div>
        <div class="mono text-truncate" title="${path}">${path}</div>
        <div class="text-truncate" title="${escapeHtml(key)}">${escapeHtml(key)}</div>
        <a class="small" href="/Setting?projectId=${p.id}#learning" aria-label="${t('Pembelajaran repositori', 'Repository learning')}: ${name}">${t('Pembelajaran repositori', 'Repository learning')}</a>
      </td>
      <td><div class="project-stacks">${stacks || '—'}</div></td>
      <td data-label="${t('Thread', 'Threads')}">${fmt.number(p.threadCount)}</td>
      <td data-label="${t('Sesi', 'Sessions')}">${fmt.number(p.sessionCount)}</td>
      <td data-label="${t('Memori', 'Memory')}"><a href="/Memory?projectId=${p.id}" aria-label="${t('Memori', 'Memory')} ${name}: ${fmt.number(p.memoryCount)}">${fmt.number(p.memoryCount)}</a></td>
      <td title="${fmt.dateTime(p.lastSeenAt)}">${fmt.relative(p.lastSeenAt)}</td>
      <td><div class="project-actions">
        <button type="button" class="btn btn-sm btn-outline-secondary" data-discovery-open="${p.id}" aria-label="${t('Integrasi proyek', 'Project integrations')}: ${name}">${t('Integrasi', 'Integrations')}</button>
        <button type="button" class="btn btn-sm btn-link link-danger" data-delete="${p.id}" data-name="${name}" data-local-key="${local}" aria-label="${t('Hapus', 'Delete')} ${name}">${t('Hapus', 'Delete')}</button>
      </div></td>
    </tr>`;
  }

  const projectTable = ui.dataTable({
    body: el('projectRows'), footer: 'projectPager', rowLinks: true,
    search: el('projectSearch'), fields: p => [p.name, p.rootPath, p.key, ...p.stacks],
    count(matches, total, filtered) {
      el('projectCount').textContent = filtered ? (isEn ? `${matches} of ${total}` : `${matches} dari ${total}`)
        : (isEn ? `${total} ${total === 1 ? 'project' : 'projects'}` : `${total} proyek`);
    },
    render(rows) {
      const empty = projects.length ? t('Tidak ada proyek yang cocok.', 'No matching projects.')
        : t('Belum ada proyek. Pilih Tambah proyek untuk mencari folder.', 'No projects yet. Choose Add project to browse folders.');
      el('projectRows').innerHTML = rows.length ? rows.map(row).join('') : `<tr><td colspan="7" class="empty-state">${empty}</td></tr>`;
    }
  });

  el('manualProject').addEventListener('shown.bs.collapse', () => el('projectPath').focus());
  async function load() {
    try {
      projects = await api.get('/api/projects');
      projectTable.set(projects);
    } catch (error) {
      toast(error.message, 'error');
      if (!projects.length) el('projectRows').innerHTML = `<tr><td colspan="7" class="empty-state text-danger">${escapeHtml(error.message)}</td></tr>`;
    }
  }

  el('projectRegistration').addEventListener('submit', async event => {
    event.preventDefault();
    const path = el('projectPath').value.trim();
    if (!path) {
      toast(t('Masukkan lokasi folder proyek.', 'Enter the project folder path.'), 'warning');
      return;
    }
    try {
      const project = await api.post('/api/projects', { path });
      window.AIThread.learningOffer(el('projectLearningOffer'), [project]);
      toast(isEn ? `Project ${project.name} registered.` : `Proyek ${project.name} terdaftar.`);
      el('projectPath').value = el('projectSearch').value = '';
      bootstrap.Collapse.getInstance(el('manualProject'))?.hide();
      load();
    } catch (error) {
      toast(error.message, 'error');
    }
  });

  el('projectRows').addEventListener('click', async event => {
    const button = event.target.closest('[data-delete]');
    if (!button) return;
    const { name, localKey } = button.dataset;
    const result = await ui.ask(t('Folder dan riwayat thread tetap ada. Memori lokal ikut dihapus, kecuali jika masih digunakan oleh salinan proyek lain.',
      'The folder and thread history stay. Local memory is removed unless another registered clone still uses it.'), {
      title: isEn ? `Delete project “${name}”?` : `Hapus proyek “${name}”?`,
      label: t('Hapus proyek', 'Delete project'), danger: true,
      choice: localKey === 'true' ? null : t('Hapus juga memori proyek di penyimpanan bersama untuk semua anggota tim.',
        'Also delete this project’s memory in shared storage for everyone on the team.')
    });
    if (!result) return;
    const includeShared = localKey !== 'true' && result.checked;
    if (includeShared && !await ui.confirmAction(isEn ? `Delete shared memory for “${name}” for the entire team? This cannot be undone.`
      : `Hapus memori bersama “${name}” untuk seluruh tim? Tindakan ini tidak dapat dibatalkan.`, t('Hapus untuk semua', 'Delete for everyone'), true)) return;
    try {
      await api.del(`/api/projects/${button.dataset.delete}${includeShared ? '?includeSharedMemory=true' : ''}`);
      if (el('projectLearningOffer').dataset.project === button.dataset.delete) el('projectLearningOffer').hidden = true;
      toast(t('Project dihapus.', 'Project deleted.'));
      load();
    } catch (error) {
      toast(error.message, 'error');
    }
  });

  el('btnBrowse').addEventListener('click', () => {
    const known = new Set(projects.map(p => p.id));
    window.AIThread.projectBrowser.open({ startPath: el('projectPath').value.trim(), onRegistered: async () => {
      el('projectSearch').value = '';
      await load();
      const added = projects.filter(p => !known.has(p.id));
      for (const p of added) known.add(p.id);
      if (added.length) window.AIThread.learningOffer(el('projectLearningOffer'), added);
    } });
  });


  load();
  stream('types=project,thread.created', { 'project.changed': debounce(load, 300), 'thread.created': debounce(load, 1000) });
})();
