data=/sdcard/Android/data
[ $# -gt 0 ] || set -- $data/com.tencent.mobileqq/Tencent/QQfile_recv $data/com.coloros.ocrscanner/files/Documents/edit_files
uri=content://local.qingdi.app.inbox
lock=/data/local/tmp/qingdi.pid
tab=$(printf '\t')
old=$(cat $lock 2>/dev/null)
grep -qs qingdi "/proc/$old/cmdline" && kill -- "-$old"
echo $$ >$lock
content call --uri $uri --method ready
watch=
for dir; do [ -d "$dir" ] && watch="$watch $dir:wy"; done
seen=
inotifyd - $watch | while IFS= read -r line; do
    lines=$line
    while IFS= read -r -t 1 line; do lines="$lines
$line"; done
    page=0
    while IFS=$tab read -r event folder name; do
        file=$folder/$name
        case $name in .*|*.tmp|*.temp|*.part) continue;; esac
        [ -s "$file" ] || continue
        [ $(($(date +%s)-$(stat -c %Z "$file"))) -lt 60 ] || continue
        size=
        while [ "$size" != "$(stat -c %s "$file")" ]; do size=$(stat -c %s "$file"); sleep 0.5; done
        key=$(stat -c '|%i %s %Y|' "$file")
        case $seen in *"$key"*) continue;; esac
        seen=$key${seen:0:2000}
        case $folder in */edit_files)
            page=$((page+1))
            name="扫描 $(stat -c %y "$file" | cut -c 1-16 | tr -d :)-$page.jpg";;
        esac
        content write --uri "$uri/$(printf %s "$name" | base64 -w 0 | tr +/ -_)" <"$file"
    done <<EOF
$(printf '%s\n' "$lines" | sort -u -t "$tab" -k 2)
EOF
done
