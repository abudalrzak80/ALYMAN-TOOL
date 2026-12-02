#!/usr/bin/env python3
"""Build ALYMAN from src/ into dist/.

    python tools/build.py            -> dist/ALYMAN.cmd  and  dist/ALYMAN.ps1
    python tools/build.py --check    -> build, then fail if dist/ was out of date (CI uses this)

The order of the parts is in src/manifest.txt:
    ps <file>               copy a PowerShell file as it is
    line <text>             one literal line (used for  $Engine = {  and its closing brace)
    heredoc <Name> <file>   $Name = @'  <file>  '@   (HTML may pull in other files with
                            a line  <!--@include name-->  relative to its own folder)
Output: UTF-8 without BOM, Windows line endings, the same bytes on every machine.
"""
import hashlib
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, 'src')
DIST = os.path.join(ROOT, 'dist')
MARK = '#==ALYMAN-PS1=='


class BuildError(Exception):
    pass


def read(rel):
    p = os.path.join(ROOT, rel)
    if not os.path.isfile(p):
        raise BuildError('missing file: ' + rel)
    with open(p, encoding='utf-8', newline='') as f:
        t = f.read()
    if '\r' in t:
        raise BuildError(rel + ': use LF line endings in src/ (the build writes CRLF)')
    if t and not t.endswith('\n'):
        raise BuildError(rel + ': must end with a newline')
    return t


def chomp(t):
    # drop exactly one final newline (blank lines before it are content and stay)
    return t[:-1] if t.endswith('\n') else t


def expand_includes(rel, text, depth=0):
    if depth > 4:
        raise BuildError('includes nested too deep in ' + rel)
    out = []
    for ln in text.split('\n'):
        m = re.fullmatch(r'\s*<!--@include ([\w.\-/]+)-->\s*', ln)
        if m:
            inc = os.path.join(os.path.dirname(rel), m.group(1)).replace('\\', '/')
            out.append(chomp(expand_includes(inc, read(inc), depth + 1)))
        else:
            out.append(ln)
    return '\n'.join(out)


def heredoc(name, rel):
    if not re.fullmatch(r'[A-Za-z]\w*', name):
        raise BuildError('bad here-string name: ' + name)
    body = chomp(expand_includes(rel, read(rel)))
    # a line starting with '@ would end the PowerShell here-string early
    for i, ln in enumerate(body.split('\n'), 1):
        if ln.startswith("'@"):
            raise BuildError("%s line %d starts with '@ and would break the build" % (rel, i))
    return "$%s = @'\n%s\n'@\n" % (name, body)


def build_ps1():
    parts = []
    seen = set()
    for n, raw in enumerate(read('src/manifest.txt').split('\n'), 1):
        if not raw.strip() or raw.startswith('#'):
            continue
        kind, _, rest = raw.partition(' ')
        if kind == 'ps':
            if rest in seen:
                raise BuildError('manifest line %d: %s listed twice' % (n, rest))
            seen.add(rest)
            parts.append(read(rest))
        elif kind == 'line':
            parts.append(rest + '\n')
        elif kind == 'heredoc':
            name, _, rel = rest.partition(' ')
            parts.append(heredoc(name, rel))
        else:
            raise BuildError('manifest line %d: unknown kind %r' % (n, kind))
    # every .ps1 under src/ must be in the manifest, so nothing is left out by accident
    for d, _, files in os.walk(SRC):
        for f in files:
            if f.endswith('.ps1'):
                rel = os.path.relpath(os.path.join(d, f), ROOT).replace('\\', '/')
                if rel not in seen:
                    raise BuildError('not in manifest: ' + rel)
    return ''.join(parts)


def crlf(t):
    return t.replace('\n', '\r\n').encode('utf-8')


def main():
    check = '--check' in sys.argv
    try:
        ps1 = build_ps1()
        launcher = read('src/launcher/launcher.cmd')
        if not launcher.rstrip('\n').endswith(MARK):
            raise BuildError('launcher.cmd must end with the line ' + MARK)
        if MARK in ps1:
            raise BuildError('the PowerShell part must not contain ' + MARK)
    except BuildError as e:
        print('BUILD FAILED: ' + str(e))
        return 1
    out = {'ALYMAN.ps1': crlf(ps1), 'ALYMAN.cmd': crlf(launcher + ps1)}
    os.makedirs(DIST, exist_ok=True)
    changed = []
    for name, data in out.items():
        p = os.path.join(DIST, name)
        old = open(p, 'rb').read() if os.path.exists(p) else None
        if old != data:
            changed.append(name)
            with open(p, 'wb') as f:
                f.write(data)
        print('%-11s %8d bytes  sha256 %s' % (name, len(data), hashlib.sha256(data).hexdigest()[:16]))
    if check and changed:
        print('CHECK FAILED: dist/ was out of date: ' + ', '.join(changed))
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
