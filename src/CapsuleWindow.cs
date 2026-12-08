using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PulsePC.Panels;
using PulsePC.Services;

namespace PulsePC;

/// <summary>
/// Окно капсулы. По умолчанию — маленький язычок у верхней кромки, который не мешает; при наведении мыши, уведомлении
/// или начале долгого дела плавно раскрывается (с пружинкой) и сам сворачивается. Перетаскивается вдоль края, место запоминает.
/// Окно шире капсулы и прозрачно: прозрачные места пропускают мышь, а капсула растёт внутри, не дёргая окно.
/// В игре (<see cref="GameHooks.InGame"/>) и при полноэкранном окне спрятано и ничего не опрашивает.
/// </summary>
public sealed class CapsuleWindow : Window
{
    private const double WindowWidth = 1120;
    private readonly PanelHost host;
    private Look look;
    private readonly Grid root = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly Border shell = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, ClipToBounds = true };
    private readonly Border cardHost = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer leave = new() { Interval = TimeSpan.FromMilliseconds(380) };
    private IntPtr hwnd;
    private bool hover, cardOpen, noActivate = true, pollingMusic, expanded, wasHidden = true, dragging;
    private int tick, lane, clicks;
    private bool keySuspended;
    /// <summary>Закрывается при выходе из программы (иначе закрытие — например Alt+F4 на карточке — отменяется).</summary>
    internal bool Exiting;
    private string lastKey = "", lastSig = "";
    private PanelMedia.Snap music;
    private string coverOf;
    private ImageSource cover;
    private double font = 13.5, miniW = 110, miniH = 10, radius = 18;
    private Thickness pad = new(16, 8, 10, 9);
    private Point dragStart;
    private double dragLeft;
    private readonly HashSet<string> seen = new();
    private DateTime popUntil, browserPopAt = DateTime.MinValue;
    private bool pollAgain;
    private int fgPid;
    private string fgExe;
    // Свои списки программ, разобранные из настроек: разбираются заново, только когда строка настройки поменялась (не каждую секунду).
    private string showOverRaw, hideInRaw;
    private List<string> showOver, hideIn;

    public CapsuleWindow(PanelHost host)
    {
        this.host = host;
        Title = L.T("Пульс ПК — капсула");
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = WindowWidth;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000; Top = -32000;
        UseLayoutRounding = true;
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        root.Children.Add(shell);
        root.Children.Add(cardHost);
        root.Margin = new Thickness(0, 0, 0, 36);      // место под тень
        Content = root;
        shell.MouseEnter += (_, _) => { leave.Stop(); if (!hover && Capsule.HoverOpens(host.Settings)) { hover = true; Refresh(); } };
        shell.MouseLeave += (_, _) => leave.Start();
        leave.Tick += (_, _) => { leave.Stop(); if (!shell.IsMouseOver && !dragging) { hover = false; Refresh(); } };
        shell.MouseLeftButtonDown += (_, e) => { clicks = e.ClickCount; dragStart = PointToScreen(e.GetPosition(this)); dragLeft = Left; dragging = false; shell.CaptureMouse(); };
        shell.MouseMove += (_, e) => Drag(e);
        shell.MouseLeftButtonUp += (_, e) => Release(e);
        shell.MouseWheel += (_, e) => { lane += e.Delta > 0 ? -1 : 1; lastKey = ""; Refresh(); };
        shell.Cursor = Cursors.Hand;
        // Файл, брошенный на язычок, уходит на телефон (то же, что зона на вкладке «Устройства»).
        shell.AllowDrop = true;
        shell.DragEnter += (_, e) => FileOver(e);
        shell.DragOver += (_, e) => FileOver(e);
        shell.Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) GiveToPhone(paths); e.Handled = true; };
        Deactivated += (_, _) => CloseCard();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) CloseCard(); };
        SourceInitialized += (_, _) => Prepare();
        timer.Tick += (_, _) => Tick();
    }

    public void Start()
    {
        Restyle();
        Show();
        timer.Start();
        PanelMedia.Changed += MediaChanged;
        Tick();
    }

    /// <summary>
    /// Плеер сам сообщил о перемене (пауза, игра, другой трек, другой плеер — событие GSMTC): перечитать сразу, а не ждать опроса.
    /// Раньше состояние браузера обновлялось только опросом, и видео на паузе капсула ещё долго показывала как «играет».
    /// Событие приходит из чужого потока; идущий опрос не дублируется — после него будет ещё один.
    /// </summary>
    private void MediaChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (wasHidden || !Capsule.ShowMusic(host.Settings)) return;     // спрятана — ничего не опрашивает
        if (pollingMusic) pollAgain = true; else PollMusic();
    });

    /// <summary>Размер и цвета из настроек (стиль может смениться — цвета берутся заново).</summary>
    public void Restyle()
    {
        look = new Look(host.Settings);
        (font, miniW, miniH, radius, pad) = Sizes(Capsule.Size(host.Settings));
        shell.Background = look.BaseB;     // без тени: тень прозрачного окна пересчитывалась бы на каждом кадре
        root.Opacity = Capsule.Opacity(host.Settings);
        Look.Speed = Capsule.AnimSpeed(host.Settings);
        if (hwnd != IntPtr.Zero && !keySuspended) RegisterKey();
        lastKey = "";
        if (double.IsNaN(shell.Width)) { shell.Width = miniW; shell.Height = miniH; }
        lastSig = null;
        Refresh();
        Place();
    }

    /// <summary>Размеры капсулы по настройке «Размер»: шрифт, язычок (ширина, высота), скругление, поля. Ими же рисует предпросмотр в разделе.</summary>
    internal static (double Font, double MiniW, double MiniH, double Radius, Thickness Pad) Sizes(string size) => size switch
    {
        "s" => (12, 84, 8, 14, new Thickness(12, 6, 8, 7)),
        "l" => (15.5, 140, 12, 22, new Thickness(20, 11, 12, 12)),
        _ => (13.5, 110, 10, 18, new Thickness(16, 8, 10, 9)),
    };

    // ================================================================== цикл
    private void Tick()
    {
        tick++;
        // Прячется, когда впереди игра или окно на весь монитор. Игра запущена, но свёрнута или впереди браузер (Alt+Tab) —
        // капсула видна: раньше она пропадала перед любым окном, пока игра работала в фоне.
        // Окно на весь экран прячет капсулу, только если оно на мониторе капсулы (п. 6 обновления 1.6.1). Свои списки —
        // «Всегда показывать над» и «Прятать в» — сильнее этих правил.
        string exe = ForegroundExe();
        var st = host.Settings;
        // Игра впереди — окно на весь экран уже ничего не решает (HideNow смотрит на него только без игры): не проверяется.
        bool game = GameInFront(), hideFull = Capsule.HideFullscreen(st);
        bool hide = Capsule.HideNow(game, !game && hideFull && FullscreenForeground(), hideFull,
            exe, CachedApps(Capsule.KShowOver, ref showOverRaw, ref showOver), CachedApps(Capsule.KHideIn, ref hideInRaw, ref hideIn));
        if (hide)
        {
            if (IsVisible) { CloseCard(true); Hide(); }
            wasHidden = true;
            return;                                   // спрятана — ничего не опрашивает и не рисует
        }
        if (!IsVisible) Show();
        if (wasHidden) { wasHidden = false; SlideIn(); }
        // Опросы — реже, когда нечего показывать: Steam раз в 15 с (идёт загрузка — раз в 5 с; Steam не запущен — файлы не читаются),
        // музыка раз в 4 с, пока играет (раскрыта на музыке — каждую секунду, чтобы кнопки отвечали сразу), не играет — раз в 12 с
        // (на батарее — 20 с).
        if (Capsule.ShowSteam(host.Settings) && tick % (Capsule.Steam().Count > 0 ? 5 : 15) == 1) Task.Run(Capsule.PollSteam);
        if (Capsule.ShowMusic(host.Settings) && !pollingMusic && (lastKey == "music" || tick % Capsule.MusicEvery(music?.Status == 4, PowerWatch.OnBattery) == 0)) PollMusic();
        Place();
        Refresh();
    }

    /// <summary>Обновить сведения о плеере сейчас (вкладка «Главное», пока карточка открыта); идущий опрос не дублируется.</summary>
    internal void RefreshMusic() { if (!pollingMusic) PollMusic(); }

    private void PollMusic()
    {
        pollingMusic = true;
        Task.Run(() =>
        {
            PanelMedia.Snap s = null; byte[] art = null;
            try
            {
                s = PanelMedia.Source();
                if (s != null && s.Title != coverOf) art = PanelMedia.CoverSource();
            }
            catch { /* плеера нет или GSMTC занят — музыки просто не видно */ }
            Dispatcher.BeginInvoke(() =>
            {
                pollingMusic = false;
                music = s;
                if (s != null && s.Title != coverOf) { coverOf = s.Title; cover = Picture(art, 128); }
                if (Exiting) return;                     // капсулу выключили, пока шёл опрос
                if (pollAgain) { pollAgain = false; PollMusic(); }
                else if (!wasHidden) Refresh();          // состояние плеера сразу на язычке; спрятана — не рисуется, как раньше
            });
        });
    }

    internal static ImageSource Picture(byte[] data, int px)
    {
        if (data == null || data.Length == 0) return null;
        try
        {
            var b = new BitmapImage();
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = px; b.StreamSource = new MemoryStream(data); b.EndInit(); b.Freeze();
            return b;
        }
        catch { return null; }
    }

    /// <summary>На капсулу смотрят: открыта карточка или раскрыта сводка с цифрами о ПК (тогда показания нужны часто).</summary>
    internal bool Watched => cardOpen || expanded && lastKey == "summary";
    /// <summary>Карточка открыта (программа на экране: на гибридном ноутбуке можно читать датчики отдельной карты).</summary>
    internal bool CardOpen => cardOpen;

    internal PanelMedia.Snap Music => music;
    internal ImageSource Cover => cover;
    internal Look Look => look;

    // ================================================================== состояние язычка
    /// <summary>
    /// Что показать сейчас. Ничего не перестраивается, если не поменялись ни состояние, ни цифры (подпись sig):
    /// в покое капсула не перерисовывается вовсе — прозрачное окно не нагружает ни процессор, ни видеокарту.
    /// </summary>
    private void Refresh()
    {
        if (cardOpen || look == null) return;
        var now = DateTime.Now;
        int sec = Capsule.NoteSeconds(host.Settings);
        var note = Capsule.Current(now, sec);
        bool notePops = note != null && now - note.Shown < TimeSpan.FromSeconds(note.Kind == Capsule.Kind.Warn ? sec + 2 : sec);

        var lanes = new List<(string Key, string Sig, Func<UIElement> Full, Func<UIElement> Mini)>();
        foreach (var j in Capsule.Jobs())
            lanes.Add(("job:" + j.Key, FormattableString.Invariant($"{j.Frac:0.00}|{j.Text}"), () => JobView(j), () => look.Bar(j.Frac, miniW - 30, 3)));
        foreach (var s in Capsule.Steam())
            lanes.Add(("steam:" + s.Name, (s.Done >> 22).ToString(), () => SteamView(s), () => look.Bar(s.Done / (double)s.Total, miniW - 30, 3)));
        if (music is { Status: 4 }) lanes.Add(("music", music.Title + "|" + (cover != null), MusicView, EqMini));
        foreach (var l in lanes)
        {
            if (!seen.Add(l.Key == "music" ? "music:" + music?.Title : l.Key)) continue;
            // Новое дело — раскрыться на 4 с. Новый трек — по настройке «Выдвигать при новой песне»: из браузера (Shorts, YouTube)
            // по умолчанию не чаще раза в 10 минут (п. 15 обновления 1.6.1).
            if (l.Key == "music")
            {
                bool browser = PanelMedia.IsBrowser(music?.App);
                if (!Capsule.MusicPops(Capsule.MusicPop(host.Settings), browser, now, browserPopAt)) continue;
                if (browser) browserPopAt = now;
            }
            popUntil = now.AddSeconds(4);
        }

        bool open = hover || notePops || now < popUntil;
        string key, sig; Func<UIElement> make;
        var lane0 = lanes.Count > 0 ? lanes[((lane % lanes.Count) + lanes.Count) % lanes.Count] : default;
        if (open)
        {
            if (note != null) { key = "note:" + note.GetHashCode(); sig = ""; make = () => NoteView(note); }
            else if (lanes.Count > 0) { key = lane0.Key; sig = lane0.Sig; make = lane0.Full; }
            else { key = "summary"; sig = (tick / 3).ToString(); make = SummaryView; }      // цифры о ПК — раз в 3 с
        }
        else
        {
            if (note is { Kind: Capsule.Kind.Warn }) { key = "mini:warn"; sig = ""; make = WarnMini; }
            else if (lanes.Count > 0) { key = "mini:" + lane0.Key; sig = lane0.Key.StartsWith("music") ? "" : lane0.Sig; make = lane0.Mini; }
            else { key = "mini:idle"; sig = ""; make = IdleMini; }
        }
        if (key == lastKey && sig == lastSig && open == expanded) return;        // ничего не поменялось — не трогаем
        bool same = key == lastKey && open == expanded;
        bool wasOpen = expanded;
        expanded = open;
        lastKey = key; lastSig = sig;
        Swap(make(), !same, open && !wasOpen);
    }

    private const double Overhang = 40;     // маска уходит за верхний край: скругляются только нижние углы
    private RectangleGeometry clip;
    private int morph;

    /// <summary>
    /// Сменить содержимое. Плавность: капсула сразу получает итоговый размер (раскладка считается один раз), а раскрывается
    /// скруглённая маска — меняется только она, без пересчёта раскладки на каждом кадре. Новое содержимое проявляется.
    /// </summary>
    private void Swap(UIElement view, bool animate, bool opening)
    {
        var box = new Border { Child = view, Padding = expanded ? pad : new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = expanded ? Math.Ceiling(box.DesiredSize.Width) + 2 : miniW;
        double h = expanded ? Math.Ceiling(box.DesiredSize.Height) + 1 : miniH;
        double r = expanded ? radius : miniH * 0.8;
        box.Width = w; box.Height = h;
        if (!expanded) box.VerticalAlignment = VerticalAlignment.Top;
        if (view is FrameworkElement fe && !expanded) { fe.HorizontalAlignment = HorizontalAlignment.Center; fe.VerticalAlignment = VerticalAlignment.Center; }

        var now = clip?.Rect ?? new Rect(0, -Overhang, w, h + Overhang);     // видимая часть сейчас (с учётом идущей анимации)
        double nowW = now.Width, nowH = now.Height - Overhang, nowR = clip?.RadiusX ?? r;
        int id = ++morph;
        if (!animate || Look.Speed <= 0)
        {
            Settle(box, w, h, r);
            return;
        }
        double W = Math.Max(w, nowW), H = Math.Max(h, nowH);
        shell.Width = W; shell.Height = H;
        box.Margin = new Thickness(0);
        shell.Child = box;
        var from = new Rect((W - nowW) / 2, -Overhang, nowW, nowH + Overhang);
        var to = new Rect((W - w) / 2, -Overhang, w, h + Overhang);
        clip = new RectangleGeometry(from, nowR, nowR);
        shell.Clip = clip;
        int ms = opening ? 460 : expanded ? 320 : 300;
        var ease = Look.Smooth;
        var ra = new RectAnimation(from, to, TimeSpan.FromMilliseconds(ms * Look.Speed)) { EasingFunction = ease };
        ra.Completed += (_, _) => { if (id == morph) Settle(box, w, h, r); };
        clip.BeginAnimation(RectangleGeometry.RectProperty, ra);
        clip.BeginAnimation(RectangleGeometry.RadiusXProperty, Look.Anim(nowR, r, ms, ease));
        clip.BeginAnimation(RectangleGeometry.RadiusYProperty, Look.Anim(nowR, r, ms, ease));
        var fade = Look.Anim(0, 1, expanded ? 260 : 160);
        fade.BeginTime = TimeSpan.FromMilliseconds((expanded ? 110 : 40) * Look.Speed);
        box.Opacity = 0;
        box.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Конец перехода: капсула ровно по содержимому, маска — неподвижная.</summary>
    private void Settle(Border box, double w, double h, double r)
    {
        shell.Width = w; shell.Height = h;
        if (shell.Child != box) shell.Child = box;
        clip = new RectangleGeometry(new Rect(0, -Overhang, w, h + Overhang), r, r);
        clip.Freeze();
        shell.Clip = clip;
    }

    // ================================================================== маленький язычок
    private UIElement IdleMini() => look.Pulse(miniW * 0.3, miniH * 0.6, 1.3);

    private UIElement WarnMini()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(look.Dot(look.WarnB, miniH * 0.55));
        var p = look.Pulse(miniW * 0.22, miniH * 0.6, 1.3); p.Margin = new Thickness(6, 0, 0, 0);
        row.Children.Add(p);
        return row;
    }

    private UIElement EqMini()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Height = miniH * 0.7 };
        foreach (var k in new[] { 0.5, 1.0, 0.7, 0.85 })
            row.Children.Add(new Border { Width = 2.5, Height = miniH * 0.7 * k, Background = look.AccentB, CornerRadius = new CornerRadius(1), Margin = new Thickness(1.5, 0, 1.5, 0), VerticalAlignment = VerticalAlignment.Bottom });
        return row;
    }

    // ================================================================== раскрытый язычок
    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

    private static UIElement Gap(double w) => new Border { Width = w };

    private UIElement SummaryView()
    {
        var row = Row();
        row.Children.Add(look.Pulse(22, 12));
        row.Children.Add(Gap(12));
        var live = host.Live();
        var st = host.Settings;
        bool temps = Capsule.Sum(st, Capsule.KSumTemp);
        double cpuT = temps ? Afterburner.CpuTempC() : double.NaN, gpuT = temps ? live?.GpuTemp ?? double.NaN : double.NaN;
        // Четыре мини-показателя в строку: ЦП, ГП (загрузка, с температурой, если она включена), память и пинг.
        string Load(double load, double t) => double.IsNaN(load) ? "" : L.F("{0:0} %", load) + (double.IsNaN(t) || t <= 0 ? "" : " · " + L.F("{0:0}°", t));
        string cpu = Load(live?.CpuLoad ?? double.NaN, cpuT), gpu = Load(live?.GpuLoad ?? double.NaN, gpuT);
        if (cpu != "") Pair(row, "CPU", cpu);
        if (gpu != "") Pair(row, "GPU", gpu);
        if (Capsule.Sum(st, Capsule.KSumMem))
        {
            double free = live?.RamFreeGb ?? double.NaN, total = live?.RamTotalGb ?? double.NaN;
            if (double.IsNaN(free) || double.IsNaN(total)) (total, free) = Metrics.ReadRam();
            if (!double.IsNaN(free) && !double.IsNaN(total) && total > 0) Pair(row, L.T("память"), MemText(free, total));
        }
        double ping = live?.PingMs ?? double.NaN;
        if (!double.IsNaN(ping)) Pair(row, L.T("пинг"), L.F("{0:0} мс", ping));
        if (Capsule.Sum(st, Capsule.KSumDisk)) try
        {
            var sys = new DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
            Pair(row, sys.Name.TrimEnd('\\'), Capsule.Bytes(sys.AvailableFreeSpace));
        }
        catch { }
        if (Capsule.Silent) row.Children.Add(look.Text(L.T("тихо"), font - 1, look.Ink3B));
        row.Children.Add(Gap(4));
        return row;
    }

    /// <summary>Память на язычке: «занято / всего ГБ», как в шапке карточки.</summary>
    internal static string MemText(double free, double total) => L.F("{0:0.0} / {1:0} ГБ", total - free, total);

    private void Pair(StackPanel row, string label, string value)
    {
        row.Children.Add(look.Text(label, font - 1.5, look.Ink3B));
        row.Children.Add(Gap(5));
        row.Children.Add(look.Number(value, font));
        row.Children.Add(Gap(14));
    }

    private UIElement NoteView(Capsule.Note n)
    {
        var row = Row();
        row.Children.Add(look.Dot(n.Kind == Capsule.Kind.Warn ? look.WarnB : look.AccentB, 8));
        row.Children.Add(Gap(10));
        row.Children.Add(look.Text(n.Title, font, look.Ink1B, FontWeights.SemiBold));
        if (!string.IsNullOrEmpty(n.Text))
        {
            row.Children.Add(Gap(10));
            var t = look.Text(n.Text, font - 1, look.Ink2B); t.MaxWidth = 520;
            row.Children.Add(t);
        }
        row.Children.Add(Gap(12));
        if (n.Click != null)
        {
            row.Children.Add(look.Pill(L.T("Открыть"), () => { Capsule.Dismiss(n); try { n.Click(); } catch (Exception ex) { Log.Error("капсула: действие уведомления", ex); } lastKey = ""; Refresh(); }, true, font * 2.1));
            row.Children.Add(Gap(4));
        }
        row.Children.Add(look.Round(Geo.Close, L.T("Убрать"), () => { Capsule.Dismiss(n); lastKey = ""; Refresh(); }, font * 2.1));
        return row;
    }

    private UIElement JobView(Capsule.Job j)
    {
        var row = Row();
        row.Children.Add(look.Ring(j.Frac, font + 8));
        row.Children.Add(Gap(10));
        row.Children.Add(look.Text(j.Title, font, look.Ink1B, FontWeights.SemiBold));
        if (!double.IsNaN(j.Frac)) { row.Children.Add(Gap(10)); row.Children.Add(look.Number(L.F("{0:0} %", j.Frac * 100), font)); }
        if (!string.IsNullOrEmpty(j.Text)) { row.Children.Add(Gap(10)); row.Children.Add(look.Text(j.Text, font - 1, look.Ink3B)); }
        row.Children.Add(Gap(6));
        return row;
    }

    private UIElement SteamView(Capsule.SteamJob s)
    {
        var row = Row();
        row.Children.Add(look.Text(s.Name, font, look.Ink1B, FontWeights.SemiBold));
        row.Children.Add(Gap(12));
        row.Children.Add(look.Bar(s.Done / (double)s.Total, 120, 5));
        row.Children.Add(Gap(12));
        string left = !double.IsNaN(s.Speed) && s.Speed > 0 ? " · " + Fmt.Duration(TimeSpan.FromSeconds((s.Total - s.Done) / s.Speed)) : "";
        row.Children.Add(look.Number(L.F("{0} из {1}", Capsule.Bytes(s.Done), Capsule.Bytes(s.Total)) + left, font - 0.5));
        row.Children.Add(Gap(6));
        return row;
    }

    private UIElement MusicView()
    {
        var m = music;
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        double art = font * 2.6;
        var pic = new Border { Width = art, Height = art, CornerRadius = new CornerRadius(8), Background = look.TileHoverB, Margin = new Thickness(0, 0, 12, 0) };
        if (cover != null) pic.Background = new ImageBrush(cover) { Stretch = Stretch.UniformToFill };
        g.Children.Add(pic);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        var t = look.Text(m.Title, font, look.Ink1B, FontWeights.SemiBold); t.MaxWidth = 240;
        var a = look.Text(string.Join(" · ", new[] { m.Artist, PanelMedia.AppName(m.App) }.Where(x => !string.IsNullOrWhiteSpace(x))), font - 2, look.Ink3B); a.MaxWidth = 240;
        col.Children.Add(t); col.Children.Add(a);
        Grid.SetColumn(col, 1);
        g.Children.Add(col);
        var keys = Row();
        double b = font * 2.3;
        keys.Children.Add(look.Round(Geo.Prev, L.T("Предыдущий трек"), () => Media("prev"), b, true));
        keys.Children.Add(look.Round(m.Status == 4 ? Geo.Pause : Geo.Play, m.Status == 4 ? L.T("Пауза") : L.T("Играть"), () => Media("toggle"), b + 4, true, true));
        keys.Children.Add(look.Round(Geo.Next, L.T("Следующий трек"), () => Media("next"), b, true));
        Grid.SetColumn(keys, 2);
        g.Children.Add(keys);
        return g;
    }

    internal void Media(string act)
    {
        Task.Run(() =>
        {
            int vk = act == "next" ? 0xB0 : act == "prev" ? 0xB1 : 0xB3;
            try { if (PanelMedia.Control(act, 0) != PanelMedia.Ctl.Done) PanelMedia.MediaKey(vk); }
            catch { try { PanelMedia.MediaKey(vk); } catch { } }
            Thread.Sleep(250);
            Dispatcher.BeginInvoke(PollMusic);
        });
    }

    // ================================================================== мышь: щелчок и перетаскивание
    private void Drag(MouseEventArgs e)
    {
        if (!shell.IsMouseCaptured) return;
        var p = PointToScreen(e.GetPosition(this));
        double dx = p.X - dragStart.X;
        if (!dragging && Math.Abs(dx) < 6) return;
        dragging = true;
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        Left = dragLeft + m.Transform(new Vector(dx, 0)).X;
    }

    private void Release(MouseButtonEventArgs e)
    {
        bool wasDrag = dragging;
        if (shell.IsMouseCaptured) shell.ReleaseMouseCapture();
        dragging = false;
        if (wasDrag)
        {
            var (l, w) = ScreenSpan();
            Capsule.SetX(host.Settings, (Left + Width / 2 - l) / w);
            return;
        }
        if (e.OriginalSource is DependencyObject d && InsideButton(d)) return;     // нажата кнопка внутри — она сама
        if (Capsule.Current(DateTime.Now, Capsule.NoteSeconds(host.Settings)) is { Click: { } act } n)
        {
            Capsule.Dismiss(n);
            try { act(); } catch (Exception ex) { Log.Error("капсула: действие уведомления", ex); }
            lastKey = ""; Refresh();
            return;
        }
        if (Capsule.DoubleClick(host.Settings) && clicks < 2) return;
        OpenCard();
    }

    private static bool InsideButton(DependencyObject d)
    {
        for (; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is Button) return true;
        return false;
    }

    // ================================================================== карточка
    /// <summary>Поля вокруг карточки под её тень (внутри прокрутки — иначе тень обрезалась бы).</summary>
    private const double ShadowPad = 36;
    /// <summary>Видимая ширина открытой карточки (DIP, с учётом масштаба) — для места на экране.</summary>
    private double cardVisualW = 1042;

    /// <summary>Рабочая область монитора капсулы в DIP: ширина и высота от верхнего края монитора до панели задач.</summary>
    private (double Width, double Height) WorkAreaDip()
    {
        var scr = TargetScreen();
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var top = m.Transform(new Point(scr.Bounds.Left, scr.Bounds.Top));
        var wa1 = m.Transform(new Point(scr.WorkingArea.Left, scr.WorkingArea.Top));
        var wa2 = m.Transform(new Point(scr.WorkingArea.Right, scr.WorkingArea.Bottom));
        return (wa2.X - wa1.X, wa2.Y - top.Y);
    }

    public void OpenCard()
    {
        if (cardOpen || !IsVisible) return;
        FrameworkElement card;
        try
        {
            look = new Look(host.Settings);
            var inner = CapsuleCard.Build(host, this);
            double sc = Capsule.Size(host.Settings) switch { "s" => 0.92, "l" => 1.12, _ => 1.0 };
            // Карточка влезает в рабочую область монитора при любом масштабе Windows (ноутбуки 1366×768, 1920×1080 при 150–175 %):
            // меньше масштаб, а если и так не влезает по высоте — прокрутка. Тень — внутри прокрутки, на полях.
            inner.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var (areaW, areaH) = WorkAreaDip();
            var fit = CapsuleCard.Fit(inner.DesiredSize.Width, inner.DesiredSize.Height, areaW, areaH, sc);
            sc = fit.Scale;
            var scroll = new ScrollViewer
            {
                Content = new Border { Child = inner, Padding = new Thickness(ShadowPad, 0, ShadowPad, ShadowPad) },
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false, Margin = new Thickness(-ShadowPad * sc, 0, -ShadowPad * sc, -ShadowPad * sc),
                LayoutTransform = new ScaleTransform(sc, sc),
            };
            if (!double.IsInfinity(fit.Room)) scroll.MaxHeight = fit.Room / sc + ShadowPad;
            card = scroll;
            cardVisualW = inner.DesiredSize.Width * sc;
            // Размер «L» шире окна капсулы: окно на время карточки шире (иначе края карточки обрезались бы).
            double need = (inner.DesiredSize.Width + 2 * ShadowPad) * sc + 4;
            if (need > WindowWidth) Width = need;
        }
        catch (Exception ex) { Log.Error("капсула: карточка не собралась", ex); return; }
        cardOpen = true;
        shell.Visibility = Visibility.Collapsed;
        cardHost.Child = card;
        Place();
        SetNoActivate(false);
        Activate();
        var move = new TranslateTransform(0, -28);
        var scale = new ScaleTransform(0.97, 0.97);
        card.RenderTransformOrigin = new Point(0.5, 0);
        card.RenderTransform = new TransformGroup { Children = { scale, move } };
        card.Opacity = 0;
        // На время выезда карточка — один готовый снимок (тень и текст не пересчитываются на каждом кадре).
        card.CacheMode = new BitmapCache { SnapsToDevicePixels = true };
        var appear = Look.Anim(0, 1, 260);
        appear.Completed += (_, _) => card.CacheMode = null;
        card.BeginAnimation(OpacityProperty, appear);
        move.BeginAnimation(TranslateTransform.YProperty, Look.Anim(-28, 0, 420, Look.Smooth));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Look.Anim(0.97, 1, 420, Look.Smooth));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Look.Anim(0.97, 1, 420, Look.Smooth));
    }

    public void CloseCard() => CloseCard(false);

    private void CloseCard(bool instant)
    {
        if (!cardOpen) return;
        cardOpen = false;
        CapsuleCard.Closed();
        SetNoActivate(true);
        var card = cardHost.Child as FrameworkElement;
        void Done()
        {
            if (cardOpen) return;
            cardHost.Child = null;
            if (Width != WindowWidth) Width = WindowWidth;
            shell.Visibility = Visibility.Visible;
            hover = false; lastKey = ""; expanded = false;
            Refresh();
            Place();
        }
        if (instant || card == null) { Done(); return; }
        card.CacheMode = new BitmapCache { SnapsToDevicePixels = true };
        var fade = Look.Anim(1, 0, 180);
        fade.Completed += (_, _) => Done();
        if (card.RenderTransform is TransformGroup grp && grp.Children.Count > 1 && grp.Children[1] is TranslateTransform move)
            move.BeginAnimation(TranslateTransform.YProperty, Look.Anim(0, -16, 180));
        card.BeginAnimation(OpacityProperty, fade);
    }

    private static void FileOver(DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Бросок из Проводника без прав (WM_DROPFILES): принимается над язычком и над раскрытой карточкой, остальное игнорируется.</summary>
    private void DropFiles(IntPtr drop)
    {
        List<string> paths = new();
        try
        {
            if (ElevatedDrop.TryPoint(drop, hwnd, out var scr) && IsVisible)
            {
                var at = PointFromScreen(scr);
                bool In(FrameworkElement e) => e.IsVisible && e.TransformToAncestor(this).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)).Contains(at);
                if (In(shell) || cardOpen && In(cardHost)) paths = ElevatedDrop.Read(drop);
            }
        }
        catch (Exception ex) { Log.Info("капсула: бросок файлов — " + ex.Message); }
        finally { ElevatedDrop.Finish(drop); }
        if (paths.Count > 0) GiveToPhone(paths.ToArray());
    }

    /// <summary>Бросок файлов на язычок: телефонам через PanelFiles.Give, итог — уведомлением капсулы (ошибки — важным).</summary>
    private void GiveToPhone(string[] paths)
    {
        if (!TabDevices.PhoneOn()) { Capsule.TryNotify(L.T("Пульс ПК"), L.T("Панель телефона выключена"), true, () => CardParts.OpenApp(host, "sys:Телефон")); return; }
        var (sent, errors) = TabDevices.Dispatch(paths);
        string text = TabDevices.Summary(sent, errors);
        if (text != "") Capsule.TryNotify(L.T("Пульс ПК"), text, sent.Count == 0, null, null, true);   // итог действия пользователя: виден и в тишине, и в игре
    }

    internal void ToggleCard() { if (cardOpen) CloseCard(); else OpenCard(); }

    // ================================================================== место на экране
    private System.Windows.Forms.Screen TargetScreen() =>
        Capsule.Follow(host.Settings) ? System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position) : System.Windows.Forms.Screen.PrimaryScreen;

    /// <summary>Левый край и ширина нужного монитора в единицах WPF.</summary>
    private (double Left, double Width) ScreenSpan()
    {
        var b = TargetScreen().Bounds;
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var tl = m.Transform(new Point(b.Left, b.Top));
        var br = m.Transform(new Point(b.Right, b.Bottom));
        return (tl.X, br.X - tl.X);
    }

    private void Place()
    {
        if (dragging) return;
        try
        {
            var b = TargetScreen().Bounds;
            var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            var tl = m.Transform(new Point(b.Left, b.Top));
            var br = m.Transform(new Point(b.Right, b.Bottom));
            double w = br.X - tl.X;
            double half = cardOpen ? Math.Min(w / 2, cardVisualW / 2 + 10) : 90;
            double center = Math.Clamp(tl.X + Capsule.X(host.Settings) * w, tl.X + half, br.X - half);
            double left = center - Width / 2;
            if (Math.Abs(Left - left) > 0.5) Left = left;
            if (Math.Abs(Top - tl.Y) > 0.5) Top = tl.Y;
        }
        catch { }
    }

    /// <summary>Капсула снова видна (после игры, при запуске): выезжает из-за края.</summary>
    private void SlideIn()
    {
        var move = new TranslateTransform(0, -40);
        shell.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.YProperty, Look.Anim(-40, 0, 520, Look.Smooth));
    }

    // ================================================================== для служебного рендера
    /// <summary>--render-panel CapsulePreview: язычок во всех состояниях на примерных данных.</summary>
    internal IEnumerable<(string Name, UIElement View, bool Mini)> Samples()
    {
        Restyle();
        music = new PanelMedia.Snap("Яндекс Музыка", L.T("Ночной город"), L.T("Северный свет"), "", 4, 102000, 238000, true, true, true, true, true);
        cover ??= SampleCover();
        yield return (L.T("В покое"), IdleMini(), true);
        yield return (L.T("Играет музыка"), EqMini(), true);
        yield return (L.T("Мышь навели"), SummaryView(), false);
        yield return (L.T("Играет музыка"), MusicView(), false);
        yield return (L.T("Уведомление"), NoteView(new Capsule.Note { Title = L.T("Сессия записана"), Text = L.T("Cyberpunk 2077, 1 ч 52 мин. Отчёт — на вкладке «Сессии»."), Click = () => { } }), false);
        yield return (L.T("Важное"), NoteView(new Capsule.Note { Title = L.T("Мало памяти для Cyberpunk 2077"), Text = L.T("Свободно 2,1 ГБ. Нажмите, чтобы выбрать, что закрыть."), Kind = Capsule.Kind.Warn, Click = () => { } }), false);
        yield return (L.T("Долгое дело"), JobView(new Capsule.Job("disk", L.T("Проверка диска D:"), 0.42, L.T("ещё около 3 минут"))), false);
        yield return (L.T("Загрузка в Steam"), SteamView(new Capsule.SteamJob("Counter-Strike 2", 3436000000, 8375000000, 20e6)), false);
    }

    /// <summary>Подставная обложка для снимков: градиент, нарисованный кистью (без файлов и сети).</summary>
    private static ImageSource SampleCover()
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0xF2, 0xA0, 0x3C), Color.FromRgb(0xB8, 0x3A, 0x6E), 45), null, new Rect(0, 0, 128, 128));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(120, 255, 214, 140)), null, new Point(40, 36), 34, 34);
        }
        var bmp = new RenderTargetBitmap(128, 128, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv); bmp.Freeze();
        return bmp;
    }

    internal Border TabLike(UIElement view, bool mini)
    {
        var b = new Border
        {
            Child = view, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Background = look.BaseB, BorderBrush = look.StrokeB,
            BorderThickness = new Thickness(1, 0, 1, 1), CornerRadius = mini ? new CornerRadius(0, 0, miniH * 0.8, miniH * 0.8) : new CornerRadius(0, 0, radius, radius),
            Padding = mini ? new Thickness(0) : pad,
        };
        if (mini) { b.Width = miniW; b.Height = miniH; }
        return b;
    }

    // ================================================================== окно Windows
    private void Prepare()
    {
        hwnd = new WindowInteropHelper(this).Handle;
        long ex = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        ex |= WsExToolWindow | WsExNoActivate | WsExTopmost;
        ex &= ~WsExAppWindow;
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(ex));
        HwndSource.FromHwnd(hwnd)?.AddHook(Hook);
        // Программа с правами администратора: Проводник без прав не может бросить файл через OLE (UIPI) — окно принимает WM_DROPFILES.
        if (host.Admin) ElevatedDrop.Enable(hwnd);
        RegisterKey();
    }

    private string busyLogged;

    /// <summary>Занять сочетание из настроек. null — получилось или оно выключено.</summary>
    internal string RegisterKey()
    {
        if (hwnd == IntPtr.Zero) return null;
        UnregisterHotKey(hwnd, HotkeyId);
        keySuspended = false;
        var hk = Capsule.Hotkey(host.Settings);
        if (hk.IsEmpty) return null;
        if (RegisterHotKey(hwnd, HotkeyId, hk.Modifiers | ModNoRepeat, (uint)hk.Vk)) { busyLogged = null; return null; }
        // Сочетание занимается заново при каждой смене вида капсулы: в журнал — один раз на сочетание, а не на каждую смену.
        if (busyLogged != hk.ToString()) { busyLogged = hk.ToString(); Log.Info("капсула: сочетание занято другой программой — " + hk); }
        return L.F("{0} уже занято другой программой — выберите другое.", hk.Text);
    }

    internal void SuspendKey(bool on)
    {
        if (hwnd == IntPtr.Zero) return;
        if (on) { UnregisterHotKey(hwnd, HotkeyId); keySuspended = true; }
        else RegisterKey();
    }

    private void SetNoActivate(bool on)
    {
        noActivate = on;
        if (hwnd == IntPtr.Zero) return;
        long ex = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        ex = on ? ex | WsExNoActivate : ex & ~WsExNoActivate;
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(ex));
    }

    private IntPtr Hook(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmMouseActivate = 0x21, MaNoActivate = 3, WmHotkey = 0x312;
        if (msg == WmMouseActivate && noActivate) { handled = true; return new IntPtr(MaNoActivate); }
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId) { handled = true; if (IsVisible) ToggleCard(); }
        if (msg == ElevatedDrop.WmDropFiles && ElevatedDrop.Count(wParam) > 0) { handled = true; DropFiles(wParam); }
        return IntPtr.Zero;
    }

    /// <summary>Идёт игра, и впереди её окно. Без данных записи (модуль «Запись игр» выключен) — окно процесса игры.</summary>
    private bool GameInFront()
    {
        if (!GameHooks.InGame) return false;
        LiveGameFeed feed = null;
        try { feed = host.GameFeed?.Invoke(); } catch { }
        if (feed != null) return Overlay.GameInFront(feed);
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        GetWindowThreadProcessId(fg, out int pid);
        return pid != 0 && pid == GameHooks.Pid && !IsIconic(fg);
    }

    /// <summary>
    /// Окно на переднем плане закрывает весь монитор капсулы (игра в окне без рамки, видео на весь экран). Окно на весь экран
    /// на другом мониторе капсулу не прячет (п. 6 обновления 1.6.1: раньше прятало на всех мониторах).
    /// </summary>
    private bool FullscreenForeground()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == hwnd) return false;
        var cls = new StringBuilder(64);
        GetClassName(fg, cls, cls.Capacity);
        if (cls.ToString() is "WorkerW" or "Progman" or "Shell_TrayWnd") return false;
        if (!GetWindowRect(fg, out var r)) return false;
        var mon = MonitorFromWindow(fg, 2);
        var capsuleMon = CapsuleMonitor();
        if (mon != capsuleMon) return false;
        var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(mon, ref mi)) return false;
        return Capsule.FullscreenOnCapsuleMonitor(mon, capsuleMon, r.Left, r.Top, r.Right, r.Bottom, mi.Monitor.Left, mi.Monitor.Top, mi.Monitor.Right, mi.Monitor.Bottom);
    }

    /// <summary>Монитор капсулы — тот же выбор, что в <see cref="TargetScreen"/>: с мышью (если она переходит за мышью) или основной.</summary>
    private IntPtr CapsuleMonitor()
    {
        const uint DefaultToPrimary = 1, DefaultToNearest = 2;
        if (Capsule.Follow(host.Settings) && GetCursorPos(out var p)) return MonitorFromPoint(p, DefaultToNearest);
        return MonitorFromPoint(new WinPoint(), DefaultToPrimary);      // (0, 0) всегда на основном мониторе
    }

    /// <summary>
    /// Программа окна впереди (имя .exe строчными) — для своих списков; заодно запоминается последнее окно не Пульс ПК
    /// (для «Добавить текущее окно» в разделе). Имя читается только при смене процесса впереди.
    /// </summary>
    private string ForegroundExe()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return null;
        GetWindowThreadProcessId(fg, out int pid);
        if (pid == 0) return null;
        if (pid != fgPid)
        {
            fgPid = pid;
            fgExe = ProcessExe(pid);
            if (pid != Environment.ProcessId && !string.IsNullOrEmpty(fgExe))
            {
                var cls = new StringBuilder(64);
                GetClassName(fg, cls, cls.Capacity);
                if (cls.ToString() is not ("WorkerW" or "Progman" or "Shell_TrayWnd") && !Capsule.ShellExe(fgExe)) Capsule.LastWindowExe = fgExe;
            }
        }
        return fgExe;
    }

    /// <summary>Список программ из настройки key — тот же, что <see cref="Capsule.Apps"/>; разбирается заново, только если строка настройки сменилась.</summary>
    private List<string> CachedApps(string key, ref string raw, ref List<string> list)
    {
        string now = host.Settings?.Get(key) ?? "";
        if (list == null || !string.Equals(now, raw, StringComparison.Ordinal)) { raw = now; list = Capsule.Apps(host.Settings, key); }
        return list;
    }

    private static string ProcessExe(int pid)
    {
        const uint QueryLimited = 0x1000;
        IntPtr h = OpenProcess(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int len = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref len) ? Capsule.ExeName(sb.ToString(0, len)) : null;
        }
        catch { return null; }
        finally { CloseHandle(h); }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Alt+F4 на открытой карточке закрыл бы капсулу насовсем — закрываем только карточку.
        if (!Exiting) { e.Cancel = true; CloseCard(); }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        PanelMedia.Changed -= MediaChanged;
        Capsule.Lost(this);
        timer.Stop();
        leave.Stop();
        if (hwnd != IntPtr.Zero) UnregisterHotKey(hwnd, HotkeyId);
        base.OnClosed(e);
    }

    internal static class Geo
    {
        public const string Close = "M2,2 L12,12 M12,2 L2,12";
        public const string Prev = "M2,1 V13 M13,1 L4,7 L13,13 Z";
        public const string Next = "M12,1 V13 M1,1 L10,7 L1,13 Z";
        public const string Play = "M3,1 L13,7 L3,13 Z";
        public const string Pause = "M2,1 H5 V13 H2 Z M9,1 H12 V13 H9 Z";
    }

    private const int GwlExStyle = -20, HotkeyId = 0x5C01;
    private const uint ModNoRepeat = 0x4000;
    private const long WsExTopmost = 0x8, WsExToolWindow = 0x80, WsExAppWindow = 0x40000, WsExNoActivate = 0x08000000;

    [StructLayout(LayoutKind.Sequential)] private struct WinRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct WinPoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public WinRect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out WinRect r);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(WinPoint pt, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out WinPoint pt);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
