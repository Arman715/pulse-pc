using System.Windows;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC;

public class DipRow
{
    public string No { get; set; } = "";
    public string Time { get; set; } = "";
    public string Fps { get; set; } = "";
    public string Length { get; set; } = "";
    public string Cause { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>Кто ещё занимал процессор и диск в момент просадки (пусто — никого заметного или старая сессия).</summary>
    public string Culprits { get; set; } = "";
    public Brush CauseInk { get; set; }
}

public class BarVm
{
    public string Label { get; set; } = "";
    public double Fraction { get; set; }
    public string Text { get; set; } = "";
    public Brush Ink { get; set; }
}

/// <summary>Игра в сводке за неделю и доля её времени (для полосы).</summary>
public class WeekGameVm : WeekGameRow
{
    public double Share { get; set; }
}

public class BootSlowVm
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>Разбор игровых сессий, сводка за неделю и загрузка Windows.</summary>
public partial class MainWindow
{
    // ================================================================== разбор сессии
    private void ShowSessionAnalysis(GameSession s)
    {
        var v = Trimmed(s);
        ShowDips(v);
        ShowBottleneck(v);
        ShowClocks(s);
        ShowServer(s);
        ShowReport15(s);
        // Другая сессия — прежнее «картинка сохранена» к ней не относится.
        ShareDone.Visibility = Visibility.Collapsed;
        BtnShare.IsEnabled = true;
    }

    private static string CauseName(string cause) => ShareCard.CauseName(cause);

    private void ShowDips(GameSession s)
    {
        bool hasFps = s.AvgFps > 0;
        // Просадки ищутся по записанным кадрам; у старых сессий разбора нет.
        if (!hasFps || s.Dips == null)
        {
            SessDipsBlock.Visibility = Visibility.Collapsed;
            SessFpsChart.Marks = null;
            return;
        }
        SessDipsBlock.Visibility = Visibility.Visible;
        SessDipsHead.Note = s.Dips.Count > 0 ? L.F("{0} · номер совпадает с отметкой на графике кадров", s.Dips.Count) : "";
        SessDipsNone.Visibility = s.Dips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // Просадка — FPS упал и держался низким хотя бы секунду; фриз на долю секунды FPS за секунду почти не меняет и
        // считается рывком. «Просадок не было» при рывках читалось как «программа фризов не видит» (вопрос пользователя, 1.6).
        int stutters = s.Frames?.Median?.Length >= 2 ? s.Stutters ?? 0 : 0;
        SessDipsNone.Text = stutters > 0
            ? L.F("Заметных просадок FPS не было. Но были короткие рывки — {0}: замирание на долю секунды почти не меняет FPS за секунду, поэтому их видно выше, на графике «Время кадра» (отметки рывков).", stutters)
            : L.T("Заметных просадок FPS не было.");
        // График кадров растянут на всю запись от начала до конца по часам (точки идут подряд, без вырезанного сна), и время
        // просадки (d.At) тоже по часам — доля считается от End − Start, а не от Duration (там только реально записанное время).
        double total = Math.Max(1, (s.End - s.Start).TotalSeconds);
        SessFpsChart.Marks = s.Dips.Select(d => Math.Clamp((d.At - s.Start).TotalSeconds / total, 0, 1)).ToArray();
        SessDips.ItemsSource = s.Dips.Select((d, i) => new DipRow
        {
            No = (i + 1).ToString(),
            Time = d.At.ToString("HH:mm:ss"),
            Fps = $"{d.FromFps:0} → {d.ToFps:0} FPS",
            Length = L.F("{0:0.#} с", d.Seconds),
            Cause = CauseName(d.Cause),
            Detail = L.T(d.Detail),      // у старых сессий разбор записан по-русски
            Culprits = d.Culprits?.Where(c => !SessionCulprits.PartOfSystem(c.Name)).ToList() is { Count: > 0 } who ? L.F("В этот момент работали: {0}.", SessionCulprits.Describe(who)) : "",
            CauseInk = d.Cause is "ram" or "gpu-heat" or "gpu-power" ? Palette.Warn : d.Cause == "unknown" ? Palette.Ink3 : Palette.Ink1,
        }).ToList();
    }

    private void ShowBottleneck(GameSession s)
    {
        // Вывод и полосы общие с карточкой «Поделиться отчётом»: на картинке то же, что в программе.
        if (ShareCard.Bottleneck(s) is not { } b)
        {
            SessBoundBlock.Visibility = Visibility.Collapsed;
            return;
        }
        SessBoundBlock.Visibility = Visibility.Visible;
        SessBoundVerdict.Text = b.Verdict;
        SessBoundAdvice.Text = b.Advice;
        var bars = ShareCard.BoundBars(s);
        double max = bars.Max(x => x.Pct);
        SessBoundBars.ItemsSource = bars.Select(x => new BarVm
        {
            Label = x.Label, Fraction = x.Pct / 100, Text = InsightPct(x.Pct), Ink = x.Pct == max ? Palette.Accent : Palette.Ink2,
        }).ToList();
    }

    // ================================================================ поделиться отчётом
    private string sharedPath;

    /// <summary>
    /// «Поделиться отчётом»: карточка сессии 1080×1350 в «Изображения\Пульс ПК» и в буфер обмена — вставить в чат или соцсеть.
    /// </summary>
    private async void BtnShare_Click(object sender, RoutedEventArgs e)
    {
        if (SessionList.SelectedItem is not GameSession s) return;
        BtnShare.IsEnabled = false;
        try
        {
            var (path, image) = ShareCard.Save(Trimmed(s));
            sharedPath = path;
            bool copied = await CopyImage(image, path);
            ShareResult.Text = copied
                ? L.T("Картинка сохранена в «Изображения\\Пульс ПК» и скопирована: её можно вставить в чат (Ctrl+V).")
                : L.T("Картинка сохранена в «Изображения\\Пульс ПК». Скопировать не вышло: буфер обмена занят другой программой.");
            ShareMark.Level = Severity.Ok;
            BtnShareFolder.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            Log.Error("карточка сессии", ex);
            ShareResult.Text = L.F("Не удалось сохранить картинку: {0}", ex.Message);
            ShareMark.Level = Severity.Bad;
            BtnShareFolder.Visibility = Visibility.Collapsed;
        }
        BtnShare.IsEnabled = true;
        ShareDone.Visibility = Visibility.Visible;
        Motion.Reveal(ShareDone, 0, 4);
    }

    /// <summary>
    /// В буфер — и сама картинка (для чатов и редакторов), и файл (для Проводника и мессенджеров, которые берут файлы).
    /// Буфер занят другой программой — повтор через 60 мс без остановки окна (разбор Михаила, P-18).
    /// </summary>
    private static async Task<bool> CopyImage(System.Windows.Media.Imaging.BitmapSource image, string path)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                var data = new DataObject();
                data.SetImage(image);
                data.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
                Clipboard.SetDataObject(data, true);
                return true;
            }
            catch { await Task.Delay(60); }
        }
        return false;
    }

    private void BtnShareFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Проводник открывает окно с обычными правами, даже если программа запущена от администратора.
            if (sharedPath != null && File.Exists(sharedPath))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Shell.Explorer, "/select,\"" + sharedPath + "\"") { UseShellExecute = false });
            else GameLibrary.OpenAsUser(ShareCard.Folder);
        }
        catch (Exception ex) { ShareResult.Text = L.F("Не удалось открыть папку: {0}", ex.Message); }
    }

    private void ShowClocks(GameSession s)
    {
        if (s.GpuPowerLimitPct == null && s.CpuSlowPct == null)
        {
            SessClockBlock.Visibility = Visibility.Collapsed;
            return;
        }
        SessClockBlock.Visibility = Visibility.Visible;
        var parts = new List<string>();
        if (s.AvgGpuClock > 0) parts.Add(L.F("Видеокарта под нагрузкой держала в среднем {0:0} МГц", s.AvgGpuClock));
        if (s.AvgCpuGhz > 0) parts.Add(L.F("процессор — {0:0.0#} ГГц", s.AvgCpuGhz));
        string head = parts.Count > 0 ? string.Join(", ", parts) + ". " : "";
        // Пороги — те же, что у замечаний (SessionRecorder.BuildNotes): иначе «подробности в выводах ниже» указывали бы в пустоту.
        bool heat = s.GpuThermalLimitPct >= SessionAnalysis.ThrottleNotePct || s.GpuHardLimitPct >= SessionAnalysis.ThrottleNotePct || s.CpuSlowPct >= SessionAnalysis.CpuSlowNotePct;
        SessClockSummary.Text = head + (heat
            ? L.T("Частоты сбрасывались — это стоит проверить, подробности в выводах ниже.")
            : L.T("Заметных снижений частоты не было. Упор в лимит питания — нормальная работа видеокарты: она разгоняется, пока хватает питания."));

        var bars = new List<BarVm>();
        void Add(string label, double? pct, double warnFrom, Brush warnInk)
        {
            if (pct == null) return;
            double v = pct.Value;
            bars.Add(new BarVm { Label = label, Fraction = v / 100, Text = InsightPct(v), Ink = v >= warnFrom ? warnInk : Palette.Ink2 });
        }
        Add(L.T("видеокарта: упор в лимит питания"), s.GpuPowerLimitPct, 101, Palette.Ink2);
        // Предел температуры ниже 80 °C — не нагрев (так его задаёт ноутбук или программа разгона): подпись и цвет как в замечании.
        double limitTemp = s.GpuThermalTempC ?? s.MaxTemp;
        if (s.GpuTempSignalPct >= SessionAnalysis.ThrottleNotePct)
            Add(L.T("видеокарта: сигнал температуры без нагрева"), s.GpuTempSignalPct, 101, Palette.Ink2);
        else if (limitTemp > 0 && limitTemp < SessionAnalysis.TempLimitHotC(LaptopCheck.Applies))
            Add(L.T("видеокарта: у предела температуры"), s.GpuThermalLimitPct, 101, Palette.Ink2);
        else
            Add(L.T("видеокарта: снижение из-за нагрева"), s.GpuThermalLimitPct, SessionAnalysis.ThrottleNotePct, Palette.Warn);
        Add(L.T("видеокарта: аварийное снижение"), s.GpuHardLimitPct, SessionAnalysis.ThrottleNotePct, Palette.Warn);
        Add(L.T("процессор: ниже базовой частоты"), s.CpuSlowPct, SessionAnalysis.CpuSlowNotePct, Palette.Warn);
        SessClockBars.ItemsSource = bars;
    }

    /// <summary>«93 %» по-русски, «93%» по-английски.</summary>
    private static string InsightPct(double v) => v.ToString("0", L.Culture) + (L.En ? "%" : " %");

    private void ShowServer(GameSession s)
    {
        if (string.IsNullOrEmpty(s.Server))
        {
            SessServerBlock.Visibility = Visibility.Collapsed;
            return;
        }
        SessServerBlock.Visibility = Visibility.Visible;
        SessServerHead.Note = L.F("адрес {0} — найден по сетевому трафику игры", s.Server);
        SessSrvPing.Value = s.ServerPingMs ?? double.NaN;
        SessSrvJitter.Value = s.ServerJitterMs ?? double.NaN;
        SessSrvLoss.Value = s.ServerLossPct ?? double.NaN;
        SessSrvLoss.Foreground = SessionAnalysis.LossTrouble(s) ? Palette.Warn : Palette.Ink1;
        SessSrvGaps.Value = s.NetGaps ?? double.NaN;
        SessSrvGaps.Foreground = SessionAnalysis.NetTrouble(s) ? Palette.Warn : Palette.Ink1;
        SessSrvMaxGap.Value = s.NetMaxGapSec ?? double.NaN;

        var notes = new List<string>();
        if (s.ServerPingBlocked)
            notes.Add(L.T("Сервер не отвечает на пинг — многие игровые серверы так настроены, это нормально. Качество связи оценено по обрывам в потоке данных от него."));
        else if (s.ServerPingMs > 0 && s.AvgPingMs > 0 && s.ServerPingMs - s.AvgPingMs >= 30)
            notes.Add(L.F("До сервера на {0:0} мс дольше, чем до ближайшего узла интернета: похоже, сервер далеко. Если в игре можно выбрать регион — выберите ближайший.", s.ServerPingMs - s.AvgPingMs));
        if (SessionAnalysis.NetTrouble(s))
            notes.Add(SessionAnalysis.LossTrouble(s) || SessionAnalysis.JitterTrouble(s)
                ? L.T("За игру были перебои и в вашем подключении к интернету — подробности на вкладке «Сеть».")
                : L.T("Ваше подключение к интернету за игру в среднем работало нормально — вероятнее, дело в сервере или в пути до него."));
        else if (s.NetGaps > 0)
            notes.Add(s.NetMaxGapSec >= 2
                ? L.F("Были паузы в данных от сервера, самая долгая — {0:0.0} с. Так бывает при смене карты; если игра в этот момент замирала, дело в сервере или связи с ним.", s.NetMaxGapSec)
                : L.T("Были редкие короткие паузы в данных от сервера: так бывает при смене карты и в лобби."));
        else if (s.NetGaps != null)
            notes.Add(L.T("Пауз в данных от сервера не было."));
        SessServerNote.Text = string.Join(" ", notes);
        // Точка у вывода: связь ровная — зелёная, обрывы — охрой; без оценки обрывов — серая.
        SessServerDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, SessionAnalysis.NetTrouble(s) ? "Warn" : s.NetGaps != null && !(s.NetMaxGapSec >= 2) ? "Good" : "Ink3");
        SessServerDot.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================================================================== сводка за неделю
    private void BtnWeek_Click(object sender, RoutedEventArgs e) => ShowWeek();

    private void ShowWeek()
    {
        if (page != PgSessions) SelectTab(PgSessions);
        SessionList.SelectedItem = null;
        SessionEmpty.Visibility = Visibility.Collapsed;
        SessionReport.Visibility = Visibility.Collapsed;
        WeekReport.Visibility = Visibility.Visible;
        HdrSessions.Line2 = L.T("СВОДКА ЗА НЕДЕЛЮ");

        var w = Weekly.Build(sessions.ToList(), DateTime.Now);
        WeekRange.Text = L.En ? $"{w.From:MMMM d} – {w.To:MMMM d}" : $"{w.From:d MMMM} — {w.To:d MMMM}";
        bool empty = w.Empty;
        WeekTitle.Text = empty ? L.T("За неделю игр не было") : L.T("Неделя в играх");
        WeekNumbers.Visibility = WeekGamesBlock.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        WeekNotesLabel.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (!empty)
        {
            WeekHours.Value = Math.Round(w.Hours, 1);
            WeekHoursCap.Text = L.T("в играх") + (w.PrevHours > 0 ? "\n" + L.F("неделей раньше — {0}", Weekly.Hours(w.PrevHours)) : "");
            WeekSessions.Value = w.Sessions;
            WeekDips.Value = w.Dips;
            WeekTemp.Value = w.MaxTemp;
            WeekTemp.Foreground = w.Hot ? Palette.Warn : Palette.Ink1;
            double hot = SessionAnalysis.HotMaxTempC(LaptopCheck.Applies);
            WeekTempBar.Value = w.MaxTemp / 100;
            WeekTempBar.Marker = hot / 100;
            WeekTempBar.Kind = w.Hot ? PkKind.Warn : PkKind.Neutral;
        }
        // Доля времени каждой игры — полосой (по тем же дням недели, что и в сводке).
        var hours = sessions.Where(x => x.Start >= w.From.Date && x.Start < w.To.Date.AddDays(1))
                            .GroupBy(x => x.Game).ToDictionary(g => g.Key, g => g.Sum(x => x.Duration.TotalHours));
        double most = hours.Count > 0 ? Math.Max(1e-6, hours.Values.Max()) : 1;
        WeekGames.ItemsSource = w.Games.Select(g => new WeekGameVm
        {
            Game = g.Game, Hours = g.Hours, Sessions = g.Sessions, Fps = g.Fps, Change = g.Change, ChangeInk = g.ChangeInk,
            Share = hours.TryGetValue(g.Game, out double h) ? h / most : 0,
        }).ToList();
        WeekNotes.ItemsSource = w.Notes;
        SessionScroll.ScrollToTop();
        Motion.Reveal(WeekReport, 0, 8);
    }

    /// <summary>По понедельникам (первый запуск на неделе) — сводка у часов, если за прошлую неделю были игры.</summary>
    private void CheckWeeklyNotice()
    {
        var now = DateTime.Now;
        if (settings.LastWeekly == DateTime.MinValue) { settings.LastWeekly = now; settings.Save(); return; }   // первое знакомство
        int sinceMonday = ((int)now.DayOfWeek + 6) % 7;
        var monday = now.Date.AddDays(-sinceMonday);
        if (settings.LastWeekly >= monday) return;
        settings.LastWeekly = now; settings.Save();
        if (!settings.AlertsEnabled) return;

        var w = Weekly.Build(sessions.ToList(), now);
        if (w.Empty) return;
        string hours = Weekly.Hours(w.Hours), count = Fmt.Plural(w.Sessions, "сессия", "сессии", "сессий");
        string text = w.Games.Count > 0
            ? L.F("{0}, {1}. Больше всего — {2} ({3}). Нажмите, чтобы открыть сводку.", hours, count, w.Games[0].Game, w.Games[0].Hours)
            : L.F("{0}, {1}. Нажмите, чтобы открыть сводку.", hours, count);
        tray.Notify(L.T("Неделя в играх"), text, false,
            () => { ShowFromTray(); ShowWeek(); });
    }

    // ================================================================== загрузка Windows
    private bool bootLoaded;

    private void LoadBoot()
    {
        if (bootLoaded) return;
        bootLoaded = true;
        Task.Run(() =>
        {
            BootReport r;
            try { r = BootPerf.Read(); } catch (Exception ex) { r = new BootReport { Error = ex.Message }; }
            OnUi(() => ShowBoot(r));
        });
    }

    private void ShowBoot(BootReport r)
    {
        if (r.Boots.Count == 0)
        {
            BootSeconds.Visibility = Visibility.Collapsed;
            BootCaption.Margin = new Thickness(0, 8, 0, 0);
            BootCaption.Text = r.LastBoot > DateTime.MinValue ? L.F("Windows запущена {0:d MMMM, HH:mm}.", r.LastBoot) : "";
            BootChart.Visibility = Visibility.Collapsed;
            BootSlow.ItemsSource = null;
            BootNote.Text = r.Error ?? L.T("Замеров загрузки в журнале нет: Windows записывает их только при полной загрузке, а не при выходе из сна.");
            return;
        }
        var last = r.Boots[^1];
        BootSeconds.Visibility = Visibility.Visible;
        BootCaption.Margin = new Thickness(0);
        BootSeconds.Value = Math.Round(last.Seconds);
        BootSeconds.Foreground = last.Seconds >= 90 ? Palette.Warn : Palette.Ink1;
        BootCaption.Text = L.F("последняя полная загрузка {0:d MMMM, HH:mm}: рабочий стол через {1:0} с, догрузка программ — ещё {2:0} с", last.At, last.MainSeconds, last.PostSeconds);
        if (r.Boots.Count >= 2)
        {
            BootChart.Visibility = Visibility.Visible;
            BootChart.SetData(r.Boots.Select(b => b.Seconds).ToArray());
        }
        else BootChart.Visibility = Visibility.Collapsed;
        BootSlow.ItemsSource = r.Slow.Select(x => new BootSlowVm { Name = x.Name, Kind = x.Kind, Text = L.F("+{0:0.#} с", x.Seconds) }).ToList();
        double avg = r.Boots.Average(b => b.Seconds);
        // Включение с «быстрым запуском» Windows не замеряет: тогда последний замер старше последнего включения.
        bool stale = r.LastBoot > DateTime.MinValue && (r.LastBoot - last.At).TotalDays >= 1;
        if (stale)
        {
            BootCaption.Text = L.F("последний замер — {0:d MMMM}: рабочий стол через {1:0} с, догрузка программ — ещё {2:0} с", last.At, last.MainSeconds, last.PostSeconds);
            BootNote.Text = L.F("Последнее включение ({0:d MMMM, HH:mm}) прошло через «быстрый запуск», а такие загрузки Windows не замеряет.", r.LastBoot)
                            + " " + L.T("Свежая цифра появится после перезагрузки (Пуск → Перезагрузка).")
                            + (r.Slow.Count > 0 ? " " + L.T("Список ниже относится к последней замеренной загрузке.") : "");
            return;
        }
        BootNote.Text = r.Slow.Count > 0
            ? L.F("Windows отметила, кто затянул последнюю загрузку. Среднее за {0} — {1:0} с.", Fmt.Plural(r.Boots.Count, "замер", "замера", "замеров"), avg)
            : L.F("Windows не отметила ничего, что затягивало загрузку. Среднее за {0} — {1:0} с. На графике — замеры по порядку, последний справа.", Fmt.Plural(r.Boots.Count, "замер", "замера", "замеров"), avg);
    }
}
