(() => {
  'use strict';
  const { t, api, toast, ui } = window.AIThread;
  const el = id => document.getElementById(`learning${id}`);
  const form = el('Form');
  const tab = document.getElementById('learning-tab');
  const scope = el('Scope');
  const mode = form.elements.learningMode;
  const fields = el('Fields');
  const error = el('Error');
  const source = el('Source');
  const reload = el('Reload');
  const endpoint = '/api/settings/learning';
  const url = () => `${endpoint}/${scope.value}`;
  const changed = 'aithread.learning.changed';
  let loaded = false, settings, revision = 0;

  function permissions() {
    el('Background').disabled = mode.value === 'manual';
    if (el('Background').disabled) el('Background').checked = false;
    el('Share').disabled = mode.value === 'observe';
    if (el('Share').disabled) el('Share').checked = false;
    el('Publishing').hidden = mode.value !== 'automatic';
    el('Confirm').required = !el('Publishing').hidden;
    el('Confirm').checked = false;
  }
  for (const radio of mode) radio.onchange = permissions;

  function render(result) {
    settings = result;
    const { policy, hasOverride } = settings;
    mode.value = policy.mode;
    el('Background').checked = policy.background;
    el('Reviewer').checked = policy.useReviewer;
    el('Share').checked = policy.share;
    el('UseShared').checked = policy.useShared;
    el('DailyTokens').value = policy.dailyTokens;
    el('Interval').value = policy.intervalMinutes;
    el('Reset').hidden = !hasOverride;
    source.textContent = scope.value === 'global'
      ? t('Berlaku untuk semua proyek sekarang dan mendatang yang tidak punya kebijakan sendiri.', 'Applies to all current and future projects without their own policy.')
      : hasOverride ? t('Proyek ini memakai kebijakan sendiri.', 'This project has its own policy.')
        : t('Mengikuti bawaan. Menyimpan akan membuat kebijakan khusus untuk proyek ini.', 'Using the default. Saving creates a separate policy for this project.');
    permissions();
    fields.hidden = fields.disabled = false;
  }

  function failure(message) {
    error.textContent = message;
    error.hidden = reload.hidden = false;
    source.textContent = '';
  }

  async function load() {
    const current = ++revision;
    fields.hidden = fields.disabled = true;
    error.hidden = reload.hidden = true;
    source.textContent = t('Memuat kebijakan…', 'Loading policy…');
    try {
      if (!loaded) {
        const projects = await api.get(`${endpoint}/projects`);
        if (current !== revision) return;
        for (const p of projects) scope.add(new Option(`${p.name} · ${p.rootPath}`, p.id));
        const selected = new URLSearchParams(location.search).get('projectId');
        if (selected) scope.value = selected;
        scope.disabled = false;
        loaded = true;
      }
      if (!scope.value) return failure(t('Proyek tidak ditemukan. Pilih proyek lain.', 'Project not found. Choose another project.'));
      const result = await api.get(url());
      if (current === revision) render(result);
    } catch (e) { if (current === revision) failure(e.message); }
  }
  scope.onchange = () => {
    const location = new URL(window.location.href);
    if (scope.value === 'global') location.searchParams.delete('projectId');
    else location.searchParams.set('projectId', scope.value);
    history.replaceState(null, '', location);
    load();
  };

  async function save(reset) {
    if (fields.disabled || scope.disabled) return;
    const current = ++revision;
    scope.disabled = fields.disabled = true;
    error.hidden = reload.hidden = true;
    try {
      if (reset) {
        const p = settings.global;
        const names = { manual: 'Manual', balanced: t('Seimbang', 'Balanced'), automatic: t('Otomatis', 'Automatic'), observe: t('Observasi saja', 'Observe only') };
        const granted = [names[p.mode]];
        if (p.background) granted.push(t('pemindaian latar belakang', 'background scans'));
        if (p.useReviewer) granted.push(t('peninjau AI', 'AI reviewer'));
        if (p.mode === 'automatic') granted.push(t('penerbitan otomatis', 'automatic publishing'));
        if (p.share) granted.push(t('berbagi dengan tim', 'sharing with the team'));
        if (p.useShared) granted.push(t('menggunakan hasil tim', 'using team results'));
        const prompt = t('Hapus kebijakan proyek dan ikuti bawaan beserta perubahannya? Saat ini: ', 'Remove the project policy and follow the default, including future changes? Currently: ') + granted.join(', ');
        if (!await ui.confirmAction(prompt, el('Reset').textContent) || current !== revision) return;
      }
      const result = reset ? await api.del(url()) : await api.put(url(), {
        policy: {
          mode: mode.value, background: el('Background').checked, useReviewer: el('Reviewer').checked,
          share: el('Share').checked, useShared: el('UseShared').checked,
          dailyTokens: el('DailyTokens').valueAsNumber, intervalMinutes: el('Interval').valueAsNumber
        },
        confirmPublishing: el('Confirm').checked
      });
      try { localStorage.setItem(changed, Date.now().toString()); } catch { /* Other tabs can still reload. */ }
      if (current === revision) render(result);
      toast(t('Kebijakan pembelajaran tersimpan.', 'Learning policy saved.'));
    } catch (e) { if (current === revision) failure(e.message); }
    finally {
      scope.disabled = false;
      if (current === revision) fields.disabled = false;
    }
  }
  el('Reset').onclick = () => save(true);
  form.onsubmit = event => { event.preventDefault(); save(false); };
  reload.onclick = load;
  window.addEventListener('storage', event => {
    if (event.key !== changed || !loaded) return;
    ++revision;
    fields.disabled = true;
    failure(t('Kebijakan berubah di tab lain. Muat ulang sebelum menyimpan.', 'Policy changed in another tab. Reload before saving.'));
  });
  tab.addEventListener('shown.bs.tab', () => { if (!loaded) load(); });
  if (tab.classList.contains('active')) load();
})();
