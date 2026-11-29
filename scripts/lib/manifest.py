#!/usr/bin/env python3
"""Writes <release>/manifest.json (schema 1). Called by scripts/deploy.sh; run with python3 -I.

usage: manifest.py <out> <branch> <release id> <basedOn id or -> <built> <base release dir or -> <entry>...
  built   all | core | web | module:<name>   (what this deploy built; the rest is carried over from the base release)
  entry   core=<commit>:<sourceTree> | web=... | telnet=... | module:<name>=...   (what was built)

The base release's manifest.json is the starting point (every entry unchanged); a base without one (a release made by the old script) is
described from its RELEASE file and its folders: commit is the short sha RELEASE holds, sourceTree is empty, legacy is true. When built is
'all' there is no base and the manifest holds exactly the given entries. The file is mode 600, written by rename.
"""
import datetime
import json
import os
import re
import sys


def legacy_entries(base):
    short = ''
    try:
        with open(os.path.join(base, 'RELEASE')) as f:
            parts = f.read().split()
            short = parts[1] if len(parts) > 1 else ''
    except OSError:
        pass
    entry = {'commit': short, 'sourceTree': '', 'legacy': True}
    comps = {}
    if os.path.exists(os.path.join(base, 'MUD.Main.dll')):
        comps['core'] = dict(entry)
    if os.path.isdir(os.path.join(base, 'web')):
        comps['web'] = dict(entry)
    if os.path.isdir(os.path.join(base, 'telnet')):
        comps['telnet'] = dict(entry)
    mods = {}
    mdir = os.path.join(base, 'modules')
    if os.path.isdir(mdir):
        for name in sorted(os.listdir(mdir)):
            if re.fullmatch(r'[a-z0-9_]+', name) and os.path.isdir(os.path.join(mdir, name)):
                mods[name] = dict(entry)
    return comps, mods


def main(argv):
    out, branch, release, based_on, built, base = argv[:6]
    entries = argv[6:]
    comps, mods = {}, {}
    if base != '-' and built != 'all':
        path = os.path.join(base, 'manifest.json')
        loaded = None
        try:
            with open(path) as f:
                loaded = json.load(f)
        except (OSError, ValueError):
            loaded = None
        if isinstance(loaded, dict) and loaded.get('schema') == 1:
            comps = dict(loaded.get('components') or {})
            mods = dict(loaded.get('modules') or {})
        else:
            comps, mods = legacy_entries(base)
    for item in entries:
        key, _, value = item.partition('=')
        commit, _, tree = value.partition(':')
        entry = {'commit': commit, 'sourceTree': tree}
        if key.startswith('module:'):
            mods[key[len('module:'):]] = entry
        else:
            comps[key] = entry
    manifest = {
        'schema': 1,
        'branch': branch,
        'builtAt': datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ'),
        'release': release,
        'basedOn': '' if based_on == '-' else based_on,
        'built': built,
        'components': comps,
        'modules': mods,
    }
    tmp = out + '.tmp'
    fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(fd, 'w') as f:
        json.dump(manifest, f, indent=2, sort_keys=True)
        f.write('\n')
    os.replace(tmp, out)


if __name__ == '__main__':
    main(sys.argv[1:])
