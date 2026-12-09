# Loaded by Android-x86 in the ephemeral initramfs. The ISO stays read-only.
violet_fail() {
    echo "Violet: $*" > /dev/ttyS0
    sync
    busybox poweroff -f
    while :; do sleep 60; done
}
mount_data() {
    busybox modprobe virtio_console
    busybox mdev -s
    [ -b /dev/sda ] || violet_fail "missing private disk"
    first_boot=0
    # Only a freshly provisioned disk has the instance-specific, single-use marker.
    if [ "$(head -c 39 /dev/sda)" = 'VIOLET:@DISK@' ]; then
        first_boot=1
        dd if=/dev/zero of=/dev/sda bs=512 count=1 || violet_fail "marker"
        sync
        /system/bin/mke2fs -t ext4 -F -m 0 -L VioletData /dev/sda >/dev/ttyS0 2>&1 || violet_fail "format failed"
    fi
    mount -t ext4 -o noatime /dev/sda data || violet_fail "data mount failed; refusing to reformat"
    chown 1000:1000 data
    /system/bin/resize2fs /dev/sda >/dev/ttyS0 2>&1 || echo 'Violet: resize unavailable' >/dev/ttyS0
    for p in /sys/class/virtio-ports/vport*p*; do
        case "$(cat "$p/name")" in
            violet) port="/dev/$(basename "$p")" ;;
            violetpointer) point="/dev/$(basename "$p")" ;;
            violetvideo) video="/dev/$(basename "$p")" ;;
        esac
    done
    [ -c "$port" ] || violet_fail "missing virtio control port"
    if [ -f system/etc/init/hw/init.rc ]; then
        # Android 13's system partition is read-only. Overlay only its init directory.
        mkdir -p /tmp
        busybox cp -a system/etc/init /tmp/vi-init || violet_fail "init copy"
        mount --bind /tmp/vi-init system/etc/init || violet_fail "init bind"
        config=system/etc/init/violet.rc
        agent=system/etc/init/hw/violet.sh
    else
        config=init.rc
        agent=violet.sh
        echo "
$port 0660 shell shell" >> ueventd.rc
    fi
    echo "
on property:sys.boot_completed=1
    chown shell shell $port
    chmod 0660 $port
    start violet

service violet /system/bin/sh /$agent $port $first_boot
    class late_start
    user shell
    group shell log readproc input sdcard_rw sdcard_r
    disabled
    seclabel u:r:shell:s0
" >> "$config" || violet_fail "init configuration"
    if [ -n "$point" ]; then
        [ -c "$point" ] || violet_fail "missing pointer port"
        # The receiver lives only in this boot's overlay. Never install an APK.
        dex="$(busybox dirname "$agent")/violet-touch-v1.dex"
        if [ -f /violet-pointer.dex ]; then
            busybox cp /violet-pointer.dex "$dex" || violet_fail "pointer dex"
            chmod 0444 "$dex"
            echo "
on property:sys.boot_completed=1
    chown shell shell $point
    chmod 0660 $point
    start violetpointer

service violetpointer /system/bin/app_process / org.violet.Pointer $point
    setenv CLASSPATH /$dex
    class late_start
    user shell
    group shell input
    disabled
    seclabel u:r:shell:s0
" >> "$config"
        fi
    fi
    if [ -n "$video" ]; then
        [ -c "$video" ] || violet_fail "missing display port"
        echo "
on property:sys.boot_completed=1
    chown shell shell $video
    chmod 0660 $video
    start violetframes
service violetframes /system/bin/sh /system/etc/init/hw/frames.sh $video
    class late_start
    user shell
    group shell graphics
    disabled
    seclabel u:r:shell:s0
" >> "$config"
        cat > system/etc/init/hw/frames.sh <<'FRAMES'
#!/system/bin/sh
frames() {
    while read -r op; do
        case "$op" in
        @*) printf '%s\n' "$op" || break ;;
        frame) screencap </dev/null || break ;;
        stream|compact|adaptive|smooth|balanced)
            size=1280x800
            case "$op" in
            compact) size=960x600 ;;
            adaptive|smooth|balanced)
                # Query only when the viewer opens. Use the rotated logical viewport
                # where available, with wm as a fallback on older Android builds.
                bounds=$(dumpsys input </dev/null 2>/dev/null | sed -n 's/.*Viewport INTERNAL: displayId=0,.*logicalFrame=\[0, 0, \([0-9]*\), \([0-9]*\)\].*/\1x\2/p' | head -1)
                [ -n "$bounds" ] || bounds=$(wm size </dev/null 2>/dev/null | tail -1 | sed 's/.*: //')
                case "$bounds" in
                    1920x1080|2560x1440|3840x2160) size=$bounds; small=960x540 ;;
                    1080x1920|1440x2560|2160x3840) size=$bounds; small=540x960 ;;
                    2560x1600) size=$bounds; small=960x600 ;;
                    1600x2560) size=$bounds; small=600x960 ;;
                    720x1280|900x1600) size=720x1280; small=540x960 ;;
                    1600x900|1280x720) size=1280x720; small=960x540 ;;
                    800x1280) size=800x1280; small=600x960 ;;
                    *) size=1280x800; small=960x600 ;;
                esac
                [ "$op" = smooth ] && size=$small
                if [ "$op" = balanced ]; then
                    case "$size" in
                        1920x1080|2560x1440|3840x2160) size=1280x720 ;;
                        1080x1920|1440x2560|2160x3840) size=720x1280 ;;
                        2560x1600) size=1280x800 ;;
                        1600x2560) size=800x1280 ;;
                    esac
                fi
                printf '%s\n' "$size" || break ;;
            esac
            # Raw RGB frames from SurfaceFlinger, unrelated to the AVC encoder.
            # The reader on fd 3 notices a closed host even on a static screen.
            exec 3<&0
            while :; do
                screenrecord --output-format=raw-frames --size "$size" - </dev/null &
                encoder=$!
                (read -r unused <&3; kill -9 "$encoder" 2>/dev/null) &
                watcher=$!
                wait "$encoder"
                status=$?
                kill -9 "$watcher" 2>/dev/null
                wait "$watcher" 2>/dev/null
                [ "$status" = 0 ] || break
            done
            exec 3<&-
            break ;;
        esac
    done
}
while :; do
    frames 0<> "$1" 1>&0
    sleep 0.1
done
FRAMES
    fi
    cat > "$agent" <<'VIOLET_SCRIPT'
#!/system/bin/sh
# Choose a conventional launcher on a fresh Bliss disk only. Never replace a user choice.
if [ "$2" = 1 ] && [ -f /system/etc/init/hw/violet.sh ] && pm path com.android.launcher3 >/dev/null; then
    timeout 8 cmd package set-home-activity com.android.launcher3/.uioverrides.QuickstepLauncher && input keyevent 3
fi
# Dismiss the non-secure boot screen. Android still requires any configured PIN.
if [ -f /system/etc/init/hw/violet.sh ]; then
    timeout 5 wm dismiss-keyguard
fi
violet_tmp=/data/local/tmp
violet_files=/sdcard/Download/Violet
@AGENT@
VIOLET_SCRIPT
    chmod 755 "$agent" || violet_fail "agent permissions"
    echo "Violet: configured $port $agent" >/dev/ttyS0
}
