package local.qingdi.app;

import java.io.*;
import java.nio.charset.StandardCharsets;
import javax.net.ssl.SSLContext;

final class Session implements Closeable {
    interface Host {
        boolean authorize(String command) throws Exception;
        void follow(Session session, long after);
        void fetch(Session session, long id, boolean copy) throws IOException;
    }

    private static final int CHUNK = 15000;
    private final Closeable link;
    private final Host host;
    private final InputStream in;
    private final OutputStream out;

    Session(SSLContext context, Closeable link, InputStream in, OutputStream out, Host host) throws IOException {
        this.link = link;
        this.host = host;
        Tls tls = new Tls(context,in,out);
        this.in = tls.in;
        this.out = tls.out;
    }

    void run() throws Exception {
        boolean known = false;
        for (int i = 0; i < 2 && !known; i++) {
            known = host.authorize(Wire.line(in));
            send(known ? "OK" : "DENY");
        }
        while (known) {
            String[] request = Wire.line(in).split(" ");
            long id = Long.parseLong(request[1]);
            switch (request[0]) {
                case "FROM": host.follow(this,id); break;
                case "COPY": host.fetch(this,id,true); break;
                case "SAVE": host.fetch(this,id,false); break;
                default: return;
            }
        }
    }

    void send(String line) throws IOException { send(line,new byte[0],0); }

    synchronized void send(String line, byte[] body, int length) throws IOException {
        byte[] head = (line+"\n").getBytes(StandardCharsets.US_ASCII);
        byte[] frame = new byte[head.length+length];
        System.arraycopy(head,0,frame,0,head.length);
        System.arraycopy(body,0,frame,head.length,length);
        out.write(frame);
    }

    void stream(InputStream data, long total) throws IOException {
        send("DATA "+total);
        byte[] part = new byte[CHUNK];
        while (total > 0) {
            int n = data.read(part,0,(int)Math.min(total,CHUNK));
            if (n <= 0) throw new EOFException();
            send("PART "+n,part,n);
            total -= n;
        }
    }

    @Override public void close() {
        try { link.close(); } catch (IOException ignored) {}
    }
}
