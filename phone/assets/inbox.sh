dir=${1:-/sdcard/Android/data/com.tencent.mobileqq/Tencent/QQfile_recv}
uri=content://local.qingdi.app.inbox
lock=/data/local/tmp/qingdi.pid
old=$(cat $lock 2>/dev/null)
grep -qs qingdi "/proc/$old/cmdline" && kill -- "-$old"
echo $$ >$lock
content call --uri $uri --method ready
seen=
inotifyd - "$dir:wy" | while IFS='	' read -r event folder name; do
    file=$dir/$name
    case $name in .*|*.tmp|*.temp|*.part) continue;; esac
    [ -s "$file" ] || continue
    [ $(($(date +%s)-$(stat -c %Z "$file"))) -lt 60 ] || continue
    size=
    while [ "$size" != "$(stat -c %s "$file")" ]; do size=$(stat -c %s "$file"); sleep 0.5; done
    key=$(stat -c '|%i %s %Y|' "$file")
    case $seen in *"$key"*) continue;; esac
    seen=$key${seen:0:2000}
    content write --uri "$uri/$(printf %s "$name" | base64 -w 0 | tr +/ -_)" <"$file"
done
