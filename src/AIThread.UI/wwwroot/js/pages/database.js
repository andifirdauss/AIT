(() => {
  'use strict';
  const { isEn, t, api, toast, escapeHtml } = window.AIThread;
  const el = id => document.getElementById(id);
  const base = '/api/databases';
  const modal = bootstrap.Modal.getOrCreateInstance(el('databaseModal'));
  const ports = { SqlServer: 1433, PostgreSql: 5432, MySql: 3306, Oracle: 1521 };
  const envColors = { Dev: 'secondary', Staging: 'info', Prod: 'danger' };
  let databases = [];
  let editing = null;

  async function load() {
    try {
      databases = await api.get(base);
      render();
    } catch (error) {
      el('databaseRows').innerHTML = `<tr><td colspan="5" class="text-danger">${escapeHtml(error.message)}</td></tr>`;
    }
  }

  function render() {
    el('databaseCount').textContent = databases.length ? `· ${databases.length}` : '';
    el('databaseRows').innerHTML = databases.length
      ? databases.map(d => `<tr>
          <td class="mono text-break">${escapeHtml(d.name)}${d.description ? `<div class="small text-secondary">${escapeHtml(d.description)}</div>` : ''}</td>
          <td class="small mono text-break">${escapeHtml(d.display)}</td>
          <td><span class="badge text-bg-${envColors[d.environment] || 'secondary'}">${escapeHtml(d.environment)}</span></td>
          <td class="small">${d.allowWrites ? (d.environment === 'Prod' ? t('baca + ubah (selalu ditanya, latihan disarankan)', 'read + change (always asked, rehearsal suggested)') : t('baca + ubah dengan izin', 'read + change with permission')) : t('baca saja', 'read only')}</td>
          <td class="text-end text-nowrap">
            <button type="button" class="btn btn-sm btn-outline-secondary" data-edit="${d.id}">${t('Ubah', 'Edit')}</button>
            <button type="button" class="btn btn-sm btn-outline-danger" data-delete="${d.id}">${t('Hapus', 'Delete')}</button>
          </td>
        </tr>`).join('')
      : `<tr><td colspan="5" class="text-secondary">${t('Belum ada koneksi database.', 'No database connections yet.')}</td></tr>`;

  }

  function providerChanged() {
    const provider = el('databaseProvider').value;
    const sqlite = provider === 'Sqlite';
    document.querySelectorAll('#databaseModal .database-server').forEach(e => e.classList.toggle('d-none', sqlite));
    el('databaseDatabaseLabel').textContent = sqlite ? t('Path file SQLite', 'SQLite file path') : 'Database';
    el('databaseDatabase').placeholder = sqlite ? 'C:\\data\\app.db' : (provider === 'Oracle' ? 'ORCLPDB1' : 'app_dev');
    el('databasePort').placeholder = ports[provider] || '';
    el('databaseUsernameHint').textContent = provider === 'SqlServer' ? t('Kosong = Windows authentication.', 'Empty = Windows authentication.') : '';
  }

  function open(database) {
    editing = database;
    el('databaseModalTitle').textContent = database ? `Database ${database.name}` : t('Tambah database', 'Add database');
    el('databaseName').value = database?.name || '';
    el('databaseProvider').value = database?.provider || 'SqlServer';
    el('databaseEnvironment').value = database?.environment || 'Dev';
    el('databaseHost').value = database?.host || '';
    el('databasePort').value = database?.port || '';
    el('databaseDatabase').value = database?.database || '';
    el('databaseUsername').value = database?.username || '';
    el('databasePassword').value = '';
    el('databasePasswordHint').textContent = database?.hasPassword ? t('Tersimpan. Isi ulang bila pengaturan koneksi berubah.', 'Stored. Re-enter it if connection settings change.') : '';
    el('databaseOptions').value = database?.options || '';
    el('databaseMaxRows').value = database?.maxRows || 50;
    el('databaseDescription').value = database?.description || '';
    el('databaseAllowWrites').checked = database?.allowWrites ?? false;
    el('databaseTestResult').innerHTML = '';
    providerChanged();
    modal.show();
  }

  function body() {
    const password = el('databasePassword').value;
    return {
      name: el('databaseName').value.trim(),
      provider: el('databaseProvider').value,
      host: el('databaseHost').value.trim() || null,
      port: el('databasePort').value ? Number(el('databasePort').value) : null,
      database: el('databaseDatabase').value.trim(),
      username: el('databaseUsername').value.trim() || null,
      // Empty keeps the stored password of a saved database.
      password: password.length ? password : (editing ? null : ''),
      options: el('databaseOptions').value.trim() || null,
      environment: el('databaseEnvironment').value,
      maxRows: Number(el('databaseMaxRows').value) || 50,
      allowWrites: el('databaseAllowWrites').checked,
      description: el('databaseDescription').value.trim() || null
    };
  }

  el('databaseProvider').addEventListener('change', providerChanged);
  el('btnDatabaseAdd').addEventListener('click', () => open(null));

  el('btnDatabaseTest').addEventListener('click', async event => {
    const button = event.currentTarget;
    button.disabled = true;
    el('databaseTestResult').innerHTML = `<span class="text-secondary">${t('Menguji…', 'Testing…')}</span>`;
    try {
      const result = await api.post(`${base}/test`, { id: editing?.id || null, database: body() });
      el('databaseTestResult').innerHTML = `<span class="text-${result.success ? 'success' : 'danger'}">${result.success ? '✅' : '⛔'} ${escapeHtml(result.message)}</span>`
        + (result.serverVersion ? ` <span class="text-secondary">· ${escapeHtml(result.serverVersion)}</span>` : '');
    } catch (error) {
      el('databaseTestResult').innerHTML = `<span class="text-danger">${escapeHtml(error.message)}</span>`;
    } finally {
      button.disabled = false;
    }
  });

  el('databaseForm').addEventListener('submit', async event => {
    event.preventDefault();
    el('btnDatabaseSave').disabled = true;
    try {
      if (editing) await api.put(`${base}/${editing.id}`, body());
      else await api.post(base, body());
      modal.hide();
      toast(t('Database disimpan.', 'Database saved.'), 'success');
      await load();
    } catch (error) {
      toast(error.message, 'error');
    } finally {
      el('btnDatabaseSave').disabled = false;
    }
  });

  el('databaseRows').addEventListener('click', async event => {
    const edit = event.target.closest('[data-edit]');
    if (edit) return open(databases.find(d => d.id === edit.dataset.edit));
    const remove = event.target.closest('[data-delete]');
    if (!remove) return;
    const database = databases.find(d => d.id === remove.dataset.delete);
    if (!await window.AIThread.ui.confirmAction(isEn ? `Delete database ${database.name}? Its backups on this machine are deleted too; the database itself is not touched.` : `Hapus database ${database.name}? Backup-nya di mesin ini ikut dihapus; database-nya sendiri tidak disentuh.`, t('Hapus', 'Delete'), true)) return;
    try {
      await api.del(`${base}/${database.id}`);
      toast(t('Database dihapus.', 'Database deleted.'), 'success');
      await load();
    } catch (error) {
      toast(error.message, 'error');
    }
  });

  load();
})();
