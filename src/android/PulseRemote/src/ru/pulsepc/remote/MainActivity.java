package ru.pulsepc.remote;

import android.app.Activity;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.webkit.JavascriptInterface;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import org.json.JSONObject;

import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;

/**
 * Пульт Пульс ПК для Android: страница пульта с компьютера в WebView (та же, что в браузере iPhone) и то, что браузер
 * не умеет, — включить компьютер по сети (Wake-on-LAN). Адрес берётся из QR-кода «Для приложения» (pulsepc://…) или
 * вставляется вручную. Страница открывается только с сохранённого адреса компьютера; чужие ссылки уходят в браузер,
 * а мост PulseAndroid отвечает только этой странице.
 */
public class MainActivity extends Activity {
    private static final int BG = 0xFF121110, INK = 0xFFEDE7DB, INK2 = 0xFFB8B0A2, LINE = 0xFF3A3631, GLOW = 0xFFE8735C;
    private SharedPreferences prefs;
    private WebView web;
    private volatile String base; // http://192.168.1.5:8765/ключ/
    private volatile String current;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        getWindow().setStatusBarColor(BG);
        getWindow().setNavigationBarColor(BG);
        prefs = getSharedPreferences("pulse", Context.MODE_PRIVATE);
        if (!acceptLink(getIntent())) start();
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        acceptLink(intent);
    }

    /** pulsepc://адрес:порт/ключ/r → http://адрес:порт/ключ/r. Возвращает true, если ссылка принята. */
    private boolean acceptLink(Intent intent) {
        Uri u = intent == null ? null : intent.getData();
        if (u == null || !"pulsepc".equals(u.getScheme())) return false;
        String http = normalize("http://" + u.getEncodedAuthority() + u.getEncodedPath());
        if (http == null) { Toast.makeText(this, "Непонятная ссылка", Toast.LENGTH_LONG).show(); return false; }
        if (!http.equals(prefs.getString("url", ""))) prefs.edit().putString("url", http).remove("token").apply();
        start();
        return true;
    }

    /** Адрес пульта: только http://частный-адрес:порт/ключ/r (как отдаёт программа). */
    static String normalize(String s) {
        if (s == null) return null;
        s = s.trim();
        if (s.startsWith("pulsepc://")) s = "http://" + s.substring(10);
        if (!s.startsWith("http://")) s = "http://" + s;
        Uri u = Uri.parse(s);
        String host = u.getHost(), path = u.getPath();
        if (host == null || path == null || u.getPort() <= 0) return null;
        if (!host.matches("^(10|127|192\\.168|172\\.(1[6-9]|2\\d|3[01]))\\.[0-9.]+$")) return null;
        if (!path.matches("^/[a-z0-9]{6,32}/(r)?$")) return null;
        if (!path.endsWith("/r")) path = path + "r";
        return "http://" + host + ":" + u.getPort() + path;
    }

    private void start() {
        String url = prefs.getString("url", "");
        if (url.isEmpty()) { showSetup(null); return; }
        base = url.substring(0, url.length() - 1);
        showRemote(url);
    }

    // ------------------------------------------------------------ пульт
    private void showRemote(String url) {
        web = new WebView(this);
        web.setBackgroundColor(BG);
        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setAllowFileAccess(false);
        s.setAllowContentAccess(false);
        s.setSupportMultipleWindows(false);
        web.addJavascriptInterface(new Bridge(), "PulseAndroid");
        web.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView v, WebResourceRequest r) {
                String u = r.getUrl().toString();
                if (u.startsWith(base)) return false;
                try { startActivity(new Intent(Intent.ACTION_VIEW, r.getUrl())); } catch (Exception ignored) { }
                return true;
            }

            @Override
            public void onPageStarted(WebView v, String u, android.graphics.Bitmap icon) { current = u; }

            @Override
            public void onReceivedError(WebView v, WebResourceRequest r, WebResourceError e) {
                if (r.isForMainFrame()) showOffline();
            }
        });
        setContentView(web);
        String token = prefs.getString("token", "");
        web.loadUrl(token.isEmpty() ? url : url + "#t=" + Uri.encode(token));
    }

    /** Мост для страницы пульта: запомнить ключ и адрес для включения компьютера. Только для страницы этого компьютера. */
    private final class Bridge {
        /** Открыта страница этого компьютера (адрес запоминается при каждой загрузке: getUrl() отсюда звать нельзя). */
        private boolean ours() {
            String now = current, b = base;
            return now != null && b != null && now.startsWith(b);
        }

        @JavascriptInterface
        public void saveToken(String token) {
            if (ours() && token != null && token.matches("^[A-Za-z0-9_-]{20,100}$")) prefs.edit().putString("token", token).apply();
        }

        @JavascriptInterface
        public void wake(String json) {
            if (!ours() || json == null || json.length() > 300) return;
            try {
                JSONObject o = new JSONObject(json);
                String mac = o.optString("mac", ""), bc = o.optString("broadcast", "");
                if (mac.matches("^([0-9A-F]{2}:){5}[0-9A-F]{2}$") && bc.matches("^[0-9.]{7,15}$"))
                    prefs.edit().putString("mac", mac).putString("broadcast", bc).apply();
            } catch (Exception ignored) { }
        }
    }

    // ------------------------------------------------------------ нет связи
    private void showOffline() {
        LinearLayout box = column();
        box.addView(title("Компьютер\nне отвечает"));
        box.addView(text("Возможно, он выключен или спит. Если сетевая карта и плата это поддерживают, его можно включить отсюда."));
        String mac = prefs.getString("mac", "");
        if (!mac.isEmpty()) {
            Button wake = button("Включить компьютер", true);
            wake.setOnClickListener(v -> {
                sendWake(mac, prefs.getString("broadcast", "255.255.255.255"));
                Toast.makeText(this, "Сигнал отправлен. Компьютер включится через 10–30 секунд.", Toast.LENGTH_LONG).show();
            });
            box.addView(wake);
        } else box.addView(text("Чтобы кнопка «Включить» появилась, один раз откройте пульт, пока компьютер включён."));
        Button retry = button("Повторить", false);
        retry.setOnClickListener(v -> start());
        box.addView(retry);
        Button change = button("Другой компьютер", false);
        change.setOnClickListener(v -> showSetup(null));
        box.addView(change);
        setContentView(scroll(box));
    }

    /** «Волшебный пакет»: 6 × FF и 16 раз MAC, на порт 9 по широковещательному адресу сети и общему. */
    private static void sendWake(String mac, String broadcast) {
        new Thread(() -> {
            try {
                String[] p = mac.split(":");
                byte[] m = new byte[6];
                for (int i = 0; i < 6; i++) m[i] = (byte) Integer.parseInt(p[i], 16);
                byte[] packet = new byte[102];
                for (int i = 0; i < 6; i++) packet[i] = (byte) 0xFF;
                for (int i = 1; i <= 16; i++) System.arraycopy(m, 0, packet, i * 6, 6);
                try (DatagramSocket s = new DatagramSocket()) {
                    s.setBroadcast(true);
                    for (String to : new String[] { broadcast, "255.255.255.255" })
                        for (int k = 0; k < 3; k++) s.send(new DatagramPacket(packet, packet.length, InetAddress.getByName(to), 9));
                }
            } catch (Exception ignored) { }
        }).start();
    }

    // ------------------------------------------------------------ адрес
    private void showSetup(String error) {
        LinearLayout box = column();
        box.addView(title("Подключить\nкомпьютер"));
        box.addView(text("На компьютере откройте «Пульс ПК» → «Система» → «Пульт с телефона» и наведите камеру на код «Для приложения». Или скопируйте адрес пульта и вставьте сюда."));
        EditText field = new EditText(this);
        field.setHint("http://192.168.1.5:8765/ключ/r");
        field.setText(prefs.getString("url", ""));
        field.setTextColor(INK); field.setHintTextColor(0xFF6F6A60);
        field.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        field.setSingleLine(true);
        field.setBackground(round(0xFF121110, LINE));
        field.setPadding(dp(12), dp(10), dp(12), dp(10));
        box.addView(field, lp());
        if (error != null) { TextView e = text(error); e.setTextColor(GLOW); box.addView(e); }
        Button paste = button("Вставить из буфера", false);
        paste.setOnClickListener(v -> {
            ClipboardManager cm = (ClipboardManager) getSystemService(CLIPBOARD_SERVICE);
            ClipData c = cm == null ? null : cm.getPrimaryClip();
            if (c != null && c.getItemCount() > 0 && c.getItemAt(0).getText() != null) field.setText(c.getItemAt(0).getText());
        });
        box.addView(paste);
        Button open = button("Открыть пульт", true);
        open.setOnClickListener(v -> {
            String u = normalize(field.getText().toString());
            if (u == null) { showSetup("Нужен адрес пульта из раздела «Пульт с телефона»: http://адрес:порт/ключ/r в домашней сети."); return; }
            if (!u.equals(prefs.getString("url", ""))) prefs.edit().putString("url", u).remove("token").apply();
            start();
        });
        box.addView(open);
        box.addView(text("Работает только в домашней сети. Подключение каждый раз подтверждается на компьютере."));
        setContentView(scroll(box));
    }

    // ------------------------------------------------------------ вид
    private int dp(int v) { return Math.round(v * getResources().getDisplayMetrics().density); }
    private LinearLayout.LayoutParams lp() {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        p.topMargin = dp(12);
        return p;
    }
    private LinearLayout column() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setPadding(dp(18), dp(56), dp(18), dp(24));
        return l;
    }
    private View scroll(View v) {
        ScrollView s = new ScrollView(this);
        s.setBackgroundColor(BG);
        s.setFillViewport(true);
        s.addView(v);
        return s;
    }
    private TextView title(String t) {
        TextView v = new TextView(this);
        v.setText(t.toUpperCase());
        v.setTextColor(INK); v.setTextSize(32); v.setTypeface(Typeface.create("sans-serif-condensed", Typeface.BOLD));
        v.setLineSpacing(0, 0.95f);
        return v;
    }
    private TextView text(String t) {
        TextView v = new TextView(this);
        v.setText(t); v.setTextColor(INK2); v.setTextSize(15); v.setLineSpacing(0, 1.2f);
        v.setLayoutParams(lp());
        return v;
    }
    private Button button(String t, boolean main) {
        Button b = new Button(this);
        b.setText(t); b.setAllCaps(true); b.setTextSize(13);
        b.setTypeface(Typeface.create("sans-serif-condensed", Typeface.BOLD));
        b.setTextColor(main ? BG : INK2);
        b.setBackground(round(main ? INK : Color.TRANSPARENT, main ? INK : LINE));
        b.setMinHeight(dp(48));
        b.setGravity(Gravity.CENTER);
        b.setLayoutParams(lp());
        return b;
    }
    private GradientDrawable round(int fill, int stroke) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(fill); g.setStroke(dp(1), stroke); g.setCornerRadius(dp(24));
        return g;
    }

    @Override
    public void onBackPressed() {
        if (web != null && web.canGoBack()) web.goBack();
        else super.onBackPressed();
    }
}
