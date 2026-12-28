(() => {
  'use strict';
  const { api, fmt, t } = window.AIThread;

  // A conversation can hold many turns. Fetch only when expanded; reopen to pick up later writes and retries.
  function mount(details, threadId) {
    const url = `/api/threads/${encodeURIComponent(threadId)}/artifacts`;
    const body = document.createElement('div');
    body.className = details.classList.contains('card') ? 'card-body small' : 'small mt-2';
    details.append(body);
    let loading = false;
    details.addEventListener('toggle', async () => {
      if (!details.open || loading) return;
      loading = true;
      body.textContent = t('Memuat cadangan…', 'Loading backups…');
      try {
        const { versions, incomplete } = await api.get(url);
        body.replaceChildren();
        if (incomplete) {
          const warning = document.createElement('p');
          warning.className = 'text-warning-emphasis mb-2';
          warning.textContent = t('Sebagian cadangan tidak tersedia. Periksa log thread dan kunci proteksi AIT.',
            'Some backups are unavailable. Check the thread log and AIT protection keys.');
          body.append(warning);
        }
        if (!versions.length) {
          if (!incomplete) body.textContent = t('Belum ada file hasil yang dicadangkan di komputer ini.', 'No output files backed up on this computer yet.');
          return;
        }
        const note = document.createElement('p');
        note.className = 'text-body-secondary mb-2';
        note.textContent = t('Salinan saat AIT menulis file, termasuk yang diabaikan Git. Unduh versi yang diperlukan tanpa mengubah project.',
          'Copies saved when AIT wrote the files, including files ignored by Git. Download any version without changing the project.');
        body.append(note);
        const list = document.createElement('ul');
        list.className = 'list-unstyled mb-0';
        for (const version of versions) {
          const row = document.createElement('li');
          row.className = 'border-top d-flex flex-wrap align-items-center gap-2 py-2';
          const info = document.createElement('div');
          info.className = 'flex-grow-1';
          info.style.overflowWrap = 'anywhere';
          const path = document.createElement('bdi');
          path.className = 'mono';
          path.textContent = version.filePath;
          const meta = document.createElement('div');
          meta.className = 'text-body-secondary';
          meta.textContent = `${fmt.dateTime(version.savedAt)} · ${fmt.number(version.bytes)} B · ${version.versionId.slice(0, 8)}`;
          info.append(path, meta);
          const link = document.createElement('a');
          link.className = 'btn btn-outline-primary btn-sm';
          link.href = `${url}/${encodeURIComponent(version.versionId)}`;
          link.download = '';
          link.textContent = t('Unduh', 'Download');
          link.setAttribute('aria-label', `${link.textContent} ${version.filePath} · ${meta.textContent}`);
          row.append(info, link);
          list.append(row);
        }
        body.append(list);
      } catch (error) {
        body.textContent = error.message;
      } finally {
        loading = false;
      }
    });
  }

  window.AIThread.threadArtifacts = { mount };
})();
