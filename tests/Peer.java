package local.qingdi.app;

import java.awt.image.BufferedImage;
import java.io.*;
import java.net.*;
import java.nio.file.*;
import java.security.KeyStore;
import java.util.*;
import javax.imageio.ImageIO;
import javax.net.ssl.*;

public final class Peer implements Session.Host {
    private final byte[] image = png(850), preview = png(64), archive = new byte[3000000], certificate;
    private final SSLContext tls;
    private final ServerSocket control = local(), lan = local();
    private volatile String proof = "";

    private static ServerSocket local() throws IOException { return new ServerSocket(0,4,InetAddress.getByName("127.0.0.1")); }

    private static byte[] png(int size) throws IOException {
        BufferedImage b = new BufferedImage(size,size,BufferedImage.TYPE_INT_RGB);
        Random r = new Random(5);
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) b.setRGB(x,y,r.nextInt());
        ByteArrayOutputStream stream = new ByteArrayOutputStream();
        ImageIO.write(b,"png",stream);
        return stream.toByteArray();
    }

    private Peer() throws Exception {
        new Random(7).nextBytes(archive);
        char[] pass = System.getenv("QD_TEST_PASS").toCharArray();
        KeyStore store = KeyStore.getInstance(new File("mock.p12"),pass);
        KeyManagerFactory keys = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
        keys.init(store,pass);
        tls = SSLContext.getInstance("TLS");
        tls.init(keys.getKeyManagers(),null,null);
        certificate = store.getCertificate("test").getEncoded();
        Files.write(Path.of("image"),image);
        Files.write(Path.of("preview"),preview);
        Files.write(Path.of("archive"),archive);
        new Thread(() -> accept(lan)).start();
        Files.writeString(Path.of("port.tmp"),""+control.getLocalPort());
        Files.move(Path.of("port.tmp"),Path.of("port"));
        accept(control);
    }

    private void accept(ServerSocket server) {
        while (true) {
            try {
                Socket s = server.accept();
                new Thread(() -> {
                    try (s) { new Session(tls,s,s.getInputStream(),s.getOutputStream(),this).run(); } catch (Exception ignored) {}
                }).start();
            } catch (IOException e) { return; }
        }
    }

    @Override public boolean authorize(String command) throws Exception {
        String token = command.substring(5), hash = Wire.hash(new byte[0],token);
        if (command.startsWith("AUTH")) return hash.equals(proof);
        proof = hash;
        Files.writeString(Path.of("code"),Wire.hash(certificate,token).substring(0,12));
        return true;
    }

    private void item(Session s, int id, String kind, String name, long size, String address, byte[] thumb) {
        try { s.send("ITEM "+id+" "+kind+" "+Wire.name(name)+" "+size+" "+address+" "+thumb.length,thumb,thumb.length); }
        catch (IOException e) { throw new UncheckedIOException(e); }
    }

    @Override public void follow(Session s, long after) {
        String near = "127.0.0.1:"+lan.getLocalPort();
        if (after < 42) item(s,42,"I","合成图片.png",image.length,"-",preview);
        if (after < 43) item(s,43,"F","资料.zip",archive.length,near,new byte[0]);
        if (after < 44) item(s,44,"F","离线.zip",archive.length,"127.0.0.1:1",new byte[0]);
        if (after < 45) item(s,45,"F","已删除.txt",5,near,new byte[0]);
        if (after < 47) item(s,46,"V","很慢.mp4",archive.length,"-",new byte[0]);
        if (after < 47) item(s,47,"F","中断.zip",archive.length,"-",new byte[0]);
    }

    @Override public void fetch(Session s, long id, String mode) throws IOException {
        if (id == 45) { s.send("ERR GONE"); return; }
        if (id == 47) { s.send("DATA 900"); s.send("PART 5",new byte[5],5); s.close(); return; }
        if (id == 46) {
            s.send("DATA 900");
            s.send("PART 5",new byte[5],5);
            try { Thread.sleep(2000); } catch (InterruptedException ignored) {}
            return;
        }
        if (id == 42) new Thread(() -> item(s,48,"F","传输中到达.txt",5,"-",new byte[0])).start();
        byte[] data = mode.equals("PAGE") ? preview : id == 42 ? image : archive;
        s.stream(new ByteArrayInputStream(data),data.length);
    }

    public static void main(String[] args) throws Exception { new Peer(); }
}
