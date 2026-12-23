package local.qingdi.app;

import android.content.*;
import android.database.*;
import android.graphics.*;
import android.net.Uri;
import android.os.*;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.util.Size;
import java.io.*;
import java.util.*;

final class Library {
    private static final Uri FILES = MediaStore.Files.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY);
    private static final int LIMIT = 60;
    private final Context context;
    private final ContentResolver resolver;
    private final HandlerThread thread = new HandlerThread("QingDi-Library");
    private final Handler worker;
    private final Runnable arrived;
    private final Runnable update = this::scan;
    private final ContentObserver observer;
    private final Set<Long> seen = new HashSet<>();
    private final ArrayDeque<Entry> recent = new ArrayDeque<>();
    private final long baseline;
    private Session follower;
    private long lastId;

    static final class Entry {
        final long id;
        final Uri uri;
        final String name;
        final char kind;
        final long size;
        final byte[] preview;
        Entry(long id, Uri uri, String name, char kind, long size, byte[] preview) {
            this.id = id; this.uri = uri; this.name = name; this.kind = kind; this.size = size; this.preview = preview;
        }
    }

    Library(Context context, Runnable arrived) {
        this.context = context;
        this.arrived = arrived;
        resolver = context.getContentResolver();
        baseline = MediaStore.getGeneration(context,MediaStore.VOLUME_EXTERNAL_PRIMARY);
        thread.start();
        worker = new Handler(thread.getLooper());
        observer = new ContentObserver(worker) {
            @Override public void onChange(boolean self) { rescan(250); }
        };
        resolver.registerContentObserver(MediaStore.Files.getContentUri(MediaStore.VOLUME_EXTERNAL),true,observer);
    }

    void close() {
        resolver.unregisterContentObserver(observer);
        thread.quit();
    }

    private void rescan(long delay) {
        worker.removeCallbacks(update);
        worker.postDelayed(update,delay);
    }

    private static boolean wanted(String path, String name) {
        String p = ("/"+path+name).toLowerCase(Locale.ROOT);
        return p.matches("/(dcim|pictures|download|documents|movies|music)/.*") && !p.contains("/.")
            && !p.matches(".*\\.(crdownload|part|partial|tmp|temp|download|downloading|td|xltd)");
    }

    private void scan() {
        String[] columns = {"_id","_display_name","relative_path","mime_type","_size","date_modified"};
        try (Cursor rows = resolver.query(FILES,columns,
            "generation_added>? AND is_pending=0 AND is_trashed=0 AND mime_type IS NOT NULL AND _size>0",
            new String[]{Long.toString(baseline)},"generation_added ASC")) {
            while (rows != null && rows.moveToNext()) {
                long key = rows.getLong(0);
                String name = rows.getString(1);
                if (seen.contains(key) || !wanted(rows.getString(2),name)) continue;
                String type = rows.getString(3);
                if (!type.startsWith("image/") && System.currentTimeMillis()/1000-rows.getLong(5) < 2) {
                    rescan(1500);
                    continue;
                }
                seen.add(key);
                add(ContentUris.withAppendedId(FILES,key),name,type,rows.getLong(4));
            }
        } catch (RuntimeException ignored) {}
    }

    void share(List<Uri> uris) {
        worker.post(() -> {
            for (Uri uri : uris) {
                try (Cursor c = resolver.query(uri,new String[]{OpenableColumns.DISPLAY_NAME,OpenableColumns.SIZE},null,null,null)) {
                    boolean found = c != null && c.moveToFirst();
                    String type = resolver.getType(uri);
                    add(uri,found ? c.getString(0) : "file",type == null ? "" : type,found ? c.getLong(1) : 0);
                } catch (RuntimeException ignored) {}
            }
        });
    }

    private void add(Uri uri, String name, String type, long size) {
        char kind = type.startsWith("image/") ? 'I' : type.startsWith("video/") ? 'V' : 'F';
        byte[] preview = new byte[0];
        if (kind != 'F') {
            try {
                Bitmap b = resolver.loadThumbnail(uri,new Size(320,320),null);
                ByteArrayOutputStream out = new ByteArrayOutputStream();
                b.compress(Bitmap.CompressFormat.JPEG,80,out);
                b.recycle();
                if (out.size() <= 262144) preview = out.toByteArray();
            } catch (IOException | RuntimeException ignored) {}
        }
        lastId = Math.max(lastId+1,System.currentTimeMillis());
        Entry entry = new Entry(lastId,uri,Wire.name(name == null ? "file" : name),kind,size,preview);
        synchronized (recent) {
            if (recent.size() >= LIMIT) recent.removeFirst();
            recent.addLast(entry);
        }
        push(entry);
        arrived.run();
    }

    private void push(Entry e) {
        if (follower == null) return;
        try {
            follower.send("ITEM "+e.id+" "+e.kind+" "+e.name+" "+e.size+" "+Bridge.lan()+" "+e.preview.length,
                e.preview,e.preview.length);
        } catch (IOException x) {
            follower.close();
            follower = null;
        }
    }

    void follow(Session session, long after) {
        worker.post(() -> {
            follower = session;
            List<Entry> missed;
            synchronized (recent) { missed = new ArrayList<>(recent); }
            for (Entry e : missed) if (e.id > after) push(e);
        });
    }

    private Entry find(long id) {
        synchronized (recent) {
            for (Entry e : recent) if (e.id == id) return e;
        }
        return null;
    }

    private File convert(Entry e, boolean page) throws IOException {
        Bitmap b = ImageDecoder.decodeBitmap(ImageDecoder.createSource(resolver,e.uri),(decoder,info,source) -> {
            Size s = info.getSize();
            double scale = page ? Math.min(1,2560.0/Math.max(s.getWidth(),s.getHeight())) : 1;
            int w = Math.max(1,(int)(s.getWidth()*scale)), h = Math.max(1,(int)(s.getHeight()*scale));
            if ((long)w*h > 52000000) throw new IllegalArgumentException();
            decoder.setTargetSize(w,h);
            decoder.setAllocator(ImageDecoder.ALLOCATOR_SOFTWARE);
        });
        File file = File.createTempFile("copy-",".jpg",context.getCacheDir());
        try (OutputStream out = new FileOutputStream(file)) { b.compress(Bitmap.CompressFormat.JPEG,page ? 85 : 92,out); }
        finally { b.recycle(); }
        return file;
    }

    void fetch(Session session, long id, String mode) throws IOException {
        Entry e = find(id);
        if (e == null) { session.send("ERR GONE"); return; }
        File temp = null;
        try {
            String type = resolver.getType(e.uri);
            boolean page = mode.equals("PAGE"), copy = mode.equals("COPY") && e.kind == 'I';
            if (page || copy && !"image/jpeg".equals(type) && !"image/png".equals(type)) temp = convert(e,page);
            try (ParcelFileDescriptor file = temp == null ? resolver.openFileDescriptor(e.uri,"r")
                    : ParcelFileDescriptor.open(temp,ParcelFileDescriptor.MODE_READ_ONLY);
                 InputStream in = new FileInputStream(file.getFileDescriptor())) {
                long size = file.getStatSize();
                if (size < 0) session.send("ERR SIZE"); else session.stream(in,size);
            }
        } catch (IOException | RuntimeException x) {
            session.send(x instanceof FileNotFoundException ? "ERR GONE" : "ERR READ");
        } finally {
            if (temp != null) temp.delete();
        }
    }
}
