# Names, serials and modes were validated by Violet. Never format an attached disk.
violet_mount() {
    name=$1
    serial=$2
    mode=$3
    target="/mnt/violet/$name"
    for entry in /sys/block/vd*/serial; do
        [ -r "$entry" ] || continue
        [ "$(cat "$entry")" = "$serial" ] || continue
        dir=$(dirname "$entry")
        dev="/dev/$(basename "$dir")"
        [ "$dev" != /dev/vda ] || return 1
        [ -b "$dev" ] || return 1
        [ ! -L /mnt/violet ] && [ ! -L "$target" ] || return 1
        mkdir -p "$target" || return 1
        if [ "$mode" = ro ]; then
            [ "$(cat "$dir/ro")" = 1 ] || return 1
            mount -t ext4 -o ro,noload,nodev,nosuid "$dev" "$target" || return 1
        else
            [ "$(cat "$dir/ro")" = 0 ] || return 1
            mount -t ext4 -o rw,noatime,nodev,nosuid "$dev" "$target" || return 1
            resize2fs "$dev" || return 1
        fi
        return 0
    done
    return 1
}
