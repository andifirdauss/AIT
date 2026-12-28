(() => {
  'use strict';
  const { api, t, isEn } = window.AIThread;
  const raster = new Set(['image/png', 'image/jpeg', 'image/gif', 'image/webp']);
  const imageExtension = /\.(?:png|jpe?g|gif|webp)$/i;
  const imageFile = (type, name = '') => raster.has(type?.toLowerCase()) || imageExtension.test(name);
  const tokenPattern = /\[(?:Image|Gambar|File|Attachment|Lampiran) #(\d+)(?:: [^\]\r\n]*)?\]/g;

  const textExtensions = new Set(['.txt', '.log', '.md', '.csv', '.json', '.sql', '.cs', '.js', '.ts', '.html', '.css', '.xml', '.cshtml', '.py', '.yaml', '.yml']);
  const credentialName = /^(?:\.env(?:\.|$)|(?:secrets|auth|\.?credentials|client_secret|service-account)\.json$)/i;
  const inFlight = new Map();
  const unsaved = new Map();
  let database;

  async function rasterType(file) {
    const bytes = new Uint8Array(await file.slice(0, 12).arrayBuffer());
    const begins = (...signature) => signature.every((byte, index) => bytes[index] === byte);
    if (begins(0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a)) return 'image/png';
    if (begins(0xff, 0xd8, 0xff)) return 'image/jpeg';
    const header = String.fromCharCode(...bytes);
    if (header.startsWith('GIF87a') || header.startsWith('GIF89a')) return 'image/gif';
    if (header.startsWith('RIFF') && header.slice(8) === 'WEBP') return 'image/webp';
    return null;
  }

  async function validateReply(files, retained) {
    let images = 0, textBytes = 0;
    const attached = retained.map(item => item.file);
    for (const file of attached) {
      if (imageFile(file.type, file.name)) images++;
      else textBytes += file.size;
    }
    for (const file of files) {
      const name = file.name;
      if (!name.trim() || name.length > 255 || /[\/\\\x00-\x1f\x7f]/.test(name) || credentialName.test(name.trim()))
        return t('Nama file tidak valid atau dilindungi sebagai kredensial.', 'The file name is invalid or protected as a credential.');
      if (!file.size) return t(`${name} kosong.`, `${name} is empty.`);
      let bytes;
      if (imageFile(file.type, name)) {
        if (name.includes('.') && !imageExtension.test(name))
          return t(`Ekstensi gambar ${name} tidak didukung.`, `Unsupported image extension: ${name}.`);
        if (++images > 6 || file.size > 6 * 1024 * 1024)
          return t('Maksimal 6 gambar, masing-masing 6 MiB.', 'Up to 6 images, 6 MiB each.');
        if (!await rasterType(file)) return t(`${name} bukan gambar PNG, JPEG, GIF, atau WebP.`, `${name} is not a PNG, JPEG, GIF or WebP image.`);
      } else {
        if (!textExtensions.has(name.slice(name.lastIndexOf('.')).toLowerCase()))
          return t(`Jenis file ${name} tidak didukung.`, `Unsupported file type: ${name}.`);
        textBytes += file.size;
        if (file.size > 32 * 1024 || textBytes > 64 * 1024)
          return t('Maksimal 32 KiB per file teks dan total 64 KiB per balasan.', 'Up to 32 KiB per text file and 64 KiB total per reply.');
        bytes = new Uint8Array(await file.arrayBuffer());
        let text;
        try { text = new TextDecoder('utf-8', { fatal: true }).decode(bytes); }
        catch { return t(`${name} bukan teks UTF-8.`, `${name} is not UTF-8 text.`); }
        if (/[\x00-\x08\x0b\x0c\x0e-\x1f\x7f]/.test(text))
          return t(`${name} berisi data biner.`, `${name} contains binary data.`);
      }
      // Pasted screenshots can share a name and size. Reject only identical files.
      for (const other of attached) {
        if (other.name !== name || other.size !== file.size) continue;
        bytes ??= new Uint8Array(await file.arrayBuffer());
        const previous = new Uint8Array(await other.arrayBuffer());
        let index = 0;
        while (index < previous.length && previous[index] === bytes[index]) index++;
        if (index === previous.length) return t(`${name} sudah dilampirkan.`, `${name} is already attached.`);
      }
      attached.push(file);
    }
  }

  function encodeFile({ slot, file }) {
    return new Promise((resolve, reject) => {
      const reader = new FileReader();
      reader.onload = () => resolve({ slot, fileName: file.name, data: reader.result.slice(reader.result.indexOf(',') + 1) });
      reader.onerror = reader.onabort = () => reject(new Error(t(`Gagal membaca ${file.name}.`, `Could not read ${file.name}.`)));
      reader.readAsDataURL(file);
    });
  }

  // Store files separately: typing and changing confirmation state only write the small draft record.
  function openDrafts() {
    return database ??= new Promise((resolve, reject) => {
      const request = indexedDB.open('aithread.myTaskDrafts', 1);
      request.onupgradeneeded = () => {
        request.result.createObjectStore('drafts');
        request.result.createObjectStore('files');
      };
      request.onsuccess = () => resolve(request.result);
      request.onerror = () => reject(request.error);
    });
  }

  function readDraft(db, key) {
    return new Promise((resolve, reject) => {
      const tx = db.transaction(['drafts', 'files']);
      const draft = tx.objectStore('drafts').get(key);
      const files = tx.objectStore('files').get(key);
      tx.oncomplete = () => resolve({ ...draft.result, entries: files.result });
      tx.onabort = () => reject(tx.error);
    });
  }

  function writeDraft(db, key, draft, entries, filesChanged) {
    return new Promise((resolve, reject) => {
      const tx = db.transaction(filesChanged ? ['drafts', 'files'] : 'drafts', 'readwrite');
      tx.oncomplete = resolve;
      tx.onabort = () => reject(tx.error);
      const drafts = tx.objectStore('drafts');
      if (draft.message) drafts.put(draft, key);
      else drafts.delete(key);
      if (filesChanged) {
        const files = tx.objectStore('files');
        if (entries.size) files.put(entries, key);
        else files.delete(key);
      }
    });
  }

  function init(create, preview, captureClassification) {
    const projectId = new URLSearchParams(window.location.search).get('projectId') ?? captureClassification()?.projectId ?? '';
    const form = document.getElementById('myTaskComposer');
    bind({ form, key: `aithread.myTaskCapture.${projectId}`, preview, create,
      async submit(message, entries) {
        const classification = captureClassification();
        if (!entries.size) return api.post('/api/my-tasks', { message, classification });
        const body = new FormData();
        body.set('message', message);
        if (classification) body.set('classification', JSON.stringify(classification));
        for (const { slot, file } of entries.values()) body.append(`attachment-${slot}`, file);
        return api.post('/api/my-tasks/upload', body);
      }
    });
  }

  function reply({ container, task, preview, submit, scrollToLatest }) {
    const { id, threadId } = task;
    container.innerHTML = `
      <div id="myTaskWorkPending" hidden>
        <div class="my-task-bubble ms-auto mb-2">
          <div class="my-task-message"></div>
          <ul class="my-task-files list-unstyled mb-0" hidden></ul>
        </div>
        <div class="my-task-bubble my-task-assistant">
          <p class="mb-0" tabindex="-1">${t('Lanjutkan pekerjaan dengan informasi ini?', 'Continue the work with this information?')}</p>
          <p class="small mt-2 mb-0" hidden>${t('Gambar dikirim ke model AI tanpa penyamaran. Pastikan tidak ada informasi sensitif yang terlihat.', 'Images are sent to the AI model without redaction. Make sure no sensitive information is visible.')}</p>
          <div class="my-task-actions mt-2">
            <button id="myTaskWorkConfirm" type="button" class="btn btn-sm btn-primary">${t('Ya, lanjutkan', 'Yes, continue')}</button>
            <button id="myTaskWorkLater" type="button" class="btn btn-sm btn-outline-secondary">${t('Nanti', 'Not now')}</button>
          </div>
        </div>
      </div>
      <form id="myTaskWorkComposer">
        <label class="form-label" for="myTaskWorkReply">${t('Balas ke AIT', 'Reply to AIT')}</label>
        <textarea id="myTaskWorkReply" class="form-control" rows="2" maxlength="100000" aria-describedby="myTaskWorkHelp" placeholder="${t('Tambahkan informasi untuk AIT…', 'Add information for AIT…')}"></textarea>
        <div id="myTaskWorkHelp" class="form-text">${t('Enter untuk meninjau, Shift+Enter untuk baris baru. Tempel atau seret hingga 10 file: maksimal 6 gambar (6 MiB per gambar) dan teks UTF-8 (32 KiB per file, total 64 KiB).', 'Enter to review, Shift+Enter for a new line. Paste or drop up to 10 files: up to 6 images (6 MiB each) and UTF-8 text (32 KiB each, 64 KiB total).')}</div>
        <ul id="myTaskWorkDraftFiles" class="my-task-files list-unstyled mb-0" aria-label="${t('Lampiran draf', 'Draft attachments')}" hidden></ul>
        <div class="my-task-actions mt-2">
          <button id="myTaskWorkAttach" type="button" class="btn btn-sm btn-outline-secondary">${t('Lampirkan', 'Attach')}</button>
          <input id="myTaskWorkFilePicker" type="file" accept=".png,.jpg,.jpeg,.gif,.webp,${[...textExtensions].join(',')}" multiple hidden />
          <button id="myTaskWorkSend" type="submit" class="btn btn-sm btn-primary" disabled>${t('Kirim', 'Send')}</button>
        </div>
      </form>
      <p id="myTaskWorkSendError" class="text-danger mb-0 mt-2" role="alert" hidden></p>`;
    bind({ form: container.querySelector('form'), key: `aithread.myTaskReply.${id}.${threadId}`, preview,
      pending: container.querySelector('#myTaskWorkPending'), scrollToLatest,
      async submit(message, entries) {
        const attachments = await Promise.all(Array.from(entries.values(), encodeFile));
        return submit({ threadId, message, attachments });
      }
    });
  }

  function bind({ form, key, preview, submit, create, pending, scrollToLatest }) {
    const message = form.querySelector('textarea');
    const list = form.querySelector('ul');
    const picker = form.querySelector('input[type=file]');
    const attach = form.querySelector('button[type=button]');
    const send = form.querySelector('button[type=submit]');
    const error = form.parentElement.querySelector(pending ? '#myTaskWorkSendError' : '#myTaskSendError');
    const warning = document.createElement('p');
    warning.className = 'form-text mb-0';
    warning.setAttribute('role', 'status');
    warning.hidden = true;
    error.after(warning);
    let entries = new Map(), db, confirming = false;
    let nextSlot = 1, sending = false, composing = false, pickerRange;
    function track(job) {
      inFlight.set(key, job.finally(() => inFlight.delete(key)));
    }
    const selection = () => [message.selectionStart, message.selectionEnd, message.selectionDirection];
    const editableTokens = () => [...message.value.matchAll(tokenPattern)].filter(match => entries.get(Number(match[1]))?.token === match[0]);
    const showError = text => { error.textContent = text; error.hidden = !text; };
    const updateSend = () => { send.disabled = sending || (!message.value.trim() && !entries.size); };
    function setBusy(value) {
      sending = attach.disabled = message.readOnly = list.inert = value;
      if (pending) pending.inert = value;
      form.setAttribute('aria-busy', String(value));
      updateSend();
    }
    function storageUnavailable() {
      db = null;
      warning.textContent = t('Draf tidak dapat disimpan di browser. Jangan muat ulang atau tutup tab ini.', 'The browser could not save this draft. Do not reload or close this tab.');
      warning.hidden = false;
    }
    async function save(filesChanged = false) {
      const draft = { message: message.value, confirming, nextSlot };
      if (db) {
        try { await writeDraft(db, key, draft, entries, filesChanged); return; }
        catch { storageUnavailable(); }
      }
      unsaved.set(key, { message: message.value, confirming, nextSlot, entries });
    }
    async function restore() {
      setBusy(true);
      if (inFlight.has(key)) await inFlight.get(key);
      let draft = unsaved.get(key);
      if (draft) storageUnavailable();
      else {
        try { db = await openDrafts(); draft = await readDraft(db, key); }
        catch { storageUnavailable(); }
      }
      if (draft?.message) {
        message.value = draft.message;
        entries = draft.entries ?? entries;
        nextSlot = draft.nextSlot;
        confirming = draft.confirming;
      } else if (pending && !unsaved.has(key)) {
        try {
          const legacy = localStorage.getItem(key);
          if (legacy) {
            message.value = legacy;
            confirming = true;
            await save();
            if (db) localStorage.removeItem(key);
          }
        } catch { /* Legacy storage can be disabled independently of IndexedDB. */ }
      }
      renderFiles();
      if (confirming) paintPending();
      setBusy(false);
    }
    function renderFiles(target = list) {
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
        item.append(name);
        fragment.append(item);
        if (target !== list) continue;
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
        item.append(remove);
      }
      target.hidden = !entries.size;
      target.replaceChildren(fragment);
    }
    function sync(force = false) {
      const previous = entries.size;
      if (previous) {
        const present = new Set(editableTokens().map(match => Number(match[1])));
        for (const slot of entries.keys()) if (!present.has(slot)) entries.delete(slot);
      }
      const changed = force || previous !== entries.size;
      if (changed) renderFiles();
      updateSend();
      save(changed);
    }
    function insert(files, range, replace) {
      if (sending || confirming || !files.length) return;
      track(insertFiles(files, range, replace));
    }
    async function insertFiles(files, [start, end, direction], replace) {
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
        showError(t('Maksimal 10 lampiran.', 'Up to 10 attachments.'));
        return;
      }
      const retained = [];
      for (const entry of entries.values()) if (!dropped.has(entry.slot)) retained.push(entry);
      if (pending) {
        setBusy(true);
        try {
          const problem = await validateReply(files, retained);
          if (problem) { showError(problem); return; }
        } catch {
          showError(t('Lampiran tidak dapat dibaca.', 'Could not read the attachments.'));
          return;
        } finally { setBusy(false); }
      } else {
        const total = files.reduce((size, file) => size + file.size, 0) + retained.reduce((size, item) => size + item.file.size, 0);
        if (files.some(file => file.size > 25 * 1024 * 1024) || total > 50 * 1024 * 1024) {
          showError(t('Ukuran maksimal 25 MiB per file dan 50 MiB per tugas.', 'Size limit: 25 MiB per file and 50 MiB per task.'));
          return;
        }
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
    function paintPending() {
      form.hidden = confirming;
      pending.hidden = !confirming;
      pending.querySelector('.my-task-message').textContent = confirming ? message.value.trim() : '';
      if (!confirming) {
        pending.querySelector('ul').replaceChildren();
        return;
      }
      renderFiles(pending.querySelector('ul'));
      pending.querySelector('p.small').hidden = ![...entries.values()].some(({ file }) => imageFile(file.type, file.name));
    }
    async function sendDraft() {
      showError('');
      setBusy(true);
      const button = pending ? pending.querySelector('#myTaskWorkConfirm') : send;
      const label = button.textContent;
      button.textContent = pending ? t('Mengirim…', 'Sending…') : t('Menyimpan…', 'Saving…');
      let result;
      try {
        result = await submit(pending ? message.value.trim() : message.value, entries);
        if (!result) {
          showError(t('Pesan belum terkirim. Draf tetap tersedia.', 'Message not sent. Your draft is still available.'));
          return;
        }
        message.value = '';
        entries.clear();
        nextSlot = 1;
        confirming = false;
        renderFiles();
        if (pending) paintPending();
        await save(true);
      } catch (failure) {
        showError(failure.message);
      } finally {
        button.textContent = label;
        setBusy(false);
        if (!pending) message.focus();
      }
      if (result) create?.(result);
    }
    form.addEventListener('submit', event => {
      event.preventDefault();
      if (sending || composing || confirming || send.disabled || inFlight.has(key)) return;
      if (!pending) { track(sendDraft()); return; }
      showError('');
      confirming = true;
      save();
      paintPending();
      pending.querySelector('p').focus({ preventScroll: true });
      scrollToLatest();
    });
    if (pending) {
      pending.querySelector('#myTaskWorkConfirm').onclick = () => {
        if (confirming && !sending && !inFlight.has(key)) track(sendDraft());
      };
      pending.querySelector('#myTaskWorkLater').onclick = () => {
        if (sending || !confirming) return;
        confirming = false;
        showError('');
        save();
        paintPending();
        message.focus();
      };
    }
    restore();
  }
  window.AIThread.myTaskComposer = { init, reply, imageFile, tokenPattern, rasterType };
})();
