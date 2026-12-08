# Keep each request on a separate nonce. Never consume the next command as stdin.
share_file() {
    relative=$(printf %s "$extra" | base64 -d) || return 1
    dir=$violet_files/Shared
    [ ! -L "$violet_files" ] && [ ! -L "$dir" ] && mkdir -p "$dir" || return 1
    while :; do
        leaf=${relative%%/*}
        case "$leaf" in ''|.*) return 1;; esac
        [ ! -L "$dir/$leaf" ] || return 1
        [ "$relative" = "$leaf" ] && break
        dir=$dir/$leaf
        mkdir -p "$dir" || return 1
        relative=${relative#*/}
    done
    [ ! -e "$dir/$leaf" ] || { echo 'destination exists'; return 1; }
    pending=$(mktemp "$dir/.violet-XXXXXXXX") || return 1
    if cp "$tmp" "$pending" && mv -n "$pending" "$dir/$leaf" && [ ! -e "$pending" ]; then
        return 0
    fi
    rm -f "$pending"
    return 1
}
session() {
    while IFS=' ' read -r ticket op arg digest extra; do
        case "$ticket" in *[!a-f0-9]*|'') continue;; esac
        [ "x$op" = xhello ] && { echo "ready-$ticket"; continue; }
        echo "begin-$ticket"
        case "$op" in
            run)
                cmd=$(printf %s "$arg" | base64 -d)
                timeout 60 sh -c "$cmd" </dev/null 2>&1
                status=$?
                ;;
            apk|file|part|share)
                case "$arg" in *[!0-9]*|'') break;; esac
                tmp=$violet_tmp/violet-$ticket.apk
                echo "send-$ticket"
                timeout 120 head -c "$arg" > "$tmp" || { rm -f "$tmp"; break; }
                hash=$(sha256sum "$tmp")
                if [ "$digest" != "${hash%% *}" ]; then
                    echo "checksum mismatch"; status=1
                elif [ "$op" = share ]; then
                    share_file; status=$?
                elif [ "$op" = part ]; then
                    printf '\nend-%s:0\n' "$ticket"
                    continue
                elif [ "$op" = apk ]; then
                    timeout 120 pm install -r "$tmp" </dev/null 2>&1
                    status=$?
                else
                    dir=$violet_files/$ticket
                    filename=$(printf %s "$extra" | base64 -d)
                    case "$filename" in */*|.|..|'') status=64; rm -f "$tmp"; printf '\nend-%s:%d\n' "$ticket" "$status"; continue;; esac
                    mkdir -p "$dir" && cp "$tmp" "$dir/$filename"
                    status=$?
                fi
                rm -f "$tmp"
                ;;
            pull|capture)
                if [ "$op" = capture ]; then
                    path=$(mktemp "$violet_tmp/screen.XXXXXXXX") || break
                    if ! timeout 10 screencap -p > "$path" </dev/null; then
                        rm -f "$path"; break
                    fi
                else
                    path=$(printf %s "$arg" | base64 -d)
                fi
                size=$(stat -c %s "$path" 2>/dev/null)
                if [ -f "$path" ] && [ "$size" -le 536870912 ]; then
                    hash=$(sha256sum "$path")
                    printf 'data-%s:%s:%s\n' "$ticket" "$size" "${hash%% *}"
                    timeout 120 head -c "$size" "$path" </dev/null
                    status=$?
                else
                    printf 'missing-%s\n' "$ticket"
                    status=1
                fi
                [ "$op" = capture ] && rm -f "$path"
                ;;
            *) status=64;;
        esac
        printf '\nend-%s:%d\n' "$ticket" "$status"
    done
}
while :; do
    session 0<> "$1" 1>&0 2>&0
    sleep 0.1
done
