package local.qingdi.app;

import android.app.*;
import android.bluetooth.*;
import android.content.*;
import android.net.Uri;
import android.os.*;
import android.security.keystore.*;
import java.io.*;
import java.net.*;
import java.security.*;
import java.security.spec.ECGenParameterSpec;
import java.util.*;
import java.util.concurrent.*;
import javax.net.ssl.*;
import javax.security.auth.x500.X500Principal;

public final class Bridge extends Service implements Session.Host {
    static final UUID SERVICE = UUID.fromString("7a1c5b52-6d0e-4d5e-9b1a-51d1c0de4182");
    static volatile Bridge live;
    private static final String CHANNEL = "connection";
    private static volatile int port;
    private final Set<Closeable> links = ConcurrentHashMap.newKeySet();
    private SharedPreferences prefs;
    private Library library;
    private PowerManager.WakeLock wake;
    private byte[] certificate;
    private SSLContext tls;
    private volatile boolean closed, online;
    private volatile ServerSocket server;
    private boolean rung;
    private long pairingUntil;
    private String candidate, approved, pin;

    private final BroadcastReceiver awake = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) { ring(); }
    };

    static String target(Context c) { return c.getSharedPreferences("private",MODE_PRIVATE).getString("mac",null); }

    @Override public IBinder onBind(Intent i) { return null; }

    @Override public void onCreate() {
        super.onCreate();
        prefs = getSharedPreferences("private",MODE_PRIVATE);
        getSystemService(NotificationManager.class).createNotificationChannel(
            new NotificationChannel(CHANNEL,"轻递连接",NotificationManager.IMPORTANCE_LOW));
        startForeground(12,notice());
        wake = getSystemService(PowerManager.class).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK,"qingdi:transfer");
        library = new Library(this,this::ring);
        IntentFilter filter = new IntentFilter(Intent.ACTION_SCREEN_ON);
        filter.addAction(BluetoothAdapter.ACTION_STATE_CHANGED);
        registerReceiver(awake,filter);
        live = this;
        new Thread(this::dial,"QingDi-Bluetooth").start();
        new Thread(this::listen,"QingDi-Lan").start();
    }

    private Notification notice() {
        PendingIntent open = PendingIntent.getActivity(this,0,new Intent(this,Home.class),PendingIntent.FLAG_IMMUTABLE);
        PendingIntent stop = PendingIntent.getService(this,1,new Intent(this,Bridge.class).setAction("stop"),PendingIntent.FLAG_IMMUTABLE);
        return new Notification.Builder(this,CHANNEL).setSmallIcon(R.drawable.mark)
            .setContentTitle(online ? "已连接 "+computer() : "等待电脑").setContentIntent(open).setOngoing(true)
            .addAction(new Notification.Action.Builder(null,"停止",stop).build()).build();
    }

    @Override public int onStartCommand(Intent i, int flags, int id) {
        String action = i == null ? null : i.getAction();
        if ("stop".equals(action)) { stopSelf(); return START_NOT_STICKY; }
        if ("share".equals(action)) {
            List<Uri> uris = new ArrayList<>();
            ClipData clip = i.getClipData();
            for (int n = 0; clip != null && n < clip.getItemCount(); n++) uris.add(clip.getItemAt(n).getUri());
            library.share(uris);
        }
        return START_STICKY;
    }

    void offer(Uri uri) { library.share(Collections.singletonList(uri)); }
    String computer() { return prefs.getString("pc","电脑"); }
    boolean online() { return online; }
    boolean paired() { return prefs.contains("peer"); }
    synchronized boolean pairing() { return !paired() && target(this) != null && SystemClock.elapsedRealtime() < pairingUntil; }
    synchronized String code() { return pin; }

    synchronized void choose(String mac, String name) {
        forget();
        prefs.edit().putString("mac",mac).putString("pc",name).commit();
        pairingUntil = SystemClock.elapsedRealtime()+150000;
        ring();
    }

    synchronized void forget() {
        pairingUntil = 0;
        pin = candidate = approved = null;
        prefs.edit().remove("peer").remove("mac").remove("pc").commit();
        for (Closeable link : links) close(link);
        notifyAll();
    }

    synchronized void decide(boolean accept) {
        if (accept) approved = candidate;
        pin = candidate = null;
        notifyAll();
    }

    synchronized void ring() { rung = true; notifyAll(); }

    @Override public synchronized boolean authorize(String command) throws Exception {
        if (!command.matches("(PAIR|AUTH) [A-F0-9]{64}")) return false;
        String token = command.substring(5), proof = Wire.hash(new byte[0],token);
        if (command.startsWith("AUTH")) return Wire.same(proof,prefs.getString("peer",""));
        long end = Math.min(pairingUntil,SystemClock.elapsedRealtime()+60000);
        if (paired() || candidate != null) return false;
        candidate = proof;
        pin = Wire.hash(certificate,token).substring(0,12);
        try {
            for (long left; !closed && proof.equals(candidate) && (left = end-SystemClock.elapsedRealtime()) > 0;) wait(left);
            return proof.equals(approved) && prefs.edit().putString("peer",proof).commit();
        } finally {
            pin = candidate = approved = null;
        }
    }

    @Override public void follow(Session session, long after) {
        online = true;
        getSystemService(NotificationManager.class).notify(12,notice());
        library.follow(session,after);
    }

    @Override public void fetch(Session session, long id, boolean copy) throws IOException {
        wake.acquire(1800000);
        try { library.fetch(session,id,copy); }
        finally { wake.release(); }
    }

    private synchronized SSLContext identity() throws Exception {
        if (tls != null) return tls;
        KeyStore store = KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        String alias = "qingdi";
        if (!store.containsAlias(alias)) {
            store.deleteEntry("qingdi-server");
            KeyPairGenerator g = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC,"AndroidKeyStore");
            g.initialize(new KeyGenParameterSpec.Builder(alias,KeyProperties.PURPOSE_SIGN)
                .setAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))
                .setDigests(KeyProperties.DIGEST_NONE,KeyProperties.DIGEST_SHA256)
                .setCertificateSubject(new X500Principal("CN=QingDi"))
                .setCertificateNotBefore(new Date(1577836800000L)).setCertificateNotAfter(new Date(2524608000000L))
                .build());
            g.generateKeyPair();
        }
        certificate = store.getCertificate(alias).getEncoded();
        KeyManagerFactory keys = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
        keys.init(store,null);
        SSLContext context = SSLContext.getInstance("TLS");
        context.init(keys.getKeyManagers(),null,null);
        return tls = context;
    }

    private void serve(Closeable link, InputStream in, OutputStream out) throws Exception {
        links.add(link);
        try { new Session(identity(),link,in,out,this).run(); }
        finally { links.remove(link); }
    }

    private void dial() {
        long delay = 3000;
        while (!closed) {
            String mac = target(this);
            BluetoothAdapter adapter = getSystemService(BluetoothManager.class).getAdapter();
            if ((paired() || pairing()) && adapter.isEnabled()) {
                try (BluetoothSocket s = adapter.getRemoteDevice(mac).createInsecureRfcommSocketToServiceRecord(SERVICE)) {
                    s.connect();
                    serve(s,s.getInputStream(),s.getOutputStream());
                } catch (Exception ignored) {}
            }
            if (online) {
                online = false;
                delay = 3000;
                if (!closed) getSystemService(NotificationManager.class).notify(12,notice());
            }
            synchronized (this) {
                try { if (!rung && !closed) wait(delay); }
                catch (InterruptedException e) { return; }
                delay = rung ? 3000 : Math.min(delay*2,120000);
                rung = false;
            }
        }
    }

    private void listen() {
        try {
            server = new ServerSocket(0);
            port = server.getLocalPort();
            while (!closed) {
                Socket s = server.accept();
                new Thread(() -> {
                    try (Socket socket = s) {
                        socket.setSoTimeout(20000);
                        socket.setTcpNoDelay(true);
                        if (paired()) serve(socket,socket.getInputStream(),socket.getOutputStream());
                    } catch (Exception ignored) {}
                },"QingDi-Fetch").start();
            }
        } catch (IOException ignored) {}
    }

    static String lan() {
        StringJoiner ips = new StringJoiner(",");
        try {
            for (NetworkInterface n : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!n.isUp() || !n.getName().matches("(wlan|swlan|ap|softap|p2p|eth).*")) continue;
                for (InetAddress ip : Collections.list(n.getInetAddresses()))
                    if (ip instanceof Inet4Address && ip.isSiteLocalAddress()) ips.add(ip.getHostAddress()+":"+port);
            }
        } catch (SocketException ignored) {}
        return ips.length() == 0 ? "-" : ips.toString();
    }

    private static void close(Closeable o) { try { o.close(); } catch (IOException ignored) {} }

    @Override public void onDestroy() {
        closed = true;
        live = null;
        unregisterReceiver(awake);
        close(server);
        for (Closeable link : links) close(link);
        ring();
        library.close();
        super.onDestroy();
    }
}
