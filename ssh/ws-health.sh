# pw-health-v1
export LC_ALL=C
printf 'PW1\n'
for bin in python3 git; do
    if ! command -v "$bin" >/dev/null 2>&1; then
        printf '%s|missing|\n' "$bin"
        continue
    fi
    if ! command -v timeout >/dev/null 2>&1; then
        printf '%s|found|\n' "$bin"
        continue
    fi
    arg=--version
    v=$(timeout 4 "$bin" "$arg" 2>/dev/null | head -n 1 | cut -c1-96)
    status=ok
    if [ -z "$v" ]; then status=check; fi
    case "$bin" in
        python3) timeout 4 python3 -I -c 'import sys; sys.exit(sys.version_info < (3,8))' 2>/dev/null || status=check ;;
    esac
    printf '%s|%s|%s\n' "$bin" "$status" "$v"
done
