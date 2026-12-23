package local.qingdi.app;

import java.awt.image.BufferedImage;
import java.io.*;
import java.net.*;
import java.nio.file.*;
import java.security.KeyStore;
import java.util.Arrays;
import java.util.Random;
import javax.imageio.ImageIO;
import javax.net.ssl.*;

public final class Peer {
    private static void expect(boolean ok) throws Exception {if(!ok)throw new Exception("unexpected request");}
    private static byte[] png(int size) throws IOException {
        BufferedImage b=new BufferedImage(size,size,BufferedImage.TYPE_INT_RGB);
        Random r=new Random(5);
        for(int y=0;y<size;y++)for(int x=0;x<size;x++)b.setRGB(x,y,r.nextInt());
        ByteArrayOutputStream stream=new ByteArrayOutputStream();
        ImageIO.write(b,"png",stream);
        return stream.toByteArray();
    }
    public static void main(String[] args) throws Exception {
        byte[] image=png(850), thumb=png(64);
        Files.write(Path.of("source.png"),image);
        char[] pass=System.getenv("QD_TEST_PASS").toCharArray();
        KeyStore store=KeyStore.getInstance(new File("mock.p12"),pass);
        KeyManagerFactory m=KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
        m.init(store,pass);
        SSLContext tls=SSLContext.getInstance("TLS");
        tls.init(m.getKeyManagers(),null,null);
        byte[] cert=store.getCertificate("test").getEncoded();
        try(SSLServerSocket server=(SSLServerSocket)tls.getServerSocketFactory().createServerSocket(0,4,InetAddress.getByName("127.0.0.1"))) {
            server.setSoTimeout(25000);
            Files.writeString(Path.of("port"),""+server.getLocalPort());
            String token="";
            for(int n=0;n<3;n++)try(SSLSocket client=(SSLSocket)server.accept()){
                client.setSoTimeout(7000);
                InputStream in=client.getInputStream();
                OutputStream out=client.getOutputStream();
                if(n==1){
                    try {if(in.read()!=-1)throw new Exception("unexpected data after fingerprint mismatch");}
                    catch(IOException expected){}
                    continue;
                }
                String auth=Wire.line(in);
                if(n==0){
                    expect(auth.matches("PAIR [A-F0-9]{64}"));
                    token=auth.substring(5);
                    Files.writeString(Path.of("code"),Wire.hash(cert,token).substring(0,12));
                }else expect(auth.equals("AUTH "+token));
                Wire.send(out,"OK");
                expect(Wire.line(in).equals("NEXT 0"));
                Wire.send(out,"ITEM 42 I "+Wire.name("合成图片.png")+" "+thumb.length);
                out.write(thumb);out.flush();
                String cmd;
                while((cmd=Wire.line(in)).startsWith("NEXT ")) {
                    expect(cmd.equals("NEXT 42"));Thread.sleep(50);Wire.send(out,"NONE");
                }
                expect(cmd.equals((n==0?"COPY":"SAVE")+" 42"));
                Wire.send(out,"DATA "+image.length);
                Wire.copy(new ByteArrayInputStream(image),out,image.length);
                try{while(Wire.line(in).startsWith("NEXT "))Wire.send(out,"NONE");}catch(IOException expected){}
            }
        }
        Files.writeString(Path.of("done"),"OK");
    }
}
