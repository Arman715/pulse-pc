using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Питание»: текущая схема, когда включать максимальную (только в игре / всегда / не менять), список схем на ПК.
/// Единственное место программы, где меняется схема питания (прежний переключатель «Оптимизации» перенесён сюда).
/// Вид: вердикт с пилюлей, плитки режимов с графиком «вне игры / в игре», цепочка схем при запуске игры, схемы плитками.
/// </summary>
public partial class PowerPanel : UserControl, ISystemPanel
{
    private PanelHost host;
    private PowerState state;
    private bool switching;

    /// <summary>Плитка схемы: название, чем отличается, пометка и «насколько держит частоту» (1–4).</summary>
    public sealed class SchemeVm
    {
        public string DisplayName { get; init; } = "";
        public string Hint { get; init; } = "";
        public string Mark { get; init; } = "";
        public bool Active { get; init; }
        public int Level { get; init; }
        public Visibility MarkVisibility => string.IsNullOrEmpty(Mark) ? Visibility.Collapsed : Visibility.Visible;
    }

    private const string HighPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    private const string SaverGuid = "a1841308-3541-4fab-bc81-f71556f20b4a";

    public PowerPanel()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Layout();
    }

    public void Attach(PanelHost h)
    {
        host = h;
        SetModesEnabled(false);      // до первого чтения состояния
        AdminNote.Visibility = h.Admin ? Visibility.Collapsed : Visibility.Visible;
        // Схему сменила сама программа (началась или закончилась игра) — показать это сразу.
        PowerAuto.Changed += Refresh;
    }

    public void Shown() => Refresh();

    /// <summary>Чтение состояния (в фоновом потоке). Вынесено, чтобы вид раздела можно было проверить на разных состояниях.</summary>
    protected virtual PowerState Load(AppSettings settings) => PowerAuto.Read(settings);

    private void Refresh()
    {
        if (host == null) return;
        var settings = host.Settings;
        Task.Run(() =>
        {
            PowerState st = null;
            try { st = Load(settings); } catch { }
            host.Ui(() => Show(st));
        });
    }

    // ------------------------------------------------------------------ раскладка

    /// <summary>Широко — три плитки режимов в ряд, две карточки рядом, четыре схемы в ряд; узко — колонки складываются.</summary>
    private void Layout()
    {
        double w = Root.ActualWidth > 0 ? Root.ActualWidth : ActualWidth;
        if (w <= 0) return;
        GV.Cols(ModeGrid, w >= 820 ? 3 : 1, 10);
        GV.Two(LeadGrid, FlowCard, LastCard, w >= 760, 16);
        if (GV.Find<UniformGrid>(SchemeList) is { } g) g.Columns = w >= 900 ? 4 : w >= 480 ? 2 : 1;
    }

    // ------------------------------------------------------------------ показ

    private void Show(PowerState st)
    {
        state = st;
        if (st == null || st.Active == null)
        {
            State.Text = L.T("Не удалось прочитать схему питания.");
            Pill.Visibility = Visibility.Collapsed;
            OnGame.Text = "—";
            Flow.Visibility = Visibility.Collapsed;
            SchemeList.ItemsSource = null;
            SchemesEmpty.Visibility = Visibility.Visible;
            Offer.Visibility = Visibility.Collapsed;
            SetModesEnabled(false);
            return;
        }

        string active = st.Active.Name;
        bool always = st.Mode == PowerAuto.ModeAlways;
        bool held = st.InGame && st.BeforeName != "";       // идёт игра, схему сменила программа
        State.Text = held ? L.F("Идёт игра: включена «{0}».", active)
            : st.Enabled && !st.Active.IsMax ? L.F("Сейчас «{0}». В игре включится «{1}».", active, st.MaxName)
            : always && !st.Active.IsMax ? L.F("Сейчас «{0}», хотя выбрана «всегда максимальная».", active)
            : L.F("Сейчас включена схема «{0}».", active);

        // Режим включён, игра не идёт, а стоит быстрая схема: вне игр от неё только нагрев и шум.
        bool offer = st.Enabled && !st.InGame && st.ActiveIsFast && st.HasBalanced;

        // Пилюля: что сейчас происходит со схемой, одним словом.
        (Pill.Text, Pill.Kind) = held ? (GameHooks.Game.Length > 0 ? L.F("идёт игра · {0}", GameHooks.Game) : L.T("идёт игра"), PkKind.Accent)
            : offer ? (L.T("вне игры — полная скорость"), PkKind.Warn)
            : always && !st.Active.IsMax ? (L.T("схема сброшена"), PkKind.Warn)
            : always ? (L.T("всегда максимальная"), PkKind.Good)
            : st.Mode == PowerAuto.ModeGame ? (L.T("только в игре"), PkKind.Good)
            : (L.T("программа схему не трогает"), PkKind.Neutral);
        Pill.Visibility = Visibility.Visible;

        ModeGame.IsChecked = st.Mode == PowerAuto.ModeGame;
        ModeAlways.IsChecked = always;
        ModeOff.IsChecked = st.Mode == PowerAuto.ModeOff;
        SetModesEnabled(host.Admin && !switching);
        ModeHead.Note = st.Mode == PowerAuto.ModeGame ? L.T("только в игре") : always ? L.T("всегда") : L.T("не менять");

        // Названия схем даёт Windows на своём языке, поэтому в текстах они стоят только в именительном падеже.
        OnGame.Text = always ? (st.Active.IsMax ? L.F("Ничего не изменится: «{0}» включена всегда.", active) : L.F("Схема сменится на «{0}» и останется после игры.", st.MaxName))
            : !st.Enabled ? L.F("Ничего не изменится: останется «{0}».", active)
            : held ? L.F("Игра уже идёт. Когда вы её закроете, вернётся схема «{0}».", st.BeforeName)
            : st.Active.IsMax ? L.F("Схема не изменится: «{0}» уже включена. После игры она и останется.", active)
            : L.F("Схема сменится: «{0}» → «{1}». Когда игра закроется, вернётся «{0}».", active, st.MaxName);
        ShowFlow(st, active, always, held);

        if (st.Last == null) { LastText.Text = L.T("Ещё не было."); LastWhen.Text = ""; }
        else { LastText.Text = st.LastText; LastWhen.Text = When(st.Last.Value); }

        Offer.Visibility = offer ? Visibility.Visible : Visibility.Collapsed;
        if (offer)
        {
            Offer.Text = L.F("Сейчас игра не идёт, а включена схема «{0}»: процессор держит полную частоту без нагрузки, поэтому сильнее греется и шумит. Со схемой «{1}» вне игр станет тише и прохладнее, а в игре программа сама включит полную скорость.", active, st.BalancedName);
            BtnBalanced.Content = L.F("Включить схему «{0}»", st.BalancedName);
        }
        BtnBalanced.IsEnabled = host.Admin;

        SchemeList.ItemsSource = st.Schemes.Select(s => new SchemeVm
        {
            DisplayName = s.DisplayName, Hint = s.Hint, Mark = s.Mark, Active = s.Active,
            Level = s.IsMax ? 4 : Same(s.Guid, HighPerfGuid) ? 3 : Same(s.Guid, SaverGuid) ? 1 : 2,
        }).ToList();
        SchemesEmpty.Visibility = st.Schemes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SchemesHead.Note = st.Schemes.Count > 0 ? Fmt.Plural(st.Schemes.Count, "схема", "схемы", "схем") : "";

        // Ноутбук: от батареи полная скорость быстро сажает заряд.
        var bat = FakeBattery() ?? st.Battery;
        // «Не повышаем» — только когда схема и правда не повышена; стоит быстрая — прежнее предупреждение о заряде.
        string battery = BatteryInfo.Advice(bat, st.ActiveIsFast || st.Mode != PowerAuto.ModeOff, held: st.Mode != PowerAuto.ModeOff && !st.ActiveIsFast);
        BatteryNote.Visibility = battery == "" ? Visibility.Collapsed : Visibility.Visible;
        BatteryNote.Text = battery;
        BatteryNote.Kind = bat.OnBattery ? PkKind.Warn : PkKind.Neutral;
        Layout();
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Цепочка «сейчас → в игре → после игры»; если схема не меняется — одно звено.</summary>
    private void ShowFlow(PowerState st, string active, bool always, bool held)
    {
        Flow.Visibility = Visibility.Visible;
        string a, b, c, capA, capB, capC;
        if (held) { capA = L.T("до игры"); a = st.BeforeName; capB = L.T("сейчас · в игре"); b = active; capC = L.T("после игры"); c = st.BeforeName; }
        else if (st.Enabled && !st.Active.IsMax && !always) { capA = L.T("сейчас"); a = active; capB = L.T("в игре"); b = st.MaxName; capC = L.T("после игры"); c = active; }
        else if (always && !st.Active.IsMax) { capA = L.T("сейчас"); a = active; capB = L.T("в игре"); b = st.MaxName; capC = L.T("после игры"); c = st.MaxName; }
        else
        {
            // Схема не меняется: одно звено.
            FlowCapB.Text = L.T("сейчас и в игре · без изменений");
            FlowNameB.Text = L.Data(active);
            Paint(st.Active.IsMax);
            FlowA.Visibility = FlowC.Visibility = FlowArrow1.Visibility = FlowArrow2.Visibility = Visibility.Collapsed;
            Grid.SetColumn(FlowB, 0); Grid.SetColumnSpan(FlowB, 5);
            FlowB.MaxWidth = 340; FlowB.HorizontalAlignment = HorizontalAlignment.Left;
            return;
        }
        FlowA.Visibility = FlowC.Visibility = FlowArrow1.Visibility = FlowArrow2.Visibility = Visibility.Visible;
        Grid.SetColumn(FlowB, 2); Grid.SetColumnSpan(FlowB, 1);
        FlowB.MaxWidth = double.PositiveInfinity; FlowB.HorizontalAlignment = HorizontalAlignment.Stretch;
        FlowCapA.Text = capA; FlowNameA.Text = L.Data(a);
        FlowCapB.Text = capB; FlowNameB.Text = L.Data(b);
        FlowCapC.Text = capC; FlowNameC.Text = L.Data(c);
        Paint(true);

        void Paint(bool accent)
        {
            FlowCapB.SetResourceReference(TextBlock.ForegroundProperty, accent ? "Accent" : "Ink3");
            FlowNameB.SetResourceReference(TextBlock.ForegroundProperty, accent ? "Accent" : "Ink1");
            FlowNodeB.SetResourceReference(Border.BorderBrushProperty, accent ? "Accent" : "Line");
        }
    }

    /// <summary>Для снимков раздела при проверке на настольном ПК: PULSEPC_FAKE_BATTERY=«1|1|42» (батарея есть|от батареи|заряд).</summary>
    private static BatteryInfo? FakeBattery()
    {
        var p = (Environment.GetEnvironmentVariable("PULSEPC_FAKE_BATTERY") ?? "").Split('|');
        if (p.Length < 3) return null;
        return new BatteryInfo { HasBattery = p[0] == "1", OnBattery = p[1] == "1", Percent = int.TryParse(p[2], out int v) ? v : -1 };
    }

    private void SetModesEnabled(bool on) => ModeGame.IsEnabled = ModeAlways.IsEnabled = ModeOff.IsEnabled = on;

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (host == null || !host.Admin || switching) return;
        string mode = sender == ModeAlways ? PowerAuto.ModeAlways : sender == ModeGame ? PowerAuto.ModeGame : PowerAuto.ModeOff;
        if (state != null && state.Mode == mode) return;
        switching = true;
        SetModesEnabled(false);
        host.BeginBusy();
        Task.Run(() =>
        {
            string message;
            try { message = PowerAuto.SetMode(host, mode); }
            catch (Exception ex) { message = L.F("Не удалось сменить режим: {0}", ex.Message); }
            host.Ui(() =>
            {
                host.EndBusy();
                switching = false;
                Say(message);
                Refresh();
            });
        });
    }

    private void BtnBalanced_Click(object sender, RoutedEventArgs e)
    {
        if (host == null || !host.Admin) return;
        BtnBalanced.IsEnabled = false;
        host.BeginBusy();
        Task.Run(() =>
        {
            (bool Ok, string Message) r;
            try { r = PowerAuto.SwitchToBalanced(); }
            catch (Exception ex) { r = (false, L.F("Не удалось сменить схему: {0}", ex.Message)); }
            host.Ui(() =>
            {
                host.EndBusy();
                Say(r.Message);
                BtnBalanced.IsEnabled = true;
                Refresh();
            });
        });
    }

    /// <summary>Итог действия под плитками; пока сказать нечего, строка места не занимает.</summary>
    private void Say(string text)
    {
        Result.Text = text;
        Result.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>«сегодня, 21:40», «вчера, 09:05», «18 ноября, 21:40».</summary>
    private static string When(DateTime t)
    {
        int days = (DateTime.Today - t.Date).Days;
        return days == 0 ? L.F("сегодня, {0:HH:mm}", t) : days == 1 ? L.F("вчера, {0:HH:mm}", t)
            : t.ToString(L.Pick("d MMMM, HH:mm", "MMMM d, HH:mm"), L.Culture);
    }
}
