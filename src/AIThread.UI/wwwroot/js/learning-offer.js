(() => {
  'use strict';
  const { api, t, toast } = window.AIThread;
  const key = id => `aithread.learning.skipped.${id}`;
  const skipped = new Set();
  const remember = (name, value) => {
    try { localStorage.setItem(name, value); } catch { /* Consent itself lives on the server. */ }
  };
  window.AIThread.learningOffer = (host, projects) => {
    host.hidden = true;
    host.replaceChildren();
    const candidates = projects.filter(p => {
      if (skipped.has(p.id)) return false;
      try { return !localStorage.getItem(key(p.id)); } catch { return true; }
    });
    if (!candidates.length) return;
    host.append(document.getElementById('learningOfferTemplate').content.cloneNode(true));
    const offer = host.querySelector('[data-learning-offer]');
    const field = name => offer.querySelector(`[data-${name}]`);
    const picker = field('project');
    const background = field('background');
    const error = field('error');
    const enable = field('enable');
    const url = id => `/api/settings/learning/${id}`;
    for (const p of candidates) picker.add(new Option(`${p.name} · ${p.rootPath}`, p.id));
    picker.hidden = candidates.length === 1;

    async function choose() {
      const project = candidates[picker.selectedIndex];
      host.dataset.project = project.id;
      field('name').textContent = project.name;
      field('name').title = project.rootPath;
      field('settings').href = `/Setting?projectId=${project.id}#learning`;
      error.hidden = true;
      enable.disabled = background.disabled = true;
      background.checked = false;
      try {
        const settings = await api.get(url(project.id));
        if (!offer.isConnected || picker.value !== project.id) return;
        if (!settings.canOptIn && picker.hidden) return;
        host.hidden = false;
        enable.disabled = background.disabled = !settings.canOptIn;
        if (!settings.canOptIn) {
          error.textContent = t('Proyek ini sudah memiliki pengaturan.', 'This project already has settings.');
          error.hidden = false;
        }
      } catch (e) {
        // Optional onboarding must not block setup. If already visible, keep other choices accessible.
        if (picker.value === project.id && !host.hidden) {
          error.textContent = e.message;
          error.hidden = false;
        }
      }
    }
    picker.onchange = choose;
    field('skip').onclick = () => {
      skipped.add(picker.value);
      remember(key(picker.value), '1');
      host.hidden = true;
    };
    enable.onclick = async () => {
      offer.inert = true;
      try {
        await api.post(`${url(picker.value)}/balanced`, { background: background.checked });
        remember('aithread.learning.changed', Date.now().toString());
        if (offer.isConnected) host.hidden = true;
        toast(t('Mode Seimbang aktif untuk proyek ini.', 'Balanced mode enabled for this project.'));
      } catch (e) {
        error.textContent = e.message;
        error.hidden = false;
        if (e.status === 409) enable.disabled = background.disabled = true;
      } finally { offer.inert = false; }
    };
    choose();
  };
})();
