(() => {
  'use strict';
  const { api, ui, t, fmt, debounce, myTaskComposer } = window.AIThread;
  const byId = id => document.getElementById(id);
  const root = byId('myTasks');
  const basic = root.dataset.mode === 'basic';
  const captureProjectId = new URLSearchParams(window.location.search).get('projectId');
  const base = '/api/my-tasks';
  const taskUrl = id => `${base}/${encodeURIComponent(id)}`;
  const downloadUrl = (id, attachmentId) => `${taskUrl(id)}/attachments/${encodeURIComponent(attachmentId)}`;
  let workspace;
  const statuses = {
    New: t('Baru', 'New'), InProgress: t('Sedang dikerjakan', 'In progress'),
    Waiting: t('Menunggu', 'Waiting'), Done: t('Selesai', 'Done')
  };
  const analyses = {
    NotRequested: t('Belum dianalisis', 'Not analyzed'), Queued: t('Dalam antrean', 'Queued'),
    Running: t('Sedang menganalisis', 'Analyzing'), Completed: t('Analisis selesai', 'Analysis completed'),
    Unavailable: t('AI tidak tersedia', 'AI unavailable'), Failed: t('Analisis gagal', 'Analysis failed')
  };
  const unclassified = t('Belum dikelompokkan', 'Unclassified');
  const allProjects = t('Semua proyek', 'All projects');
  const repoOnly = t('Hanya repositori', 'Repository only');
  const noProject = t('Tanpa proyek', 'No project');
  const state = task => typeof task.status === 'number' ? Object.keys(statuses)[task.status] : task.status;
  const statusLabel = task => statuses[state(task)];
  const analysisState = task => task.analysisState ?? 'NotRequested';
  const pendingAnalysis = task => ['Queued', 'Running'].includes(analysisState(task));
  const rows = byId('myTaskRows');
  const statusFilter = byId('myTaskStatusFilter');
  const repoFilter = byId('myTaskRepoFilter');
  const projectFilter = byId('myTaskProjectFilter');
  const search = byId('myTaskSearch');
  const detail = byId('myTaskDetail');
  const detailBody = byId('myTaskDetailBody');
  const detailError = byId('myTaskDetailError');
  const previewDialog = byId('myTaskPreview');
  const previewImage = byId('myTaskPreviewImage');
  const previewError = byId('myTaskPreviewError');
  const saved = byId('myTaskSaved');
  let repositories = [], listedTasks = [], catalogRequest = 0, listRequest = 0, countRequest = 0, detailRequest = 0, detailTask, detailOpener, pollTimer;
  let previewDownloadUrl, previewRasterUrl, catalogReady;
  const busy = new Set();
  let captureClassification;

  function el(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text != null) node.textContent = text;
    return node;
  }
  function button(text, fn, style = 'btn-outline-secondary') {
    const control = el('button', `btn btn-sm ${style}`, text);
    control.type = 'button';
    control.onclick = fn;
    return control;
  }
  function link(text, href, className) {
    const anchor = el('a', className, text);
    anchor.href = href;
    return anchor;
  }
  function feedback(node, value) { node.textContent = value; node.hidden = !value; }
  function field(text, control) {
    const wrapper = el('div');
    const label = el('label', 'form-label', text);
    label.htmlFor = control.id;
    wrapper.append(label, control);
    return wrapper;
  }
  function input(tag, id, value = '') {
    const node = el(tag, tag === 'select' ? 'form-select' : 'form-control');
    node.id = id;
    node.value = value;
    return node;
  }
  function options(control, choices, selected = '') {
    control.replaceChildren(...choices.map(([value, label]) => new Option(label, value)));
    control.value = selected;
    if (control.selectedIndex < 0) control.selectedIndex = 0;
  }
  function projectName(project) { return project.subpath && project.subpath !== '.' ? `${project.name} (${project.subpath})` : project.name; }
  function classificationLabels(classification) {
    if (!classification) return [unclassified, ''];
    const repo = repositories.find(item => item.key === classification.repositoryKey);
    const project = repo?.projects.find(item => classification.projectId ? item.id === classification.projectId : item.subpath === classification.projectSubpath);
    const path = project ? projectName(project) : classification.projectSubpath || classification.projectId || '';
    return [repo?.name ?? classification.repositoryKey, path];
  }
  const classificationName = classification => classificationLabels(classification).filter(Boolean).join(' / ');
  function safeUrl(value) {
    if (!value) return null;
    try {
      const url = new URL(value);
      return ['https:', 'http:'].includes(url.protocol) ? url.href : null;
    } catch { return null; }
  }

  function safeDownload(text, url, name, className) {
    const anchor = link(text, url, className);
    anchor.download = name;
    return anchor;
  }
  async function preview(file, taskId) {
    if (previewDialog.open) return;
    const name = file.fileName ?? file.name;
    const download = byId('myTaskPreviewDownload');
    const url = taskId ? downloadUrl(taskId, file.id) : (previewDownloadUrl = URL.createObjectURL(file.slice(0, file.size, 'application/octet-stream')));
    byId('myTaskPreviewHeading').textContent = t(`Pratinjau: ${name}`, `Preview: ${name}`);
    previewImage.alt = name;
    previewImage.hidden = previewError.hidden = true;
    download.href = url;
    download.download = name;
    previewDialog.showModal();
    if (taskId) {
      previewImage.src = `${url}?preview=true`;
    } else {
      const raster = await myTaskComposer.rasterType(file).catch(() => null);
      if (!previewDialog.open || previewDownloadUrl !== url) return;
      if (!raster) { previewError.hidden = false; return; }
      previewRasterUrl = URL.createObjectURL(file.slice(0, file.size, raster));
      previewImage.src = previewRasterUrl;
    }
  }
  previewImage.onload = () => { if (previewDialog.open) previewImage.hidden = false; };
  previewImage.onerror = () => { if (previewDialog.open) previewError.hidden = false; };
  previewDialog.addEventListener('close', () => {
    previewImage.removeAttribute('src');
    byId('myTaskPreviewDownload').removeAttribute('href');
    if (previewDownloadUrl) URL.revokeObjectURL(previewDownloadUrl);
    if (previewRasterUrl) URL.revokeObjectURL(previewRasterUrl);
    previewDownloadUrl = previewRasterUrl = undefined;
  });
  for (const dialog of [detail, previewDialog]) {
    dialog.querySelector('.win-close').onclick = () => dialog.close();
    dialog.addEventListener('close', () => ui.dropdown.close());
  }

  const maximize = detail.querySelector('.win-max');
  function setFullScreen(full) {
    detail.classList.toggle('my-task-fullscreen', full);
    maximize.setAttribute('aria-pressed', String(full));
    maximize.title = full ? t('Keluar dari layar penuh', 'Exit full screen') : t('Layar penuh', 'Full screen');
  }
  maximize.onclick = () => setFullScreen(!detail.classList.contains('my-task-fullscreen'));
  detail.querySelector('.win-bar').ondblclick = event => {
    if (!event.target.closest('.win-controls')) maximize.click();
  };
  detail.addEventListener('cancel', event => {
    if (!detail.classList.contains('my-task-fullscreen')) return;
    event.preventDefault();
    setFullScreen(false);
  });

  function attachmentControl(task, file, text, inline = false) {
    if (!myTaskComposer.imageFile(file.contentType, file.fileName)) return safeDownload(text, downloadUrl(task.id, file.id), file.fileName);
    return button(text, () => preview(file, task.id), inline ? 'btn-link my-task-inline' : 'btn-outline-secondary');
  }
  function messageContent(task) {
    const paragraph = el('p', 'my-task-message mb-0');
    const files = new Map(task.attachments.map(file => [file.slot, file]));
    let cursor = 0;
    for (const match of task.message.matchAll(myTaskComposer.tokenPattern)) {
      const file = files.get(Number(match[1]));
      if (!file) continue;
      const control = attachmentControl(task, file, match[0], true);
      control.setAttribute('aria-label', myTaskComposer.imageFile(file.contentType, file.fileName) ? t(`Pratinjau: ${file.fileName}`, `Preview: ${file.fileName}`) : t(`Unduh: ${file.fileName}`, `Download: ${file.fileName}`));
      paragraph.append(task.message.slice(cursor, match.index), control);
      cursor = match.index + match[0].length;
    }
    paragraph.append(task.message.slice(cursor));
    return paragraph;
  }
  function savedBubble(task) {
    const bubble = el('article', 'my-task-bubble');
    bubble.dataset.taskId = task.id;
    const view = button(t('Lihat detail', 'View details'), event => openDetail(task.id, event.currentTarget), 'btn-link my-task-inline');
    const state = el('div', 'small text-secondary d-flex gap-2 align-items-baseline mt-2');
    state.append(t('Tersimpan', 'Saved'), view);
    bubble.append(task.message ? messageContent(task) : el('p', 'mb-0', task.title), state);
    saved.hidden = false;
    saved.append(bubble);
    saved.scrollTop = saved.scrollHeight;
    refreshList();
    refreshCount();
  }

  async function refreshCount() {
    const request = ++countRequest;
    try {
      const count = fmt.number(await api.get(`${base}/count`));
      if (request === countRequest) byId('myTaskCount').textContent = t(`Tugas terbuka di semua proyek: ${count}`, `Open tasks across all projects: ${count}`);
    } catch {
      if (request === countRequest) byId('myTaskCount').textContent = t('Jumlah tugas belum tersedia.', 'Task count unavailable.');
    }
  }
  function quickStatus(task) {
    const done = state(task) === 'Done';
    return button(done ? t('Buka kembali', 'Reopen') : t('Tandai selesai', 'Mark done'), async event => {
      const control = event.currentTarget;
      const inDetail = detail.contains(control);
      control.disabled = true;
      const updated = await changeStatus(task, done ? 'New' : 'Done', inDetail ? detailError : byId('myTaskListError'));
      control.disabled = false;
      if (updated && inDetail && detail.open && detailTask?.id === task.id) byId('myTaskDetailStatus')?.querySelector('button')?.focus();
      if (updated && !inDetail) refreshList(false, task.id);
    });
  }
  function renderRows(tasks) {
    const fragment = document.createDocumentFragment();
    for (const task of tasks) {
      const title = button(task.title, event => openDetail(task.id, event.currentTarget), 'btn-link my-task-inline my-task-title');
      title.dataset.taskOpen = task.id;
      const row = el(basic ? 'li' : 'tr', basic ? 'list-group-item my-task-basic-row' : '');
      row.dataset.taskId = task.id;
      if (basic) {
        const description = el('div');
        description.append(title, el('div', 'small text-secondary', `${statusLabel(task)} · ${classificationName(task.classification)}`));
        row.append(description, quickStatus(task));
      } else {
        const name = el('td');
        name.append(title);
        const [repository, project] = classificationLabels(task.classification);
        row.append(name, el('td', '', statusLabel(task)), el('td', '', repository), el('td', '', project || '—'), el('td', '', fmt.dateTime(task.updatedAtUtc)));
      }
      fragment.append(row);
    }
    rows.replaceChildren(fragment);
  }
  const table = ui.dataTable({ body: rows, footer: 'myTaskPager', render: renderRows });
  options(statusFilter, [['', t('Semua status', 'All statuses')], ...Object.entries(statuses)]);
  function projectFilters() {
    const value = repoFilter.value;
    const repos = value.startsWith('repo:') ? repositories.filter(repo => repo.key === value.slice(5)) : repositories;
    const choices = repos.flatMap(repo => repo.projects.map(project => [project.id, value ? projectName(project) : `${repo.name} / ${projectName(project)}`]));
    options(projectFilter, [['', allProjects], ['repository-only', repoOnly], ...choices], projectFilter.value);
    projectFilter.disabled = value === 'unclassified';
    if (projectFilter.disabled) projectFilter.value = '';
  }
  function repositoryFilters() {
    options(repoFilter, [['', t('Semua repositori', 'All repositories')], ['unclassified', unclassified], ...repositories.map(repo => [`repo:${repo.key}`, repo.name])], repoFilter.value);
    projectFilters();
  }
  async function loadCatalog() {
    const request = ++catalogRequest;
    try {
      const data = await api.get(`${base}/catalog`);
      if (request !== catalogRequest) return;
      repositories = data.repositories;
      if (captureProjectId) {
        const repo = repositories.find(item => item.projects.some(project => project.id === captureProjectId));
        const project = repo?.projects.find(item => item.id === captureProjectId);
        captureClassification = project ? { repositoryKey: repo.key, projectId: project.id, projectSubpath: project.subpath || null } : undefined;
        const name = project ? projectName(project) : '';
        feedback(byId('myTaskCaptureProject'), name ? t(`Catatan baru dikelompokkan ke ${name}.`, `New notes are filed under ${name}.`) : t('Proyek tidak ditemukan; catatan tetap dapat disimpan tanpa pengelompokan.', 'The project was not found; notes can still be saved unclassified.'));
      }
      const oldRepo = repoFilter?.value;
      const oldProject = projectFilter?.value;
      if (!basic) repositoryFilters();
      feedback(byId('myTaskCatalogError'), '');
      if (oldRepo !== repoFilter?.value || oldProject !== projectFilter?.value) refreshList(true);
      else table.set(listedTasks);
    } catch {
      if (request !== catalogRequest) return;
      if (!basic) feedback(byId('myTaskCatalogError'), t('Daftar repositori dan proyek tidak tersedia. Anda tetap dapat mencatat tugas.', 'Repository and project catalog unavailable. You can still capture tasks.'));
      if (captureProjectId && !captureClassification) feedback(byId('myTaskCaptureProject'), t('Proyek belum tersedia; catatan tetap dapat disimpan tanpa pengelompokan.', 'Project unavailable; notes can still be saved unclassified.'));
    }
  }
  async function refreshList(reset = false, focusId) {
    const request = ++listRequest;
    const params = new URLSearchParams();
    if (search?.value.trim()) params.set('search', search.value.trim());
    if (statusFilter.value) params.set('status', statusFilter.value);
    if (repoFilter?.value === 'unclassified') params.set('unclassifiedOnly', 'true');
    else if (repoFilter?.value) params.set('repositoryKey', repoFilter.value.slice(5));
    if (projectFilter?.value === 'repository-only') params.set('repositoryOnly', 'true');
    else if (projectFilter?.value) params.set('projectId', projectFilter.value);
    const error = byId('myTaskListError');
    const info = byId('myTaskListState');
    try {
      const query = params.toString();
      const tasks = await api.get(query ? `${base}?${query}` : base);
      if (request !== listRequest) return;
      listedTasks = tasks;
      table.set(tasks, reset);
      feedback(error, '');
      feedback(info, tasks.length ? '' : t('Tidak ada tugas yang cocok.', 'No matching tasks.'));
      if (focusId && document.activeElement === document.body) focusRow(focusId);
    } catch (failure) {
      if (request === listRequest) {
        feedback(error, failure.message);
        feedback(info, '');
      }
    }
  }
  function focusRow(id) {
    const row = [...rows.querySelectorAll('[data-task-open]')].find(node => node.dataset.taskOpen === id);
    (row ?? byId('myTaskListHeading')).focus();
  }
  function reload() {
    refreshCount();
    refreshList();
    catalogReady = loadCatalog();
  }
  statusFilter.onchange = () => refreshList(true);
  if (!basic) {
    repositoryFilters();
    search.addEventListener('input', debounce(() => refreshList(true), 250));
    repoFilter.onchange = () => { projectFilters(); refreshList(true); };
    projectFilter.onchange = () => refreshList(true);
  }
  byId('myTaskRefresh').onclick = reload;
  async function syncTaskStatus() {
    refreshList();
    refreshCount();
    const previous = detailTask;
    if (!previous?.autoStatus || busy.has(previous.id)) return;
    try {
      const task = await api.get(taskUrl(previous.id));
      if (detailTask !== previous || busy.has(previous.id)) return;
      if (task.threadId !== previous.threadId) return openDetail(task.id, detailOpener);
      if (setCurrent(task)) renderStatus(task);
    } catch (error) {
      if (detailTask === previous) feedback(detailError, error.message);
    }
  }
  const batchStatus = debounce(syncTaskStatus, 200);
  const feed = window.AIThread.stream('types=mytask.status', { 'mytask.status': batchStatus });
  let disconnected = false;
  feed.onerror = () => { disconnected = true; };
  feed.onopen = () => {
    if (disconnected) batchStatus();
    disconnected = false;
  };
  window.addEventListener('pageshow', event => { if (event.persisted) { reload(); workspace?.refresh(); } });

  async function update(task, request, error = detailError) {
    if (busy.has(task.id)) return;
    busy.add(task.id);
    feedback(error, '');
    try { return await request(); }
    catch (failure) {
      if (error !== detailError || (detail.open && detailTask?.id === task.id)) feedback(error, failure.message);
      return undefined;
    } finally { busy.delete(task.id); }
  }
  function setCurrent(task) {
    if (!detail.open || detailTask?.id !== task.id) return false;
    detailTask = task;
    byId('myTaskDetailHeading').textContent = task.title;
    return true;
  }
  async function changeStatus(task, status, error) {
    const updated = await update(task, () => api('PATCH', `${taskUrl(task.id)}/status`, { status }), error);
    if (!updated) return;
    if (setCurrent(updated)) renderStatus(updated);
    if (error === detailError) refreshList();
    refreshCount();
    return updated;
  }
  function renderStatus(task) {
    const section = byId('myTaskDetailStatus');
    section.replaceChildren();
    if (basic) {
      section.append(el('span', 'text-secondary', statusLabel(task)), quickStatus(task));
      return;
    }
    const status = input('select', 'myTaskDetailStatusSelect');
    status.setAttribute('aria-label', t('Status tugas', 'Task status'));
    const autoLabel = task.autoStatus ? t(`Otomatis · ${statusLabel(task)}`, `Automatic · ${statusLabel(task)}`)
      : t('Otomatis mengikuti thread', 'Follow thread automatically');
    const value = task.autoStatus ? 'Auto' : state(task);
    options(status, [['Auto', autoLabel], ...Object.entries(statuses)], value);
    status.onchange = async () => {
      status.disabled = true;
      const updated = status.value === 'Auto'
        ? await update(task, () => api('PATCH', `${taskUrl(task.id)}/metadata`, { autoStatus: { value: true } }))
        : await changeStatus(task, status.value, detailError);
      if (!updated) { status.disabled = false; status.value = value; return; }
      if (updated.autoStatus && setCurrent(updated)) { renderStatus(updated); batchStatus(); }
      if (detailTask?.id === task.id) byId('myTaskDetailStatusSelect')?.focus({ preventScroll: true });
    };
    section.append(status, el('span', 'small text-body-secondary', classificationName(task.classification)));
  }

  async function openDetail(id, opener) {
    const request = ++detailRequest;
    workspace?.dispose();
    workspace = undefined;
    detailTask = undefined;
    detailOpener = opener;
    feedback(detailError, '');
    byId('myTaskDetailHeading').textContent = t('Detail tugas', 'Task details');
    detailBody.replaceChildren(el('p', 'text-secondary mb-0', t('Memuat tugas…', 'Loading task…')));
    detailBody.lastElementChild.setAttribute('role', 'status');
    if (!detail.open) detail.showModal();
    byId('myTaskDetailHeading').focus();
    try {
      const [task] = await Promise.all([api.get(taskUrl(id)), catalogReady]);
      if (request !== detailRequest || !detail.open) return;
      detailTask = task;
      renderDetail(task);
    } catch (failure) {
      if (request !== detailRequest || !detail.open) return;
      detailBody.replaceChildren();
      feedback(detailError, failure.message);
    }
  }
  detail.addEventListener('close', () => {
    const id = detailTask?.id;
    detailRequest++;
    workspace?.dispose();
    workspace = undefined;
    setFullScreen(false);
    detailTask = undefined;
    clearTimeout(pollTimer);
    detailBody.replaceChildren();
    if (detailOpener?.isConnected) detailOpener.focus();
    else if (id) focusRow(id);
    detailOpener = undefined;
  });
  function renderDetail(task) {
    byId('myTaskDetailHeading').textContent = task.title;
    const note = el('section');
    const status = el('div', 'my-task-actions mb-3');
    status.id = 'myTaskDetailStatus';
    note.append(status);
    if (basic) note.append(el('p', 'small text-secondary', classificationName(task.classification)));
    const original = el('div', 'my-task-bubble ms-auto');
    original.append(el('h3', 'fs-6', t('Catatan asli', 'Original note')), messageContent(task));
    note.append(original);
    if (task.attachments.length) {
      const files = el('ul', 'my-task-files list-unstyled');
      for (const attachment of task.attachments) {
        const item = el('li', 'my-task-actions');
        const name = `${attachment.slot}. ${attachment.fileName}`;
        const download = safeDownload(t('Unduh', 'Download'), downloadUrl(task.id, attachment.id), attachment.fileName, 'btn btn-sm btn-outline-secondary');
        download.setAttribute('aria-label', t(`Unduh: ${attachment.fileName}`, `Download: ${attachment.fileName}`));
        item.append(el('span', '', name), download);
        if (myTaskComposer.imageFile(attachment.contentType, attachment.fileName)) {
          const show = button(t('Pratinjau', 'Preview'), () => preview(attachment, task.id));
          show.setAttribute('aria-label', t(`Pratinjau: ${attachment.fileName}`, `Preview: ${attachment.fileName}`));
          item.append(show);
        }
        files.append(item);
      }
      note.append(files);
    }
    note.append(link(t('Ekspor tugas (ZIP)', 'Export task (ZIP)'), `${taskUrl(task.id)}/export`, 'btn btn-sm btn-outline-secondary mt-3'));
    note.lastElementChild.download = '';
    detailBody.replaceChildren(note);
    renderStatus(task);
    if (basic) return;
    const analysis = el('details', 'my-3');
    analysis.id = 'myTaskAnalysisPanel';
    analysis.open = !task.threadId;
    analysis.append(el('summary', 'fw-semibold', t('Analisis catatan', 'Note analysis')), analysisSection());
    detailBody.append(metadataSection(task), analysis, workSection());
    renderAnalysis(task);
    renderWork(task);
    scheduleAnalysis(task);
  }

  function metadataSection(task) {
    const section = el('details', 'my-3');
    section.id = 'myTaskMetadata';
    section.append(el('summary', 'fw-semibold', t('Informasi tugas', 'Task information')));
    const form = el('form');
    const title = input('input', 'myTaskTitle', task.title);
    title.maxLength = 160;
    const notes = input('textarea', 'myTaskNotes', task.followUpNotes ?? '');
    notes.rows = 3;
    const source = input('input', 'myTaskSource', task.sourceUrl ?? '');
    source.type = 'url';
    const repo = input('select', 'myTaskRepository');
    const project = input('select', 'myTaskProject');
    const stored = task.classification;
    const repos = [['', unclassified], ...repositories.map(item => [item.key, item.name])];
    if (stored && !repositories.some(item => item.key === stored.repositoryKey)) repos.push([stored.repositoryKey, stored.repositoryKey]);
    options(repo, repos, stored?.repositoryKey);
    let choices = new Map();
    const currentKey = stored?.projectId || stored?.projectSubpath;
    function chooseProjects(selected) {
      choices = new Map((repositories.find(item => item.key === repo.value)?.projects ?? []).map(item => [item.id, item]));
      if (stored?.repositoryKey === repo.value && currentKey && !choices.has(currentKey)) {
        choices.set(currentKey, { id: stored.projectId, subpath: stored.projectSubpath, name: stored.projectSubpath || stored.projectId });
      }
      options(project, [['', noProject], ...[...choices].map(([key, item]) => [key, projectName(item)])], selected);
      project.disabled = !repo.value;
    }
    chooseProjects(currentKey);
    repo.onchange = () => chooseProjects('');
    const fields = el('div', 'my-task-fields mb-3');
    fields.append(field(t('Judul', 'Title'), title), field(t('URL sumber', 'Source URL'), source), field(t('Repositori', 'Repository'), repo), field(t('Proyek', 'Project'), project));
    const actions = el('div', 'my-task-actions mt-3');
    const save = el('button', 'btn btn-sm btn-primary', t('Simpan informasi', 'Save information'));
    save.id = 'myTaskSaveMetadata';
    save.type = 'submit';
    actions.append(save);
    const url = safeUrl(task.sourceUrl);
    if (url) {
      const open = link(t('Buka sumber', 'Open source'), url, 'btn btn-sm btn-outline-secondary');
      open.target = '_blank';
      open.rel = 'noopener noreferrer';
      actions.append(open);
    }
    form.append(fields, field(t('Catatan tindak lanjut', 'Follow-up notes'), notes), actions);
    form.onsubmit = async event => {
      event.preventDefault();
      const patch = {};
      if (title.value !== task.title) patch.title = { value: title.value.trim() || null };
      if (notes.value !== (task.followUpNotes ?? '')) patch.followUpNotes = { value: notes.value.trim() ? notes.value : null };
      if (source.value !== (task.sourceUrl ?? '')) patch.sourceUrl = { value: source.value.trim() || null };
      if (repo.value !== (stored?.repositoryKey ?? '') || project.value !== (currentKey ?? '')) {
        const selected = choices.get(project.value);
        patch.classification = { value: repo.value ? { repositoryKey: repo.value, projectSubpath: selected?.subpath ?? null, projectId: selected?.id ?? null } : null };
      }
      if (!Object.keys(patch).length) return;
      form.inert = true;
      const updated = await patchMetadata(task, patch);
      form.inert = false;
      if (updated && detailTask?.id === task.id) {
        byId('myTaskMetadata').open = true;
        byId('myTaskSaveMetadata').focus({ preventScroll: true });
      }
    };
    section.append(form);
    return section;
  }
  async function patchMetadata(task, patch, fromSuggestion = false) {
    const updated = await update(task, () => api('PATCH', `${taskUrl(task.id)}/metadata`, patch));
    if (!updated) return;
    if (setCurrent(updated)) {
      if (fromSuggestion) {
        // Keep unrelated, unsaved fields intact when applying a proposal.
        const old = byId('myTaskMetadata');
        const draft = Object.fromEntries(['myTaskTitle', 'myTaskNotes', 'myTaskSource', 'myTaskRepository', 'myTaskProject'].map(id => [id, byId(id).value]));
        old.replaceWith(metadataSection(updated));
        for (const id of ['myTaskNotes', 'myTaskSource']) byId(id).value = draft[id];
        if (!patch.title) byId('myTaskTitle').value = draft.myTaskTitle;
        if (!patch.classification) {
          const repository = byId('myTaskRepository');
          repository.value = draft.myTaskRepository;
          repository.onchange();
          byId('myTaskProject').value = draft.myTaskProject;
        }
      } else byId('myTaskMetadata').replaceWith(metadataSection(updated));
      renderAnalysis(updated);
      renderStatus(updated);
      if (!updated.threadId || updated.threadId !== task.threadId) renderWork(updated);
      scheduleAnalysis(updated);
    }
    refreshList();
    return updated;
  }

  function analysisSection() {
    const section = el('section');
    section.id = 'myTaskAnalysis';
    return section;
  }
  function renderAnalysis(task) {
    const section = byId('myTaskAnalysis');
    const selected = new Set([...section.querySelectorAll('input:checked')].map(input => input.value));
    const status = el('p', 'small text-secondary mb-2', analyses[analysisState(task)]);
    status.id = 'myTaskAnalysisState';
    status.setAttribute('role', 'status');
    section.replaceChildren(el('h3', 'fs-6', t('Analisis AI', 'AI analysis')), status);
    if (task.suggestions) {
      const suggestions = el('div', 'mb-3');
      suggestions.append(el('h4', 'fs-6', t('Saran, bukan perubahan tersimpan', 'Suggestions, not saved changes')));
      const { title, classification, dueDate, followUpNotes } = task.suggestions;
      const proposal = (label, value, fieldName, changedValue, applied) => {
        const row = el('p', 'mb-2');
        row.append(`${label}: ${value}`);
        if (fieldName && !applied) {
          const apply = button(t('Terapkan', 'Apply'), async () => {
            apply.disabled = true;
            const updated = await patchMetadata(task, { [fieldName]: { value: changedValue } }, true);
            apply.disabled = false;
            if (updated && detail.open) byId('myTaskSaveMetadata')?.focus();
          });
          apply.id = fieldName === 'title' ? 'myTaskApplyTitle' : 'myTaskApplyClassification';
          apply.classList.add('ms-2');
          apply.setAttribute('aria-label', t(`Terapkan saran ${label.toLowerCase()}`, `Apply suggested ${label.toLowerCase()}`));
          row.append(apply);
        }
        suggestions.append(row);
      };
      if (title) proposal(t('Judul', 'Title'), title, 'title', title, title === task.title);
      if (classification) {
        const current = task.classification;
        const applied = classification.repositoryKey === current?.repositoryKey && (classification.projectId ?? null) === (current?.projectId ?? null) && (classification.projectSubpath ?? null) === (current?.projectSubpath ?? null);
        proposal(t('Pengelompokan', 'Classification'), classificationName(classification), 'classification', classification, applied);
      }
      if (dueDate) proposal(t('Usulan tenggat', 'Proposed due date'), dueDate);
      if (followUpNotes) proposal(t('Catatan tindak lanjut', 'Follow-up notes'), followUpNotes);
      section.append(suggestions);
    }
    const form = el('form');
    form.id = 'myTaskAnalyzeForm';
    if (task.attachments.length && !pendingAnalysis(task)) {
      const attachments = el('fieldset', 'mb-2');
      attachments.append(el('legend', 'fs-6 mb-1', t('Sertakan lampiran dalam analisis ini (opsional)', 'Include attachments in this analysis (optional)')));
      attachments.append(el('p', 'form-text mt-0', t('Lampiran yang dipilih dikirim ke AI. Tutupi informasi sensitif dalam gambar terlebih dahulu; AIT tidak dapat menyamarkan isi gambar. Format: PNG, JPEG, GIF atau WebP hingga 6 MiB, serta TXT, LOG, MD, CSV atau JSON UTF-8 hingga 32 KiB.', 'Selected attachments are sent to AI. Cover sensitive information in images first; AIT cannot redact image contents. Supported: PNG, JPEG, GIF or WebP up to 6 MiB, and UTF-8 TXT, LOG, MD, CSV or JSON up to 32 KiB.')));
      for (const file of task.attachments) {
        const label = el('label', 'form-check');
        const check = el('input', 'form-check-input');
        check.type = 'checkbox';
        check.autocomplete = 'off';
        check.name = 'attachmentIds';
        check.value = file.id;
        const canAnalyze = (file.contentType && myTaskComposer.imageFile(file.contentType) && file.sizeBytes <= 6 * 1024 * 1024)
          || (/\.(?:txt|log|md|csv|json)$/i.test(file.fileName) && file.sizeBytes > 0 && file.sizeBytes <= 32 * 1024);
        check.disabled = !canAnalyze;
        check.checked = canAnalyze && selected.has(file.id);
        label.append(check, el('span', 'form-check-label', canAnalyze ? file.fileName : `${file.fileName} · ${t('Tidak didukung untuk analisis', 'Not supported for analysis')}`));
        attachments.append(label);
      }
      form.append(attachments);
    }
    const notes = byId('myTaskNotes');
    const savedNotes = task.followUpNotes ?? '';
    const includeFollowUpNotes = !!savedNotes.trim();
    const hint = el('p', 'form-text mt-0');
    hint.id = 'myTaskAnalyzeHint';
    const run = el('button', 'btn btn-sm btn-outline-primary');
    run.id = 'myTaskAnalyze';
    run.type = 'submit';
    run.setAttribute('aria-describedby', hint.id);
    let submitting = false;
    function syncAnalysisAction() {
      const dirty = notes.value !== savedNotes;
      run.textContent = notes.value.trim()
        ? t('Analisis ulang dengan catatan tambahan', 'Reanalyze with follow-up notes')
        : t('Analisis catatan', 'Analyze note');
      feedback(hint, dirty
        ? t('Simpan perubahan Catatan tindak lanjut sebelum menganalisis.', 'Save changes to Follow-up notes before analyzing.')
        : includeFollowUpNotes
          ? t('Catatan asli dan Catatan tindak lanjut tersimpan dikirim ke AI setelah penyamaran rahasia. Tidak ada thread baru.', 'The original note and saved follow-up notes are sent to AI after secret redaction. No new thread is created.')
          : '');
      run.disabled = dirty || submitting || pendingAnalysis(task);
    }
    notes.oninput = syncAnalysisAction;
    syncAnalysisAction();
    form.append(hint, run);
    form.onsubmit = async event => {
      event.preventDefault();
      if (run.disabled) return;
      submitting = true;
      syncAnalysisAction();
      const attachmentIds = [...form.querySelectorAll('input:checked')].map(input => input.value);
      const updated = await update(task, () => api.post(`${taskUrl(task.id)}/analyze`, { attachmentIds, includeFollowUpNotes }));
      submitting = false;
      syncAnalysisAction();
      if (!updated || !setCurrent(updated)) return;
      form.reset();
      renderAnalysis(updated);
      byId('myTaskAnalysisState').tabIndex = -1;
      byId('myTaskAnalysisState').focus();
      scheduleAnalysis(updated);
    };
    section.append(form);
  }
  function scheduleAnalysis(task) {
    clearTimeout(pollTimer);
    if (!pendingAnalysis(task)) return;
    const request = detailRequest;
    pollTimer = setTimeout(async () => {
      if (!detail.open || request !== detailRequest) return;
      const previous = detailTask;
      if (busy.has(task.id)) return scheduleAnalysis(previous);
      let updated;
      try { updated = await api.get(taskUrl(task.id)); }
      catch (failure) {
        if (detail.open && request === detailRequest) feedback(detailError, failure.message);
        return;
      }
      if (request !== detailRequest) return;
      if (detailTask !== previous) return scheduleAnalysis(detailTask);
      if (!setCurrent(updated)) return;
      if (analysisState(previous) !== analysisState(updated)) {
        const restoreStatus = document.activeElement === byId('myTaskAnalysisState');
        renderAnalysis(updated);
        if (restoreStatus) {
          const status = byId('myTaskAnalysisState');
          status.tabIndex = -1;
          status.focus({ preventScroll: true });
        }
      }
      scheduleAnalysis(updated);
    }, 1600);
  }

  function workSection() {
    const section = el('section');
    section.id = 'myTaskWork';
    return section;
  }
  function renderWork(task) {
    const section = byId('myTaskWork');
    workspace?.dispose();
    workspace = undefined;
    section.replaceChildren(el('h3', 'fs-6', task.threadId ? t('Percakapan', 'Conversation') : t('Kerjakan dengan AIT', 'Work with AIT')));
    if (task.threadId) {
      workspace = window.AIThread.myTaskWorkspace.mount({ section, task, detail, preview, button, el, link,
        submit: async body => {
          if (detailTask?.threadId !== task.threadId) return false;
          const next = await update(task, () => api.post(`${taskUrl(task.id)}/work/continue`, body));
          if (!next) { detailError.scrollIntoView({ block: 'nearest' }); return false; }
          showThread(task, next);
          return true;
        }
      });
      return;
    }
    const projects = new Map(repositories.flatMap(repo => repo.projects.map(project => [project.id, `${repo.name} / ${projectName(project)}`])));
    if (!projects.size) {
      section.append(el('p', 'form-text mb-0', t('Daftarkan proyek untuk mengerjakan tugas dengan AIT.', 'Register a project to work on this task with AIT.')));
      return;
    }
    const target = input('select', 'myTaskWorkProject');
    options(target, [['', t('Pilih proyek', 'Choose project')], ...projects], task.classification?.projectId);
    const hasNote = !!task.message.trim();
    const work = button(t('Kerjakan dengan AIT', 'Work with AIT'), async () => {
      const projectId = target.value;
      const selected = projects.get(projectId);
      if (!selected) return;
      work.disabled = true;
      const confirmed = await ui.confirmAction(t(
        `Proyek: ${selected}\n\nHanya catatan asli di bawah ini yang dikirim. Lampiran, judul, URL, dan catatan tindak lanjut tidak dikirim.\n\n${task.message}`,
        `Project: ${selected}\n\nOnly the original note below is sent. Attachments, title, URL and follow-up notes are not sent.\n\n${task.message}`
      ), t('Mulai thread', 'Start thread'));
      if (confirmed && detail.open && detailTask?.id === task.id) {
        const threadId = await update(task, () => api.post(`${taskUrl(task.id)}/work`, { projectId }));
        if (threadId) showThread(task, threadId);
      }
      syncWork();
    }, 'btn-outline-primary');
    const syncWork = () => { work.disabled = !hasNote || !target.value; };
    work.id = 'myTaskStartWork';
    syncWork();
    target.onchange = syncWork;
    const fields = el('div', 'mb-2');
    fields.append(field(t('Proyek tujuan', 'Target project'), target));
    section.append(fields, work);
    if (!hasNote) section.append(el('p', 'form-text mb-0', t('Tugas ini tidak memiliki teks catatan untuk dikirim.', 'This task has no note text to send.')));
  }

  function showThread(task, threadId) {
    refreshList();
    if (detailTask?.id !== task.id || detailTask.threadId !== task.threadId) return;
    const previous = detailTask.previousThreadIds ?? [];
    const updated = { ...detailTask, threadId, previousThreadIds: task.threadId ? [...previous, task.threadId] : previous };
    if (!setCurrent(updated)) return;
    byId('myTaskAnalysisPanel').open = false;
    renderWork(updated);
    if (updated.autoStatus) batchStatus();
  }

  async function settings() {
    const automatic = byId('myTaskAutomatic');
    const status = byId('myTaskSettingsFeedback');
    try {
      const current = await api.get(`${base}/settings`);
      automatic.checked = current.automatic;
      automatic.disabled = false;
    } catch (failure) { feedback(status, failure.message); }
    automatic.onchange = async () => {
      const value = automatic.checked;
      automatic.disabled = true;
      try {
        const current = await api.put(`${base}/settings`, { automatic: value });
        automatic.checked = current.automatic;
        feedback(status, t('Pengaturan tersimpan.', 'Settings saved.'));
      } catch (failure) {
        automatic.checked = !value;
        feedback(status, failure.message);
      } finally { automatic.disabled = false; }
    };
  }
  if (!basic) settings();
  myTaskComposer.init(savedBubble, preview, () => captureClassification);
  if (window.location.hash === '#myTaskMessage') byId('myTaskMessage').focus();
  feedback(byId('myTaskListState'), t('Memuat tugas…', 'Loading tasks…'));
  reload();
  const initialTaskId = new URLSearchParams(window.location.search).get('taskId');
  if (initialTaskId && /^[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}$/i.test(initialTaskId)) openDetail(initialTaskId);
})();
