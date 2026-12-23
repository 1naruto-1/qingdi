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
import java.util.function.Consumer;

final class Library {
    private static final String VOL=MediaStore.VOLUME_EXTERNAL_PRIMARY;
    private static final Uri IMAGES=MediaStore.Images.Media.getContentUri(VOL);
    private static final int LIMIT=24;
    private final ContentResolver resolver;
    private final Context context;
    private final Consumer<String> note;
    private final HandlerThread thread=new HandlerThread("QingDi-Album");
    private final Handler worker;
    private final ContentObserver observer;
    private final Set<Long> seen=new HashSet<>();
    private final ArrayDeque<Entry> recent=new ArrayDeque<>();
    private final long baseline;
    private long nextId=System.currentTimeMillis()*1000;
    private volatile boolean closed;
    private final Runnable update=this::scan;

    static final class Entry {
        final long id;
        final Uri uri;
        final String name;
        final boolean image;
        final byte[] preview;
        Entry(long id,Uri uri,String name,boolean image,byte[] preview) {
            this.id=id; this.uri=uri; this.name=name; this.image=image; this.preview=preview;
        }
    }

    Library(Context c,Consumer<String> status) {
        context=c; resolver=c.getContentResolver(); note=status;
        long generation;
        try {generation=MediaStore.getGeneration(c,VOL);}
        catch(RuntimeException e) {generation=Long.MAX_VALUE;}
        baseline=generation;
        thread.start();
        worker=new Handler(thread.getLooper());
        observer=new ContentObserver(worker) {
            @Override public void onChange(boolean self) {
                worker.removeCallbacks(update);
                worker.postDelayed(update,280);
            }
        };
        try {
            resolver.registerContentObserver(MediaStore.Images.Media.EXTERNAL_CONTENT_URI,true,observer);
            resolver.registerContentObserver(IMAGES,true,observer);
            worker.post(update);
        } catch(SecurityException e) {note.accept("未开启图片访问，仍可手动分享");}
    }

    void close() {
        closed=true;
        resolver.unregisterContentObserver(observer);
        worker.removeCallbacksAndMessages(null);
        thread.quitSafely();
        synchronized (this){recent.clear(); notifyAll();}
    }

    private void scan() {
        if (closed) return;
        if (baseline==Long.MAX_VALUE) {note.accept("无法访问相册，请重新启动轻递");return;}
        if (!Home.imagesAllowed(context)) { note.accept("相册权限未开启 · 仍可手动分享"); return; }
        try(Cursor rows=resolver.query(IMAGES,new String[]{"_id","_display_name","relative_path"},
            "generation_added>? AND is_pending=0 AND is_trashed=0",new String[]{Long.toString(baseline)},"generation_added ASC")) {
            if (rows==null) return;
            while (!closed && rows.moveToNext()) {
                long key=rows.getLong(0);
                String path=rows.getString(2);
                if (path==null || !seen.add(key)) continue;
                String dir=path.toLowerCase(Locale.ROOT);
                if (!(dir.startsWith("dcim/") || dir.startsWith("pictures/screenshots/") ||
                      dir.startsWith("pictures/screenshot/") || dir.startsWith("download/") ||
                      dir.startsWith("pictures/截屏/") || dir.startsWith("pictures/屏幕截图/"))) continue;
                add(ContentUris.withAppendedId(IMAGES,key),rows.getString(1),true);
            }
        } catch (RuntimeException e) { note.accept("相册访问受限，请检查图片权限"); }
    }

    void share(Uri uri) {
        worker.post(()->{
            try(Cursor c=resolver.query(uri,new String[]{OpenableColumns.DISPLAY_NAME},null,null,null)) {
                String name=c!=null && c.moveToFirst()?c.getString(0):"file";
                String type=resolver.getType(uri);
                add(uri,name,type!=null && type.startsWith("image/"));
            } catch(Exception e){note.accept("无法打开这个分享文件");}
        });
    }

    private void add(Uri uri,String name,boolean image) {
        byte[] thumb=new byte[0];
        if (image) {
            try {
                Bitmap b=resolver.loadThumbnail(uri,new Size(320,320),null);
                ByteArrayOutputStream out=new ByteArrayOutputStream();
                b.compress(Bitmap.CompressFormat.JPEG,80,out);
                b.recycle();
                if (out.size()<=262144) thumb=out.toByteArray();
            } catch (Exception ignored) {}
        }
        synchronized(this) {
            if(closed) return;
            if (recent.size()>=LIMIT) recent.removeFirst();
            recent.addLast(new Entry(++nextId,uri,Wire.name(name==null?"file":name),image,thumb));
            notifyAll();
        }
        note.accept(image?"收到新图片 · 等待电脑按需取图":"已加入分享文件");
    }

    private synchronized Entry find(long id,boolean newer) {
        for (Entry item:recent) if (newer?item.id>id:item.id==id) return item;
        return null;
    }

    void next(long id,OutputStream out) throws Exception {
        Entry e;
        synchronized(this) {
            if (!closed && find(id,true)==null) wait(600);
            e=find(id,true);
        }
        if(e==null) {Wire.send(out,"NONE");return;}
        Wire.send(out,"ITEM "+e.id+" "+(e.image?"I":"F")+" "+e.name+" "+e.preview.length);
        out.write(e.preview);out.flush();
    }

    private long size(Uri uri) throws IOException {
        try(android.content.res.AssetFileDescriptor f=resolver.openAssetFileDescriptor(uri,"r")) {
            if(f!=null && f.getLength()>=0) return f.getLength();
        }
        try(Cursor c=resolver.query(uri,new String[]{OpenableColumns.SIZE},null,null,null)){
            if(c!=null && c.moveToFirst() && !c.isNull(0)) return c.getLong(0);
        }
        return -1;
    }

    private File convert(Entry e) throws IOException {
        Bitmap b=ImageDecoder.decodeBitmap(ImageDecoder.createSource(resolver,e.uri),(dec,info,src)->{
            Size size=info.getSize();
            if((long)size.getWidth()*size.getHeight()>50000000) throw new IllegalArgumentException();
            dec.setAllocator(ImageDecoder.ALLOCATOR_SOFTWARE);
        });
        File file=File.createTempFile("copy-",".jpg",context.getCacheDir());
        try(FileOutputStream fos=new FileOutputStream(file)){
            if (!b.compress(Bitmap.CompressFormat.JPEG,97,fos)) throw new IOException();
        } catch(IOException ex){file.delete();throw ex;}
        finally{b.recycle();}
        return file;
    }

    void send(long id,boolean copy,OutputStream out) throws IOException {
        Entry e=find(id,false);
        if(e==null || (copy&&!e.image)){Wire.send(out,"ERR GONE");return;}
        File temp=null;
        boolean sending=false;
        try {
            String type=copy?resolver.getType(e.uri):null;
            if(copy && !"image/jpeg".equals(type) && !"image/png".equals(type)) temp=convert(e);
            long bytes=temp==null?size(e.uri):temp.length();
            if(bytes<0||bytes>(copy?67108864L:2147483648L)){Wire.send(out,"ERR SIZE");return;}
            try(InputStream in=temp==null?resolver.openInputStream(e.uri):new FileInputStream(temp)){
                if(in==null) throw new FileNotFoundException();
                sending=true;
                Wire.send(out,"DATA "+bytes);
                Wire.copy(in,out,bytes);
            }
        } catch(Exception ex) {
            if(sending) throw new IOException(ex);
            Wire.send(out,copy?"ERR IMAGE":"ERR GONE");
        } finally { if(temp!=null)temp.delete(); }
    }
}
