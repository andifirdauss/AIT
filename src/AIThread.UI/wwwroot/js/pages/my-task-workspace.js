(() => {
  'use strict';
  const { api, ui, fmt, t, isActiveStatus, toDate, myTaskResponse } = window.AIThread;
  const states = ['Pending', 'Planning', 'Executing', 'Wrapping', 'Completed', 'Failed', 'Cancelled', 'Verifying', 'AwaitingInput', 'RolledBack', 'Testing'];
  const statusOf = detail => states[detail.summary.status] ?? detail.summary.status;
  const finished = status => ['Completed', 'Failed', 'Cancelled'].includes(status);
  const stages = [
    ['Planning', 'Planner'], ['Executing', 'Executor'], ['Verifying', t('Verifikasi', 'Verification')],
    ['Testing', t('Pengujian', 'Testing')], ['Wrapping', t('Ringkasan', 'Summary')]
  ];
  const captions = {
    Pending: t('Dalam antrean', 'Queued'), Planning: t('Menyusun rencana', 'Planning'),
    Executing: t('Menjalankan tugas', 'Executing tasks'), Verifying: t('Memeriksa perubahan', 'Checking changes'),
    Testing: t('Menguji hasil', 'Testing changes'), Wrapping: t('Menyusun ringkasan', 'Summarizing'),
    AwaitingInput: t('Menunggu jawaban', 'Awaiting input'), Completed: t('Pekerjaan selesai', 'Work completed'),
    Failed: t('Pekerjaan gagal', 'Work failed'), Cancelled: t('Pekerjaan dibatalkan', 'Work cancelled'),
    RolledBack: t('Perubahan dibatalkan', 'Changes rolled back')
  };
  const endpoint = id => `/api/threads/${encodeURIComponent(id)}`;

  function canRetry(result) {
    if (!result.planJson) return false;
    const succeeded = new Set(result.tasks.filter(row => row.status === 'Succeeded').map(row => row.taskKey.toLowerCase()));
    try { return JSON.parse(result.planJson).tasks?.some(row => !succeeded.has(String(row.id).toLowerCase())); }
    catch { return false; }
  }

  function mount({ section, task, detail, preview, button, el, link, submit }) {
    const id = task.threadId;
    const url = endpoint(id);
    const history = el('div', 'my-task-history');
    history.setAttribute('role', 'log');
    const actions = el('div', 'my-task-actions');
    const interaction = el('div');
    const composer = el('div', 'my-task-reply');
    const error = el('p', 'text-danger mb-0');
    error.setAttribute('role', 'alert');
    error.hidden = composer.hidden = true;
    section.append(history, interaction, actions, error, composer);
    let disposed = false, loading = false, again = false, acting = false, initialized = false;
    let timer, clock, last, rendered, shownToken, answeredToken, loadFailed = false, scheduled = false;
    const lifetime = new AbortController();
    const current = () => !disposed && section.isConnected;
    const scrollToLatest = () => {
      if (!current()) return;
      const pending = composer.querySelector('#myTaskWorkPending:not([hidden])');
      const target = error.hidden ? pending ?? interaction.firstElementChild ?? history.lastElementChild?.lastElementChild : error;
      if (!target) return;
      const top = detail.firstElementChild.getBoundingClientRect().bottom + 12;
      const bottom = detail.getBoundingClientRect().bottom - 12;
      const bounds = target.getBoundingClientRect();
      const end = section.getBoundingClientRect().bottom;
      if (bounds.top < top || end > bottom) detail.scrollTop += Math.min(bounds.top - top, end - bottom);
    };
    function showError(message) {
      error.textContent = message || '';
      error.hidden = !message;
    }
    function progress(bubble, result, status) {
      const { summary, tasks } = result;
      const steps = el('ol', 'my-task-stages');
      steps.setAttribute('aria-label', t('Tahap pekerjaan', 'Work stages'));
      const seen = [result.planningMs != null, tasks.length > 0, result.verificationMs != null, result.testingMs != null, result.wrappingMs != null];
      stages.forEach(([stage, name], index) => {
        const step = el('li', '', name);
        if (stage === status) step.setAttribute('aria-current', 'step');
        else if (seen[index]) step.className = 'visited';
        steps.append(step);
      });
      const running = tasks.filter(row => row.status === 'Running');
      const counts = [];
      if (tasks.length) counts.push(t(`${summary.tasksSucceeded}/${tasks.length} tugas berhasil`, `${summary.tasksSucceeded}/${tasks.length} tasks succeeded`));
      if (summary.tasksFailed) counts.push(t(`${summary.tasksFailed} gagal`, `${summary.tasksFailed} failed`));
      if (status === 'Verifying' && result.reviewerModel) counts.push(`Reviewer · ${result.reviewerModel}`);
      bubble.append(steps);
      if (counts.length) bubble.append(el('p', 'small mb-1', counts.join(' · ')));
      for (const row of running) bubble.append(el('div', 'small', `${row.taskKey} · ${row.title}`));
    }
    function turn(thread, result, followUp, waiting) {
      const row = el('article', 'my-task-turn');
      if (followUp && result?.summary.prompt) row.append(el('div', 'my-task-bubble my-task-message ms-auto', result.summary.prompt));
      const bubble = el('div', 'my-task-bubble my-task-assistant');
      const header = el('div', 'my-task-actions mb-2');
      const status = result && statusOf(result);
      const active = isActiveStatus(status);
      header.append(el('strong', '', 'AIT'));
      if (active) {
        const dots = el('span', 'my-task-loading');
        dots.setAttribute('aria-hidden', 'true');
        dots.append(el('span'), el('span'), el('span'));
        header.append(dots);
      }
      const caption = waiting?.approval ? t('Menunggu izin', 'Awaiting permission') : captions[status];
      header.append(el('span', 'small text-body-secondary', caption ?? t('Status tidak tersedia', 'Status unavailable')));
      if (active && result.summary.createdAt) {
        const elapsed = el('span', 'small text-body-secondary ms-auto my-task-elapsed');
        elapsed.dataset.started = result.summary.createdAt;
        elapsed.setAttribute('aria-live', 'off');
        header.append(elapsed);
      } else if (result?.summary.totalMs != null) header.append(el('span', 'small ms-auto text-body-secondary', fmt.ms(result.summary.totalMs)));
      bubble.append(header);
      if (active) progress(bubble, result, status);
      if (result && !(status === 'AwaitingInput' && waiting)) myTaskResponse.render(bubble, thread, result);
      bubble.append(link(t('Lihat Hasil', 'View Results'), `/Thread/Detail/${encodeURIComponent(thread)}`, 'btn btn-sm btn-outline-primary mt-2'));
      row.append(bubble);
      return row;
    }
    function tick() {
      const elapsed = last?.querySelector('.my-task-elapsed');
      if (!elapsed) return;
      const seconds = Math.max(0, Math.floor((Date.now() - toDate(elapsed.dataset.started)) / 1000));
      elapsed.textContent = `${String(Math.floor(seconds / 60)).padStart(2, '0')}:${String(seconds % 60).padStart(2, '0')}`;
    }
    function setBusy(value) {
      acting = value;
      actions.inert = interaction.inert = composer.inert = value;
    }
    async function act(path, body, prompt, label, danger = false) {
      if (acting || !current()) return;
      setBusy(true);
      showError('');
      try {
        if (prompt && !await ui.confirmAction(prompt, label, danger)) return;
        if (!current()) return;
        await api.post(`${url}/${path}`, body);
        if (body?.token) {
          answeredToken = body.token;
          interaction.replaceChildren(el('p', 'small mb-0', t('Jawaban terkirim.', 'Answer sent.')));
        }
        actions.replaceChildren();
        composer.hidden = true;
      } catch (failure) {
        showError(failure.message);
      } finally {
        setBusy(false);
        refresh();
      }
    }
    function permission(card, { approval, token }) {
      const buttons = el('div', 'my-task-actions');
      const overlap = approval.items.some(item => item.kind === 'TeamOverlap');
      const kinds = {
        Command: t('Jalankan perintah', 'Run command'), Host: t('Akses host luar', 'Access external host'),
        WriteOutside: t('Ubah file di luar proyek', 'Edit files outside the project'),
        Commit: 'Commit', Push: 'Push', Branch: t('Buat branch', 'Create branch'), PullRequest: t('Buka pull request', 'Open pull request'),
        DatabaseWrite: t('Ubah data database', 'Change database rows'), TeamOverlap: t('Benturan dengan tim', 'Team overlap')
      };
      card.append(el('h4', 'fs-6', t('AIT meminta izin', 'AIT requests permission')),
        el('p', 'my-task-message small', approval.reason));
      const list = el('ul', 'small ps-3');
      for (const item of approval.items) {
        const li = el('li', 'my-task-message');
        li.append(`${kinds[item.kind] ?? item.kind}: `, el('code', '', item.target));
        if (item.detail) li.append(` — ${item.detail}`);
        list.append(li);
      }
      card.append(list);
      function choice(decision, text, persistent = false) {
        const prompt = persistent ? t(`Izin ini akan berlaku juga untuk permintaan berikutnya di proyek ini.\n\n${text}`, `This permission also applies to future requests in this project.\n\n${text}`) : null;
        const control = button(text, () => act('interaction', { token, decision }, prompt, text, persistent),
          decision === 'Deny' ? 'btn-outline-danger' : decision === 'Once' ? 'btn-primary' : 'btn-outline-secondary');
        control.dataset.approval = decision;
        buttons.append(control);
      }
      if (approval.allowRehearse) choice('Rehearse', t('Latihan lokal dulu', 'Rehearse locally first'));
      if (overlap) choice('WaitForTeam', t('Tunggu tim (maks. 2 menit)', 'Wait for team (up to 2 min)'));
      if (approval.allowIndependent) choice('Independent', t('Kerjakan bagian lain dulu', 'Independent tasks first'));
      if (approval.separateBranch) choice('SeparateBranch', t(`Buat dan pindah ke ${approval.separateBranch}`, `Create and switch to ${approval.separateBranch}`));
      choice('Once', overlap ? t('Tetap lanjut', 'Continue anyway') : t('Izinkan sekali', 'Allow once'));
      choice('Deny', t('Tolak', 'Deny'));
      if (approval.allowAlways) choice('Always', t('Izinkan selalu', 'Always allow'), true);
      const patterns = [...new Set(approval.items.map(item => item.pattern).filter(Boolean))].join(', ');
      if (approval.allowPattern && patterns) choice('AlwaysPattern', t(`Selalu izinkan pola ${patterns}`, `Always allow pattern ${patterns}`), true);
      if (approval.allowAll) choice('AlwaysAll', t('Izinkan semua perintah di proyek ini', 'Allow all commands in this project'), true);
      card.append(buttons);
    }
    function question(card, { token, question, options }) {
      card.append(el('h4', 'fs-6', t('Pertanyaan Planner', 'Planner question')), el('p', 'my-task-message', question));
      const form = el('form', 'd-grid gap-2');
      const answer = el('textarea', 'form-control');
      answer.rows = 2;
      answer.maxLength = 4096;
      answer.placeholder = t('Tulis jawaban…', 'Write an answer…');
      answer.setAttribute('aria-label', t('Jawaban untuk Planner', 'Answer to Planner'));
      const send = el('button', 'btn btn-primary btn-sm justify-self-start', t('Kirim jawaban', 'Send answer'));
      send.type = 'submit';
      send.disabled = true;
      answer.oninput = () => { send.disabled = !answer.value.trim(); };
      for (const [index, option] of options.entries()) {
        const pick = button(`${index + 1}. ${option}`, () => {
          answer.value = String(index + 1);
          answer.oninput();
          answer.focus();
        }, 'btn-outline-secondary text-start');
        form.append(pick);
      }
      form.append(answer, send);
      form.onsubmit = event => {
        event.preventDefault();
        if (!send.disabled) act('interaction', { token, answer: answer.value.trim() });
      };
      card.append(form);
    }
    function renderControls(result, waiting) {
      const status = statusOf(result);
      const token = waiting?.token;
      if (shownToken !== token) {
        shownToken = token;
        interaction.replaceChildren();
        if (waiting && token !== answeredToken) {
          const card = el('div', 'my-task-interaction');
          if (waiting.approval) permission(card, waiting);
          else question(card, waiting);
          interaction.append(card);
        }
      }
      composer.hidden = !finished(status) || !!waiting;
      const previous = actions.firstElementChild?.dataset.action;
      const action = isActiveStatus(status) || status === 'AwaitingInput' ? 'cancel'
        : !waiting && finished(status) && canRetry(result) ? 'retry' : undefined;
      if (previous === action) return;
      actions.replaceChildren();
      if (!action) return;
      const stop = action === 'cancel';
      const label = stop ? t('Hentikan', 'Stop') : t('Ulangi yang gagal', 'Retry unfinished tasks');
      const prompt = stop ? t('Hentikan pekerjaan ini? Perubahan yang sudah dibuat tetap ada.', 'Stop this work? Changes already made will remain.')
        : t('Jalankan ulang tugas yang gagal, dilewati, atau dibatalkan dari rencana yang sama? Tugas yang berhasil tidak diulang.', 'Retry failed, skipped or cancelled tasks from this plan? Successful tasks are not repeated.');
      const control = button(label, () => act(action, undefined, prompt, label, stop), stop ? 'btn-outline-danger' : 'btn-outline-primary');
      control.dataset.action = action;
      actions.append(control);
    }
    function refresh() {
      if (!current()) return;
      if (loading || acting) { again = true; return; }
      if (scheduled) return;
      scheduled = true;
      clearTimeout(timer);
      timer = setTimeout(load, 120);
    }
    async function load() {
      scheduled = false;
      if (!current() || acting || loading) return;
      loading = true;
      again = false;
      let poll = true;
      try {
        const result = await api.get(url);
        if (!current()) return;
        const status = statusOf(result);
        const waiting = status === 'AwaitingInput' || finished(status) ? await api.get(`${url}/interaction`) : null;
        if (!current() || acting) return;
        if (loadFailed) { showError(''); loadFailed = false; }
        poll = isActiveStatus(status) || status === 'AwaitingInput' || !!waiting;
        const bottom = detail.getBoundingClientRect().bottom;
        const follow = !last || (last.getBoundingClientRect().bottom <= bottom + 32 && !composer.contains(document.activeElement) && !interaction.contains(document.activeElement));
        // Compare data, not the interactive DOM: a late event must not collapse an open diff.
        const changed = !rendered || shownToken !== waiting?.token || status !== statusOf(rendered) ||
          ['finalResponse', 'error', 'reviewerModel', 'planningMs', 'verificationMs', 'testingMs', 'wrappingMs'].some(key => result[key] !== rendered[key]) ||
          ['totalMs', 'planSummary', 'tasksSucceeded', 'tasksFailed'].some(key => result.summary[key] !== rendered.summary[key]) ||
          result.tasks.length !== rendered.tasks.length || result.tasks.some((row, i) =>
            ['id', 'status', 'diff', 'summary', 'error'].some(key => row[key] !== rendered.tasks[i][key]));
        if (changed) {
          const row = turn(id, result, !!task.previousThreadIds?.length, waiting);
          rendered = result;
          if (last) last.replaceWith(row);
          else history.append(row);
          last = row;
          clearInterval(clock);
          tick();
          if (isActiveStatus(status)) clock = setInterval(tick, 1000);
        }
        renderControls(result, waiting);
        if (follow && changed) scrollToLatest();
      } catch (failure) {
        if (!current()) return;
        loadFailed = true;
        showError(failure.message);
      } finally {
        loading = false;
        if (current() && !acting) {
          if (again) refresh();
          else if (poll) timer = setTimeout(load, 5000);
        }
      }
    }
    async function initialize() {
      const previous = task.previousThreadIds ?? [];
      const turns = await Promise.all(previous.map(thread => api.get(endpoint(thread)).catch(() => null)));
      if (!current()) return;
      turns.forEach((result, i) => history.append(turn(previous[i], result, i > 0)));
      window.AIThread.myTaskComposer.reply({ container: composer, task, preview, scrollToLatest, submit });
      initialized = true;
      const feed = window.AIThread.stream(`threadId=${encodeURIComponent(id)}&types=thread.updated,task.updated,approval.`, {
        'thread.updated': refresh, 'task.updated': refresh, 'approval.changed': refresh, 'approval.requested': refresh
      }, lifetime.signal);
      feed.onopen = refresh;
      load();
    }
    initialize();
    return {
      refresh() { if (initialized) refresh(); },
      dispose() { disposed = true; lifetime.abort(); clearTimeout(timer); clearInterval(clock); }
    };
  }
  window.AIThread.myTaskWorkspace = { mount };
})();
