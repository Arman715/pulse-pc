package ru.pulsepc.remote;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.Uri;
import android.net.http.SslCertificate;
import android.net.http.SslError;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsets;
import android.widget.FrameLayout;
import android.webkit.JavascriptInterface;
import android.webkit.RenderProcessGoneDetail;
import android.webkit.SslErrorHandler;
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
import java.net.HttpURLConnection;
import java.net.InetAddress;
import java.net.URL;
import java.security.MessageDigest;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

import javax.net.ssl.HttpsURLConnection;
import javax.net.ssl.SSLException;
import javax.net.ssl.SSLContext;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509TrustManager;

/**
 * Пульт Пульс ПК для Android: страница пульта с компьютера в WebView (та же, что в браузере iPhone) и то, что браузер
 * не умеет, — включить компьютер по сети (Wake-on-LAN). Адрес берётся из QR-кода «Для приложения» (pulsepc://…) или
 * вставляется вручную. Страница открывается только с сохранённого адреса компьютера; чужие ссылки уходят в браузер,
 * а мост PulseAndroid отвечает только этой странице.
 * Канал (план 4). Отпечаток сертификата компьютера известен (QR-код #fp=…&tls=… или подтверждён на телефоне): сначала
 * кабель — https://127.0.0.1:<порт TLS>/<ключ>/r (компьютер пробрасывает порты через adb reverse), потом Wi-Fi —
 * https://<адрес>:<порт TLS>/<ключ>/r; сертификат принимается только с этим отпечатком SHA-256, иначе — отказ.
 * На 127.0.0.1 телефона может слушать любая его программа, поэтому без отпечатка кабель — только чтобы взять отпечаток:
 * ключ телефона туда не уходит, мост закрыт, отпечаток сохраняется после вопроса со сверкой глазами. Без отпечатка по
 * Wi-Fi — как раньше, http (тачпад, файлы и буфер недоступны). Буфер обмена — мост copy/paste, только по проверенному TLS.
 */
public class MainActivity extends Activity {
    private static final int BG = 0xFF121110, INK = 0xFFEDE7DB, INK2 = 0xFFB8B0A2, LINE = 0xFF3A3631, GLOW = 0xFFE8735C;
    private SharedPreferences prefs;
    private WebView web;
    private volatile String base; // http://192.168.1.5:8765/ключ/ (или http://127.0.0.1:…, https://…:порт TLS/…)
    private volatile String current;
    /** Как открыт пульт: "cable-tls" (127.0.0.1 по TLS с отпечатком), "tls" (Wi-Fi с отпечатком), "cable-open" (127.0.0.1 без отпечатка — только взять его) или "wifi" (http). */
    private volatile String channel = "wifi";
    /** Номер попытки открыть пульт: ответ пробы кабеля от прежней попытки не перебивает новую. */
    private int attempt;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private boolean remoteShown;
    /** Что на экране: "wait", "remote" (страница пульта), "offline", "setup" или "other" (отказ, адрес устарел). */
    private String screen = "wait";

    /**
     * Экран приложения в рамке на весь экран: строка состояния и панель навигации спрятаны (появляются поверх, если провести
     * от края, и прячутся сами). Отступы рамки — только от того, что реально видно: выреза камеры, клавиатуры и панелей, если
     * система их всё же показала. Так нижние кнопки пульта не уходят под клавиатуру и кнопки навигации.
     */
    private void show(View content) {
        remoteShown = false;
        screen = content == web ? "remote" : "other";
        if (content != web) destroyWeb();
        FrameLayout frame = new FrameLayout(this);
        frame.setBackgroundColor(BG);
        frame.addView(content, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        if (Build.VERSION.SDK_INT >= 30) {
            // getInsets — только видимые панели: спрятанные дают 0, клавиатура (ime) — свою высоту.
            frame.setOnApplyWindowInsetsListener((v, insets) -> {
                android.graphics.Insets b = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
                v.setPadding(b.left, b.top, b.right, b.bottom);
                return WindowInsets.CONSUMED;
            });
        }
        frameNow = frame;
        setContentView(frame);
        immersive();
    }

    /** Текущая рамка экрана (до Android 11 ей задаётся отступ под клавиатуру). */
    private FrameLayout frameNow;

    /**
     * Весь экран: спрятать строку состояния и панель навигации («липкий» режим — свайп от края показывает их поверх на пару
     * секунд). Android 11+: окно само раздаёт отступы (клавиатура — через ime). До Android 11 в полноэкранном режиме
     * adjustResize окно не сжимает, поэтому высота клавиатуры берётся из видимой части окна (keyboardPad).
     */
    @SuppressWarnings("deprecation")
    private void immersive() {
        try {
            android.view.Window w = getWindow();
            if (Build.VERSION.SDK_INT >= 30) {
                w.setDecorFitsSystemWindows(false);
                android.view.WindowInsetsController c = w.getInsetsController();
                if (c != null) {
                    c.setSystemBarsBehavior(android.view.WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
                    c.hide(WindowInsets.Type.systemBars());
                }
            } else {
                w.getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                        | View.SYSTEM_UI_FLAG_FULLSCREEN | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN);
            }
        } catch (Exception ignored) { }
    }

    /** До Android 11: отступ снизу на высоту клавиатуры (видимая часть окна меньше окна больше чем на 120 dp — это клавиатура). */
    private final android.view.ViewTreeObserver.OnGlobalLayoutListener keyboardPad = () -> {
        FrameLayout f = frameNow;
        if (f == null) return;
        View root = getWindow().getDecorView();
        android.graphics.Rect r = new android.graphics.Rect();
        root.getWindowVisibleDisplayFrame(r);
        int hidden = root.getHeight() - r.bottom;
        int pad = hidden > dp(120) ? hidden : 0;
        if (f.getPaddingBottom() != pad) f.setPadding(0, 0, 0, pad);
    };

    @Override
    public void onWindowFocusChanged(boolean focus) {
        super.onWindowFocusChanged(focus);
        if (focus) immersive();      // после окна вопроса, шторки уведомлений, другой программы — снова на весь экран
    }

    /** «Назад»: в пульте сначала закрывается окно, настройка или папка на странице; выход из приложения — только с главной. */
    @Override
    public void onBackPressed() {
        leave();
    }

    private void leave() {
        if (web != null && remoteShown && web.canGoBack()) web.goBack();
        else super.onBackPressed();
    }

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        getWindow().setStatusBarColor(BG);
        getWindow().setNavigationBarColor(BG);
        if (Build.VERSION.SDK_INT < 30) getWindow().getDecorView().getViewTreeObserver().addOnGlobalLayoutListener(keyboardPad);
        prefs = getSharedPreferences("pulse", Context.MODE_PRIVATE);
        boolean linked = acceptLink(getIntent());
        if (getIntent() != null) getIntent().setData(null);     // после пересоздания активности ссылка не разбирается второй раз
        if (!linked) start();
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        acceptLink(intent);
        intent.setData(null);
    }

    // ------------------------------------------------------------ смена сети и возврат в приложение
    private ConnectivityManager.NetworkCallback netCb;
    private final Runnable recheck = this::recheckChannel;

    @Override
    protected void onResume() {
        super.onResume();
        ui.postDelayed(recheck, 300);
        try {
            ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm != null && netCb == null) {
                netCb = new ConnectivityManager.NetworkCallback() {
                    @Override public void onAvailable(Network n) { netChanged(); }
                    @Override public void onLost(Network n) { netChanged(); }
                };
                cm.registerDefaultNetworkCallback(netCb);
            }
        } catch (Exception ignored) { netCb = null; }
    }

    @Override
    protected void onPause() {
        ui.removeCallbacks(recheck);
        try {
            ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm != null && netCb != null) cm.unregisterNetworkCallback(netCb);
        } catch (Exception ignored) { }
        netCb = null;
        super.onPause();
    }

    /** Сеть появилась или пропала (Wi-Fi, кабель, смена сети): через полсекунды проверить, отвечает ли текущий канал. Из потока системы. */
    private void netChanged() {
        ui.removeCallbacks(recheck);
        ui.postDelayed(recheck, 800);
    }

    /**
     * Канал мог пропасть (кабель выдернули, сеть сменилась, компьютер включили): страница открыта — проверить её канал и, если не
     * отвечает, выбрать заново (кабель, потом Wi-Fi); экран «не отвечает» — попробовать ещё раз.
     */
    private void recheckChannel() {
        if (isFinishing() || screen.equals("wait") || screen.equals("setup")) return;
        if (screen.equals("offline")) { start(); return; }
        if (!screen.equals("remote") || base == null) return;
        final String b = base, ch = channel, fp = prefs.getString("fp", "");
        final int my = attempt;
        new Thread(() -> {
            String probe = b + "manifest.json";
            boolean cable = ch.startsWith("cable");
            boolean ok = "cable-tls".equals(ch) || "tls".equals(ch) ? reachableTls(probe, fp, cable ? 300 : 3000) == 200
                                                                   : reachable(probe, cable ? 300 : 3000, 3000);
            if (!ok) ui.post(() -> { if (my == attempt && screen.equals("remote") && !isFinishing()) start(); });
        }).start();
    }

    /**
     * pulsepc://адрес:порт/ключ/r#fp=<отпечаток>&tls=<порт TLS>. Первый компьютер — запоминается сразу. Другой компьютер
     * (адрес, порт или ключ) или другой отпечаток — только после вопроса на телефоне: ссылку мог подсунуть кто угодно.
     * При смене компьютера или отпечатка ключ телефона стирается (его отдали бы чужому). Ссылка без #fp для того же
     * компьютера отпечаток не трогает. Адреса 127.* в ссылке не принимаются: кабель приложение находит само.
     * Возвращает true, если ссылка разобрана (решение может прийти позже, из вопроса).
     */
    private boolean acceptLink(Intent intent) {
        Uri u = intent == null ? null : intent.getData();
        if (u == null || !"pulsepc".equals(u.getScheme())) return false;
        return acceptLink(u, false);
    }

    /**
     * Разбор ссылки pulsepc://…: открытой камерой или нажатой в чате (typed = false) или вставленной в поле «Адрес» (typed = true).
     * Ссылка могла прийти откуда угодно (мессенджер, чужой снимок, страница), и приложение не отличит снимок кода от нажатия
     * на ссылку в чате: своего сканера у него нет. Поэтому новый для телефона отпечаток принимается только после вопроса со
     * сверкой глазами — даже для первого компьютера. Ссылка с #fp или #tls, которые не читаются (обрезана в мессенджере), не
     * принимается: молча открыть её без шифрования значило бы потерять отпечаток. «Нет» на вставленную ссылку возвращает к полю адреса.
     */
    private boolean acceptLink(Uri u, boolean typed) {
        String http = normalize("http://" + u.getEncodedAuthority() + u.getEncodedPath());
        if (http == null) { if (!typed) Toast.makeText(this, R.string.bad_link, Toast.LENGTH_LONG).show(); return false; }
        String frag = u.getEncodedFragment();
        String rawFp = param(frag, "fp"), rawTls = param(frag, "tls");
        String fp = fingerprint(rawFp);
        int tls = port(rawTls);
        if ((rawFp != null || rawTls != null) && (fp == null || tls <= 0)) {
            // Отпечаток или порт шифрования в ссылке есть, но не читается: не открываем её как простую http-ссылку.
            if (typed) { showSetup(getString(R.string.link_damaged)); return true; }
            Toast.makeText(this, R.string.link_damaged, Toast.LENGTH_LONG).show();
            return false;
        }
        if (fp == null || tls <= 0) { fp = null; tls = 0; }
        String oldUrl = prefs.getString("url", ""), oldFp = prefs.getString("fp", "");
        // Тот же компьютер — тот же ключ в пути (адрес мог поменяться: DHCP). Новый адрес тогда запоминается молча.
        boolean otherPc = !oldUrl.isEmpty() && !samePath(http, oldUrl);
        boolean otherFp = fp != null && !oldFp.isEmpty() && !fp.equals(oldFp);
        boolean newFp = fp != null && oldFp.isEmpty() && !oldUrl.isEmpty();
        // Ссылка с новым для телефона отпечатком (первый компьютер или другой компьютер) — всегда с вопросом: вставлена она
        // или открыта из камеры либо чата, не важно.
        boolean checkFp = fp != null && (otherPc || !fp.equals(oldFp));
        final String f = fp; final int t = tls;
        Runnable apply = () -> {
            SharedPreferences.Editor e = prefs.edit();
            if (otherPc || otherFp) e.remove("token").remove("mac").remove("broadcast");
            else if (newFp) e.remove("token");          // ключ мог уйти по сети открытым — компьютер выдаст новый по шифрованному каналу
            if (otherPc) e.putString("url", http).remove("fp").remove("tls");
            else e.putString("url", http);
            if (f != null) e.putString("fp", f).putInt("tls", t);
            e.apply();
            if (otherFp || otherPc || newFp) forgetSslDecisions();
            start();
        };
        if (!otherPc && !otherFp && !newFp && !checkFp) { apply.run(); return true; }
        String msg = otherPc
                ? getString(R.string.dlg_other_msg, Uri.parse(http).getHost())
                : otherFp
                ? getString(R.string.dlg_otherfp_msg, shortFp(f), shortFp(oldFp))
                : newFp
                ? getString(R.string.dlg_newfp_msg, shortFp(f))
                : getString(R.string.dlg_check_fp, shortFp(f));
        if (otherPc && checkFp) msg = msg + "\n\n" + getString(R.string.dlg_check_fp, shortFp(f));
        styleDialog(new AlertDialog.Builder(this)
                .setTitle(otherPc ? R.string.dlg_other_title : R.string.dlg_cert_title)
                .setMessage(msg)
                .setPositiveButton(otherPc ? R.string.btn_connect : R.string.btn_match, (d, w) -> apply.run())
                .setNegativeButton(R.string.btn_no, (d, w) -> { if (typed) showSetup(null); else start(); })
                .setCancelable(false)
                .show());
        return true;
    }

    /**
     * Что вставлено в поле «Адрес»: полная ссылка для приложения (pulsepc://адрес:порт/ключ/r#fp=…&tls=…, в том числе с
     * http:// вместо pulsepc://) — как ссылка из QR-кода; null — простой адрес без отпечатка (разбирает normalize).
     */
    static Uri typedLink(String s) {
        if (s == null) return null;
        s = s.trim();
        // Схема без учёта регистра: «Pulsepc://», «HTTP://» после вставки из заметок или чата — та же ссылка.
        String low = s.toLowerCase(java.util.Locale.ROOT);
        if (low.startsWith("pulsepc://")) return Uri.parse("pulsepc://" + s.substring(10));
        int hash = s.indexOf('#');
        if (hash < 0 || param(s.substring(hash + 1), "fp") == null) return null;
        if (low.startsWith("http://")) s = s.substring(7);
        return Uri.parse("pulsepc://" + s);
    }

    /** Один компьютер: совпадает ключ адреса в пути (/ключ/r); хост и порт могли смениться. */
    private static boolean samePath(String a, String b) {
        String pa = Uri.parse(a).getPath(), pb = Uri.parse(b).getPath();
        return pa != null && pa.equals(pb);
    }

    /** Забыть решения WebView о сертификатах (после смены компьютера или отпечатка). */
    private void forgetSslDecisions() {
        WebView w = web != null ? web : new WebView(this);
        try { w.clearSslPreferences(); } catch (Exception ignored) { }
        if (w != web) w.destroy();
    }

    /** Отпечаток для сверки глазами: первые 16 цифр группами по 4, прописными (как в программе). */
    static String shortFp(String fp) {
        if (fp == null || fp.length() < 16) return "—";
        String s = fp.substring(0, 16).toUpperCase(java.util.Locale.ROOT);
        return s.substring(0, 4) + " " + s.substring(4, 8) + " " + s.substring(8, 12) + " " + s.substring(12, 16);
    }

    private static String param(String frag, String name) {
        if (frag == null) return null;
        for (String p : frag.split("&")) if (p.startsWith(name + "=")) return Uri.decode(p.substring(name.length() + 1));
        return null;
    }

    private static int port(String s) {
        try { int p = Integer.parseInt(s); return p > 0 && p <= 65535 ? p : 0; } catch (Exception e) { return 0; }
    }

    /** Отпечаток: 43 знака base64url (как в QR-коде) или 64 шестнадцатеричные цифры → 64 строчные hex; иначе null. */
    static String fingerprint(String s) {
        if (s == null) return null;
        s = s.trim();
        if (s.matches("^[0-9A-Fa-f]{64}$")) return s.toLowerCase(java.util.Locale.ROOT);
        if (!s.matches("^[A-Za-z0-9_-]{43}$")) return null;
        try {
            byte[] b = android.util.Base64.decode(s, android.util.Base64.URL_SAFE | android.util.Base64.NO_PADDING | android.util.Base64.NO_WRAP);
            return b.length == 32 ? hex(b) : null;
        } catch (Exception e) { return null; }
    }

    private static String hex(byte[] b) {
        StringBuilder sb = new StringBuilder(b.length * 2);
        for (byte x : b) sb.append(String.format(java.util.Locale.ROOT, "%02x", x & 0xFF));
        return sb.toString();
    }

    private static String sha256(byte[] der) {
        try { return hex(MessageDigest.getInstance("SHA-256").digest(der)); } catch (Exception e) { return null; }
    }

    /** SHA-256 сертификата из ошибки SSL (DER) строчными hex; null — не прочитать. */
    private static String certFingerprint(SslCertificate c) {
        try {
            byte[] der;
            if (Build.VERSION.SDK_INT >= 29) der = c.getX509Certificate().getEncoded();
            else der = SslCertificate.saveState(c).getByteArray("x509-certificate");
            return der == null ? null : sha256(der);
        } catch (Exception e) { return null; }
    }

    /** Сравнение за постоянное время. */
    private static boolean same(String a, String b) {
        return a != null && b != null && MessageDigest.isEqual(a.getBytes(), b.getBytes());
    }

    /**
     * Адрес пульта: только http://частный-адрес:порт/ключ/r (как отдаёт программа). 127.* не принимается: на 127.0.0.1
     * телефона может слушать любая программа телефона, а кабель приложение находит само (с проверкой сертификата).
     */
    static String normalize(String s) {
        if (s == null) return null;
        s = s.trim();
        if (s.startsWith("pulsepc://")) s = "http://" + s.substring(10);
        if (!s.startsWith("http://")) s = "http://" + s;
        Uri u = Uri.parse(s);
        String host = u.getHost(), path = u.getPath();
        if (host == null || path == null || u.getPort() <= 0) return null;
        if (!host.matches("^(10|192\\.168|172\\.(1[6-9]|2\\d|3[01]))\\.[0-9.]+$")) return null;
        if (!path.matches("^/[a-z0-9]{6,32}/(r)?$")) return null;
        if (!path.endsWith("/r")) path = path + "r";
        return "http://" + host + ":" + u.getPort() + path;
    }

    /**
     * Открыть пульт лучшим каналом. Отпечаток известен: кабель по https://127.0.0.1:<порт TLS> (проба с проверкой отпечатка —
     * чужая программа на 127.0.0.1 телефона её не пройдёт), иначе https по Wi-Fi. Отпечатка нет: кабель по http — только
     * чтобы взять отпечаток (ключ телефона туда не уходит, мост закрыт, отпечаток — после вопроса), иначе http по Wi-Fi.
     */
    private void start() {
        String url = prefs.getString("url", "");
        if (url.isEmpty()) { showSetup(null); return; }
        Uri u = Uri.parse(url);
        String path = u.getPath();                         // /ключ/r
        String dir = path.substring(0, path.length() - 1); // /ключ/
        String fp = prefs.getString("fp", "");
        int tls = prefs.getInt("tls", 0);
        boolean pinned = fp.length() == 64 && tls > 0;
        int my = ++attempt;
        showWait();
        new Thread(() -> {
            int cable = pinned ? reachableTls("https://127.0.0.1:" + tls + dir + "manifest.json", fp)
                               : (reachable("http://127.0.0.1:" + u.getPort() + dir + "manifest.json") ? 200 : 0);
            // Не по кабелю — сначала короткая проба по Wi-Fi: иначе выключенный компьютер давал полминуты чёрного экрана,
            // пока страница не сдастся сама.
            int wifi = cable == 200 ? 0 : pinned ? reachableTls("https://" + u.getHost() + ":" + tls + dir + "manifest.json", fp, 3000)
                                                  : probeCode("http://" + u.getHost() + ":" + u.getPort() + dir + "manifest.json", 3000, 3000);
            // Никто не ответил: понять почему. Сертификат не тот (или порт TLS другой, а по http компьютер на месте) — «Сертификат
            // не совпал»; ключ в адресе не тот (404) — «Адрес устарел»; иначе — не отвечает.
            int plain = cable == 200 || wifi == 200 || !pinned || wifi == -1 || cable == -1 ? 0
                      : probeCode("http://" + u.getHost() + ":" + u.getPort() + dir + "manifest.json", 3000, 3000);
            ui.post(() -> {
                if (my != attempt || isFinishing()) return;
                boolean viaCable = cable == 200, viaWifi = wifi == 200;
                if (!viaCable && !viaWifi) {
                    if (pinned && (cable == -1 || wifi == -1 || plain == 200)) showRefused();
                    else if (wifi == 404 || plain == 404) showStale();
                    else showOffline();
                    return;
                }
                String target;
                if (viaCable && pinned) { channel = "cable-tls"; target = "https://127.0.0.1:" + tls + path; }
                else if (viaCable) { channel = "cable-open"; target = "http://127.0.0.1:" + u.getPort() + path; }
                else if (pinned) { channel = "tls"; target = "https://" + u.getHost() + ":" + tls + path; }
                else { channel = "wifi"; target = url; }
                base = target.substring(0, target.length() - 1);
                askedFp = false;
                showRemote(target);
            });
        }).start();
    }

    /** Кабель без отпечатка: на 127.0.0.1 отвечает страница с этим ключом в адресе (кто именно — ещё не известно). */
    private static boolean reachable(String probe) { return reachable(probe, 300, 700); }

    private static boolean reachable(String probe, int connectMs, int readMs) { return probeCode(probe, connectMs, readMs) == 200; }

    /** Код ответа на http-пробу; 0 — не ответил. */
    private static int probeCode(String probe, int connectMs, int readMs) {
        HttpURLConnection c = null;
        try {
            c = (HttpURLConnection) new URL(probe).openConnection();
            c.setConnectTimeout(connectMs);
            c.setReadTimeout(readMs);
            c.setUseCaches(false);
            c.setInstanceFollowRedirects(false);
            return c.getResponseCode();
        } catch (Exception e) {
            return 0;
        } finally {
            if (c != null) c.disconnect();
        }
    }

    /** Кабель с отпечатком: TLS на 127.0.0.1 с сертификатом именно этого компьютера (сверка SHA-256), ответ 200. */
    private static int reachableTls(String probe, String fp) { return reachableTls(probe, fp, 300); }

    /** Код ответа; 0 — не ответил (нет маршрута, порт закрыт, время вышло); -1 — TLS не состоялся (сертификат с другим отпечатком, другой протокол). */
    private static int reachableTls(String probe, String fp, int connectMs) {
        HttpsURLConnection c = null;
        try {
            SSLContext ctx = SSLContext.getInstance("TLS");
            ctx.init(null, new TrustManager[] { new X509TrustManager() {
                @Override public void checkClientTrusted(X509Certificate[] chain, String type) throws CertificateException { throw new CertificateException(); }
                @Override public void checkServerTrusted(X509Certificate[] chain, String type) throws CertificateException {
                    if (chain == null || chain.length == 0 || !same(sha256(chain[0].getEncoded()), fp)) throw new CertificateException("отпечаток");
                }
                @Override public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
            } }, null);
            c = (HttpsURLConnection) new URL(probe).openConnection();
            c.setSSLSocketFactory(ctx.getSocketFactory());
            c.setHostnameVerifier((h, s) -> true);         // имя не проверяется: сертификат закреплён отпечатком
            c.setConnectTimeout(connectMs);
            c.setReadTimeout(1500);
            c.setUseCaches(false);
            c.setInstanceFollowRedirects(false);
            return c.getResponseCode();
        } catch (SSLException e) {
            return -1;
        } catch (Exception e) {
            return 0;
        } finally {
            if (c != null) c.disconnect();
        }
    }

    private void showWait() {
        LinearLayout box = column();
        box.addView(title(getString(R.string.wait_title)));
        box.addView(text(getString(R.string.wait_text)));
        show(scroll(box));
        screen = "wait";
    }

    /** Канал с проверенным сертификатом: кабель по TLS или Wi-Fi по TLS. */
    private boolean pinnedChannel() { return "cable-tls".equals(channel) || "tls".equals(channel); }

    /** Прежний WebView: страница останавливается, мост снимается, процесс страницы отпускается. */
    private void destroyWeb() {
        WebView w = web;
        web = null;
        current = null;
        if (w == null) return;
        if ("cable-open".equals(channel)) forgetCableOrigin();
        // Уничтожение — после текущего вызова: сюда приходят и из обработчиков самого WebView (ошибка загрузки, сертификат).
        try { w.stopLoading(); w.removeJavascriptInterface("PulseAndroid"); } catch (Exception ignored) { }
        ui.post(() -> { try { w.destroy(); } catch (Exception ignored) { } });
    }

    /**
     * Хранилище страницы http://127.0.0.1:<порт> (localStorage и пр.) стирается до и после непроверенной страницы на кабеле:
     * чужая программа на 127.0.0.1 телефона не найдёт там ключ, оставленный прежней страницей, и не оставит своего.
     * Порт не узнать (адреса нет или он без порта) или стереть не вышло — запасной путь: стереть хранилище всех страниц
     * (ключ шифрованного канала тогда придётся получить заново, но чужой странице он не достанется).
     */
    private void forgetCableOrigin() {
        android.webkit.WebStorage ws = android.webkit.WebStorage.getInstance();
        try {
            Uri u = Uri.parse(prefs.getString("url", ""));
            if (u.getPort() > 0) { ws.deleteOrigin("http://127.0.0.1:" + u.getPort()); return; }
        } catch (Exception ignored) { }
        try { ws.deleteAllData(); } catch (Exception ignored) { }
    }

    // ------------------------------------------------------------ пульт
    private void showRemote(String url) {
        destroyWeb();
        if ("cable-open".equals(channel)) forgetCableOrigin();
        web = new WebView(this);
        web.setBackgroundColor(BG);
        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setAllowFileAccess(false);
        s.setAllowContentAccess(false);
        s.setSupportMultipleWindows(false);
        web.addJavascriptInterface(new Bridge(channel), "PulseAndroid");
        // «Выбрать файлы» на экране «Файлы и буфер»: системный выбор файлов — только для проверенной страницы этого компьютера.
        final String pageChannel = channel;
        web.setWebChromeClient(new android.webkit.WebChromeClient() {
            @Override
            public boolean onShowFileChooser(WebView v, android.webkit.ValueCallback<Uri[]> cb, FileChooserParams p) {
                String now = current, b = base;
                boolean ok = ("cable-tls".equals(pageChannel) || "tls".equals(pageChannel)) && pageChannel.equals(channel)
                        && now != null && b != null && now.startsWith(b);
                if (!ok) { cb.onReceiveValue(null); return true; }
                if (picker != null) picker.onReceiveValue(null);
                picker = cb;
                Intent i = new Intent(Intent.ACTION_GET_CONTENT);
                i.addCategory(Intent.CATEGORY_OPENABLE);
                i.setType("*/*");
                i.putExtra(Intent.EXTRA_ALLOW_MULTIPLE, p != null && p.getMode() == FileChooserParams.MODE_OPEN_MULTIPLE);
                try { startActivityForResult(Intent.createChooser(i, getString(R.string.pick_files)), PICK_FILES); }
                catch (Exception e) { picker = null; cb.onReceiveValue(null); }
                return true;
            }
        });
        web.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView v, WebResourceRequest r) {
                String u = r.getUrl().toString();
                String b = base;
                if (b != null && u.startsWith(b)) return false;
                try { startActivity(new Intent(Intent.ACTION_VIEW, r.getUrl())); } catch (Exception ignored) { }
                return true;
            }

            /** Процесс страницы убит системой (мало памяти): без обработчика упало бы всё приложение. */
            @Override
            public boolean onRenderProcessGone(WebView v, RenderProcessGoneDetail d) {
                if (v != web) return true;
                ui.post(() -> { if (!isFinishing()) start(); });
                return true;
            }

            @Override
            public void onPageStarted(WebView v, String u, android.graphics.Bitmap icon) { current = u; }

            @Override
            public void onReceivedError(WebView v, WebResourceRequest r, WebResourceError e) {
                if (r.isForMainFrame()) showOffline();
            }

            /**
             * Сертификат компьютера самоподписанный: принимается, только если канал — TLS (по кабелю или Wi-Fi), адрес — наш и
             * отпечаток SHA-256 совпадает с сохранённым. Иначе — отказ (handler.cancel) и экран «Сертификат не совпал».
             */
            @Override
            public void onReceivedSslError(WebView v, SslErrorHandler handler, SslError error) {
                String fp = prefs.getString("fp", "");
                String at = error.getUrl(), b = base;
                boolean ok = pinnedChannel() && b != null && at != null && at.startsWith(originOf(b))
                        && same(certFingerprint(error.getCertificate()), fp);
                if (ok) { handler.proceed(); return; }
                handler.cancel();
                showRefused();
            }
        });
        show(web);
        remoteShown = true;
        // Ключ телефона — только странице, которой можно его доверить: не непроверенной странице на 127.0.0.1 телефона.
        String token = "cable-open".equals(channel) ? "" : prefs.getString("token", "");
        web.loadUrl(token.isEmpty() ? url : url + "#t=" + Uri.encode(token));
    }

    /** «https://адрес:порт/» из базы пульта. */
    private static String originOf(String b) {
        Uri u = Uri.parse(b);
        return u.getScheme() + "://" + u.getHost() + ":" + u.getPort() + "/";
    }

    /** Отпечаток уже спрошен на этой странице (вопрос — один раз за открытие). */
    private boolean askedFp;

    /**
     * Первый кабель без отпечатка: компьютер прислал отпечаток в state. На 127.0.0.1 телефона могла ответить и чужая программа,
     * поэтому отпечаток принимается только после вопроса со сверкой глазами; потом пульт открывается заново по TLS.
     */
    private void askTrust(String fp, int port) {
        if (askedFp || !"cable-open".equals(channel) || !prefs.getString("fp", "").isEmpty()) return;
        askedFp = true;
        styleDialog(new AlertDialog.Builder(this)
                .setTitle(R.string.trust_title)
                .setMessage(getString(R.string.trust_msg, shortFp(fp)))
                .setPositiveButton(R.string.btn_match, (d, w) -> {
                    if (!prefs.getString("fp", "").isEmpty()) return;          // отпечаток не перезаписывается
                    prefs.edit().putString("fp", fp).putInt("tls", port).apply();
                    forgetSslDecisions();
                    start();
                })
                .setNegativeButton(R.string.btn_no, null)
                .setCancelable(false)
                .show());
    }

    /**
     * Мост для страницы пульта. Проверенный канал (TLS по кабелю или Wi-Fi): ключ, включение компьютера, буфер обмена.
     * Wi-Fi без шифрования (старый QR-код): ключ и включение, буфера нет. Непроверенная страница на 127.0.0.1 телефона:
     * только предложить отпечаток (с вопросом); ключ, буфер и прочее — нет.
     */
    private final class Bridge {
        /** Канал страницы, для которой создан этот мост (не меняется, даже если приложение уже открывает другую). */
        private final String ch;
        private final String home;

        Bridge(String ch) { this.ch = ch; this.home = base; }

        /** Открыта страница этого компьютера (адрес запоминается при каждой загрузке: getUrl() отсюда звать нельзя). */
        private boolean ours() {
            String now = current, b = base;
            return now != null && b != null && b.equals(home) && ch.equals(channel) && now.startsWith(b);
        }

        /** Страница пришла по каналу с проверенным сертификатом. */
        private boolean pinned() { return ours() && ("cable-tls".equals(ch) || "tls".equals(ch)); }

        /** Страница, которой можно хранить ключ: проверенная или Wi-Fi без шифрования (там ключ и так в адресе); не 127.0.0.1 без проверки. */
        private boolean trusted() { return ours() && !"cable-open".equals(ch); }

        /** Отпечаток и порт TLS из state: только на первом кабеле без отпечатка и только после вопроса. Сохранённый не перезаписывается. */
        @JavascriptInterface
        public void tls(String fp, int port) {
            if (!ours() || !"cable-open".equals(ch)) return;
            String f = fingerprint(fp);
            if (f != null && port > 0 && port <= 65535) ui.post(() -> askTrust(f, port));
        }

        /** Канал, которым открыт пульт: cable-tls, tls, cable-open или wifi. */
        @JavascriptInterface
        public String channel() {
            // Свой канал отвечает и до того, как WebView сообщил адрес страницы: страница проверяет его при загрузке.
            String b = base;
            return b != null && b.equals(home) && ch.equals(channel) ? ch : "";
        }

        /** Текст с компьютера («Забрать») — в буфер телефона. До 1 МБ, только по проверенному каналу. */
        @JavascriptInterface
        public boolean copy(String text) {
            if (!pinned() || text == null || text.length() > 1_000_000) return false;
            ui.post(() -> {
                ClipboardManager cm = (ClipboardManager) getSystemService(CLIPBOARD_SERVICE);
                if (cm != null) cm.setPrimaryClip(ClipData.newPlainText(getString(R.string.app_name), text));
            });
            return true;
        }

        /** Текст из буфера телефона для отправки на компьютер. Только по проверенному каналу; null — нет текста или нельзя. */
        @JavascriptInterface
        public String paste() {
            if (!pinned()) return null;
            final String[] out = new String[1];
            CountDownLatch done = new CountDownLatch(1);
            ui.post(() -> {
                try {
                    ClipboardManager cm = (ClipboardManager) getSystemService(CLIPBOARD_SERVICE);
                    ClipData c = cm == null ? null : cm.getPrimaryClip();
                    CharSequence t = c != null && c.getItemCount() > 0 ? c.getItemAt(0).coerceToText(MainActivity.this) : null;
                    out[0] = t == null ? null : t.toString();
                } catch (Exception ignored) { }
                done.countDown();
            });
            try { done.await(1, TimeUnit.SECONDS); } catch (InterruptedException ignored) { }
            String t = out[0];
            return t != null && t.length() <= 1_000_000 ? t : null;
        }

        @JavascriptInterface
        public void saveToken(String token) {
            if (!trusted() || token == null) return;
            if (token.isEmpty()) prefs.edit().remove("token").apply();          // ключ не подошёл (4401) — страница его стёрла
            else if (token.matches("^[A-Za-z0-9_-]{20,100}$")) prefs.edit().putString("token", token).apply();
        }

        @JavascriptInterface
        public void wake(String json) {
            if (!trusted() || json == null || json.length() > 300) return;
            try {
                JSONObject o = new JSONObject(json);
                String mac = o.optString("mac", ""), bc = o.optString("broadcast", "");
                if (mac.matches("^([0-9A-F]{2}:){5}[0-9A-F]{2}$") && bc.matches("^[0-9.]{7,15}$"))
                    prefs.edit().putString("mac", mac).putString("broadcast", bc).apply();
            } catch (Exception ignored) { }
        }

        /**
         * Файл, отданный на компьютере («Забрать» на экране «Файлы и буфер»): одноразовая ссылка dl/… этой же страницы.
         * Только по проверенному каналу; скачивается своим соединением с тем же закреплённым сертификатом и кладётся в
         * «Загрузки/Пульс ПК» (Android 10+) или в папку приложения. false — нельзя.
         */
        @JavascriptInterface
        public boolean download(String path, String name) {
            if (!pinned() || path == null || !path.matches("^dl/[A-Za-z0-9_-]{32}$")) return false;
            final String url = home + path, fp = prefs.getString("fp", "");
            final String file = safeName(name);
            new Thread(() -> {
                Saved s = saveFrom(url, fp, file);
                ui.post(() -> showSaved(s));
            }).start();
            return true;
        }
    }

    /** Итог «Забрать»: где лежит файл (как его видно в проводнике телефона) или почему не сохранился. */
    private static final class Saved {
        String error;   // null — сохранён
        Uri item;       // запись в «Загрузках» (Android 10+): по ней «Открыть»
        String where;   // «Загрузки/Пульс ПК/имя» — точное имя, которое дала система (при совпадении она добавляет « (1)»)
    }

    /** Сообщение после «Забрать»: точное место и кнопка «Открыть»; не вышло — причина. */
    private void showSaved(Saved s) {
        if (isFinishing() || isDestroyed()) return;     // окно ушло, пока файл качался: диалог на закрытое окно уронил бы приложение
        if (s.error != null) { Toast.makeText(this, getString(R.string.save_failed, s.error), Toast.LENGTH_LONG).show(); return; }
        AlertDialog.Builder b = new AlertDialog.Builder(this)
                .setTitle(R.string.saved_title)
                .setMessage(getString(R.string.saved_where, s.where))
                .setNegativeButton(R.string.btn_done, null);
        if (s.item != null) b.setPositiveButton(R.string.btn_open_file, (d, w) -> openSaved(s.item));
        styleDialog(b.show());
    }

    /** Открыть сохранённый файл программой телефона (по типу файла); программы нет — сказать. */
    private void openSaved(Uri item) {
        try {
            String type = getContentResolver().getType(item);
            Intent i = new Intent(Intent.ACTION_VIEW);
            i.setDataAndType(item, type == null ? "*/*" : type);
            i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            startActivity(i);
        } catch (Exception e) {
            Toast.makeText(this, R.string.open_failed, Toast.LENGTH_LONG).show();
        }
    }

    private String safeName(String name) {
        String s = name == null ? "" : name.replaceAll("[\\\\/:*?\"<>|\\p{Cntrl}]", "_").trim();
        if (s.isEmpty() || s.startsWith(".")) s = getString(R.string.file_default) + s;
        return s.length() > 120 ? s.substring(s.length() - 120) : s;
    }

    /**
     * Скачать по закреплённому сертификату (сверка SHA-256) и сохранить. Android 10+: запись в MediaStore.Downloads, папка
     * «Download/Пульс ПК», разрешения не нужны. Пока файл пишется, запись «в ожидании» (IS_PENDING=1 — такие файлы проводник
     * не показывает); флаг снимается только после полной записи, и это проверяется. Любой сбой — запись удаляется, чтобы
     * не осталось ни «ожидающего», ни недописанного файла.
     */
    private Saved saveFrom(String url, String fp, String name) {
        Saved r = new Saved();
        HttpsURLConnection c = null;
        Uri item = null;
        java.io.File partFile = null;
        boolean ok = false;
        android.content.ContentResolver cr = getContentResolver();
        try {
            SSLContext ctx = SSLContext.getInstance("TLS");
            ctx.init(null, new TrustManager[] { new X509TrustManager() {
                @Override public void checkClientTrusted(X509Certificate[] chain, String type) throws CertificateException { throw new CertificateException(); }
                @Override public void checkServerTrusted(X509Certificate[] chain, String type) throws CertificateException {
                    if (chain == null || chain.length == 0 || fp.isEmpty() || !same(sha256(chain[0].getEncoded()), fp)) throw new CertificateException("отпечаток");
                }
                @Override public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
            } }, null);
            c = (HttpsURLConnection) new URL(url).openConnection();
            c.setSSLSocketFactory(ctx.getSocketFactory());
            c.setHostnameVerifier((h, s) -> true);         // имя не проверяется: сертификат закреплён отпечатком
            c.setConnectTimeout(3000);
            c.setReadTimeout(20000);
            c.setUseCaches(false);
            c.setInstanceFollowRedirects(false);
            int code = c.getResponseCode();
            if (code != 200) { r.error = getString(R.string.err_response, code); return r; }
            long expected = c.getContentLengthLong();
            java.io.OutputStream out;
            if (Build.VERSION.SDK_INT >= 29) {
                android.content.ContentValues v = new android.content.ContentValues();
                v.put(android.provider.MediaStore.MediaColumns.DISPLAY_NAME, name);
                v.put(android.provider.MediaStore.MediaColumns.RELATIVE_PATH, android.os.Environment.DIRECTORY_DOWNLOADS + "/Пульс ПК");
                String mime = mimeOf(name);
                if (mime != null) v.put(android.provider.MediaStore.MediaColumns.MIME_TYPE, mime);
                v.put(android.provider.MediaStore.MediaColumns.IS_PENDING, 1);
                item = cr.insert(android.provider.MediaStore.Downloads.EXTERNAL_CONTENT_URI, v);
                if (item == null) { r.error = getString(R.string.err_no_space); return r; }
                out = cr.openOutputStream(item, "w");
                if (out == null) { r.error = getString(R.string.err_no_space); return r; }
            } else {
                java.io.File dir = getExternalFilesDir(android.os.Environment.DIRECTORY_DOWNLOADS);
                if (dir == null) { r.error = getString(R.string.err_no_dir); return r; }
                // Без перезаписи: имя занято — «имя (2).ext», «(3)»…
                java.io.File f = new java.io.File(dir, name);
                int dot = name.lastIndexOf('.');
                String stem = dot > 0 ? name.substring(0, dot) : name, ext = dot > 0 ? name.substring(dot) : "";
                for (int i = 2; f.exists() && i < 10000; i++) f = new java.io.File(dir, stem + " (" + i + ")" + ext);
                if (f.exists()) { r.error = getString(R.string.err_no_name); return r; }
                partFile = f;
                out = new java.io.FileOutputStream(f);
            }
            long written = 0;
            try (java.io.InputStream in = c.getInputStream(); java.io.OutputStream o = out) {
                byte[] buf = new byte[65536];
                for (int n; (n = in.read(buf)) > 0; ) { o.write(buf, 0, n); written += n; }
                o.flush();
            }
            // Связь оборвалась на середине, а поток закончился без ошибки — недописанный файл не выдаётся за готовый.
            if (expected >= 0 && written != expected) { r.error = getString(R.string.err_short); return r; }
            if (item != null) {
                android.content.ContentValues v = new android.content.ContentValues();
                v.put(android.provider.MediaStore.MediaColumns.IS_PENDING, 0);
                if (cr.update(item, v, null, null) < 1) { r.error = getString(R.string.err_pending); return r; }
                // Как файл назвала система (имя занято — она добавляет « (1)») и где он лежит; флаг «в ожидании» точно снят.
                String shown = name, rel = android.os.Environment.DIRECTORY_DOWNLOADS + "/Пульс ПК/";
                try (android.database.Cursor q = cr.query(item, new String[] {
                        android.provider.MediaStore.MediaColumns.DISPLAY_NAME,
                        android.provider.MediaStore.MediaColumns.RELATIVE_PATH,
                        android.provider.MediaStore.MediaColumns.IS_PENDING }, null, null, null)) {
                    if (q != null && q.moveToFirst()) {
                        if (!q.isNull(2) && q.getInt(2) != 0) { r.error = getString(R.string.err_pending); return r; }
                        if (!q.isNull(0)) shown = q.getString(0);
                        if (!q.isNull(1)) rel = q.getString(1);
                    }
                }
                r.item = item;
                r.where = whereOf(rel, shown);
            } else {
                r.where = getString(R.string.where_app_folder, partFile.getName());
            }
            ok = true;
            return r;
        } catch (java.net.SocketTimeoutException e) {
            r.error = getString(R.string.err_timeout);
            return r;
        } catch (javax.net.ssl.SSLHandshakeException | javax.net.ssl.SSLPeerUnverifiedException e) {
            // Только отказ при знакомстве — чужой сертификат. Обрыв посреди скачивания по https — тоже SSLException, но это связь.
            r.error = getString(R.string.err_cert);
            return r;
        } catch (java.net.ProtocolException | java.io.EOFException e) {
            // Поток кончился раньше Content-Length — файл пришёл не целиком.
            r.error = getString(R.string.err_short);
            return r;
        } catch (java.io.IOException e) {
            r.error = getString(R.string.err_connection);
            return r;
        } catch (Exception e) {
            r.error = e.getClass().getSimpleName();
            return r;
        } finally {
            // Не сохранилось — недописанное не остаётся: ни «ожидающая» запись в «Загрузках», ни файл в папке приложения.
            if (!ok) {
                if (item != null) try { cr.delete(item, null, null); } catch (Exception ignored) { }
                if (partFile != null) try { partFile.delete(); } catch (Exception ignored) { }
            }
            if (c != null) c.disconnect();
        }
    }

    /** Тип файла по расширению; не знаем — null (тогда тип определит сама система, имя не меняется). */
    private static String mimeOf(String name) {
        int dot = name.lastIndexOf('.');
        if (dot < 0 || dot == name.length() - 1) return null;
        return android.webkit.MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substring(dot + 1).toLowerCase(java.util.Locale.ROOT));
    }

    /** «Download/Пульс ПК/» + имя → «Загрузки/Пульс ПК/имя» (как папку называет проводник телефона). */
    private String whereOf(String rel, String name) {
        String d = android.os.Environment.DIRECTORY_DOWNLOADS;
        if (rel == null) rel = "";
        if (!rel.isEmpty() && !rel.endsWith("/")) rel = rel + "/";
        if (rel.equals(d + "/") || rel.startsWith(d + "/")) rel = getString(R.string.folder_downloads) + rel.substring(d.length());
        return rel + name;
    }

    // ------------------------------------------------------------ выбор файлов для страницы (<input type=file>)
    private static final int PICK_FILES = 41;
    private android.webkit.ValueCallback<Uri[]> picker;

    @Override
    protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if (request != PICK_FILES || picker == null) return;
        Uri[] got = null;
        if (result == RESULT_OK && data != null) {
            if (data.getClipData() != null) {
                got = new Uri[data.getClipData().getItemCount()];
                for (int i = 0; i < got.length; i++) got[i] = data.getClipData().getItemAt(i).getUri();
            } else if (data.getData() != null) got = new Uri[] { data.getData() };
        }
        picker.onReceiveValue(got);
        picker = null;
    }


    // ------------------------------------------------------------ чужой сертификат
    /** По Wi-Fi ответил компьютер с другим сертификатом: соединение отклонено, страница не открыта. */
    private void showRefused() {
        attempt++;
        LinearLayout box = column();
        box.addView(title(getString(R.string.refused_title)));
        box.addView(text(getString(R.string.refused_text)));
        Button retry = button(getString(R.string.btn_retry), false);
        retry.setOnClickListener(v -> start());
        box.addView(retry);
        Button change = button(getString(R.string.btn_other), false);
        change.setOnClickListener(v -> showSetup(null));
        box.addView(change);
        show(scroll(box));
    }

    /** Компьютер на месте, но по адресу из ссылки такого ключа нет: на нём нажали «Сменить ключ» или поставили программу заново. */
    private void showStale() {
        attempt++;
        LinearLayout box = column();
        box.addView(title(getString(R.string.stale_title)));
        box.addView(text(getString(R.string.stale_text)));
        Button retry = button(getString(R.string.btn_retry), false);
        retry.setOnClickListener(v -> start());
        box.addView(retry);
        Button change = button(getString(R.string.btn_other), false);
        change.setOnClickListener(v -> showSetup(null));
        box.addView(change);
        show(scroll(box));
    }

    // ------------------------------------------------------------ нет связи
    private void showOffline() {
        LinearLayout box = column();
        box.addView(title(getString(R.string.offline_title)));
        box.addView(text(getString(R.string.offline_text)));
        String mac = prefs.getString("mac", "");
        if (!mac.isEmpty()) {
            Button wake = button(getString(R.string.btn_wake), true);
            wake.setOnClickListener(v -> {
                sendWake(mac, prefs.getString("broadcast", "255.255.255.255"));
                Toast.makeText(this, R.string.wake_sent, Toast.LENGTH_LONG).show();
            });
            box.addView(wake);
        } else box.addView(text(getString(R.string.wake_hint)));
        Button retry = button(getString(R.string.btn_retry), false);
        retry.setOnClickListener(v -> start());
        box.addView(retry);
        Button change = button(getString(R.string.btn_other), false);
        change.setOnClickListener(v -> showSetup(null));
        box.addView(change);
        show(scroll(box));
        screen = "offline";
    }

    @Override
    protected void onDestroy() {
        destroyWeb();
        super.onDestroy();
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
        box.addView(title(getString(R.string.setup_title)));
        box.addView(text(getString(R.string.setup_text)));
        EditText field = new EditText(this);
        field.setHint(R.string.setup_hint);
        field.setText(prefs.getString("url", ""));
        field.setTextColor(INK); field.setHintTextColor(0xFF6F6A60);
        field.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        field.setSingleLine(true);
        field.setBackground(round(0xFF121110, LINE));
        field.setPadding(dp(12), dp(10), dp(12), dp(10));
        box.addView(field, lp());
        if (error != null) { TextView e = text(error); e.setTextColor(GLOW); box.addView(e); }
        Button paste = button(getString(R.string.btn_paste), false);
        paste.setOnClickListener(v -> {
            ClipboardManager cm = (ClipboardManager) getSystemService(CLIPBOARD_SERVICE);
            ClipData c = cm == null ? null : cm.getPrimaryClip();
            if (c != null && c.getItemCount() > 0 && c.getItemAt(0).getText() != null) field.setText(c.getItemAt(0).getText());
        });
        box.addView(paste);
        Button open = button(getString(R.string.btn_open), true);
        open.setOnClickListener(v -> {
            // Полная ссылка для приложения (с #fp=…&tls=…) — тем же разбором, что ссылка из QR-кода: отпечаток не теряется.
            Uri link = typedLink(field.getText().toString());
            if (link != null) {
                if (!acceptLink(link, true)) showSetup(getString(R.string.setup_error));
                return;
            }
            String u = normalize(field.getText().toString());
            if (u == null) { showSetup(getString(R.string.setup_error)); return; }
            String old = prefs.getString("url", "");
            if (!u.equals(old)) {
                SharedPreferences.Editor e = prefs.edit().putString("url", u);
                if (old.isEmpty() || !samePath(u, old)) e.remove("token").remove("fp").remove("tls").remove("mac").remove("broadcast");
                e.apply();
            }
            start();
        });
        box.addView(open);
        box.addView(text(getString(R.string.setup_foot)));
        show(scroll(box));
        screen = "setup";
    }

    // ------------------------------------------------------------ вид
    /** Окно вопроса в цветах панели: тёмный лист, кнопки без заглавных, главная — светлая. */
    private void styleDialog(AlertDialog d) {
        try {
            if (d.getWindow() != null) {
                GradientDrawable g = round(0xFF1C1A18, LINE);
                d.getWindow().setBackgroundDrawable(new android.graphics.drawable.InsetDrawable(g, dp(16)));
            }
            int[] ids = { android.R.id.title, android.R.id.message };
            for (int id : ids) { View v = d.findViewById(id); if (v instanceof TextView) ((TextView) v).setTextColor(id == android.R.id.title ? INK : INK2); }
            View t = d.findViewById(getResources().getIdentifier("alertTitle", "id", "android"));
            if (t instanceof TextView) { ((TextView) t).setTextColor(INK); ((TextView) t).setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL)); }
            Button yes = d.getButton(AlertDialog.BUTTON_POSITIVE), no = d.getButton(AlertDialog.BUTTON_NEGATIVE);
            for (Button b : new Button[] { yes, no }) {
                if (b == null) continue;
                b.setAllCaps(false); b.setTextSize(15);
                b.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
                b.setTextColor(b == yes ? INK : INK2);
            }
        } catch (Exception ignored) { }
    }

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
        v.setText(t);
        v.setTextColor(INK); v.setTextSize(28); v.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        v.setLineSpacing(0, 1.05f);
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
        b.setText(t); b.setAllCaps(false); b.setTextSize(15);
        b.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        b.setTextColor(main ? BG : INK2);
        b.setBackground(round(main ? INK : Color.TRANSPARENT, main ? INK : LINE));
        b.setMinHeight(dp(48));
        b.setGravity(Gravity.CENTER);
        b.setLayoutParams(lp());
        return b;
    }
    private GradientDrawable round(int fill, int stroke) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(fill); g.setStroke(dp(1), stroke); g.setCornerRadius(dp(14));
        return g;
    }

}
