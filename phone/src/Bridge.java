package local.qingdi.app;

import android.app.*;
import android.content.*;
import android.net.Uri;
import android.os.*;
import android.security.keystore.*;
import java.io.*;
import java.math.BigInteger;
import java.net.*;
import java.security.*;
import java.util.*;
import java.util.concurrent.*;
import javax.net.ssl.*;
import javax.security.auth.x500.X500Principal;

public final class Bridge extends Service {
    static volatile Bridge live;
    static volatile String status = "尚未开启";
    static volatile boolean visible;
    static final String CHANNEL = "connection";
    private final ExecutorService workers = new ThreadPoolExecutor(0,4,20,TimeUnit.SECONDS,new SynchronousQueue<>());
    private final Set<Socket> sockets = ConcurrentHashMap.newKeySet();
    private volatile boolean closed;
    private volatile SSLServerSocket server;
    private volatile Socket current;
    private SharedPreferences prefs;
    private Library library;
    private PowerManager.WakeLock wake;
    private byte[] certificate;
    private SSLContext tls;
    private volatile boolean dialLoopOn;
    private volatile String dialTarget = "";
    private volatile String pin;
    private long pairingUntil;
    private String candidate;
    private String approved;
    private volatile String mediaStatus = "等待新图片";

    @Override public IBinder onBind(Intent i) { return null; }

    @Override public void onCreate() {
        super.onCreate();
        NotificationManager nm = getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel(CHANNEL,"轻递连接",NotificationManager.IMPORTANCE_LOW));
        PendingIntent tap = PendingIntent.getActivity(this,0,new Intent(this,Home.class),PendingIntent.FLAG_IMMUTABLE);
        PendingIntent stop = PendingIntent.getService(this,1,new Intent(this,Bridge.class).setAction("stop"),PendingIntent.FLAG_IMMUTABLE);
        startForeground(12,new Notification.Builder(this,CHANNEL).setSmallIcon(R.drawable.mark)
            .setContentTitle("轻递正在运行").setContentText("只提醒新内容，点按查看连接").setContentIntent(tap)
            .setOngoing(true).addAction(new Notification.Action.Builder(null,"停止",stop).build()).build());
        prefs = getSharedPreferences("private",MODE_PRIVATE);
        library = new Library(this, note -> mediaStatus = note);
        try {
            PowerManager pm = getSystemService(PowerManager.class);
            if (pm != null) { wake = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "qingdi:bridge"); wake.acquire(); }
        } catch (RuntimeException ignored) {}
        live = this;
        dialTarget = prefs.getString("pcip","");
        dialLoopOn = prefs.getBoolean("dial",false);
        status = "正在启动…";
        new Thread(this::listen,"QingDi-TLS").start();
        new Thread(this::dialLoop,"QingDi-Dial").start();
    }

    @Override public int onStartCommand(Intent i, int flags, int id) {
        if (i != null && "stop".equals(i.getAction())) { stopSelf(); return START_NOT_STICKY; }
        if (i != null && "share".equals(i.getAction()) && i.getData() != null) library.share(i.getData());
        if (i != null && ("pair".equals(i.getAction())||"share".equals(i.getAction()))) enablePair();
        return START_NOT_STICKY;
    }

    boolean paired() { return prefs.contains("peer"); }
    boolean online() { return current != null; }
    String watchState() { return mediaStatus; }
    synchronized int seconds() { return (int)Math.max(0,(pairingUntil - SystemClock.elapsedRealtime()+999)/1000); }
    synchronized void enablePair() {
        if (!paired()) pairingUntil = SystemClock.elapsedRealtime()+150000;
    }
    synchronized String code() { return pin; }

    synchronized void decide(String shown, boolean accept) {
        if (shown == null || !shown.equals(pin) || candidate == null) return;
        if (accept && visible && seconds()>0 && !closed) {
            approved = candidate;
            pairingUntil = 0;
        }
        pin = candidate = null;
        notifyAll();
    }

    synchronized void forget() {
        pairingUntil = 0;
        pin = candidate = approved = null;
        prefs.edit().remove("peer").commit();
        for (Socket s : sockets) close(s);
        notifyAll();
    }

    private synchronized boolean authenticate(String command) throws Exception {
        if (!command.matches("(PAIR|AUTH) [A-F0-9]{64}")) return false;
        String token = command.substring(5);
        String proof = Wire.hash(new byte[0], token);
        if (command.startsWith("AUTH ")) return Wire.same(proof,prefs.getString("peer",""));
        if (closed || paired() || seconds()==0 || candidate != null || approved != null) return false;
        candidate = proof;
        pin = Wire.hash(certificate,token).substring(0,12);
        long end = Math.min(pairingUntil,SystemClock.elapsedRealtime()+60000);
        try {
            while (!closed && proof.equals(candidate)) {
                long left = end-SystemClock.elapsedRealtime();
                if (left<=0) break;
                wait(left);
            }
            if (closed || !proof.equals(approved)) return false;
            return prefs.edit().putString("peer",proof).commit();
        } finally {
            if (proof.equals(candidate)) pin = candidate = null;
            if (proof.equals(approved)) approved = null;
        }
    }

    private synchronized SSLContext identity() throws Exception {
        if (tls != null) return tls;
        KeyStore store = KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        String alias = "qingdi-server";
        if (!store.containsAlias(alias)) {
            KeyPairGenerator g = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_RSA,"AndroidKeyStore");
            g.initialize(new KeyGenParameterSpec.Builder(alias,KeyProperties.PURPOSE_SIGN)
                .setKeySize(2048).setCertificateSubject(new X500Principal("CN=QingDi"))
                .setCertificateSerialNumber(BigInteger.ONE)
                .setCertificateNotBefore(new Date(1577836800000L)).setCertificateNotAfter(new Date(2524608000000L))
                .setDigests(KeyProperties.DIGEST_SHA256,KeyProperties.DIGEST_SHA384,KeyProperties.DIGEST_SHA512)
                .setSignaturePaddings(KeyProperties.SIGNATURE_PADDING_RSA_PKCS1,KeyProperties.SIGNATURE_PADDING_RSA_PSS)
                .build());
            g.generateKeyPair();
        }
        certificate = store.getCertificate(alias).getEncoded();
        KeyManagerFactory km = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
        km.init(store,null);
        SSLContext tls = SSLContext.getInstance("TLS");
        tls.init(km.getKeyManagers(),null,null);
        this.tls = tls;
        return tls;
    }

    static boolean validIpv4(String ip) {
        if (ip == null || !ip.matches("[0-9]{1,3}(\\.[0-9]{1,3}){3}")) return false;
        for (String part : ip.split("\\.")) {
            if (Integer.parseInt(part) > 255) return false;
        }
        return true;
    }

    synchronized void requestDial(String ip) {
        if (!validIpv4(ip)) return;
        dialTarget = ip;
        dialLoopOn = true;
        prefs.edit().putString("pcip",ip).putBoolean("dial",true).apply();
        if (!paired()) pairingUntil = SystemClock.elapsedRealtime()+150000;
        notifyAll();
    }

    private void dialLoop() {
        while (!closed) {
            String target = dialLoopOn ? dialTarget : "";
            if (target.isEmpty() || current != null || (!paired() && seconds() <= 0)) {
                try { Thread.sleep(1800); } catch(InterruptedException ignored) { return; }
                continue;
            }
            try {
                SSLContext ctx = identity();
                SSLSocket s = (SSLSocket)ctx.getSocketFactory().createSocket();
                s.setUseClientMode(false);
                s.connect(new InetSocketAddress(target,Wire.PORT),2600);
                handle(s);
            } catch (Exception ignored) {
                try { Thread.sleep(3000); } catch(InterruptedException interrupted) { return; }
            }
        }
    }

    private void listen() {
        try (SSLServerSocket host = (SSLServerSocket)identity().getServerSocketFactory().createServerSocket()) {
            server = host;
            if (closed) return;
            host.setReuseAddress(true);
            host.bind(new InetSocketAddress("0.0.0.0",Wire.PORT),6);
            status = "等待电脑连接";
            while (!closed) {
                SSLSocket s = (SSLSocket)host.accept();
                if (closed || !(s.getInetAddress().isSiteLocalAddress() || s.getInetAddress().isLinkLocalAddress()) || (!paired() && seconds()==0)) {
                    close(s); continue;
                }
                sockets.add(s);
                try { workers.execute(() -> serve(s)); }
                catch (RejectedExecutionException e) { sockets.remove(s); close(s); }
            }
        } catch (Exception e) {
            if (!closed) {
                status = "启动失败 · "+e.getClass().getSimpleName();
                stopSelf();
            }
        }
    }

    private void serve(SSLSocket s) { handle(s); }

    private void handle(SSLSocket s) {
        try (SSLSocket socket = s) {
            socket.setSoTimeout(6500);
            socket.setTcpNoDelay(true);
            socket.startHandshake();
            InputStream in = new BufferedInputStream(socket.getInputStream(),8192);
            OutputStream out = new BufferedOutputStream(socket.getOutputStream(),65536);
            if (!authenticate(Wire.line(in))) { Wire.send(out,"DENY"); return; }
            synchronized (this) {
                if (!paired() || closed || socket.isClosed()) return;
                if (current != null) close(current);
                current = socket;
            }
            socket.setSoTimeout(45000);
            Wire.send(out,"OK");
            while (socket == current && !closed) {
                String req = Wire.line(in);
                if (!req.matches("(NEXT|COPY|SAVE) [0-9]{1,18}")) break;
                long id = Long.parseLong(req.substring(5));
                if (req.startsWith("NEXT ")) library.next(id,out);
                else library.send(id,req.startsWith("COPY "),out);
            }
        } catch (Exception ignored) {
        } finally {
            sockets.remove(s);
            synchronized (this) { if (current==s) current=null; }
        }
    }

    private static void close(Closeable o) { if (o!=null) try { o.close(); } catch(IOException ignored) {} }
    @Override public void onDestroy() {
        closed = true;
        if (live==this) live=null;
        close(server);
        for(Socket s:sockets) close(s);
        workers.shutdownNow();
        library.close();
        if (wake != null) { wake.release(); wake = null; }
        if (!status.startsWith("启动失败")) status="已停止";
        super.onDestroy();
    }
}
