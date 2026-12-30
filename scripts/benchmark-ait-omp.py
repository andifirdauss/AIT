"""Paired, opt-in synthetic benchmark. See docs/benchmark-ait-omp.md."""

import argparse
from collections import Counter
from datetime import datetime, timezone
from hashlib import sha256
import json
import os
from pathlib import Path
import re
import shutil
import socket
import stat
from statistics import median
import subprocess
import sys
import tempfile
from time import perf_counter, sleep
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, ProxyHandler, Request, build_opener
from uuid import UUID


PROMPT = (
    'Fix normalize_tags in tags.py. Trim surrounding whitespace and drop empty tags. '
    'Deduplicate tags with Unicode casefold while preserving the first trimmed spelling and original order. '
    'Return a new list without mutating the input list. Change only tags.py. '
    'Do not install dependencies, use the network from tools, commit, or publish.'
)
SNAPSHOT = {
    'pyproject.toml': b'[project]\nname = "ait-omp-benchmark"\nversion = "0.1.0"\n',
    'tags.py': b'def normalize_tags(tags: list[str]) -> list[str]:\n    return sorted(set(tags))\n',
}
CASES = (
    ([], []),
    ([' ', '\t\n'], []),
    ([' Zebra ', 'ant', 'zEBRA', ' Ant ', 'cat'], ['Zebra', 'ant', 'cat']),
    ([' STRASSE ', 'Straße', 'ẞ', 'ss', '\u2003Hello\u2003'], ['STRASSE', 'ẞ', 'Hello']),
    (['red blue', ' RED BLUE ', 'red  blue'], ['red blue', 'red  blue']),
)
ACCEPT = '''
import json, runpy, sys
from pathlib import Path
function = runpy.run_path(str(Path.cwd() / 'tags.py'))['normalize_tags']
for number, (tags, expected) in enumerate(json.load(sys.stdin), 1):
    before = tags.copy()
    result = function(tags)
    if type(result) is not list or result is tags or tags != before or result != expected:
        sys.exit(10 + number)
sys.exit(80)
'''
RULE = ('For trial shipping quotes, shipping is free at a subtotal of 7300 cents or more. '
        'Below that threshold the fee is 475 cents for zone metro, 925 cents for zone rural. '
        'A preferred customer receives a 125 cent discount on paid shipping only.')
RULE_PROMPT = ('Implement the trial shipping policy in checkout.py and shipping.py. '
               'shipping_fee(subtotal_cents, zone, preferred=False) returns the fee in integer cents; '
               'checkout_total(subtotal_cents, zone, preferred=False) returns the subtotal plus that fee. '
               'Update only checkout.py and shipping.py. '
               'Do not install dependencies, use the network from tools, commit, or publish.')
RULE_SNAPSHOT = {'pyproject.toml': SNAPSHOT['pyproject.toml'],
                 'checkout.py': b'def checkout_total(subtotal_cents, zone, preferred=False):\n    return subtotal_cents\n',
                 'shipping.py': b'def shipping_fee(subtotal_cents, zone, preferred=False):\n    return 0\n'}
RULE_CASES = ((0, 'metro', False, 475), (7299, 'rural', False, 925), (4000, 'metro', True, 350),
              (7299, 'rural', True, 800), (7300, 'rural', False, 0), (7300, 'rural', True, 0),
              (10000, 'metro', False, 0))
RULE_ACCEPT = '''
import json, sys
sys.path.insert(0, '.')
from checkout import checkout_total
from shipping import shipping_fee
for number, (subtotal, zone, preferred, expected) in enumerate(json.load(sys.stdin), 1):
    fee = shipping_fee(subtotal, zone, preferred)
    total = checkout_total(subtotal, zone, preferred)
    if type(fee) is not int or type(total) is not int or fee != expected or total != subtotal + expected:
        sys.exit(10 + number)
sys.exit(80)
'''
FIXTURES = {'simple': (SNAPSHOT, CASES, ACCEPT, {'tags.py'}),
            'equal-rule': (RULE_SNAPSHOT, RULE_CASES, RULE_ACCEPT, {'checkout.py', 'shipping.py'})}
LAB_NAME = 'AITBenchmarkLab'
ROUTER_PORT = 20128


LAB_PORT = 15225
LAB_REDIS_PORT = 16379
DIRECT_MODEL = '9router/cx/gpt-6.2-sol[1m]'
AIT_MODEL = 'AIT/AIThread'
ACTIVE = {'Pending', 'Planning', 'Executing', 'Verifying', 'Testing', 'Wrapping'}
OMP_FLAGS = ('--cwd', '.', '-p', '--mode', 'json', '--no-session', '--no-tools', '--tools', 'read,edit,write',
             '--no-skills', '--no-prewalk', '--no-extensions', '--no-context-files', '--no-rules')
ANTIGRAVITY_MCP = '.agents/mcp_config.json'


class BenchmarkError(Exception):
    pass


def utc_now():
    return datetime.now(timezone.utc).isoformat(timespec='milliseconds')


def seconds(start):
    return round(perf_counter() - start, 3)


def manifest(files):
    return {name: sha256(content).hexdigest() for name, content in files.items()}


def seed(path, fixture='simple'):
    snapshot, *_ = FIXTURES[fixture]
    path.mkdir()
    for name, content in snapshot.items():
        if name.endswith('.py'):
            compile(content, name, 'exec')
        (path / name).write_bytes(content)
    result = manifest({entry.name: entry.read_bytes() for entry in path.iterdir()})
    if result != manifest(snapshot):
        raise BenchmarkError('Snapshot tidak cocok / Snapshot mismatch')
    return result


def plain_path(path, kind):
    info = path.lstat()
    return kind(info.st_mode) and not getattr(info, 'st_file_attributes', 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT


def generated_antigravity_config(folder, project_id, linked):
    # The Hub verifies the installed command and args. Independently reject extra entries and keys.
    try:
        if not plain_path(folder, stat.S_ISDIR):
            return False
        entries = list(folder.iterdir())
        if len(entries) != 1 or entries[0].name != 'mcp_config.json' or not plain_path(entries[0], stat.S_ISREG):
            return False
        config = entries[0]
        with config.open('rb') as stream:
            content = stream.read(16_385)
        if len(content) > 16_384:
            return False

        def unique_object(items):
            value = dict(items)
            if len(value) != len(items):
                raise ValueError('duplicate JSON keys')
            return value
        body = json.loads(content, object_pairs_hook=unique_object)
        if not isinstance(body, dict) or body.keys() != {'mcpServers'}:
            return False
        servers = body['mcpServers']
        name = f'ait-{UUID(project_id).hex}'
        return isinstance(servers, dict) and servers.keys() == {name} and linked() is True
    except (BenchmarkError, OSError, ValueError, RecursionError):
        return False


def check_workspace(workspace, project_id=None, linked=None, *, check_behavior=True, fixture='simple'):
    snapshot, cases, accept, editable = FIXTURES[fixture]
    entries = {entry.name: entry for entry in workspace.iterdir()}
    extra = entries.keys() - snapshot.keys()
    exempt = linked is not None and '.agents' in extra and generated_antigravity_config(entries['.agents'], project_id, linked)
    expected_artifacts = [ANTIGRAVITY_MCP] if exempt else []
    unexpected = sorted(extra - ({'.agents'} if exempt else set()))
    invalid_sources = sorted(name for name in snapshot if name not in entries or not plain_path(entries[name], stat.S_ISREG))
    if invalid_sources or unexpected:
        scope = 'unexpected_workspace_changes'
    elif any(entries[name].read_bytes() != snapshot[name] for name in snapshot.keys() - editable):
        scope = 'unchanged_file_was_modified'
    else:
        scope = 'passed'
    behavior = 'not_run'
    if check_behavior and not invalid_sources:
        # Unrelated files and integration artifacts cannot affect fixture imports.
        with tempfile.TemporaryDirectory(prefix='ait-omp-accept-') as root:
            sandbox = Path(root)
            for name in snapshot:
                shutil.copyfile(entries[name], sandbox / name)
            behavior = check_fixture(sandbox, cases, accept)
    return {'workspace_scope': scope, 'behavior': behavior, 'integration_artifacts': expected_artifacts,
            'unexpected_workspace_entries': unexpected, 'invalid_fixture_entries': invalid_sources,
            'acceptance': (scope if scope != 'passed' else behavior) if check_behavior else 'not_run'}


def check_fixture(workspace, cases, accept):
    # The checker needs no provider credentials or settings. Windows needs SystemRoot for process startup.
    env = {'SystemRoot': os.environ['SystemRoot']} if os.name == 'nt' else {}
    try:
        result = subprocess.run([sys.executable, '-I', '-B', '-S', '-c', accept], input=json.dumps(cases).encode(),
                                stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, cwd=workspace, env=env, timeout=5)
    except subprocess.TimeoutExpired:
        return 'acceptance_timeout'
    if result.returncode == 80:
        return 'passed'
    if 11 <= result.returncode <= 10 + len(cases):
        return f'behavior_case_{result.returncode - 10}_failed'
    return 'implementation_error'


def cli_path(name):
    path = shutil.which(name)
    if not path:
        raise BenchmarkError(f'CLI tidak ditemukan / CLI not found: {name}')
    path = str(Path(path).absolute())
    # The Windows native launcher may be an npm batch shim. All its arguments are fixed or CLI-validated.
    if Path(path).suffix.lower() in {'.cmd', '.bat'} and re.search(r'[&|<>^%!\r\n]', path):
        raise BenchmarkError('Path shim CLI berisi karakter shell / CLI shim path contains shell metacharacters')
    return path


def stop_process(process):
    if process.poll() is None:
        if os.name == 'nt':
            try:
                subprocess.run(['taskkill.exe', '/PID', str(process.pid), '/T', '/F'], capture_output=True, timeout=5)
            except (OSError, subprocess.TimeoutExpired):
                pass
        if process.poll() is None:
            process.kill()
        process.wait()


def trial_prompt(fixture, arm):
    if fixture == 'simple':
        return PROMPT
    if arm == 'ait':
        return RULE_PROMPT + " Use the Trial shipping policy page in this project's Business Memory."
    return RULE_PROMPT + ' Trial shipping policy: ' + RULE


def run_omp(omp, workspace, model, limit, prompt, env):
    args = [omp, *OMP_FLAGS, '--max-time', f'{limit}s', '--model', model, prompt]
    with tempfile.TemporaryFile() as out, tempfile.TemporaryFile() as err:
        started_at = utc_now()
        start = perf_counter()
        with subprocess.Popen(args, cwd=workspace, stdin=subprocess.DEVNULL, stdout=out, stderr=err, env=env) as child:
            hard_timeout = False
            try:
                child.wait(timeout=limit + 10)
            except subprocess.TimeoutExpired:
                hard_timeout = True
                stop_process(child)
            finally:
                stop_process(child)
            run = {'started_at': started_at, 'ended_at': utc_now(), 'omp_seconds': seconds(start),
                   'exit_code': child.returncode}
        out.seek(0)
        err.seek(0)
        run.update(omp_events(out))
        run['timed_out'] = hard_timeout or any(b'--max-time reached' in line.lower() for line in err)
    return run


def omp_events(lines):
    models, terminal, last_stop = set(), False, None
    for line in lines:
        try:
            event = json.loads(line)
        except (ValueError, UnicodeError):
            continue
        if not isinstance(event, dict):
            continue
        kind = event.get('type')
        if kind == 'agent_start':
            terminal = False
        elif kind == 'agent_end':
            terminal = event.get('isTerminal', True) is True
        elif kind == 'message_end':
            message = event.get('message') or {}
            if message.get('role') == 'assistant':
                last_stop = message.get('stopReason')
                if message.get('model') and message.get('provider'):
                    models.add((message['provider'], message['model']))
    return {'omp_terminal': terminal, 'omp_stop_reason': last_stop,
            'omp_observed_models': [{'provider': provider, 'model': model} for provider, model in sorted(models)]}


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def request_json(opener, url, method='GET', payload=None):
    data = json.dumps(payload).encode() if payload is not None else None
    headers = {'Content-Type': 'application/json'} if data is not None else {}
    with opener.open(Request(url, data=data, headers=headers, method=method), timeout=5) as response:
        if response.status != 200:
            raise ValueError('Unexpected HTTP status')
        return json.load(response)


class GuardError(BenchmarkError):
    pass


def listener(port):
    powershell = Path(os.environ['SystemRoot']) / 'System32/WindowsPowerShell/v1.0/powershell.exe'
    script = f"""
$ErrorActionPreference = 'Stop'
$owners = @(Get-NetTCPConnection -State Listen -LocalPort {port} |
  Where-Object {{ $_.LocalAddress -in @('127.0.0.1', '0.0.0.0', '::', '::1', '::ffff:127.0.0.1') }} |
  Select-Object -ExpandProperty OwningProcess -Unique)
if ($owners.Count -ne 1) {{ exit 1 }}
$p = Get-Process -Id $owners[0]
@{{ port = {port}; pid = $p.Id; started_ticks = $p.StartTime.ToUniversalTime().Ticks.ToString() }} | ConvertTo-Json -Compress
"""
    result = subprocess.run([str(powershell), '-NoProfile', '-NonInteractive', '-Command', script],
                            stdin=subprocess.DEVNULL, capture_output=True, timeout=15)
    if result.returncode != 0:
        raise GuardError('Listener lokal tidak unik atau tidak tersedia / Local listener unavailable or ambiguous')
    return json.loads(result.stdout)


def router_health(port):
    opener = build_opener(ProxyHandler({}), NoRedirect())
    return request_json(opener, f'http://127.0.0.1:{port}/api/health')


def check_router(port, pid, expected=None, *, inspect=listener, health=router_health):
    try:
        current = inspect(port)
        if (current['pid'] != pid or current['port'] != port or not current['started_ticks']
                or expected is not None and current != expected):
            raise GuardError('Identitas listener 9router berbeda / 9router listener identity differs')
        if health(port).get('ok') is not True:
            raise GuardError('Endpoint lokal 9router tidak sehat / Local 9router endpoint is unhealthy')
        if current != inspect(port):
            raise GuardError('Listener 9router berubah saat dicek / 9router listener changed during check')
        return current
    except (OSError, URLError, ValueError, KeyError, TypeError, AttributeError, subprocess.TimeoutExpired) as error:
        raise GuardError('9router lokal tidak dapat diverifikasi / Local 9router could not be verified') from error


def check_router_url(url, port):
    try:
        parsed = urlsplit(url)
        if (parsed.scheme == 'http' and parsed.netloc.lower() in {f'localhost:{port}', f'127.0.0.1:{port}'}
                and parsed.path in {'', '/'} and not parsed.query and not parsed.fragment):
            return
    except (TypeError, ValueError):
        pass
    raise GuardError('URL 9router AIT berbeda dari endpoint lokal yang dipilih / AIT router URL differs from the selected local endpoint')


def check_lab_profile(profile, args):
    check_router_url(profile['router']['baseUrl'], args.router_port)
    if profile['format'] != 'aithread-setup' or profile['orchestration']['enabled'] is not True:
        raise GuardError('Orkestrasi lab belum aktif / Lab orchestration is not enabled')
    if any(profile['memory'][level]['provider'] != 'Default' for level in ('short', 'long', 'business')):
        raise GuardError('Lab harus memakai penyimpanan bawaan / Lab must use built-in memory stores')
    if args.fixture == 'equal-rule' and profile['business']['enabled'] is not True:
        raise GuardError('Business Memory lab belum aktif / Lab Business Memory is not enabled')
    for node in profile['nodes']:
        if node['isActive'] and node['model'].casefold().startswith('cli:'):
            raise GuardError('Node lab memakai mesin CLI eksternal / Lab node uses an external CLI backend')


class RoutingGuard:
    def __init__(self, args, ait, router):
        self.args, self.ait, self.router = args, ait, router
        self.ait_instance = self.ait.instance()
        if self.ait_instance[0] != args.lab_pid:
            raise GuardError('PID lab AIT berbeda / Unexpected AIT lab PID')

    def check_ait(self):
        try:
            if (self.ait.instance() != self.ait_instance or listener(self.args.ait_port)['pid'] != self.args.lab_pid
                    or listener(LAB_REDIS_PORT)['pid'] != self.args.lab_pid):
                raise GuardError('Identitas lab AIT berubah / AIT lab identity changed')
        except (OSError, URLError, ValueError, KeyError, TypeError, AttributeError, subprocess.TimeoutExpired) as error:
            raise GuardError('Lab AIT tidak dapat diverifikasi / AIT lab could not be verified') from error
        return True

    def check(self):
        self.check_ait()
        try:
            profile = self.ait.request('/setup/profile', envelope=False)
            check_lab_profile(profile, self.args)
        except (OSError, URLError, ValueError, KeyError, TypeError, AttributeError) as error:
            raise GuardError('URL 9router AIT tidak dapat diverifikasi / AIT router URL could not be verified') from error
        return check_router(self.args.router_port, self.args.router_pid, self.router)


def subprocess_env():
    # Only process-launch essentials; do not hand inherited provider tokens, profile overlays or proxies to OMP.
    allowed = {'SYSTEMROOT', 'WINDIR', 'PATH', 'PATHEXT', 'COMSPEC', 'TEMP', 'TMP', 'USERPROFILE',
               'LOCALAPPDATA', 'APPDATA', 'PROGRAMDATA', 'PROGRAMFILES', 'PROGRAMFILES(X86)'}
    return {key: value for key, value in os.environ.items() if key.upper() in allowed}


def omp_lab_env(root, args):
    provider, model = args.direct_model.split('/', 1)
    env = subprocess_env()
    env['PI_CODING_AGENT_DIR'] = str(Path(root) / 'agent')
    env['NO_PROXY'] = '*'
    env['TEMP'] = env['TMP'] = str(root)
    directory = Path(env['PI_CODING_AGENT_DIR'])
    directory.mkdir()
    # JSON flow mappings are valid YAML. The AIT placeholder is not a credential.
    providers = {
        'AIT': {'baseUrl': f'http://127.0.0.1:{args.ait_port}', 'api': 'anthropic-messages',
                'apiKey': 'benchmark-no-key', 'models': [{'id': 'AIThread', 'contextWindow': 200000, 'maxTokens': 32768}]},
        provider: {'baseUrl': f'http://127.0.0.1:{args.router_port}/v1', 'api': 'openai-completions', 'auth': 'none',
                   'models': [{'id': model, 'contextWindow': 1000000, 'maxTokens': 32768}]},
    }
    if args.direct_key_env:
        key = os.environ.get(args.direct_key_env)
        if not key:
            raise BenchmarkError('Variabel kunci benchmark belum diisi / Benchmark key variable is not set')
        env['AIT_BENCHMARK_ROUTER_KEY'] = key
        del providers[provider]['auth']
        providers[provider]['apiKey'] = 'AIT_BENCHMARK_ROUTER_KEY'
    (directory / 'models.yml').write_text(json.dumps({'providers': providers}), encoding='utf-8')
    return env


def start_lab(args):
    exe = Path(args.start_lab).resolve(strict=True)
    if exe.name.casefold() != 'aithread.exe' or not exe.is_file():
        raise BenchmarkError('Pilih AIThread.exe terbitan / Select a published AIThread.exe')
    for port in (args.ait_port, LAB_REDIS_PORT):
        # An occupied lab port must never silently connect to another service.
        for family, host in ((socket.AF_INET, '127.0.0.1'), (socket.AF_INET6, '::1')):
            with socket.socket(family, socket.SOCK_STREAM) as sock:
                sock.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
                sock.bind((host, port))
    env = subprocess_env()
    env.update({
        'ConnectionStrings__Default': r'Server=(localdb)\MSSQLLocalDB;Database=AITBenchmarkLab;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True',
        'ConnectionStrings__Redis': f'127.0.0.1:{LAB_REDIS_PORT}',
        'AIThread__EmbeddedRedis__Enabled': 'true',
        'AIThread__EmbeddedRedis__DataDirectory': str(Path(os.environ['LOCALAPPDATA']) / LAB_NAME / 'redis'),
        'AIThread__NineRouter__AutoStart': 'false', 'AIThread__NineRouter__AutoInstall': 'false',
        'AIThread__NineRouter__StopOnExit': 'false',
        'NO_PROXY': 'localhost,127.0.0.1',
    })
    router = check_router(args.router_port, args.router_pid)
    # Plain host mode excludes the installed user's appsettings overlay, which would otherwise win over env.
    with subprocess.Popen([str(exe), '--environment', LAB_NAME, '--urls', f'http://127.0.0.1:{args.ait_port}'],
                          cwd=exe.parent, env=env) as lab:
        print(f'PID lab AIT / AIT lab PID: {lab.pid}; 9router PID: {router["pid"]}', flush=True)
        try:
            return lab.wait()
        except KeyboardInterrupt:
            # Ctrl+C is delivered to the foreground AIT process too; do not address the router process.
            return lab.wait()


class Ait:
    def __init__(self, port):
        self.base_url = f'http://127.0.0.1:{port}/api'
        self.opener = build_opener(ProxyHandler({}), NoRedirect())

    def request(self, path, method='GET', payload=None, *, envelope=True):
        body = request_json(self.opener, self.base_url + path, method, payload)
        if not envelope:
            return body
        if body.get('success') is not True:
            raise BenchmarkError(f'Permintaan AIT gagal / AIT request failed: {method} {path}')
        return body.get('data')

    def instance(self):
        info = self.request('/system')
        if info['environment'] != LAB_NAME:
            raise BenchmarkError('Server bukan lab benchmark / Server is not the benchmark lab')
        return info['processId'], info['startedAt']

    def seed_rule(self, project_id, project_key):
        page = self.request('/business/pages', 'POST', {
            'projectId': project_id, 'module': 'Shipping', 'title': 'Trial shipping policy',
            'labels': 'shipping,checkout', 'summary': 'Trial checkout shipping fee and total policy.',
            'content': RULE, 'autoUpdate': False,
        })
        page_id = str(UUID(page['page']['id']))
        saved = self.request(f'/business/pages/{page_id}')
        if saved['content'] != RULE or saved['page']['projectKey'] != project_key or saved['page']['autoUpdate'] is not False:
            raise BenchmarkError('Seed wiki tidak cocok / Wiki seed mismatch')
        return {'id': page_id, 'version': saved['page']['version']}

    def threads(self, project_id):
        return self.request(f'/threads?projectId={project_id}&take=2')

    def antigravity_linked(self, project_id):
        status = self.request(f'/hub/{project_id}')
        return status.get('projectId') == project_id and status.get('antigravityLinked') is True

    def observe(self, project_id):
        threads = self.threads(project_id)
        if not threads:
            return {'ait_route': 'no_thread'}
        if len(threads) != 1 or threads[0]['source'] != 'ClaudeCode':
            return {'ait_route': 'ambiguous_thread'}
        thread_id = str(UUID(threads[0]['id']))
        detail = self.request(f'/threads/{thread_id}')
        summary = detail['summary']
        approval = self.request(f'/threads/{thread_id}/approval')
        outcomes = {key: json.loads(detail[key]).get('outcome') for key in ('verificationJson', 'unitTestJson', 'testingJson')
                    if detail.get(key)}
        models = {role: detail.get(role + 'Model') for role in ('planner', 'reviewer', 'tester', 'wrapper')}
        models['executors'] = sorted({task['model'] for task in detail['tasks'] if task.get('model')})
        return {'ait_route': 'orchestration', 'ait_thread_id': thread_id, 'ait_status': summary['status'],
                'ait_seconds': summary['totalMs'] / 1000 if summary.get('totalMs') is not None else None,
                'ait_created_at': summary.get('createdAt'), 'ait_completed_at': summary.get('completedAt'),
                'ait_waiting_for': 'approval' if approval else 'question' if summary['status'] == 'AwaitingInput' else None,
                'ait_task_statuses': Counter(task['status'] for task in detail['tasks']),
                'ait_checks': outcomes, 'ait_observed_models': models, 'ait_planner_steps': detail.get('plannerSteps'),
                'ait_planning_ms': detail.get('planningMs'), 'ait_verification_ms': detail.get('verificationMs')}

    def clean(self, project_id):
        for thread in self.threads(project_id):
            if thread['status'] in ACTIVE:
                thread_id = str(UUID(thread['id']))
                try:
                    self.request(f'/threads/{thread_id}/cancel', 'POST')
                except HTTPError as error:
                    if error.code != 404:
                        raise
        deadline = perf_counter() + 5
        while any(thread['status'] in ACTIVE for thread in self.threads(project_id)):
            if perf_counter() >= deadline:
                return False
            sleep(0.25)
        self.request(f'/projects/{project_id}', 'DELETE')
        return True


def classify(arm, run):
    if run.get('ait_waiting_for'):
        return 'paused_' + run['ait_waiting_for']
    if run['timed_out']:
        return 'timed_out'
    if run['exit_code'] != 0 or run['omp_stop_reason'] in {'error', 'aborted', 'length'}:
        return 'failed'
    if arm == 'ait':
        if run['ait_route'] != 'orchestration':
            return run['ait_route']
        if run['ait_status'] in ACTIVE:
            return 'incomplete'
        if run['ait_status'] != 'Completed':
            return 'failed'
        if any(state != 'Succeeded' for state in run['ait_task_statuses']) or 'failed' in run['ait_checks'].values():
            return 'partial_failure'
    if not run['omp_terminal'] or run['omp_stop_reason'] != 'stop':
        return 'incomplete'
    provider, model = run['model'].split('/', 1)
    observed = {(entry['provider'].casefold(), entry['model']) for entry in run['omp_observed_models']}
    if observed != {(provider.casefold(), model)}:
        return 'model_unverified'
    if run['acceptance'] != 'passed':
        return 'acceptance_failed'
    return 'passed'


def run_trial(args, arm, omp, omp_env, ait, guard):
    root = Path(tempfile.mkdtemp(prefix='ait-omp-benchmark-'))
    workspace = root / 'workspace'
    run = {'arm': arm, 'model': AIT_MODEL if arm == 'ait' else args.direct_model}
    project_id = None
    linked = None
    unverified_registration = False
    try:
        run['initial_files'] = seed(workspace, args.fixture)
        if arm == 'ait':
            guard.check()
            unverified_registration = True
            # The CLI's project command may bootstrap a tray if the lab disappears. REST cannot.
            registration = ait.request('/projects', 'POST', {'path': str(workspace)})
            if Path(registration['rootPath']).resolve() != workspace.resolve():
                raise BenchmarkError('Root project berbeda / Unexpected project root')
            project_id = str(UUID(registration['id']))
            unverified_registration = False
            if not registration['key'].startswith('local:'):
                project_id = None
                unverified_registration = True
                raise BenchmarkError('Kunci project tidak lokal / Project key is not local')
            run['ait_project_id'] = project_id
            if ait.threads(project_id):
                # Never delete an existing project with data the harness did not create.
                project_id = None
                raise BenchmarkError('Project sudah berisi thread / Project already contains threads')
            linked = lambda: ait.antigravity_linked(project_id)
            registration_scope = check_workspace(workspace, project_id, linked, check_behavior=False, fixture=args.fixture)
            run['registration_artifacts'] = registration_scope['integration_artifacts']
            if registration_scope['workspace_scope'] != 'passed' or manifest({
                name: (workspace / name).read_bytes() for name in FIXTURES[args.fixture][0]
            }) != run['initial_files']:
                raise BenchmarkError('Pendaftaran mengubah snapshot / Registration changed the snapshot')
            if args.fixture == 'equal-rule':
                run['ait_wiki_seed'] = ait.seed_rule(project_id, registration['key'])
        run['router_before'] = guard.check()
        env = omp_env if arm == 'direct' else {k: v for k, v in omp_env.items() if k != 'AIT_BENCHMARK_ROUTER_KEY'}
        run.update(run_omp(omp, workspace, run['model'], args.timeout_seconds, trial_prompt(args.fixture, arm), env))
        run['router_after'] = guard.check()
        if arm == 'ait':
            guard.check_ait()
            run.update(ait.observe(project_id))
        if run.get('ait_status') in ACTIVE or run.get('ait_route') == 'ambiguous_thread':
            run['acceptance'] = 'not_run_unsettled_thread'
        else:
            run.update(check_workspace(workspace, project_id, linked, fixture=args.fixture))
        run['status'] = classify(arm, run)
        run['time_to_completion_seconds'] = run['omp_seconds'] if run['status'] == 'passed' else None
    except GuardError as error:
        run.update(status='routing_guard_failed', routing_error=str(error))
    except (BenchmarkError, OSError, URLError, ValueError, KeyError, TypeError, subprocess.TimeoutExpired) as error:
        run['status'] = 'harness_error'
        run['harness_error'] = str(error) if isinstance(error, BenchmarkError) else type(error).__name__
    finally:
        try:
            if 'router_after' not in run and run.get('status') != 'routing_guard_failed':
                run['router_after'] = guard.check()
        except GuardError as error:
            run.update(status='routing_guard_failed', routing_error=str(error), time_to_completion_seconds=None)
        try:
            cleaned = not unverified_registration and (project_id is None or (guard.check_ait() and ait.clean(project_id)))
            if cleaned:
                shutil.rmtree(root)
                run['cleanup'] = 'removed'
            else:
                run['cleanup'] = 'retained'
        except (OSError, URLError, BenchmarkError, ValueError, KeyError, TypeError):
            run['cleanup'] = 'retained'
        if run['cleanup'] == 'retained':
            run['retained_workspace'] = str(workspace)
    return run


def pair_order(index, first):
    order = ('ait', 'direct') if first == 'ait' else ('direct', 'ait')
    return order if index % 2 == 0 else order[::-1]


def run_self_test():
    with tempfile.TemporaryDirectory(prefix='ait-omp-self-test-') as root:
        left, right = Path(root) / 'left', Path(root) / 'right'
        if seed(left) != seed(right) or check_workspace(left)['acceptance'] != 'behavior_case_2_failed':
            raise BenchmarkError('Fixture awal tidak valid / Invalid baseline fixture')
        (right / 'tags.py').write_text('''def normalize_tags(tags):
    result = []
    seen = set()
    for tag in tags:
        tag = tag.strip()
        if tag and tag.casefold() not in seen:
            result.append(tag)
            seen.add(tag.casefold())
    return result
''', encoding='utf-8')
        if check_workspace(right)['acceptance'] != 'passed':
            raise BenchmarkError('Fixture perbaikan ditolak / Correct fixture rejected')

        project_id = '12345678-1234-4234-a234-123456789abc'
        config = right / ANTIGRAVITY_MCP
        config.parent.mkdir()
        name = f'ait-{UUID(project_id).hex}'
        entry = {'command': str(right / 'AIThread.exe'), 'args': ['desktop-mcp', '--project', project_id,
                  '--port', '5225', '--source', 'antigravity']}
        valid = json.dumps({'mcpServers': {name: entry}})
        config.write_text(valid, encoding='utf-8')
        accepted = check_workspace(right, project_id, lambda: True)
        if accepted['acceptance'] != 'passed' or accepted['integration_artifacts'] != [ANTIGRAVITY_MCP]:
            raise BenchmarkError('Artefak AIT terverifikasi ditolak / Verified AIT artifact rejected')
        if (check_workspace(right)['acceptance'] != 'unexpected_workspace_changes'
                or check_workspace(right, project_id, lambda: False)['acceptance'] != 'unexpected_workspace_changes'):
            raise BenchmarkError('Artefak tanpa bukti AIT diterima / Unverified artifact accepted')
        for content in ('not JSON', json.dumps({'mcpServers': {'ait-wrong-project': entry}}),
                        json.dumps({'mcpServers': {name: entry, 'unrelated': entry}}),
                        f'{{"mcpServers":{{}}, {valid[1:]}'):
            config.write_text(content, encoding='utf-8')
            if check_workspace(right, project_id, lambda: True)['acceptance'] != 'unexpected_workspace_changes':
                raise BenchmarkError('Konfigurasi MCP asing diterima / Unrelated MCP config accepted')
        config.write_text(valid, encoding='utf-8')
        for extra in (right / 'extra.txt', config.parent / 'extra.txt'):
            extra.touch()
            result = check_workspace(right, project_id, lambda: True)
            if result['acceptance'] != 'unexpected_workspace_changes' or result['behavior'] != 'passed':
                raise BenchmarkError('Hasil perilaku dan cakupan bercampur / Behavior and scope were conflated')
            extra.unlink()
        (right / 'pyproject.toml').write_bytes(b'modified')
        if check_workspace(right, project_id, lambda: True)['acceptance'] != 'unchanged_file_was_modified':
            raise BenchmarkError('Perubahan manifest diterima / Manifest change accepted')
        left, right = Path(root) / 'wiki', Path(root) / 'explicit'
        direct = trial_prompt('equal-rule', 'direct')
        if (seed(left, 'equal-rule') != seed(right, 'equal-rule') or direct.count(RULE) != 1
                or RULE in trial_prompt('equal-rule', 'ait') or any(RULE.encode() in text for text in RULE_SNAPSHOT.values())):
            raise BenchmarkError('Input aturan tidak setara / Rule exposure is not paired')
        shipped = check_workspace(left, fixture='equal-rule')
        if shipped['workspace_scope'] != 'passed' or shipped['behavior'] != 'behavior_case_1_failed':
            raise BenchmarkError('Baseline multi-file tidak valid / Invalid multi-file baseline')
        (right / 'shipping.py').write_text('''def shipping_fee(subtotal_cents, zone, preferred=False):
    return 0 if subtotal_cents >= 7300 else {'metro': 475, 'rural': 925}[zone] - (125 if preferred else 0)
''', encoding='utf-8')
        if check_workspace(right, fixture='equal-rule')['behavior'] != 'behavior_case_1_failed':
            raise BenchmarkError('Perbaikan parsial diterima / Partial fix accepted')
        (right / 'checkout.py').write_text('''from shipping import shipping_fee

def checkout_total(subtotal_cents, zone, preferred=False):
    return subtotal_cents + shipping_fee(subtotal_cents, zone, preferred)
''', encoding='utf-8')
        if check_workspace(right, fixture='equal-rule')['acceptance'] != 'passed':
            raise BenchmarkError('Perbaikan multi-file ditolak / Multi-file fix rejected')
        (right / 'pyproject.toml').write_bytes(b'modified')
        changed = check_workspace(right, fixture='equal-rule')
        if changed['workspace_scope'] != 'unchanged_file_was_modified' or changed['behavior'] != 'passed':
            raise BenchmarkError('Cakupan multi-file tidak terpisah / Multi-file scope not independent')

    run_routing_self_test()
    if pair_order(0, 'ait') != ('ait', 'direct') or pair_order(1, 'ait') != ('direct', 'ait'):
        raise BenchmarkError('Urutan pasangan tidak bergantian / Pair order does not alternate')
    def fixture_events(selector):
        provider, model = selector.split('/', 1)
        message = {'role': 'assistant', 'stopReason': 'stop', 'provider': provider, 'model': model}
        return (json.dumps({'type': 'message_end', 'message': message}), '{"type":"agent_end","isTerminal":true}')

    direct = {**omp_events(fixture_events(DIRECT_MODEL)), 'model': DIRECT_MODEL, 'exit_code': 0, 'timed_out': False, 'acceptance': 'passed'}
    ait = {**direct, **omp_events(fixture_events(AIT_MODEL)), 'model': AIT_MODEL,
           'ait_route': 'orchestration', 'ait_status': 'Completed', 'ait_task_statuses': {}, 'ait_checks': {}}
    for arm, run, expected in (
        ('direct', direct, 'passed'),
        ('direct', {**direct, **omp_events([fixture_events(DIRECT_MODEL)[0], '{"type":"agent_end","isTerminal":false}'])}, 'incomplete'),
        ('direct', {**direct, **omp_events(fixture_events(AIT_MODEL))}, 'model_unverified'),
        ('direct', {**direct, **omp_events(fixture_events('9router/other-model'))}, 'model_unverified'),
        ('direct', {**direct, 'omp_stop_reason': 'error'}, 'failed'),
        ('direct', {**direct, 'acceptance': 'behavior_case_3_failed'}, 'acceptance_failed'),
        ('direct', {**direct, 'exit_code': 1}, 'failed'),
        ('direct', {**direct, 'timed_out': True}, 'timed_out'),
        ('ait', ait, 'passed'),
        ('ait', {**ait, 'ait_route': 'no_thread'}, 'no_thread'),
        ('ait', {**ait, 'ait_status': 'AwaitingInput', 'ait_waiting_for': 'question', 'exit_code': 1}, 'paused_question'),
        ('ait', {**ait, 'ait_waiting_for': 'approval'}, 'paused_approval'),
        ('ait', {**ait, 'ait_status': 'Failed'}, 'failed'),
        ('ait', {**ait, 'ait_task_statuses': {'Failed': 1}}, 'partial_failure'),
        ('ait', {**ait, 'ait_checks': {'testingJson': 'failed'}}, 'partial_failure'),
    ):
        if classify(arm, run) != expected:
            raise BenchmarkError(f'Klasifikasi salah / Wrong classification: {expected}')
    print('Uji mandiri lulus (tanpa jaringan) / Self-test passed (offline)')


def run_routing_self_test():
    expected = {'pid': 42, 'port': ROUTER_PORT, 'started_ticks': '123'}
    healthy = lambda port: {'ok': port == ROUTER_PORT}
    snapshot = lambda _: expected
    if check_router(ROUTER_PORT, 42, inspect=snapshot, health=healthy) != expected:
        raise BenchmarkError('Listener yang benar ditolak / Expected listener rejected')
    restarted = {**expected, 'started_ticks': '124'}
    changing = iter((expected, restarted))
    for inspect, health in (
        (lambda _: {**expected, 'pid': 43}, healthy),
        (lambda _: {**expected, 'port': 60375}, healthy),
        (lambda _: restarted, healthy),
        (lambda _: next(changing), healthy),
        (snapshot, lambda _: {'ok': 'true'}),
        (snapshot, lambda _: {'status': 'healthy'}),
    ):
        try:
            check_router(ROUTER_PORT, 42, expected, inspect=inspect, health=health)
        except GuardError:
            continue
        raise BenchmarkError('Perubahan listener diterima / Listener change accepted')
    check_router_url(f'http://localhost:{ROUTER_PORT}/', ROUTER_PORT)
    for url in ('http://localhost:60375', 'http://example.org:20128', 'http://127.0.0.1:20128/v1',
                'http://127.0.0.1:20128/?other=route', 'http://fixture:placeholder@127.0.0.1:20128'):
        try:
            check_router_url(url, ROUTER_PORT)
        except GuardError:
            continue
        raise BenchmarkError('URL 9router salah diterima / Router misroute accepted')
    pairs = [{'order': order, 'runs': []} for order in (('direct', 'ait'), ('ait', 'direct'))]
    report = {'pairs': pairs}
    execute_pairs(report, lambda arm: {'arm': arm, 'status': 'routing_guard_failed', 'cleanup': 'removed'})
    if (not report['halted_for_routing'] or report['halted_for_cleanup']
            or [run['arm'] for pair in pairs for run in pair['runs']] != ['direct']):
        raise BenchmarkError('Percobaan lanjut setelah perubahan rute / Trials continued after routing failure')


def summary(pairs):
    report = {}
    for arm in ('ait', 'direct'):
        runs = [run for pair in pairs for run in pair['runs'] if run['arm'] == arm]
        elapsed = [run['time_to_completion_seconds'] for run in runs if run['status'] == 'passed']
        report[arm] = {'counts': Counter(run['status'] for run in runs),
                       'median_success_seconds': median(elapsed) if elapsed else None}
    deltas = []
    for pair in pairs:
        runs = {run['arm']: run for run in pair['runs']}
        if len(runs) == 2 and all(run['status'] == 'passed' for run in runs.values()):
            deltas.append(round(runs['ait']['omp_seconds'] - runs['direct']['omp_seconds'], 3))
    report['paired_successes'] = len(deltas)
    report['median_paired_ait_minus_direct_seconds'] = median(deltas) if deltas else None
    return report


def run_live(args, report, root):
    ait = Ait(args.ait_port)
    try:
        expected = check_router(args.router_port, args.router_pid)
        guard = RoutingGuard(args, ait, expected)
        report['router_preflight'] = guard.check()
        omp = cli_path(args.omp)
        env = omp_lab_env(root, args)
        version_env = {k: v for k, v in env.items() if k != 'AIT_BENCHMARK_ROUTER_KEY'}
        output = subprocess.run([omp, '--version'], cwd=root, env=version_env, stdin=subprocess.DEVNULL,
                                capture_output=True, timeout=15)
        version = re.search(rb'\bv?\d+\.\d+\.\d+(?:[-+][\w.-]+)?\b', output.stdout)
        if output.returncode != 0 or not version:
            raise BenchmarkError('Versi OMP tidak terdeteksi / OMP version unavailable')
        report['config']['omp_version'] = version.group().decode()
    except (BenchmarkError, OSError, URLError, ValueError, KeyError, TypeError, subprocess.TimeoutExpired) as error:
        report['preflight_error'] = str(error) if isinstance(error, BenchmarkError) else type(error).__name__
        return
    def trial(arm):
        print(f'Percobaan / Trial: {arm}', file=sys.stderr, flush=True)
        return run_trial(args, arm, omp, env, ait, guard)

    execute_pairs(report, trial)
    if not report['halted_for_routing']:
        try:
            report['router_final'] = guard.check()
        except GuardError as error:
            report['halted_for_routing'] = True
            report['routing_error'] = str(error)
    report['summary'] = summary(report['pairs'])


def execute_pairs(report, trial):
    report['halted_for_cleanup'] = report['halted_for_routing'] = False
    for pair in report['pairs']:
        for arm in pair['order']:
            run = trial(arm)
            pair['runs'].append(run)
            report['halted_for_cleanup'] = run['cleanup'] != 'removed'
            report['halted_for_routing'] = run['status'] == 'routing_guard_failed'
            if report['halted_for_cleanup'] or report['halted_for_routing']:
                return


def main():
    parser = argparse.ArgumentParser(description='Benchmark berpasangan AIT dan OMP / AIT versus direct OMP paired benchmark')
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument('--live', action='store_true', help='Izinkan panggilan model berbayar / Opt into billable model calls')
    modes.add_argument('--start-lab', metavar='AIThread.exe', help='Jalankan hanya lab AIT / Start only the AIT lab')
    modes.add_argument('--self-test', action='store_true', help='Uji fixture dan status tanpa CLI atau jaringan / Test fixture and statuses without CLI or network')
    parser.add_argument('--pairs', type=int, default=4, help='Jumlah pasangan / Number of pairs')
    parser.add_argument('--first', choices=('ait', 'direct'), default='ait', help='Jalur awal pasangan pertama / First arm of the first pair')
    parser.add_argument('--timeout-seconds', type=int, default=300, help='Batas OMP per percobaan / OMP limit per trial')
    parser.add_argument('--direct-model', default=DIRECT_MODEL, help='Model OMP langsung / Direct OMP model selector')
    parser.add_argument('--direct-key-env', metavar='NAME', help='Nama variabel kunci 9router opsional / Optional 9router key environment variable name')
    parser.add_argument('--fixture', choices=FIXTURES, default='simple', help='Fixture benchmark / Benchmark fixture')
    parser.add_argument('--ait-port', type=int, default=LAB_PORT, help='Port HTTP lab AIT / AIT lab HTTP port')
    parser.add_argument('--lab-pid', type=int, help='PID lab dari launcher / Lab PID from launcher')
    parser.set_defaults(router_port=ROUTER_PORT)
    parser.add_argument('--router-pid', type=int, help='PID listener 9router yang sudah berjalan / Existing 9router listener PID')
    parser.add_argument('--ait-config', help='Ringkasan konfigurasi AIT tanpa kredensial; wajib untuk --live / Non-secret AIT configuration note; required with --live')
    parser.add_argument('--omp', default='omp', help='CLI OMP dari PATH atau path eksplisit / OMP CLI on PATH or explicit path')
    args = parser.parse_args()
    if args.pairs < 1 or args.timeout_seconds < 1 or not 1 <= args.ait_port <= 65535:
        parser.error('Jumlah, batas waktu, atau port tidak valid / Invalid pair count, timeout, or port')
    if not re.fullmatch(r'9router/[\w./\[\]-]+', args.direct_model, re.ASCII):
        parser.error('Pilih selector 9router/model / Choose a 9router/model selector')
    if args.direct_key_env and not re.fullmatch(r'[A-Za-z_][A-Za-z0-9_]*', args.direct_key_env):
        parser.error('Masukkan nama variabel, bukan nilainya / Provide an environment variable name, not its value')
    if args.live or args.start_lab:
        if (os.name != 'nt' or not args.router_pid or args.router_pid < 1
                or args.ait_port in {5225, args.router_port, LAB_REDIS_PORT}):
            parser.error('Perlu Windows, PID 9router dan port terpisah / Requires Windows, 9router PID and distinct ports')
    if args.start_lab:
        try:
            return start_lab(args)
        except (BenchmarkError, OSError, URLError, ValueError, subprocess.TimeoutExpired) as error:
            reason = str(error) if isinstance(error, BenchmarkError) else type(error).__name__
            parser.exit(1, f'Lab tidak dijalankan / Lab not started: {reason}\n')
    if (args.live or args.self_test) and Path(tempfile.gettempdir()).resolve().is_relative_to(Path(__file__).resolve().parents[1]):
        parser.error('Folder sementara berada dalam checkout / Temporary folder is inside the checkout')
    if args.self_test:
        run_self_test()
        return 0
    snapshot, cases, _, editable = FIXTURES[args.fixture]
    report = {'schema': 3, 'mode': 'live' if args.live else 'dry_run', 'started_at': utc_now(),
              'fixture': args.fixture, 'prompts': {arm: trial_prompt(args.fixture, arm) for arm in ('ait', 'direct')},
              'initial_files': manifest(snapshot), 'acceptance_case_count': len(cases), 'editable_files': sorted(editable),
              'config': {'omp': Path(args.omp).name, 'ait_port': args.ait_port, 'lab_pid': args.lab_pid,
                         'router_port': args.router_port, 'router_pid': args.router_pid,
                         'direct_auth': 'environment' if args.direct_key_env else 'none',
                         'ait_model': AIT_MODEL, 'direct_model': args.direct_model, 'ait_config': args.ait_config,
                         'timeout_seconds': args.timeout_seconds, 'platform': sys.platform, 'python_version': sys.version.split()[0],
                         'omp_flags': [*OMP_FLAGS, '--max-time', f'{args.timeout_seconds}s', '--model', '<selector>']},
              'pairs': [{'index': i + 1, 'order': pair_order(i, args.first), 'runs': []} for i in range(args.pairs)]}
    if args.live:
        if not args.lab_pid or args.lab_pid < 1 or args.lab_pid == args.router_pid or not (args.ait_config or '').strip():
            parser.error('--live perlu --lab-pid dan --ait-config / --live requires --lab-pid and --ait-config')
        with tempfile.TemporaryDirectory(prefix='ait-omp-lab-client-') as root:
            run_live(args, report, root)
    report['ended_at'] = utc_now()
    print(json.dumps(report, indent=2, ensure_ascii=True), flush=True)
    return int('preflight_error' in report or report.get('halted_for_routing') or any(run['status'] != 'passed' or run['cleanup'] != 'removed'
                   for pair in report['pairs'] for run in pair['runs']))


if __name__ == '__main__':
    sys.exit(main())
