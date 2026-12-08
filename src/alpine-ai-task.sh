#!/bin/sh
umask 077
task='@TASK@'
export VIOLET_WORKDIR='@WORKSPACE@' VIOLET_INPUT='@INPUT@' VIOLET_OUTPUT='@OUTPUT@'
printf 'configuring\n' > "$task/phase"
mkdir -p "$VIOLET_WORKDIR"
cat > "$task/payload.sh" <<'@MARKER@'
@BODY@
@MARKER@
sh "$task/payload.sh" </dev/null
status=$?
printf '%s\n' "$status" > "$task/exit.tmp" && mv "$task/exit.tmp" "$task/exit"
exit "$status"
