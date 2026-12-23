package local.qingdi.app;
import java.nio.file.*;

import java.io.*;
import java.net.*;
import java.security.KeyStore;
import javax.net.ssl.*;

public final class PeerDial {
    public static void main(String[] args) throws Exception {
        int port=Integer.parseInt(args[0]);
        char[] pass=System.getenv("QD_TEST_PASS").toCharArray();
        KeyStore store=KeyStore.getInstance(new File("mock.p12"),pass);
        KeyManagerFactory m=KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
        m.init(store,pass);
        SSLContext tls=SSLContext.getInstance("TLS");
        tls.init(m.getKeyManagers(),null,null);
        byte[] image=new byte[180000];
        for(int i=0;i<image.length;i++)image[i]=(byte)(i*31);
        for(int attempt=0;attempt<40;attempt++){
            SSLSocket s=(SSLSocket)tls.getSocketFactory().createSocket();
            s.setUseClientMode(false);
            try{
                s.connect(new InetSocketAddress("127.0.0.1",port),1500);
                s.setSoTimeout(10000);
                InputStream in=s.getInputStream();
                OutputStream out=s.getOutputStream();
                String line=Wire.line(in);
                if(!line.matches("PAIR [A-F0-9]{64}"))throw new Exception("expected PAIR");
                Wire.send(out,"OK");
                expect(Wire.line(in).equals("NEXT 0"));
                Wire.send(out,"ITEM 99 I "+Wire.name("反向连接.png")+" 0");
                String cmd;
                while((cmd=Wire.line(in)).startsWith("NEXT ")){Thread.sleep(50);Wire.send(out,"NONE");}
                expect(cmd.equals("COPY 99"));
                Wire.send(out,"DATA "+image.length);
                Wire.copy(new ByteArrayInputStream(image),out,image.length);
                Thread.sleep(350);
                Files.writeString(Path.of("done-dial"),"OK");
                s.close();
                return;
            }catch(ConnectException ce){s.close();Thread.sleep(250);}
        }
    }
    static void expect(boolean ok)throws Exception{if(!ok)throw new Exception("protocol mismatch");}
}
