using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using PulsePC.Panels;
using PulsePC.Services;

namespace PulsePC;

/// <summary>
/// Раскрытая карточка капсулы с вкладками (вариант B «Разделы», одобрен 01.12.2026): шапка (пульс, время и дата, кольца
/// ЦП и ГП, память, пинг, шестерёнка), полоса вкладок «Главное / Звук / Играть / Устройства / Система / События» и одна
/// ячейка, в которой лежат все открытые вкладки: высота не прыгает — по самой высокой из открытых, не меньше 360.
/// Собирается заново при каждом открытии. Опрос — один таймер 1 с (<see cref="CapsuleTabs"/>), только пока карточка
/// открыта: шапка и видимая вкладка; при смене вкладки и закрытии карточки таймер останавливается.
/// Вкладки регистрируют себя в <see cref="CapsuleTabs"/>.
/// </summary>
internal static class CapsuleCard
{
    private static PanelHost host;
    private static CapsuleWindow win;
    private static Look K;
    private static string shown = "main";
    private static Grid pages;
    private static ContentControl strip;
    private static TextBlock clock, date;
    private static StackPanel metrics;
    private static string badges = "";
    private static readonly Dictionary<string, FrameworkElement> built = new();
    private static Look.StripMemo stripMemo = new();
    private static string pageShown;       // вкладка, которую сейчас показывает ячейка (для направления и ухода старой)
    private static int pageGen;            // номер переключения: завершение прерванной анимации ничего не трогает

    /// <summary>Температура процессора для шапки (подменяется подставными данными снимков --sample).</summary>
    internal static Func<double> CpuTemp = Afterburner.CpuTempC;

    /// <summary>Сколько таймеров опроса запущено: при открытой карточке — один, после закрытия — ноль.</summary>
    internal static int TimersAlive => CapsuleTabs.TimersAlive;

    /// <summary>Видимая вкладка.</summary>
    internal static string Shown => shown;

    // ================================================================== под экран ноутбука
    /// <summary>Карточка не мельче этого из-за высоты (дальше — прокрутка): мельче текст читается плохо.</summary>
    internal const double FitMinScale = 0.75;
    /// <summary>Сколько оставить по бокам рабочей области (DIP) и снизу над панелью задач.</summary>
    internal const double FitSideGap = 32, FitBottomGap = 12;

    /// <summary>
    /// Масштаб карточки и видимая высота под рабочую область монитора (всё в DIP; чистая функция, проверяется в SelfTest).
    /// Ширина: не больше области − 32. Высота: не помещается — масштаб меньше, но не мельче <see cref="FitMinScale"/>; остальное
    /// прокручивается (Room — сколько видно по высоте). want — масштаб из настройки размера (0,92 / 1 / 1,12).
    /// 1366×768 при 125–150 % и 1920×1080 при 150–175 % — частые ноутбуки, на которых карточка раньше уходила за экран.
    /// </summary>
    internal static (double Scale, double Room, bool Scrolls) Fit(double cardW, double cardH, double areaW, double areaH, double want)
    {
        if (cardW <= 0 || cardH <= 0 || areaW <= 0 || areaH <= 0) return (want, double.PositiveInfinity, false);
        double s = Math.Min(want, (areaW - FitSideGap) / cardW);
        double room = Math.Max(120, areaH - FitBottomGap);
        if (cardH * s > room) s = Math.Max(room / cardH, Math.Min(FitMinScale, s));
        return (s, room, cardH * s > room + 0.5);
    }

    public static FrameworkElement Build(PanelHost h, CapsuleWindow w)
    {
        CapsuleTabs.Stop();
        built.Clear();
        stripMemo = new(); pageShown = null; pageGen++;
        host = h; win = w;
        var k = K = CardParts.K = w.Look;
        var root = new StackPanel { Width = 1000 };
        root.Children.Add(Header());
        strip = new ContentControl { Focusable = false, Margin = new Thickness(0, 16, 0, 0) };
        root.Children.Add(strip);
        pages = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        root.Children.Add(pages);
        var hk = Capsule.Hotkey(h.Settings);
        var foot = k.Text((hk.IsEmpty ? "" : L.F("{0} — открыть и закрыть. ", hk.Text)) + L.T("Esc или щелчок мимо — закрыть. Капсулу можно перетащить вдоль края экрана."), 11.5, k.Ink3B);
        foot.TextWrapping = TextWrapping.Wrap;
        foot.VerticalAlignment = VerticalAlignment.Center;
        var footRow = new Grid { Margin = new Thickness(4, 14, 0, 0) };
        footRow.ColumnDefinitions.Add(new ColumnDefinition());
        footRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footRow.Children.Add(foot);
        var off = TurnOff(h, w);
        Grid.SetColumn(off, 1);
        footRow.Children.Add(off);
        root.Children.Add(footRow);

        var box = new Border
        {
            Child = root, Padding = new Thickness(20, 16, 20, 18), BorderThickness = new Thickness(1, 0, 1, 1),
            CornerRadius = new CornerRadius(0, 0, 28, 28), Background = k.CardB, BorderBrush = k.StrokeB,
            Effect = new DropShadowEffect { BlurRadius = 36, ShadowDepth = 10, Opacity = 0.5, Direction = 270 },
        };
        TextElement.SetFontFamily(box, k.Font);
        TextElement.SetForeground(box, k.Ink1B);
        Select(Capsule.Tab(h.Settings));
        return box;
    }

    /// <summary>
    /// «Выключить капсулу» внизу карточки (п. 42: люди не находили «Модули программы»). Сначала спрашивает «Точно?»;
    /// «Да» — модуль выключается, капсула закрывается сразу, уведомления снова идут в трей.
    /// </summary>
    private static FrameworkElement TurnOff(PanelHost h, CapsuleWindow w)
    {
        var k = K;
        var slot = new ContentControl { Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        void Ask()
        {
            var row = CardParts.Row();
            var q = k.Text(L.T("Выключить капсулу? Вернуть — «Модули программы»."), 12, k.Ink2B);
            q.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(q);
            row.Children.Add(k.Pill(L.T("Выключить"), () => { w.CloseCard(); Capsule.TurnOff(h.Settings); }, true, 28, 12));
            row.Children.Add(CardParts.Spacer(6));
            row.Children.Add(k.Pill(L.T("Нет"), First, false, 28, 12));
            slot.Content = row;
        }
        void First() => slot.Content = k.Pill(L.T("Выключить капсулу"), Ask, false, 28, 12);
        First();
        return slot;
    }

    /// <summary>Карточка закрылась: опрос останавливается, поток звука и каталог программ отпускаются.</summary>
    public static void Closed()
    {
        CapsuleTabs.Stop();
        foreach (var t in CapsuleTabs.All.ToList()) { try { t.Closed(); } catch (Exception ex) { Log.Info("капсула: закрытие вкладки — " + ex.Message); } }
        CardParts.Release();
        built.Clear();
        pageShown = null; pageGen++;
        host = null; win = null; pages = null; strip = null; clock = date = null; metrics = null;
    }

    /// <summary>Показать вкладку (неизвестная или скрытая — «Главное»), запомнить её и запустить опрос заново.</summary>
    internal static void Select(string id)
    {
        if (!Capsule.TabList.Any(t => t.Id == id) || host != null && !Capsule.TabShown(host.Settings, id)) id = "main";
        if (shown != id) { try { CapsuleTabs.Get(shown)?.Hidden(); } catch (Exception ex) { Log.Info("капсула: уход с вкладки — " + ex.Message); } }
        shown = id;
        if (host != null) Capsule.SetTab(host.Settings, id);
        if (pages != null)
        {
            ShowPage(id);
            ShowStrip();
        }
        CapsuleTabs.Start(Tick);
    }

    /// <summary>Один тик опроса: шапка и видимая вкладка.</summary>
    internal static void TickNow() => Tick();

    private static void Tick()
    {
        if (metrics != null)
        {
            Fill();
            if (Badges() != badges) ShowStrip();
        }
        CapsuleTabs.Get(shown)?.Tick();
    }

    // ================================================================== вкладки
    private static string Badges() => string.Join(",", Capsule.TabList.Select(t => CapsuleTabs.Badge(t.Id)));

    private static void ShowStrip()
    {
        badges = Badges();
        var list = Capsule.TabList.Where(t => Capsule.TabShown(host.Settings, t.Id)).Select(t => (t.Id, L.T(t.Title), CapsuleTabs.Badge(t.Id)));
        strip.Content = K.TabStrip(list, shown, Select, stripMemo);
    }

    private static void ShowPage(string id)
    {
        if (!built.ContainsKey(id))
        {
            FrameworkElement page;
            try
            {
                var tab = CapsuleTabs.Get(id);
                page = tab != null ? tab.Build(host, win) : K.Tile(K.Text(L.T("Скоро"), 15, K.Ink3B, FontWeights.SemiBold));
            }
            catch (Exception ex)
            {
                Log.Error("капсула: вкладка " + id, ex);
                page = K.Tile(K.Text(L.T("Вкладка не собралась — подробности в журнале программы."), 13, K.Ink2B));
            }
            page.VerticalAlignment = VerticalAlignment.Top;
            if (page.RenderTransform == null || page.RenderTransform == Transform.Identity) page.RenderTransform = new TranslateTransform();
            built[id] = page;
            pages.Children.Add(page);
        }
        // Переход: старое содержимое уходит прозрачностью (~110 мс), новое появляется 0→1, въезжая на 12 px со стороны перехода
        // (~200 мс), высота ячейки меняется за то же время. Каждое новое переключение отменяет незавершённое: в конце всегда одна
        // вкладка с прозрачностью 1; быстрые щелчки не оставляют полупрозрачного содержимого. Look.Speed = 0 — без анимации.
        var incoming = built[id];
        FrameworkElement outgoing = pageShown != null && pageShown != id && built.TryGetValue(pageShown, out var o) ? o : null;
        double outOpacity = outgoing?.Opacity ?? 0;          // как далеко ушла вкладка, если её уход прервали
        int dir = Order(id) >= Order(pageShown ?? id) ? 1 : -1;
        bool same = pageShown == id;
        pageShown = id;
        int gen = ++pageGen;
        double from = pages.IsLoaded ? pages.ActualHeight : double.NaN;
        foreach (var (key, page) in built)
        {
            page.BeginAnimation(UIElement.OpacityProperty, null);
            if (page.RenderTransform is TranslateTransform tt) { tt.BeginAnimation(TranslateTransform.XProperty, null); tt.X = 0; }
            page.Opacity = 1; page.IsHitTestVisible = true;
            page.Visibility = key == id ? Visibility.Visible : Visibility.Collapsed;
        }
        double to = TargetHeight(incoming);
        LastTarget = to;
        pages.BeginAnimation(FrameworkElement.HeightProperty, null);
        pages.Height = double.NaN;
        pages.ClipToBounds = false;
        if (double.IsNaN(from) || Look.Speed <= 0 || same) return;

        var grid = pages;
        grid.Tag = id;
        if (Math.Abs(from - to) >= 1)
        {
            grid.ClipToBounds = true;
            var h = Look.Anim(from, to, 200);
            h.Completed += (_, _) =>
            {
                if (gen != pageGen || pages != grid) return;       // уже другое переключение или карточка закрыта — анимацию ведёт новое
                grid.BeginAnimation(FrameworkElement.HeightProperty, null);
                grid.Height = double.NaN; grid.ClipToBounds = false;
            };
            grid.BeginAnimation(FrameworkElement.HeightProperty, h);
        }

        bool leaving = outgoing != null && outOpacity > 0.02;
        if (leaving)
        {
            outgoing.Visibility = Visibility.Visible; outgoing.IsHitTestVisible = false; outgoing.Opacity = outOpacity;
            var fade = Look.Anim(outOpacity, 0, 110);
            fade.Completed += (_, _) =>
            {
                if (gen != pageGen) return;
                outgoing.BeginAnimation(UIElement.OpacityProperty, null);
                outgoing.Visibility = Visibility.Collapsed; outgoing.Opacity = 1; outgoing.IsHitTestVisible = true;
            };
            outgoing.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        var delay = TimeSpan.FromMilliseconds(leaving ? 100 * Look.Speed : 0);
        incoming.Opacity = 0;
        var inFade = Look.Anim(0, 1, 200); inFade.BeginTime = delay;
        inFade.Completed += (_, _) =>
        {
            if (gen != pageGen) return;
            incoming.BeginAnimation(UIElement.OpacityProperty, null); incoming.Opacity = 1;
        };
        incoming.BeginAnimation(UIElement.OpacityProperty, inFade);
        if (incoming.RenderTransform is TranslateTransform move)
        {
            move.X = 12 * dir;
            var slide = Look.Anim(12 * dir, 0, 200); slide.BeginTime = delay;
            slide.Completed += (_, _) => { if (gen == pageGen) { move.BeginAnimation(TranslateTransform.XProperty, null); move.X = 0; } };
            move.BeginAnimation(TranslateTransform.XProperty, slide);
        }
    }

    /// <summary>Номер вкладки в порядке полосы (для направления перехода).</summary>
    private static int Order(string id) => Math.Max(0, Capsule.TabList.ToList().FindIndex(t => t.Id == id));

    /// <summary>Полоса и ячейка вкладок — для проверки дерева.</summary>
    internal static (ContentControl Strip, Grid Pages) Parts => (strip, pages);

    /// <summary>Высота, к которой стремится ячейка вкладок (после последнего переключения), — для проверки.</summary>
    internal static double LastTarget;

    /// <summary>Высота страницы по её содержимому при ширине карточки.</summary>
    internal static double TargetHeight(FrameworkElement page)
    {
        double w = pages != null && pages.ActualWidth > 0 ? pages.ActualWidth : 1000;
        page.Measure(new Size(w, double.PositiveInfinity));
        return Math.Ceiling(page.DesiredSize.Height);
    }

    // ================================================================== шапка
    private static UIElement Header()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = CardParts.Row();
        left.Children.Add(K.Pulse(22, 13, 1.8));
        left.Children.Add(CardParts.Spacer(10));
        left.Children.Add(K.Text("Пульс ПК", 16, K.Ink1B, FontWeights.SemiBold));
        left.Children.Add(CardParts.Spacer(16));
        clock = K.Number("", 15); clock.Foreground = K.Ink2B;
        left.Children.Add(clock);
        var dot = K.Text("·", 14, K.Ink3B); dot.Margin = new Thickness(7, 0, 7, 0);
        left.Children.Add(dot);
        date = K.Text("", 13.5, K.Ink3B);
        left.Children.Add(date);
        g.Children.Add(left);

        var right = CardParts.Row();
        metrics = CardParts.Row();
        right.Children.Add(metrics);
        right.Children.Add(CardParts.Spacer(10));
        var w = win;
        var h = host;
        right.Children.Add(K.Round(Geom.Window, L.T("Открыть Пульс ПК"), () => { w.CloseCard(); CardParts.OpenApp(h, null); }, 34));
        right.Children.Add(K.Round(Geom.Gear, L.T("Настройки капсулы"), () => { w.CloseCard(); CardParts.OpenApp(h, "sys:Капсула"); }, 34));
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        Fill();
        return g;
    }

    /// <summary>Время, дата и мини-показатели шапки (каждую секунду, пока карточка открыта).</summary>
    private static void Fill()
    {
        var now = DateTime.Now;
        clock.Text = now.ToString("HH:mm", L.Culture);
        date.Text = now.ToString("dddd, d MMMM", L.Culture);
        metrics.Children.Clear();
        var live = host.Live();
        var st = host.Settings;
        bool temps = Capsule.Sum(st, Capsule.KSumTemp);
        double cpuLoad = live?.CpuLoad ?? double.NaN, gpuLoad = live?.GpuLoad ?? double.NaN;
        double cpuT = temps ? CpuTemp() : double.NaN, gpuT = temps ? live?.GpuTemp ?? double.NaN : double.NaN;
        Gauge("CPU", cpuLoad, cpuT, L.T("Процессор: загрузка и температура"));
        Gauge("GPU", gpuLoad, gpuT, L.T("Видеокарта: загрузка и температура"));
        if (Capsule.Sum(st, Capsule.KSumMem))
        {
            double free = live?.RamFreeGb ?? double.NaN, total = live?.RamTotalGb ?? double.NaN;
            if (double.IsNaN(free) || double.IsNaN(total)) (total, free) = Metrics.ReadRam();
            if (!double.IsNaN(free) && !double.IsNaN(total) && total > 0)
                Metric(L.T("память"), null, L.F("{0:0.0} / {1:0}", total - free, total), L.T("ГБ"), L.T("Память: занято / всего"));
        }
        double ping = live?.PingMs ?? double.NaN;
        if (!double.IsNaN(ping)) Metric(L.T("пинг"), null, L.F("{0:0}", ping), L.T("мс"), L.T("Задержка сети"));
    }

    private static void Gauge(string label, double load, double temp, string tip)
    {
        if (double.IsNaN(load) && double.IsNaN(temp)) return;
        var ring = double.IsNaN(load) ? null : K.Ring(load / 100, 18, Level(load / 100));
        if (double.IsNaN(temp)) Metric(label, ring, L.F("{0:0}", load), "%", tip);
        else Metric(label, ring, L.F("{0:0}°", temp), null, tip);
    }

    /// <summary>Цвет нагрузки: до 50 % — спокойно, до 80 % — заметно, выше — много.</summary>
    internal static Brush Level(double frac) => frac < 0.5 ? K.GoodB : frac < 0.8 ? K.WarnB : K.BadB;

    private static void Metric(string label, FrameworkElement ring, string value, string unit, string tip)
    {
        var r = CardParts.Row();
        r.ToolTip = tip;
        r.Margin = new Thickness(18, 0, 0, 0);
        var l = K.Text(label, 12, K.Ink3B);
        l.Margin = new Thickness(0, 1, 7, 0);
        r.Children.Add(l);
        if (ring != null) { ring.Margin = new Thickness(0, 0, 6, 0); r.Children.Add(ring); }
        r.Children.Add(K.Number(value, 15));
        if (unit != null)
        {
            var u = K.Text(unit, 12, K.Ink3B);
            u.Margin = new Thickness(unit == "%" ? 1 : 4, 2, 0, 0);
            r.Children.Add(u);
        }
        metrics.Children.Add(r);
    }

    // ================================================================== проверка
    public static string SelfTest()
    {
        var sb = new System.Text.StringBuilder();
        var fails = new List<string>();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }

        // Под экран ноутбука (L-5): карточка 1042×700 DIP (как на снимке «Главного»), выше — 820; панель задач 48 точек.
        foreach (var (wPx, hPx, pct) in new[] { (1366, 768, 125), (1366, 768, 150), (1920, 1080, 150), (1920, 1080, 175), (2880, 1800, 200), (1920, 1080, 100) })
            foreach (var (want, cardH) in new[] { (1.0, 700.0), (1.12, 700.0), (0.92, 820.0) })
            {
                double k = pct / 100.0, areaW = wPx / k, areaH = (hPx - 48) / k;
                var (sc, room, scrolls) = Fit(1042, cardH, areaW, areaH, want);
                bool widthOk = 1042 * sc <= areaW - FitSideGap + 0.01;
                bool heightOk = cardH * sc <= room + 0.5 || scrolls && room <= areaH - FitBottomGap + 0.01;
                bool notTiny = sc >= Math.Min(FitMinScale, (areaW - FitSideGap) / 1042) - 0.001 && sc <= want + 1e-9;
                Check($"{wPx}×{hPx} при {pct} %, размер ×{want:0.00}, карточка {cardH:0}: масштаб {sc:0.00}{(scrolls ? ", прокрутка" : "")} — влезает", widthOk && heightOk && notTiny);
            }
        Check("большой экран: масштаб из настройки, без прокрутки", Fit(1042, 700, 2560, 1392, 1.12) is (1.12, _, false));

        var s = new AppSettings();
        Check("вкладка по умолчанию — «Главное»", Capsule.Tab(s) == "main");
        s.Set(Capsule.KTab, "мусор");
        Check("вкладка с мусором — «Главное»", Capsule.Tab(s) == "main");
        s.Set(Capsule.KTab, "play");
        Check("сохранённая вкладка читается", Capsule.Tab(s) == "play");
        s.Set(Capsule.KTabsHide, "main|sound");
        Check("«Главное» не скрывается, «Звук» скрыт, «Играть» виден",
            Capsule.TabShown(s, "main") && !Capsule.TabShown(s, "sound") && Capsule.TabShown(s, "play"));
        s.Set(Capsule.KTab, "sound");
        Check("скрытая сохранённая вкладка — открывается «Главное»", Capsule.Tab(s) == "main");
        Check("шесть вкладок по порядку", Capsule.TabList.Select(t => t.Id).SequenceEqual(new[] { "main", "sound", "play", "devices", "system", "events" }));

        // «Главное»: тишина по кругу, выключение через час с отменой, оценка памяти — без обращений к системе.
        var cmds = new List<string>();
        var keepRun = TabMain.RunShutdown; var keepConfirm = TabMain.Confirm; var keepBoot = TabMain.BootTime;
        try
        {
            Capsule.SilenceFor(TimeSpan.Zero);
            Check("«Тишина» выключена: 0 минут", TabMain.SilentMinutes() == 0 && Capsule.SilentLeft == TimeSpan.Zero);
            TabMain.Silence(s);
            Check("щелчок: тишина на час (59–60 минут)", TabMain.SilentMinutes() is 59 or 60);
            TabMain.Silence(s);
            Check("второй щелчок: тишина выключена", TabMain.SilentMinutes() == 0);

            int answer = 0;
            TabMain.RunShutdown = a => { cmds.Add(a); return answer; };
            var st = new AppSettings();
            Check("выключение не задано: плитка «Выкл. через 1 ч»", !TabMain.ShutdownState(st).Armed);
            TabMain.ToggleShutdown(st, false);
            var (armed, at) = TabMain.ShutdownState(st);
            Check("щелчок (код 0): shutdown /s /t 3600, время сохранено (через ~1 ч)", cmds.SequenceEqual(new[] { "/s /t 3600" }) && armed && at != null && Math.Abs((at.Value - DateTime.Now).TotalMinutes - 60) < 1);
            answer = 5;
            TabMain.ToggleShutdown(st, false);
            Check("отмена с ошибкой (код 5): время не снимается, плитка остаётся взведённой", cmds.Last() == "/a" && TabMain.ShutdownState(st).Armed);
            answer = 0;
            TabMain.ToggleShutdown(st, false);
            Check("отмена успешна (код 0): shutdown /a, время сброшено", cmds.Last() == "/a" && !TabMain.ShutdownState(st).Armed);
            answer = 1190;
            TabMain.ToggleShutdown(st, false);
            (armed, at) = TabMain.ShutdownState(st);
            Check("уже назначено (1190): плитка «назначено» без времени", armed && at == null);
            answer = 1116;
            TabMain.ToggleShutdown(st, false);
            Check("второй щелчок = /a; «нечего отменять» (1116) — состояние снято", cmds.Last() == "/a" && !TabMain.ShutdownState(st).Armed);
            answer = 1;
            int n = cmds.Count;
            TabMain.ToggleShutdown(st, false);
            Check("назначение не удалось (код 1, не 1190): плитка не взводится", cmds.Count == n + 1 && !TabMain.ShutdownState(st).Armed);
            st.Set(TabMain.KShutdownAt, DateTime.Now.AddMinutes(-5).Ticks.ToString());
            Check("прошедшее время выключения не считается заданным", !TabMain.ShutdownState(st).Armed);
            st.Set(TabMain.KShutdownAt, "?" + DateTime.Now.AddDays(-2).Ticks);
            Check("чужое назначение старше суток забыто", !TabMain.ShutdownState(st).Armed);
            // Щелчок по плитке: назначение спрашивает (через час Windows закроет программы без сохранения), отмена и «нет» — без запуска.
            var ask = new List<string>(); bool yes = false;
            TabMain.Confirm = q => { ask.Add(q); return yes; };
            var sc = new AppSettings(); cmds.Clear(); answer = 0;
            TabMain.ClickShutdown(sc);
            Check("«Выкл. через 1 ч»: щелчок спрашивает; «нет» — ни команды, ни пометки", ask.Count == 1 && ask[0] == L.T("Выключить компьютер через час? Несохранённое в программах может пропасть.") && cmds.Count == 0 && !TabMain.ShutdownState(sc).Armed);
            yes = true;
            TabMain.ClickShutdown(sc);
            Check("«Выкл. через 1 ч»: «да» — shutdown /s /t 3600, плитка взведена", ask.Count == 2 && cmds.SequenceEqual(new[] { "/s /t 3600" }) && TabMain.ShutdownState(sc).Armed);
            yes = false;
            TabMain.ClickShutdown(sc);
            Check("отмена выключения без вопроса: shutdown /a, плитка снята", ask.Count == 2 && cmds.Last() == "/a" && !TabMain.ShutdownState(sc).Armed);
            // Своя пометка, поставленная до последней перезагрузки, не считается: после загрузки Windows назначение уже сброшено.
            var sb2 = new AppSettings();
            sb2.Set(TabMain.KShutdownAt, DateTime.Now.AddMinutes(55).Ticks.ToString());      // назначено 5 минут назад
            TabMain.BootTime = () => DateTime.Now.AddMinutes(-10);
            Check("своя пометка после последней загрузки — выключение назначено", TabMain.ShutdownState(sb2).Armed);
            sb2.Set(TabMain.KShutdownAt, DateTime.Now.AddMinutes(50).Ticks.ToString());      // назначено 10 минут назад
            TabMain.BootTime = () => DateTime.Now.AddMinutes(-3);                            // загрузка была позже: пометка устарела
            Check("своя пометка, поставленная до перезагрузки, — не назначено (плитка снова «Выкл. через 1 ч»)", !TabMain.ShutdownState(sb2).Armed);
        }
        finally { TabMain.RunShutdown = keepRun; TabMain.Confirm = keepConfirm; TabMain.BootTime = keepBoot; Capsule.SilenceFor(TimeSpan.Zero); }
        Check("«Перед игрой»: кэш ожидания 1 ГБ + две программы по 1 ГБ → ~2 ГБ", Math.Abs(TabMain.Estimate(1.0, new[] { 1L << 30, 1L << 30 }) - 2.0) < 1e-9);
        Check("«Перед игрой»: нет счётчиков кэша (NaN) — только сжатие", Math.Abs(TabMain.Estimate(double.NaN, new[] { 2L << 30 }) - 1.0) < 1e-9);

        // «Звук»: порядок программ и разбор «кто слушает микрофон» — на подставных списках.
        {
            var apps = new List<RemoteMixer.Channel>
            {
                new("chrome", "Chrome", 30, false, "p:chrome"), new("spotify", "Spotify", 80, false, "p:spotify"),
                new("discord", "Discord", 50, false, "p:discord"), new("game", "Game", 90, false, "p:game"), new("aimp", "AIMP", 90, false, "p:aimp"),
            };
            var order = TabSound.Order(apps, k => k is "chrome" or "discord").Select(a => a.Key).ToList();
            Check("«Звук»: звучащие выше (по громкости), тихие ниже (по громкости, затем по имени)", order.SequenceEqual(new[] { "discord", "chrome", "aimp", "game", "spotify" }));
            Check("«Звук»: пустой список — пустой порядок", TabSound.Order(new List<RemoteMixer.Channel>(), _ => true).Count == 0);
            var who = TabSound.ParseListening(new (string, long)[]
            {
                ("C:#Users#me#AppData#Local#Discord#app-1.0#Discord.exe", 0), ("C:#Games#Old.exe", 133700000000), ("C:#Program Files#Zoom#bin#Zoom.EXE", 0),
                ("C:#Users#me#AppData#Local#Discord#app-1.0#Discord.exe", 0), ("Microsoft.WindowsCamera_8wekyb3d8bbwe", 0), ("Packed.App_x1", 5),
            });
            Check("«Звук»: слушают только с остановкой 0, имя без пути и .exe, повторы схлопнуты", who.SequenceEqual(new[] { "Discord", "Zoom", "WindowsCamera" }));
            Check("«Звук»: имя из пути с «#» и без папок", TabSound.ListeningName("D:#x#y#game.exe") == "game" && TabSound.ListeningName("") == "");
            // Гистерезис: тихой — после 5 с без звука, звучащей — после 1 с звука; мигание порядок не меняет.
            var ac = new TabSound.Activity(); var t0 = new DateTime(2026, 12, 1, 12, 0, 0);
            var log = new List<bool>();
            double[] seq = { 0.5, 0.5, 0, 0, 0, 0, 0, 0.4, 0, 0, 0, 0, 0, 0, 0.5, 0.5, 0 };      // по одному замеру в секунду
            for (int i = 0; i < seq.Length; i++) { ac.Feed(seq[i], t0.AddSeconds(i)); log.Add(ac.Loud); }
            Check("«Звук»: звучит, пока тишина короче 5 с (замеры 0–5 звучащая)", log.Take(6).All(x => x));
            Check("«Звук»: тихая после 5 с без звука (замер 6), одиночный блик (замер 7) её не будит", log[6] == false && log[7] == false && log[8] == false);
            Check("«Звук»: снова звучит после 1 с непрерывного звука (замер 14 — ещё нет, 15 — да)", log[14] == false && log[15] == true);
            var ac2 = new TabSound.Activity();
            ac2.Feed(0, t0); ac2.Feed(0.5, t0.AddSeconds(1)); ac2.Feed(0, t0.AddSeconds(2)); ac2.Feed(0.5, t0.AddSeconds(3));
            Check("«Звук»: тихая программа с миганием звучащей не становится", !ac2.Loud);
            // Пауза после действия: ~2 с опрос не трогает значение.
            var hold = new TabSound.Hold();
            Check("«Звук»: до щелчка расхождение не игнорируется", !hold.Active(t0));
            hold.Touch(t0);
            Check("«Звук»: через 1,9 с после щелчка расхождение игнорируется, через 2,1 с — нет", hold.Active(t0.AddSeconds(1.9)) && !hold.Active(t0.AddSeconds(2.1)));
        }

        // «Играть»: три последние игры (повторы схлопнуты), подписи дат, FPS, поиск exe для значка, «не беспокоить» по умолчанию.
        {
            var now = new DateTime(2026, 12, 1, 15, 0, 0);
            GameSession S(string g, DateTime end, double? fps = 100, double? low = 80) => new() { Game = g, Start = end.AddHours(-1), End = end, AvgFps = fps, Low1Fps = low };
            var list = new List<GameSession>
            {
                S("Deadlock", now.AddDays(-3)), S("Deadlock", now.AddHours(-2), 144, 97), S("deadlock", now.AddDays(-9)), S("PUBG", now.AddDays(-1)),
                S("REMATCH", now.AddDays(-5)), S("Old", now.AddDays(-40)), S("", now),
            };
            var recent = TabPlay.Recent(list, 3);
            Check("«Играть»: три игры, самая свежая сессия у Deadlock, порядок по дате", recent.Select(x => x.Game).SequenceEqual(new[] { "Deadlock", "PUBG", "REMATCH" }) && recent[0].AvgFps == 144);
            Check("«Играть»: пустой список и null — пусто", TabPlay.Recent(new List<GameSession>(), 3).Count == 0 && TabPlay.Recent(null, 3).Count == 0);
            {
                var hs = new AppSettings();
                bool put = Capsule.HidePlay(hs, "deadlock") && !Capsule.HidePlay(hs, "DEADLOCK") && !Capsule.HidePlay(hs, " ") && Capsule.HidePlay(hs, "A|B");
                var without = TabPlay.Recent(list, 3, Capsule.PlayHidden(hs));
                bool back = Capsule.ShowPlay(hs, "Deadlock") && !Capsule.ShowPlay(hs, "Deadlock") && TabPlay.Recent(list, 3, Capsule.PlayHidden(hs))[0].Game == "Deadlock";
                Check("«Играть»: скрытая игра уходит без учёта регистра, на её место — следующая; «вернуть» её показывает",
                      put && without.Select(x => x.Game).SequenceEqual(new[] { "PUBG", "REMATCH", "Old" }) && back && Capsule.PlayHidden(hs).SequenceEqual(new[] { "A B" }));
            }
            Check("«Играть»: подписи «сегодня / вчера / 5 дней»", ProgramUsage.Ago(recent[0].End, now) == L.T("сегодня") && ProgramUsage.Ago(recent[1].End, now) == L.T("вчера") && ProgramUsage.Ago(recent[2].End, now).Contains('5'));
            Check("«Играть»: FPS и худший 1 %", TabPlay.FpsLine(recent[0]) == L.F("FPS {0} · 1 % {1}", 144, 97) && TabPlay.FpsLine(S("x", now, null, null)) == "");
            string dir = Path.Combine(Path.GetTempPath(), "pulsepc-play-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "bin"));
                File.WriteAllBytes(Path.Combine(dir, "unins000.exe"), new byte[9000]);
                File.WriteAllBytes(Path.Combine(dir, "bin", "game.exe"), new byte[5000]);
                File.WriteAllBytes(Path.Combine(dir, "tiny.exe"), new byte[100]);
                Check("«Играть»: значок берётся с exe игры, не с деинсталлятора", TabPlay.ExeFor(new GameEntry { Title = "G", Target = "steam://rungameid/1", InstallDir = dir }) == Path.Combine(dir, "bin", "game.exe"));
                Check("«Играть»: цель — сам exe", TabPlay.ExeFor(new GameEntry { Title = "G", Target = Path.Combine(dir, "tiny.exe") }) == Path.Combine(dir, "tiny.exe"));
                Check("«Играть»: ни папки, ни exe — нет значка, без исключений", TabPlay.ExeFor(new GameEntry { Title = "G", Target = "steam://rungameid/1", InstallDir = Path.Combine(dir, "нет") }) == null && TabPlay.ExeFor(null) == null);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
            {
                var tab = new TabPlay(); int starts = 0; var keepL = TabPlay.LaunchGame; TabPlay.LaunchGame = _ => starts++;
                try
                {
                    var g = new GameEntry { Title = "G" };
                    bool ok = true;
                    try { tab.Start(g, () => tab.Closed()); tab.Start(g, () => tab.Closed()); } catch { ok = false; }
                    Check("«Играть»: два щелчка подряд — один запуск, без исключения", ok && starts == 1);
                }
                finally { TabPlay.LaunchGame = keepL; }
            }
            Check("«Не беспокоить в игре» по умолчанию включено, ключ capsule.gamequiet", Capsule.GameQuiet(new AppSettings()) && Capsule.KGameQuiet == "capsule.gamequiet");
            var q = new AppSettings(); q.SetBool(Capsule.KGameQuiet, false);
            Check("«Не беспокоить в игре» выключается", !Capsule.GameQuiet(q));
        }

        // «Устройства»: подписи заряда, разбор брошенного списка, строки телефонов, частоты сегментами, задержка только пока вкладка видна.
        {
            var charging = new DeviceCharge { Name = "A", Percent = 10, Charging = true };
            var lowOne = new DeviceCharge { Name = "B", Percent = 14, Charging = false };
            var normal = new DeviceCharge { Name = "C", Percent = 82, Charging = false };
            Check("«Устройства»: заряжается — «заряжается»", TabDevices.ChargeCaption(charging) == L.T("заряжается"));
            Check("«Устройства»: низкий — «зарядите до игры»", TabDevices.ChargeCaption(lowOne) == L.T("зарядите до игры"));
            Check("«Устройства»: обычный и пустой — без подписи", TabDevices.ChargeCaption(normal) == "" && TabDevices.ChargeCaption(null) == "");

            string dir = Path.Combine(Path.GetTempPath(), "pulsepc-dev-" + Guid.NewGuid().ToString("N")[..8]);
            var keepGive = TabDevices.GiveFile;
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "папка"));
                string f1 = Path.Combine(dir, "a.txt"), f2 = Path.Combine(dir, "b.png");
                File.WriteAllText(f1, "1"); File.WriteAllText(f2, "2");
                var given = new List<string>();
                TabDevices.GiveFile = p => { given.Add(p); return null; };
                var (sent, errors) = TabDevices.Dispatch(new[] { f1, Path.Combine(dir, "папка"), f2 });
                Check("«Устройства»: бросок 2 файлов и папки — 2 вызова Give, одна ошибка (папка)", given.SequenceEqual(new[] { f1, f2 }) && sent.SequenceEqual(new[] { "a.txt", "b.png" }) && errors.Count == 1 && errors[0].StartsWith("папка"));
                Check("«Устройства»: подпись — один файл по имени, несколько — числом",
                    TabDevices.Summary(new List<string> { "a.txt" }, new List<string>()) == L.F("Отправлено на телефон: {0}", "a.txt")
                    && TabDevices.Summary(sent, errors).StartsWith(L.F("Отправлено на телефон: файлов {0}", 2)) && TabDevices.Summary(sent, errors).Contains("; папка"));
                TabDevices.GiveFile = _ => "Файла нет.";
                var bad = TabDevices.Dispatch(new[] { f1 });
                Check("«Устройства»: ошибка Give — «имя: причина», файл не считается отданным", bad.Sent.Count == 0 && bad.Errors.SequenceEqual(new[] { "a.txt: Файла нет." }));
                TabDevices.GiveFile = _ => throw new IOException("диск");
                Check("«Устройства»: исключение Give не падает", TabDevices.Dispatch(new[] { f1 }).Errors.Count == 1);
                Check("«Устройства»: пустой и null список — ничего", TabDevices.Dispatch(null).Sent.Count == 0 && TabDevices.Dispatch(new string[0]).Errors.Count == 0);
            }
            finally { TabDevices.GiveFile = keepGive; try { Directory.Delete(dir, true); } catch { } }

            Check("«Устройства»: частоты — до четырёх высоких, текущая всегда есть",
                TabDevices.RateChoices(new[] { 60, 120, 144, 165, 240 }, 144).SequenceEqual(new[] { 120, 144, 165, 240 })
                && TabDevices.RateChoices(new[] { 60, 120, 144, 165, 240 }, 60).SequenceEqual(new[] { 60, 144, 165, 240 })
                && TabDevices.RateChoices(new[] { 60, 165 }, 165).SequenceEqual(new[] { 60, 165 }) && TabDevices.RateChoices(null, 60).Count == 0);

            PanelHub.SetPingWanted("phone", false); PanelHub.SetPingWanted("capsule", false);
            PanelHub.SetPingWanted(true); PanelHub.SetPingWanted("capsule", true);
            bool both = PanelHub.PingOn;
            PanelHub.SetPingWanted("capsule", false);
            bool phoneLeft = PanelHub.PingOn;
            PanelHub.SetPingWanted("capsule", false);
            bool again = PanelHub.PingOn;
            PanelHub.SetPingWanted(false);
            Check("замер: раздел и капсула включили, капсула выключила — идёт; повторное выключение счёт не ломает; оба выключили — стоит", both && phoneLeft && again && !PanelHub.PingOn);


            // HDR: строка видна только у экрана, который его поддерживает; яркость — только у монитора, отдавшего её по DDC/CI.
            var hdrYes = new ScreenInfo { Key = "A", HdrKnown = true, HdrSupported = true, HdrOn = false };
            var hdrNo = new ScreenInfo { Key = "B", HdrKnown = true, HdrSupported = false };
            var hdrUnknown = new ScreenInfo { Key = "C", HdrKnown = false, HdrSupported = true };
            Check("«Устройства»: HDR — строка только у поддерживающего (не поддерживает, не читается, null — нет строки)",
                TabDevices.HdrVisible(hdrYes) && !TabDevices.HdrVisible(hdrNo) && !TabDevices.HdrVisible(hdrUnknown) && !TabDevices.HdrVisible(null));
            var bmap = new Dictionary<string, MonitorBrightness.Item> { ["A"] = new("A", "DISPLAY1", 0, 100, 70) };
            Check("«Устройства»: яркость — ползунок только у монитора с DDC/CI", TabDevices.BrightnessOf(bmap, "A")?.Current == 70 && TabDevices.BrightnessOf(bmap, "B") == null && TabDevices.BrightnessOf(null, "A") == null);

            // Пакет HDR: 24 байта, тип/размер/LUID/цель в заголовке, бит 0 — включить. В Windows пакет уходит только через подменённую отправку.
            var pk = DisplayCheck.HdrPacket(DisplayCheck.SetHdrState, 7, -1, 0x1234, true);
            var pk0 = DisplayCheck.HdrPacket(DisplayCheck.SetAdvancedColorState, 7, -1, 0x1234, false);
            Check("HDR: пакет — тип 16 / 10, размер 24, LUID, цель, бит включения",
                pk.Length == 24 && BitConverter.ToUInt32(pk, 0) == 16 && BitConverter.ToInt32(pk, 4) == 24 && BitConverter.ToInt32(pk, 8) == 7 && BitConverter.ToInt32(pk, 12) == -1
                && BitConverter.ToUInt32(pk, 16) == 0x1234 && BitConverter.ToUInt32(pk, 20) == 1 && BitConverter.ToUInt32(pk0, 0) == 10 && BitConverter.ToUInt32(pk0, 20) == 0);
            var keepSend = DisplayCheck.HdrSend; var keepScreens = DisplayCheck.HdrScreens; var keepNew = DisplayCheck.HdrIsNewApi;
            try
            {
                var sentPk = new List<byte[]>();
                DisplayCheck.HdrSend = b => { sentPk.Add(b); return 0; };
                DisplayCheck.HdrScreens = () => new List<ScreenInfo> { hdrYes, hdrNo };
                DisplayCheck.HdrIsNewApi = _ => true;
                var okNew = DisplayCheck.SetHdr("A", true);
                DisplayCheck.HdrIsNewApi = _ => false;
                var okOld = DisplayCheck.SetHdr("A", false);
                Check("HDR: 24H2+ шлёт SET_HDR_STATE (16), раньше — SET_ADVANCED_COLOR_STATE (10)",
                    okNew.Ok && okOld.Ok && sentPk.Count == 2 && BitConverter.ToUInt32(sentPk[0], 0) == 16 && BitConverter.ToUInt32(sentPk[0], 20) == 1 && BitConverter.ToUInt32(sentPk[1], 0) == 10 && BitConverter.ToUInt32(sentPk[1], 20) == 0);
                sentPk.Clear();
                var noSupport = DisplayCheck.SetHdr("B", true); var noScreen = DisplayCheck.SetHdr("Z", true);
                Check("HDR: экран без HDR и неизвестный экран — отказ с подписью, в Windows ничего не уходит", !noSupport.Ok && noSupport.Message != "" && !noScreen.Ok && noScreen.Message != "" && sentPk.Count == 0);
                DisplayCheck.HdrSend = _ => 5;
                var denied = DisplayCheck.SetHdr("A", true);
                Check("HDR: отказ Windows (код 5) — подпись про права", !denied.Ok && denied.Message == DisplayCheck.HdrError(5) && denied.Message.Length > 0);
            }
            finally { DisplayCheck.HdrSend = keepSend; DisplayCheck.HdrScreens = keepScreens; DisplayCheck.HdrIsNewApi = keepNew; }

            // Два одинаковых монитора (одна модель, один разъём): ключи разные, два ползунка, HDR бьёт в нужный.
            var twinA = new ScreenInfo { Key = "SAM1234-0", Gdi = "DISPLAY1", TargetId = 0x100, HdrKnown = true, HdrSupported = true };
            var twinB = new ScreenInfo { Key = "SAM1234-0", Gdi = "DISPLAY2", TargetId = 0x200, HdrKnown = true, HdrSupported = true };
            var twins = new List<ScreenInfo> { twinA, twinB };
            DisplayCheck.UniqueKeys(twins);
            Check("два одинаковых монитора: ключи разные, у первого прежний", twinA.Key == "SAM1234-0" && twinB.Key != twinA.Key && twinB.Key.EndsWith("DISPLAY2"));
            var twinMap = new Dictionary<string, MonitorBrightness.Item> { [twinA.Key] = new(twinA.Key, twinA.Gdi, 0, 100, 30), [twinB.Key] = new(twinB.Key, twinB.Gdi, 0, 100, 80) };
            Check("два одинаковых монитора: у каждого свой ползунок со своим значением", TabDevices.BrightnessOf(twinMap, twinA.Key).Current == 30 && TabDevices.BrightnessOf(twinMap, twinB.Key).Current == 80);
            var keepS2 = DisplayCheck.HdrSend; var keepH2 = DisplayCheck.HdrScreens; var keepN2 = DisplayCheck.HdrIsNewApi;
            try
            {
                var got = new List<byte[]>();
                DisplayCheck.HdrSend = b => { got.Add(b); return 0; }; DisplayCheck.HdrScreens = () => twins; DisplayCheck.HdrIsNewApi = _ => true;
                DisplayCheck.SetHdr(twinB.Key, true);
                Check("два одинаковых монитора: SetHdr по второму ключу бьёт во второй (цель 0x200)", got.Count == 1 && BitConverter.ToUInt32(got[0], 16) == 0x200);
            }
            finally { DisplayCheck.HdrSend = keepS2; DisplayCheck.HdrScreens = keepH2; DisplayCheck.HdrIsNewApi = keepN2; }

            Check("яркость: обрезка, «последнее побеждает», проверки службы", MonitorBrightness.SelfTest().StartsWith("OK"));
            Check("перезапуск звука: DryRun «Audiosrv restart», без прав — сообщение", AudioRestart.SelfTest().StartsWith("OK"));
        }

        // «Система»: буфер графиков (60 точек, NaN мимо), мин/макс, диски (красный ниже 10 % свободного), замечания здоровья.
        {
            var buf = new List<double>();
            for (int i = 1; i <= 75; i++) TabSystem.Push(buf, i);
            Check("«Система»: 75 добавлений — 60 значений, последние (16…75)", buf.Count == 60 && buf[0] == 16 && buf[^1] == 75);
            TabSystem.Push(buf, double.NaN); TabSystem.Push(buf, double.PositiveInfinity);
            Check("«Система»: NaN и бесконечность пропускаются", buf.Count == 60 && buf[^1] == 75 && buf[0] == 16);
            var (lo, hi) = TabSystem.Range(buf);
            var (lo2, hi2) = TabSystem.Range(new[] { 3, double.NaN, 1, 2 });
            var (lo3, hi3) = TabSystem.Range(Array.Empty<double>());
            Check("«Система»: мин/макс верные, пустой и с NaN", lo == 16 && hi == 75 && lo2 == 1 && hi2 == 3 && double.IsNaN(lo3) && double.IsNaN(hi3));

            const long GB = 1L << 30;
            var disks = TabSystem.DiskRows(new[] { ("E:\\", "", 500 * GB, 8 * GB), ("C:\\", "система", 1000 * GB, 100 * GB), ("Z:\\", "", 0L, 0L), ("D:\\", "игры", 1000 * GB, 101 * GB) });
            Check("«Система»: диски по имени, пустой том пропущен", disks.Select(r => r.Name).SequenceEqual(new[] { "C:", "D:", "E:" }));
            Check("«Система»: красный строго ниже 10 % свободного (ровно 10 % — ещё нет)", !disks[0].Low && !disks[1].Low && disks[2].Low);
            Check("«Система»: доля занятого", Math.Abs(disks[2].UsedFrac - 0.984) < 0.001);

            var score = new HealthResult { Score = 80, Penalties = { new HealthPenalty { Title = "Игры идут рывками", Source = "games" }, new HealthPenalty { Title = "Второе" } } };
            var rem = TabSystem.Remarks(disks, new[] { "D" }, 90, score);
            Check("«Система»: замечания — диск с ошибками, мало места, перегрев ГП; не больше трёх",
                rem.Count == 3 && rem[0].Link == "sys:Проверка дисков" && rem[1].Link == "tab:Очистка" && rem[2].Link == "tab:Диагностика");
            var rem2 = TabSystem.Remarks(new List<TabSystem.DiskRow>(), Array.Empty<string>(), double.NaN, score);
            Check("«Система»: главное замечание оценки по играм ведёт в «Сессии»", rem2.Count == 1 && rem2[0].Text == "Игры идут рывками" && rem2[0].Link == "tab:Сессии");
            Check("«Система»: ничего не требует внимания — пусто", TabSystem.Remarks(null, null, double.NaN, null).Count == 0);

            var tab = new TabSystem();
            bool quiet = true;
            try { tab.Tick(); tab.Hidden(); tab.Closed(); } catch { quiet = false; }
            Check("«Система»: вкладка зарегистрирована; без сборки опрос, уход и закрытие не падают", CapsuleTabs.Get("system") is TabSystem && quiet);
        }

        // «События»: отбор истории, время, подпись и выбор «Тишины» — на подставных данных.
        {
            var t0 = new DateTime(2026, 1, 3, 12, 0, 0);
            var evs = new List<Capsule.Event>
            {
                new(t0, "a", "", Capsule.Kind.Info, "system", null), new(t0, "b", "", Capsule.Kind.Warn, "games", null),
                new(t0, "c", "", Capsule.Kind.Info, "games", null), new(t0, "d", "", Capsule.Kind.Warn, "system", null),
            };
            Check("«События»: фильтр Все / Важное / Игры",
                TabEvents.Filter(evs, "all").Count == 4 && TabEvents.Filter(evs, "warn").Select(e => e.Title).SequenceEqual(new[] { "b", "d" })
                && TabEvents.Filter(evs, "games").Select(e => e.Title).SequenceEqual(new[] { "b", "c" }) && TabEvents.Filter(null, "all").Count == 0);
            Check("«События»: время — сегодня «20:41», вчера со словом, раньше — дата",
                TabEvents.When(new DateTime(2026, 1, 3, 20, 41, 0), new DateTime(2026, 1, 3, 22, 0, 0)).EndsWith("20:41") && !TabEvents.When(new DateTime(2026, 1, 3, 20, 41, 0), new DateTime(2026, 1, 3, 22, 0, 0)).Contains(',')
                && TabEvents.When(new DateTime(2026, 1, 2, 20, 41, 0), new DateTime(2026, 1, 3, 9, 0, 0)).Contains(',') && TabEvents.When(new DateTime(2025, 12, 20, 20, 41, 0), new DateTime(2026, 1, 3, 9, 0, 0)).Contains("20:41"));
            Check("«События»: выбор «Тишины» — выкл, час, до утра",
                TabEvents.SilenceChoice(TimeSpan.Zero, default) == 0 && TabEvents.SilenceChoice(TimeSpan.FromMinutes(40), t0.AddMinutes(40)) == 1
                && TabEvents.SilenceChoice(TimeSpan.FromHours(9), new DateTime(2026, 1, 4, 8, 0, 0)) == 2);
            var tabE = new TabEvents();
            bool quietE = true;
            try { tabE.Tick(); ((ICapsuleTab)tabE).Hidden(); tabE.Closed(); } catch { quietE = false; }
            Check("«События»: вкладка зарегистрирована; без сборки опрос, уход и закрытие не падают", CapsuleTabs.Get("events") is TabEvents && quietE);
            Capsule.ResetHistory(); Capsule.Deliver("x", "", false, null, null, false, false, false);
            Check("число на ярлыке «Событий» — непрочитанные", CapsuleTabs.Badge("events") == 1 && CapsuleTabs.Badge("main") == 0);
            Capsule.MarkRead(); Capsule.ResetHistory();
        }

        // Итоговая проверка: подписи без числа, «ничего не требует внимания» только с оценкой, память на язычке, пересборка «Звука».
        {
            Check("«Играть»: в игре вместо «считаю…» — «после игры»", TabPlay.MemWaiting(true) == L.T("после игры") && TabPlay.MemWaiting(false) == L.T("считаю…") && TabPlay.MemWaiting(true) != TabPlay.MemWaiting(false));
            var calm = TabSystem.Quiet(new HealthResult { Score = 95 });
            var unknown = TabSystem.Quiet(null);
            Check("«Система»: без оценки — «Осмотр ещё не делался» с кнопкой в осмотр, не «всё хорошо»",
                unknown.Text == L.T("Осмотр ещё не делался") && unknown.Go == L.T("Осмотреть") && unknown.Link == "scan" && calm.Text == L.T("Ничего не требует внимания") && calm.Go == null);
            Check("язычок: память «занято / всего ГБ», как в шапке", CapsuleWindow.MemText(8, 32) == L.F("{0:0.0} / {1:0} ГБ", 24.0, 32.0) && CapsuleWindow.MemText(8, 32).Contains(" / "));

            // Вкладка одна на всю программу, карточка собирается заново при каждом открытии: у второй сборки колонки те же.
            var keepS = (TabSound.Sample, TabSound.MixerSource, TabSound.PeakSource, TabSound.ListeningSource, TabSound.HotkeySource, TabSound.IconSource);
            try
            {
                TabSound.Sample = true;
                TabSound.MixerSource = () => new RemoteMixer.State(64, false, new List<RemoteMixer.Channel> { new("discord", "Discord", 70, false, "p:discord"), new("chrome", "Chrome", 40, false, "p:chrome") },
                    new List<RemoteMixer.Output> { new("a", "Speakers", true), new("b", "Headphones", false) }, "Microphone", true, 0.4, false);
                TabSound.PeakSource = _ => 0.3; TabSound.ListeningSource = () => Array.Empty<(string, long)>(); TabSound.HotkeySource = () => ""; TabSound.IconSource = _ => null;
                var host = PanelHarness.FakeHost(true);
                var window = new CapsuleWindow(host); window.Restyle();
                var tab = new TabSound();
                int Kids(FrameworkElement e) => e is Grid g ? g.Children.Count : -1;
                int Tree(DependencyObject e) { int n = 1; foreach (var c in LogicalTreeHelper.GetChildren(e).OfType<DependencyObject>()) n += Tree(c); return n; }
                var one = tab.Build(host, window);
                var two = tab.Build(host, window);
                var three = tab.Build(host, window);
                Check("«Звук»: первая сборка — три колонки (выходы, громкость, микрофон)", Kids(one) == 3);
                Check("«Звук»: вторая и третья сборка (повторное открытие карточки) — те же три колонки и то же дерево", Kids(two) == 3 && Kids(three) == 3 && Tree(two) == Tree(one) && Tree(three) == Tree(one));
            }
            finally { (TabSound.Sample, TabSound.MixerSource, TabSound.PeakSource, TabSound.ListeningSource, TabSound.HotkeySource, TabSound.IconSource) = keepS; }
        }

        // Значок «эквалайзер» у программы: палочки следуют уровню (выше — выше), тишина — низкие.
        {
            double Top(Geometry g) => g.Bounds.Top;
            Check("«Звук»: палочки значка выше при громком звуке, чем при тишине; тишина — короткие чёрточки",
                Top(TabSound.EqData(1)) < Top(TabSound.EqData(0.2)) && Top(TabSound.EqData(0.2)) < Top(TabSound.EqData(0)) && TabSound.EqData(0).Bounds.Height <= 3 && TabSound.EqData(5).Bounds.Height <= 12);
        }

        // Высота ячейки вкладок — по содержимому текущей вкладки: на короткой вкладке меньше, чем на высокой.
        {
            var keepSys = CapsuleTabs.Get("system"); var keepEv = CapsuleTabs.Get("events");
            CapsuleTabs.Register(new SizedTab("system", 120)); CapsuleTabs.Register(new SizedTab("events", 300));
            try
            {
                var host = PanelHarness.FakeHost(true);
                Capsule.SetTab(host.Settings, "system");
                var window = new CapsuleWindow(host); window.Restyle();
                Build(host, window);
                double h1 = LastTarget;
                Select("events"); double h2 = LastTarget;
                Select("system"); double h3 = LastTarget;
                Check("высота по вкладке: короткая 120, высокая 300", h1 == 120 && h2 == 300);
                Check("после переключения на вкладку с меньшим содержимым целевая высота меньше прежней", h3 < h2 && h3 == 120);
            }
            finally
            {
                Closed();
                CapsuleTabs.Unregister("system"); CapsuleTabs.Unregister("events");
                CapsuleTabs.Register(keepSys); CapsuleTabs.Register(keepEv);
            }
        }

        // Приём файлов при правах администратора: окно капсулы после создания включает WM_DROPFILES (без настоящего броска).
        {
            var keepAccept = ElevatedDrop.Accept; var keepFilter = ElevatedDrop.Filter;
            var accepted = new List<(IntPtr, bool)>(); var filtered = new List<(IntPtr, bool)>();
            try
            {
                ElevatedDrop.Accept = (h, on) => accepted.Add((h, on));
                ElevatedDrop.Filter = (h, on) => filtered.Add((h, on));
                int before = ElevatedDrop.Enabled;
                var adm = PanelHarness.FakeHost(true); adm.Settings.Set(Capsule.KHotkey, "-");
                var wa = new CapsuleWindow(adm);
                var ha = new System.Windows.Interop.WindowInteropHelper(wa).EnsureHandle();
                Check("капсула с правами администратора: окно включило приём WM_DROPFILES и пропуск сообщений",
                    ElevatedDrop.Enabled == before + 1 && accepted.Count == 1 && accepted[0] == (ha, true) && filtered.Count == 1 && filtered[0] == (ha, true));
                wa.Exiting = true; wa.Close();
                var usr = PanelHarness.FakeHost(false); usr.Settings.Set(Capsule.KHotkey, "-");
                var wu = new CapsuleWindow(usr);
                new System.Windows.Interop.WindowInteropHelper(wu).EnsureHandle();
                Check("капсула без прав администратора: работает обычное перетаскивание, WM_DROPFILES не включается", ElevatedDrop.Enabled == before + 1 && accepted.Count == 1);
                wu.Exiting = true; wu.Close();
                Check("разбор HDROP: пустой и нулевой указатель — ноль файлов, без исключений", ElevatedDrop.Count(IntPtr.Zero) == 0 && ElevatedDrop.Read(IntPtr.Zero).Count == 0);
            }
            finally { ElevatedDrop.Accept = keepAccept; ElevatedDrop.Filter = keepFilter; }
        }

        // Переходы между вкладками: 10 переключений подряд без ожидания (Look.Speed = 0) — одна вкладка с прозрачностью 1 и одна подложка.
        {
            string[] ids = { "main", "sound", "play", "devices", "system", "events" };
            var keep = ids.Select(i => CapsuleTabs.Get(i)).ToList();
            var keepSpeed = Look.Speed;
            foreach (var i in ids) CapsuleTabs.Register(new SizedTab(i, 100 + 40 * Array.IndexOf(ids, i)));
            try
            {
                var host = PanelHarness.FakeHost(true);
                var window = new CapsuleWindow(host); window.Restyle();
                Look.Speed = 0;
                Build(host, window);
                for (int i = 0; i < 10; i++) Select(ids[(i * 5) % ids.Length]);
                var (st, pg) = Parts;
                int pills = 0;
                void Walk(DependencyObject d) { if (d is Border b && b.Tag as string == "tabpill") pills++; foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) Walk(c); }
                Walk(st);
                var visible = pg.Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible).ToList();
                Check("10 переключений подряд: видна ровно одна вкладка, с Opacity 1", visible.Count == 1 && visible[0].Opacity == 1 && pg.Children.OfType<FrameworkElement>().All(c => c.Opacity == 1));
                Check("10 переключений подряд: в полосе ровно одна подложка выделения", pills == 1);
                Check("10 переключений подряд: выбрана последняя вкладка", Shown == ids[(9 * 5) % ids.Length]);
            }
            finally
            {
                Look.Speed = keepSpeed;
                Closed();
                foreach (var i in ids) CapsuleTabs.Unregister(i);
                foreach (var t in keep) CapsuleTabs.Register(t);
            }
        }

        // Таймер опроса: один на карточку, тикает только видимая вкладка.
        var a = new FakeTab("system"); var b = new FakeTab("events");
        var realSystem = CapsuleTabs.Get("system"); var realEvents = CapsuleTabs.Get("events");   // настоящие вкладки вернутся на место
        CapsuleTabs.Register(a); CapsuleTabs.Register(b);
        try
        {
            Closed();
            string[] ids = { "main", "sound", "play", "devices", "system", "events" };
            for (int i = 0; i < 10; i++) Select(ids[i % ids.Length]);
            Check("10 переключений подряд — запущен ровно один таймер", TimersAlive == 1);
            Select("system");
            TickNow();
            Check("тикает только видимая вкладка", a.Ticks == 1 && b.Ticks == 0);
            int hidA = a.Hiddens, hidB = b.Hiddens;
            Select("events");
            Check("уход с вкладки сообщается ей (Hidden), остальным — нет", a.Hiddens == hidA + 1 && b.Hiddens == hidB);
            TickNow(); TickNow();
            Check("после смены вкладки тикает новая, старая молчит", a.Ticks == 1 && b.Ticks == 2);
            Select("ерунда");
            Check("неизвестная вкладка — «Главное»", Shown == "main");
            Closed();
            Check("после закрытия карточки таймеров нет", TimersAlive == 0);
            TickNow();
            Check("закрытая карточка не тикает", a.Ticks == 1 && b.Ticks == 2);
        }
        finally
        {
            CapsuleTabs.Unregister("system"); CapsuleTabs.Unregister("events");
            CapsuleTabs.Register(realSystem); CapsuleTabs.Register(realEvents);   // Register(null) ничего не делает
            Closed();
        }

        return (fails.Count == 0 ? "OK карточка капсулы" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }

    private sealed class SizedTab : ICapsuleTab
    {
        private readonly double h;
        public SizedTab(string id, double h) { Id = id; this.h = h; }
        public string Id { get; }
        public FrameworkElement Build(PanelHost host, CapsuleWindow w) => new Border { Height = h };
        public void Tick() { }
    }

    private sealed class FakeTab : ICapsuleTab
    {
        public FakeTab(string id) => Id = id;
        public string Id { get; }
        public int Ticks, Hiddens;
        public void Hidden() => Hiddens++;
        public FrameworkElement Build(PanelHost host, CapsuleWindow w) => new Border();
        public void Tick() => Ticks++;
    }

    /// <summary>Контурные значки карточки (обводка, Stretch по размеру). Недостающие для вкладок дорисовываются здесь.</summary>
    internal static class Geom
    {
        public const string Gear = "M13.12,6.63 L14.93,7.03 L14.93,8.97 L13.12,9.37 L12.59,10.65 L13.59,12.21 L12.21,13.59 L10.65,12.59 L9.37,13.12 L8.97,14.93 L7.03,14.93 L6.63,13.12 L5.35,12.59 L3.79,13.59 L2.41,12.21 L3.41,10.65 L2.88,9.37 L1.07,8.97 L1.07,7.03 L2.88,6.63 L3.41,5.35 L2.41,3.79 L3.79,2.41 L5.35,3.41 L6.63,2.88 L7.03,1.07 L8.97,1.07 L9.37,2.88 L10.65,3.41 L12.21,2.41 L13.59,3.79 L12.59,5.35 Z M10.3,8 A2.3,2.3 0 1 1 5.7,8 A2.3,2.3 0 1 1 10.3,8 Z";
        public const string Window = "M2,3 H14 V13 H2 Z M2,6 H14";
        public const string Note = "M6,13 V3 L14,1 V11 M6,13 A2,2 0 1 1 5.99,13 M14,11 A2,2 0 1 1 13.99,11";
        public const string Region = "M2,6 V2 H6 M12,2 H16 V6 M16,12 V16 H12 M6,16 H2 V12";
        public const string Screen = "M2,3 H16 V13 H2 Z M6,16 H12";
        public const string Moon = "M14,11.5 A6,6 0 1 1 6.5,4 A5,5 0 0 0 14,11.5 Z";
        public const string Wifi = "M2,7 A10,10 0 0 1 16,7 M4.5,9.5 A6.5,6.5 0 0 1 13.5,9.5 M7,12 A3,3 0 0 1 11,12 M9,14.5 V15";
        public const string Bt = "M5,5 L13,13 L9,16 V2 L13,5 L5,13";
        public const string Sun = "M9,5.5 A3.5,3.5 0 1 1 8.99,5.5 Z M9,1.5 V3.5 M9,14.5 V16.5 M1.5,9 H3.5 M14.5,9 H16.5";
        public const string Pulse = "M1,10 H5 L7,5 L10,14 L12,9 H17";
        public const string Lock = "M3,8 H15 V16 H3 Z M6,8 V5.5 A3,3 0 0 1 12,5.5 V8";
        public const string Sleep = "M5,4 H9 L5,9 H9 M10,9 H15 L10,15 H15";
        public const string BellOff = "M4,13 H14 L12.8,11.6 V8 A3.8,3.8 0 0 0 5.2,8 V11.6 Z M7.5,15 A1.5,1.5 0 0 0 10.5,15 M2.5,2.5 L15.5,15.5";
        public const string Power = "M9,2 V8.5 M5,4.8 A6,6 0 1 0 13,4.8";
        public const string Volume = "M2,7 H5 L9,4 V14 L5,11 H2 Z M12,7 A3,3 0 0 1 12,11 M14,5 A6,6 0 0 1 14,13";
        public const string Phone = "M5,1.5 H13 A1,1 0 0 1 14,2.5 V15.5 A1,1 0 0 1 13,16.5 H5 A1,1 0 0 1 4,15.5 V2.5 A1,1 0 0 1 5,1.5 Z M8,14 H10";
        public const string Download = "M9,2 V11 M5,7.5 L9,11.5 L13,7.5 M3,15 H15";
        public const string Disk = "M2,5 H16 V13 H2 Z M5,9 H8";
        public const string Bell = "M4,13 H14 L12.8,11.6 V8 A3.8,3.8 0 0 0 5.2,8 V11.6 Z M7.5,15 A1.5,1.5 0 0 0 10.5,15";
        public const string Alert = "M9,2.5 L16.5,15 H1.5 Z M9,7.5 V10.8 M9,12.8 V13";
        public const string Game = "M5,5.5 H13 A4,4 0 0 1 16.8,10.2 L16.2,12.8 A2,2 0 0 1 12.6,13.4 L11.5,11.5 H6.5 L5.4,13.4 A2,2 0 0 1 1.8,12.8 L1.2,10.2 A4,4 0 0 1 5,5.5 Z M5.5,7.8 V10.2 M4.3,9 H6.7 M12.6,8.4 V8.4 M14,9.8 V9.8";
        public const string Equalizer = "M1.5,13 V6 M7,13 V3 M12.5,13 V8";
        public const string Restart = "M14.5,9 A5.5,5.5 0 1 1 9,3.5 H12 M10,1.5 L12,3.5 L10,5.5";
    }
}
