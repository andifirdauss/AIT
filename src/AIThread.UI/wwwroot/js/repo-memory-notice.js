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
    const center = '/api/scan-center';
    const queueSummary = dialog.querySelector('[data-repo-queue]');
    const jobs = new Map();
    const submitting = new Set();
    const active = job => ['queued', 'running', 'stopping'].includes(job?.state);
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
      !active(jobs.get(status.projectId)) && !submitting.has(status.projectId) &&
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
      scanSelected.disabled = checked === 0;
      selectedCount.textContent = checked ? ` (${checked})` : '';
    }

    function shouldList(status) {
      if (!status) return false;
      if (manual || rows.has(status.projectId)) return true;
      if (active(jobs.get(status.projectId))) return !shown.has(noticeKey(status));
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
        spinner: part('spinner'), error: part('scan-error'), stop: part('stop'),
        deepScan: part('deep-scan'), progress: part('progress'), progressBar: part('progress-bar'),
        progressLabel: part('progress-label'), review: part('review'), quickLabel: part('quick-label')
      };
      row.previousCommit = row.previous.querySelector('code');
      row.select.id = `repo-memory-select-${projectId}`;
      row.name.htmlFor = row.select.id;
      row.select.addEventListener('change', updateSelection);
      row.button.addEventListener('click', () => runScans([[projectId, row]]));
      row.deepScan.addEventListener('click', () => runScans([[projectId, row]], true));
      row.stop.addEventListener('click', async () => {
        const job = jobs.get(projectId);
        if (!active(job) || row.stop.disabled) return;
        row.stop.disabled = true;
        try {
          jobs.set(projectId, await api.post(`${center}/${job.id}/stop${language}`));
          scanRevision++;
          render();
          refresh();
        } catch (error) {
          row.stop.disabled = false;
          toast(recoveryError(error, t('Gagal menghentikan pemindaian.', 'Could not stop the scan.')), 'error');
        }
      });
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
      const waitingIds = [...jobs.values()].filter(j => j.state === 'queued').map(j => j.projectId);
      const running = [...jobs.values()].filter(j => ['running', 'stopping'].includes(j.state)).length;
      queueSummary.hidden = !running && !waitingIds.length && !submitting.size;
      queueSummary.textContent = submitting.size ? t('Mengirim ke antrean…', 'Adding to queue…')
        : t(`Berjalan: ${running} · Mengantre: ${waitingIds.length}. Anda bisa menutup jendela ini. Biarkan AIT tetap berjalan.`,
          `Running: ${running} · Queued: ${waitingIds.length}. You can close this window. Keep AIT running.`);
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
        const job = jobs.get(status.projectId);
        const live = active(job);
        const busy = status.isScanning || job?.state === 'running' || job?.state === 'stopping';
        const waiting = submitting.has(status.projectId) || job?.state === 'queued';
        const deepBusy = status.isDeepScanning || (live && job.mode === 'deep');
        const resume = !blocked && !status.hasDraft && ['failed', 'stopped'].includes(job?.state);
        const hideQuick = live || status.hasDraft || blocked || !status.isStale;
        const hideDeep = live || status.hasDraft || blocked || status.deepScanComplete;
        row.stop.hidden = !live;
        row.stop.disabled = job?.state === 'stopping';
        row.stop.setAttribute('aria-label', `${t('Hentikan', 'Stop')}: ${status.projectName}`);
        if (job && !submitting.has(status.projectId)) showError(row.error, resume ? job.message || '' : '');
        restoreTitleFocus ||= (hideQuick && row.button === document.activeElement) ||
          (hideDeep && row.deepScan === document.activeElement) || (!status.hasDraft && row.review === document.activeElement);
        row.actions.hidden = hideQuick && hideDeep && !status.hasDraft && !live;
        row.review.hidden = !status.hasDraft;
        row.review.disabled = busy || waiting;
        row.review.setAttribute('aria-label', `${t('Lihat perubahan', 'View changes')}: ${status.projectName}`);
        row.button.hidden = hideQuick;
        row.deepScan.hidden = hideDeep;
        row.deepScan.disabled = !canScan(status, true);
        row.quickLabel.textContent = (resume && job.mode === 'quick') || status.quickScanCompleted
          ? t('Lanjutkan cepat', 'Resume quick scan') : t('Pindai cepat', 'Quick scan');
        const deepLabel = deepBusy ? t('Memindai…', 'Scanning…')
          : status.deepScanEligible != null || (resume && job.mode === 'deep') ? t('Lanjutkan mendalam', 'Resume deep scan')
          : t('Pindai mendalam', 'Deep scan');
        if (row.deepScan.textContent !== deepLabel) row.deepScan.textContent = deepLabel;
        row.deepScan.setAttribute('aria-label', `${deepLabel}: ${status.projectName}`);
        const quickProgress = !deepBusy && (busy || status.quickScanEligible != null || (waiting && job?.mode === 'quick'));
        const total = quickProgress ? status.quickScanEligible : status.deepScanEligible;
        row.progress.hidden = blocked || (total == null && !busy);
        if (!row.progress.hidden) {
          const done = quickProgress ? status.quickScanCompleted : status.deepScanCompleted;
          const reused = quickProgress ? 0 : status.deepScanReused;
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
        const mode = job?.mode === 'deep' ? t('Mendalam', 'Deep') : t('Cepat', 'Quick');
        const state = status.blockedReason || (job?.state === 'stopping' ? t('Menghentikan…', 'Stopping…')
          : busy ? (live ? mode + ' · ' : '') + t('Sedang memindai…', 'Scanning…')
          : job?.state === 'queued' ? mode + ' · ' + t('Antrean ke-', 'Queue position: ') + (waitingIds.indexOf(status.projectId) + 1)
          : waiting ? t('Mengirim…', 'Submitting…')
          : resume ? mode + ' · ' + (job.state === 'failed' ? t('Gagal', 'Failed') : t('Dihentikan', 'Stopped'))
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
        const disabled = !canScan(status);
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
        const [results, queue] = await Promise.all([api.get(endpoint + language), api.get(center + language)]);
        if (revision !== scanRevision) return;
        const present = new Set(results.map(s => s.projectId));
        jobs.clear();
        for (const job of queue) if (present.has(job.projectId)) jobs.set(job.projectId, job);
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

    async function runScans(entries, deep = false) {
      const batch = entries.filter(([id]) => canScan(statuses.get(id), deep));
      if (!batch.length) return;
      for (const [id, row] of batch) {
        submitting.add(id);
        showError(row.error, '');
      }
      render();
      try {
        const accepted = await api.post(center + '/enqueue' + language, {
          projectIds: batch.map(([id]) => id), mode: deep ? 'deep' : 'quick'
        });
        for (const job of accepted) {
          jobs.set(job.projectId, job);
          const row = rows.get(job.projectId);
          if (row) row.select.checked = false;
        }
        scanRevision++;
      } catch (error) {
        toast(recoveryError(error, t('Tidak dapat memasukkan proyek ke antrean.', 'Could not queue the projects.')), 'error');
      } finally {
        for (const [id] of batch) submitting.delete(id);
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
      if (visible() && ([...jobs.values()].some(active) || [...statuses.values()].some(s => s.isScanning))) refreshWhenVisible();
    }, 3000);
    recheck.addEventListener('click', refresh);
    document.addEventListener('visibilitychange', refreshWhenVisible);
    setInterval(refreshWhenVisible, 30000);
    refreshWhenVisible();
  });
})();
