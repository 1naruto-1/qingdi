package local.qingdi.app;

import android.Manifest;
import android.app.*;
import android.bluetooth.*;
import android.content.*;
import android.content.pm.PackageManager;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.*;
import android.provider.Settings;
import android.view.*;
import android.widget.*;
import java.util.*;

public final class Home extends Activity {
    private static final int GREEN = 0xff087966, INK = 0xff152f31, GREY = 0xff4d6969;
    private static final String[] NEEDED = Build.VERSION.SDK_INT >= 33
        ? new String[]{Manifest.permission.BLUETOOTH_CONNECT,Manifest.permission.BLUETOOTH_SCAN,Manifest.permission.POST_NOTIFICATIONS}
        : new String[]{Manifest.permission.BLUETOOTH_CONNECT,Manifest.permission.BLUETOOTH_SCAN};
    private final Handler timer = new Handler(Looper.getMainLooper());
    private final List<BluetoothDevice> computers = new ArrayList<>();
    private LinearLayout body, codeBox, setupBox;
    private TextView title, detail, code, dot, qq;
    private Button connect, send, files, battery, other;
    private ArrayAdapter<String> names;
    private AlertDialog picker;

    private int px(int n) { return Math.round(n*getResources().getDisplayMetrics().density); }
    private GradientDrawable shape(int color, int radius) {
        GradientDrawable d = new GradientDrawable();
        d.setCornerRadius(px(radius));
        d.setColor(color);
        return d;
    }
    private LinearLayout.LayoutParams below(int gap) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(-1,-2);
        p.topMargin = px(gap);
        return p;
    }
    private TextView text(LinearLayout parent, String s, int size, int color, int gap, boolean bold) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextColor(color);
        t.setTextSize(size);
        t.setLineSpacing(px(3),1);
        if (bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        parent.addView(t,below(gap));
        return t;
    }
    private Button button(LinearLayout parent, String label, boolean dark, Runnable click) {
        Button b = new Button(this);
        b.setText(label);
        b.setAllCaps(false);
        b.setTextSize(16);
        b.setBackground(shape(dark ? GREEN : 0xffe2f1ec,15));
        b.setTextColor(dark ? Color.WHITE : GREEN);
        b.setOnClickListener(v -> click.run());
        b.setMinHeight(px(50));
        b.setStateListAnimator(null);
        parent.addView(b,below(12));
        return b;
    }
    private LinearLayout card() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setPadding(px(18),px(16),px(18),px(18));
        l.setBackground(shape(Color.WHITE,22));
        body.addView(l,below(16));
        return l;
    }

    @Override public void onCreate(Bundle saved) {
        super.onCreate(saved);
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(0xfff1f6f3);
        body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.setPadding(px(18),px(8),px(18),px(28));
        scroll.addView(body);
        scroll.setOnApplyWindowInsetsListener((v,i) -> {
            android.graphics.Insets in = i.getInsets(WindowInsets.Type.systemBars()|WindowInsets.Type.displayCutout());
            v.setPadding(in.left,in.top,in.right,in.bottom);
            return i;
        });
        LinearLayout head = card();
        LinearLayout row = new LinearLayout(this);
        row.setGravity(Gravity.CENTER_VERTICAL);
        head.addView(row);
        dot = new TextView(this);
        row.addView(dot,new LinearLayout.LayoutParams(px(12),px(12)));
        LinearLayout words = new LinearLayout(this);
        words.setOrientation(LinearLayout.VERTICAL);
        words.setPadding(px(14),0,0,0);
        row.addView(words,new LinearLayout.LayoutParams(0,-2,1));
        title = text(words,"",22,INK,0,true);
        detail = text(words,"",14,GREY,2,false);
        connect = button(head,"连接电脑",true,this::find);
        send = button(head,"发送文件",true,() -> startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT)
            .addCategory(Intent.CATEGORY_OPENABLE).setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE,true),8));

        codeBox = card();
        text(codeBox,"电脑上的配对码一致吗？",17,INK,0,true);
        code = text(codeBox,"",27,GREEN,8,true);
        button(codeBox,"一致",true,() -> Bridge.live.decide(true));
        button(codeBox,"不一致",false,() -> Bridge.live.decide(false));

        setupBox = card();
        text(setupBox,"还需要开启",17,INK,0,true);
        files = button(setupBox,"允许读取新文件",true,() -> open(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION));
        battery = button(setupBox,"允许后台运行",true,() -> open(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS));

        LinearLayout more = card();
        text(more,"自动提醒",17,INK,0,true);
        text(more,"新照片、截图和下载的文件会在电脑上弹窗，点了复制或下载才传原文件。",14,GREY,6,false);
        text(more,"手机重启后也要自动连接，请在应用设置里打开「自启动」。",14,GREY,6,false);
        qq = text(more,"",14,GREY,6,false);
        button(more,"应用设置",false,() -> open(Settings.ACTION_APPLICATION_DETAILS_SETTINGS));
        other = button(more,"换一台电脑",false,this::find);
        setContentView(scroll);

        IntentFilter filter = new IntentFilter(BluetoothDevice.ACTION_FOUND);
        filter.addAction(BluetoothAdapter.ACTION_DISCOVERY_FINISHED);
        registerReceiver(found,filter);
        if (saved == null) offer(getIntent());
    }

    private void open(String action) { startActivity(new Intent(action,Uri.parse("package:"+getPackageName()))); }

    private boolean granted() {
        for (String p : NEEDED) if (checkSelfPermission(p) != PackageManager.PERMISSION_GRANTED) return false;
        return true;
    }

    private BluetoothAdapter adapter() { return getSystemService(BluetoothManager.class).getAdapter(); }

    private void find() {
        if (!granted()) { requestPermissions(NEEDED,7); return; }
        if (!adapter().isEnabled()) { startActivity(new Intent(BluetoothAdapter.ACTION_REQUEST_ENABLE)); return; }
        computers.clear();
        names = new ArrayAdapter<>(this,android.R.layout.simple_list_item_1);
        picker = new AlertDialog.Builder(this).setTitle("正在查找电脑…").setNegativeButton("取消",null)
            .setAdapter(names,(d,n) -> Bridge.live.choose(computers.get(n).getAddress(),names.getItem(n)))
            .setOnDismissListener(d -> { adapter().cancelDiscovery(); picker = null; }).show();
        for (BluetoothDevice d : adapter().getBondedDevices()) add(d);
        adapter().startDiscovery();
    }

    @Override public void onRequestPermissionsResult(int id, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(id,permissions,results);
        if (checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED) return;
        startForegroundService(new Intent(this,Bridge.class));
        if (granted()) timer.postDelayed(this::find,300);
    }

    private void add(BluetoothDevice d) {
        BluetoothClass kind = d.getBluetoothClass();
        if (picker == null || d.getName() == null || computers.contains(d)
            || kind == null || kind.getMajorDeviceClass() != BluetoothClass.Device.Major.COMPUTER) return;
        computers.add(d);
        names.add(d.getName());
    }

    private final BroadcastReceiver found = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) {
            if (BluetoothDevice.ACTION_FOUND.equals(i.getAction())) add(i.getParcelableExtra(BluetoothDevice.EXTRA_DEVICE));
            else if (picker != null) picker.setTitle(computers.isEmpty() ? "没找到，请在电脑上打开轻递窗口" : "选择电脑");
        }
    };

    @Override protected void onNewIntent(Intent intent) { super.onNewIntent(intent); offer(intent); }

    private void offer(Intent i) {
        List<Uri> uris = new ArrayList<>();
        if (Intent.ACTION_SEND.equals(i.getAction())) uris.add(i.getParcelableExtra(Intent.EXTRA_STREAM));
        else if (Intent.ACTION_SEND_MULTIPLE.equals(i.getAction())) {
            List<Uri> many = i.getParcelableArrayListExtra(Intent.EXTRA_STREAM);
            if (many != null) uris.addAll(many);
        }
        if (share(uris)) finish();
    }

    private boolean share(List<Uri> uris) {
        uris.removeIf(u -> u == null || !"content".equals(u.getScheme()));
        if (uris.isEmpty()) return false;
        ClipData clip = ClipData.newRawUri("",uris.get(0));
        for (Uri u : uris.subList(1,uris.size())) clip.addItem(new ClipData.Item(u));
        Intent share = new Intent(this,Bridge.class).setAction("share").addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        share.setClipData(clip);
        startForegroundService(share);
        Bridge b = Bridge.live;
        Toast.makeText(this,b != null && b.online() ? "已提醒电脑" : "连上电脑后会提醒",Toast.LENGTH_SHORT).show();
        return true;
    }

    @Override protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request,result,data);
        if (request != 8 || data == null) return;
        List<Uri> uris = new ArrayList<>();
        ClipData many = data.getClipData();
        for (int n = 0; many != null && n < many.getItemCount(); n++) uris.add(many.getItemAt(n).getUri());
        if (many == null) uris.add(data.getData());
        share(uris);
    }

    private final Runnable refresh = new Runnable() {
        @Override public void run() {
            Bridge b = Bridge.live;
            boolean paired = b != null && b.paired(), online = b != null && b.online();
            boolean pairing = b != null && b.pairing();
            title.setText(online ? "已连接" : paired ? "等待电脑" : pairing ? "正在连接…" : "连接你的电脑");
            detail.setText(paired ? b.computer() : "先在电脑上打开轻递");
            dot.setBackground(shape(online ? 0xff089b76 : 0xffb4c4c0,6));
            connect.setVisibility(paired ? View.GONE : View.VISIBLE);
            send.setVisibility(paired ? View.VISIBLE : View.GONE);
            other.setVisibility(paired ? View.VISIBLE : View.GONE);
            String pin = b == null ? null : b.code();
            codeBox.setVisibility(pin == null ? View.GONE : View.VISIBLE);
            if (pin != null) code.setText(pin.substring(0,4)+"  "+pin.substring(4,8)+"  "+pin.substring(8));
            boolean all = Environment.isExternalStorageManager();
            boolean free = getSystemService(PowerManager.class).isIgnoringBatteryOptimizations(getPackageName());
            files.setVisibility(all ? View.GONE : View.VISIBLE);
            battery.setVisibility(free ? View.GONE : View.VISIBLE);
            setupBox.setVisibility(all && free ? View.GONE : View.VISIBLE);
            qq.setText(Inbox.ready(Home.this) ? "QQ 收到的文件和系统扫描的文档也会提醒。手机重启后，请用数据线连一次电脑。"
                : "要提醒 QQ 收到的文件和系统扫描的文档，请打开 USB 调试，用数据线连一次电脑。");
            timer.postDelayed(this,500);
        }
    };

    @Override protected void onResume() {
        super.onResume();
        if (checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED)
            startForegroundService(new Intent(this,Bridge.class));
        if (Bridge.live != null) Bridge.live.ring();
        refresh.run();
    }
    @Override protected void onPause() { timer.removeCallbacks(refresh); super.onPause(); }
    @Override protected void onDestroy() { unregisterReceiver(found); super.onDestroy(); }
}
