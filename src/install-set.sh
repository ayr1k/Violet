set -eu
set -- @FILES@
session_id=
cleanup() {
    if [ -n "$session_id" ]; then
        pm install-abandon "$session_id" >/dev/null 2>&1 || true
    fi
    rm -f "$@"
}
trap 'cleanup "$@"' EXIT
reply=$(pm install-create -r)
session_id=$(printf '%s\n' "$reply" | sed -n 's/^Success.*\[\([0-9][0-9]*\)\].*$/\1/p')
case "$session_id" in ''|*[!0-9]*) session_id=; echo "$reply"; exit 1;; esac
index=0
for file in "$@"; do
    pm install-write -S "$(stat -c %s "$file")" "$session_id" "part$index.apk" "$file" || exit 1
    index=$((index + 1))
done
pm install-commit "$session_id" || exit 1
session_id=
