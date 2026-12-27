(() => {
  'use strict';
  const { api, escapeHtml, fmt, t, ui } = window.AIThread;
  const el = name => document.getElementById(`technical${name}`);
  const search = el('Search');
  const status = el('Status');
  const refresh = el('Refresh');
  let facts = [];
  let version = 0;
  const pager = ui.pager('technicalPager', rows => {
    el('Rows').innerHTML = rows.map(f => `<li class="list-group-item d-flex flex-wrap gap-1 justify-content-between">
      <span class="mono text-break">${escapeHtml(f.text)}</span>
      <span class="mono text-break text-secondary">${escapeHtml(f.file)}:${f.line}</span>
    </li>`).join('');
  });

  function filter() {
    const q = search.value.trim().toLowerCase();
    const matches = q ? facts.filter(f => f.text.toLowerCase().includes(q) || f.file.toLowerCase().includes(q)) : facts;
    status.textContent = matches.length
      ? `${t('Fakta di HEAD', 'Facts at HEAD')}: ${fmt.number(matches.length)} · ${t('Hanya di komputer ini', 'Only on this computer')}`
      : t('Tidak ada hasil yang cocok.', 'No matching results.');
    pager.set(matches, true);
  }

  async function load() {
    const current = ++version;
    refresh.disabled = search.disabled = true;
    facts = [];
    pager.set([], true);
    status.textContent = t('Memuat…', 'Loading…');
    try {
      const data = await api.get(`/api/projects/${window.projectId}/technical-memory`);
      if (current !== version) return;
      facts = data.facts;
      if (!data.enabled) {
        status.textContent = t('Pilih mode Balanced atau Automatic untuk memakai memori teknis lokal.',
          'Choose Balanced or Automatic mode to use local technical memory.');
      } else if (!facts.length) {
        status.textContent = t('Belum ada fakta yang sesuai dengan HEAD dan aturan keamanan saat ini. Pindai repo untuk memperbarui indeks.',
          'No facts match the current HEAD and security rules. Scan the repository to update the index.');
      } else {
        search.disabled = false;
        filter();
      }
    } catch (error) {
      if (current === version) status.textContent = error.message;
    } finally {
      if (current === version) refresh.disabled = false;
    }
  }

  refresh.addEventListener('click', load);
  search.addEventListener('input', filter);
  window.addEventListener('storage', event => { if (event.key === 'aithread.learning.changed') load(); });
  load();
})();
