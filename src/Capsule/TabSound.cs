using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using PulsePC.Panels;
using PulsePC.Services;
using Geom = PulsePC.CapsuleCard.Geom;
using Shape = System.Windows.Shapes.Path;

namespace PulsePC;

/// <summary>
/// Вкладка «Звук» (по одобренному макету B): слева — куда идёт звук (устройства вывода чипами), в центре — общая громкость
/// и каждая программа (значок, имя со значком-эквалайзером «звучит / тихо», ползунок, число; молчавшие 5 с — приглушены и ниже звучащих), справа —
/// микрофон (вкл/выкл, уровень, «слушает: …» по реестру Windows, «Проверить звук»).
/// Опрос — раз в секунду, пока вкладка видна, в фоне (поток звука отвечает не мгновенно); числа и полоски обновляются на месте,
/// строки программ пересобираются только при смене состава или порядка, и не во время перетаскивания ползунка.
/// </summary>
internal sealed class TabSound : ICapsuleTab
{
    public string Id => "sound";

    // ── подменяется в проверках и снимках --sample: настоящий звук и реестр не читаются
    internal static Func<RemoteMixer.State> MixerSource = RemoteMixer.Read;
    internal static Func<string, double> PeakSource = ch => AudioWorker.PeakNow(ch);
    internal static Func<IEnumerable<(string Name, long Stop)>> ListeningSource = ReadListening;
    internal static Func<string> HotkeySource = () => AudioDevices.ActiveHotkey is { IsEmpty: false } h ? h.Text : "";
    internal static Func<string, byte[]> IconSource = process => RemoteIcons.Png(RemoteMixer.ExeOf(process));
    internal static Action<string> OpenUri = uri => Capsule.Open(uri);
    /// <summary>Подставные данные: поток звука не запускается.</summary>
    internal static bool Sample;

    /// <summary>«Сейчас» (подменяется в проверках).</summary>
    internal static Func<DateTime> Now = () => DateTime.Now;

    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(5), LoudAfter = TimeSpan.FromSeconds(1), HoldFor = TimeSpan.FromSeconds(2), Rebuild = TimeSpan.FromSeconds(3);
    private const double Threshold = 0.003;

    /// <summary>
    /// Звучит или тихо, с гистерезисом: тихой программа становится после 5 с без звука, звучащей — после 1 с непрерывного звука
    /// (в первом замере звук сразу считается звучащим). Мигание звука порядок строк не меняет.
    /// </summary>
    internal sealed class Activity
    {
        public bool Loud;
        private bool seen, soundBefore;
        private DateTime lastSound, soundSince;

        public void Feed(double peak, DateTime now)
        {
            bool sound = peak > Threshold;
            if (!seen) { seen = true; Loud = sound; if (sound) lastSound = soundSince = now; soundBefore = sound; return; }
            if (sound)
            {
                if (!soundBefore) soundSince = now;
                lastSound = now;
                if (!Loud && now - soundSince >= LoudAfter) Loud = true;
            }
            else if (Loud && now - lastSound >= Quiet) Loud = false;
            soundBefore = sound;
        }
    }

    /// <summary>Пауза после своего действия: ~2 с опрос не трогает то, что только что изменил пользователь.</summary>
    internal sealed class Hold
    {
        private DateTime until;
        public void Touch(DateTime now) => until = now + HoldFor;
        public bool Active(DateTime now) => now < until;
    }

    private sealed record Snap(RemoteMixer.State Mix, Dictionary<string, double> Peaks, double MasterPeak, List<string> Listening);

    private sealed class Row
    {
        public string Key; public int Volume; public readonly Hold Hold = new(); public Border Eq; public TextBlock Num; public FrameworkElement Box;
    }

    private Look K;
    private CapsuleWindow w;
    private bool busy, built;
    private readonly Dictionary<string, Activity> act = new();
    private readonly Hold masterHold = new(), micHold = new();
    private DateTime lastRebuild;
    private string groupSig = "";
    private readonly Dictionary<string, Row> rows = new();
    private StackPanel appList, outList;
    private string outSig = "";
    private Border masterEq;
    private Border micFill;
    private TextBlock masterNum, micState, listenText;
    private FrameworkElement masterBox, listenBox;
    private int masterVol;
    private Grid columns;
    private FrameworkElement micTile, outTile;
    private string micName = "";
    private bool micOn;
    private ContentControl micSwitchHolder;
    private TextBlock empty;

    // ================================================================== логика (проверяется в CapsuleCard.SelfTest)

    /// <summary>Порядок программ: сначала звучащие, ниже тихие; внутри каждой группы — по громкости, затем по имени.</summary>
    internal static List<RemoteMixer.Channel> Order(IEnumerable<RemoteMixer.Channel> apps, Func<string, bool> loud) =>
        apps.OrderByDescending(a => loud(a.Key)).ThenByDescending(a => a.Volume)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Имя программы из ключа реестра: «C:#Users#x#Discord.exe» → «Discord» (в ключах «\» заменён на «#»); пакетная — «Microsoft.WindowsCamera_8we…» → «WindowsCamera».</summary>
    internal static string ListeningName(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "";
        string s = key.Replace('#', '\\').TrimEnd('\\');
        bool path = s.Contains('\\') || s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        if (path)
        {
            s = Path.GetFileName(s);
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
            return s;
        }
        int us = s.IndexOf('_');
        if (us > 0) s = s[..us];
        int dot = s.LastIndexOf('.');
        return dot >= 0 && dot < s.Length - 1 ? s[(dot + 1)..] : s;
    }

    /// <summary>Кто сейчас слушает микрофон: записи с «остановкой» 0 (ещё не остановлено), имена без повторов.</summary>
    internal static List<string> ParseListening(IEnumerable<(string Name, long Stop)> items) =>
        items.Where(i => i.Stop == 0).Select(i => ListeningName(i.Name)).Where(n => n != "")
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private const string ConsentKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    /// <summary>Только чтение реестра: обычные программы (NonPackaged) и пакетные (прямо под microphone).</summary>
    private static IEnumerable<(string Name, long Stop)> ReadListening()
    {
        var list = new List<(string, long)>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(ConsentKey);
            if (root == null) return list;
            void Scan(RegistryKey parent, bool skipNon)
            {
                foreach (var name in parent.GetSubKeyNames())
                {
                    if (skipNon && name == "NonPackaged") continue;
                    using var k = parent.OpenSubKey(name);
                    if (k?.GetValue("LastUsedTimeStop") is long stop) list.Add((name, stop));
                }
            }
            Scan(root, true);
            using var non = root.OpenSubKey("NonPackaged");
            if (non != null) Scan(non, false);
        }
        catch (Exception ex) { Log.Info("капсула: кто слушает микрофон — " + ex.Message); }
        return list;
    }

    // ================================================================== сборка
    public FrameworkElement Build(PanelHost host, CapsuleWindow win)
    {
        w = win; K = win.Look;
        rows.Clear(); act.Clear(); outSig = ""; groupSig = ""; lastRebuild = DateTime.MinValue; built = false; busy = false;
        // Вкладка одна на всю программу, а Build — при каждом открытии карточки: всё, что держит прежнее дерево, забываем (иначе колонки второго открытия не соберутся).
        masterBox = listenBox = micTile = outTile = null; appList = outList = null; empty = null;
        masterEq = null; micFill = null; masterNum = micState = listenText = null; micSwitchHolder = null; micName = ""; micOn = false; masterVol = 0;
        masterHold.Touch(DateTime.MinValue); micHold.Touch(DateTime.MinValue);
        if (!Sample) CardParts.StartAudio();

        columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        Snap s = null;
        try { s = Read(); } catch (Exception ex) { Log.Info("капсула: звук — " + ex.Message); }
        if (s == null) return K.Tile(K.Text(L.T("Звук сейчас недоступен."), 13, K.Ink2B));
        Fill(s);
        return columns;
    }

    private Snap Read()
    {
        var mix = MixerSource();
        var peaks = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in mix.Apps) peaks[a.Key] = Math.Clamp(PeakSource("app:" + a.Key), 0, 1);
        double master = mix.Outputs.Count > 0 ? Math.Clamp(PeakSource("out"), 0, 1) : 0;
        return new Snap(mix, peaks, master, ParseListeningSafe());
    }

    private static List<string> ParseListeningSafe()
    {
        try { return ParseListening(ListeningSource()); } catch { return new List<string>(); }
    }

    private bool Loud(string key) => act.TryGetValue(key, out var a) && a.Loud;

    private void Fill(Snap s)
    {
        built = true;
        var m = s.Mix;
        var now = Now();
        foreach (var a in m.Apps)
        {
            if (!act.TryGetValue(a.Key, out var ac)) act[a.Key] = ac = new Activity();
            ac.Feed(s.Peaks.TryGetValue(a.Key, out var p) ? p : 0, now);
        }

        // Куда идёт звук
        string osig = string.Join("|", m.Outputs.Select(o => o.Id + (o.Default ? "*" : "")));
        if (osig != outSig)
        {
            outSig = osig;
            if (outTile != null) columns.Children.Remove(outTile);
            outTile = m.Outputs.Count == 0 ? null : OutputsTile(m);
            if (outTile != null) { Grid.SetColumn(outTile, 0); columns.Children.Add(outTile); }
        }

        // Громкость
        if (masterBox == null)
        {
            var center = CenterTile(m);
            Grid.SetColumn(center, 2); columns.Children.Add(center);
        }
        var ordered = Order(m.Apps, Loud).Take(8).ToList();
        bool drag = System.Windows.Input.Mouse.Captured != null;
        // Строки пересобираются при смене состава или группы «звучит/тихо» и не чаще раза в 3 с; чужое изменение громкости — тоже,
        // но не у строки, которую только что трогали (во время перетаскивания и ~2 с после).
        string gsig = string.Join("|", ordered.Select(x => x.Key + (Loud(x.Key) ? "+" : "-")).OrderBy(x => x, StringComparer.Ordinal));
        bool volumeMoved = ordered.Any(x => rows.TryGetValue(x.Key, out var r) && Math.Abs(r.Volume - x.Volume) >= 2 && !r.Hold.Active(now));
        bool first = rows.Count == 0 && appList.Children.Count == 0;
        bool changed = gsig != groupSig || volumeMoved;
        if (first || changed && !drag && now - lastRebuild >= Rebuild)
        {
            BuildApps(ordered);
            groupSig = gsig; lastRebuild = now;
        }
        if (empty != null) empty.Visibility = m.Apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var a in ordered)
        {
            if (!rows.TryGetValue(a.Key, out var r)) continue;
            double peak = s.Peaks.TryGetValue(a.Key, out var pk) ? pk : 0;
            SetEq(r.Eq, peak, Loud(a.Key));
            r.Box.Opacity = Loud(a.Key) ? 1 : 0.5;
        }
        if (!drag && !masterHold.Active(now) && masterNum != null) { masterVol = m.Master; masterNum.Text = m.Master.ToString(); }
        if (masterEq != null) SetEq(masterEq, s.MasterPeak, s.MasterPeak > Threshold);

        // Микрофон
        bool hasMic = !string.IsNullOrEmpty(m.Mic);
        if (hasMic && (micTile == null || micName != m.Mic))
        {
            if (micTile != null) columns.Children.Remove(micTile);
            micName = m.Mic; micOn = m.MicOn;
            micTile = MicTile(m);
            Grid.SetColumn(micTile, 4); columns.Children.Add(micTile);
        }
        else if (hasMic && micOn != m.MicOn && !micHold.Active(now))
        {
            micOn = m.MicOn;      // изменили не здесь: переключатель и подпись обновляются на месте, плитка не пересобирается
            micSwitchHolder.Content = MicSwitch(m.MicOn);
            micState.Text = m.MicOn ? L.T("Включён") : L.T("Выключен");
        }
        else if (!hasMic && micTile != null) { columns.Children.Remove(micTile); micTile = null; micName = ""; }
        if (micFill != null) micFill.Width = Math.Max(0, 230 * (m.MicOn ? m.MicLevel : 0));
        if (listenText != null)
        {
            listenBox.Visibility = s.Listening.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            listenText.Text = L.F("Слушает: {0}", string.Join(", ", s.Listening));
        }
    }


    private FrameworkElement OutputsTile(RemoteMixer.State m)
    {
        outList = new StackPanel();
        foreach (var o in m.Outputs.Take(6)) outList.Children.Add(Chip(o));
        var col = new StackPanel();
        col.Children.Add(outList);
        string hk = "";
        try { hk = HotkeySource() ?? ""; } catch { }
        if (hk != "")
        {
            var t = K.Text(L.F("{0} — переключить", hk), 11.5, K.Ink3B);
            t.Margin = new Thickness(4, 10, 0, 0);
            col.Children.Add(t);
        }
        return K.Section(L.T("Куда идёт звук"), col);
    }

    private FrameworkElement Chip(RemoteMixer.Output o)
    {
        var text = K.Text(o.Name, 13, o.Default ? K.Ink1B : K.Ink2B, o.Default ? FontWeights.SemiBold : FontWeights.Normal);
        var face = new Border
        {
            Child = text, Height = 38, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 0, 6),
            Background = o.Default ? K.AccentSoftB : K.TileB, BorderThickness = new Thickness(1), BorderBrush = o.Default ? K.AccentB : Brushes.Transparent,
        };
        Button b = null;
        b = K.Press(face, () =>
        {
            if (o.Default) return;
            Task.Run(() => RemoteMixer.Set("output", o.Id, 0, true)).ContinueWith(t => b.Dispatcher.BeginInvoke(() =>
            {
                string err = t.IsCompletedSuccessfully ? t.Result : t.Exception?.Message;
                if (err != null) { b.ToolTip = err; return; }
                foreach (var c in outList.Children.OfType<Button>()) if (c.Content is Border f) { f.Background = K.TileB; f.BorderBrush = Brushes.Transparent; if (f.Child is TextBlock tb) { tb.Foreground = K.Ink2B; tb.FontWeight = FontWeights.Normal; } }
                face.Background = K.AccentSoftB; face.BorderBrush = K.AccentB; text.Foreground = K.Ink1B; text.FontWeight = FontWeights.SemiBold;
            }));
        }, o.Name, face.Background, K.TileHoverB);
        b.ToolTip = o.Name;
        return b;
    }

    private FrameworkElement CenterTile(RemoteMixer.State m)
    {
        var col = new StackPanel();
        masterNum = Num(m.Master);
        masterEq = Eq();
        SetEq(masterEq, 0, false);
        masterVol = m.Master;
        masterBox = RowLine(IconBox(Geom.Volume), L.T("Общая громкость"), K.Slider(m.Master, v => { masterHold.Touch(Now()); masterVol = v; RemoteMixer.Set("master", "", v, true); masterNum.Dispatcher.BeginInvoke(() => masterNum.Text = v.ToString()); }, L.T("Общая громкость")), masterNum, masterEq, true);
        col.Children.Add(masterBox);
        var sep = new Border { Height = 1, Background = K.StrokeB, Margin = new Thickness(0, 6, 0, 8) };
        col.Children.Add(sep);
        appList = new StackPanel();
        col.Children.Add(appList);
        empty = K.Text(L.T("Сейчас ничего не звучит."), 13, K.Ink3B);
        empty.Margin = new Thickness(2, 4, 0, 0);
        col.Children.Add(empty);
        return K.Section(L.T("Громкость"), col);
    }

    private void BuildApps(List<RemoteMixer.Channel> ordered)
    {
        appList.Children.Clear(); rows.Clear();
        foreach (var a in ordered)
        {
            var row = new Row { Key = a.Key, Volume = a.Volume };
            row.Num = Num(a.Volume);
            row.Eq = Eq();
            SetEq(row.Eq, 0, Loud(a.Key));
            var slider = K.Slider(a.Volume, v => { row.Hold.Touch(Now()); row.Volume = v; RemoteMixer.Set("app", a.Key, v, true); row.Num.Dispatcher.BeginInvoke(() => row.Num.Text = v.ToString()); }, a.Name);
            row.Box = RowLine(AppIcon(a), a.Name, slider, row.Num, row.Eq, false);
            row.Box.Opacity = Loud(a.Key) ? 1 : 0.5;
            rows[a.Key] = row;
            appList.Children.Add(row.Box);
        }
    }

    private static readonly double[] BarK = { 0.7, 1.0, 0.8 };

    /// <summary>Значок «эквалайзер» (три палочки), высота которых следует уровню звука; обновляется на месте через <see cref="SetEq"/>.</summary>
    private Border Eq()
    {
        var p = new Shape
        {
            Width = 14, Height = 14, Stretch = Stretch.None, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Data = Geometry.Parse(Geom.Equalizer),
        };
        return new Border { Child = p, Width = 22, Height = 26, Margin = new Thickness(4, 0, 0, 0), Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>Палочки значка: звучит — акцентные и по уровню, тихо — серые и низкие. Подсказка — «Сейчас звучит» / «Тихо».</summary>
    private void SetEq(Border e, double peak, bool loud)
    {
        if (e?.Child is not Shape p) return;
        p.Data = EqData(loud ? peak : 0);
        p.Stroke = loud ? K.AccentB : K.Ink3B;
        e.ToolTip = loud ? L.T("Сейчас звучит") : L.T("Тихо");
    }

    /// <summary>Геометрия трёх палочек в квадрате 14×14 для уровня 0…1 (корень — тихие звуки тоже заметны); минимум — короткие чёрточки.</summary>
    internal static Geometry EqData(double level)
    {
        double l = Math.Sqrt(Math.Clamp(level, 0, 1));
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 3; i++)
        {
            double h = Math.Round(Math.Max(2, 2 + 10 * l * BarK[i]), 1);
            sb.Append(System.FormattableString.Invariant($"M{1.5 + i * 5.5:0.0},13 V{13 - h:0.0} "));
        }
        var g = Geometry.Parse(sb.ToString());
        g.Freeze();
        return g;
    }

    private TextBlock Num(int v)
    {
        var t = K.Number(v.ToString(), 12.5);
        t.Width = 28; t.TextAlignment = TextAlignment.Right; t.Foreground = K.Ink2B;
        return t;
    }

    /// <summary>Строка: значок · имя и значок уровня звука | ползунок | число.</summary>
    private FrameworkElement RowLine(FrameworkElement icon, string name, FrameworkElement slider, FrameworkElement num, FrameworkElement eq, bool master)
    {
        var g = new Grid { Height = master ? 40 : 38, Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = K.Text(name, 13, master ? K.Ink1B : K.Ink2B, master ? FontWeights.SemiBold : FontWeights.Normal);
        label.Margin = new Thickness(8, 0, 0, 0); label.ToolTip = name; label.MaxWidth = 112;
        var who = CardParts.Row();
        who.Children.Add(label); who.Children.Add(eq);
        who.Margin = new Thickness(0, 0, 8, 0);
        slider.Margin = new Thickness(0, 0, 8, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(who, 1); Grid.SetColumn(slider, 2); Grid.SetColumn(num, 3);
        slider.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(icon); g.Children.Add(who); g.Children.Add(slider); g.Children.Add(num);
        return g;
    }

    private FrameworkElement IconBox(string geom) =>
        new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(8), Background = K.TileHoverB, Child = K.Icon(geom, 14, K.Ink2B) };

    /// <summary>Значок программы (в фоне, из файла); пока нет — первая буква.</summary>
    private FrameworkElement AppIcon(RemoteMixer.Channel a)
    {
        var box = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(8), Background = K.TileHoverB };
        string initial = string.IsNullOrEmpty(a.Name) ? "?" : a.Name[..1].ToUpper(L.Culture);
        var letter = K.Text(initial, 12.5, K.Ink2B, FontWeights.SemiBold);
        letter.HorizontalAlignment = HorizontalAlignment.Center;
        box.Child = letter;
        string proc = a.Icon != null && a.Icon.StartsWith("p:", StringComparison.Ordinal) ? a.Icon[2..] : null;
        if (proc != null)
            Task.Run(() => IconSource(proc)).ContinueWith(t => box.Dispatcher.BeginInvoke(() =>
            {
                var pic = t.IsCompletedSuccessfully ? CapsuleWindow.Picture(t.Result, 64) : null;
                if (pic != null) box.Child = new Image { Source = pic, Width = 18, Height = 18 };
            }));
        return box;
    }

    private FrameworkElement MicSwitch(bool on)
    {
        var sw = K.Switch(on, v => { micHold.Touch(Now()); micOn = v; Task.Run(() => RemoteMixer.Set("mic", "", 0, v)); micState.Text = v ? L.T("Включён") : L.T("Выключен"); }, L.T("Микрофон"));
        sw.LayoutTransform = new ScaleTransform(1.5, 1.5);
        return sw;
    }

    private FrameworkElement MicTile(RemoteMixer.State m)
    {
        var col = new StackPanel();
        var name = K.Text(m.Mic, 13.5, K.Ink1B, FontWeights.SemiBold); name.ToolTip = m.Mic;
        col.Children.Add(name);

        micSwitchHolder = new ContentControl { Focusable = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 6), Content = MicSwitch(m.MicOn) };
        col.Children.Add(micSwitchHolder);
        micState = K.Text(m.MicOn ? L.T("Включён") : L.T("Выключен"), 12, K.Ink3B);
        col.Children.Add(micState);

        micFill = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = K.GoodB, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        var track = new Grid { Width = 230, Height = 6, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) };
        track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = K.TrackB });
        track.Children.Add(micFill);
        col.Children.Add(track);

        listenText = K.Text("", 12.5, K.Ink2B);
        listenText.TextWrapping = TextWrapping.Wrap; listenText.TextTrimming = TextTrimming.None;
        var dot = K.Dot(K.GoodB, 7); dot.Margin = new Thickness(0, 0, 8, 0);
        var line = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(dot, Dock.Left);
        dot.VerticalAlignment = VerticalAlignment.Top; dot.Margin = new Thickness(0, 5, 8, 0);
        line.Children.Add(dot); line.Children.Add(listenText);
        listenBox = line; line.Visibility = Visibility.Collapsed;
        col.Children.Add(line);

        var test = K.Pill(L.T("Проверить звук"), () => { w?.CloseCard(); OpenUri("ms-settings:sound"); }, false, 34);
        test.HorizontalAlignment = HorizontalAlignment.Left; test.Margin = new Thickness(0, 18, 0, 0);
        col.Children.Add(test);
        return K.Section(L.T("Микрофон"), col);
    }

    // ================================================================== опрос
    public void Tick()
    {
        if (K == null || !built || busy) return;
        busy = true;
        Task.Run(Read).ContinueWith(t =>
        {
            var d = columns?.Dispatcher;
            if (d == null) { busy = false; return; }
            d.BeginInvoke(() =>
            {
                busy = false;
                if (!t.IsCompletedSuccessfully || columns == null) return;
                try { Fill(t.Result); } catch (Exception ex) { Log.Error("капсула: звук", ex); }
            });
        });
    }
}
