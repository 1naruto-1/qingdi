package local.qingdi.app;

import android.Manifest;
import android.app.*;
import android.content.*;
import android.content.pm.PackageManager;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.*;
import android.provider.Settings;
import android.view.*;
import android.widget.*;
import java.net.*;
import java.util.*;

public final class Home extends Activity {
    private static final String IMAGES=Build.VERSION.SDK_INT>=33?Manifest.permission.READ_MEDIA_IMAGES:Manifest.permission.READ_EXTERNAL_STORAGE;
    static boolean imagesAllowed(Context c) {return c.checkSelfPermission(IMAGES)==PackageManager.PERMISSION_GRANTED;}
    private static final int GREEN=0xff087966, INK=0xff152f31, GREY=0xff4d6969;
    private final Handler timer=new Handler(Looper.getMainLooper());
    private LinearLayout body, pairBox;
    private TextView address, title, state, guidance, match;
    private Button start, pair, forget;
    private String shown;
    private Uri share;
    private int px(int n){return Math.round(n*getResources().getDisplayMetrics().density);}
    private GradientDrawable shape(int color,int radius){
        GradientDrawable d=new GradientDrawable(); d.setCornerRadius(px(radius));d.setColor(color);return d;
    }
    private LinearLayout.LayoutParams margins(int gap){
        LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(-1,-2);p.topMargin=px(gap);return p;
    }
    private TextView text(LinearLayout parent,String s,int size,int color,int gap,boolean bold){
        TextView t=new TextView(this);t.setText(s);t.setTextColor(color);t.setTextSize(size);
        t.setLineSpacing(px(3),1);if(bold)t.setTypeface(Typeface.DEFAULT_BOLD);
        parent.addView(t,margins(gap));return t;
    }
    private Button button(LinearLayout parent,String label,boolean dark,View.OnClickListener click){
        Button b=new Button(this);b.setText(label);b.setAllCaps(false);b.setTextSize(16);
        b.setBackground(shape(dark?GREEN:0xffe2f1ec,15));b.setTextColor(dark?Color.WHITE:GREEN);
        b.setOnClickListener(click);b.setMinHeight(px(50));parent.addView(b,margins(12));return b;
    }
    private LinearLayout card(){
        LinearLayout l=new LinearLayout(this);l.setOrientation(LinearLayout.VERTICAL);
        l.setPadding(px(18),px(16),px(18),px(18));l.setBackground(shape(Color.WHITE,22));
        body.addView(l,margins(16));return l;
    }

    @Override public void onCreate(Bundle b) {
        super.onCreate(b);
        ScrollView scroll=new ScrollView(this);scroll.setBackgroundColor(0xfff1f6f3);
        body=new LinearLayout(this);body.setOrientation(LinearLayout.VERTICAL);
        body.setPadding(px(21),px(24),px(21),px(32));scroll.addView(body);
        if(Build.VERSION.SDK_INT>=35)scroll.setOnApplyWindowInsetsListener((v,i)->{
            android.graphics.Insets in=i.getInsets(WindowInsets.Type.systemBars()|WindowInsets.Type.displayCutout());
            v.setPadding(in.left,in.top,in.right,in.bottom);return i;
        });
        text(body,"轻递   /   QINGDI",17,GREEN,0,true);
        title=text(body,"手机到电脑",30,INK,8,true);
        text(body,"先传预览，点击复制或下载才取原文件。",14,GREY,5,false);
        pairBox=card();
        text(pairBox,"请核对电脑上的配对码",17,INK,0,true);
        match=text(pairBox,"",27,GREEN,8,true);
        text(pairBox,"只有两边完全相同，才允许这台电脑接收新内容。",14,GREY,6,false);
        button(pairBox,"一致，允许连接",true,v->decide(true));
        button(pairBox,"不是我的电脑",false,v->decide(false));
        pairBox.setVisibility(View.GONE);
        LinearLayout panel=card();
        state=text(panel,"未开启",16,GREEN,0,true);
        address=text(panel,"",18,INK,12,true);address.setTextIsSelectable(true);
        guidance=text(panel,"",14,GREY,8,false);
        start=button(panel,"开启轻递",true,v->{
            if(Bridge.live!=null)stopService(new Intent(this,Bridge.class)); else begin();
        });
        pair=button(panel,"允许新电脑配对",false,v->{Bridge s=Bridge.live;if(s!=null)s.enablePair();});
        final EditText pcInput=new EditText(this);
        pcInput.setSingleLine(true);
        pcInput.setHint("电脑 IP（Wi-Fi Direct 默认 192.168.137.1）");
        pcInput.setText(getSharedPreferences("private",MODE_PRIVATE).getString("pcip","192.168.137.1"));
        pcInput.setTextSize(16);pcInput.setTextColor(INK);
        pcInput.setBackground(shape(0xffeaf3ef,12));
        pcInput.setPadding(px(14),0,px(14),0);
        LinearLayout.LayoutParams ep=new LinearLayout.LayoutParams(-1,px(50));ep.topMargin=px(14);
        panel.addView(pcInput,ep);
        button(panel,"手机主动连电脑（直连推荐）",false,v->{
            String ip=pcInput.getText().toString().trim();
            if(!Bridge.validIpv4(ip)){Toast.makeText(this,"请填正确的电脑 IPv4 地址",Toast.LENGTH_SHORT).show();return;}
            Bridge s=Bridge.live;
            if(s==null){Toast.makeText(this,"请先点上方「开启轻递」",Toast.LENGTH_SHORT).show();return;}
            s.requestDial(ip);
            pcInput.clearFocus();
            Toast.makeText(this,"正在主动连接电脑 "+ip+"，并在手机核对配对码",Toast.LENGTH_LONG).show();
        });
        LinearLayout guide=card();
        text(guide,"连接方式",18,INK,0,true);
        text(guide,"校园网隔离推荐：电脑点「开启直连」，手机在 WLAN 直连里选择电脑并允许，然后回到本页点「手机主动连电脑」（默认地址 192.168.137.1）。若系统提示要断开校园网，请取消。\n\n局域网或手机热点互通时：电脑直接输入上方「无线」地址点「连接手机」即可。",14,GREY,8,false);
        button(guide,"打开 WLAN 设置",false,v->startActivity(new Intent(Settings.ACTION_WIFI_SETTINGS)));
        text(guide,"只监听开启后新拍的照片、截图和下载的图片。要发送其他文件，在文件管理中选择「分享 → 轻递」。不会同步整个相册。",14,GREY,14,false);
        forget=button(guide,"解除电脑配对",false,v->new AlertDialog.Builder(this)
            .setMessage("解除后，电脑需要重新核对配对码。").setNegativeButton("取消",null)
            .setPositiveButton("解除",(d,w)->{Bridge s=Bridge.live;if(s!=null)s.forget();}).show());
        setContentView(scroll);
        if(b==null)offer(getIntent());
    }

    private void decide(boolean accept){
        Bridge s=Bridge.live;if(s!=null)s.decide(shown,accept);
        pairBox.setVisibility(View.GONE);
    }

    @Override protected void onNewIntent(Intent intent){super.onNewIntent(intent);offer(intent);}
    private void offer(Intent i){
        if(i==null||!Intent.ACTION_SEND.equals(i.getAction()))return;
        Uri u=i.getParcelableExtra(Intent.EXTRA_STREAM);
        if(u==null || !"content".equals(u.getScheme()))return;
        new AlertDialog.Builder(this).setTitle("分享给配对电脑？").setMessage("将此文件加入轻递的本次接收列表。")
            .setNegativeButton("取消",null).setPositiveButton("分享",(d,w)->{
                share=u;
                if(Bridge.live==null) begin(); else runBridge();
            }).show();
    }
    private void begin(){
        ArrayList<String> required=new ArrayList<>();
        if(!imagesAllowed(this))required.add(IMAGES);
        if(Build.VERSION.SDK_INT>=33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED)
            required.add(Manifest.permission.POST_NOTIFICATIONS);
        if(required.isEmpty())runBridge();else requestPermissions(required.toArray(new String[0]),7);
    }
    @Override public void onRequestPermissionsResult(int id,String[] names,int[] granted){
        super.onRequestPermissionsResult(id,names,granted);if(id==7)runBridge();
    }
    private void runBridge(){
        Intent i=new Intent(this,Bridge.class).setAction("pair");
        if(share!=null) {i.setAction("share").setData(share).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);share=null;}
        startForegroundService(i);
    }

    private String addresses(){
        List<String> ips=new ArrayList<>();
        try {
            for(NetworkInterface n:Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if(!n.isUp()||n.isLoopback()||n.isPointToPoint())continue;
                String name=n.getName();
                if(!name.matches("(?i)(wlan|swlan|p2p|wifi|softap|ap|bridge|eth|br-|wificond).*"))continue;
                for(InetAddress ip:Collections.list(n.getInetAddresses())){
                    if(!(ip instanceof Inet4Address)||!ip.isSiteLocalAddress())continue;
                    String addr=ip.getHostAddress();
                    boolean direct=name.startsWith("p2p")||addr.startsWith("192.168.137.");
                    String line=(direct?"直连   ":name.startsWith("wlan")?"无线   ":"本机   ")+addr;
                    if(direct)ips.add(0,line);else ips.add(line);
                }
            }
        }catch(Exception ignored){}
        return ips.isEmpty()?"请打开 WLAN 或使用热点地址":String.join("\n",ips);
    }
    private int ticks;
    private final Runnable refresh=new Runnable(){
        public void run(){
            Bridge s=Bridge.live;
            boolean active=s!=null, paired=active&&s.paired(),online=active&&s.online();
            title.setText(online?"电脑已连接":"手机到电脑");
            start.setText(active?"停止轻递":"开启轻递");
            int left=active?s.seconds():0;
            pair.setVisibility(active&&!paired&&left==0?View.VISIBLE:View.GONE);
            forget.setVisibility(paired?View.VISIBLE:View.GONE);
            state.setText(online?"已连接  ·  "+s.watchState():!paired&&left>0?"配对开放中  ·  "+left+" 秒":Bridge.status);
            guidance.setText(!active?"开启后再连接电脑。自动提醒需要完整图片权限。":
                !imagesAllowed(Home.this)?"未授予完整图片权限，自动提醒可能不可用。":
                !paired?"保持本页打开，在电脑输入手机地址，核对两边配对码。":online?"加密直传，不经过中继。":"已配对，等待电脑重连。");
            String p=active?s.code():null;
            if(!Objects.equals(p,shown)){
                shown=p;
                pairBox.setVisibility(p==null?View.GONE:View.VISIBLE);
                if(p!=null) match.setText(p.substring(0,4)+"  "+p.substring(4,8)+"  "+p.substring(8));
            }
            if(ticks++%5==0)address.setText(addresses());
            timer.postDelayed(this,480);
        }
    };
    @Override protected void onResume(){super.onResume();Bridge.visible=true;ticks=0;timer.post(refresh);}
    @Override protected void onPause(){Bridge.visible=false;timer.removeCallbacks(refresh);super.onPause();}
}
