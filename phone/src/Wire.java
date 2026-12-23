package local.qingdi.app;

import java.io.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.util.Base64;

final class Wire {
    static final int PORT = 41826;
    static String line(InputStream in) throws IOException {
        StringBuilder s = new StringBuilder();
        while (s.length() < 256) {
            int b = in.read();
            if (b == -1) throw new EOFException();
            if (b == 10) return s.toString();
            if (b < 32 || b > 126) break;
            s.append((char)b);
        }
        throw new IOException("Invalid header");
    }

    static void send(OutputStream out, String s) throws IOException {
        out.write((s + "\n").getBytes(StandardCharsets.US_ASCII));
        out.flush();
    }

    static String name(String value) {
        String clean = value.replaceAll("[\\p{Cntrl}/\\\\]", "_");
        if (clean.isEmpty()) clean = "file";
        if (clean.length() > 140) clean = clean.substring(0, 100) + clean.substring(clean.length()-40);
        return Base64.getEncoder().encodeToString(clean.getBytes(StandardCharsets.UTF_8));
    }

    static String hash(byte[] domain, String token) throws GeneralSecurityException {
        MessageDigest d = MessageDigest.getInstance("SHA-256");
        d.update(domain);
        byte[] bytes = d.digest(token.getBytes(StandardCharsets.US_ASCII));
        StringBuilder s = new StringBuilder();
        for (byte b : bytes) s.append(String.format(java.util.Locale.ROOT, "%02X", b & 255));
        return s.toString();
    }

    static boolean same(String a, String b) {
        return MessageDigest.isEqual(a.getBytes(StandardCharsets.US_ASCII),b.getBytes(StandardCharsets.US_ASCII));
    }

    static void copy(InputStream in, OutputStream out, long size) throws IOException {
        byte[] buf = new byte[65536];
        while (size > 0) {
            int n = in.read(buf, 0, (int)Math.min(size, buf.length));
            if (n <= 0) throw new EOFException();
            out.write(buf, 0, n);
            size -= n;
        }
        out.flush();
    }
}
