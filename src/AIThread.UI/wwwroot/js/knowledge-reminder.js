(() => {
  'use strict';
  const toast = document.getElementById('knowledgeReminder');
  if (!toast) return;
  const { api, t, fmt } = window.AIThread;
  let checking = false;

  async function check() {
    if (checking || document.hidden || document.querySelector('.modal.show, .modal-backdrop')) return;
    checking = true;
    try {
      const summary = await api.post('/api/knowledge-inbox/reminder');
      if (!summary) return;
      toast.querySelector('[data-reminder-summary]').textContent = t('Temuan perlu ditinjau: ', 'Findings to review: ') + fmt.number(summary.pendingCount);
      bootstrap.Toast.getOrCreateInstance(toast).show();
    } catch { /* A reminder is optional. The inbox link is always available. */ }
    finally { checking = false; }
  }

  document.addEventListener('aithread:startup-ready', () => {
    check();
    document.addEventListener('visibilitychange', check);
    setInterval(check, 15 * 60 * 1000);
  }, { once: true });
})();
