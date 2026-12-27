(() => {
  'use strict';
  const { api, t, ui, escapeHtml: esc } = window.AIThread;
  const panel = document.getElementById('teamKnowledge');
  const status = document.getElementById('teamStatus');
  const refresh = document.getElementById('teamRefresh');
  const list = document.getElementById('teamFindings');
  const project = window.projectId;
  document.getElementById('teamPolicy').href = `/Setting?projectId=${project}#learning`;
  const pager = ui.pager('teamPager', items => {
    list.innerHTML = items.map(f => `<li class="list-group-item px-0 text-break">
      <strong>${esc(f.module)}</strong> · ${esc(f.text)}
      <div class="mono small text-body-secondary">${esc(f.file)}:${esc(f.line)}</div></li>`).join('');
  });
  let revision = 0;
  async function load() {
    const current = ++revision;
    pager.set([], true);
    if (!panel.open) return;
    status.textContent = t('Memuat…', 'Loading…');
    refresh.disabled = true;
    try {
      const result = await api.get(`/api/repo-memory/${project}/team`);
      if (current !== revision) return;
      if (!result.enabled) {
        status.textContent = t('Penggunaan hasil tim belum diizinkan atau penyamaran rahasia tidak aktif.',
          'Team reuse is not allowed or secret masking is off.');
        return;
      }
      const origin = result.offline ? t('Salinan lokal terakhir', 'Last local copy') : t('Hasil tim', 'Team results');
      const evidence = result.checkoutAvailable ? t('Bukan hasil verifikasi lokal.', 'Not locally verified.')
        : t('Checkout tidak tersedia. Kode belum diperiksa di komputer ini.', 'No checkout available. Code has not been checked on this computer.');
      status.textContent = result.findings.length
        ? `${origin} · ${result.branch} · ${result.commit.slice(0, 12)} · ${evidence}`
        : t('Belum ada hasil tim yang cocok dengan proyek dan kebijakan keamanan ini.', 'No team results match this project and security policy yet.');
      pager.set(result.findings, true);
    } catch (error) {
      if (current === revision) status.textContent = error.message;
    } finally {
      if (current === revision) refresh.disabled = false;
    }
  }
  panel.addEventListener('toggle', load);
  refresh.addEventListener('click', load);
  window.addEventListener('storage', event => { if (event.key === 'aithread.learning.changed') load(); });
})();
