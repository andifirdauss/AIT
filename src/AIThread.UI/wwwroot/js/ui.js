(() => {
  'use strict';
  const { isEn, t, fmt } = window.AIThread;
  const dialog = document.getElementById('aitDialog');
  const cancel = dialog.querySelector('[data-dismiss-dialog]');
  const accept = dialog.querySelector('[data-accept-dialog]');
  const input = dialog.querySelector('textarea');
  const option = dialog.querySelector('label');
  const checkbox = option.querySelector('input');
  let active = false;

  // A decision can originate inside a Bootstrap modal. Keep its focus trap and Escape handler outside this dialog.
  dialog.addEventListener('focusin', event => event.stopPropagation());
  dialog.addEventListener('keydown', event => event.stopPropagation());
  dialog.querySelector('.win-close').onclick = cancel.onclick = () => dialog.close();
  accept.onclick = () => dialog.close('accept');
  input.oninput = () => { accept.disabled = !input.value.trim(); };

  function ask(message, { title = t('Konfirmasi', 'Confirm'), label = t('Lanjutkan', 'Continue'), danger = false, value, choice } = {}) {
    if (active) return Promise.resolve(null);
    const editing = value !== undefined;
    window.AIThread.ui.dropdown.close();
    dialog.querySelector('h2').textContent = title;
    dialog.querySelector('p').textContent = message;
    accept.className = danger ? 'btn btn-danger' : 'btn btn-primary';
    accept.textContent = label;
    accept.disabled = editing && !value.trim();
    input.hidden = !editing;
    input.value = value ?? '';
    option.hidden = !choice;
    option.querySelector('span').textContent = choice ?? '';
    checkbox.checked = false;
    dialog.returnValue = '';
    // Preserve only an existing viewport gutter; short pages and a parent modal need no extra space.
    dialog.classList.toggle('preserve-scrollbar-gutter', window.innerWidth > document.documentElement.clientWidth);
    active = true;
    return new Promise(resolve => {
      dialog.addEventListener('close', () => {
        active = false;
        const result = dialog.returnValue === 'accept' ? { checked: checkbox.checked, value: input.value } : null;
        input.value = '';
        resolve(result);
      }, { once: true });
      dialog.showModal();
      if (editing) input.focus();
    });
  }

  async function confirmAction(message, label, danger = false) {
    return !!await ask(message, { label, danger });
  }

  async function editText(title, value) {
    const result = await ask('', { title, value, label: t('Simpan', 'Save') });
    return result?.value ?? null;
  }

  // Client-side pager: the list is kept whole, only one page of rows is rendered.
  // The page survives refreshes (clamped when the list shrinks); `reset` jumps back to page 1.
  function pager(footerId, render, pageSize = 10) {
    const footer = document.getElementById(footerId);
    footer.innerHTML = t(`<span class="text-secondary"></span>
      <div class="btn-group btn-group-sm">
        <button type="button" class="btn btn-outline-secondary" data-page="-1">‹ Sebelumnya</button>
        <button type="button" class="btn btn-outline-secondary" data-page="1">Berikutnya ›</button>
      </div>`, `<span class="text-secondary"></span>
      <div class="btn-group btn-group-sm">\n        <button type="button" class="btn btn-outline-secondary" data-page="-1">‹ Previous</button>
        <button type="button" class="btn btn-outline-secondary" data-page="1">Next ›</button>
      </div>`);
    const [prev, next] = footer.querySelectorAll('button');
    let items = [];
    let page = 1;

    function draw() {
      const pages = Math.max(1, Math.ceil(items.length / pageSize));
      page = Math.min(Math.max(1, page), pages);
      const start = (page - 1) * pageSize;
      render(items.slice(start, start + pageSize));
      footer.classList.toggle('d-none', items.length <= pageSize);
      footer.firstElementChild.textContent = (isEn ? `${start + 1}–${Math.min(start + pageSize, items.length)} of ${fmt.number(items.length)}` : `${start + 1}–${Math.min(start + pageSize, items.length)} dari ${fmt.number(items.length)}`);
      prev.disabled = page <= 1;
      next.disabled = page >= pages;
    }

    footer.addEventListener('click', event => {
      const target = event.target.closest('button[data-page]');
      if (!target) return;
      page += Number(target.dataset.page);
      draw();
    });

    return {
      set(list, reset = false) {
        items = list || [];
        if (reset) page = 1;
        draw();
      }
    };
  }

  function bindRowLinks(tbody) {
    tbody.addEventListener('click', event => {
      const row = event.target.closest('tr[data-href]');
      if (row && !event.target.closest('button, a, input')) window.location.href = row.dataset.href;
    });
  }

  // Local filtering and paging share one dataset. Server-filtered lists can use pager directly.
  function dataTable({ body, footer, render, search, fields, count, pageSize, rowLinks = false }) {
    let items = [];
    const pages = pager(footer, render, pageSize);
    function draw(reset) {
      const query = search?.value.trim().toLowerCase();
      const rows = query ? items.filter(item => fields(item).some(v => String(v ?? '').toLowerCase().includes(query))) : items;
      count?.(rows.length, items.length, !!query);
      pages.set(rows, reset);
    }
    if (rowLinks) bindRowLinks(body);
    search?.addEventListener('input', () => draw(true));
    return { set(list, reset = false) { items = list; draw(reset); } };
  }

  // Validate novalidate forms explicitly so a field can be made visible before it receives focus.
  function formValidation(form, { reveal, extraMessage } = {}) {
    const errors = new Map();

    function messageFor(field) {
      if (!field.willValidate) return '';
      const validity = field.validity;
      if (validity.badInput) return t('Masukkan angka yang valid.', 'Enter a valid number.');
      if (validity.valueMissing || (field.required && field.type === 'text' && !field.value.trim())) {
        return t('Bidang ini wajib diisi.', 'This field is required.');
      }
      if (validity.typeMismatch && field.type === 'url') return t('Masukkan URL lengkap.', 'Enter a complete URL.');
      if (validity.rangeUnderflow || validity.rangeOverflow) {
        if (field.min && field.max) return isEn
          ? `Enter a value between ${field.min} and ${field.max}.`
          : `Masukkan nilai antara ${field.min} dan ${field.max}.`;
        if (validity.rangeUnderflow) return isEn ? `Enter at least ${field.min}.` : `Masukkan minimal ${field.min}.`;
        return isEn ? `Enter at most ${field.max}.` : `Masukkan maksimal ${field.max}.`;
      }
      if (validity.stepMismatch) return field.step
        ? (isEn ? `Use increments of ${field.step}.` : `Gunakan kelipatan ${field.step}.`)
        : t('Masukkan bilangan bulat.', 'Enter a whole number.');
      if (validity.tooLong) return isEn ? `Use at most ${field.maxLength} characters.` : `Gunakan maksimal ${field.maxLength} karakter.`;
      if (!validity.valid) return t('Periksa nilai ini.', 'Check this value.');
      return extraMessage?.(field) || '';
    }

    function update(field, message) {
      let feedback = errors.get(field);
      if (!feedback && !message) return;
      if (message) {
        if (!feedback) {
          feedback = document.createElement('div');
          feedback.className = 'invalid-feedback d-block';
          feedback.id = `${field.id}-error`;
          (field.closest('[data-validation-anchor]') || field).after(feedback);
          errors.set(field, feedback);
          field.classList.add('is-invalid');
          field.setAttribute('aria-invalid', 'true');
          const description = field.getAttribute('aria-describedby');
          field.setAttribute('aria-describedby', description ? `${description} ${feedback.id}` : feedback.id);
        }
        feedback.textContent = message;
      } else {
        errors.delete(field);
        feedback.remove();
        field.classList.remove('is-invalid');
        field.removeAttribute('aria-invalid');
        const description = field.getAttribute('aria-describedby').split(' ').filter(id => id !== feedback.id).join(' ');
        if (description) field.setAttribute('aria-describedby', description);
        else field.removeAttribute('aria-describedby');
      }
      const group = field.closest('[data-validation-group]');
      if (group) group.querySelector('[data-validation-status]').hidden = !group.querySelector('.is-invalid');
    }

    function refresh() {
      for (const field of errors.keys()) update(field, messageFor(field));
    }
    form.addEventListener('input', event => {
      if (errors.has(event.target)) update(event.target, messageFor(event.target));
    });
    form.addEventListener('change', refresh);

    return {
      refresh,
      reset() {
        for (const field of errors.keys()) update(field, '');
      },
      async validate() {
        let first = null;
        for (const field of form.elements) {
          const message = messageFor(field);
          update(field, message);
          if (message) first ??= field;
        }
        if (!first) return true;
        const details = first.closest('details');
        if (details) details.open = true;
        if (reveal) await reveal(first);
        first.focus();
        return false;
      }
    };
  }

  window.AIThread.ui = { ask, confirmAction, editText, dataTable, pager, bindRowLinks, formValidation };
})();
