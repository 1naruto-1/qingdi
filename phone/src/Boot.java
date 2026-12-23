package local.qingdi.app;

import android.content.*;

public final class Boot extends BroadcastReceiver {
    @Override public void onReceive(Context c, Intent i) {
        if (Bridge.target(c) != null) c.startForegroundService(new Intent(c,Bridge.class));
    }
}
