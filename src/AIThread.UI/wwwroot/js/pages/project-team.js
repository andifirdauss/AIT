(() => {
  'use strict';
  const { api, t, fmt, escapeHtml } = window.AIThread;
  const button = document.getElementById('btnTeamRefresh');
  const panel = document.getElementById('teamWork');
  const scope = document.getElementById('teamScope');
  async function load() {
    if (document.hidden || button.disabled) return;
    button.disabled = true;
    try {
      const { shared, active } = await api.get(`/api/projects/${window.projectId}/team`);
      scope.textContent = shared ? t('Store eksternal · project key yang sama', 'External store · same project key')
        : t('Lokal · gunakan long memory bersama dan project key yang sama untuk melihat mesin lain.',
          'Local · share long memory and the project key to see other machines.');
      const counts = new Map();
      for (const item of active) for (const { path } of item.targets) {
        const key = path.toLowerCase();
        counts.set(key, (counts.get(key) || 0) + 1);
      }
      panel.innerHTML = active.map(item => `<div class="border-top py-2 text-break">
        <strong>${escapeHtml(item.developer)}</strong> · <code>${escapeHtml(item.branch || '–')}</code>
        <div class="text-secondary">${item.threadId.slice(0, 8)} · ${t('aktif hingga', 'active until')} ${fmt.time(item.expiresAt)}</div>
        ${item.targets.map(x => `<div>${counts.get(x.path.toLowerCase()) > 1 ? `<span class="badge text-bg-warning">${t('Benturan', 'Overlap')}</span> ` : ''}<code>${escapeHtml(x.path)}</code> ${escapeHtml(x.symbol || '')}</div>`).join('')}
      </div>`).join('') || t('Belum ada target perubahan aktif.', 'No active edit targets.');
    } catch (error) {
      scope.textContent = t('Status tim tidak diketahui.', 'Team status unknown.');
      panel.textContent = error.message;
    } finally { button.disabled = false; }
  }
  button.addEventListener('click', load);
  document.addEventListener('visibilitychange', load);
  document.addEventListener('ait:project-updated', load);
  setInterval(load, 30000);
  load();
})();
