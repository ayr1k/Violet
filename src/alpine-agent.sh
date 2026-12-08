#!/bin/sh
# Executed by the managed image's existing fw_cfg boot hook. Never bind a TCP port.
umask 077
export PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin
export HOME=/root
cd /root || exit 1
ip link set lo up
@MOUNTS@
@NETWORK@
modprobe virtio_console
violet_tmp=/tmp
violet_files=/root/Violet
mkdir -p "$violet_files" || exit 1
for i in $(seq 1 120); do
    for p in /sys/class/virtio-ports/vport*p*; do
        [ -r "$p/name" ] || continue
        [ "$(cat "$p/name")" = violet ] || continue
        port="/dev/$(basename "$p")"
        if [ -c "$port" ]; then
            set -- "$port"
            echo "Violet: shell ready on $port"
            @AGENT@
        fi
    done
    sleep 0.25
done
echo "Violet: local port unavailable"
