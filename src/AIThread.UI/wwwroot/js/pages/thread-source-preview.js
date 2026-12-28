(() => {
  'use strict';
  const { api, md, escapeHtml, diffHtml, t } = window.AIThread;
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
  let request = 0;
  let opener;
  dialog.querySelector('.win-close').onclick = () => dialog.close();
  dialog.addEventListener('keydown', event => {
    if (event.key === 'Escape') event.stopPropagation();
  });
  dialog.addEventListener('close', () => {
    if (dialog.open) return;
    request++;
    if (opener?.isConnected) opener.focus();
    opener = null;
  });

  function parse(text) {
    const target = text.trim().replace(/#L(\d+)(?:-L?(\d+))?$/i, (_, start, end) => end ? `:${start}-${end}` : `:${start}`);
    const match = /^((?:[a-z]:[\\/])?[^:\r\n]+\.[\w-]+)\s*:\s*(\d+(?:\s*-\s*\d+)?(?:\s*,\s*\d+(?:\s*-\s*\d+)?)*)$/i.exec(target);
    if (!match) return null;
    const ranges = match[2].split(',').map(ref => {
      const [start, end = start] = ref.split('-').map(Number);
      return { start, end };
    });
    return ranges.every(({ start, end }) => Number.isSafeInteger(start) && start > 0 && Number.isSafeInteger(end) && end >= start)
      ? { path: match[1], ranges } : null;
  }

  const label = ({start, end}) => start === end ? `${start}` : `${start}–${end}`;
  async function showRange(endpoint, path, range, selected) {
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
        if (!dialog.open || request !== token) return;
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

  function open(threadId, ref, trigger) {
    const endpoint = `/api/threads/${encodeURIComponent(threadId)}/source-preview`;
    opener = trigger;
    title.textContent = ref.path;
    targets.replaceChildren();
    for (const range of ref.ranges) {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'btn btn-sm btn-outline-primary';
      button.textContent = t(`Baris ${label(range)}`, `Lines ${label(range)}`);
      button.onclick = () => showRange(endpoint, ref.path, range, button);
      targets.append(button);
    }
    dialog.showModal();
    showRange(endpoint, ref.path, ref.ranges[0], targets.firstElementChild);
  }

  // The shared md renderer escapes prose. Keep code and link targets out of its formatting rules.
  function prose(text) {
    const tokens = [];
    const inline = /`([^`\n]+)`|\[([^\[\]\n]+)\]\(([^()\n]+)\)|(?<!\S)((?:[a-z]:[\\/])?[\w.\\/-]+\.[\w-]+:[\d,-]+\b)/gi;
    const body = text.replace(inline, (raw, code, name, href, path) => {
      let html;
      if (code || path) html = `<code>${escapeHtml(code || path)}</code>`;
      else if (/^https?:\/\/[^\s]+$/i.test(href))
        html = `<a href="${escapeHtml(href)}" target="_blank" rel="noopener noreferrer">${md(name)}</a>`;
      else if (parse(href))
        html = `<code data-source="${escapeHtml(href)}">${escapeHtml(name.replace(/^`(.+)`$/, '$1'))}</code>`;
      else return raw;
      return `\u0001${tokens.push(html) - 1}\u0001`;
    });
    return md(body).replace(/\u0001(\d+)\u0001/g, (_, i) => tokens[i]);
  }

  // Small offline lexer. Escape every slice, including matched tokens; never interpret code as markup.
  const syntax = /(?<comment>\/\/[^\n]*|--[^\n]*|#[^\n]*|\/\*[\s\S]*?(?:\*\/|$))|(?<string>"(?:\\.|[^"\\\n])*"?|'(?:\\.|[^'\\\n])*'?|`(?:\\.|[^`\\\n])*`?)|(?<number>\b(?:0x[\da-f]+|\d+(?:\.\d+)?)\b)|<\/?[a-z][\w-]*|\b(?:abstract|as|async|await|begin|bool|break|by|case|catch|class|commit|const|continue|create|def|delete|else|end|enum|export|false|finally|for|foreach|from|function|if|import|in|insert|int|interface|into|is|join|let|namespace|new|null|on|order|private|protected|public|return|rollback|select|set|static|string|switch|table|this|throw|transaction|true|try|type|update|using|values|var|void|where|while|with)\b/gi;
  function highlight(code, language) {
    if (language === 'diff' || language === 'patch') return diffHtml(code);
    if (/^(?:text|txt|plaintext|log|output)$/.test(language)) return escapeHtml(code);
    let html = '', offset = 0;
    for (const match of code.matchAll(syntax)) {
      const kind = match.groups.comment ? 'comment' : match.groups.string ? 'string' : match.groups.number ? 'number' : 'keyword';
      html += escapeHtml(code.slice(offset, match.index)) + `<span class="response-${kind}">${escapeHtml(match[0])}</span>`;
      offset = match.index + match[0].length;
    }
    return html + escapeHtml(code.slice(offset));
  }

  function cells(line) {
    const row = line.trim().replace(/^\||(?<!\\)\|$/g, '').replace(/`[^`]+`/g, code => code.replaceAll('|', '\\|'));
    return row.split(/(?<!\\)\|/).map(cell => cell.trim().replaceAll('\\|', '|'));
  }

  function tableRow(values, tag, dividers) {
    return '<tr>' + values.map((value, index) => {
      const d = dividers[index] || '';
      const align = d.endsWith(':') ? (d.startsWith(':') ? 'text-center' : 'text-end') : 'text-start';
      return `<${tag} class="${align}">${prose(value)}</${tag}>`;
    }).join('') + '</tr>';
  }

  function markdownHtml(text) {
    const rows = String(text ?? '').replace(/\r\n?/g, '\n').replace(/[\u0000\u0001]/g, '\ufffd').split('\n');
    const blocks = [];
    const fenceStart = /^ {0,3}(`{3,}|~{3,})\s*(\S*)/;
    let start = 0;
    function flush(end) {
      if (start < end) blocks.push(prose(rows.slice(start, end).join('\n')));
    }
    for (let i = 0; i < rows.length;) {
      const fence = fenceStart.exec(rows[i]);
      if (fence) {
        flush(i);
        const first = ++i;
        while (i < rows.length && !(rows[i].trim().startsWith(fence[1]) && /^ {0,3}(`+|~+)\s*$/.test(rows[i]))) i++;
        const code = highlight(rows.slice(first, i).join('\n'), fence[2].toLowerCase());
        blocks.push(`<pre tabindex="0"><code>${code}</code></pre>`);
        start = ++i;
        continue;
      }
      if (rows[i].includes('|') && rows[i + 1]?.includes('|')) {
        const headings = cells(rows[i]);
        const dividers = cells(rows[i + 1]);
        if (headings.length === dividers.length && dividers.every(cell => /^:?-+:?$/.test(cell))) {
          flush(i);
          blocks.push('<div class="table-responsive" tabindex="0"><table class="table table-sm"><thead>',
            tableRow(headings, 'th', dividers), '</thead><tbody>');
          i += 2;
          while (i < rows.length && rows[i].includes('|') && !fenceStart.test(rows[i]))
            blocks.push(tableRow(cells(rows[i++]), 'td', dividers));
          blocks.push('</tbody></table></div>');
          start = i;
          continue;
        }
      }
      i++;
    }
    flush(rows.length);
    return blocks.join('');
  }

  window.AIThread.threadSourcePreview = {
    render(container, markdown, threadId = dialog.dataset.threadId) {
      container.innerHTML = markdownHtml(markdown);
      for (const code of container.querySelectorAll('code:not(pre code, a code)')) {
        const ref = parse(code.dataset.source || code.textContent);
        if (!ref) continue;
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'btn btn-link p-0 border-0 align-baseline thread-source-ref';
        button.setAttribute('aria-haspopup', 'dialog');
        button.setAttribute('aria-controls', dialog.id);
        if (code.dataset.source) button.title = code.dataset.source;
        code.replaceWith(button);
        button.append(code);
        button.onclick = () => open(threadId, ref, button);
      }
    }
  };
})();
