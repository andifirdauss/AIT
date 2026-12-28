(() => {
  'use strict';
  const { api, debounce, escapeHtml, isEn, t, toast, ui } = window.AIThread;
  const errorBox = document.getElementById('nodeGroupError');
  const el = id => document.getElementById(id);
  const endpoint = '/api/nodes/groups';
  const panel = el('nodeGroups');
  const select = el('nodeGroupSelect');
  const apply = el('btnApplyNodeGroup');
  const create = el('btnAddNodeGroup');
  const edit = el('btnEditNodeGroup');
  const remove = el('btnDeleteNodeGroup');
  const dialog = el('nodeGroupModal');
  const modal = bootstrap.Modal.getOrCreateInstance(dialog);
  const form = el('nodeGroupForm');
  const name = el('nodeGroupName');
  const notes = el('nodeGroupNotes');
  const members = el('nodeGroupMembers');
  const search = el('nodeGroupSkillSearch');
  const results = el('nodeGroupSkillResults');
  const status = el('nodeGroupSkillStatus');
  const skills = el('nodeGroupSkills');
  const save = el('btnSaveNodeGroup');
  const skillLimit = 10;
  const requiredRoles = ['Planner', 'Executor', 'Wrapper'];
  const manual = t('Mode manual', 'Manual mode');
  let nodes = [], groups = [], activeId = '', createdId = null, busy = false;
  let draft = null;

  const selection = () => groups.find(group => group.id === select.value);
  const manualActive = node => node.manualIsActive ?? node.isActive;
  const manualPriority = node => node.manualPriority ?? node.priority;
  const missingRoles = list => requiredRoles.filter(role => !list.some(node => node.role === role));
  const missingLabel = roles => isEn ? `Required to activate: ${roles.join(', ')}.` : `Wajib untuk aktivasi: ${roles.join(', ')}.`;
  const counts = (total, shared) => isEn ? `Nodes: ${total} · Shared skills: ${shared}` : `Node: ${total} · Skill bersama: ${shared}`;

  function render(list, presets) {
    // A refresh follows the active group unless the user is previewing a different selection.
    const pendingId = select.value !== activeId ? select.value : null;
    nodes = list;
    groups = presets;
    const active = groups.find(group => group.isActive);
    activeId = active?.id ?? '';
    const summary = counts(active?.members.length ?? nodes.filter(manualActive).length, active?.skills.length ?? 0);
    el('nodeGroupCurrent').textContent = isEn ? `Active: ${active?.name ?? manual} · ${summary}` : `Aktif: ${active?.name ?? manual} · ${summary}`;
    select.innerHTML = `<option value="">${manual}</option>` + groups.map(group =>
      `<option value="${group.id}">${escapeHtml(group.name)}${group.isActive ? t(' (aktif)', ' (active)') : ''}</option>`).join('');
    select.value = createdId ?? pendingId ?? activeId;
    if (select.selectedIndex < 0) select.value = activeId;
    createdId = null;
    updatePanel();
    panel.hidden = false;
    // The draft owns its controls until the modal closes, even while docked.
    if (draft) {
      const latest = new Map(nodes.map(node => [node.id, node]));
      for (const member of draft.members) {
        const node = latest.get(member.node.id);
        if (node) member.node = node;
      }
      updateDraft();
    }
  }

  function updatePanel() {
    const group = selection();
    const locked = busy || !!draft;
    const preview = el('nodeGroupPreview');
    const changed = select.value !== activeId;
    const priorities = group && new Map(group.members.map(member => [member.nodeId, member.priority]));
    const candidates = changed && group ? nodes.filter(node => priorities.has(node.id)) : [];
    const missing = changed && group ? missingRoles(candidates) : [];
    select.disabled = locked || !groups.length;
    apply.disabled = locked || !changed || missing.length > 0;
    edit.parentElement.hidden = !group;
    edit.disabled = locked || !group;
    remove.disabled = locked || !group || group.isActive;
    remove.title = group?.isActive ? t('Beralih ke mode manual atau grup lain sebelum menghapus.', 'Switch to manual mode or another group before deleting.') : '';
    create.disabled = locked || !nodes.length;
    select.title = group?.name ?? manual;
    if (!group) {
      preview.textContent = !nodes.length ? t('Tambahkan node sebelum membuat grup.', 'Add a node before creating a group.')
        : changed ? t('Terapkan untuk mengembalikan status aktif dan prioritas tiap node.', 'Apply to restore each node’s own active state and priority.')
        : t('Status aktif dan prioritas mengikuti pengaturan tiap node.', 'Each node uses its own active state and priority.');
      return;
    }
    const detail = changed ? `${counts(group.members.length, group.skills.length)} · ` : '';
    const hint = missing.length ? missingLabel(missing) : changed
      ? t('Terapkan untuk memakai grup ini mulai giliran berikutnya.', 'Apply to use this group from the next turn.')
      : t('Pilih mode manual untuk kembali ke pengaturan tiap node.', 'Select manual mode to restore individual node settings.');
    preview.textContent = detail + hint;
    if (group.skills.length) preview.append(` · ${group.skills.map(skill => skill.name).join(', ')}`);
    if (changed) {
      const members = document.createElement('div');
      members.className = 'mt-1';
      const byRole = new Map();
      for (const node of candidates.sort((a, b) => priorities.get(a.id) - priorities.get(b.id))) {
        if (!byRole.has(node.role)) byRole.set(node.role, []);
        byRole.get(node.role).push(node.name);
      }
      members.textContent = [...el('nodeRole').options].filter(role => byRole.has(role.value))
        .map(role => `${role.text}: ${byRole.get(role.value).join(', ')}`).join(' · ');
      preview.append(members);
    }
    if (group.notes) {
      const note = document.createElement('div');
      note.className = 'node-group-note';
      note.textContent = group.notes;
      preview.append(note);
    }
  }

  async function mutate(request) {
    busy = true;
    errorBox.hidden = true;
    updatePanel();
    form.inert = true;
    try {
      await request();
    } catch (error) {
      if (draft) {
        errorBox.textContent = error.message;
        errorBox.hidden = false;
      } else toast(error.message, 'error');
      return;
    } finally {
      busy = false;
      form.inert = false;
      updatePanel();
      if (draft) updateDraft();
    }
    if (draft) modal.hide();
    document.dispatchEvent(new Event('nodegroups:changed'));
  }

  select.addEventListener('change', updatePanel);
  apply.addEventListener('click', () => mutate(() => api.put(`${endpoint}/active`, { groupId: select.value || null })));
  remove.addEventListener('click', async () => {
    const group = selection();
    const message = isEn ? `Delete group “${group.name}”? Its nodes and skills will be kept.` : `Hapus grup “${group.name}”? Node dan skill tetap tersimpan.`;
    if (await ui.confirmAction(message, t('Hapus grup', 'Delete group'), true)) {
      await mutate(() => api.del(`${endpoint}/${group.id}`));
    }
  });

  function memberRow(node, priorities) {
    const checked = priorities ? priorities.has(node.id) : manualActive(node);
    const priority = priorities?.get(node.id) ?? manualPriority(node);
    const label = isEn ? `Priority for ${node.name}` : `Prioritas ${node.name}`;
    return `<div class="node-group-member" data-node-id="${node.id}">
      <label class="d-flex align-items-start gap-2">
        <input class="form-check-input flex-shrink-0" type="checkbox" name="member" value="${node.id}" ${checked ? 'checked' : ''}>
        <span><span class="fw-semibold">${escapeHtml(node.name)}</span>
          <span class="d-block small text-secondary mono">${escapeHtml(node.model)}</span></span>
      </label>
      <span class="small text-secondary" data-skill-count></span>
      <input class="form-control form-control-sm text-end" type="number" name="priority" value="${priority}" step="1"
        min="-2147483648" max="2147483647" required aria-label="${escapeHtml(label)}" ${checked ? '' : 'disabled'}>
    </div>`;
  }

  function openEditor(copy) {
    const group = selection();
    const priorities = group && new Map(group.members.map(member => [member.nodeId, member.priority]));
    draft = {
      id: copy ? null : group.id,
      members: [],
      skills: new Map(group?.skills.map(skill => [skill.id, skill]))
    };
    errorBox.hidden = true;
    name.value = copy ? '' : group.name;
    name.setCustomValidity('');
    notes.value = copy ? '' : group.notes ?? '';
    el('nodeGroupModalTitle').textContent = copy ? t('Buat grup node', 'Create node group') : t('Edit grup node', 'Edit node group');
    members.innerHTML = [...el('nodeRole').options].map(role => {
      const rows = nodes.filter(node => node.role === role.value);
      return rows.length ? `<fieldset>
        <legend class="small"><span class="fw-semibold">${escapeHtml(role.text)}</span><span>${t('Prioritas', 'Priority')}</span></legend>
        ${rows.map(node => memberRow(node, priorities)).join('')}
      </fieldset>` : '';
    }).join('');
    const byId = new Map(nodes.map(node => [node.id, node]));
    draft.members = [...members.querySelectorAll('[data-node-id]')].map(row => ({
      node: byId.get(row.dataset.nodeId),
      checkbox: row.querySelector('[name=member]'),
      priority: row.querySelector('[name=priority]'),
      count: row.querySelector('[data-skill-count]')
    }));
    search.value = '';
    results.replaceChildren();
    updateSkills();
    updatePanel();
    modal.show();
    searchStore();
  }

  create.addEventListener('click', () => openEditor(true));
  edit.addEventListener('click', () => openEditor(false));
  dialog.addEventListener('shown.bs.modal', () => name.focus());
  dialog.addEventListener('hide.bs.modal', event => {
    if (busy) event.preventDefault();
  });
  dialog.addEventListener('hidden.bs.modal', () => {
    const opener = draft.id ? edit : create;
    draft = null;
    updatePanel();
    opener.focus();
  });

  function updateDraft() {
    const selected = [];
    let overflow = false;
    for (const { node, checkbox, priority, count } of draft.members) {
      const checked = checkbox.checked;
      priority.disabled = !checked;
      let total = node.skills?.length ?? 0;
      if (checked) {
        selected.push(node);
        total += draft.skills.size;
        for (const skill of node.skills ?? []) {
          if (draft.skills.has(skill.id)) total--;
        }
      }
      count.textContent = isEn ? `Skills: ${total}` : `Skill: ${total}`;
      count.classList.toggle('text-danger', total > skillLimit);
      count.classList.toggle('text-secondary', total <= skillLimit);
      if (checked && total > skillLimit) overflow = true;
    }
    const missing = missingRoles(selected);
    const active = draft.id === activeId;
    el('nodeGroupMemberCount').textContent = isEn ? `${selected.length} of ${draft.members.length} selected` : `${selected.length} dari ${draft.members.length} dipilih`;
    el('nodeGroupSkillCount').textContent = `${draft.skills.size} / ${skillLimit}`;
    const hint = el('nodeGroupSaveHint');
    const invalid = !selected.length || overflow || (active && missing.length > 0);
    hint.classList.toggle('text-danger', invalid);
    hint.classList.toggle('text-secondary', !invalid);
    if (!selected.length) hint.textContent = t('Pilih minimal satu node.', 'Select at least one node.');
    else if (overflow) hint.textContent = t('Kurangi skill. Ada anggota dengan lebih dari 10 skill unik.', 'Remove skills. A member has more than 10 unique skills.');
    else if (missing.length) hint.textContent = (active ? '' : t('Bisa disimpan sebagai draf. ', 'You can save a draft. ')) + missingLabel(missing);
    else hint.textContent = active ? t('Grup aktif. Perubahan berlaku mulai giliran berikutnya.', 'Active group. Changes apply from the next turn.')
      : t('Menyimpan grup tidak mengaktifkannya.', 'Saving does not activate this group.');
    save.disabled = busy || invalid;
  }

  members.addEventListener('change', event => {
    if (event.target.name === 'member') updateDraft();
  });
  name.addEventListener('input', () => name.setCustomValidity(''));
  form.addEventListener('submit', event => {
    event.preventDefault();
    if (save.disabled) return;
    if (!name.value.trim()) {
      name.setCustomValidity(t('Isi nama grup.', 'Enter a group name.'));
      name.reportValidity();
      return;
    }
    const body = {
      name: name.value.trim(),
      notes: notes.value.trim() || null,
      members: draft.members.filter(member => member.checkbox.checked).map(({ node, priority }) => ({
        nodeId: node.id, priority: priority.valueAsNumber
      })),
      skillIds: [...draft.skills.keys()]
    };
    mutate(async () => {
      if (draft.id) await api.put(`${endpoint}/${draft.id}`, body);
      else createdId = (await api.post(endpoint, body)).id;
    });
  });

  function updateSkills() {
    skills.innerHTML = [...draft.skills.values()].map(skill => {
      const label = isEn ? `Remove ${skill.name}` : `Lepas ${skill.name}`;
      return `<button type="button" class="btn btn-sm btn-outline-secondary" data-remove-skill="${skill.id}"
        aria-label="${escapeHtml(label)}" title="${escapeHtml(skill.sourceName)}">${escapeHtml(skill.name)} <span aria-hidden="true">×</span></button>`;
    }).join('');
    syncResults();
    updateDraft();
  }

  function syncResults() {
    for (const box of results.querySelectorAll('input')) {
      box.checked = draft.skills.has(box.value);
      box.disabled = !box.checked && draft.skills.size >= skillLimit;
    }
  }

  let searchVersion = 0;
  async function searchStore() {
    if (!draft) return;
    const version = ++searchVersion;
    const query = search.value.trim();
    status.textContent = t('Mencari…', 'Searching…');
    try {
      const list = await api.get(`/api/skills?query=${encodeURIComponent(query)}`);
      if (!draft || version !== searchVersion) return;
      const shown = list.slice(0, 50);
      draft.matches = new Map(shown.map(skill => [skill.id, skill]));
      if (!list.length) status.textContent = query ? t('Tidak ada skill yang cocok.', 'No matching skills.') : t('Gudang skill kosong.', 'The skill store is empty.');
      else status.textContent = list.length > shown.length ? t('50 hasil pertama. Persempit pencarian.', 'First 50 results. Narrow your search.') : '';
      results.innerHTML = shown.map(skill => `<label class="d-flex gap-2">
        <input type="checkbox" class="form-check-input flex-shrink-0" value="${skill.id}">
        <span><span class="fw-semibold">${escapeHtml(skill.name)}</span> · ${escapeHtml(skill.sourceName)}
          <span class="d-block text-secondary">${escapeHtml(skill.description)}</span></span>
      </label>`).join('');
      syncResults();
    } catch (error) {
      if (draft && version === searchVersion) status.textContent = error.message;
    }
  }

  const queueSearch = debounce(version => {
    if (version === searchVersion) searchStore();
  }, 250);
  search.addEventListener('input', () => {
    status.textContent = t('Mencari…', 'Searching…');
    results.replaceChildren();
    queueSearch(++searchVersion);
  });
  search.addEventListener('keydown', event => {
    if (event.key === 'Enter') event.preventDefault();
  });
  results.addEventListener('change', event => {
    const box = event.target;
    if (box.checked) draft.skills.set(box.value, draft.matches.get(box.value));
    else draft.skills.delete(box.value);
    updateSkills();
  });
  skills.addEventListener('click', event => {
    const button = event.target.closest('[data-remove-skill]');
    if (!button) return;
    draft.skills.delete(button.dataset.removeSkill);
    updateSkills();
    search.focus();
  });

  window.AIThread.nodeGroups = { render };
})();
