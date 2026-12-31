import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { delegatedThread, localOrigin, progressRows, ProgressMonitor, reportAdapter } from '../integrations/adapters/aithread-progress.mjs';

const id = 'dd0d9bab-82ee-4e01-a6e3-d829a1d9bc97';
const other = '2dacf7e1-f9c2-4a72-bfbc-763a2020b28e';
const at = ms => new Date(ms).toISOString();
const start = { threadId: id, project: 'Demo', createdAt: at(0), status: 'Planning', enabled: true, tasks: [],
  activity: { stageStartedAt: at(0), at: at(0), text: 'Reading source', detail: 'One.cs' } };
const text = (p, now, options) => progressRows(p, 80, { english: true, now, proxy: true, ...options }).map(row => row.text).join('\n');

test('one proxy anchor; fast answers do not flash; timers reflect work, not redraws', () => {
  assert.equal(text(start, 1999), '');
  assert.match(text(start, 2000), /Planner +Reading source · 2s/);
  assert.doesNotMatch(text(start, 4999), /One.cs|AIT ·/);
  assert.match(text(start, 5000), /One.cs/);
  assert.doesNotMatch(text(start, 29999), /Last activity/);
  assert.match(text(start, 30000), /Last activity 30s ago · One.cs/);
  assert.doesNotMatch(text({ ...start, activity: { ...start.activity, at: at(31000) } }, 32000), /Last activity/);
  assert.match(text({ ...start, activity: { ...start.activity, text: 'Switching', urgent: true } }, 100), /Switching/);
  assert.match(text({ ...start, status: 'AwaitingInput', activity: null }, 100), /Waiting for input/);
  for (const status of ['Failed', 'Cancelled', 'Completed']) {
    const closed = { ...start, status, completedAt: at(1700), planningMs: 1600, executionMs: 1400, activity: null };
    assert.equal(text(closed, 1800), '');
    assert.match(text({ ...closed, enabled: false }, 50000, { history: true }), new RegExp(`${status} · 1s`));
  }
});

test('performance belongs only to explicit history, does not add overlapping clocks and keeps small durations', () => {
  const performance = { metrics: [
    { stage: 'Planning', label: 'Model response', ms: 4200 },
    { stage: 'Planning', label: 'Planner queue', ms: 120 },
    { stage: 'Executing', label: 'Nodes used: 2' },
    { stage: 'Verifying', label: 'Unit tests', ms: 7000 }
  ], notes: ['Bottleneck: Unit tests · 50% of active time', 'Repeated identical file requests: 2/3 threads'] };
  const p = { ...start, status: 'Completed', planningMs: 5000, executionMs: 4000, verificationMs: 8000,
    totalMs: 14000, completedAt: at(72000), performance };
  const history = text({ ...p, enabled: false }, 100000, { history: true });
  assert.match(history, /Model response · 4s/);
  assert.match(history, /Planner queue · 120ms/);
  assert.match(history, /Nodes used: 2/);
  assert.match(history, /Bottleneck: Unit tests · 50% of active time/);
  assert.match(history, /Active time · 14s/);
  assert.match(history, /Completed · 1m12s/);
  const narrow = progressRows(p, 33, { history: true, english: true });
  assert.ok(narrow.every(row => row.text.length <= 33));
  assert.match(narrow.map(r => r.text).join(' '), /2\/3 threads/);
  assert.doesNotMatch(text({ ...p, status: 'Executing' }, 7000), /Model response|Bottleneck|Nodes used/);
  assert.equal(text(p, 100000), '');
});

test('early execution is not a completed plan; late fixes do not distort the original timeline', () => {
  const p = { ...start, tasks: [
    { key: 'T1', file: 'src/one/Config.cs', startedAt: at(0), completedAt: at(3000), status: 'Succeeded' },
    { key: 'T2', file: 'src/two/Config.cs', startedAt: at(2000), status: 'Running' },
    { key: 'T3', file: 'src/other/Pending.cs', status: 'Pending' }
  ] };
  const early = text(p, 5000);
  assert.match(early, /Parallel execution · 1 running · 1 succeeded/);
  assert.doesNotMatch(early, /✓|T3|1\/3/);
  const executing = { ...p, status: 'Executing', planningMs: 4000, plannedTasks: 3 };
  assert.match(text(executing, 5000), /1\/3 succeeded/);
  const checking = { ...executing, status: 'Verifying', executionMs: 5000, fixRounds: 1,
    tasks: [...p.tasks, { key: 'V1-1', file: 'Fix.cs', fix: true, startedAt: at(50000), status: 'Running' }],
    activity: { stageStartedAt: at(5000), at: at(50000), text: 'Fixing 2 findings' } };
  const rows = progressRows(checking, 40, { now: 52000, english: true });
  assert.ok(rows.every(r => r.text.length <= 40));
  assert.doesNotMatch(text(checking, 52000), /V1-1|Fix.cs/);
  const lines = progressRows(executing, 40, { now: 5000 }).filter(row => row.task).map(row => row.text);
  assert.match(lines[0], /one\/Config.cs/);
  assert.match(lines[1], /two\/Config.cs/);
  assert.ok(lines[0].indexOf('─') < lines[1].indexOf('─'));
});

test('only a real detached CLI result or continuing approval can bind a local thread', () => {
  const origin = 'http://localhost:55225';
  const result = { threadId: id, url: `${origin}/Thread/Detail/${id}` };
  const output = JSON.stringify(result);
  const chat = 'aithread chat -p - --detach --json';
  for (const cmd of [`${chat} <<'AIT_PROMPT'\nA brief\nAIT_PROMPT`, `@'\nA brief\n'@ | ${chat}`, `${chat} < "C:\\input file"`])
    assert.deepEqual(delegatedThread(cmd, output), { threadId: id, origin });
  assert.deepEqual(delegatedThread(chat, `AIT: Demo · pemindaian tertahan\n${output}\n\n[took 2.00s]`), { threadId: id, origin });
  assert.equal(delegatedThread(chat, `${output}\n${output}`), undefined);
  assert.equal(delegatedThread(`echo ${chat}`, output), undefined);
  assert.equal(delegatedThread(`${chat} && echo unsafe`, output), undefined);
  assert.equal(delegatedThread(chat, output.replace('localhost', 'localhost.example')), undefined);
  assert.equal(delegatedThread(chat, output.replace(id, other)), undefined);
  assert.equal(localOrigin('http://127.0.0.1:5225@other.example/'), undefined);
  assert.equal(localOrigin('http://127.0.0.1:65536/'), undefined);
  const approve = `aithread thread approve ${other} once --json`;
  assert.equal(delegatedThread(approve, output), undefined);
  assert.deepEqual(delegatedThread(approve, JSON.stringify({ ...result, continues: true })), { threadId: id, origin });
});

test('an open overlay reads measurements once at completion; a dismissed one never requests them', { timeout: 5000 }, async t => {
  const clients = new Map(), reads = [];
  const done = { ...start, status: 'Completed', planningMs: 3600, totalMs: 3600, completedAt: at(3600), activity: null };
  const server = createServer((req, res) => {
    const threadId = req.url.includes(id) ? id : other;
    if (req.url.endsWith('/stream')) {
      clients.set(threadId, res);
      res.writeHead(200, { 'content-type': 'text/event-stream' });
      res.write(`event: progress\ndata: ${JSON.stringify({ ...start, threadId })}\n\n`);
      return;
    }
    reads.push(threadId);
    res.end(JSON.stringify({ success: true, data: { ...done, threadId,
      performance: { metrics: [{ stage: 'Planning', label: 'Model response', ms: 3450 }], notes: [] } } }));
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  t.after(() => { server.closeAllConnections(); server.close(); });
  const origin = `http://127.0.0.1:${server.address().port}`;
  for (const threadId of [other, id]) {
    const controller = new AbortController();
    let render, ready, finished;
    const started = new Promise(resolve => { ready = resolve; });
    const stopped = new Promise(resolve => { finished = resolve; });
    const monitor = new ProgressMonitor({ settings: { english: true }, remember() {}, changed() {
      if (monitor.visible) ready();
      if (monitor.snapshot?.status === 'Completed' && (controller.signal.aborted ||
          render?.(80).some(row => row.text.includes('Model response · 3s')))) finished();
    } });
    t.after(() => monitor.stop());
    monitor.follow({ threadId, origin });
    await started;
    render = await monitor.history(undefined, controller.signal);
    if (threadId === other) controller.abort();
    clients.get(threadId).end(`event: progress\ndata: ${JSON.stringify({ ...done, threadId })}\n\n`);
    await stopped;
    render(42);
    render(70);
    monitor.stop();
  }
  assert.deepEqual(reads, [id]);
});

test('permission history loads restore details both on transition and when opened while waiting', { timeout: 5000 }, async t => {
  const reads = [];
  const waiting = { ...start, status: 'AwaitingInput', planningMs: 4000, activity: null };
  const restoreWarnings = ['12 unit tests not restored', 'UT-0001, UT-0002, UT-0003, UT-0004', 'Check the original working copy.'];
  let stream;
  const server = createServer((req, res) => {
    if (req.url.endsWith('/stream')) {
      stream = res;
      res.writeHead(200, { 'content-type': 'text/event-stream' });
      res.write(`event: progress\ndata: ${JSON.stringify(start)}\n\n`);
      return;
    }
    reads.push(req.url);
    res.end(JSON.stringify({ success: true, data: { ...waiting, restoreWarnings } }));
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  t.after(() => { server.closeAllConnections(); server.close(); });
  const origin = `http://127.0.0.1:${server.address().port}`;
  let ready, loaded, render;
  const started = new Promise(resolve => { ready = resolve; });
  const details = new Promise(resolve => { loaded = resolve; });
  const monitor = new ProgressMonitor({ settings: { english: true }, remember() {}, changed() {
    if (monitor.snapshot?.status === 'Planning') ready();
    if (render?.(30).some(row => row.text.includes('UT-0004'))) loaded();
  } });
  t.after(() => monitor.stop());
  monitor.follow({ threadId: id, origin });
  await started;
  const overlay = new AbortController();
  render = await monitor.history(undefined, overlay.signal);
  assert.deepEqual(reads, []);
  stream.end(`event: progress\ndata: ${JSON.stringify(waiting)}\n\n`);
  await details;
  assert.match(render(80).map(r => r.text).join('\n'), /Check the original working copy/);
  overlay.abort();
  const reopened = await monitor.history(undefined, new AbortController().signal);
  assert.equal(reopened(22).filter(row => row.tone === 'warning').slice(0, 2).map(row => row.text.trim()).join(' '), '!  12 unit tests not restored');
  assert.ok(reopened(30).some(row => row.text.includes('UT-0004')));
  assert.doesNotMatch(text({ ...waiting, restoreWarnings }, 5000), /UT-0001|not restored/);
  assert.deepEqual(reads, Array(2).fill(`/api/threads/${id}/progress?history=true&language=en`));
});

test('adapter load and connection evidence are distinct; only a matching progress frame carries proof', { timeout: 5000 }, async t => {
  const reports = [];
  let loaded, connected;
  const first = new Promise(resolve => { loaded = resolve; });
  const second = new Promise(resolve => { connected = resolve; });
  const server = createServer(async (req, res) => {
    if (req.url === '/api/progress/adapters') {
      let body = '';
      for await (const chunk of req) body += chunk;
      reports.push(JSON.parse(body));
      res.end('{}');
      if (reports.length === 1) loaded(); else connected();
      return;
    }
    assert.equal(req.headers['x-aithread-adapter'], 'omp');
    res.writeHead(200, { 'content-type': 'text/event-stream' });
    res.write(`id: ${id}\nevent: ping\ndata: {}\n\n`);
    res.end(`event: progress\r\ndata: ${JSON.stringify({ ...start, status: 'Completed' })}\r\nid: ${other}\r\n\r\n`);
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  t.after(() => { server.closeAllConnections(); server.close(); });
  const origin = `http://127.0.0.1:${server.address().port}`;
  reportAdapter('omp', origin);
  await first;
  const monitor = new ProgressMonitor({ cli: 'omp', settings: { english: true }, changed() {}, remember() {} });
  t.after(() => monitor.stop());
  monitor.follow({ threadId: id, origin });
  await second;
  assert.deepEqual(reports, [{ cli: 'omp', pid: process.pid }, { cli: 'omp', pid: process.pid, threadId: id, receipt: other }]);
});

test('concurrent sessions, reconnect, active and resumed history use the exact request and one subscription', { timeout: 7000 }, async t => {
  const seen = new Map();
  const send = (res, p) => res.write(`event: progress\r\ndata: ${JSON.stringify(p)}\r\n\r\n`);
  const snapshot = threadId => ({ ...start, threadId, createdAt: at(Date.now() - 10000) });
  const server = createServer((req, res) => {
    const path = req.url;
    const n = (seen.get(path) ?? 0) + 1;
    seen.set(path, n);
    const threadId = path.includes(id) ? id : other;
    if (path.startsWith('/api/progress/requests/')) return res.end(JSON.stringify({ success: true, data: threadId }));
    if (path.endsWith('/stream')) {
      res.writeHead(200, { 'content-type': 'text/event-stream' });
      send(res, snapshot(threadId));
      res.write('event: ping\ndata: {}\n\n');
      if (threadId === id && n === 1) res.end();
    } else {
      const performance = path.endsWith('/progress?history=true&language=en')
        ? { metrics: [{ stage: 'Planning', label: 'Model response', ms: 3500 }], notes: [] } : undefined;
      res.end(JSON.stringify({ success: true, data: { ...snapshot(threadId), status: 'Completed', planningMs: 4000, totalMs: 5000, performance } }));
    }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  t.after(() => { server.closeAllConnections(); server.close(); });
  const origin = `http://127.0.0.1:${server.address().port}`;
  function session() {
    const saved = [];
    let ready, ended;
    const active = new Promise(resolve => { ready = resolve; });
    const completed = new Promise(resolve => { ended = resolve; });
    const monitor = new ProgressMonitor({ settings: { english: true }, remember: (threadId, origin) => saved.push({ threadId, origin }),
      changed() {
        if (monitor.visible) ready();
        if (monitor.snapshot?.status === 'Completed') ended();
      } });
    t.after(() => monitor.stop());
    return { monitor, saved, active, completed };
  }
  const a = session(), b = session();
  a.monitor.request(id, `${origin}/v1`);
  b.monitor.request(other, origin);
  await Promise.all([a.active, b.active]);
  const signal = new AbortController().signal;
  const render = await b.monitor.history(undefined, signal);
  assert.ok(render(80).some(row => row.text.includes(other.slice(0, 8))));
  assert.equal(seen.get(`/api/threads/${other}/progress/stream`), 1);
  assert.equal(seen.has(`/api/threads/${other}/progress`), false);
  await a.completed;
  assert.equal(a.monitor.visible, false);
  assert.equal(b.monitor.visible, true);
  assert.deepEqual(a.saved, [{ threadId: id, origin }]);
  assert.deepEqual(b.saved, [{ threadId: other, origin }]);
  b.monitor.stop();
  const resumed = session();
  const replay = await resumed.monitor.history(a.saved[0], signal);
  assert.match(replay(80).at(-1).text, /Completed · 5s/);
  assert.ok(replay(60).some(row => row.text.includes('Model response · 3s')));
  assert.equal(seen.get(`/api/threads/${id}/progress?history=true&language=en`), 1);
  assert.match((await resumed.monitor.history(undefined, signal))(80)[0].text, /No AIT thread/);
});
