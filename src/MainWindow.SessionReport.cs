using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC;

public class StutterRow
{
    public string Title { get; set; } = "";
    public string Count { get; set; } = "";
    public string Advice { get; set; } = "";
    public Brush Ink { get; set; }
    /// <summary>Цвет вида в общей полосе долей и квадратик у названия.</summary>
    public Brush Swatch { get; set; }
}

public class EventRow
{
    /// <summary>Вид отметки (minimized, pause, driver, ping, culprit) — для значка, как на графике.</summary>
    public string Kind { get; set; } = "";
    public string Time { get; set; } = "";
    public string Text { get; set; } = "";
    public Brush Ink { get; set; }
}

public class BackgroundRow
{
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    public Brush Ink { get; set; }
    /// <summary>Пик нагрузки шкалой: большее из «процессор, %» и «диск, МБ/с» на 100.</summary>
    public double Peak { get; set; }
    public Brush BarInk { get; set; }
}

/// <summary>Строка таблицы «от сессии к сессии» в новом виде: плавность ниже 60 — охрой, отступ даты без отметки.</summary>
public class CompareRowA : CompareRow
{
    public Brush SmoothInk { get; set; }
    public Thickness WhenPad { get; set; }
}

public class PairRow
{
    public bool IsText { get; set; }
    /// <summary>Заметка к сессии: текст в несколько строк — слева, а не по правому краю, как числа.</summary>
    public bool IsNote { get; set; }
    public string Label { get; set; } = "";
    public string This { get; set; } = "";
    public string Other { get; set; } = "";
    public string Delta { get; set; } = "";
    public Brush Ink { get; set; }
}

/// <summary>
/// Отчёт после игры (версия 1.5): заметка к сессии, игра на встроенной графике, время кадров и плавность, отметки на графиках,
/// вид рывков, фоновые программы, сравнение двух сессий рядом, лучшие условия, нагрузка самой программы.
/// У старых сессий новых данных нет — соответствующие блоки просто не показываются.
/// </summary>
public partial class MainWindow
{
    /// <summary>Вторая сессия для сравнения рядом (той же игры) и сессия, для которой она выбрана.</summary>
    private GameSession comparePartner, partnerFor;

    private void ShowReport15(GameSession s)
    {
        var same = sessions.Where(x => x.Game == s.Game).OrderByDescending(x => x.Start).ToList();
        ShowNote(s);
        ShowIgpu(s);
        var v = Trimmed(s);
        ShowFrames(v);
        ShowEvents(s);
        ShowStutters(v);
        ShowBackground(s);
        ShowPair(s);
        ShowBest(s, same);
        ShowAppLoad(s);
    }

    private static string Cap(string t) => string.IsNullOrEmpty(t) ? t : char.ToUpper(t[0], L.Culture) + t[1..];

    // ================================================================== заметка
    private GameSession noteSession;
    private bool noteLoading;

    private void ShowNote(GameSession s)
    {
        // Открыли другую сессию, не выходя из поля: недописанная заметка сохраняется к своей.
        if (noteSession != null && !ReferenceEquals(noteSession, s)) SaveNote();
        noteSession = s;
        noteLoading = true;
        SessNoteBox.Text = s.UserNote ?? "";
        noteLoading = false;
        SessNoteSaved.Text = "";
        SessNoteHint.Visibility = SessNoteBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SessNoteBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SessNoteHint.Visibility = SessNoteBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!noteLoading) SessNoteSaved.Text = "";
    }

    private void SessNoteBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { SaveNote(); e.Handled = true; }
        else if (e.Key == Key.Escape && noteSession != null)
        {
            noteLoading = true; SessNoteBox.Text = noteSession.UserNote ?? ""; noteLoading = false;
            e.Handled = true;
        }
    }

    private void SessNoteBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => SaveNote();

    /// <summary>Сохранить заметку в файл сессий (в фоне) и обновить строку в списке.</summary>
    private async void SaveNote()
    {
        var s = noteSession;
        if (s == null) return;
        string text = SessNoteBox.Text.Trim();
        if ((s.UserNote ?? "") == text) return;
        DateTime start = s.Start; string game = s.Game;
        string error = await Task.Run(() => SessionStore.SetNote(start, game, text));
        if (error != null)
        {
            if (ReferenceEquals(noteSession, s)) { SessNoteSaved.Text = L.F("не сохранено: {0}", error); SessNoteSaved.Foreground = Palette.Warn; }
            return;
        }
        s.UserNote = text.Length == 0 ? null : text;
        if (ReferenceEquals(noteSession, s)) { SessNoteSaved.Text = L.T("сохранено"); SessNoteSaved.Foreground = Palette.Ink3; }
        // Строка в списке пересоздаётся по шаблону — заметка видна сразу.
        if (SessionList.ItemContainerGenerator.ContainerFromItem(s) is ListBoxItem li)
        {
            var t = li.ContentTemplate ?? SessionList.ItemTemplate;
            li.ContentTemplate = null; li.ContentTemplate = t;
        }
        if (SessionList.SelectedItem is GameSession cur && (ReferenceEquals(cur, s) || ReferenceEquals(comparePartner, s))) ShowPair(cur);
    }

    // ================================================================== встроенная графика
    private void ShowIgpu(GameSession s)
    {
        bool show = s.GpuUsedIntegrated == true && !string.IsNullOrEmpty(s.GpuIdle);
        SessIgpuBlock.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        SessIgpuTitle.Text = L.F("Игра шла на встроенной графике — {0}", s.GpuUsed);
        SessIgpuText.Text = L.F("В компьютере есть видеокарта {0}, но эту игру рисовала встроенная графика процессора. Обычно она слабее, и FPS с ней ниже.", s.GpuIdle);
        SessIgpuHow.Text = s.GpuHybrid == true
            ? L.T("Как переключить: Параметры Windows → Система → Дисплей → Графика → выберите игру (или «Добавить» и её файл .exe) → «Высокая производительность». То же можно в панели видеокарты: NVIDIA — «Управление параметрами 3D» → «Программные настройки» → «Высокопроизводительный процессор NVIDIA»; AMD — AMD Software → «Игры». Затем перезапустите игру.")
            : L.T("Скорее всего, кабель монитора включён в разъём материнской платы, а не видеокарты: тогда игры идут на встроенной графике. Переключите кабель в разъём видеокарты — он ниже, в горизонтальной планке на задней стенке. Если кабель уже в видеокарте: Параметры Windows → Система → Дисплей → Графика → игра → «Высокая производительность».");
    }

    // ================================================================== «Не учитывать начало»
    /// <summary>Сколько минут начала не учитывается в открытом отчёте (выбрано сейчас, без «Запомнить»).</summary>
    private (GameSession Session, int Minutes)? skipNow;
    private readonly Dictionary<GameSession, GameSession> trimCache = new();
    private int trimCacheMinutes = -1;
    private bool skipLoading;

    private int SkipMinutesFor(GameSession s) =>
        skipNow is { } n && ReferenceEquals(n.Session, s) ? n.Minutes : SessionTrim.Parse(settings.Get(SessionTrim.Key(s.Game)));

    /// <summary>Вид сессии без начала — столько же минут, сколько в открытом отчёте: сравнение идёт по одному правилу.</summary>
    private GameSession Trimmed(GameSession s)
    {
        int minutes = sessShownSkip;
        if (s == null || minutes <= 0) return s;
        if (trimCacheMinutes != minutes || trimCache.Count > 400) { trimCache.Clear(); trimCacheMinutes = minutes; }
        return trimCache.TryGetValue(s, out var v) ? v : trimCache[s] = SessionTrim.View(s, minutes);
    }

    private int sessShownSkip;

    private void ShowSkip(GameSession s)
    {
        if (skipNow is { } n && !ReferenceEquals(n.Session, s)) skipNow = null;
        // Заметку или состав сессии могли поменять — виды строятся заново при каждом открытии отчёта.
        trimCache.Clear();
        int minutes = SkipMinutesFor(s);
        bool can = s.AvgFps > 0 && (s.End - s.Start).TotalMinutes >= 1 + SessionTrim.MinLeftMinutes;
        sessShownSkip = can ? minutes : 0;
        SessSkipBlock.Visibility = can ? Visibility.Visible : Visibility.Collapsed;
        skipLoading = true;
        bool own = minutes > 0 && minutes is not (3 or 5);
        SkipNone.IsChecked = minutes == 0; Skip3.IsChecked = minutes == 3; Skip5.IsChecked = minutes == 5; SkipOwn.IsChecked = own;
        SkipOwnBox.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        if (minutes > 0) SkipMinutes.Text = minutes.ToString();
        SkipRemember.IsChecked = minutes == 0 ? skipNow == null : SessionTrim.Parse(settings.Get(SessionTrim.Key(s.Game))) == minutes;
        skipLoading = false;

        bool applied = can && SessionTrim.Fits(s, minutes);
        bool estimate = applied && Trimmed(s).TrimEstimate;
        double share = applied ? minutes * 60 / Math.Max(1, (s.End - s.Start).TotalSeconds) : 0;
        SessFpsShade.Set(share);
        SessFrameShade.Set(share);
        SkipNote.Text = minutes == 0 ? L.T("Заставки, загрузка и сборка шейдеров портят средний FPS и худший 1 %. Запись не меняется: вернуть всё можно кнопкой «Нет».")
            : !applied ? L.F("Если не учитывать {0}, осталось бы меньше двух минут — учтена вся запись.", Fmt.Plural(minutes, "минута", "минуты", "минут"))
            : (estimate ? L.F("Не учтено в начале: {0}. Это оценка: точного худшего 1 % по частям в этой записи нет.", Fmt.Plural(minutes, "минута", "минуты", "минут"))
                        : L.F("Не учтено в начале: {0}. FPS, худший 1 %, плавность, рывки и просадки — без них.", Fmt.Plural(minutes, "минута", "минуты", "минут")))
              + " " + L.T("Температура, память и сеть — за всю запись.");
    }

    private void SetSkip(int minutes)
    {
        if (SessionList.SelectedItem is not GameSession s) return;
        minutes = Math.Clamp(minutes, 0, SessionTrim.MaxMinutes);
        skipNow = (s, minutes);
        if (SkipRemember.IsChecked == true) RememberSkip(s, minutes);
        double at = SessionScroll.VerticalOffset;
        ShowSession(s);
        SessionScroll.ScrollToVerticalOffset(at);
    }

    private void RememberSkip(GameSession s, int minutes)
    {
        settings.Set(SessionTrim.Key(s.Game), minutes > 0 ? minutes.ToString() : null);
        settings.Save();
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        if (skipLoading || sender is not FrameworkElement { Tag: string tag }) return;
        if (tag != "own") { SetSkip(int.Parse(tag)); return; }
        SkipOwnBox.Visibility = Visibility.Visible;
        SkipMinutes.Focus();
        SkipMinutes.SelectAll();
        if (SkipMinutes.Text.Trim().Length == 0) SkipMinutes.Text = "7";
    }

    private void ApplyOwnSkip()
    {
        if (skipLoading || SkipOwn.IsChecked != true || SessionList.SelectedItem is not GameSession s) return;
        if (!int.TryParse(SkipMinutes.Text.Trim(), out int m) || m < 1 || m > SessionTrim.MaxMinutes) { SkipNote.Text = L.F("Впишите число минут от 1 до {0}.", SessionTrim.MaxMinutes); return; }
        if (m != SkipMinutesFor(s)) SetSkip(m);
    }

    private void SkipMinutes_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { ApplyOwnSkip(); e.Handled = true; } }
    private void SkipMinutes_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyOwnSkip();

    private void SkipRemember_Click(object sender, RoutedEventArgs e)
    {
        if (skipLoading || SessionList.SelectedItem is not GameSession s) return;
        int minutes = SkipMinutesFor(s);
        skipNow = (s, minutes);
        RememberSkip(s, SkipRemember.IsChecked == true ? minutes : 0);
    }

    private void SkipRememberText_Click(object sender, MouseButtonEventArgs e)
    {
        SkipRemember.IsChecked = SkipRemember.IsChecked != true;
        SkipRemember_Click(sender, null);
    }

    /// <summary>Под числом без начала — сколько было за всю запись.</summary>
    private static void Whole(TextBlock tb, double? whole)
    {
        if (whole is not > 0) return;
        tb.Inlines.Add(new System.Windows.Documents.LineBreak());
        var run = new System.Windows.Documents.Run(L.F("за всю запись {0:0}", whole));
        run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Ink3");
        tb.Inlines.Add(run);
    }

    // ================================================================== время кадров и плавность
    private void ShowFrames(GameSession s)
    {
        var f = s.Frames;
        bool show = s.AvgFps > 0 && f?.Median?.Length >= 2;
        SessFrameBlock.Visibility = SessSmoothBlock.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        if (SessionAnalysis.LooksGenerated(s.StutterPerMin, s.AvgFps)) SessSmoothBlock.Visibility = Visibility.Collapsed;
        SessFrameChart.SetData(f, Math.Max(1, (s.End - s.Start).TotalSeconds));
        double ratio = f.MedianMs > 0 ? f.P99Ms / f.MedianMs : 1;
        int n = s.Stutters ?? 0;
        string head = s.Smoothness is double sm ? L.F("Плавность {0:0} из 100.", sm) + " " : "";
        SessSmoothText.Text = head + L.F("Обычный кадр — {0:0.0} мс, худший 1 % кадров — {1:0.0} мс (в {2:0.0} раза дольше).", f.MedianMs, f.P99Ms, ratio) + " "
            + (s.Stutters == null ? "" : n == 0 ? L.T("Рывков не было.")
                      : L.F("Рывков — {0} за {1}, это {2:0.#} в минуту.", n, Fmt.Duration(TimeSpan.FromMinutes(f.PlayMinutes)), s.StutterPerMin ?? 0))
            + (s.IdleMinutes >= 0.5 ? " " + L.F("Меню, загрузки и свёрнутая игра ({0}) в FPS, худший 1 % и плавность не входят.", Fmt.Duration(TimeSpan.FromMinutes(s.IdleMinutes.Value))) : "");
        SessSmoothRule.Text = SessionAnalysis.SmoothnessRule();
    }

    // ================================================================== отметки
    private static string EventText(SessionEvent e, GameSession s)
    {
        string dur = Fmt.Duration(TimeSpan.FromSeconds(Math.Max(1, e.Seconds)));
        bool inDip = s.Dips?.Any(d => e.At <= d.At.AddSeconds(d.Seconds + 1.6) && e.At.AddSeconds(e.Seconds) >= d.At.AddSeconds(-1.6)) == true;
        switch (e.Kind)
        {
            case "minimized": return L.F("Игра была свёрнута или в фокусе было другое окно — {0}.", dur);
            case "pause": return L.F("Кадров не было {0}: загрузка, пауза или замирание игры.", dur);
            case "driver": return L.T("Сброс драйвера видеокарты (событие Windows 4101): экран на миг гас, драйвер перезапустился.");
            case "ping": return L.F("Скачок пинга до интернета: {0:0} мс ({1}).", e.Value, dur);
            default:
                string who = SessionCulprits.Pretty(e.Name);
                bool disk = e.DiskMBs >= 30, cpu = e.Cpu >= 15 || !disk;
                // Защитник Windows называется только по имени процесса: его настройки программа не читает.
                string what = SessionCulprits.IsDefender(e.Name) && disk ? L.F("Защитник Windows читал файлы ({0})", SessionCulprits.Load(e.Cpu, e.DiskMBs))
                    : disk && cpu ? L.F("{0}: процессор {1}, чтение и запись {2}", who, SessionCulprits.Pct(e.Cpu), SessionCulprits.MBs(e.DiskMBs))
                    : disk ? L.F("{0}: чтение и запись файлов {1}", who, SessionCulprits.MBs(e.DiskMBs))
                    : L.F("Процессор занимал {0} ({1})", who, SessionCulprits.Pct(e.Cpu));
                return what + (inDip ? L.T(" — в момент просадки FPS.") : ".");
        }
    }

    /// <summary>
    /// Полоса отметок и её подписи — под графиком кадров (как раньше) или, если его нет, под графиком нагрузки: ось времени у них
    /// общая, поэтому отметки встают на те же места. Элементы переносятся между панелями, в разметке они остаются в блоке кадров.
    /// </summary>
    private void PlaceEventStrip(bool underFps)
    {
        if (SessChart.Parent is not Panel loadPanel) return;
        Panel target = underFps ? SessFpsChartBlock : loadPanel;
        if (ReferenceEquals(SessEventStrip.Parent, target)) return;
        (SessEventStrip.Parent as Panel)?.Children.Remove(SessEventStrip);
        (SessEventLegend.Parent as Panel)?.Children.Remove(SessEventLegend);
        if (underFps)
        {
            // В блоке кадров они стояли последними: подпись графика, график, полоса, подписи.
            SessFpsChartBlock.Children.Add(SessEventStrip);
            SessFpsChartBlock.Children.Add(SessEventLegend);
        }
        else
        {
            // Сразу под графиком нагрузки — полоса, под подписями нагрузки — подписи отметок.
            int at = loadPanel.Children.IndexOf(SessChart);
            loadPanel.Children.Insert(at + 1, SessEventStrip);
            int legendAt = Math.Min(at + 3, loadPanel.Children.Count);
            loadPanel.Children.Insert(legendAt, SessEventLegend);
        }
    }

    private void ShowEvents(GameSession s)
    {
        // Скачки пинга — только там, где игра и правда обменивалась данными с сервером: в одиночной игре они ни на что не влияют.
        var events = (s.Events ?? new List<SessionEvent>()).Where(e => e.Kind != "ping" || !string.IsNullOrEmpty(s.Server)).ToList();
        // Что работало, пока игра была свёрнута, на неё не влияло; драйвер, вывод кадров и ядро системы работают на саму игру.
        bool Minimized(SessionEvent c) => events.Any(m => m.Kind == "minimized" && c.At >= m.At.AddSeconds(-2) && c.At <= m.At.AddSeconds(m.Seconds + 2));
        events = events.Where(e => e.Kind != "culprit" || (!SessionCulprits.PartOfSystem(e.Name) && !Minimized(e))).ToList();
        double total = Math.Max(1, (s.End - s.Start).TotalSeconds);
        double U(DateTime t) => Math.Clamp((t - s.Start).TotalSeconds / total, 0, 1);
        // Графика кадров нет (осторожный режим, FPS не записывался) — отметки рисуются под графиком нагрузки: раньше они были только
        // в списке «Отметки на графиках», а на графиках их не было (п. 25 списка 1.6.1).
        bool fpsChart = SessFpsChartBlock.Visibility == Visibility.Visible;
        PlaceEventStrip(fpsChart);
        bool strip = events.Count > 0;
        bool dipsLeg = s.AvgFps > 0 && s.Dips is { Count: > 0 } && fpsChart;
        SessEventStrip.Visibility = strip ? Visibility.Visible : Visibility.Collapsed;
        SessEventLegend.Visibility = strip || dipsLeg ? Visibility.Visible : Visibility.Collapsed;
        SessEventStrip.SetItems(events.Select(e => new EventStrip.Item
        {
            Kind = e.Kind, From = U(e.At), To = U(e.At.AddSeconds(e.Seconds)),
            Text = e.At.ToString("HH:mm:ss") + " · " + EventText(e, s),
        }));
        LegMin.Visibility = events.Any(e => e.Kind is "minimized" or "pause") ? Visibility.Visible : Visibility.Collapsed;
        LegDrv.Visibility = events.Any(e => e.Kind == "driver") ? Visibility.Visible : Visibility.Collapsed;
        LegPing.Visibility = events.Any(e => e.Kind == "ping") ? Visibility.Visible : Visibility.Collapsed;
        LegBg.Visibility = events.Any(e => e.Kind == "culprit") ? Visibility.Visible : Visibility.Collapsed;
        LegDip.Visibility = dipsLeg ? Visibility.Visible : Visibility.Collapsed;

        SessEventsBlock.Visibility = events.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessEventList.ItemsSource = events.Take(40).Select(e => new EventRow
        {
            Kind = e.Kind,
            Time = e.At.ToString("HH:mm:ss"),
            Text = EventText(e, s),
            Ink = e.Kind == "driver" ? Palette.Bad : e.Kind == "culprit" ? Palette.Ink1 : Palette.Ink2,
        }).ToList();
    }

    // ================================================================== вид рывков
    private void ShowStutters(GameSession s)
    {
        var kinds = s.StutterKinds;
        bool show = s.AvgFps > 0 && kinds is { Count: > 0 };
        SessStutterBlock.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        int total = Math.Max(1, kinds.Sum(k => k.Count));
        SessStutterNote.Text = L.T("Вид определяется по тому, что показывали датчики в момент рывка, — это оценка, а не точный диагноз.");
        bool rough = s.Smoothness < 70;
        var main = kinds.FirstOrDefault(k => k.Kind != "other");
        // Цвета видов по порядку: главный — акцентом, дальше тушью светлее; «причина не видна» — линией.
        string[] keys = { "Accent", "Ink2", "Ink3", "Ink4", "Ink4" };
        var swatch = new Dictionary<StutterGroup, string>();
        int n = 0;
        foreach (var k in kinds) swatch[k] = k.Kind == "other" ? "LineStrong" : keys[Math.Min(n++, keys.Length - 1)];
        SessStutterStack.Set(kinds.Select(k => ((double)k.Count, swatch[k])));
        SessStutterHead.Note = L.F("{0} за игру", s.Stutters ?? total);
        SessStutters.ItemsSource = kinds.Select(k => new StutterRow
        {
            Swatch = (Brush)FindResource(swatch[k]),
            Title = Cap(SessionAnalysis.StutterTitle(k.Kind)),
            Count = L.F("рывков: {0} ({1:0} %)", k.Count, 100.0 * k.Count / total),
            Advice = SessionAnalysis.StutterAdvice(k),
            Ink = k.Kind == "other" ? Palette.Ink3 : rough && ReferenceEquals(k, main) ? Palette.Warn : Palette.Ink1,
        }).ToList();
    }

    // ================================================================== фоновые программы
    private static bool Heavy(Culprit c) => (c.Cpu >= 5 || c.DiskMBs >= 10) && !SessionCulprits.PartOfSystem(c.Name);

    private void ShowBackground(GameSession s)
    {
        var bg = s.Background;
        SessBgBlock.Visibility = bg is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (bg is not { Count: > 0 }) return;
        SessBg.ItemsSource = bg.Select(c => new BackgroundRow
        {
            Name = SessionCulprits.NameOf(c),
            Text = L.F("в среднем: {0}; пик: {1}", SessionCulprits.Load(c.Cpu, c.DiskMBs), SessionCulprits.Load(c.PeakCpu, c.PeakDiskMBs)),
            // Один пик за игру (антивирус, обновление) — не проблема; выделяется то, что нагружало компьютер постоянно.
            Ink = Heavy(c) ? Palette.Warn : Palette.Ink1,
            Peak = Math.Clamp(Math.Max(c.PeakCpu, c.PeakDiskMBs) / 100, 0, 1),
            BarInk = Heavy(c) ? Palette.Warn : Palette.Ink3,
        }).ToList();
    }

    // ================================================================== сравнение двух сессий
    private void FillCompareRows(GameSession s, List<GameSession> same)
    {
        if (same.Count < 2) { SessCompare.ItemsSource = null; return; }
        var rows = same.Take(8).ToList();
        if (comparePartner != null && !rows.Contains(comparePartner) && same.Contains(comparePartner)) rows.Add(comparePartner);
        SessCompare.ItemsSource = rows.Select(x => (x, v: Trimmed(x))).Select(p => (p.x, p.v)).Select(p => MakeCompareRow(p.x, p.v, s)).ToList();
    }

    private CompareRowA MakeCompareRow(GameSession x, GameSession v, GameSession s) => new()
        {
            Session = x,
            When = x.Start.ToString(L.Pick("d MMM, HH:mm", "MMM d, HH:mm"), L.Culture) + (ReferenceEquals(x, s) ? L.T(" · эта") : ""),
            WhenPad = ReferenceEquals(x, comparePartner) ? new Thickness(0) : new Thickness(14, 0, 0, 0),
            SmoothInk = v.Smoothness < 60 ? Palette.Warn : ReferenceEquals(x, s) || ReferenceEquals(x, comparePartner) ? Palette.Ink1 : Palette.Ink2,
            Length = Fmt.Duration(x.Duration),
            Fps = v.AvgFps > 0 ? v.AvgFps.Value.ToString("0") : "—",
            Low = v.Low1Fps > 0 ? v.Low1Fps.Value.ToString("0") : "—",
            Smooth = v.Smoothness is double sm ? sm.ToString("0") : "—",
            Temp = x.MaxTemp > 0 ? x.MaxTemp.ToString("0") : "—",
            Gpu = x.AvgGpu > 0 ? x.AvgGpu.ToString("0") + L.Pick(" %", "%") : "—",
            Ram = x.MinRamGb > 0 ? x.MinRamGb.ToString("0.0", L.Culture) + " " + Fmt.GbUnit : "—",
            Ink = ReferenceEquals(x, s) || ReferenceEquals(x, comparePartner) ? Palette.Ink1 : Palette.Ink2,
            Weight = ReferenceEquals(x, s) ? FontWeights.SemiBold : FontWeights.Normal,
            PartnerMark = ReferenceEquals(x, comparePartner) ? Visibility.Visible : Visibility.Collapsed,
            Hint = ReferenceEquals(x, s) ? null : L.T("Сравнить эту сессию с этой строкой рядом"),
        };

    private void SessCompareRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: GameSession x } || SessionList.SelectedItem is not GameSession s || ReferenceEquals(x, s)) return;
        PickPartner(s, x);
    }

    private void BtnBestCompare_Click(object sender, RoutedEventArgs e)
    {
        if (SessionList.SelectedItem is not GameSession s || BtnBestCompare.Tag is not GameSession best || ReferenceEquals(best, s)) return;
        PickPartner(s, best);
    }

    private void PickPartner(GameSession s, GameSession other)
    {
        comparePartner = other;
        var same = sessions.Where(x => x.Game == s.Game).OrderByDescending(x => x.Start).ToList();
        FillCompareRows(s, same);
        ShowPair(s);
        ShowBest(s, same);
        SessPairBlock.BringIntoView();
    }

    private void ShowPair(GameSession s)
    {
        var o = comparePartner;
        bool show = o != null && !ReferenceEquals(o, s) && o.Game == s.Game;
        SessPairBlock.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        SessPairLabel.Title = L.F("СРАВНЕНИЕ С СЕССИЕЙ {0}", SessionCompare.When(o)).ToUpper(L.Culture);
        SessPairThis.Text = L.T("эта");
        SessPairOther.Text = SessionCompare.When(o);
        SessPair.ItemsSource = SessionCompare.Lines(Trimmed(s), Trimmed(o)).Skip(1).Select(l => new PairRow
        {
            Label = Cap(l.Label), This = l.This, Other = l.Other, Delta = l.Delta, IsText = l.IsText, IsNote = l.Label == L.T("заметка"),
            Ink = l.Better > 0 ? Palette.Ink1 : l.Better < 0 ? Palette.Warn : Palette.Ink3,
        }).ToList();
        var diff = SessionCompare.Differences(o, s);
        if (diff.Count == 0)
            diff.Add(L.T("Условия, которые записывает программа (драйвер, схема питания, свободная память, заметки), не отличались — или у старой сессии они не записывались."));
        SessPairDiff.ItemsSource = diff;
    }

    // ================================================================== лучшие условия
    private void ShowBest(GameSession s, List<GameSession> same)
    {
        bool show = same.Count >= 2 || s.Smoothness != null;
        SessBestBlock.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        // Лучшая выбирается по тем же числам, что в отчёте (без начала, если так выбрано); кнопка ведёт к самой сессии.
        var v = Trimmed(s);
        var r = SessionCompare.Best(same.Select(Trimmed).ToList(), v);
        var bestReal = r.Best?.TrimOf ?? r.Best;
        SessBestHead.Text = r.Headline;
        SessBestHead.Foreground = r.Enough ? Palette.Ink1 : Palette.Ink2;
        // Лучшая уже стоит в сравнении рядом — отличия там, второй раз их не повторяем.
        bool inPair = bestReal != null && ReferenceEquals(bestReal, comparePartner) && SessPairBlock.Visibility == Visibility.Visible;
        SessBestDiff.ItemsSource = inPair ? new List<string> { L.T("Чем она отличалась — в сравнении выше.") } : r.Differences;
        BtnBestCompare.Tag = bestReal;
        SessBestRing.Set(r.Best?.Smoothness ?? v.Smoothness, ReferenceEquals(bestReal, s) ? null : v.Smoothness);
        BtnBestCompare.Visibility = bestReal != null && !ReferenceEquals(bestReal, s) && !ReferenceEquals(bestReal, comparePartner) ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================================================================== нагрузка самой программы
    private void ShowAppLoad(GameSession s)
    {
        SessAppLoad.Visibility = s.AppCpuPct != null ? Visibility.Visible : Visibility.Collapsed;
        if (s.AppCpuPct is double p)
            SessAppLoad.Text = L.F("Сама программа во время записи занимала в среднем {0} процессора (вместе с записью кадров).", SessionCulprits.Pct(p));
    }
}

/// <summary>
/// Новый вид «Сессий» (утверждённый макет): дни в списке, пилюля плавности, шкалы плиток, разброс FPS, ось времени графиков,
/// раскладка колонок по ширине. Данные — те же, что и раньше.
/// </summary>
public partial class MainWindow
{
    // ================================================================== список по дням
    private bool sessionGroups;

    private void SessionList_Loaded(object sender, RoutedEventArgs e)
    {
        if (sessionGroups || SessionList.ItemsSource == null) return;
        sessionGroups = true;
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(SessionList.ItemsSource);
        view?.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(GameSession.Start), new SessionDayConverter()));
    }

    // ================================================================== подписи «к прошлой сессии»
    /// <summary>Подпись числа и вторая строка «±N к прошлой сессии» с точкой: лучше — зелёной, хуже — охрой, без оценки — серой.</summary>
    private void SetCap(TextBlock tb, string label, double? now, double? before, double min, string format, string unit = "", int higherBetter = 0)
    {
        string delta = Delta(now, before, min, format, unit).TrimStart('\n');
        tb.Inlines.Clear();
        tb.Inlines.Add(new System.Windows.Documents.Run(label));
        if (delta.Length == 0) return;
        double d = (now ?? 0) - (before ?? 0);
        string key = higherBetter == 0 ? "Ink3" : (d > 0) == (higherBetter > 0) ? "Good" : "Warn";
        tb.Inlines.Add(new System.Windows.Documents.LineBreak());
        var dot = new System.Windows.Documents.Run("●  ") { FontSize = 9, BaselineAlignment = BaselineAlignment.Center };
        dot.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, key);
        tb.Inlines.Add(dot);
        var text = new System.Windows.Documents.Run(delta);
        text.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Ink2");
        tb.Inlines.Add(text);
    }

    /// <summary>Пилюля плавности, разброс FPS, шкалы плиток и ось времени — по выбранной сессии.</summary>
    private void ShowSessionLook(GameSession s)
    {
        sessShown = s;
        HdrSessions.Line2 = L.T("ОТЧЁТ О ЗАПИСИ");
        var v = Trimmed(s);
        SessSmoothPill.Visibility = s.Smoothness is double && s.AvgFps > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (v.Smoothness is double sm)
        {
            SessSmoothPill.Text = L.F("плавность {0:0} из 100", sm);
            SessSmoothPill.Kind = sm < 60 ? PkKind.Warn : sm < 70 ? PkKind.Neutral : PkKind.Good;
        }
        SessLadder.Set(v.Low01Fps, v.Low1Fps, v.AvgFps);

        double hot = SessionAnalysis.HotMaxTempC(LaptopCheck.Applies);
        SessMaxTempBar.Value = s.MaxTemp / 100;
        SessMaxTempBar.Marker = hot / 100;
        SessMaxTempBar.Kind = SessionAnalysis.HotGame(s) ? PkKind.Warn : PkKind.Neutral;
        SessAvgGpuBar.Value = s.AvgGpu / 100;
        SessAvgCpuBar.Value = s.AvgCpu / 100;
        double ram = total > 0 ? total : 16;
        SessMinRamBar.Value = s.MinRamGb / ram;
        SessMinRamBar.Kind = s.MinRamGb > 0 && s.MinRamGb < SessionAnalysis.LowRamGb ? PkKind.Warn : PkKind.Neutral;
        bool vramKnown = s.VramTotalGb > 0;
        SessMaxVramBar.Value = vramKnown ? s.MaxVramGb / s.VramTotalGb : 0;
        // Игры нарочно занимают почти всю видеопамять: полная шкала — не проблема, пока из-за неё не было рывков.
        SessMaxVramBar.Kind = vramKnown && SessionRecorder.VramHurt(s) ? PkKind.Warn : PkKind.Neutral;
        SessMaxVramCap.Text = vramKnown ? L.F("макс. видеопамять · из {0:0.#} ГБ", s.VramTotalGb) : L.T("макс. видеопамять");

        SessNotesBlock.Visibility = v.Notes is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        HookSessAxis();
        UpdateSessAxis();
        ArrangeSessionReport();
    }

    // ================================================================== ось времени графиков сессии
    private GameSession sessShown;
    private bool sessAxisHooked;

    private void HookSessAxis()
    {
        if (sessAxisHooked || SessChart.Zoom == null) return;
        sessAxisHooked = true;
        SessChart.Zoom.Changed += _ => UpdateSessAxis();
    }

    private void UpdateSessAxis()
    {
        var s = sessShown;
        var z = SessChart.Zoom;
        if (s == null || z == null) return;
        double sec = Math.Max(1, (s.End - s.Start).TotalSeconds);
        DateTime At(double u) => s.Start.AddSeconds(sec * u);
        SessAxFrom.Text = At(z.Start).ToString("HH:mm");
        SessAxMid.Text = At(z.Start + z.Span / 2).ToString("HH:mm");
        SessAxTo.Text = At(z.Start + z.Span).ToString("HH:mm");
    }

    // ================================================================== «как считается плавность»
    private void BtnSmoothRule_Click(object sender, RoutedEventArgs e)
    {
        bool open = SessSmoothRule.Visibility != Visibility.Visible;
        SessSmoothRule.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        BtnSmoothRuleText.Text = open ? L.T("Скрыть, как считается плавность") : L.T("Как считается плавность");
    }

    // ================================================================== раскладка по ширине
    private double sessWidth;

    private void SessionScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - sessWidth) < 1) return;
        sessWidth = e.NewSize.Width;
        ArrangeSessionReport();
    }

    /// <summary>Две карточки рядом или друг под другом; если одной нет — вторая на всю ширину.</summary>
    private static void PlacePair(FrameworkElement a, FrameworkElement b, bool wide)
    {
        bool side = wide && a.Visibility == Visibility.Visible && b.Visibility == Visibility.Visible;
        Grid.SetRow(a, 0); Grid.SetColumn(a, 0); Grid.SetColumnSpan(a, side ? 1 : 2);
        Grid.SetRow(b, side ? 0 : 1); Grid.SetColumn(b, side ? 1 : 0); Grid.SetColumnSpan(b, side ? 1 : 2);
        a.Margin = new Thickness(0, 0, side ? 9 : 0, 0);
        b.Margin = new Thickness(side ? 9 : 0, 0, 0, 0);
    }

    private void ArrangeSessionReport()
    {
        double w = sessWidth > 0 ? sessWidth - 60 : 1000;     // ширина содержимого (без полей отчёта)
        bool wide = w >= 820;
        PlacePair(SessBoundBlock, SessClockBlock, wide);
        PlacePair(SessEventsBlock, SessBgBlock, wide);
        PlacePair(SessPairBlock, SessBestBlock, wide);
        SessTiles.Columns = w >= 760 ? 5 : 3;
        SessServerNums.Columns = w >= 640 ? 5 : 3;
        SessGhostNums.Columns = w >= 640 ? 5 : 3;
        // Главное число и тройка: рядом или тройка под числом
        bool heroWide = w >= 700;
        Grid.SetRow(SessHeroSide, heroWide ? 0 : 1); Grid.SetColumn(SessHeroSide, heroWide ? 1 : 0); Grid.SetColumnSpan(SessHeroSide, heroWide ? 1 : 2);
        SessHeroSide.Margin = new Thickness(0, heroWide ? 0 : 16, 0, 0);
    }

    // ================================================================== история: раскладка и вид
    private void HistScroll_SizeChanged(object sender, SizeChangedEventArgs e) =>
        HistTiles.Columns = e.NewSize.Width - 64 >= 760 ? 4 : 2;

    /// <summary>Заголовок, пилюля и шкалы плиток «Истории» по выбранному периоду.</summary>
    private void ShowHistoryLook(bool any, double maxTemp, double avgCpu, double avgGpu, double maxRam)
    {
        HistTitle.Text = histMinutes switch
        {
            60 => L.T("Показатели за час"), 360 => L.T("Показатели за 6 часов"), 1440 => L.T("Показатели за сутки"), _ => L.T("Показатели за двое суток"),
        };
        if (!any) { HistPill.Visibility = Visibility.Visible; HistPill.Text = L.T("записей нет"); HistPill.Kind = PkKind.Warn; return; }
        bool hasTemp = !double.IsNaN(maxTemp);
        HistPill.Visibility = hasTemp ? Visibility.Visible : Visibility.Collapsed;
        if (hasTemp)
        {
            HistPill.Text = L.F("видеокарта до {0:0} °C", maxTemp);
            HistPill.Kind = maxTemp >= SessionAnalysis.HotMaxTempC(LaptopCheck.Applies) ? PkKind.Warn : PkKind.Good;
        }
        HistMaxTempBar.Value = hasTemp ? maxTemp / 100 : 0;
        HistMaxTempBar.Kind = maxTemp >= SessionAnalysis.HotMaxTempC(LaptopCheck.Applies) ? PkKind.Warn : PkKind.Neutral;
        HistAvgCpuBar.Value = double.IsNaN(avgCpu) ? 0 : avgCpu / 100;
        HistAvgGpuBar.Value = double.IsNaN(avgGpu) ? 0 : avgGpu / 100;
        HistMaxRamBar.Value = double.IsNaN(maxRam) || total <= 0 ? 0 : maxRam / total;
    }
}
