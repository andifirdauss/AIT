(() => {
  'use strict';

  document.addEventListener('aithread:startup-ready', () => {
    const { api, lang, t, toast, recoveryError } = window.AIThread;
    const endpoint = '/api/repo-memory';
    const language = '?language=' + lang;
    const storageKey = 'aithread.repoMemory.shown';
    const dialog = document.getElementById('repoMemoryNotice');
    const modal = bootstrap.Modal.getOrCreateInstance(dialog);
    const title = document.getElementById('repoMemoryNoticeTitle');
    const template = document.getElementById('repoMemoryProjectTemplate');
    const list = dialog.querySelector('[data-repo-projects]');
    const statusError = dialog.querySelector('[data-repo-status-error]');
    const checkingLabel = dialog.querySelector('[data-repo-checking]');
    const recheck = dialog.querySelector('[data-repo-recheck]');
    const selectAll = document.getElementById('repoMemorySelectAll');
    const scanSelected = dialog.querySelector('[data-repo-scan-selected]');
    const selectedCount = scanSelected.querySelector('[data-repo-selected-count]');
    const statuses = new Map();
    const rows = new Map();
    const queued = new Set();
    let activeScan;
    let shown = new Set();
    let returnFocus;
    let checking = false;
    let scanRevision = 0;

    try { shown = new Set(JSON.parse(sessionStorage.getItem(storageKey) || '[]')); } catch { /* current page only */ }

    const noticeKey = s => s.projectId + ':' + (s.blockedReason ? 'blocked' : s.currentCommit);
    const visible = () => dialog.classList.contains('show');
    const docked = () => dialog.classList.contains('win-docked');
    const canScan = status => status?.isStale && !status.blockedReason && !status.isScanning;

    function updateSelection() {
      let eligible = 0;
      let checked = 0;
      for (const { select } of rows.values()) {
        if (select.disabled) continue;
        eligible++;
        if (select.checked) checked++;
      }
      selectAll.disabled = eligible === 0;
      selectAll.checked = eligible > 0 && eligible === checked;
      selectAll.indeterminate = checked > 0 && checked < eligible;
      scanSelected.disabled = checked === 0 || queued.size > 0;
      selectedCount.textContent = checked ? ` (${checked})` : '';
    }

    function shouldList(status) {
      if (!status?.isStale && !status?.blockedReason) return false;
      const key = noticeKey(status);
      return rows.get(status.projectId)?.key === key || !shown.has(key);
    }

    function rememberShown() {
      const count = shown.size;
      for (const row of rows.values()) shown.add(row.key);
      if (shown.size === count) return;
      try { sessionStorage.setItem(storageKey, JSON.stringify([...shown])); } catch { /* current page only */ }
    }

    function showError(element, message) {
      element.hidden = !message;
      if (element.textContent !== message) element.textContent = message;
    }

    function addRow(projectId) {
      const element = template.content.firstElementChild.cloneNode(true);
      const part = name => element.querySelector('[data-repo-' + name + ']');
      const row = {
        element, header: part('header'), name: part('name'), state: part('state'), commits: part('commits'),
        current: part('current'), previous: part('previous'), select: part('select'),
        button: part('scan'), buttonProject: part('button-project'), spinner: part('spinner'),         error: part('scan-error'), findings: part('findings'), findingsList: part('findings-list')
      };
      row.previousCommit = row.previous.querySelector('code');
      row.select.id = `repo-memory-select-${projectId}`;
      row.name.htmlFor = row.select.id;
      row.select.addEventListener('change', updateSelection);
      row.button.addEventListener('click', () => runScans([[projectId, row]]));
      rows.set(projectId, row);
      list.appendChild(element);
      return row;
    }

    function setCommit(element, commit) {
      if (element.title === commit) return;
      element.title = commit;
      element.textContent = commit.slice(0, 12);
    }

    function render() {
      let restoreTitleFocus = false;
      for (const [id, row] of rows) {
        if (shouldList(statuses.get(id))) continue;
        restoreTitleFocus ||= row.element.contains(document.activeElement);
        row.element.remove();
        rows.delete(id);
      }
      for (const status of statuses.values()) {
        if (!shouldList(status)) continue;
        const row = rows.get(status.projectId) ?? addRow(status.projectId);
        const key = noticeKey(status);
        if (row.key !== key) {
          row.select.checked = false;
          showError(row.error, '');
        }
        row.key = key;
        const blocked = Boolean(status.blockedReason);
        const busy = activeScan === status.projectId || status.isScanning;
        const waiting = !busy && queued.has(status.projectId);
        row.select.disabled = !canScan(status) || busy || waiting;
        if (blocked) row.select.checked = false;
        const state = status.blockedReason || (busy ? t('Sedang memindai…', 'Scanning…') : waiting ? t('Menunggu giliran…', 'Queued…') : status.scannedCommit
          ? t('Commit berubah sejak pemindaian terakhir.', 'The current commit differs from the last scan.')
          : t('Belum pernah dipindai.', 'Never scanned.'));
        if (row.state.textContent !== state) row.state.textContent = state;
        if (row.name.textContent !== status.projectName) {
          row.name.textContent = status.projectName;
          row.buttonProject.textContent = ': ' + status.projectName;
        }
        row.commits.hidden = !status.currentCommit;
        setCommit(row.current, status.currentCommit);
        row.previous.hidden = !status.scannedCommit;
        setCommit(row.previousCommit, status.scannedCommit ?? '');
        row.findings.hidden = !status.findings?.length;
        row.findingsList.replaceChildren();
        for (const finding of status.findings || []) {
          const item = document.createElement('div');
          item.className = 'list-group-item px-0 small';
          item.innerHTML = `<div>${escapeHtml(finding.text)}</div><code>${escapeHtml(finding.file)}:${finding.line}</code> · ${escapeHtml(finding.commit.slice(0, 12))} · ${escapeHtml(finding.model || 'unknown')} · ${escapeHtml(finding.confidence || 'unknown')}`;
          const actions = document.createElement('div');
          actions.className = 'btn-group btn-group-sm mt-1';
          for (const [action, label] of [['approve', t('Setujui', 'Approve')], ['reject', t('Tolak', 'Reject')], ['edit', t('Edit', 'Edit')]]) {
            const button = document.createElement('button');
            button.type = 'button'; button.className = 'btn btn-outline-secondary'; button.textContent = label;
            button.disabled = finding.state !== 'pending';
            button.addEventListener('click', async () => {
              const text = action === 'edit' ? prompt(t('Ubah temuan', 'Edit finding'), finding.text) : null;
              if (action === 'edit' && text === null) return;
              try {
                const updated = await api.post(endpoint + '/' + encodeURIComponent(status.projectId) + '/findings/' + finding.id + '/review' + language, { action, text });
                finding.state = updated.state; finding.text = updated.text; render();
              } catch (error) { toast(recoveryError(error, t('Temuan gagal diperbarui.', 'Could not update finding.')), 'error'); }
            });
            actions.append(button);
          }
          item.append(actions); row.findingsList.append(item);
        }
        if (blocked) {
          restoreTitleFocus ||= row.button === document.activeElement;
          row.button.remove();
          continue;
        }
        if (!row.button.parentElement) row.header.appendChild(row.button);
        // Keep keyboard focus on the action while announcing the scan state above it.
        const disabled = queued.size > 0 || !canScan(status);
        row.button.classList.toggle('disabled', disabled);
        row.button.setAttribute('aria-disabled', String(disabled));
        row.spinner.classList.toggle('d-none', !busy);
      }
      updateSelection();
      if (!rows.size) {
        if (visible()) modal.hide();
      } else if (visible()) {
        rememberShown();
        if (restoreTitleFocus && !docked()) title.focus();
      } else if (!document.hidden && !document.querySelector('.modal.show, .modal-backdrop')) {
        returnFocus = document.activeElement;
        modal.show();
      }
    }

    async function refresh() {
      if (checking) return;
      checking = true;
      checkingLabel.hidden = false;
      recheck.classList.add('disabled');
      recheck.setAttribute('aria-disabled', 'true');
      const revision = scanRevision;
      try {
        const results = await api.get(endpoint + language);
        if (revision !== scanRevision) return;
        statuses.clear();
        for (const status of results) statuses.set(status.projectId, status);
        showError(statusError, '');
        render();
      } catch {
        if (revision === scanRevision && visible()) {
          showError(statusError, recoveryError(null, t('Status pemindaian repositori tidak dapat diperbarui.', 'Repository scan status could not be refreshed.'), t('Periksa koneksi, lalu coba lagi.', 'Check the connection, then try again.')));
        }
      } finally {
        checking = false;
        checkingLabel.hidden = true;
        recheck.classList.remove('disabled');
        recheck.removeAttribute('aria-disabled');
        // A scan finished during this request; do not put the old snapshot back in the list.
        if (revision !== scanRevision) refresh();
      }
    }

    async function scan(projectId, row, key) {
      const status = statuses.get(projectId);
      if (!canScan(status) || noticeKey(status) !== key) return;
      activeScan = projectId;
      showError(row.error, '');
      render();
      try {
        statuses.set(projectId, await api.post(endpoint + '/' + encodeURIComponent(projectId) + '/scan' + language));
        row.select.checked = false;
        toast(t('Pemindaian repositori selesai: ', 'Repository scan finished: ') + status.projectName);
      } catch (error) {
        const latest = statuses.get(projectId);
        const detail = recoveryError(error, t('Pemindaian repositori gagal.', 'Repository scan failed.'), t('Periksa akses folder dan koneksi, lalu coba lagi.', 'Check folder access and connection, then try again.'));
        if (!shouldList(latest) || latest.blockedReason || row.key !== key || !row.element.isConnected) {
          toast(detail, 'error');
        } else {
          showError(row.error, detail);
          if (!visible() || docked()) toast(detail, 'error');
        }
      } finally {
        activeScan = undefined;
        scanRevision++;
      }
    }

    async function runScans(entries) {
      if (queued.size > 0) return;
      const batch = [];
      for (const [id, row] of entries) {
        if (!canScan(statuses.get(id))) continue;
        queued.add(id);
        batch.push([id, row, row.key]);
      }
      if (!batch.length) return;
      try {
        for (const [id, row, key] of batch) {
          await scan(id, row, key);
          queued.delete(id);
          render();
        }
      } finally {
        queued.clear();
        render();
        refresh();
      }
    }

    selectAll.addEventListener('change', () => {
      for (const { select } of rows.values()) {
        if (!select.disabled) select.checked = selectAll.checked;
      }
      updateSelection();
    });
    scanSelected.addEventListener('click', () => {
      runScans([...rows].filter(([, { select }]) => select.checked && !select.disabled));
    });

    dialog.addEventListener('shown.bs.modal', () => {
      rememberShown();
      title.focus();
    });
    dialog.addEventListener('hide.bs.modal', () => {
      const focused = document.activeElement;
      if (dialog.contains(focused)) focused.blur();
      else if (focused !== document.body) returnFocus = null;
    });
    dialog.addEventListener('hidden.bs.modal', () => {
      rows.clear();
      list.replaceChildren();
      if (returnFocus?.isConnected) returnFocus.focus({ preventScroll: true });
      returnFocus = null;
    });
    document.addEventListener('show.bs.modal', event => {
      if (event.target === dialog || event.defaultPrevented || !visible()) return;
      // A docked notice leaves the page usable. Yield to another modal without a hide transition or stealing focus.
      returnFocus = null;
      modal.hide();
    });
    document.addEventListener('hidden.bs.modal', event => {
      if (event.target !== dialog) queueMicrotask(render);
    });
    const refreshWhenVisible = () => { if (!document.hidden) refresh(); };
    recheck.addEventListener('click', refresh);
    document.addEventListener('visibilitychange', refreshWhenVisible);
    setInterval(refreshWhenVisible, 30000);
    refreshWhenVisible();
  });
})();
