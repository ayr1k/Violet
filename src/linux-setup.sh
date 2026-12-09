# Runs in the offline Alpine maintenance guest. Only the nominated disk is attached.
set -eu
root=/mnt/violet-system
mkdir -p "$root"
mounted=
boot_mounted=
cleanup() {
    sync
    [ -z "$boot_mounted" ] || umount "$root/boot"
    [ -z "$mounted" ] || umount "$root"
}
trap cleanup EXIT
property() {
    # Alpine's BusyBox applet emits key="value" pairs without util-linux's -o.
    blkid "$2" 2>/dev/null | sed -n 's/.*[[:space:]]'"$1"'="\([^"]*\)".*/\1/p'
}
unsupported() { printf 'VIOLET-LINUX-UNSUPPORTED %s\n' "$1"; exit 1; }

release_path() {
    # Prefer the distro-owned file. Use a regular /etc/os-release when the
    # distribution does not keep a copy under /usr/lib.
    if [ -f "$root/usr/lib/os-release" ] && [ ! -L "$root/usr/lib/os-release" ]; then
        printf '%s\n' /usr/lib/os-release
    elif [ -f "$root/etc/os-release" ] && [ ! -L "$root/etc/os-release" ]; then
        printf '%s\n' /etc/os-release
    fi
}

if [ ! -b /dev/vda ]; then
    modprobe virtio_pci 2>&1 || :
    modprobe virtio_blk 2>&1 || :
    mdev -s 2>&1 || :
fi

target=
chosen=
subvol=
seen=
encrypted=
lvm=
immutable=
mounted_fs=
for dev in /dev/vda[0-9]* /dev/vda; do
    [ -b "$dev" ] || continue
    seen=1
    reported=$(property TYPE "$dev")
    printf 'Probe %s: %s\n' "$dev" "${reported:-unknown}"
    case "$reported" in
        crypto_LUKS) encrypted=1; continue ;;
        LVM1_member|LVM2_member|lvm2) lvm=1; continue ;;
        btrfs|xfs|ext4) candidates=$reported ;;
        ext2|ext3) candidates="$reported ext4" ;;
        '') candidates='btrfs ext4 xfs' ;;
        *) continue ;;
    esac
    for type in $candidates; do
        layouts=default
        case "$type" in
            btrfs) layouts='root @ @rootfs default'; options=,rescue=nologreplay ;;
            ext4|ext3) options=,noload ;;
            xfs) options=,norecovery ;;
            ext2) options= ;;
        esac
        modprobe "$type" 2>&1 || :
        for layout in $layouts; do
            extra=
            [ "$layout" = default ] || extra=,subvol=$layout
            if ! detail=$(mount -t "$type" -o "ro,nodev,nosuid,noexec$options$extra" "$dev" "$root" 2>&1); then
                printf 'Cannot mount %s (%s, %s): %s\n' "$dev" "$type" "$layout" "$detail"
                continue
            fi
            mounted=1
            mounted_fs=1
            release=$(release_path)
            if [ -d "$root/ostree/deploy" ]; then
                immutable=1
                release=
            fi
            if [ -n "$release" ] && [ -f "$root/etc/passwd" ] && [ -d "$root/usr" ]; then
                umount "$root"; mounted=
                [ -z "$target" ] || unsupported multiple
                target=$dev chosen=$type subvol=$extra
                break 2
            fi
            umount "$root"; mounted=
        done
    done
done
if [ -z "$target" ]; then
    [ -z "$encrypted" ] || unsupported encrypted
    [ -z "$lvm" ] || unsupported lvm
    [ -z "$immutable" ] || unsupported immutable
    [ -n "$seen" ] || unsupported disk
    [ -n "$mounted_fs" ] || unsupported mount
    unsupported root
fi
mount -t "$chosen" -o "rw,nodev,nosuid,noexec$subvol" "$target" "$root"
mounted=1
release=$(release_path)
[ -n "$release" ] || unsupported root
os=$(sed -n 's/^ID=//p' "$root$release" | head -1 | tr -d '"')
printf 'Selected %s %s%s (%s)\n' "$target" "$chosen" "$subvol" "$os"
fedora=
if [ "$os" = fedora ] && [ '@AUTO@' = 1 ]; then
    spec=$(awk '$1 !~ /^#/ && $2 == "/boot" {print $1; exit}' "$root/etc/fstab")
    if [ -n "$spec" ]; then
        boot=
        for dev in /dev/vda[0-9]*; do
            [ -b "$dev" ] || continue
            case "$spec" in
                UUID=*|PARTUUID=*|LABEL=*)
                    [ "$(property "${spec%%=*}" "$dev")" = "${spec#*=}" ] || continue ;;
                *) [ "$spec" = "$dev" ] || continue ;;
            esac
            boot=$dev
            break
        done
        [ -n "$boot" ] || { echo 'Fedora boot partition unavailable'; exit 1; }
        boot_type=$(property TYPE "$boot")
        if [ -z "$boot_type" ]; then
            boot_type=$(awk '$1 !~ /^#/ && $2 == "/boot" {print $3; exit}' "$root/etc/fstab")
        fi
        printf 'Mounting Fedora /boot from %s (%s)\n' "$boot" "${boot_type:-auto}"
        mount -t "${boot_type:-auto}" -o rw,nodev,nosuid,noexec "$boot" "$root/boot"
        boot_mounted=1
    fi
    found=
    for entry in "$root"/boot/loader/entries/*.conf; do
        [ -f "$entry" ] && [ ! -L "$entry" ] || continue
        grep -Eq '^options[[:space:]]' "$entry" || continue
        found=1
        if ! grep -Eq '^options([[:space:]]+[^[:space:]]+)*[[:space:]]+nousershstk([[:space:]]|$)' "$entry"; then
            tmp=$(mktemp "$entry.violet.XXXXXX")
            cp -p "$entry" "$tmp"
            sed '/^options[[:space:]]/s/$/ nousershstk/' "$entry" > "$tmp"
            mv -f "$tmp" "$entry"
        fi
    done
    [ -n "$found" ] || { echo 'Fedora Boot Loader Specification entries unavailable'; exit 1; }
    cmdline="$root/etc/kernel/cmdline"
    if [ -f "$cmdline" ] && [ ! -L "$cmdline" ] &&
        ! grep -Eq '(^|[[:space:]])nousershstk([[:space:]]|$)' "$cmdline"; then
        tmp=$(mktemp "$cmdline.violet.XXXXXX")
        cp -p "$cmdline" "$tmp"
        sed '1s/$/ nousershstk/' "$cmdline" > "$tmp"
        mv -f "$tmp" "$cmdline"
    fi
    fedora=1
fi

if [ '@CLIP@' = 1 ] || [ '@FILES@' = 1 ]; then
    lib="$root/usr/local/lib/violet"
    autostart="$root/etc/xdg/autostart"
    rules="$root/etc/udev/rules.d"
    mkdir -p "$lib" "$autostart" "$rules"
    tmp=$(mktemp "$lib/start.XXXXXX")
    cat > "$tmp" <<'VIOLET_START'
#!/bin/sh
count=0
until command -v python3 >/dev/null; do
    [ "$count" -lt 180 ] || exit 1
    count=$((count+1))
    sleep 1
done
exec python3 "/usr/local/lib/violet/$1"
VIOLET_START
    chmod 0644 "$tmp"; mv -f "$tmp" "$lib/start"
    install_desktop() {
        tmp=$(mktemp "$autostart/violet.XXXXXX")
        printf '[Desktop Entry]\nType=Application\nName=Violet %s\nExec=/bin/sh /usr/local/lib/violet/start %s\nTerminal=false\n' "$2" "$1" > "$tmp"
        chmod 0644 "$tmp"; mv -f "$tmp" "$autostart/${1%.py}.desktop"
    }
    if [ '@CLIP@' = 1 ]; then
        tmp=$(mktemp "$lib/clipboard.XXXXXX")
        cat > "$tmp" <<'VIOLET_CLIPBOARD'
@CLIPBOARD_SCRIPT@
VIOLET_CLIPBOARD
        chmod 0644 "$tmp"; mv -f "$tmp" "$lib/violet-clipboard.py"
        install_desktop violet-clipboard.py Clipboard
    fi
    if [ '@FILES@' = 1 ]; then
        tmp=$(mktemp "$lib/files.XXXXXX")
        cat > "$tmp" <<'VIOLET_FILES'
@FILES_SCRIPT@
VIOLET_FILES
        chmod 0644 "$tmp"; mv -f "$tmp" "$lib/violet-files.py"
        install_desktop violet-files.py Files
    fi
    tmp=$(mktemp "$rules/violet.XXXXXX")
    cat > "$tmp" <<'VIOLET_RULES'
SUBSYSTEM=="virtio-ports", ATTR{name}=="org.violet.clipboard", TAG+="uaccess"
SUBSYSTEM=="virtio-ports", ATTR{name}=="org.violet.files", TAG+="uaccess"
VIOLET_RULES
    chmod 0644 "$tmp"; mv -f "$tmp" "$rules/70-violet-desktop.rules"
    if [ -d "$root/etc/systemd/system" ]; then
        tmp=$(mktemp "$lib/deps.XXXXXX")
        cat > "$tmp" <<'VIOLET_DEPS'
#!/bin/sh
set -eu
clip=@CLIP@
if command -v python3 >/dev/null &&
    { [ "$clip" = 0 ] || { command -v wl-copy >/dev/null && command -v xclip >/dev/null; }; }; then
    exit 0
fi
set -- python3
[ "$clip" = 0 ] || set -- "$@" wl-clipboard xclip
if command -v dnf >/dev/null; then
    [ "$clip" = 0 ] || set -- "$@" python3-gobject-base
    dnf -y install "$@"
elif command -v apt-get >/dev/null; then
    export DEBIAN_FRONTEND=noninteractive
    apt-get -qq -y install "$@" || { apt-get -qq update; apt-get -qq -y install "$@"; }
elif command -v zypper >/dev/null; then
    zypper --non-interactive install "$@"
fi
VIOLET_DEPS
        chmod 0644 "$tmp"; mv -f "$tmp" "$lib/deps"
        units="$root/etc/systemd/system"
        tmp=$(mktemp "$units/violet.XXXXXX")
        cat > "$tmp" <<'VIOLET_UNIT'
[Unit]
Description=Violet Linux desktop dependencies
Wants=network-online.target
After=network-online.target
ConditionPathExists=!/var/lib/violet/desktop-deps
[Service]
Type=oneshot
ExecStart=/bin/sh /usr/local/lib/violet/deps
ExecStartPost=/bin/mkdir -p /var/lib/violet
ExecStartPost=/bin/touch /var/lib/violet/desktop-deps
TimeoutStartSec=180
VIOLET_UNIT
        chmod 0644 "$tmp"; mv -f "$tmp" "$units/violet-desktop-deps.service"
        tmp=$(mktemp "$units/violet.XXXXXX")
        cat > "$tmp" <<'VIOLET_TIMER'
[Unit]
Description=Prepare Violet desktop dependencies after boot
[Timer]
OnBootSec=5s
[Install]
WantedBy=timers.target
VIOLET_TIMER
        chmod 0644 "$tmp"; mv -f "$tmp" "$units/violet-desktop-deps.timer"
        mkdir -p "$units/timers.target.wants"
        ln -sfn ../violet-desktop-deps.timer "$units/timers.target.wants/violet-desktop-deps.timer"
        rm -f "$root/var/lib/violet/desktop-deps"
    fi
    # The target policy labels the new files on its first Fedora boot.
    if [ "$os" = fedora ] && [ -d "$root/etc/selinux/targeted" ]; then
        touch "$root/.autorelabel"
    fi
fi
[ -z "$fedora" ] && echo VIOLET-LINUX-READY || echo VIOLET-LINUX-FEDORA
