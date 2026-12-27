// Keep the select as the form control. Only replace its open picker, including for selects rendered later.
(() => {
  'use strict';
  const { t } = window.AIThread;
  const panel = document.createElement('div');
  panel.className = 'select-search dropdown-menu show shadow';
  if (panel.showPopover) panel.popover = 'manual';
  panel.innerHTML = `<input type="search" class="form-control form-control-sm" autocomplete="off" spellcheck="false"
      role="combobox" aria-autocomplete="list" aria-expanded="true" aria-controls="selectSearchList">
    <div id="selectSearchList" role="listbox"></div>
    <div class="dropdown-item-text small text-secondary" role="status" hidden></div>`;
  const [search, list, empty] = panel.children;
  search.placeholder = t('Cari pilihan…', 'Search options…');
  const normalize = text => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
  const eligible = el => el instanceof HTMLSelectElement && !el.multiple && el.size <= 1 && !el.matches(':disabled');
  let select, options, active;

  function close(restore = false) {
    if (!select) return;
    const previous = select;
    select = options = active = null;
    mutations.disconnect();
    resize.disconnect();
    panel.hidePopover?.();
    panel.remove();
    list.replaceChildren();
    previous.removeAttribute('aria-expanded');
    if (restore) previous.focus({ preventScroll: true });
  }

  function position() {
    if (!select) return;
    if (!eligible(select) || !select.getClientRects().length) return close();
    const rect = select.getBoundingClientRect();
    const viewport = window.visualViewport;
    const left = (viewport?.offsetLeft || 0) + 8;
    const top = (viewport?.offsetTop || 0) + 8;
    const bottom = top + (viewport?.height ?? innerHeight) - 16;
    const available = (viewport?.width ?? document.documentElement.clientWidth) - 16;
    const width = Math.min(available, Math.max(260, rect.width));
    const below = bottom - rect.bottom - 4;
    const above = rect.top - top - 4;
    const up = below < 240 && above > below;
    const height = Math.min(360, Math.max(140, up ? above : below), bottom - top);
    Object.assign(panel.style, {
      width: `${width}px`, maxHeight: `${height}px`,
      left: `${Math.max(left, Math.min(rect.left, left + available - width))}px`,
      top: `${Math.max(top, Math.min(up ? rect.top - 4 : rect.bottom + 4, bottom - (up ? 0 : height)))}px`,
      transform: up ? 'translateY(-100%)' : ''
    });
  }

  function highlight(row) {
    active?.classList.remove('active');
    active = row;
    if (!row) return search.removeAttribute('aria-activedescendant');
    row.classList.add('active');
    search.setAttribute('aria-activedescendant', row.id);
    row.scrollIntoView({ block: 'nearest' });
  }

  function filter() {
    const terms = normalize(search.value).split(/\s+/).filter(Boolean);
    const fragment = document.createDocumentFragment();
    let group, current, first;
    for (const item of options) {
      if (!terms.every(term => item.key.includes(term))) continue;
      if (item.group !== group) {
        group = item.group;
        if (group) {
          const title = document.createElement('div');
          title.className = 'dropdown-header text-wrap';
          title.textContent = group.label;
          fragment.append(title);
        }
      }
      const row = document.createElement('div');
      row.className = 'dropdown-item text-wrap';
      row.setAttribute('role', 'option');
      row.id = `selectSearchOption-${item.option.index}`;
      row.dataset.index = item.option.index;
      row.textContent = item.option.label;
      row.setAttribute('aria-selected', String(item.option.selected));
      if (item.option.matches(':disabled')) row.setAttribute('aria-disabled', 'true');
      else {
        first ??= row;
        if (item.option.selected) current = row;
      }
      fragment.append(row);
    }
    list.replaceChildren(fragment);
    empty.hidden = !!list.childElementCount;
    empty.textContent = options.length ? t('Tidak ada pilihan yang cocok.', 'No matching options.') : t('Belum ada pilihan.', 'No options available.');
    list.scrollTop = 0;
    highlight(terms.length ? first : current ?? first);
  }

  function reload() {
    if (!eligible(select)) return close();
    options = [];
    for (const option of select.options) {
      const group = option.parentElement instanceof HTMLOptGroupElement ? option.parentElement : null;
      if (option.hidden || group?.hidden) continue;
      options.push({ option, group, key: normalize(`${group?.label ?? ''} ${option.label}`) });
    }
    filter();
  }

  const mutations = new MutationObserver(reload);
  const resize = new ResizeObserver(position);
  function open(control, initial = '') {
    if (control === select) return close(true);
    close();
    select = control;
    const label = control.getAttribute('aria-label') || control.labels?.[0]?.innerText.trim() || control.selectedOptions[0]?.label;
    search.setAttribute('aria-label', label ? `${search.placeholder} ${label}` : search.placeholder);
    search.value = initial;
    select.setAttribute('aria-expanded', 'true');
    // Stay inside Bootstrap's focus trap, but outside forms so typing cannot submit or trigger field listeners.
    (control.closest('dialog, .modal') || document.body).append(panel);
    panel.showPopover?.();
    position();
    reload();
    search.focus({ preventScroll: true });
    mutations.observe(control, { subtree: true, childList: true, characterData: true, attributes: true,
      attributeFilter: ['disabled', 'hidden', 'label', 'selected', 'multiple', 'size'] });
    resize.observe(control);
  }

  function choose(row) {
    if (!row || !eligible(select)) return;
    const control = select;
    const option = control.options[row.dataset.index];
    if (!option || option.matches(':disabled')) return;
    const changed = !option.selected;
    control.selectedIndex = option.index;
    close(true);
    if (changed) {
      control.dispatchEvent(new Event('input', { bubbles: true }));
      control.dispatchEvent(new Event('change', { bubbles: true }));
    }
  }

  // Suppress the browser picker on mouse down. Click also covers touch, labels and assistive activation.
  document.addEventListener('mousedown', event => {
    if (event.button === 0 && eligible(event.target)) event.preventDefault();
  });
  document.addEventListener('click', event => {
    if (!eligible(event.target)) return;
    event.preventDefault();
    open(event.target);
  });
  document.addEventListener('keydown', event => {
    if (!eligible(event.target) || event.ctrlKey || event.metaKey || event.isComposing) return;
    const key = event.key;
    const typing = key.length === 1 && key !== ' ' && !event.altKey;
    if (!typing && !['Enter', ' ', 'ArrowDown', 'ArrowUp', 'F4'].includes(key)) return;
    event.preventDefault();
    open(event.target, typing ? key : '');
  });
  search.addEventListener('input', filter);
  search.addEventListener('keydown', event => {
    if (event.isComposing) return;
    if (event.key === 'Tab') return close(true);
    if (!['Escape', 'Enter', 'ArrowUp', 'ArrowDown'].includes(event.key)) return;
    event.stopPropagation();
    event.preventDefault();
    if (event.key === 'Escape') return close(true);
    if (event.key === 'Enter') return choose(active);
    if (!active) return;
    const direction = event.key === 'ArrowDown' ? 'nextElementSibling' : 'previousElementSibling';
    let next = active;
    do { next = next[direction] || (event.key === 'ArrowDown' ? list.firstElementChild : list.lastElementChild); }
    while (!next.matches('[role="option"]:not([aria-disabled])'));
    highlight(next);
  });
  list.addEventListener('mousedown', event => event.preventDefault());
  list.addEventListener('click', event => choose(event.target.closest('[role="option"]')));
  document.addEventListener('pointerdown', event => {
    if (select && event.target !== select && !panel.contains(event.target)) close();
  }, true);
  document.addEventListener('focusin', event => {
    if (select && !panel.contains(event.target) && event.target !== select) close();
  });
  document.addEventListener('hide.bs.modal', () => close());
  document.addEventListener('scroll', event => {
    if (select && !panel.contains(event.target)) position();
  }, true);
  window.addEventListener('resize', position);
  window.visualViewport?.addEventListener('resize', position);
  window.visualViewport?.addEventListener('scroll', position);
  window.AIThread.ui.dropdown = { open, close };
})();
