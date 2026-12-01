using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PulsePC.Panels;
using PulsePC.Services;
using Geom = PulsePC.CapsuleCard.Geom;

namespace PulsePC;

/// <summary>
/// Вкладка «Главное» (по одобренному макету B): музыка на размытом фоне обложки (с перемоткой, временем и громкостью
/// программы-плеера), десять быстрых действий 5×2 (Wi‑Fi и Bluetooth — настоящие переключатели, ночной свет, «Тишина»,
/// снимок, диспетчер, блокировка, сон, перезагрузка, выключение через час), закреплённые программы строкой и «Перед игрой».
/// Нет музыки — блок музыки скрыт. «Последнее» — последнее уведомление из истории (вкладка «События»); нет истории — блока нет.
/// Опрос — раз в секунду, пока вкладка видна: ход трека, плитки (кэш радио — в фоне), память «Перед игрой» — раз в 10 с, не в игре.
/// </summary>
internal sealed class TabMain : ICapsuleTab
{
    public string Id => "main";

    private Look K;
    private PanelHost host;
    private CapsuleWindow w;

    // ── музыка
    private Border musicBox;
    private string musicSig = "";
    private PanelMedia.Snap musicSnap;
    private DateTime snapAt;
    private TextBlock posText;
    private Border fill, track;
    private ContentControl volumeHolder;
    private int volumeTries;

    // ── плитки
    private sealed record Spec(string Geom, string Title, string State, bool On, bool Warn, Action Click, string Hint = null);
    private readonly List<(ContentControl Holder, Func<Spec> Make, string[] Sig)> tiles = new();

    // ── «Перед игрой»
    private FrameworkElement pinsTile;
    private Action addPin;
    private Button addApp;
    private TextBlock beforeHead, beforeText;
    private Button prepare, memOnly;
    private long beforeAt;

    // ── «Последнее»
    private Border lastTile;
    private TextBlock lastHead, lastTitle, lastText;
    private ContentControl lastAct;
    private string lastSig = "";
    private int beforeBusy;
    private string wifiName = "";
    private long wifiAt;

    /// <summary>Имя подключённой сети Wi‑Fi (WLAN API); пустая строка — нет. Подменяется в проверках и в снимках.</summary>
    internal static Func<string> WifiName = () => NetDiag.ReadWifi() is { Connected: true } i ? i.Ssid ?? "" : "";

    /// <summary>Громкость программы-плеера (ключ процесса и 0…100) или null. Подменяется в снимках.</summary>
    internal static Func<PanelMedia.Snap, (string Key, int Volume)?> VolumeOf = FindVolume;

    /// <summary>«Перед игрой»: сколько ГБ освободится и каким программам станет легче. Подменяется в снимках.</summary>
    internal static Func<PanelHost, (double Gb, List<string> Names)> BeforeSource = ReadBefore;

    /// <summary>Системная команда выключения (для проверок подменяется: ничего не выключается).</summary>
    internal static Func<string, int> RunShutdown = args => Shell.Run("shutdown.exe", args, 5000).Code;

    internal const string KShutdownAt = "capsule.shutdownAt";

    // ================================================================== сборка
    public FrameworkElement Build(PanelHost h, CapsuleWindow win)
    {
        host = h; w = win; K = win.Look;
        tiles.Clear(); musicSig = ""; musicSnap = null; volumeTries = 0; wifiAt = 0; beforeAt = 0; lastSig = "";
        Radios.Refresh();

        var col = new StackPanel();
        musicBox = new Border { CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 0, 12) };
        col.Children.Add(musicBox);
        RefreshMusic(true);

        col.Children.Add(Actions());
        pinsTile = CardParts.Programs(h, win, true, open => addPin = open);
        col.Children.Add(CardParts.Gapped(pinsTile));
        col.Children.Add(CardParts.Gapped(BeforeGame()));
        col.Children.Add(CardParts.Gapped(LastTile()));
        Tick();
        return col;
    }

    public void Tick()
    {
        if (K == null) return;
        if (addApp != null && pinsTile != null) addApp.Visibility = pinsTile.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (!PanelHarness.Rendering) w.RefreshMusic();
        RefreshMusic(false);
        RefreshTiles();
        RefreshWifi();
        RefreshBefore();
        RefreshLast();
    }

    // ================================================================== музыка
    private static string Sig(PanelMedia.Snap m, ImageSource cover) =>
        m == null || string.IsNullOrEmpty(m.Title) ? "" : string.Join("|", m.App, m.Title, m.Artist, m.Status, m.DurMs, m.CanPrev, m.CanNext, m.CanSeek, cover == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(cover));

    private void RefreshMusic(bool first)
    {
        var m = w.Music;
        if (!ReferenceEquals(m, musicSnap)) { musicSnap = m; snapAt = DateTime.Now; }
        string sig = Sig(m, w.Cover);
        if (sig != musicSig || first)
        {
            musicSig = sig;
            volumeTries = 0;
            musicBox.Child = null;
            posText = null; fill = null; track = null; volumeHolder = null;
            if (sig == "") { musicBox.Visibility = Visibility.Collapsed; return; }
            musicBox.Visibility = Visibility.Visible;
            Music(m);
        }
        if (sig != "")
        {
            double pos = m.PosMs + (m.Status == 4 ? (DateTime.Now - snapAt).TotalMilliseconds : 0);
            if (m.DurMs > 0) pos = Math.Clamp(pos, 0, m.DurMs);
            if (posText != null) posText.Text = CardParts.Clock((long)pos);
            if (fill != null && track != null && m.DurMs > 0) fill.Width = track.ActualWidth * Math.Clamp(pos / m.DurMs, 0, 1);
            if (volumeHolder != null && volumeHolder.Content == null && volumeTries < 4) { volumeTries++; Volume(m); }
        }
    }

    private void Music(PanelMedia.Snap m)
    {
        var small = w.Cover != null ? K.Ink2B : K.Ink3B;      // на цветном фоне мелкий текст светлее
        var inner = new Grid { Margin = new Thickness(16) };
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
        inner.ColumnDefinitions.Add(new ColumnDefinition());
        var art = new Border { Width = 84, Height = 84, CornerRadius = new CornerRadius(12), Background = K.TileHoverB, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        if (w.Cover != null) art.Background = new ImageBrush(w.Cover) { Stretch = Stretch.UniformToFill };
        else art.Child = K.Icon(Geom.Note, 30, K.Ink3B);
        inner.Children.Add(art);

        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(K.Text(PanelMedia.AppName(m.App).ToUpper(L.Culture), 11, small, FontWeights.SemiBold));
        var title = K.Text(m.Title, 19, K.Ink1B, FontWeights.SemiBold); title.FontFamily = K.Display; title.Margin = new Thickness(0, 3, 0, 0);
        col.Children.Add(title);
        col.Children.Add(K.Text(m.Artist, 13.5, K.Ink2B));

        // Перемотка и время: щелчок по полосе перематывает (если плеер позволяет).
        if (m.DurMs > 0)
        {
            var bar = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            posText = K.Text(CardParts.Clock(m.PosMs), 11.5, small); posText.FontFamily = K.Num;
            var end = K.Text(CardParts.Clock(m.DurMs), 11.5, small); end.FontFamily = K.Num;
            var hit = new Border { Height = 18, Background = Brushes.Transparent, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = K.TrackB, VerticalAlignment = VerticalAlignment.Center };
            fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = K.Ink1B, HorizontalAlignment = HorizontalAlignment.Left };
            track.Child = fill;
            var line = track; var f = fill; long dur = m.DurMs;
            line.SizeChanged += (_, _) => f.Width = line.ActualWidth * Math.Clamp(m.PosMs / (double)dur, 0, 1);
            hit.Child = track;
            if (m.CanSeek)
            {
                hit.Cursor = Cursors.Hand;
                System.Windows.Automation.AutomationProperties.SetName(hit, L.T("Перемотка"));
                hit.MouseLeftButtonUp += (_, e) =>
                {
                    double x = Math.Clamp(e.GetPosition(line).X / Math.Max(1, line.ActualWidth), 0, 1);
                    long to = (long)(x * dur);
                    f.Width = line.ActualWidth * x;
                    snapAt = DateTime.Now; musicSnap = m with { PosMs = to };
                    Task.Run(() => { try { PanelMedia.Control("seek", to); } catch { } });
                };
            }
            Grid.SetColumn(hit, 1); Grid.SetColumn(end, 2);
            bar.Children.Add(posText); bar.Children.Add(hit); bar.Children.Add(end);
            col.Children.Add(bar);
        }

        var keys = CardParts.Row(); keys.Margin = new Thickness(-6, 6, 0, 0);
        keys.Children.Add(K.Round(CapsuleWindow.Geo.Prev, L.T("Предыдущий трек"), () => w.Media("prev"), 38, true));
        keys.Children.Add(CardParts.Spacer(6));
        keys.Children.Add(K.Round(m.Status == 4 ? CapsuleWindow.Geo.Pause : CapsuleWindow.Geo.Play, m.Status == 4 ? L.T("Пауза") : L.T("Играть"), () => w.Media("toggle"), 46, true, true));
        keys.Children.Add(CardParts.Spacer(6));
        keys.Children.Add(K.Round(CapsuleWindow.Geo.Next, L.T("Следующий трек"), () => w.Media("next"), 38, true));

        var bottom = new Grid();
        bottom.ColumnDefinitions.Add(new ColumnDefinition());
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.Children.Add(keys);
        volumeHolder = new ContentControl { Width = 190, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), Focusable = false };
        Grid.SetColumn(volumeHolder, 1);
        bottom.Children.Add(volumeHolder);
        col.Children.Add(bottom);
        Grid.SetColumn(col, 1);
        inner.Children.Add(col);

        // Фон: обложка, увеличенная и размытая, под затемнением цветом основы (70 %). Без обложки — обычная плитка.
        if (w.Cover == null) { musicBox.Background = K.TileB; musicBox.Child = inner; Volume(m); return; }
        // Размытие: обложка уменьшается до ~20 px и растягивается плавной интерполяцией — получаются размытые цвета обложки
        // без пересчёта эффекта на каждый кадр; сверху затемнение цветом основы (50 %), берётся не вся обложка, а растянутый кусок.
        var holder = new Border { CornerRadius = new CornerRadius(16) };
        try
        {
            if (w.Cover is BitmapSource src)
            {
                double k = 20.0 / Math.Max(1, src.PixelWidth);
                var tiny = new TransformedBitmap(src, new ScaleTransform(k, k));
                tiny.Freeze();
                var cover = new Border { CornerRadius = new CornerRadius(16), Background = new ImageBrush(tiny) { Stretch = Stretch.UniformToFill, ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Viewbox = new Rect(0, 0.18, 0.62, 0.46) } };
                RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.HighQuality);
                var dim = new Border { CornerRadius = new CornerRadius(16), Background = new SolidColorBrush(Color.FromArgb(128, K.Base.R, K.Base.G, K.Base.B)) };
                var layers = new Grid();
                layers.Children.Add(cover); layers.Children.Add(dim); layers.Children.Add(inner);
                holder.Child = layers;
            }
        }
        catch (Exception ex) { Log.Info("капсула: фон музыки — " + ex.Message); }
        holder.Background = K.TileB;
        holder.Child ??= inner;
        musicBox.Child = holder;
        Volume(m);
    }

    private void Volume(PanelMedia.Snap m)
    {
        if (volumeHolder == null) return;
        (string Key, int Volume)? v = null;
        try { v = VolumeOf(m); } catch (Exception ex) { Log.Info("капсула: громкость плеера — " + ex.Message); }
        if (v == null) return;
        var key = v.Value.Key;
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = K.Icon(Geom.Volume, 16, K.Ink2B); icon.HorizontalAlignment = HorizontalAlignment.Left;
        row.Children.Add(icon);
        var slider = K.Slider(v.Value.Volume, x => RemoteMixer.Set("app", key, x, true), L.T("Громкость плеера"));
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);
        volumeHolder.Content = row;
    }

    private static (string Key, int Volume)? FindVolume(PanelMedia.Snap m)
    {
        CardParts.StartAudio();
        string aumid = (m.App ?? "").ToLowerInvariant(), name = PanelMedia.AppName(m.App);
        foreach (var c in RemoteMixer.Read().Apps)
        {
            string key = c.Key.ToLowerInvariant();
            if (key.Length >= 3 && aumid.Contains(key) || string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase) || key == name.ToLowerInvariant())
                return (c.Key, c.Volume);
        }
        return null;
    }

    // ================================================================== быстрые действия
    private FrameworkElement Actions()
    {
        var g = new UniformGrid { Columns = 5, Rows = 2 };
        void Add(Func<Spec> make)
        {
            var holder = new ContentControl { Margin = new Thickness(3), Focusable = false };
            tiles.Add((holder, make, null));
            g.Children.Add(holder);
        }
        Add(() => { var (on, s) = RadioView(RadioKind.WiFi, wifiName); return new Spec(Geom.Wifi, "Wi‑Fi", s, on, false, () => Toggle(RadioKind.WiFi, "ms-availablenetworks:"), WifiHint(on, TabDevices.PhoneOn())); });
        Add(() => { var (on, s) = RadioView(RadioKind.Bluetooth, null); return new Spec(Geom.Bt, "Bluetooth", s, on, false, () => Toggle(RadioKind.Bluetooth, "ms-settings:bluetooth")); });
        Add(() =>
        {
            var n = NightLight.IsOn();
            return new Spec(Geom.Moon, L.T("Ночной свет"), n == null ? "" : n.Value ? L.T("вкл") : L.T("выкл"), n == true, false, () => { w.CloseCard(); Capsule.Open("ms-settings:nightlight"); });
        });
        Add(() =>
        {
            int min = SilentMinutes();
            return min > 0 ? new Spec(Geom.BellOff, L.F("Тишина · {0} мин", min), "", true, true, () => Silence(host.Settings))
                           : new Spec(Geom.BellOff, L.T("Тишина"), "", false, false, () => Silence(host.Settings));
        });
        Add(() => new Spec(Geom.Region, L.T("Снимок области"), "", false, false, () => { w.CloseCard(); Capsule.Open("ms-screenclip:"); }));
        Add(() => new Spec(Geom.Pulse, L.T("Диспетчер задач"), "", false, false, () => { w.CloseCard(); Capsule.Open("taskmgr.exe"); }));
        Add(() => new Spec(Geom.Lock, L.T("Заблокировать"), "", false, false, () => { w.CloseCard(); CardParts.LockWorkStation(); }));
        Add(() => new Spec(Geom.Sleep, L.T("Сон"), "", false, false, () => { if (CardParts.Ask(L.T("Перевести компьютер в сон?"))) CardParts.SetSuspendState(false, false, false); }));
        Add(() => new Spec(Geom.Restart, L.T("Перезагрузка"), "", false, false, () => { if (CardParts.Ask(L.T("Перезагрузить компьютер? Несохранённое в программах пропадёт."))) Shell.Run("shutdown.exe", "/r /t 0", 5000); }));
        Add(() =>
        {
            var (armed, at) = ShutdownState(host.Settings);
            if (!armed) return new Spec(Geom.Power, L.T("Выкл. через 1 ч"), "", false, false, () => ClickShutdown(host.Settings));
            return new Spec(Geom.Power, at != null ? L.F("Выкл. в {0:HH:mm}", at.Value) : L.T("Выкл. назначено"), L.T("нажмите — отмена"), true, true, () => ClickShutdown(host.Settings));
        });
        return g;
    }

    private void RefreshTiles()
    {
        for (int i = 0; i < tiles.Count; i++)
        {
            var (holder, make, sig) = tiles[i];
            Spec s;
            try { s = make(); } catch (Exception ex) { Log.Info("капсула: плитка — " + ex.Message); continue; }
            var now = new[] { s.Geom, s.Title, s.State, s.On.ToString(), s.Warn.ToString(), s.Hint ?? "" };
            if (sig != null && sig.SequenceEqual(now)) continue;
            tiles[i] = (holder, make, now);
            var tile = K.ActionTile(s.Geom, s.Title, s.State, s.On, s.Click, s.Warn);
            if (s.Hint != null) tile.ToolTip = s.Hint;
            holder.Content = tile;
        }
    }

    /// <summary>Подсказка у плитки Wi‑Fi: включена панель телефона и Wi‑Fi включён — выключение оборвёт и связь с телефоном (M-8).</summary>
    internal static string WifiHint(bool wifiOn, bool phoneOn) => wifiOn && phoneOn ? L.T("Выключит и связь с телефоном: панель телефона работает через Wi‑Fi.") : null;

    /// <summary>Вид плитки радио: (включено, подпись). Нет радио — без подписи; включено — имя сети (только у Wi‑Fi) или «вкл».</summary>
    internal static (bool On, string State) RadioView(RadioKind kind, string ssid)
    {
        var s = Radios.State(kind);
        if (s == null) return (false, "");
        if (!s.Value) return (false, L.T("выкл"));
        return (true, kind == RadioKind.WiFi && !string.IsNullOrEmpty(ssid) ? ssid : L.T("вкл"));
    }

    /// <summary>Щелчок по Wi‑Fi или Bluetooth: переключить настоящее радио; нет доступа — «Параметры», как раньше.</summary>
    private void Toggle(RadioKind kind, string settings)
    {
        var s = Radios.State(kind);
        if (s == null) { w.CloseCard(); Capsule.Open(settings); return; }
        Radios.Set(kind, !s.Value).ContinueWith(t => w.Dispatcher.BeginInvoke(() =>
        {
            if (!(t.IsCompletedSuccessfully && t.Result)) { w.CloseCard(); Capsule.Open(settings); return; }
            RefreshTiles();
        }));
    }

    private void RefreshWifi()
    {
        if (Environment.TickCount64 - wifiAt < 10_000 || GameHooks.InGame) return;
        wifiAt = Environment.TickCount64;
        Task.Run(() => { try { return WifiName(); } catch { return ""; } })
            .ContinueWith(t => w?.Dispatcher.BeginInvoke(() => { if (t.IsCompletedSuccessfully) wifiName = t.Result ?? ""; }));
    }

    // ── «Тишина»: выкл → 1 ч → выкл
    internal static int SilentMinutes() => Capsule.SilentLeft > TimeSpan.Zero ? (int)Math.Ceiling(Capsule.SilentLeft.TotalMinutes) : 0;

    internal static void Silence(AppSettings s) => Capsule.SilenceFor(Capsule.SilentLeft > TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromHours(1));

    // ── «Выкл. через 1 ч»: повторный щелчок отменяет. Состояние — в настройках (capsule.shutdownAt), чтобы его помнили
    // карточка и перезапуск программы: «время в тиках» — мы назначили сами; «?тики» — выключение уже было назначено кем-то
    // другим (код 1190), время неизвестно. Меняется только после успешного ответа shutdown.exe.
    private const int AlreadyPending = 1190, NoneInProgress = 1116;

    /// <summary>Когда компьютер загрузился (подменяется в проверках).</summary>
    internal static Func<DateTime> BootTime = () => DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>Вопрос пользователю (подменяется в проверках).</summary>
    internal static Func<string, bool> Confirm = CardParts.Ask;

    /// <summary>Щелчок по плитке: назначение выключения спрашивает (через час Windows закроет программы без сохранения), отмена — нет.</summary>
    internal static void ClickShutdown(AppSettings s)
    {
        if (!ShutdownState(s).Armed && !Confirm(L.T("Выключить компьютер через час? Несохранённое в программах может пропасть."))) return;
        ToggleShutdown(s);
    }

    /// <summary>Выключение сейчас назначено? At — когда (null — назначено не нами, время неизвестно).</summary>
    internal static (bool Armed, DateTime? At) ShutdownState(AppSettings s)
    {
        string v = s?.Get(KShutdownAt, "") ?? "";
        bool foreign = v.StartsWith('?');
        if (!long.TryParse(foreign ? v[1..] : v, out long ticks) || ticks <= 0) return (false, null);
        var t = new DateTime(ticks);
        var boot = BootTime();
        // Своё: время впереди и назначено после последней загрузки (после перезагрузки назначение Windows уже сброшено).
        if (!foreign) return t > DateTime.Now && t - TimeSpan.FromHours(1) > boot ? (true, t) : (false, null);
        // Чужое: пометка живёт до перезагрузки компьютера и не дольше суток.
        return t > boot && DateTime.Now - t < TimeSpan.FromHours(24) ? (true, null) : (false, null);
    }

    internal static DateTime? ShutdownAt(AppSettings s) => ShutdownState(s).At;

    /// <summary>Щелчок: назначить выключение через час или отменить. Возвращает код shutdown.exe (-1 — не запустился).</summary>
    internal static int ToggleShutdown(AppSettings s, bool save = true)
    {
        int Run(string args) { try { return RunShutdown(args); } catch (Exception ex) { Log.Info("капсула: shutdown — " + ex.Message); return -1; } }
        int code;
        if (ShutdownState(s).Armed)
        {
            code = Run("/a");
            if (code is 0 or NoneInProgress) s.Set(KShutdownAt, "");       // отменено или уже нечего отменять
        }
        else
        {
            code = Run("/s /t 3600");
            if (code == 0) s.Set(KShutdownAt, DateTime.Now.AddHours(1).Ticks.ToString());
            else if (code == AlreadyPending) s.Set(KShutdownAt, "?" + DateTime.Now.Ticks);
        }
        if (save) { try { s.Save(); } catch { } }
        return code;
    }

    // ================================================================== «Последнее»
    private FrameworkElement LastTile()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lastHead = K.Text("", 11, K.Ink3B, FontWeights.SemiBold);
        lastTitle = K.Text("", 14, K.Ink1B, FontWeights.SemiBold); lastTitle.Margin = new Thickness(0, 6, 0, 0);
        lastText = K.Text("", 12.5, K.Ink2B); lastText.Margin = new Thickness(0, 2, 0, 0);
        left.Children.Add(lastHead); left.Children.Add(lastTitle); left.Children.Add(lastText);
        g.Children.Add(left);
        lastAct = new ContentControl { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), Focusable = false };
        Grid.SetColumn(lastAct, 1);
        g.Children.Add(lastAct);
        lastTile = K.Tile(g, new Thickness(16, 14, 16, 14));
        lastTile.Visibility = Visibility.Collapsed;
        return lastTile;
    }

    /// <summary>Последнее уведомление из истории: заголовок, текст, время и кнопка действия, если оно было. Нет истории — блок скрыт.</summary>
    private void RefreshLast()
    {
        if (lastTile == null) return;
        var e = Capsule.History().FirstOrDefault();
        string sig = e == null ? "" : e.At.Ticks + "|" + e.Title + "|" + DateTime.Now.Date.Ticks;
        if (sig == lastSig) return;
        lastSig = sig;
        lastTile.Visibility = e == null ? Visibility.Collapsed : Visibility.Visible;
        if (e == null) return;
        lastHead.Text = (L.T("Последнее") + "  ·  " + TabEvents.When(e.At, DateTime.Now)).ToUpper(L.Culture);
        lastTitle.Text = e.Title;
        lastText.Text = e.Text;
        lastText.Visibility = string.IsNullOrEmpty(e.Text) ? Visibility.Collapsed : Visibility.Visible;
        var act = e.Click;
        lastAct.Content = act == null ? null : K.Pill(L.T("Открыть"), () => { w.CloseCard(); try { act(); } catch (Exception ex) { Log.Error("капсула: действие уведомления", ex); } }, false, 34);
    }

    // ================================================================== «Перед игрой»
    private FrameworkElement BeforeGame()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        beforeHead = K.Text(L.T("Перед игрой").ToUpper(L.Culture), 11, K.Ink3B, FontWeights.SemiBold);
        beforeText = K.Text(L.T("Считаю, сколько памяти можно освободить…"), 13, K.Ink2B);
        beforeText.Margin = new Thickness(0, 6, 0, 0); beforeText.TextWrapping = TextWrapping.Wrap; beforeText.TextTrimming = TextTrimming.None;
        left.Children.Add(beforeHead);
        left.Children.Add(beforeText);
        g.Children.Add(left);
        var right = CardParts.Row();
        prepare = K.Pill(L.T("Подготовить"), () => Boost(true), true, 34);
        memOnly = K.Pill(L.T("Только память"), () => Boost(false), false, 34);
        memOnly.Margin = new Thickness(8, 0, 0, 0);
        addApp = K.Pill("+ " + L.T("Добавить программу"), () => addPin?.Invoke(), false, 34);
        addApp.Margin = new Thickness(0, 0, 8, 0);
        right.Children.Add(addApp); right.Children.Add(prepare); right.Children.Add(memOnly);
        right.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return K.Tile(g, new Thickness(16, 14, 16, 14));
    }

    private void Boost(bool trim)
    {
        if (MemoryBoost.Running) return;
        beforeText.Text = L.T("Идёт очистка…");
        prepare.IsEnabled = memOnly.IsEnabled = false;
        var text = beforeText; var p = prepare; var m = memOnly;
        Task.Run(() => MemoryBoost.Boost(trim, 0, "", false)).ContinueWith(t => w.Dispatcher.BeginInvoke(() =>
        {
            p.IsEnabled = m.IsEnabled = true;
            text.Text = t.IsCompletedSuccessfully ? MemoryBoost.Describe(t.Result) : L.T("Память не освобождена: неизвестная ошибка.");
            beforeAt = Environment.TickCount64;
        }));
    }

    private void RefreshBefore()
    {
        if (beforeHead == null || GameHooks.InGame || MemoryBoost.Running) return;
        if (beforeAt != 0 && Environment.TickCount64 - beforeAt < 10_000) return;
        if (Interlocked.Exchange(ref beforeBusy, 1) != 0) return;
        beforeAt = Environment.TickCount64;
        var h = host; var head = beforeHead; var text = beforeText; var win = w;
        Task.Run(() => BeforeSource(h)).ContinueWith(t =>
        {
            Interlocked.Exchange(ref beforeBusy, 0);
            if (!t.IsCompletedSuccessfully) return;
            var (gb, names) = t.Result;
            win.Dispatcher.BeginInvoke(() =>
            {
                if (MemoryBoost.Running || beforeText != text) return;
                head.Text = (L.T("Перед игрой") + (gb >= 0.1 ? "  ·  " + L.F("освободит ~{0}", MemoryBoost.Gb(gb)) : "")).ToUpper(L.Culture);
                text.Text = names.Count > 0 ? L.F("Разгрузит: {0}", string.Join(", ", names)) : L.T("Фоновых программ с заметной памятью нет.");
            });
        });
    }

    /// <summary>Сколько освободится: кэш ожидания очищается целиком, а сжатые программы отдают примерно половину занятого.</summary>
    internal static double Estimate(double standbyGb, IEnumerable<long> trimBytes) =>
        (double.IsNaN(standbyGb) ? 0 : standbyGb) + trimBytes.Sum() * 0.5 / Fmt.Gib;

    private static (double Gb, List<string> Names) ReadBefore(PanelHost h)
    {
        var st = MemoryBoost.Read();
        var exclude = MemoryBoost.ParseExclude(h?.Settings.Get(MemoryBoost.KExclude, MemoryBoost.DefaultExclude) ?? MemoryBoost.DefaultExclude);
        var top = MemoryBoost.Top(12)
            .Where(x => !MemoryBoost.IsSystem(x.Name) && !exclude.Contains(x.Name) && x.Bytes >= MemoryBoost.MinTrimBytes
                        && !x.Name.Equals("PulsePC", StringComparison.OrdinalIgnoreCase))
            .Take(3).ToList();
        return (Estimate(st.StandbyGb, top.Select(x => x.Bytes)), top.Select(x => x.Name.Length > 0 ? char.ToUpper(x.Name[0]) + x.Name[1..] : x.Name).ToList());
    }
}
