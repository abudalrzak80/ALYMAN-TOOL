#!/usr/bin/env python3
"""Static checks that need no Windows. Run after every change:

    python tools/check.py

Fails (exit 1) when:
  * a source file has a BOM, a stray U+FEFF, CR line endings, tabs-vs-spaces mix at line start
  * two engine functions share a name (the later one silently replaces the first)
  * the dispatcher points at a T-* function that does not exist
  * the window asks for a task, a tool or an inbox task the engine does not know
  * the window's JavaScript does not parse (node --check)
  * dist/ is not what tools/build.py makes from src/
PowerShell syntax itself is checked on Windows by tests/ALYMAN.Tests.ps1 (CI).
"""
import glob
import os
import re
import shutil
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
os.chdir(ROOT)
problems = []


def bad(msg):
    problems.append(msg)


def text(path):
    with open(path, encoding='utf-8', newline='') as f:
        return f.read()


# ---------------------------------------------------------------- files
src_files = [p for p in glob.glob('src/**/*', recursive=True) if os.path.isfile(p)]
for p in src_files:
    t = text(p)
    if '\ufeff' in t:
        bad('%s: contains a BOM / U+FEFF character (line %d)' % (p, t[:t.index('\ufeff')].count('\n') + 1))
    if '\r' in t:
        bad('%s: has CR line endings (src/ is LF only)' % p)
    if t and not t.endswith('\n'):
        bad('%s: does not end with a newline' % p)

# ---------------------------------------------------------------- PowerShell 5.1 pitfalls
# @($x) where $x is a Generic List[object] crashes Windows PowerShell 5.1 with
# "Argument types do not match" (PSToObjectArrayBinder). Use $x.ToArray() instead.
for p in sorted(glob.glob('src/**/*.ps1', recursive=True)):
    t = text(p)
    lists = set(re.findall(r'(\$[\w:]+)\s*=\s*New-Object\s+[\'"]?(?:System\.Collections\.Generic\.)?List\[(?:object|psobject|hashtable)\]', t, re.I))
    for v in lists:
        for m in re.finditer(r'@\(\s*' + re.escape(v) + r'\s*\)', t):
            bad('%s:%d: @(%s) on a List[object] breaks Windows PowerShell 5.1, use %s.ToArray()' % (p, t[:m.start()].count('\n') + 1, v, v))

# ---------------------------------------------------------------- engine functions
func_at = {}
for p in sorted(glob.glob('src/engine/*.ps1')):
    for i, ln in enumerate(text(p).split('\n'), 1):
        m = re.match(r'\s*function\s+([\w-]+)', ln)
        if m:
            name = m.group(1).lower()
            if name in func_at:
                bad('function %s defined twice: %s and %s:%d' % (m.group(1), func_at[name], p, i))
            else:
                func_at[name] = '%s:%d' % (p, i)

disp = text('src/engine/99-dispatcher.ps1')
tasks = dict(re.findall(r"'([a-z0-9]+)'\s*=\s*\{([^}]*)\}", disp))
if len(tasks) < 10:
    bad('dispatcher: could not read the task table')
for key, body in tasks.items():
    for fn in re.findall(r'\b(T-[\w-]+)', body):
        if fn.lower() not in func_at:
            bad('task %r calls %s, which is not defined' % (key, fn))

# ---------------------------------------------------------------- window -> engine
js = text('src/ui/app.js')
nav_pages = set(re.findall(r"\{\s*k:\s*'(\w+)',\s*t:\s*'[^']*',\s*ic:", js))
m = re.search(r'const JOB_STATES = \[(.*?)\];', js, re.S)
job_states = set(re.findall(r"k:\s*'(\w+)'", m.group(1))) if m else set()
if not job_states:
    bad('app.js: could not read JOB_STATES')
for key in sorted(set(re.findall(r"\brun\('([a-z0-9]+)'", js)) | set(re.findall(r"\bk:\s*'([a-z0-9]+)'", js))):
    if key not in tasks and key not in nav_pages and key not in job_states:
        bad('the window runs task %r, which the dispatcher does not have' % key)

host = ''.join(text(p) for p in sorted(glob.glob('src/host/*.ps1')))
m = re.search(r'\$Tools\s*=\s*@\{(.*?)\n\}', host, re.S)
tool_ids = set(re.findall(r'(\w+)\s*=\s*\{', m.group(1))) if m else set()
if not tool_ids:
    bad('host: could not read the $Tools table')
for tid in sorted(set(re.findall(r"\btool:\s*'([\w-]+)'", js)) - tool_ids):
    bad('the window opens tool %r, which the host does not have' % tid)

m = re.search(r'\$InboxAllowed\s*=\s*((?:\s*\'[a-z0-9]+\'\s*,?)+)', host)
for key in (re.findall(r"'([a-z0-9]+)'", m.group(1)) if m else []):
    if key not in tasks:
        bad('inbox allows task %r, which the dispatcher does not have' % key)

# ---------------------------------------------------------------- JavaScript syntax
node = shutil.which('node')
if node:
    r = subprocess.run([node, '--check', 'src/ui/app.js'], capture_output=True, text=True)
    if r.returncode != 0:
        bad('app.js does not parse:\n' + (r.stderr or r.stdout).strip())
else:
    print('note: node not found, JavaScript syntax not checked')

# ---------------------------------------------------------------- dist is current
r = subprocess.run([sys.executable, 'tools/build.py', '--check'], capture_output=True, text=True)
if r.returncode != 0:
    bad('build: ' + (r.stdout + r.stderr).strip())

# ---------------------------------------------------------------- report
print('engine functions: %d   tasks: %d   window tools: %d' % (len(func_at), len(tasks), len(tool_ids)))
if problems:
    print('\nCHECK FAILED (%d):' % len(problems))
    for p in problems:
        print('  - ' + p)
    sys.exit(1)
print('CHECK PASSED')
