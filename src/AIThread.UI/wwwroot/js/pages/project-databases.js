(() => {
  'use strict';
  const { isEn, t, api, toast, escapeHtml, fmt } = window.AIThread;
  const el = id => document.getElementById(id);
  const base = `/api/projects/${window.projectId}/databases`;
  const providers = { SqlServer: 'SQL Server', PostgreSql: 'PostgreSQL', MySql: 'MySQL', Oracle: 'Oracle', Sqlite: 'SQLite' };
  const envColors = { Dev: 'secondary', Staging: 'info', Prod: 'danger' };
  const choice = el('projectDatabaseChoice');
  const rows = el('databaseRows');
  let backups = [];
  let writableIds = new Set();
  let busy = true;

  function updateButtons() {
    choice.disabled = busy || choice.options.length < 2;
    el('btnProjectDatabaseSelect').disabled = choice.disabled || !choice.value;
    rows.querySelectorAll('[data-unselect]').forEach(button => { button.disabled = busy; });
    el('databaseBackupRows').querySelectorAll('[data-restore]').forEach(button => {
      button.disabled = !writableIds.has(button.dataset.connection) || !button.dataset.available;
    });
  }

  async function loadChoices() {
    const { catalog, selected } = await api.get(base);
    const selectedIds = new Set(selected);
    writableIds = new Set();
    choice.replaceChildren(new Option(t('Pilih koneksi…', 'Choose a connection…'), ''));
    const selectedRows = [];
    for (const db of catalog) {
      const type = providers[db.provider] || db.provider;
      if (!selectedIds.has(db.id)) {
        choice.add(new Option(`${db.name} · ${type} · ${db.environment}`, db.id));
        continue;
      }
      if (db.allowWrites) writableIds.add(db.id);
      selectedRows.push(`<tr>
        <td class="mono text-break">${escapeHtml(db.name)}</td>
        <td>${escapeHtml(type)}</td>
        <td><span class="badge text-bg-${envColors[db.environment] || 'secondary'}">${escapeHtml(db.environment)}</span></td>
        <td>${db.allowWrites ? t('Baca + ubah dengan izin', 'Read + change with approval') : t('Baca saja', 'Read only')}</td>
        <td class="text-end"><button type="button" class="btn btn-sm btn-outline-secondary" data-unselect="${db.id}">${t('Lepas', 'Unlink')}</button></td>
      </tr>`);
    }
    rows.innerHTML = selectedRows.join('') || `<tr><td colspan="5" class="text-secondary">${t('Belum ada koneksi yang dipilih.', 'No connections selected.')}</td></tr>`;
    el('projectDatabaseHint').textContent = catalog.length === 0
      ? t('Tambahkan koneksi di menu Database terlebih dahulu.', 'Add a connection in the Database menu first.')
      : choice.options.length === 1 ? t('Semua koneksi sudah dipilih.', 'All connections are selected.') : '';
  }

  async function loadBackups() {
    backups = await api.get(`${base}/backups`);
    el('databaseBackupCount').textContent = backups.length ? `· ${backups.length}` : '';
    el('databaseBackupRows').innerHTML = backups.length
      ? backups.map(b => {
          const status = b.restoredAt
            ? `<span class="badge text-bg-success">${t('dipulihkan', 'restored')}</span> <span class="small text-secondary">${fmt.relative(b.restoredAt)}${b.restoredBy ? ` · ${escapeHtml(b.restoredBy)}` : ''}</span>`
            : b.executedAt
              ? `<span class="badge text-bg-warning">${isEn ? `executed · ${b.affectedRows} rows` : `dieksekusi · ${b.affectedRows} baris`}</span>`
              : `<span class="badge text-bg-light border">${t('tidak dieksekusi', 'not executed')}</span>`;
          const canRestore = b.fileExists && b.executedAt;
          return `<tr>
            <td class="small text-nowrap">${fmt.dateTime(b.createdAt)}${b.threadId ? `<div><a class="small" href="/Thread/Detail/${b.threadId}">thread</a></div>` : ''}</td>
            <td class="small"><span class="mono">${escapeHtml(b.databaseName)}</span> <span class="badge text-bg-${envColors[b.environment] || 'secondary'}">${escapeHtml(b.environment)}</span></td>
            <td class="small mono">${escapeHtml(b.table)}<div class="text-secondary">${isEn ? `${b.rows} rows · ${Math.ceil(b.bytes / 1024)} KB` : `${b.rows} baris · ${Math.ceil(b.bytes / 1024)} KB`}</div></td>
            <td class="small mono text-break" style="max-width: 28rem">${escapeHtml(b.statement)}</td>
            <td class="small">${status}${b.fileExists ? '' : `<div class="text-danger">${t('file backup hilang', 'backup file missing')}</div>`}</td>
            <td class="text-end"><button type="button" class="btn btn-sm btn-outline-warning" data-restore="${b.id}" data-connection="${b.projectDatabaseId}" data-available="${canRestore ? 'yes' : ''}" disabled>${t('Pulihkan', 'Restore')}</button></td>
          </tr>`;
        }).join('')
      : `<tr><td colspan="6" class="text-secondary">${t('Belum ada backup. AIT membuatnya otomatis sebelum setiap change_database.', 'No backup yet. AIT makes one before every change_database.')}</td></tr>`;
    updateButtons();
  }
  async function select(id, selected) {
    busy = true;
    updateButtons();
    try {
      const url = `${base}/${id}`;
      if (selected) await api.put(url, {});
      else await api.del(url);
      await loadChoices();
    } catch (error) {
      toast(error.message, 'error');
    } finally {
      busy = false;
      updateButtons();
    }
  }

  choice.addEventListener('change', updateButtons);
  el('projectDatabaseForm').addEventListener('submit', event => {
    event.preventDefault();
    if (choice.value && !choice.disabled) void select(choice.value, true);
  });
  rows.addEventListener('click', event => {
    const button = event.target.closest('[data-unselect]');
    if (button && !busy) void select(button.dataset.unselect, false);
  });

  el('databaseBackupRows').addEventListener('click', async event => {
    const button = event.target.closest('[data-restore]');
    if (!button || button.disabled) return;
    const backup = backups.find(b => b.id === button.dataset.restore);
    const warning = isEn
      ? `Restore table ${backup.table} on ${backup.databaseName} (${backup.environment}) to the backup of ${fmt.dateTime(backup.createdAt)}?\n\nRows changed, added or deleted since then — by AIT or by anyone else — go back to how they were. It commits only when the table then matches the backup exactly.`
      : `Pulihkan tabel ${backup.table} di ${backup.databaseName} (${backup.environment}) ke backup ${fmt.dateTime(backup.createdAt)}?\n\nBaris yang diubah, ditambah, atau dihapus sejak saat itu — oleh AIT maupun orang lain — dikembalikan seperti semula. Baru di-commit bila tabel lalu sama persis dengan backup.`;
    if (!await window.AIThread.ui.confirmAction(warning, t('Pulihkan', 'Restore'), true)) return;
    if (backup.environment === 'Prod' && !await window.AIThread.ui.confirmAction(t('Ini database PROD. Yakin memulihkan sekarang?', 'This is a PROD database. Restore it now?'), t('Pulihkan di PROD', 'Restore in PROD'), true)) return;
    button.disabled = true;
    try {
      const result = await api.post(`${base}/backups/${backup.id}/restore`);
      toast(result.message, 'success');
      await loadBackups();
    } catch (error) {
      toast(error.message, 'error');
      button.disabled = false;
    }
  });
  loadChoices().catch(error => {
    rows.innerHTML = `<tr><td colspan="5" class="text-danger">${escapeHtml(error.message)}</td></tr>`;
  }).finally(() => { busy = false; updateButtons(); });
  loadBackups().catch(error => {
    el('databaseBackupRows').innerHTML = `<tr><td colspan="6" class="text-danger">${escapeHtml(error.message)}</td></tr>`;
  });
})();
