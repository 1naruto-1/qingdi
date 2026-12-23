package local.qingdi.app;

import java.io.*;
import java.nio.ByteBuffer;
import javax.net.ssl.*;

final class Tls {
    private static final ByteBuffer NOTHING = ByteBuffer.allocate(0);
    private final SSLEngine engine;
    private final InputStream source;
    private final OutputStream sink;
    private final ByteBuffer sealed, sealing, opened;

    final InputStream in = new InputStream() {
        @Override public int read() throws IOException {
            byte[] one = new byte[1];
            return read(one,0,1) < 0 ? -1 : one[0] & 255;
        }
        @Override public int read(byte[] b, int off, int len) throws IOException {
            while (!opened.hasRemaining()) {
                if (!unwrap()) return -1;
                handshake();
            }
            int n = Math.min(len,opened.remaining());
            opened.get(b,off,n);
            return n;
        }
    };
    final OutputStream out = new OutputStream() {
        @Override public void write(int b) throws IOException { write(new byte[]{(byte)b},0,1); }
        @Override public void write(byte[] b, int off, int len) throws IOException { wrap(ByteBuffer.wrap(b,off,len)); }
    };

    Tls(SSLContext context, InputStream source, OutputStream sink) throws IOException {
        this.source = source;
        this.sink = sink;
        engine = context.createSSLEngine();
        engine.setUseClientMode(false);
        int packet = engine.getSession().getPacketBufferSize();
        sealed = ByteBuffer.allocate(packet).limit(0);
        sealing = ByteBuffer.allocate(packet);
        opened = ByteBuffer.allocate(engine.getSession().getApplicationBufferSize()*2).limit(0);
        engine.beginHandshake();
        handshake();
    }

    private void handshake() throws IOException {
        while (true) {
            switch (engine.getHandshakeStatus()) {
                case NEED_TASK:
                    for (Runnable t; (t = engine.getDelegatedTask()) != null;) t.run();
                    break;
                case NEED_WRAP: wrap(NOTHING); break;
                case NEED_UNWRAP: if (!unwrap()) throw new EOFException(); break;
                default: return;
            }
        }
    }

    private boolean unwrap() throws IOException {
        while (true) {
            opened.compact();
            SSLEngineResult.Status status;
            try { status = engine.unwrap(sealed,opened).getStatus(); }
            finally { opened.flip(); }
            if (status == SSLEngineResult.Status.OK) return true;
            if (status == SSLEngineResult.Status.CLOSED) return false;
            if (status == SSLEngineResult.Status.BUFFER_OVERFLOW) throw new IOException("TLS overflow");
            sealed.compact();
            int n;
            try { n = source.read(sealed.array(),sealed.position(),sealed.remaining()); 
                if (n > 0) sealed.position(sealed.position()+n);
            } finally { sealed.flip(); }
            if (n < 0) return false;
        }
    }

    private synchronized void wrap(ByteBuffer plain) throws IOException {
        do {
            sealing.clear();
            if (engine.wrap(plain,sealing).getStatus() != SSLEngineResult.Status.OK) throw new IOException("TLS closed");
            sink.write(sealing.array(),0,sealing.position());
        } while (plain.hasRemaining());
        sink.flush();
    }
}
