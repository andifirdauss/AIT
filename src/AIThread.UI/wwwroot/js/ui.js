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

  window.AIThread.ui = { ask, confirmAction, editText, dataTable, pager, bindRowLinks };
})();
