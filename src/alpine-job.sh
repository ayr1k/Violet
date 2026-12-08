# fw_cfg carries input into the guest only. Artifact bytes come back over the serial console.
export VIOLET_OUTPUT=/tmp/violet-output-@ID@
printf '\nBEGIN@ID@\n'
if [ -n '@SHA@' ]; then
    export VIOLET_INPUT=/sys/firmware/qemu_fw_cfg/by_name/opt/violet-input/raw
    echo '@SHA@  /sys/firmware/qemu_fw_cfg/by_name/opt/violet-input/raw' | sha256sum -c - >/dev/null || {
        printf 'input digest mismatch\nEND@ID@:125\n'
        sync; poweroff; exit
    }
fi
/bin/sh -c '@COMMAND@' 2>&1
rc=$?
if [ -f "$VIOLET_OUTPUT" ]; then
    if [ "$(stat -c %s "$VIOLET_OUTPUT")" -le 262144 ]; then
        hash=$(sha256sum "$VIOLET_OUTPUT" | cut -d ' ' -f1)
        printf '\nARTIFACT@ID@:%s\n' "$hash"
        base64 "$VIOLET_OUTPUT"
    else
        echo 'Violet artifact exceeds 256 KiB'
        rc=125
    fi
    rm -f "$VIOLET_OUTPUT"
fi
printf '\nEND@ID@:%d\n' "$rc"
sync
poweroff
