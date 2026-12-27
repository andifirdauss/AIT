(() => {
  'use strict';
  const { t, api, escapeHtml: esc, isActiveStatus, fmt, stream, debounce, toast, repoMemoryReview } = window.AIThread;
  const labels = {
    Pending: t('Menunggu giliran', 'Queued'), Planning: t('Menyusun rencana', 'Planning'),
    Executing: t('Sedang dikerjakan', 'In progress'), Verifying: t('Memeriksa perubahan', 'Checking changes'),
    Testing: t('Menjalankan pengujian', 'Running tests'), Wrapping: t('Menyiapkan ringkasan', 'Summarizing'),
    Completed: t('Selesai', 'Completed'), Failed: t('Gagal', 'Failed'), Cancelled: t('Dibatalkan', 'Cancelled'),
    AwaitingInput: t('Menunggu Anda', 'Waiting for you'), RolledBack: t('Perubahan dibatalkan', 'Changes undone'),
    Approved: t('Disimpan', 'Saved'), Rejected: t('Ditolak', 'Rejected')
  };
  const attention = t('Perlu perhatian', 'Needs attention');
  const ready = t('Siap digunakan', 'Ready to go');
  const item = (title, status, date, url) => {
    const tag = url ? 'a' : 'div';
    return `<${tag} class="activity-item" ${url ? `href="${url}"` : ''}>
      <span>${esc(title)}</span><small>${esc(status)}</small><time>${fmt.dateTime(date)}</time></${tag}>`;
  };

  const healthItem = (label, value, good, action) => `<div class="health-item">
    <span class="health-dot ${good ? 'good' : 'bad'}" aria-hidden="true"></span>
    <span class="health-label">${esc(label)}</span><strong>${esc(value)}</strong>
    ${action ? `<a class="text-action" href="${action.url}">${esc(action.label)}</a>` : ''}</div>`;

  function healthView(snapshot, desktop, result) {
    const rows = [];
    const router = snapshot.router?.isOnline === true;
    if (!desktop) rows.push(healthItem(t('Penyedia AI', 'AI provider'), router ? t('Terhubung', 'Connected') : t('Belum terhubung', 'Not connected'), router, { url: '/Setup', label: t('Periksa', 'Check') }));
    const storage = snapshot.storage;
    const storageOk = storage && ['shortMemoryStatus', 'longMemoryStatus', 'businessMemoryStatus'].every(k => storage[k]?.connected || storage[k]?.localReplica);
    rows.push(healthItem(t('Memori', 'Memory'), storageOk ? t('Tersedia', 'Available') : t('Perlu diperiksa', 'Needs attention'), !!storageOk, { url: '/Setting#memory', label: t('Detail', 'Details') }));
    if (desktop) {
      const clients = ['cursor', 'claude', 'codex'].filter(key => result?.[key]);
      const linked = result?.enabled && (clients.length || result.files) && clients.every(key => result[key + 'Linked']) && (!result.files || result.filesReady);
      const details = { url: '/Setup#knowledgeHub', label: t('Detail', 'Details') };
      rows.push(healthItem(t('Integrasi desktop', 'Desktop integration'), linked ? t('Dikonfigurasi', 'Configured') : t('Perlu diperiksa', 'Needs attention'), !!linked, details));
      if (linked && clients.length && snapshot.diagnostics) {
        const last = snapshot.diagnostics.requests.filter(r => clients.includes(r.client) && r.operation === 'ait_get_context')
          .sort((a, b) => b.lastAt.localeCompare(a.lastAt))[0];
        rows.push(healthItem(t('Permintaan konteks terakhir', 'Last context request'), last ? `${last.client} · ${fmt.dateTime(last.lastAt)}` : t('Belum ada', 'None yet'), !!last, details));
      }
    } else {
      rows.push(healthItem('9router + CLI', snapshot.router?.isOnline ? t('Siap diperiksa', 'Ready to check') : t('Perlu login', 'Sign-in needed'), router, { url: '/Setup', label: t('Buka', 'Open') }));
    }
    return `<section class="basic-surface health-center" aria-labelledby="healthCenterTitle"><div class="step-header"><div><h2 id="healthCenterTitle">${t('Status AIT', 'AIT status')}</h2><p>${t('Ringkasan koneksi dan memori proyek.', 'A quick view of connections and project memory.')}</p></div><button class="text-action" id="refreshHealth">${t('Periksa lagi', 'Recheck')}</button></div><div class="health-list">${rows.join('')}</div></section>`;
  }

  function threadView(threads) {
    const active = threads.filter(r => isActiveStatus(r.status));
    const waiting = threads.find(r => r.status === 'AwaitingInput');
    const latest = threads[0];
    const focus = waiting || active[0] || latest;
    const title = focus ? labels[focus.status] : ready;
    const link = focus ? `/Thread/Detail/${encodeURIComponent(focus.id)}` : null;
    const tone = waiting || focus?.status === 'Failed' ? 'warning' : active.length ? 'busy' : 'ready';
    const text = focus ? focus.prompt : t('Buka terminal di folder proyek dan kirim tugas lewat CLI Anda.', 'Open a terminal in the project folder and send a task from your CLI.');
    const rows = threads.slice(0, 6);
    if (focus && !rows.includes(focus)) rows.unshift(focus);
    return { title, tone, text, link, rows: rows.map(r => item(r.prompt, labels[r.status], r.createdAt, `/Thread/Detail/${encodeURIComponent(r.id)}`)) };
  }

  function report(row) {
    const dest = row.business ? t('Wiki bisnis', 'Business wiki') : t('Memori proyek', 'Project memory');
    return `<details data-report="${esc(row.id)}"><summary>${esc(row.module)} · ${dest}</summary>
      <div class="report-body"><p>${esc(row.summary)}</p>
      <p class="form-text">${esc(row.source)} · ${fmt.dateTime(row.createdAt)} · ${row.codeVerified ? t('Perubahan file terverifikasi', 'File changes verified') : t('Perubahan file belum terverifikasi', 'File changes unverified')}</p>
      ${row.files.length ? `<p>${esc(row.files.join(', '))}</p>` : ''}
      ${row.tests ? `<p>${row.testVerified ? t('Tes terverifikasi', 'Verified tests') : t('Tes menurut laporan', 'Reported tests')}: ${esc(row.tests)}</p>` : ''}
      <div class="action-row"><button class="btn btn-primary" data-action="approve">${t('Setujui dan simpan', 'Approve and save')}</button>
      <button class="btn btn-outline-secondary" data-action="reject">${t('Tolak', 'Reject')}</button></div></div></details>`;
  }

  function hubView(hub) {
    const pending = hub.reports.filter(r => r.status === 'Pending');
    const latest = hub.reports[0];
    const rows = [
      ...hub.changes.map(c => ({ title: c.files.join(', '), status: c.commit ? t('Commit baru', 'New commit') : t('File berubah', 'Files changed'), date: c.createdAt })),
      ...hub.reports.filter(r => r.status !== 'Pending').map(r => ({ title: r.module, status: labels[r.status], date: r.createdAt }))
    ];
    if (hub.lastActivity && (!latest || hub.lastActivityAt > latest.createdAt)) {
      rows.push({ title: hub.lastActivity, status: 'AIT', date: hub.lastActivityAt });
    }
    rows.sort((a, b) => b.date.localeCompare(a.date));
    let title = ready;
    let text = hub.filesReady && !hub.cursorLinked && !hub.claudeLinked && !hub.codexLinked
      ? t('Buka .aithread/context/CONTEXT.md di aplikasi AI Anda. Simpan laporan JSON di .aithread/inbox.', 'Open .aithread/context/CONTEXT.md in your AI app. Save JSON reports in .aithread/inbox.')
      : t('Setelah menghubungkan aplikasi AI, mulai ulang aplikasi itu dan buka proyek Anda. AIT memantau perubahan file, bukan isi percakapan.', 'After connecting your AI app, restart it and open your project. AIT watches file changes, not your conversations.');
    if (pending.length) {
      title = t('Menunggu tinjauan Anda', 'Waiting for your review');
      text = t('Buka laporan di bawah. Anda yang menentukan apa yang masuk ke memori.', 'Open the reports below. You decide what goes into memory.');
    } else if (hub.changes.length) {
      title = t('Perubahan terdeteksi', 'Changes detected');
      text = t('AIT menunggu laporan dari aplikasi AI. Perubahan file saja belum berarti pekerjaan selesai.', 'AIT is waiting for a report from your AI app. A file change alone doesn’t mean the work is done.');
    } else if (latest?.status === 'Approved') {
      title = t('Laporan tersimpan', 'Report saved');
      text = latest.summary;
    }
    return { title, tone: pending.length ? 'warning' : 'ready', text, pending, rows: rows.slice(0, 6).map(r => item(r.title, r.status, r.date)) };
  }

  let subscribed = false;
  let update;
  function open(host, data, setup) {
    const { project, memory, apps, path } = data;
    const desktop = path === 'desktop';
    const hubUrl = `/api/hub/${project.id}`;
    const url = desktop ? hubUrl : `/api/threads?projectId=${project.id}&take=25`;
    const memoryLabel = !memory.live ? t('Salinan lokal', 'Offline copy') : memory.local ? t('Memori lokal', 'Local memory') : t('Penyimpanan khusus', 'Custom storage');
    host.innerHTML = `<div class="step-header"><div><div class="eyebrow">${t('Dasbor', 'Dashboard')}</div><h1>${esc(project.name)}</h1></div>
      <div class="d-flex gap-2 flex-wrap"><button class="btn btn-outline-secondary" data-discovery-open="${esc(project.id)}">${t('Integrasi proyek', 'Project integrations')}</button>
      <button class="btn btn-outline-secondary" id="basicSettings">${t('Ubah penyiapan', 'Edit setup')}</button></div></div>
      <div class="basic-status" role="status"></div>
      <section class="basic-surface health-center" data-repo-draft hidden aria-labelledby="basicDraftTitle">
        <div class="step-header"><div><h2 id="basicDraftTitle">${t('Temuan perlu ditinjau', 'Findings to review')}</h2><p role="status"></p></div>
        <button type="button" class="btn btn-primary" data-repo-review>${t('Lihat perubahan', 'View changes')}</button></div>
      </section>
      <div class="pending-reports"></div><div id="healthHost"></div>
      <div class="basic-surface activity"><div class="step-header"><h2>${t('Aktivitas terbaru', 'Recent activity')}</h2>
      <button id="reloadActivity" class="text-action">${t('Perbarui', 'Refresh')}</button></div><div class="activity-list"></div></div>`;
    const status = host.querySelector('.basic-status');
    const reports = host.querySelector('.pending-reports');
    const list = host.querySelector('.activity-list');
    const healthHost = host.querySelector('#healthHost');
    let disposed = false, sequence = 0, saving = false, healthSnapshot;
    const card = host.querySelector('[data-repo-draft]');
    const review = card.querySelector('[data-repo-review]');
    let draftRequest = 0, reviewing = false;
    async function refreshDraft() {
      if (disposed || reviewing || document.hidden) return;
      const request = ++draftRequest;
      try {
        const draft = await repoMemoryReview.load(project.id);
        if (disposed || request !== draftRequest) return;
        card.hidden = !draft;
        if (!draft) return;
        const pending = repoMemoryReview.pendingCount(draft);
        card.querySelector('p').textContent = draft.stale ? t('Draf kedaluwarsa. Tinjau sebelum memindai ulang.', 'Draft out of date. Review before rescanning.')
          : pending ? t('Menunggu keputusan: ', 'Awaiting a decision: ') + fmt.number(pending)
          : t('Tinjauan selesai. Selesaikan draf.', 'Review complete. Finish the draft.');
      } catch {
        if (!disposed && request === draftRequest) {
          card.hidden = false;
          card.querySelector('p').textContent = t('Status draf belum tersedia. Buka untuk mencoba lagi.', 'Draft status unavailable. Open to try again.');
        }
      }
    }
    review.onclick = () => {
      ++draftRequest;
      reviewing = true;
      repoMemoryReview.open(project.id, project.name, published => {
        reviewing = false;
        if (disposed) return;
        if (published) card.hidden = true;
        else refreshDraft();
        (card.hidden ? host.querySelector('#basicSettings') : review).focus({ preventScroll: true });
      });
    };
    function render(result) {
      const view = desktop ? hubView(result) : threadView(result);
      const disconnected = desktop && (!result.enabled || result.cursor && !result.cursorLinked || result.claude && !result.claudeLinked || result.codex && !result.codexLinked || result.files && !result.filesReady);
      if (!Object.values(data.ready).every(Boolean) || disconnected) {
        view.title = attention;
        view.tone = 'warning';
        view.text = t('Buka penyiapan untuk memeriksa koneksi dan langkah yang belum selesai.', 'Open setup to check connections and unfinished steps.');
      }
      status.dataset.tone = view.tone;
      const html = `<div class="eyebrow">${esc(desktop ? apps : '9router + CLI')} · ${memoryLabel}</div><h2>${esc(view.title)}</h2><p>${esc(view.text)}</p>
        ${view.link ? `<a class="text-action d-inline-block mt-3" href="${view.link}">${t('Lihat detail tugas', 'View task details')}</a>` : ''}`;
      if (status.innerHTML !== html) status.innerHTML = html;
      if (desktop) {
        const ids = new Set(view.pending.map(p => p.id));
        for (const child of [...reports.children]) if (!ids.has(child.dataset.report)) child.remove();
        for (const row of view.pending) {
          const current = reports.querySelector(`[data-report="${row.id}"]`);
          const proof = `${row.codeVerified}/${row.testVerified}`;
          if (current?.dataset.proof === proof) continue;
          current?.remove();
          reports.insertAdjacentHTML('beforeend', report(row));
          reports.lastElementChild.dataset.proof = proof;
        }
      }
      const items = view.rows.join('') || `<p class="muted mt-3 mb-0">${t('Belum ada aktivitas untuk proyek ini.', 'No activity for this project yet.')}</p>`;
      if (list.innerHTML !== items) list.innerHTML = items;
      if (healthSnapshot) healthHost.innerHTML = healthView(healthSnapshot, desktop, result);
      healthHost.querySelector('#refreshHealth')?.addEventListener('click', () => refresh());
    }
    async function refresh() {
      if (disposed || saving || document.hidden) return;
      const request = ++sequence;
      try {
        const [result, router, storage, diagnostics] = await Promise.all([
          api.get(url), desktop ? null : api.get('/api/router/status?refresh=false').catch(() => null),
          api.get('/api/settings/memory-storage').catch(() => null),
          desktop ? api.get(`${hubUrl}/diagnostics`).catch(() => null) : null
        ]);
        if (disposed || request !== sequence) return;
        healthSnapshot = { router, storage, diagnostics };
        render(result);
      } catch {
        if (disposed || request !== sequence) return;
        status.dataset.tone = 'warning';
        status.textContent = t('Status belum dapat diperbarui. Periksa koneksi AIT lalu coba lagi.', 'Could not refresh the status. Check your AIT connection and try again.');
      }
    }
    reports.onclick = async event => {
      const button = event.target.closest('[data-action]');
      if (!button || saving) return;
      const id = button.closest('details').dataset.report;
      const action = button.dataset.action;
      if (!await window.AIThread.ui.confirmAction(action === 'approve' ? t('Simpan laporan ini sebagai pengetahuan proyek?', 'Save this report as project knowledge?') : t('Tolak laporan ini?', 'Reject this report?'), action === 'approve' ? t('Setujui', 'Approve') : t('Tolak', 'Reject'))) return;
      ++sequence;
      saving = reports.inert = true;
      try {
        const result = await api.post(`${hubUrl}/reports/${id}/${action}`);
        if (!disposed) render(result);
      } catch (error) { toast(error.message, 'error'); }
      finally { saving = reports.inert = false; }
    };
    host.querySelector('#basicSettings').onclick = setup;
    host.querySelector('#reloadActivity').onclick = () => location.reload();
    if (desktop) {
      healthHost.innerHTML = healthView(healthSnapshot || {}, desktop, data.hub);
      healthHost.querySelector('#refreshHealth')?.addEventListener('click', () => refresh());
      render(data.hub);
      refresh();
    } else {
      healthHost.innerHTML = healthView(healthSnapshot || {}, desktop, data.hub);
      healthHost.querySelector('#refreshHealth')?.addEventListener('click', () => refresh());
      status.textContent = t('Memuat aktivitas…', 'Loading activity…');
      refresh();
    }
    update = debounce(refresh, 350);
    if (!subscribed) {
      const notify = () => update?.();
      stream('types=thread.created,thread.updated', { 'thread.created': notify, 'thread.updated': notify });
      document.addEventListener('aithread:hub-notice', notify);
      document.addEventListener('visibilitychange', notify);
      subscribed = true;
    }
    document.dispatchEvent(new CustomEvent('aithread:discovery-dashboard', { detail: project.id }));
    refreshDraft();
    document.addEventListener('visibilitychange', refreshDraft);
    const timer = setInterval(() => { refresh(); refreshDraft(); }, 30000);
    return () => {
      disposed = true;
      update = null;
      clearInterval(timer);
      document.removeEventListener('visibilitychange', refreshDraft);
    };
  }
  window.AIThread.basicDashboard = { open };
})();
