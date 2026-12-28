(() => {
  'use strict';
  const { api, md, t } = window.AIThread;
  const get = id => document.getElementById(id);
  const dialog = get('threadSourcePreview');
  const title = get('threadSourceTitle');
  const targets = get('threadSourceTargets');
  const status = get('threadSourceStatus');
  const lines = get('threadSourceLines');
  const openOriginal = get('threadSourceOpen');
  const openStatus = get('threadSourceOpenStatus');
  const editorMenu = get('threadSourceEditorMenu');
  const editor = get('threadSourceEditor');
  const remember = get('threadSourceEditorDefault');
  const submitEditor = editorMenu.querySelector('button');
  const preferenceKey = 'aithread.sourcePreview.editor';
  function setEditorMenu(open) {
    editorMenu.hidden = !open;
    openOriginal.setAttribute('aria-expanded', String(open));
    if (open) editor.focus();
  }
  openOriginal.onclick = () => {
    if (!editorMenu.hidden) {
      setEditorMenu(false);
      return;
    }
    const saved = localStorage.getItem(preferenceKey);
    editor.value = saved === 'notepad' ? 'notepad' : 'vscode';
    remember.checked = saved === editor.value;
    setEditorMenu(true);
  };
  const endpoint = `/api/threads/${encodeURIComponent(dialog.dataset.threadId)}/source-preview`;
  let request = 0;
  let opener;
  dialog.querySelector('.win-close').onclick = () => dialog.close();
  dialog.addEventListener('close', () => {
    request++;
    if (opener?.isConnected) opener.focus();
  });

  function parse(text) {
    const match = /^((?:[a-z]:[\\/])?[^:\r\n]+\.[\w-]+)\s*:\s*(\d+(?:\s*-\s*\d+)?(?:\s*,\s*\d+(?:\s*-\s*\d+)?)*)$/i.exec(text.trim());
    if (!match) return null;
    const ranges = match[2].split(',').map(ref => {
      const [start, end = start] = ref.split('-').map(Number);
      return { start, end };
    });
    return ranges.every(({ start, end }) => Number.isSafeInteger(start) && start > 0 && Number.isSafeInteger(end) && end >= start)
      ? { path: match[1], ranges } : null;
  }

  const label = ({start, end}) => start === end ? `${start}` : `${start}–${end}`;
  async function showRange(path, range, selected) {
    const token = ++request;
    for (const button of targets.children) button.setAttribute('aria-pressed', String(button === selected));
    setEditorMenu(false);
    openOriginal.hidden = true;
    openStatus.hidden = true;
    lines.hidden = true;
    lines.replaceChildren();
    status.textContent = t('Memuat file…', 'Loading file…');
    try {
      const query = new URLSearchParams({path, start: range.start, end: range.end});
      const preview = await api.get(`${endpoint}?${query}`);
      if (!dialog.open || request !== token) return;
      openOriginal.hidden = false;
      submitEditor.disabled = false;
      editorMenu.onsubmit = async event => {
        event.preventDefault();
        const chosen = editor.value;
        const save = remember.checked;
        submitEditor.disabled = true;
        openStatus.hidden = true;
        try {
          await api.post(`${endpoint}/open`, { path: preview.path, editor: chosen, line: range.start });
          if (save) localStorage.setItem(preferenceKey, chosen);
          else if (localStorage.getItem(preferenceKey) === chosen) localStorage.removeItem(preferenceKey);
          if (dialog.open && request === token) {
            setEditorMenu(false);
            openOriginal.focus({ preventScroll: true });
            openStatus.textContent = chosen === 'vscode'
              ? t(`Permintaan buka baris ${range.start} dikirim ke VS Code.`, `Requested line ${range.start} in VS Code.`)
              : t('Permintaan buka file dikirim ke Notepad.', 'Requested the file in Notepad.');
          }
        } catch (error) {
          if (dialog.open && request === token) openStatus.textContent = error.message;
        } finally {
          if (dialog.open && request === token) {
            openStatus.hidden = false;
            submitEditor.disabled = false;
          }
        }
      };
      status.textContent = t(`Baris ${label(range)} · ${preview.totalLines} baris · file saat ini`, `Lines ${label(range)} · ${preview.totalLines} lines · current file`);
      const rows = document.createDocumentFragment();
      let destination;
      for (const [index, text] of preview.lines.entries()) {
        const number = preview.firstLine + index;
        const row = document.createElement('div');
        row.className = 'thread-source-row';
        const gutter = document.createElement('span');
        gutter.className = 'thread-source-number';
        gutter.textContent = number;
        const code = document.createElement('code');
        code.textContent = text;
        row.append(gutter, code);
        if (number >= range.start && number <= range.end) row.classList.add('thread-source-selected');
        if (number === range.start) destination = row;
        rows.append(row);
      }
      lines.append(rows);
      lines.hidden = false;
      lines.scrollTop = destination.offsetTop;
      lines.scrollLeft = 0;
    } catch (error) {
      if (dialog.open && request === token) status.textContent = error.message;
    }
  }

  function open(ref, trigger) {
    opener = trigger;
    title.textContent = ref.path;
    targets.replaceChildren();
    for (const range of ref.ranges) {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'btn btn-sm btn-outline-primary';
      button.textContent = t(`Baris ${label(range)}`, `Lines ${label(range)}`);
      button.onclick = () => showRange(ref.path, range, button);
      targets.append(button);
    }
    dialog.showModal();
    showRange(ref.path, ref.ranges[0], targets.firstElementChild);
  }

  window.AIThread.threadSourcePreview = {
    render(container, markdown) {
      container.innerHTML = md(markdown);
      for (const code of container.querySelectorAll('code:not(pre code)')) {
        const ref = parse(code.textContent);
        if (!ref) continue;
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'btn btn-link p-0 border-0 align-baseline thread-source-ref';
        code.replaceWith(button);
        button.append(code);
        button.onclick = () => open(ref, button);
      }
    }
  };
})();
