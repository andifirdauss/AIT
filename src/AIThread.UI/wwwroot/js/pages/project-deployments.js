// Project > Detail: CI/CD reports, separate from this clone's Git refs.
(() => {
  'use strict';
  const { api, t, escapeHtml } = window.AIThread;
  const rows = document.getElementById('deploymentRows');
  const reload = document.getElementById('btnDeploymentRefresh');
  const unknown = t('Belum diketahui', 'Unknown');
  const states = {
    deployed: ['success', t('Berhasil', 'Deployed')],
    rolled_back: ['info', t('Dipulihkan', 'Rolled back')],
    failed: ['danger', t('Gagal', 'Failed')]
  };

  function commit(value) {
    return value ? `<code title="${escapeHtml(value)}">${escapeHtml(value.slice(0, 12))}</code>` : unknown;
  }

  function report(event, details = false) {
    const [color, label] = states[event.status];
    const note = details && event.note ? `<div>${escapeHtml(event.note)}</div>` : '';
    return `<div class="mb-2">
      <span class="badge text-bg-${color}">${label}</span> <strong>${escapeHtml(event.version)}</strong> · ${commit(event.commit)}
      <div class="text-secondary">${escapeHtml(event.occurredAt)} · ${escapeHtml(event.source)}${details ? ` · ${escapeHtml(event.eventId)}` : ''}</div>${note}
    </div>`;
  }

  function environment(env) {
    const latest = env.history[0];
    const badge = env.isProduction ? `<span class="badge text-bg-secondary">${t('Produksi', 'Production')}</span>` : '';
    const confirmed = env.lastConfirmed ? report(env.lastConfirmed) : `<div class="mb-2">${unknown}</div>`;
    const failure = latest?.status === 'failed' ? `${t('Percobaan terakhir', 'Latest attempt')}${report(latest)}` : '';
    const history = latest ? `<details><summary>${t('Riwayat (maks. 10 terbaru)', 'History (up to 10 latest)')}</summary>
      <div class="mt-2">${env.history.map(e => report(e, true)).join('')}</div></details>` : '';
    return `<section class="border-top py-2">
      <strong>${escapeHtml(env.environment)}</strong> ${badge}
      <div class="mb-2">${t('Ref di clone ini', 'Ref in this clone')}: <code>${escapeHtml(env.ref)}</code> · ${commit(env.refCommit)}</div>
      ${t('Konfirmasi terakhir', 'Last confirmation')}${confirmed}${failure}${history}
    </section>`;
  }

  let generation = 0;
  async function load() {
    const current = ++generation;
    reload.disabled = true;
    rows.textContent = t('Memuat…', 'Loading…');
    try {
      const result = await api.get(`/api/projects/${window.projectId}/deployments`);
      if (current !== generation) return;
      rows.innerHTML = result.environments.length ? result.environments.map(environment).join('')
        : t('Daftarkan environment di kartu Git untuk menerima laporan.', 'Register an environment in the Git card to receive reports.');
    } catch (error) {
      if (current === generation) rows.textContent = error.message;
    } finally {
      if (current === generation) reload.disabled = false;
    }
  }

  reload.addEventListener('click', load);
  document.addEventListener('ait:project-updated', load);
  load();
})();
