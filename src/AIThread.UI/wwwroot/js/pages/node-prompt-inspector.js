(() => {
  'use strict';
  const { api, t, isEn, fmt, locale, ui } = window.AIThread;
  const el = id => document.getElementById(id);
  const root = el('nodePromptInspector');
  const panel = el('promptInspectorPanel');
  const controls = el('promptInspectorControls');
  const tracePanel = el('promptTracePanel');
  const baseline = '00000000-0000-0000-0000-000000000000';
  const baselineLabel = t('Bawaan tanpa instruksi tambahan', 'Built-in without extra instructions');
  const effectiveLabel = t('Konfigurasi yang berlaku', 'Effective configuration');
  const loopback = ['localhost', '127.0.0.1', '[::1]'].includes(location.hostname);
  const date = new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'medium' });
  let session;

  function text(tag, value, className) {
    const item = document.createElement(tag);
    if (className) item.className = className;
    item.textContent = value;
    return item;
  }

  function status(id, value, failed = false) {
    const item = el(id);
    item.textContent = value;
    item.classList.toggle('text-danger', failed);
  }

  function tokenEstimate(n) {
    return isEn ? `About ${fmt.number(n)} tokens` : `Sekitar ${fmt.number(n)} token`;
  }

  function sectionLabel(kind) {
    switch (kind) {
      case 'built-in': return t('Prompt bawaan (terkunci)', 'Built-in prompt (locked)');
      case 'runtime': return t('Aturan runtime (terkunci)', 'Runtime rules (locked)');
      case 'custom': return t('Instruksi tambahan', 'Extra instructions');
      case 'skills': return t('Skill terpasang', 'Attached skills');
      default: return kind;
    }
  }

  function revisionName(preview, id) {
    return id === baseline ? baselineLabel : preview.revisions.find(r => r.id === id)?.label ?? id;
  }

  function options(id, entries, value) {
    const select = el(id);
    select.replaceChildren(...entries.map(([key, label]) => new Option(label, key)));
    if (entries.some(([key]) => key === value)) select.value = value;
  }

  function sectionText(s) {
    const section = s.preview.sections[Number(el('promptSection').value) - 1];
    return section ? section.text : s.preview.effectivePrompt;
  }

  function renderSection(s) {
    const value = sectionText(s);
    el('promptText').value = value;
    el('promptCopy').disabled = !value;
  }

  function renderPreview(s, revision) {
    const p = s.preview;
    const revisions = [[baseline, baselineLabel], ...p.revisions.map(r => [r.id, `${r.label} · ${date.format(new Date(r.createdAt))}`])];
    const active = p.activeRevisionId;
    const activeName = active === null ? t('Default node', 'Node default') : revisionName(p, active);
    options('promptVersion', [['', effectiveLabel], ...revisions], revision);
    options('promptCompareA', revisions, el('promptCompareA').value);
    const compareB = el('promptCompareB');
    const previousB = compareB.options.length > 1 ? compareB.value : '';
    const nextB = revisions.some(([id]) => id === previousB) ? previousB : p.revisions[0]?.id;
    options('promptCompareB', revisions, nextB);
    const cliModel = p.model.toLowerCase().startsWith('cli:');
    el('promptCompareRun').disabled = cliModel || revisions.length < 2;
    el('promptCompareAvailability').textContent = cliModel
      ? t('Perbandingan tidak tersedia untuk model berbasis CLI.', 'Comparison is unavailable for CLI-backed models.')
      : revisions.length < 2
        ? t('Simpan satu revisi untuk dibandingkan dengan versi bawaan.', 'Save a revision to compare with the built-in version.') : '';
    el('promptActivate').disabled = !revision || revision === active;
    el('promptDefault').disabled = active === null;
    el('promptDeleteRevision').disabled = !revision || revision === baseline || revision === active;
    el('promptPreviewMeta').textContent = `${p.role} · ${p.model} · ${tokenEstimate(p.estimatedTokens)} · ${t('Aktif', 'Active')}: ${activeName}`;
    const warnings = el('promptWarnings');
    warnings.replaceChildren(...p.warnings.map(warning => text('li', warning, 'text-break')));
    warnings.hidden = !p.warnings.length;
    options('promptSection', [['0', t('Prompt lengkap', 'Full prompt')], ...p.sections.map((part, i) => [String(i + 1), `${sectionLabel(part.kind)} · ${tokenEstimate(part.estimatedTokens)}`])], '0');
    renderSection(s);
    s.revision = revision;
  }

  const inspectorUrl = s => `/api/prompt-inspector/${s.id}`;

  async function loadPreview(s, revision) {
    s.loaded = false;
    el('promptText').value = '';
    el('promptPreviewMeta').textContent = '';
    el('promptWarnings').replaceChildren();
    s.preview = await api.get(`${inspectorUrl(s)}${revision ? `?revision=${encodeURIComponent(revision)}` : ''}`);
    if (session !== s) return;
    s.loaded = true;
    renderPreview(s, revision);
  }

  async function run(s, action, busy = t('Memuat…', 'Loading…')) {
    if (!s || s !== session || s.busy) return;
    s.busy = true;
    controls.disabled = true;
    el('promptInspectorRefresh').disabled = true;
    status('promptInspectorStatus', busy);
    try {
      const message = await action(s);
      if (session === s) status('promptInspectorStatus', message ?? '');
    } catch (error) {
      if (session === s) status('promptInspectorStatus', error.message, true);
    } finally {
      if (session === s) {
        s.busy = false;
        controls.disabled = !s.loaded;
        el('promptInspectorRefresh').disabled = false;
      }
    }
  }

  panel.addEventListener('toggle', () => {
    if (panel.open && session && !session.loaded) run(session, s => loadPreview(s, s.revision));
  });
  el('promptInspectorRefresh').onclick = () => run(session, s => loadPreview(s, ''));
  el('promptVersion').onchange = event => {
    const revision = event.target.value;
    run(session, s => loadPreview(s, revision));
  };
  el('promptSection').onchange = () => renderSection(session);
  el('promptCopy').onclick = async () => {
    const s = session;
    const field = el('promptText');
    try {
      await navigator.clipboard.writeText(sectionText(s));
      if (session === s) status('promptInspectorStatus', t('Teks disalin.', 'Text copied.'));
    } catch {
      if (session !== s) return;
      field.focus();
      field.select();
      status('promptInspectorStatus', t('Tidak dapat menyalin otomatis. Salin teks yang dipilih.', 'Automatic copy failed. Copy the selected text.'), true);
    }
  };

  el('promptSaveRevision').onclick = () => {
    const label = el('promptRevisionLabel').value.trim();
    const instructions = el('promptRevisionInstructions').value;
    if (!label) {
      status('promptInspectorStatus', t('Masukkan nama revisi.', 'Enter a revision label.'), true);
      el('promptRevisionLabel').focus();
      return;
    }
    run(session, async s => {
      const revision = await api.post(`${inspectorUrl(s)}/revisions`, { label, instructions });
      if (session !== s) return;
      el('promptRevisionLabel').value = '';
      el('promptRevisionInstructions').value = '';
      await loadPreview(s, revision.id);
      return t('Revisi disimpan tanpa mengaktifkannya.', 'Revision saved without activating it.');
    });
  };

  function activate(revisionId) {
    run(session, async s => {
      await api.put(`${inspectorUrl(s)}/active`, { revisionId });
      if (session !== s) return;
      await loadPreview(s, '');
      return revisionId === null ? t('Default node diaktifkan.', 'Node default activated.') : t('Versi diaktifkan.', 'Version activated.');
    });
  }
  el('promptActivate').onclick = () => activate(session.revision);
  el('promptDefault').onclick = () => activate(null);
  el('promptDeleteRevision').onclick = async () => {
    const s = session;
    const id = s.revision;
    const label = revisionName(s.preview, id);
    const message = isEn ? `Permanently delete revision “${label}”?` : `Hapus permanen revisi “${label}”?`;
    if (!await ui.confirmAction(message, t('Hapus revisi', 'Delete revision'), true)) return;
    run(s, async current => {
      await api.del(`${inspectorUrl(current)}/revisions/${encodeURIComponent(id)}`);
      if (session !== current) return;
      el('promptCompareResult').replaceChildren();
      await loadPreview(current, '');
      return t('Revisi dihapus.', 'Revision deleted.');
    });
  };

  function renderCases() {
    const count = Number(el('promptCaseCount').value);
    Array.from(el('promptCases').children).forEach((group, i) => { group.hidden = i >= count; });
  }
  el('promptCaseCount').onchange = renderCases;

  function readableBlock(value) {
    const content = text('pre', typeof value === 'string' ? value : JSON.stringify(value, null, 2), 'border rounded p-2 mb-2 overflow-auto text-wrap text-break');
    content.style.maxHeight = '18rem';
    content.tabIndex = 0;
    return content;
  }

  function renderComparison(s, result) {
    const target = el('promptCompareResult');
    target.replaceChildren(text('p', `${t('Model', 'Model')}: ${result.model}`, 'text-secondary text-break'));
    for (const version of result.results) {
      target.append(text('h6', revisionName(s.preview, version.revisionId), 'text-break'));
      for (const item of version.runs) {
        const outcome = item.error ? t('Galat', 'Error') : item.passed ? t('Cocok persis', 'Exact match') : t('Tidak cocok', 'Mismatch');
        const label = `${t('Kasus', 'Case')} ${item.caseNumber} · ${outcome}`;
        target.append(text('p', label, `fw-semibold mb-1 ${item.passed ? 'text-success-emphasis' : 'text-danger'}`));
        target.append(text('p', `${t('Token input', 'Input tokens')}: ${item.inputTokens == null ? '—' : fmt.number(item.inputTokens)} · ${t('Token output', 'Output tokens')}: ${item.outputTokens == null ? '—' : fmt.number(item.outputTokens)} · ${item.elapsedMs == null ? '—' : `${fmt.number(item.elapsedMs)} ms`}`, 'text-secondary mb-1'));
        target.append(text('p', t('Hasil (rahasia yang terdeteksi disamarkan)', 'Result (detected secrets masked)'), 'text-secondary mb-1'));
        target.append(readableBlock(item.error || item.output || ''));
      }
    }
  }

  el('promptCompareRun').onclick = async () => {
    const s = session;
    const target = el('promptCompareResult');
    const revisionA = el('promptCompareA').value;
    const revisionB = el('promptCompareB').value;
    if (revisionA === revisionB) {
      target.textContent = t('Pilih dua versi yang berbeda.', 'Choose two different versions.');
      el('promptCompareB').focus();
      return;
    }
    const cases = [];
    for (let i = 1; i <= Number(el('promptCaseCount').value); i++) {
      const input = el(`promptCaseInput${i}`);
      const expected = el(`promptCaseExpected${i}`);
      const missing = !input.value.trim() ? input : !expected.value.length ? expected : null;
      if (missing) {
        target.textContent = isEn ? `Enter synthetic input and exact expected text for case ${i}.` : `Masukkan input sintetis dan teks yang diharapkan untuk kasus ${i}.`;
        missing.focus();
        return;
      }
      cases.push({ input: input.value, expected: expected.value });
    }
    const model = s.preview.model;
    const confirmation = isEn
      ? `Send the supplied synthetic input to ${model} for each version? The model receives no skills, project context, or tools. This may use tokens.`
      : `Kirim input sintetis yang diisi ke ${model} untuk setiap versi? Model tidak menerima skill, konteks proyek, atau tool. Tindakan ini dapat memakai token.`;
    if (!await ui.confirmAction(confirmation, t('Kirim & bandingkan', 'Send & compare'))) return;
    run(s, async current => {
      target.textContent = t('Menunggu hasil model…', 'Waiting for model results…');
      try {
        const result = await api.post(`${inspectorUrl(current)}/compare`, { revisionA, revisionB, cases, consent: true });
        if (session === current) renderComparison(current, result);
      } catch (error) {
        if (session === current) target.replaceChildren(text('p', error.message, 'text-danger text-break'));
      }
    }, t('Perbandingan sedang berjalan…', 'Comparison running…'));
  };

  const traceUrl = s => `/api/prompt-trace/${s.id}`;

  function updateTraceButtons(s) {
    el('promptTraceRefresh').disabled = !loopback || s.traceBusy;
    el('promptTraceToggle').disabled = s.traceBusy || !s.trace;
    el('promptTraceClear').disabled = s.traceBusy || !s.trace || (!s.trace.enabled && !s.trace.calls.length);
    el('promptTraceToggle').textContent = s.trace?.enabled ? t('Matikan rekaman', 'Disable capture') : t('Aktifkan rekaman', 'Enable capture');
  }

  function renderTrace(snapshot) {
    status('promptTraceStatus', snapshot.enabled
      ? t('Rekaman aktif. Perbarui daftar setelah thread berjalan.', 'Capture is on. Refresh the list after a thread runs.')
      : t('Rekaman nonaktif.', 'Capture is off.'));
    const target = el('promptTraceCalls');
    target.replaceChildren();
    if (!snapshot.calls.length) {
      target.append(text('p', t('Belum ada panggilan terekam.', 'No captured calls.'), 'text-secondary mb-0'));
      return;
    }
    const groups = new Map();
    for (const call of snapshot.calls) {
      let group = groups.get(call.threadId);
      if (!group) {
        group = document.createElement('details');
        group.className = 'border rounded p-2 mb-2';
        group.append(text('summary', `Thread ${call.threadId}`, 'fw-semibold text-break'));
        target.append(group);
        groups.set(call.threadId, group);
      }
      const detail = document.createElement('details');
      detail.className = 'mt-2';
      detail.append(text('summary', `${date.format(new Date(call.at))} · ${call.model} · ${t('Percobaan', 'Attempt')} ${call.attempt}`, 'text-break'));
      if (call.truncated) detail.append(text('p', t('Rekaman ini dipotong.', 'This capture was truncated.'), 'text-warning-emphasis mb-1'));
      detail.append(text('div', t('Pesan', 'Messages'), 'mt-1'), readableBlock(call.messages), text('div', t('Tool', 'Tools')), readableBlock(call.tools));
      group.append(detail);
    }
  }

  async function traceRequest(s, request) {
    if (!loopback || !s || s !== session || s.traceBusy) return;
    s.traceBusy = true;
    updateTraceButtons(s);
    status('promptTraceStatus', t('Memuat…', 'Loading…'));
    try {
      const snapshot = await request(traceUrl(s));
      if (session !== s) return;
      s.trace = snapshot;
      renderTrace(snapshot);
    } catch (error) {
      if (session === s) status('promptTraceStatus', error.message, true);
    } finally {
      if (session === s) {
        s.traceBusy = false;
        updateTraceButtons(s);
      }
    }
  }

  tracePanel.addEventListener('toggle', () => {
    if (tracePanel.open) traceRequest(session, api.get);
  });
  el('promptTraceRefresh').onclick = () => traceRequest(session, api.get);
  el('promptTraceToggle').onclick = async () => {
    const s = session;
    const enabled = !s.trace.enabled;
    if (enabled && !await ui.confirmAction(t(
      'Rekam panggilan 9router dari thread nyata pada node ini selama hingga 15 menit? Rekaman dapat memuat data sensitif.',
      'Capture this node’s real thread calls to 9router for up to 15 minutes? Captures may contain sensitive data.'
    ), t('Aktifkan rekaman', 'Enable capture'))) return;
    traceRequest(s, url => api.put(url, { enabled }));
  };
  el('promptTraceClear').onclick = async () => {
    const s = session;
    if (!await ui.confirmAction(t('Hapus semua rekaman node ini dan matikan rekaman?', 'Clear all captures for this node and disable capture?'), t('Hapus rekaman', 'Clear captures'), true)) return;
    traceRequest(s, api.del);
  };

  // An Enter in a revision name must not submit the surrounding node editor.
  el('promptRevisionLabel').addEventListener('keydown', event => {
    if (event.key === 'Enter' && !event.isComposing) event.preventDefault();
  });

  window.AIThread.nodePromptInspector = id => {
    session = id ? { id: encodeURIComponent(id), revision: '', loaded: false, busy: false, traceBusy: false } : null;
    root.hidden = !id;
    for (const details of root.querySelectorAll('details[open]')) details.open = false;
    controls.disabled = true;
    el('promptInspectorRefresh').disabled = false;
    for (const field of root.querySelectorAll('textarea, input')) field.value = '';
    for (const field of root.querySelectorAll('select:not(#promptCaseCount)')) field.replaceChildren();
    for (const id of ['promptPreviewMeta', 'promptWarnings', 'promptCompareAvailability', 'promptCompareResult', 'promptTraceCalls']) el(id).replaceChildren();
    el('promptWarnings').hidden = true;
    el('promptCaseCount').value = '1';
    renderCases();
    status('promptInspectorStatus', '');
    status('promptTraceStatus', loopback ? '' : t('Buka AIT dari alamat loopback untuk memakai rekaman.', 'Open AIT from a loopback address to use capture.'));
    updateTraceButtons({ traceBusy: !id });
  };
})();
