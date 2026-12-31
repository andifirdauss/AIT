// Project > Detail → AIT permissions: the "always allow" grants of this project on this machine, with revoke, and a
// command permission (exact or a pattern "npm install *") added by hand.
(() => {
  'use strict';
  const { t, api, toast, escapeHtml, fmt, stream } = window.AIThread;
  const projectId = window.projectId;
  const el = id => document.getElementById(id);

  const kinds = {
    WriteOutside: () => t('Ubah file di luar project', 'Change files outside the project'),
    Command: () => t('Perintah', 'Command'),
    Host: () => t('Host luar', 'Outside host'),
    Commit: () => 'Commit',
    Push: () => 'Push',
    Branch: () => t('Buat branch', 'Create a branch'),
    PullRequest: () => 'Pull request'
  };

  // A command grant ending in " *" ("npm install *") covers every single command starting with its words.
  const isPattern = g => g.kind === 'Command' && /\s\*$/.test(g.target);
  // The command grant "*" covers every command of the project.
  const isAll = g => g.kind === 'Command' && g.target === '*';

  function render(grants) {
    el('approvalRows').innerHTML = grants.length
      ? grants.map(g => `
        <tr>
          <td class="text-nowrap">${escapeHtml((kinds[g.kind] || (() => g.kind))())}</td>
          <td class="mono small text-break">${escapeHtml(g.target)}${isPattern(g) ? ` <span class="badge text-bg-info" title="${escapeHtml(t('Perintah tunggal yang diawali kata yang sama juga diizinkan', 'Single commands starting with the same words are allowed too'))}">${t('pola', 'pattern')}</span>` : ''}${isAll(g) ? ` <span class="badge text-bg-warning">${t('semua perintah', 'all commands')}</span>` : ''}</td>
          <td class="small text-nowrap">${fmt.dateTime(g.createdAt)}${g.createdBy ? `<div class="text-secondary">${escapeHtml(g.createdBy)}</div>` : ''}</td>
          <td class="small text-nowrap">${g.lastUsedAt ? fmt.relative(g.lastUsedAt) : '–'}<div class="text-secondary">${fmt.number(g.useCount)}×</div></td>
          <td class="text-end"><button type="button" class="btn btn-outline-danger btn-sm" data-revoke="${g.id}">${t('Cabut', 'Revoke')}</button></td>
        </tr>`).join('')
      : `<tr><td colspan="5" class="text-secondary">${t('Belum ada izin berkelanjutan. AIT menanyakan setiap aksi di luar batas project.', 'No standing permission yet. AIT asks before every action beyond the project.')}</td></tr>`;
  }

  async function load() {
    try {
      render(await api.get(`/api/projects/${projectId}/approvals`));
    } catch (error) {
      el('approvalRows').innerHTML = `<tr><td colspan="5" class="text-danger">${escapeHtml(error.message)}</td></tr>`;
    }
  }

  el('approvalRows').addEventListener('click', async event => {
    const button = event.target.closest('[data-revoke]');
    if (!button) return;
    if (!await window.AIThread.ui.confirmAction(t('Cabut izin ini? AIT akan bertanya lagi sebelum aksi tersebut.', 'Revoke this permission? AIT will ask again before that action.'), t('Cabut izin', 'Revoke'), true)) return;
    button.disabled = true;
    try {
      await api.del(`/api/projects/${projectId}/approvals/${button.dataset.revoke}`);
      toast(t('Izin dicabut.', 'Permission revoked.'));
      await load();
    } catch (error) {
      toast(error.message, 'error');
      button.disabled = false;
    }
  });

  el('approvalAddForm').addEventListener('submit', async event => {
    event.preventDefault();
    const input = el('approvalCommand');
    const target = input.value.trim();
    if (!target) return;
    el('btnApprovalAdd').disabled = true;
    try {
      const confirmAll = target === '*';
      if (confirmAll && !await window.AIThread.ui.confirmAction(t('Jalankan semua perintah di proyek ini tanpa bertanya lagi, termasuk hapus, push, dan publish?', 'Run all commands in this project without asking again, including delete, push and publish?'), t('Izinkan semua perintah', 'Allow all commands'), true)) return;
      render(await api.post(`/api/projects/${projectId}/approvals`, { kind: 'Command', target, confirmAll }));
      input.value = '';
      toast(t('Izin disimpan.', 'Permission saved.'), 'success');
    } catch (error) {
      toast(error.message, 'error');
    } finally {
      el('btnApprovalAdd').disabled = false;
    }
  });

  load();
  stream('types=approval.', {
    'approval.changed': payload => {
      if (!payload.data?.projectId || payload.data.projectId === projectId) load();
    }
  });
})();
