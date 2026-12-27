(() => {
  'use strict';
  const { t, api, fmt, toast, escapeHtml, recoveryError } = window.AIThread;
  const el = id => document.getElementById(id);
  const panel = el('memoryHistory');
  const versions = el('historyVersion');
  const status = el('historyStatus');
  const restore = el('historyRestore');
  let target, page, sequence = 0, cursors = [];

  function preview(content, other) {
    const fields = [
      ['label', t('Label', 'Label')], ['description', t('Deskripsi', 'Description')],
      ['module', t('Modul', 'Module')], ['extraModules', t('Modul lain', 'Other modules')],
      ['layers', t('Lapisan', 'Layers')], ['kind', t('Jenis', 'Kind')], ['area', t('Area', 'Area')],
      ['keywords', t('Kata kunci', 'Keywords')], ['legacyLabel', t('Label lama', 'Legacy label')],
      ['reviewReason', t('Alasan peninjauan', 'Review reason')], ['labelVersion', t('Versi label', 'Label version')]
    ];
    return fields.filter(([key]) => key === 'description' || key === 'label' || (other && content[key] !== other[key]))
      .map(([key, name]) => {
        const changed = other && content[key] !== other[key];
        return `<div class="mb-2"><div class="small text-secondary">${name}${changed ? t(' · berubah', ' · changed') : ''}</div>`
          + `<div class="${changed ? 'border-start border-primary ps-2' : ''}" style="white-space:pre-wrap;overflow-wrap:anywhere">${escapeHtml(String(content[key] ?? '—'))}</div></div>`;
      }).join('');
  }

  function selectVersion() {
    const revision = page.versions[versions.selectedIndex];
    el('historyCurrent').innerHTML = preview(page.current, revision?.content);
    el('historyPrevious').innerHTML = revision ? preview(revision.content, page.current) : '';
    versions.disabled = !revision;
    restore.disabled = !revision?.canRestore;
    el('historyHint').textContent = !revision ? t('Tidak ada versi sebelumnya di halaman ini.', 'No previous versions on this page.')
      : revision.canRestore ? t('Pemulihan menyimpan isi saat ini sebagai versi baru. Sumber dan jumlah akses tidak berubah.', 'Restoring saves the current content as a new revision. Source and access counts stay unchanged.')
        : t('Versi ini sama dengan versi saat ini atau hanya dapat dibaca.', 'This version is identical to the current one or read-only.');
  }

  function failure(error) {
    el('historyCompare').hidden = true;
    el('historyReload').hidden = false;
    status.textContent = recoveryError(error, t('Riwayat tidak tersedia.', 'History unavailable.'),
      t('Periksa project dan muat ulang riwayat.', 'Check the project and reload history.'));
  }

  async function load(next = []) {
    const request = ++sequence;
    status.textContent = t('Memuat riwayat…', 'Loading history…');
    el('historyCompare').hidden = true;
    el('historyReload').hidden = true;
    try {
      const params = new URLSearchParams();
      if (target.knowledge) params.set('knowledge', 'true');
      else if (target.projectId) params.set('projectId', target.projectId);
      else throw new Error(t('Pilih project asal memory di filter daftar.', 'Select the owning project in the list filter.'));
      if (next.length) params.set('before', next[next.length - 1]);
      const result = await api.get(`${target.url}?${params}`);
      if (request !== sequence) return;
      page = result;
      cursors = next;
      versions.replaceChildren(...page.versions.map(v => new Option(`v${v.version} · ${fmt.dateTime(v.createdAt)}`, v.id)));
      el('historyNewer').disabled = !next.length;
      el('historyOlder').disabled = !page.nextBefore;
      selectVersion();
      status.textContent = target.knowledge ? t('Pengetahuan umum', 'Knowledge') : target.name;
      el('historyCompare').hidden = false;
      el('historyReload').hidden = false;
    } catch (error) {
      if (request === sequence) failure(error);
    }
  }

  document.addEventListener('click', event => {
    const button = event.target.closest('[data-memory-history]');
    if (!button) return;
    const filter = el('filterProject');
    const projectId = filter.value || button.dataset.projectId || null;
    target = {
      url: `/api/memory/long/${encodeURIComponent(button.dataset.memoryHistory)}/history`,
      projectId: button.dataset.memoryType === 'Knowledge' ? null : projectId,
      knowledge: button.dataset.memoryType === 'Knowledge',
      name: [...filter.options].find(o => o.value === projectId)?.textContent || ''
    };
    panel.open = true;
    panel.querySelector('summary').focus();
    panel.scrollIntoView({ block: 'start' });
    load();
  });
  el('filterProject').addEventListener('change', () => {
    ++sequence;
    panel.open = false;
    el('historyCompare').hidden = true;
    el('historyReload').hidden = true;
    status.textContent = '';
    target = page = null;
  });
  versions.addEventListener('change', selectVersion);
  el('historyReload').addEventListener('click', () => load());
  el('historyNewer').addEventListener('click', () => load(cursors.slice(0, -1)));
  el('historyOlder').addEventListener('click', () => load([...cursors, page.nextBefore]));
  restore.addEventListener('click', async () => {
    const selected = page.versions[versions.selectedIndex];
    const preview = sequence;
    if (!selected?.canRestore || !await window.AIThread.ui.confirmAction(t('Pulihkan isi dan label dari versi ini?', 'Restore content and labels from this version?'), t('Pulihkan', 'Restore')) || preview !== sequence) return;
    const request = ++sequence;
    el('historyCompare').hidden = true;
    el('historyReload').hidden = true;
    status.textContent = t('Memulihkan…', 'Restoring…');
    try {
      await api.post(`${target.url}/${selected.id}/restore`, {
        projectId: target.projectId, knowledge: target.knowledge, expectedHash: page.currentHash
      });
      toast(t('Versi memory dipulihkan.', 'Memory version restored.'));
      if (request === sequence) load();
    } catch (error) {
      if (request === sequence) failure(error);
    }
  });
})();
