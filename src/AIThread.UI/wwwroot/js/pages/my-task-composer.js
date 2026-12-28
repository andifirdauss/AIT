(() => {
  'use strict';
  const { api, t, isEn } = window.AIThread;
  const raster = new Set(['image/png', 'image/jpeg', 'image/gif', 'image/webp']);
  const imageFile = (type, name = '') => raster.has(type?.toLowerCase()) || /\.(?:png|jpe?g|gif|webp)$/i.test(name);
  const tokenPattern = /\[(?:Image|Gambar|File|Attachment|Lampiran) #(\d+)(?:: [^\]\r\n]*)?\]/g;

  function init(create, preview, captureClassification) {
    const form = document.getElementById('myTaskComposer');
    const message = document.getElementById('myTaskMessage');
    const list = document.getElementById('myTaskDraftFiles');
    const picker = document.getElementById('myTaskFilePicker');
    const attach = document.getElementById('myTaskAttach');
    const send = document.getElementById('myTaskSend');
    const error = document.getElementById('myTaskSendError');
    const entries = new Map();
    let nextSlot = 1, sending = false, composing = false, pickerRange;
    const selection = () => [message.selectionStart, message.selectionEnd, message.selectionDirection];
    const editableTokens = () => [...message.value.matchAll(tokenPattern)].filter(match => entries.get(Number(match[1]))?.token === match[0]);
    const showError = text => { error.textContent = text; error.hidden = !text; };
    const updateSend = () => { send.disabled = sending || (!message.value.trim() && !entries.size); };
    function setSending(value) {
      sending = attach.disabled = message.readOnly = list.inert = value;
      form.setAttribute('aria-busy', String(value));
      send.textContent = value ? t('Menyimpan…', 'Saving…') : t('Kirim', 'Send');
      updateSend();
    }
    function renderFiles() {
      const fragment = document.createDocumentFragment();
      for (const { file, slot, token } of entries.values()) {
        const item = document.createElement('li');
        item.dataset.slot = slot;
        const name = document.createElement(imageFile(file.type, file.name) ? 'button' : 'span');
        name.textContent = `${token} — ${file.name}`;
        if (name instanceof HTMLButtonElement) {
          name.type = 'button';
          name.className = 'btn btn-link my-task-inline';
          name.setAttribute('aria-label', t(`Pratinjau lampiran ${slot}: ${file.name}`, `Preview attachment ${slot}: ${file.name}`));
          name.onclick = () => preview(file);
        }
        const remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'btn btn-sm btn-outline-secondary ms-2';
        remove.textContent = t('Lepas', 'Remove');
        remove.setAttribute('aria-label', t(`Lepas lampiran ${slot}: ${file.name}`, `Remove attachment ${slot}: ${file.name}`));
        remove.onclick = () => {
          if (sending) return;
          const [start, end, direction] = selection();
          const matches = editableTokens().filter(match => Number(match[1]) === slot);
          const removedBefore = point => matches.reduce((length, match) => length + Math.max(0, Math.min(point - match.index, match[0].length)), 0);
          for (const match of matches.reverse()) message.setRangeText('', match.index, match.index + match[0].length);
          message.focus();
          message.setSelectionRange(start - removedBefore(start), end - removedBefore(end), direction);
          sync();
        };
        item.append(name, remove);
        fragment.append(item);
      }
      list.hidden = !entries.size;
      list.replaceChildren(fragment);
    }
    function sync(force = false) {
      const present = new Set(editableTokens().map(match => Number(match[1])));
      const previous = entries.size;
      for (const slot of entries.keys()) if (!present.has(slot)) entries.delete(slot);
      if (force || previous !== entries.size) renderFiles();
      updateSend();
    }
    function insert(files, [start, end, direction], replace) {
      if (sending || !files.length) return;
      const originalRange = [start, end];
      const dropped = new Set();
      if (replace) {
        const matches = editableTokens();
        for (const match of matches) {
          const from = match.index, to = from + match[0].length;
          if (from < end && to > start) {
            start = Math.min(start, from);
            end = Math.max(end, to);
          }
        }
        for (const match of matches) {
          if (match.index >= start && match.index + match[0].length <= end) dropped.add(Number(match[1]));
        }
        for (const match of matches) {
          if (match.index < start || match.index + match[0].length > end) dropped.delete(Number(match[1]));
        }
      } else {
        const inside = editableTokens().find(match => match.index < start && match.index + match[0].length > start);
        if (inside) start = inside.index + inside[0].length;
      }
      if (entries.size - dropped.size + files.length > 10) {
        showError(t('Maksimal 10 lampiran per tugas.', 'Up to 10 attachments per task.'));
        return;
      }
      const total = files.reduce((size, file) => size + file.size, 0) + [...entries.values()].reduce((size, item) => size + (dropped.has(item.slot) ? 0 : item.file.size), 0);
      if (files.some(file => file.size > 25 * 1024 * 1024) || total > 50 * 1024 * 1024) {
        showError(t('Ukuran maksimal 25 MiB per file dan 50 MiB per tugas.', 'Size limit: 25 MiB per file and 50 MiB per task.'));
        return;
      }
      const tokens = [];
      for (const [index, file] of files.entries()) {
        const slot = nextSlot + index;
        const name = file.name.replace(/[\[\]\r\n]/g, ' ');
        const token = imageFile(file.type, file.name) ? `[${isEn ? 'Image' : 'Gambar'} #${slot}]` : `[File #${slot}: ${name}]`;
        tokens.push(token);
      }
      const text = tokens.join(' ');
      if (message.value.length + text.length - (replace ? end - start : 0) > message.maxLength) {
        showError(t('Catatan terlalu panjang untuk menambahkan lampiran.', 'The note is too long to add attachments.'));
        return;
      }
      showError('');
      for (const [index, file] of files.entries()) {
        const slot = nextSlot++;
        entries.set(slot, { slot, file, token: tokens[index] });
      }
      message.setRangeText(text, start, replace ? end : start, 'end');
      message.focus();
      const [before, after] = originalRange;
      if (!replace && after > before) {
        message.setSelectionRange(before < start ? before : before + text.length, after < start ? after : after + text.length, direction);
      }
      sync(true);
    }

    message.addEventListener('input', () => { showError(''); sync(); });
    message.addEventListener('compositionstart', () => { composing = true; });
    message.addEventListener('compositionend', () => { composing = false; });
    message.addEventListener('keydown', event => {
      if (sending || composing || event.isComposing || event.keyCode === 229) return;
      if (event.key === 'Enter' && !event.shiftKey) {
        event.preventDefault();
        if (!event.repeat && !send.disabled) form.requestSubmit();
      }
    });
    message.addEventListener('beforeinput', event => {
      if (!event.cancelable || !event.inputType.startsWith('delete') || sending || composing) return;
      const [start, end] = selection();
      let from = start, to = end;
      for (const match of editableTokens()) {
        const a = match.index, b = a + match[0].length;
        const hit = start !== end ? a < end && b > start : event.inputType.endsWith('Backward') ? a < start && b >= start : a <= start && b > start;
        if (hit) { from = Math.min(from, a); to = Math.max(to, b); }
      }
      if (from === start && to === end) return;
      event.preventDefault();
      message.setRangeText('', from, to, 'end');
      sync();
    });
    message.addEventListener('paste', event => {
      const files = [...(event.clipboardData?.files ?? [])];
      if (!files.length) {
        for (const item of event.clipboardData?.items ?? []) {
          if (item.kind !== 'file') continue;
          const file = item.getAsFile();
          if (file) files.push(file);
        }
      }
      if (!files.length) return;
      event.preventDefault();
      insert(files, selection(), true);
    });
    function draggingFiles(event) { return event.dataTransfer?.types.includes('Files'); }
    message.addEventListener('dragover', event => {
      if (!draggingFiles(event)) return;
      event.preventDefault();
      event.dataTransfer.dropEffect = sending ? 'none' : 'copy';
      if (!sending) message.classList.add('is-drop-target');
    });
    message.addEventListener('dragleave', () => message.classList.remove('is-drop-target'));
    message.addEventListener('drop', event => {
      if (!draggingFiles(event)) return;
      event.preventDefault();
      message.classList.remove('is-drop-target');
      insert([...event.dataTransfer.files], selection(), false);
    });
    attach.onclick = () => { pickerRange = selection(); picker.click(); };
    picker.onchange = () => {
      insert([...picker.files], pickerRange ?? selection(), false);
      picker.value = '';
    };
    form.addEventListener('submit', async event => {
      event.preventDefault();
      if (sending || composing || send.disabled) return;
      showError('');
      setSending(true);
      let task;
      try {
        const classification = captureClassification();
        if (entries.size) {
          const body = new FormData();
          body.set('message', message.value);
          if (classification) body.set('classification', JSON.stringify(classification));
          for (const { slot, file } of entries.values()) body.append(`attachment-${slot}`, file);
          task = await api.post('/api/my-tasks/upload', body);
        } else {
          task = await api.post('/api/my-tasks', { message: message.value, classification });
        }
        message.value = '';
        entries.clear();
        nextSlot = 1;
        renderFiles();
      } catch (failure) {
        showError(failure.message);
      } finally {
        setSending(false);
        message.focus();
      }
      if (task) create(task);
    });
  }
  window.AIThread.myTaskComposer = { init, imageFile, tokenPattern };
})();
