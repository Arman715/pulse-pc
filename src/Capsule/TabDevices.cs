using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using PulsePC.Panels;
using PulsePC.Services;
using Geom = PulsePC.CapsuleCard.Geom;

namespace PulsePC;

/// <summary>
/// Вкладка «Устройства»: две колонки в один ряд, выровнены по верху. Слева — «Заряд» (кольца устройств, до шести) и под ним
/// «Если пропал звук» (кнопка перезапуска звуковой службы Windows); справа, шире, — «Мониторы»: по каждому имя, частота сегментами,
/// яркость (DDC/CI, ползунок — только у мониторов, которые её отдают) и HDR (переключатель — только у поддерживающих), затем «Ночной
/// свет» и «Вернуть все экраны». Нет устройств заряда — слева только «Если пропал звук». Заряд опрашивается раз в секунду, мониторы —
/// раз в 5 с (в фоне); яркость читается один раз при открытии вкладки (в фоне, DDC/CI медленный).
/// </summary>
internal sealed class TabDevices : ICapsuleTab
{
    public string Id => "devices";

    // ── подменяется в проверках и снимках --sample: настоящие экраны, телефоны и устройства не трогаются
    internal static Func<IReadOnlyList<DeviceCharge>> ChargeSource = () => DeviceBattery.Current;
    internal static Func<List<ScreenInfo>> ScreensSource = DisplayCheck.ReadScreens;
    /// <summary>Сменить частоту экрана (в фоне): возвращает частоту после смены, 0 — не вышло.</summary>
    internal static Func<string, int, int> SetRateFn = DisplayCheck.SetRate;
    internal static Func<int> BackFn = DisplayCheck.ScreensBack;
    internal static Func<bool?> NightSource = NightLight.IsOn;
    /// <summary>Яркость мониторов (медленно, только из фона) и запись значения (очередь «последнее побеждает»).</summary>
    internal static Func<IReadOnlyList<MonitorBrightness.Item>> BrightnessSource = MonitorBrightness.Read;
    /// <summary>Последняя известная яркость без обращения к мониторам (подменяется в проверках и снимках).</summary>
    internal static Func<IReadOnlyList<MonitorBrightness.Item>> CachedBrightness = MonitorBrightness.Cached;
    internal static Action<string, int> BrightnessWrite = MonitorBrightness.Request;
    /// <summary>Включить или выключить HDR на экране (в фоне): (получилось, текст ошибки).</summary>
    internal static Func<string, bool, (bool Ok, string Message)> HdrSetFn = DisplayCheck.SetHdr;
    /// <summary>Перезапуск звуковой службы (в фоне).</summary>
    internal static Func<Task<(bool Ok, string Message)>> RestartFn = AudioRestart.Run;
    internal static Func<bool> PhoneOn = () => PhoneServer.Enabled;
    /// <summary>Отдать файл телефонам: null — отдан, иначе причина. Нужен броску файла на свёрнутую капсулу (CapsuleWindow).</summary>
    internal static Func<string, string> GiveFile = PanelFiles.Give;
    internal static Action<string> OpenUri = uri => Capsule.Open(uri);

    private const int MaxRings = 6, ScreensEvery = 5;

    // ================================================================== логика (проверяется в CapsuleCard.SelfTest)

    /// <summary>Подпись под кольцом заряда: «заряжается», «зарядите до игры» (низкий и не на зарядке) или ничего. Оценки «ещё ~N ч» служба заряда не даёт.</summary>
    internal static string ChargeCaption(DeviceCharge d)
    {
        if (d == null) return "";
        if (d.Charging == true) return L.T("заряжается");
        if (DeviceBattery.IsLow(d)) return L.T("зарядите до игры");
        return "";
    }

    /// <summary>Какие частоты показать сегментами: до четырёх самых высоких; текущая всегда есть (вытесняет самую низкую). По возрастанию.</summary>
    internal static List<int> RateChoices(IEnumerable<int> rates, int current)
    {
        var all = (rates ?? Array.Empty<int>()).Where(r => r > 0).Distinct().OrderBy(r => r).ToList();
        var pick = all.Count > 4 ? all.Skip(all.Count - 4).ToList() : all;
        if (current > 0 && !pick.Contains(current) && all.Contains(current))
        {
            if (pick.Count >= 4) pick.RemoveAt(0);
            pick.Add(current);
            pick.Sort();
        }
        return pick;
    }

    /// <summary>Строка HDR видна только у экрана, который его поддерживает (и чьё состояние читается).</summary>
    internal static bool HdrVisible(ScreenInfo s) => s != null && s.HdrKnown && s.HdrSupported;

    /// <summary>Яркость монитора с этим ключом или null — ползунка нет (монитор без DDC/CI или ещё не прочитан).</summary>
    internal static MonitorBrightness.Item BrightnessOf(IDictionary<string, MonitorBrightness.Item> items, string key) =>
        items != null && key != null && items.TryGetValue(key, out var i) ? i : null;

    /// <summary>
    /// Брошенные пути: файлы — телефонам через <see cref="GiveFile"/> (каждый), папки пропускаются с подписью. Возвращает имена
    /// отданных файлов и ошибки («имя: причина»).
    /// </summary>
    internal static (List<string> Sent, List<string> Errors) Dispatch(IEnumerable<string> paths)
    {
        var sent = new List<string>(); var errors = new List<string>();
        foreach (var p in paths ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            string name = Path.GetFileName(p.TrimEnd('\\', '/'));
            if (name == "") name = p;
            if (Directory.Exists(p)) { errors.Add(L.F("{0}: папки не передаются", name)); continue; }
            string e;
            try { e = GiveFile(p); } catch (Exception ex) { e = ex.Message; }
            if (e == null) sent.Add(name); else errors.Add(name + ": " + e);
        }
        return (sent, errors);
    }

    /// <summary>«Отправлено на телефон: имя» (один файл) или «…: файлов N»; ошибки — после точки с запятой.</summary>
    internal static string Summary(List<string> sent, List<string> errors)
    {
        string ok = sent.Count == 0 ? "" : sent.Count == 1 ? L.F("Отправлено на телефон: {0}", sent[0]) : L.F("Отправлено на телефон: файлов {0}", sent.Count);
        return ok + (ok != "" && errors.Count > 0 ? "; " : "") + string.Join("; ", errors);
    }

    // ================================================================== состояние
    private Look K;
    private PanelHost host;
    private CapsuleWindow w;
    private bool built;
    private int ticks, rateBusy, hdrBusy;
    private bool screensBusy;

    private Grid root;
    private ContentControl chargeHolder;
    private Border chargeTile, soundTile;
    private Grid columns;
    private string chargeSig = "";

    private StackPanel monList;
    private TextBlock nightState;
    private Border nightPill;
    private string screensSig = "";
    private List<ScreenInfo> lastScreens;

    // яркость: читается один раз за открытие вкладки (в фоне), дальше — кэш; значение ползунка пишется и в него
    private readonly Dictionary<string, MonitorBrightness.Item> bright = new();
    /// <summary>Когда последний раз двигали ползунок яркости: свежее чтение в это время не перерисовывает строки (ползунок не пропадает из-под мыши).</summary>
    private DateTime brightTouched = DateTime.MinValue;
    private readonly Dictionary<string, string> hdrNote = new();
    /// <summary>Выбранное значение HDR, пока Windows его применяет: показывается вместо прочитанного.</summary>
    private readonly Dictionary<string, bool> hdrHold = new();
    /// <summary>Через сколько перечитать HDR после переключения (дважды).</summary>
    internal static int HdrRecheckMs = 1500;

    // «Если пропал звук»
    private TextBlock soundStatus;
    private Button soundBtn;
    private int soundBusy;

    // ================================================================== сборка
    public FrameworkElement Build(PanelHost h, CapsuleWindow win)
    {
        host = h; w = win; K = win.Look;
        built = false; chargeSig = screensSig = ""; ticks = 0; rateBusy = 0; hdrBusy = 0; soundBusy = 0; screensBusy = false;
        lastScreens = null;
        lock (bright) { bright.Clear(); foreach (var i in CachedBrightness()) bright[i.Key] = i; }   // ползунок сразу, свежее значение — следом
        hdrNote.Clear(); hdrHold.Clear();

        // Две колонки в один ряд, вровень по верху: слева «Заряд» и под ним «Если пропал звук», справа (шире) «Мониторы».
        chargeHolder = new ContentControl { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        chargeTile = K.Section(L.T("Заряд"), chargeHolder);
        chargeTile.Visibility = Visibility.Collapsed;
        chargeTile.Margin = new Thickness(0, 0, 0, 12);
        soundTile = SoundTile();
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        left.Children.Add(chargeTile); left.Children.Add(soundTile);
        var mons = MonitorsTile(); mons.VerticalAlignment = VerticalAlignment.Top;

        columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6, GridUnitType.Star) });
        Grid.SetColumn(left, 0); Grid.SetColumn(mons, 2);
        columns.Children.Add(left); columns.Children.Add(mons);
        root = columns;

        built = true;
        RefreshCharge();
        try { ShowScreens(ScreensSource() ?? new List<ScreenInfo>()); } catch (Exception ex) { Log.Info("капсула: мониторы — " + ex.Message); ShowScreens(null); }
        LoadBrightness();
        return root;
    }

    /// <summary>Яркость читается в фоне (DDC/CI медленный); когда готова — строки мониторов перерисовываются с ползунками.</summary>
    private void LoadBrightness(int again = 1)
    {
        var d = monList.Dispatcher;
        var readStart = DateTime.UtcNow;
        Task.Run(() => { try { return BrightnessSource(); } catch (Exception ex) { Log.Info("капсула: яркость — " + ex.Message); return null; } })
            .ContinueWith(t => d.BeginInvoke(() =>
            {
                if (!built) return;
                if (!t.IsCompletedSuccessfully || t.Result == null || t.Result.Count == 0)
                {
                    // Монитор не ответил сразу (DDC/CI бывает занят) — ещё раз через 3 с, пока вкладка открыта.
                    if (again > 0) Task.Delay(3000).ContinueWith(_ => d.BeginInvoke(() => { if (built) LoadBrightness(again - 1); }));
                    return;
                }
                // Новое значение дописывается к известному, а не заменяет всё: монитор, который сейчас не ответил, ползунок не теряет.
                // Если ползунок двигали во время чтения или 2 с назад, прочитанное значение его не перебивает (чтение с молчащим
                // монитором длится дольше 2 с и могло начаться до движения); строки перерисовываются, только если что-то изменилось.
                bool touched = brightTouched >= readStart || DateTime.UtcNow - brightTouched < TimeSpan.FromSeconds(2), changed = false;
                lock (bright)
                    foreach (var i in t.Result)
                    {
                        if (bright.TryGetValue(i.Key, out var old) && (touched || old == i)) continue;
                        bright[i.Key] = i; changed = true;
                    }
                if (changed && lastScreens != null && rateBusy == 0 && hdrBusy == 0) ShowScreens(lastScreens);
            }));
    }

    private FrameworkElement Head(string title, out TextBlock right)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l = K.Label(title); l.Margin = new Thickness(0);
        right = K.Text("", 12.5, K.Ink3B);
        right.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(right, 1);
        g.Children.Add(l); g.Children.Add(right);
        return g;
    }

    // ================================================================== заряд
    private void RefreshCharge()
    {
        if (chargeHolder == null) return;
        var list = new List<DeviceCharge>();
        try { list = (ChargeSource() ?? Array.Empty<DeviceCharge>()).Where(d => d.Percent != null).Take(MaxRings).ToList(); } catch { }
        string sig = string.Join("|", list.Select(d => d.Name + ":" + d.Percent + ":" + d.Charging + ":" + d.Approx));
        if (sig == chargeSig) return;
        chargeSig = sig;
        if (list.Count == 0) { chargeHolder.Content = null; chargeTile.Visibility = Visibility.Collapsed; return; }
        // Кольца в ячейках одной ширины, по две в ряд (узкая колонка), группа по центру плитки.
        var g = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var d in list) g.Children.Add(ChargeCell(d, 112));
        chargeHolder.Content = g;
        chargeTile.Visibility = Visibility.Visible;
    }

    private FrameworkElement ChargeCell(DeviceCharge d, double nameMax)
    {
        bool low = DeviceBattery.IsLow(d);
        var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Width = nameMax, Margin = new Thickness(0, 2, 0, 8) };
        var ring = K.Ring(d.Percent.Value / 100.0, 64, low ? K.WarnB : K.GoodB, null, 16);
        ring.HorizontalAlignment = HorizontalAlignment.Center;
        col.Children.Add(ring);
        var name = K.Text(d.Name, 14, K.Ink1B, FontWeights.SemiBold);
        name.HorizontalAlignment = HorizontalAlignment.Center; name.ToolTip = d.Name; name.Margin = new Thickness(4, 10, 4, 0); name.MaxWidth = nameMax - 8;
        name.TextWrapping = TextWrapping.Wrap; name.TextAlignment = TextAlignment.Center; name.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; name.LineHeight = 19; name.MaxHeight = 38;   // две строки, третья — многоточие
        col.Children.Add(name);
        string cap = ChargeCaption(d);
        if (cap != "")
        {
            var c = K.Text(cap, 12.5, low ? K.WarnB : K.Ink3B);
            c.HorizontalAlignment = HorizontalAlignment.Center; c.Margin = new Thickness(4, 3, 4, 0);
            c.TextWrapping = TextWrapping.Wrap; c.TextTrimming = TextTrimming.None; c.TextAlignment = TextAlignment.Center;
            col.Children.Add(c);
        }
        return col;
    }

    // ================================================================== мониторы
    private Border MonitorsTile()
    {
        var col = new StackPanel();
        col.Children.Add(Head(L.T("Мониторы"), out _));
        monList = new StackPanel();
        col.Children.Add(monList);
        return K.Tile(col);
    }

    private static string ScreensSig(List<ScreenInfo> list) =>
        list == null ? "-" : string.Join("|", list.Select(s => s.Key + ":" + (double.IsNaN(s.Hz) ? "?" : Math.Round(s.Hz).ToString()) + ":" + string.Join(",", s.Rates) + ":" + (s.HdrKnown && s.HdrSupported ? (s.HdrOn ? "H1" : "H0") : "-")));

    private void ShowScreens(List<ScreenInfo> screens)
    {
        screensSig = ScreensSig(screens);
        lastScreens = screens;
        monList.Children.Clear();
        nightState = null; nightPill = null;
        if (screens == null)
        {
            monList.Children.Add(K.Text(L.T("Мониторы не прочитались."), 14, K.Ink2B));
            return;
        }
        foreach (var s in screens.Take(4)) monList.Children.Add(MonitorRow(s));

        var night = NightRow();
        monList.Children.Add(night);
        var back = K.Pill(L.T("Вернуть все экраны"), () => Task.Run(() => { try { BackFn(); } catch (Exception ex) { Log.Info("капсула: вернуть экраны — " + ex.Message); } }), false, 34, 13.5);
        back.HorizontalAlignment = HorizontalAlignment.Left; back.Margin = new Thickness(0, 4, 0, 0);
        monList.Children.Add(back);
    }

    private FrameworkElement MonitorRow(ScreenInfo s)
    {
        // Две строки: имя (15 полужирный) с разрешением справа, под ним сегменты частоты.
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = K.Text(s.Title, 15, K.Ink1B, FontWeights.SemiBold); title.ToolTip = s.Title;
        string res = s.Width > 0 ? $"{s.Width}×{s.Height}" : "";
        string subText = string.Join(" · ", new[] { s.Primary ? L.T("основной") : "", res }.Where(x => x != ""));
        var sub = K.Text(subText, 12.5, K.Ink3B);
        sub.Margin = new Thickness(10, 1, 0, 0);
        Grid.SetColumn(sub, 1);
        head.Children.Add(title); head.Children.Add(sub);
        box.Children.Add(head);

        int cur = double.IsNaN(s.Hz) ? 0 : (int)Math.Round(s.Hz);
        var choices = RateChoices(s.Rates, cur);
        if (choices.Count > 0)
        {
            var holder = new ContentControl { Focusable = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            Segments(holder, s, choices, cur, sub, subText);
            box.Children.Add(holder);
        }
        MonitorBrightness.Item bi; lock (bright) bi = BrightnessOf(bright, s.Key);
        if (bi != null) box.Children.Add(BrightnessLine(bi));
        if (HdrVisible(s)) box.Children.Add(HdrLine(s));
        return box;
    }

    /// <summary>Яркость: значок солнца, ползунок и число в процентах. Значение уходит в очередь записи (не чаще раза в ~150 мс, финальное — всегда).</summary>
    private FrameworkElement BrightnessLine(MonitorBrightness.Item it)
    {
        var g = new Grid { Height = 34, Margin = new Thickness(0, 6, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        var icon = K.Icon(Geom.Sun, 18, K.Ink2B);
        icon.HorizontalAlignment = HorizontalAlignment.Left; icon.VerticalAlignment = VerticalAlignment.Center; icon.Margin = new Thickness(2, 0, 0, 0);
        var num = K.Number(MonitorBrightness.ToPercent(it).ToString(L.Culture) + " %", 14);
        num.HorizontalAlignment = HorizontalAlignment.Right; num.VerticalAlignment = VerticalAlignment.Center; num.TextTrimming = TextTrimming.None;
        Grid.SetColumn(num, 2);
        string key = it.Key;
        var slider = K.Slider(MonitorBrightness.ToPercent(it), pct =>
        {
            int raw = MonitorBrightness.FromPercent(it, pct);
            brightTouched = DateTime.UtcNow;
            lock (bright) bright[key] = it with { Current = raw };
            BrightnessWrite(key, raw);
            num.Dispatcher.BeginInvoke(() => num.Text = pct.ToString(L.Culture) + " %");
        }, L.T("Яркость"));
        slider.VerticalAlignment = VerticalAlignment.Center; slider.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(slider, 1);
        g.Children.Add(icon); g.Children.Add(slider); g.Children.Add(num);
        return g;
    }

    /// <summary>HDR: подпись и переключатель (строка есть только у экрана, который его поддерживает). Ошибка — подписью под строкой.</summary>
    private FrameworkElement HdrLine(ScreenInfo s)
    {
        var col = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        var g = new Grid { Height = 34 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = K.Text("HDR", 14.5, K.Ink1B); name.VerticalAlignment = VerticalAlignment.Center; name.Margin = new Thickness(32, 0, 8, 0);
        string key = s.Key;
        var sw = K.Switch(hdrHold.TryGetValue(s.Key, out var held) ? held : s.HdrOn, on => ToggleHdr(key, on, g), "HDR");
        sw.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(sw, 1);
        g.Children.Add(name); g.Children.Add(sw);
        col.Children.Add(g);
        if (hdrNote.TryGetValue(key, out var note) && !string.IsNullOrEmpty(note))
        {
            var t = K.Text(note, 13, K.WarnB); t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; t.Margin = new Thickness(32, 0, 0, 2);
            col.Children.Add(t);
        }
        return col;
    }

    /// <summary>
    /// Переключить HDR в фоне. Windows применяет режим не мгновенно, поэтому выбранное значение держится на экране, а настоящее
    /// состояние перечитывается через ~1,5 с и ещё раз через 3 с — переключатель не отскакивает.
    /// </summary>
    private async void ToggleHdr(string key, bool on, UIElement line)
    {
        if (Interlocked.CompareExchange(ref hdrBusy, 1, 0) != 0) return;
        line.IsEnabled = false;
        hdrNote.Remove(key);
        try
        {
            (bool Ok, string Message) r;
            try { r = await Task.Run(() => HdrSetFn(key, on)); } catch (Exception ex) { Log.Info("капсула: HDR — " + ex.Message); r = (false, L.T("Не получилось переключить HDR")); }
            if (!built) return;
            if (!r.Ok)
            {
                hdrNote[key] = string.IsNullOrEmpty(r.Message) ? L.T("Не получилось переключить HDR") : r.Message;
                var back = await ReadScreensAsync();
                if (built) ShowScreens(back ?? lastScreens);
                return;
            }
            hdrHold[key] = on;
            if (lastScreens != null) ShowScreens(lastScreens);
            for (int i = 0; i < 2; i++)
            {
                await Task.Delay(HdrRecheckMs);
                if (!built) return;
                var now = await ReadScreensAsync();
                if (built && now != null) ShowScreens(now);
            }
        }
        catch (Exception ex) { Log.Error("капсула: HDR", ex); }      // async void: исключение после await иначе уронит программу
        finally
        {
            try
            {
                hdrHold.Remove(key);
                Interlocked.Exchange(ref hdrBusy, 0);
                if (built && lastScreens != null) ShowScreens(lastScreens);
            }
            catch (Exception ex) { Log.Error("капсула: HDR, перерисовка", ex); }
        }
    }

    private static Task<List<ScreenInfo>> ReadScreensAsync() => Task.Run(() => { try { return ScreensSource(); } catch { return null; } });

    // ================================================================== «Если пропал звук»
    private Border SoundTile()
    {
        var col = new StackPanel();
        col.Children.Add(K.Label(L.T("Если пропал звук")));
        var hint = K.Text(L.T("Перезапускает звуковую службу Windows. Звук пропадёт на пару секунд; в некоторых играх и браузерах его может понадобиться перезапустить."), 13.5, K.Ink2B);
        hint.TextWrapping = TextWrapping.Wrap; hint.TextTrimming = TextTrimming.None; hint.Margin = new Thickness(0, 0, 0, 12);
        col.Children.Add(hint);
        soundBtn = K.Pill(L.T("Перезапустить звук"), RestartSound, false, 34, 13.5);
        soundBtn.HorizontalAlignment = HorizontalAlignment.Left;
        col.Children.Add(soundBtn);
        soundStatus = K.Text("", 13, K.Ink2B);
        soundStatus.TextWrapping = TextWrapping.Wrap; soundStatus.TextTrimming = TextTrimming.None; soundStatus.Margin = new Thickness(2, 8, 0, 0);
        soundStatus.Visibility = Visibility.Collapsed;
        col.Children.Add(soundStatus);
        return K.Tile(col);
    }

    private void SetSoundLabel(string text) { if (soundBtn?.Content is Border { Child: TextBlock t }) t.Text = text; }

    private void RestartSound()
    {
        if (Interlocked.CompareExchange(ref soundBusy, 1, 0) != 0) return;
        SetSoundLabel(L.T("Перезапускаю…"));
        soundStatus.Visibility = Visibility.Collapsed;
        var d = soundBtn.Dispatcher;
        Task.Run(async () =>
        {
            (bool Ok, string Message) r;
            try { r = await RestartFn().ConfigureAwait(false); } catch (Exception ex) { Log.Info("капсула: перезапуск звука — " + ex.Message); r = (false, ex.Message); }
            d.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref soundBusy, 0);
                if (!built) return;
                SetSoundLabel(L.T("Перезапустить звук"));
                soundStatus.Text = r.Ok ? L.T("Готово") : (string.IsNullOrEmpty(r.Message) ? L.T("Не получилось") : r.Message);
                soundStatus.Foreground = r.Ok ? K.GoodB : K.WarnB;
                soundStatus.Visibility = Visibility.Visible;
            });
        });
    }

    /// <summary>Частоты сегментами: выбранная — светлая. Щелчок по другой меняет частоту в фоне (в потоке окна смена режима не идёт).</summary>
    private void Segments(ContentControl holder, ScreenInfo s, List<int> choices, int cur, TextBlock sub, string subText)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (int hz in choices)
        {
            bool on = hz == cur;
            var t = K.Number(hz.ToString(L.Culture), 14);
            t.Foreground = on ? K.BaseB : K.Ink2B; t.TextTrimming = TextTrimming.None;
            var face = new Border { Child = t, Height = 34, MinWidth = 48, CornerRadius = new CornerRadius(17), Padding = new Thickness(10, 0, 10, 0), Background = on ? K.Ink1B : Brushes.Transparent };
            t.HorizontalAlignment = HorizontalAlignment.Center;
            int target = hz;
            var b = K.Press(face, () =>
            {
                if (target == cur || Interlocked.CompareExchange(ref rateBusy, 1, 0) != 0) return;
                holder.IsEnabled = false;
                Task.Run(() => { try { return SetRateFn(s.Key, target); } catch (Exception ex) { Log.Info("капсула: частота экрана — " + ex.Message); return 0; } })
                    .ContinueWith(r => holder.Dispatcher.BeginInvoke(() =>
                    {
                        Interlocked.Exchange(ref rateBusy, 0);
                        int now = r.IsCompletedSuccessfully ? r.Result : 0;
                        holder.IsEnabled = true;
                        if (now > 0) { sub.Text = subText; sub.Foreground = K.Ink3B; Segments(holder, s, choices, now, sub, subText); screensSig = ""; }
                        else { sub.Text = L.T("Не получилось"); sub.Foreground = K.WarnB; }
                    }));
            }, L.F("{0} Гц", hz), face.Background, on ? K.Ink1B : K.TileB);
            row.Children.Add(b);
        }
        holder.Content = new Border { Child = row, CornerRadius = new CornerRadius(19), Padding = new Thickness(2), Background = K.TileHoverB };
    }

    /// <summary>«Ночной свет»: обычная строка (значок, подпись, справа пилюля «вкл/выкл»); щелчок по всей строке открывает Параметры. Подсветка — только при наведении.</summary>
    private FrameworkElement NightRow()
    {
        var g = new Grid { Height = 44 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = K.Icon(Geom.Moon, 18, K.Ink2B);
        icon.HorizontalAlignment = HorizontalAlignment.Left; icon.VerticalAlignment = VerticalAlignment.Center;
        var name = K.Text(L.T("Ночной свет"), 14.5, K.Ink1B); name.Margin = new Thickness(2, 0, 8, 0);
        Grid.SetColumn(name, 1);
        nightState = K.Text("", 13.5, K.Ink3B);
        nightPill = new Border
        {
            Child = nightState, Padding = new Thickness(14, 0, 14, 0), Height = 34, CornerRadius = new CornerRadius(17), VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1), BorderBrush = K.StrokeB, MinWidth = 60,
        };
        nightState.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(nightPill, 2);
        g.Children.Add(icon); g.Children.Add(name); g.Children.Add(nightPill);
        ShowNight();
        var face = new Border { Child = g, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 0, 8, 0), Background = Brushes.Transparent };
        var b = K.Press(face, () => { w?.CloseCard(); OpenUri("ms-settings:nightlight"); }, L.T("Ночной свет"), Brushes.Transparent, K.TileHoverB);
        b.ToolTip = null;       // подпись уже на строке — всплывающая её дублировала
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.Margin = new Thickness(0, 0, 0, 4);
        return b;
    }

    private void ShowNight()
    {
        if (nightState == null) return;
        bool? on = null;
        try { on = NightSource(); } catch { }
        nightState.Text = on == null ? "" : on.Value ? L.T("вкл") : L.T("выкл");
        nightState.Foreground = on == true ? K.GoodB : K.Ink3B;
        if (nightPill != null) { nightPill.BorderBrush = on == true ? K.GoodB : K.StrokeB; nightPill.Visibility = on == null ? Visibility.Collapsed : Visibility.Visible; }
    }

    // ================================================================== опрос
    public void Tick()
    {
        if (K == null || !built) return;
        RefreshCharge();
        ShowNight();
        if (++ticks % ScreensEvery != 0 || screensBusy || rateBusy != 0 || hdrBusy != 0) return;
        screensBusy = true;
        Task.Run(() => { try { return ScreensSource(); } catch { return null; } }).ContinueWith(t =>
        {
            var d = monList?.Dispatcher;
            if (d == null) { screensBusy = false; return; }
            d.BeginInvoke(() =>
            {
                screensBusy = false;
                if (!built || !t.IsCompletedSuccessfully || t.Result == null || rateBusy != 0 || hdrBusy != 0) return;
                try { if (ScreensSig(t.Result) != screensSig) ShowScreens(t.Result); } catch (Exception ex) { Log.Error("капсула: мониторы", ex); }
            });
        });
    }

    public void Closed() { built = false; }
}
