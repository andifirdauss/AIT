(() => {
  'use strict';
  const { diffHtml, isActiveStatus, t, threadSourcePreview } = window.AIThread;

  function append(parent, tag, className, text) {
    const node = document.createElement(tag);
    node.className = className;
    if (text) node.textContent = text;
    parent.append(node);
    return node;
  }

  function showChanges(container, tasks) {
    const changes = tasks.filter(task => task.diff || (task.filePath && [2, 'Succeeded'].includes(task.status)));
    if (!changes.length) return;
    const details = append(container, 'details', 'my-task-changes mb-2');
    append(details, 'summary', 'small fw-semibold', t('Lihat perubahan', 'View changes'));
    // A conversation can contain many turns. Format the diffs only when requested.
    details.addEventListener('toggle', () => {
      for (const task of changes) {
        const path = task.targetPath ? `${task.filePath} → ${task.targetPath}` : task.filePath;
        append(details, 'div', 'mono small mt-2 mb-1', path);
        if (task.diff) {
          const pre = append(details, 'pre', 'code-block');
          pre.tabIndex = 0;
          pre.innerHTML = diffHtml(task.diff);
        } else if (task.summary) append(details, 'div', 'small text-secondary', task.summary);
      }
    }, { once: true });
  }

  function render(container, id, detail) {
    if (!detail) return;
    const { status, planSummary } = detail.summary;
    // A resumed thread keeps the previous question in finalResponse until it finishes.
    if (isActiveStatus(status) || [0, 1, 2, 3, 7, 10].includes(status)) return;
    const tasks = detail.tasks || [];
    // A cancelled question retains its old prompt in the archived thread, not an actionable answer.
    const response = [6, 'Cancelled'].includes(status) ? null : detail.finalResponse?.trim() || planSummary?.trim();
    const failed = status === 'Failed' || status === 5;
    const error = detail.error?.trim() || (failed && tasks.find(task => task.error)?.error);
    if (response && response !== error) {
      const body = append(container, 'div', 'markdown-body my-task-response mb-2');
      threadSourcePreview.render(body, response, id);
    }
    if (error) append(container, 'div', 'pre-wrap text-danger mb-2', error);
    showChanges(container, tasks);
    const backups = append(container, 'details', 'my-task-changes mb-2');
    append(backups, 'summary', 'small fw-semibold', t('Cadangan file hasil AIT', 'AIT output file backups'));
    window.AIThread.threadArtifacts.mount(backups, id);
  }

  window.AIThread.myTaskResponse = { render };
})();
