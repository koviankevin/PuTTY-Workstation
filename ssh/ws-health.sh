# pw-health-v1
export LC_ALL=C
printf 'PW1\n'
for bin in python3 git tmux codex claude; do
    if ! command -v "$bin" >/dev/null 2>&1; then
        printf '%s|missing|\n' "$bin"
        continue
    fi
    if ! command -v timeout >/dev/null 2>&1; then
        printf '%s|found|\n' "$bin"
        continue
    fi
    arg=--version
    if [ "$bin" = tmux ]; then arg=-V; fi
    v=$(timeout 4 "$bin" "$arg" 2>/dev/null | head -n 1 | cut -c1-96)
    status=ok
    if [ -z "$v" ]; then status=check; fi
    case "$bin" in
        python3) timeout 4 python3 -I -c 'import sys; sys.exit(sys.version_info < (3,8))' 2>/dev/null || status=check ;;
        codex) timeout 4 codex app-server proxy --help 2>/dev/null | grep -qi proxy || status=check ;;
        claude) timeout 4 claude agents --help 2>/dev/null | grep -q -- '--json' || status=check ;;
        tmux) timeout 4 tmux list-sessions -F '#{session_id}' >/dev/null 2>&1 || status=empty ;;
    esac
    printf '%s|%s|%s\n' "$bin" "$status" "$v"
done
