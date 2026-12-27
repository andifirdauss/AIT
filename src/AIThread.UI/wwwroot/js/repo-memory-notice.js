(() => {
  'use strict';

  document.addEventListener('aithread:startup-ready', () => {
    const { api, lang, locale, t, toast, recoveryError, repoMemoryReview } = window.AIThread;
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
    const recheckLabel = recheck.querySelector('[data-repo-recheck-label]');
    const selection = dialog.querySelector('[data-repo-selection]');
    const selectAll = document.getElementById('repoMemorySelectAll');
    const scanSelected = dialog.querySelector('[data-repo-scan-selected]');
    const selectedCount = scanSelected.querySelector('[data-repo-selected-count]');
    const statuses = new Map();
    const rows = new Map();
    const queued = new Set();
    let activeScan;
    let activeDeep = false;
    let manual = false;
    let reviewing;
    const empty = dialog.querySelector('[data-repo-empty]');
    let shown = new Set();
    let returnFocus;
    let checking = false;
    let firstCheck = true;
    let scanRevision = 0;

    try { shown = new Set(JSON.parse(sessionStorage.getItem(storageKey) || '[]')); } catch { /* current page only */ }

    const noticeKey = s => s.projectId + ':' + (s.blockedReason ? 'blocked' : s.currentCommit) + (s.hasDraft ? ':draft' : '');
    const visible = () => dialog.classList.contains('show');
    const docked = () => dialog.classList.contains('win-docked');
    const canScan = (status, deep = false) => status && !status.hasDraft && !status.blockedReason && !status.isScanning &&
      (deep ? !status.deepScanComplete : status.isStale);

    function updateSelection() {
      let eligible = 0;
      let checked = 0;
      for (const { select } of rows.values()) {
        if (select.disabled) continue;
        eligible++;
        if (select.checked) checked++;
      }
      selection.hidden = rows.size === 0;
      selectAll.disabled = eligible === 0;
      selectAll.checked = eligible > 0 && eligible === checked;
      selectAll.indeterminate = checked > 0 && checked < eligible;
      scanSelected.disabled = checked === 0 || queued.size > 0;
      selectedCount.textContent = checked ? ` (${checked})` : '';
    }

    function shouldList(status) {
      if (!status) return false;
      if (manual || rows.has(status.projectId)) return true;
      if (!status.hasDraft && !status.isStale && !status.blockedReason && (status.deepScanEligible == null || status.deepScanComplete)) return false;
      const key = noticeKey(status);
      return !shown.has(key);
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
        element, name: part('name'), state: part('state'), commits: part('commits'),
        current: part('current'), previous: part('previous'), select: part('select'),
        actions: part('actions'), button: part('scan'), buttonProject: part('button-project'),
        spinner: part('spinner'), error: part('scan-error'),
        deepScan: part('deep-scan'), progress: part('progress'), progressBar: part('progress-bar'),
        progressLabel: part('progress-label'), review: part('review')
      };
      row.previousCommit = row.previous.querySelector('code');
      row.select.id = `repo-memory-select-${projectId}`;
      row.name.htmlFor = row.select.id;
      row.select.addEventListener('change', updateSelection);
      row.button.addEventListener('click', () => runScans([[projectId, row]]));
      row.deepScan.addEventListener('click', () => runScans([[projectId, row]], true));
      row.review.addEventListener('click', () => {
        reviewing = projectId;
        modal.hide();
        repoMemoryReview.open(projectId, statuses.get(projectId).projectName, published => {
          if (published) {
            scanRevision++;
            statuses.set(projectId, published);
          }
          refresh();
        });
      });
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
        const deepBusy = status.isDeepScanning || (activeScan === status.projectId && activeDeep);
        const hideQuick = status.hasDraft || blocked || !status.isStale;
        const hideDeep = status.hasDraft || blocked || status.deepScanComplete;
        restoreTitleFocus ||= (hideQuick && row.button === document.activeElement) ||
          (hideDeep && row.deepScan === document.activeElement) || (!status.hasDraft && row.review === document.activeElement);
        row.actions.hidden = hideQuick && hideDeep && !status.hasDraft;
        row.review.hidden = !status.hasDraft;
        row.review.disabled = busy || waiting;
        row.review.setAttribute('aria-label', `${t('Lihat perubahan', 'View changes')}: ${status.projectName}`);
        row.button.hidden = hideQuick;
        row.deepScan.hidden = hideDeep;
        row.deepScan.disabled = queued.size > 0 || !canScan(status, true);
        const deepLabel = deepBusy ? t('Memindai…', 'Scanning…')
          : status.deepScanEligible != null ? t('Lanjutkan pindai', 'Resume deep scan')
          : t('Pindai mendalam', 'Deep scan');
        if (row.deepScan.textContent !== deepLabel) row.deepScan.textContent = deepLabel;
        row.deepScan.setAttribute('aria-label', `${deepLabel}: ${status.projectName}`);
        row.progress.hidden = blocked || (status.deepScanEligible == null && !deepBusy);
        if (!row.progress.hidden) {
          const total = status.deepScanEligible;
          const done = status.deepScanCompleted;
          const reused = status.deepScanReused;
          row.progressBar.hidden = total === 0;
          if (total == null) row.progressBar.removeAttribute('value');
          else if (total > 0) { row.progressBar.max = total; row.progressBar.value = done; }
          const label = total == null ? t('Menghitung file…', 'Counting files…')
            : t('File diproses: ', 'Files processed: ') + done.toLocaleString(locale) + ' / ' + total.toLocaleString(locale)
              + (reused ? t(' · Dipakai ulang: ', ' · Reused: ') + reused.toLocaleString(locale) : '')
              + (deepBusy && done === total ? t(' · Menyimpan…', ' · Saving…') : '');
          if (row.progressLabel.textContent !== label) row.progressLabel.textContent = label;
        }
        row.select.disabled = !canScan(status) || busy || waiting;
        if (blocked || status.hasDraft) row.select.checked = false;
        const state = status.blockedReason || (busy ? t('Sedang memindai…', 'Scanning…') : waiting ? t('Menunggu giliran…', 'Queued…')
          : status.hasDraft ? status.pendingCount ? t('Temuan perlu ditinjau: ', 'Findings to review: ') + status.pendingCount.toLocaleString(locale)
            : t('Tinjauan selesai. Selesaikan draf.', 'Review complete. Finish the draft.')
          : status.deepScanComplete && !status.isStale ? t('Pindai mendalam selesai', 'Deep scan complete')
          : !status.isStale ? t('Sesuai commit saat ini', 'Up to date with current commit') : status.scannedCommit
          ? t('Ada commit baru', 'Commit changed since last scan')
          : t('Belum pernah dipindai', 'Never scanned'));
        if (row.state.textContent !== state) row.state.textContent = state;
        row.state.classList.toggle('text-warning-emphasis', blocked);
        if (row.name.textContent !== status.projectName) {
          row.name.textContent = status.projectName;
          row.buttonProject.textContent = ': ' + status.projectName;
        }
        row.commits.hidden = !status.currentCommit;
        setCommit(row.current, status.currentCommit);
        row.previous.hidden = !status.scannedCommit || status.scannedCommit === status.currentCommit;
        setCommit(row.previousCommit, status.scannedCommit ?? '');
        // Keep keyboard focus on the action while announcing the scan state above it.
        const disabled = queued.size > 0 || !canScan(status);
        row.button.classList.toggle('disabled', disabled);
        row.button.setAttribute('aria-disabled', String(disabled));
        row.spinner.classList.toggle('d-none', !busy || deepBusy);
      }
      updateSelection();
      empty.hidden = rows.size > 0 || !manual;
      if (!rows.size && !manual) {
        if (visible()) modal.hide();
      } else if (visible()) {
        rememberShown();
        if (restoreTitleFocus && !docked()) title.focus();
      } else if (!document.hidden && !document.querySelector('.modal.show, .modal-backdrop')) {
        if (!reviewing) returnFocus = document.activeElement;
        modal.show();
      }
    }

    async function refresh() {
      if (checking) return;
      checking = true;
      checkingLabel.hidden = false;
      recheckLabel.hidden = true;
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
        recheckLabel.hidden = false;
        recheck.classList.remove('disabled');
        recheck.removeAttribute('aria-disabled');
        if (firstCheck) {
          firstCheck = false;
          document.dispatchEvent(new Event('aithread:repo-notice-ready'));
        }
        // A scan finished during this request; do not put the old snapshot back in the list.
        if (revision !== scanRevision) refresh();
      }
    }

    async function scan(projectId, row, key, deep) {
      const status = statuses.get(projectId);
      if (!canScan(status, deep) || noticeKey(status) !== key) return;
      activeScan = projectId;
      activeDeep = deep;
      showError(row.error, '');
      render();
      try {
        statuses.set(projectId, await api.post(endpoint + '/' + encodeURIComponent(projectId) + (deep ? '/deep-scan' : '/scan') + language));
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
        activeDeep = false;
        scanRevision++;
      }
    }

    async function runScans(entries, deep = false) {
      if (queued.size > 0) return;
      const batch = [];
      for (const [id, row] of entries) {
        if (!canScan(statuses.get(id), deep)) continue;
        queued.add(id);
        batch.push([id, row, row.key]);
      }
      if (!batch.length) return;
      try {
        for (const [id, row, key] of batch) {
          await scan(id, row, key, deep);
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
      const button = rows.get(reviewing)?.review;
      reviewing = null;
      if (button && !button.hidden && !button.disabled) button.focus();
      else title.focus();
    });
    dialog.addEventListener('hide.bs.modal', () => {
      const focused = document.activeElement;
      if (dialog.contains(focused)) focused.blur();
      else if (focused !== document.body) returnFocus = null;
    });
    dialog.addEventListener('hidden.bs.modal', () => {
      if (reviewing) return;
      manual = false;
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
    document.addEventListener('click', event => {
      if (!event.target.closest('[data-repo-memory-open]')) return;
      manual = true;
      render();
      refresh();
    });
    setInterval(() => {
      if (visible() && (activeDeep || [...statuses.values()].some(s => s.isDeepScanning))) refreshWhenVisible();
    }, 3000);
    recheck.addEventListener('click', refresh);
    document.addEventListener('visibilitychange', refreshWhenVisible);
    setInterval(refreshWhenVisible, 30000);
    refreshWhenVisible();
  });
})();
