# Sourced by scripts/deploy.sh (and later cards' scripts). Not meant to be run.
#
# The operations record: <deploy root>/operations.json, the one place that says what the deploy machinery did and is doing.
#   {"schema":1,"operations":[ {id, component, kind, phase, state, startedAt, finishedAt, fromCommit, toCommit, message, logPath}, ... ]}
# oldest first, the last 20 kept. kind: check|build|countdown|cutover|handover|health. state: running|ok|failed|up_to_date|cancelled.
# Scripts write it with the functions below (read-modify-write under an flock on operations.json.lock, then an atomic rename, mode 600);
# core only READS it (MUD.Core/Deployment/OperationsRecord.cs). Recording never fails a deploy: every error here is swallowed.
#
#   ops_init <deploy root>
#   ops_begin <component> <kind> <phase> <fromCommit> <toCommit> <logPath>     sets OPS_ID (state running)
#   ops_update <id> <state> <message> [toCommit]                                sets the state; a state other than running sets finishedAt

OPS_FILE=""
OPS_ID=""

ops_init() { OPS_FILE="${1:-}/operations.json"; }

_ops() { # <action> <args...>
    [ -n "$OPS_FILE" ] || return 0
    command -v python3 >/dev/null 2>&1 || return 0
    python3 -I - "$OPS_FILE" "$@" 2>/dev/null <<'PY' || true
import sys, os, json, fcntl, datetime
path, action, a = sys.argv[1], sys.argv[2], sys.argv[3:]
now = datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')
def clean(s, n=200):
    return ''.join(c if (c >= ' ' and c != '\x7f') else ' ' for c in s)[:n]
lockfd = os.open(path + '.lock', os.O_WRONLY | os.O_CREAT, 0o600)
fcntl.flock(lockfd, fcntl.LOCK_EX)
try:
    with open(path) as f:
        data = json.load(f)
    ops = data.get('operations', []) if isinstance(data, dict) else []
    ops = [o for o in ops if isinstance(o, dict)]
except Exception:
    ops = []
if action == 'begin':
    i, comp, kind, phase, frm, to, log = a
    ops.append({'id': clean(i, 60), 'component': clean(comp, 60), 'kind': clean(kind, 20), 'phase': clean(phase, 40), 'state': 'running',
                'startedAt': now, 'finishedAt': '', 'fromCommit': clean(frm, 40), 'toCommit': clean(to, 40), 'message': '', 'logPath': clean(log, 300)})
elif action == 'update':
    i, state, message, to = a
    for o in ops:
        if o.get('id') == i:
            o['state'] = clean(state, 20)
            o['message'] = clean(message)
            if to:
                o['toCommit'] = clean(to, 40)
            if state != 'running':
                o['finishedAt'] = now
ops = ops[-20:]
tmp = '%s.tmp.%d' % (path, os.getpid())
fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
with os.fdopen(fd, 'w') as f:
    json.dump({'schema': 1, 'operations': ops}, f, separators=(',', ':'))
    f.write('\n')
os.replace(tmp, path)
PY
}

ops_begin() { # <component> <kind> <phase> <fromCommit> <toCommit> <logPath>
    OPS_ID="op-$(date -u +%Y%m%d-%H%M%S)-$RANDOM"
    _ops begin "$OPS_ID" "$1" "$2" "$3" "${4:-}" "${5:-}" "${6:-}"
}

ops_update() { # <id> <state> <message> [toCommit]
    [ -n "${1:-}" ] || return 0
    _ops update "$1" "$2" "${3:-}" "${4:-}"
}
