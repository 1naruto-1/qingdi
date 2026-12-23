package local.qingdi.app;

import android.content.*;
import android.database.*;
import android.net.Uri;
import android.os.*;
import android.provider.Settings;
import android.webkit.MimeTypeMap;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;

public final class Inbox extends ContentProvider {
    private static final int LIMIT = 24;
    private File root;

    private static int boot(Context c) { return Settings.Global.getInt(c.getContentResolver(),Settings.Global.BOOT_COUNT,0); }
    static boolean ready(Context c) { return c.getSharedPreferences("inbox",Context.MODE_PRIVATE).getInt("boot",-1) == boot(c); }

    @Override public boolean onCreate() {
        root = new File(getContext().getCacheDir(),"inbox");
        trim(0);
        return true;
    }

    private void trim(int keep) {
        File[] items = root.listFiles();
        if (items == null) return;
        Arrays.sort(items);
        for (int n = 0; n < items.length-keep; n++) {
            File[] files = items[n].listFiles();
            if (files != null) for (File f : files) f.delete();
            items[n].delete();
        }
    }

    private static void only(int uid) { if (Binder.getCallingUid() != uid) throw new SecurityException(); }

    private File file(Uri uri) throws FileNotFoundException {
        List<String> path = uri.getPathSegments();
        if (path.size() != 2 || !path.get(0).matches("\\d+")) throw new FileNotFoundException();
        return new File(new File(root,path.get(0)),new File(path.get(1)).getName());
    }

    @Override public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        if ("r".equals(mode)) {
            only(android.os.Process.myUid());
            return ParcelFileDescriptor.open(file(uri),ParcelFileDescriptor.MODE_READ_ONLY);
        }
        only(android.os.Process.SHELL_UID);
        if (Bridge.live == null) throw new FileNotFoundException("stopped");
        String name = new String(Base64.getUrlDecoder().decode(uri.getLastPathSegment()),StandardCharsets.UTF_8);
        Uri item = new Uri.Builder().scheme("content").authority(uri.getAuthority())
            .appendPath(Long.toString(System.currentTimeMillis())).appendPath(name).build();
        File file = file(item);
        file.getParentFile().mkdirs();
        trim(LIMIT);
        try {
            return ParcelFileDescriptor.open(file,ParcelFileDescriptor.MODE_WRITE_ONLY|ParcelFileDescriptor.MODE_CREATE,
                new Handler(Looper.getMainLooper()),error -> {
                    Bridge b = Bridge.live;
                    if (error == null && b != null) b.offer(item); else file.delete();
                });
        } catch (IOException x) {
            throw new FileNotFoundException(x.getMessage());
        }
    }

    @Override public Bundle call(String method, String arg, Bundle extras) {
        only(android.os.Process.SHELL_UID);
        if ("ready".equals(method))
            getContext().getSharedPreferences("inbox",Context.MODE_PRIVATE).edit().putInt("boot",boot(getContext())).apply();
        return null;
    }

    @Override public String getType(Uri uri) {
        String name = String.valueOf(uri.getLastPathSegment());
        String type = MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substring(name.lastIndexOf('.')+1).toLowerCase(Locale.ROOT));
        return type == null ? "application/octet-stream" : type;
    }

    @Override public Cursor query(Uri uri, String[] columns, String where, String[] args, String order) {
        only(android.os.Process.myUid());
        MatrixCursor rows = new MatrixCursor(new String[]{"_display_name","_size"});
        try {
            File file = file(uri);
            rows.addRow(new Object[]{file.getName(),file.length()});
        } catch (FileNotFoundException ignored) {}
        return rows;
    }

    @Override public Uri insert(Uri uri, ContentValues values) { return null; }
    @Override public int delete(Uri uri, String where, String[] args) { return 0; }
    @Override public int update(Uri uri, ContentValues values, String where, String[] args) { return 0; }
}
