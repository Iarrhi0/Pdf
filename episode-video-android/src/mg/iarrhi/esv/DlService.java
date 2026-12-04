package mg.iarrhi.esv;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.os.Build;
import android.os.IBinder;
import android.os.PowerManager;

/** Garde les téléchargements actifs quand l'appli passe en arrière-plan (notification). */
public final class DlService extends Service {
    private PowerManager.WakeLock lock;
    private volatile boolean alive;

    @Override public IBinder onBind(Intent i) { return null; }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (Esv.app == null) Esv.app = getApplicationContext();
        startForeground(7, build("Téléchargements en cours…", 0));
        if (!alive) {
            alive = true;
            try { lock = ((PowerManager) getSystemService(POWER_SERVICE)).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "esv:dl"); lock.acquire(6 * 3600_000L); } catch (Exception ignored) {}
            new Thread(() -> {
                int idle = 0;
                while (alive) {
                    Esv.sleep(2000);
                    Downloader d = Downloader.get();
                    int act = d.active();
                    long rec = 0, tot = 0;
                    for (Downloader.Job j : d.snapshot()) if (j.state.equals(Downloader.DL)) { rec += j.received; tot += j.total; }
                    if (act == 0) { if (++idle >= 3) break; } else idle = 0;
                    try {
                        ((NotificationManager) getSystemService(NOTIFICATION_SERVICE)).notify(7,
                                build(act + " en cours • " + Esv.size(d.totalSpeed.get()) + "/s", tot > 0 ? (int) (rec * 100 / tot) : 0));
                    } catch (Exception ignored) {}
                }
                alive = false;
                try { if (lock != null && lock.isHeld()) lock.release(); } catch (Exception ignored) {}
                stopForeground(true);
                stopSelf();
            }, "esv-service").start();
        }
        return START_NOT_STICKY;
    }

    private Notification build(String text, int pct) {
        NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        Notification.Builder b;
        if (Build.VERSION.SDK_INT >= 26) {
            nm.createNotificationChannel(new NotificationChannel("dl", "Téléchargements", NotificationManager.IMPORTANCE_LOW));
            b = new Notification.Builder(this, "dl");
        } else b = new Notification.Builder(this);
        Intent open = new Intent(this, MainActivity.class).putExtra("downloads", true).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP);
        PendingIntent pi = PendingIntent.getActivity(this, 1, open, PendingIntent.FLAG_UPDATE_CURRENT | (Build.VERSION.SDK_INT >= 23 ? PendingIntent.FLAG_IMMUTABLE : 0));
        b.setSmallIcon(android.R.drawable.stat_sys_download).setContentTitle("Episode Search Video").setContentText(text).setContentIntent(pi).setOngoing(true);
        if (pct > 0) b.setProgress(100, pct, false);
        return b.build();
    }

    @Override public void onDestroy() { alive = false; super.onDestroy(); }
}
