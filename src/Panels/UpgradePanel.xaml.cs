using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using PulsePC.Services;
using static PulsePC.Panels.ToolsUi;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Совет по апгрейду»: выводы службы UpgradeAdvisor по убыванию пользы, планки и слоты памяти,
/// что показали записанные игры и на каких дисках стоят игры. Только чтение; ничего не меняет.
/// </summary>
public partial class UpgradePanel : UserControl, ISystemPanel
{
    private const string Nb = " ";
    private PanelHost host;
    private volatile bool reading;
    private DateTime readAt;

    public UpgradePanel()
    {
        InitializeComponent();
        RamTotal.Unit = Fmt.GbUnit;
    }

    public void Attach(PanelHost h) => host = h;

    public void Shown()
    {
        if (host == null || reading) return;
        // Железо не меняется на ходу: перечитываем не чаще раза в 5 минут (сессии — каждый раз, они дешёвые).
        if ((DateTime.Now - readAt).TotalMinutes < 5 && last != null)
        {
            last.Facts = UpgradeAdvisor.Facts(host.Sessions());
            Show(last);
            return;
        }
        reading = true;
        host.BeginBusy();
        Task.Run(() =>
        {
            AdvisorInput input = null;
            try { input = UpgradeAdvisor.Read(host); }
            catch { }
            host.Ui(() =>
            {
                reading = false;
                host.EndBusy();
                if (input == null) { State.Text = L.T("Не удалось прочитать железо."); return; }
                readAt = DateTime.Now;
                last = input;
                Show(input);
            });
        });
    }

    private AdvisorInput last;

    // ================================================================== вывод
    private void Show(AdvisorInput x)
    {
        var advice = UpgradeAdvisor.Advise(x);
        var f = x.Facts;
        State.Text = UpgradeAdvisor.Verdict(advice, f);
        Basis.Text = f.Count == 0 ? L.T("Записанных игр пока нет — совет только по железу.")
            : L.F("Записано {0}, {1} игры, с {2:d MMMM} по {3:d MMMM}.", Fmt.Plural(f.Count, "сессия", "сессии", "сессий"), Hours(f.Hours), f.From, f.To);
        // Пилюля: на чём основан совет — сколько сессий и часов игры.
        Pill.Visibility = Visibility.Visible;
        Pill.Kind = f.Count == 0 ? PkKind.Neutral : f.Count < UpgradeAdvisor.MinSessions ? PkKind.Warn : PkKind.Accent;
        Pill.Text = f.Count == 0 ? L.T("игр не записано")
            : Fmt.Plural(f.Count, "сессия", "сессии", "сессий") + " · " + Hours(f.Hours);

        var todo = advice.Where(a => !a.Fine).ToList();
        AdviceList.Children.Clear();
        for (int i = 0; i < todo.Count; i++) AdviceList.Children.Add(AdviceCard(todo[i], i == 0));
        AdviceBlock.Visibility = todo.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var fine = advice.Where(a => a.Fine).ToList();
        FineList.Children.Clear();
        foreach (var a in fine) FineList.Children.Add(FineCard(a));
        FineBlock.Visibility = fine.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        FewNote.Visibility = f.Count < UpgradeAdvisor.MinSessions ? Visibility.Visible : Visibility.Collapsed;
        FewText.Text = (f.Count == 0
                           ? L.F("Чтобы судить, что ограничивает игры, нужно хотя бы {0} записанные сессии, а пока нет ни одной.", UpgradeAdvisor.MinSessions)
                           : L.F("Чтобы судить, что ограничивает игры, нужно хотя бы {0} записанные сессии, а сейчас {1}.", UpgradeAdvisor.MinSessions, f.Count))
                       + " " + L.T("Пока здесь только то, что видно по железу. Сыграйте ещё — совет дополнится сам.");

        ShowRam(x.Ram);
        ShowFacts(f);
        ShowDrives(x.Drives);
    }

    private static string Hours(double h) => h >= 1 ? h.ToString("0", L.Culture) + L.Pick(" ч", " h") : (h * 60).ToString("0", L.Culture) + L.Pick(" мин", " min");

    private static string IconOf(string part) => part switch { "Видеокарта" => "gpu", "Процессор" => "cpu", "Память" => "ram", "Диск" => "disk", _ => "gpu" };

    /// <summary>Вывод карточкой: пиктограмма детали, заголовок, почему, «что сделать» (с пометкой «бесплатно») и когда не поможет.</summary>
    private static FrameworkElement AdviceCard(Advice a, bool top)
    {
        var g = new Grid();
        Col(g, Px(40), Px(14), Star());
        g.Children.Add(IconBox(IconOf(a.Part), top ? "Accent" : "Ink2"));
        var body = new StackPanel();
        Grid.SetColumn(body, 2);
        g.Children.Add(body);

        var head = new DockPanel();
        var part = new Chip { Text = UpgradeAdvisor.PartName(a.Part), Kind = a.Level is Severity.Bad or Severity.Warn ? PkKind.Warn : PkKind.Neutral, Margin = new Thickness(12, 2, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(part, Dock.Right);
        head.Children.Add(part);
        var title = Text(UpgradeAdvisor.TitleText(a), "PkCardTitle");
        title.FontSize = 16;
        title.FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont");
        head.Children.Add(title);
        body.Children.Add(head);
        if (a.Why.Length > 0) body.Children.Add(Text(a.Why, "Body", 6));
        if (a.What.Length > 0 || a.Free)
        {
            // «бесплатно» — меткой слева от текста, текст переносится рядом с ней.
            var what = new DockPanel();
            if (a.Free)
            {
                var free = new Chip { Text = L.T("бесплатно"), Kind = PkKind.Good, Margin = new Thickness(0, 2, 8, 0), VerticalAlignment = VerticalAlignment.Top };
                what.Children.Add(free);
            }
            var whatText = Text(a.What, "Body");
            whatText.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
            what.Children.Add(whatText);
            var bar = new Border { BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(12, 1, 0, 1), Margin = new Thickness(0, 10, 0, 0), Child = what };
            bar.SetResourceReference(Border.BorderBrushProperty, top ? "Accent" : "LineStrong");
            body.Children.Add(bar);
        }
        if (a.NotIf.Length > 0) body.Children.Add(Text(a.NotIf, "Caption", 8));
        var card = Card(g, top, new Thickness(18, 16, 18, 16));
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    /// <summary>«Менять не нужно»: галочка цвета «в порядке», заголовок и короткое почему.</summary>
    private static FrameworkElement FineCard(Advice a)
    {
        var s = new StackPanel();
        var row = new DockPanel();
        var ok = new ToolIcon { Kind = "check", BrushKey = "Good", Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        row.Children.Add(ok);
        row.Children.Add(Text(UpgradeAdvisor.TitleText(a), "PkCardTitle"));
        s.Children.Add(row);
        if (a.Why.Length > 0) s.Children.Add(Text(a.Why, "Caption", 8));
        return Card(s);
    }

    // ================================================================== память
    private void ShowRam(RamInfo ram)
    {
        Slots.Children.Clear();
        MemHead.Note = !ram.Loaded ? "" : ram.Slots > 0
            ? L.F("слоты: {0}, свободно {1}", ram.Slots, ram.FreeSlots)
            : L.T("слоты: Windows не сообщает");
        if (!ram.Loaded || ram.Sticks.Count == 0)
        {
            RamEmpty.Text = L.T("Windows не сообщает, какие планки стоят.");
            RamEmpty.Visibility = Visibility.Visible;
            RamBody.Visibility = Visibility.Collapsed;
            return;
        }
        RamEmpty.Visibility = Visibility.Collapsed;
        RamBody.Visibility = Visibility.Visible;
        RamTotal.Value = ram.TotalGb;
        int mts = ram.Sticks.Max(s => s.Mts);
        RamTotalCaption.Text = $"{ram.Type}{(mts > 0 ? "-" + mts : "")}{(ram.Laptop ? " SO-DIMM" : "")}".Trim();

        foreach (var s in ram.Sticks)
            Slots.Children.Add(SlotRow(true, $"{s.SizeGb:0}{Nb}{Fmt.GbUnit}", $"{(s.Maker.Length > 0 ? s.Maker + " " : "")}{s.Part}".Trim(),
                s.Slot + (s.Mts > 0 ? " · " + s.Mts + L.Pick(" МТ/с", " MT/s") : "")));
        for (int i = 0; i < Math.Max(0, ram.FreeSlots); i++)
            Slots.Children.Add(SlotRow(false, L.Pick("пусто", "empty"), "", L.T("свободный слот")));

        var notes = new List<string>();
        if (ram.MaxGb > 0) notes.Add(L.F("Плата принимает до {0:0} ГБ.", ram.MaxGb));
        if (UpgradeAdvisor.Mixed(ram)) notes.Add(L.T("Планки разные: вся память работает на частоте самой медленной."));
        else if (ram.Sticks.Count > 1) notes.Add(L.T("Планки одинаковые."));
        RamNote.Text = string.Join(" ", notes);
        RamNote.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Слот рисунком: планка (или пунктир свободного), объём, модель и где стоит.</summary>
    private static FrameworkElement SlotRow(bool used, string size, string model, string where)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        Col(g, Star(1), Px(64), Star(1.3));
        g.Children.Add(new RamStick { Used = used, VerticalAlignment = VerticalAlignment.Center });
        var sz = At(Num(size, 15, used ? "Ink1" : "Ink3"), 1);
        sz.Margin = new Thickness(0, 0, 12, 0);
        if (!used) sz.FontWeight = FontWeights.Normal;
        g.Children.Add(sz);
        var info = At(new StackPanel { VerticalAlignment = VerticalAlignment.Center }, 2);
        if (model.Length > 0)
        {
            var m = Text(model, "PkCardTitle");
            m.FontSize = 12.5;
            m.TextWrapping = TextWrapping.NoWrap;
            m.TextTrimming = TextTrimming.CharacterEllipsis;
            info.Children.Add(m);
        }
        var w = Text(where, "Caption");
        w.TextTrimming = TextTrimming.CharacterEllipsis;
        info.Children.Add(w);
        g.Children.Add(info);
        return g;
    }

    // ================================================================== из сессий
    private void ShowFacts(SessionFacts f)
    {
        FactsEmpty.Visibility = f.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FactsBody.Visibility = f.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FactList.Children.Clear();
        if (f.Count == 0) return;

        // Доля (0..1) — шкалой, текст — числом; «из N» для показателей, которые считаются по сессиям.
        var rows = new List<(string Name, double Share, string Value, string Note, bool Warn)>();
        double Pct(double v) => double.IsNaN(v) ? double.NaN : v / 100;
        string PctText(double v) => double.IsNaN(v) ? L.T("нет замера") : $"{v:0}" + L.Pick(Nb + "%", "%");
        string Of(int k, int n) => n == 0 ? L.T("нет замера") : string.Format(L.Culture, L.Pick("{0} из {1}", "{0} of {1}"), k, n);

        rows.Add((L.T("Видеокарта загружена полностью"), Pct(f.GpuBound), PctText(f.GpuBound), "", false));
        rows.Add((L.T("Видеокарта ждала процессор"), Pct(f.CpuBound), PctText(f.CpuBound),
            f.TopCpuGame.Length > 0 && f.CpuBound >= 10 ? L.Pick("больше всего — ", "most in ") + f.TopCpuGame : "", false));
        rows.Add((L.T("Видеопамять занята почти вся"), f.VramN > 0 ? (double)f.VramFull / f.VramN : double.NaN, Of(f.VramFull, f.VramN),
            f.VramN > 0 ? L.F("до {0:0.0} из {1:0} ГБ", f.VramMax, f.VramTotal) : "", f.VramN > 0 && f.VramFull * 2 >= f.VramN && f.VramFull > 0));
        rows.Add((L.T("Доступной памяти меньше 1 ГБ"), f.RamMeasured > 0 ? (double)f.RamShort / f.RamMeasured : double.NaN, Of(f.RamShort, f.RamMeasured),
            f.RamMeasured > 0 ? L.Pick("меньше всего ", "lowest ") + Fmt.Gb(f.RamWorst) : "", f.RamMeasured > 0 && f.RamShort * 4 >= f.RamMeasured && f.RamShort > 0));
        rows.Add((L.T("Процессор ниже базовой частоты"), Pct(f.CpuSlow), PctText(f.CpuSlow), "", !double.IsNaN(f.CpuSlow) && f.CpuSlow >= 15));

        // Самая большая доля — акцентом (во что упирались игры), предупреждения — цветом «внимание», остальное — серым.
        double top = rows.Where(r => !r.Warn && !double.IsNaN(r.Share)).Select(r => r.Share).DefaultIfEmpty(0).Max();
        foreach (var r in rows)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            Col(g, Star(), Px(150), Px(64));
            var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var t = Text(r.Name, "Body");
            t.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
            name.Children.Add(t);
            if (r.Note.Length > 0) name.Children.Add(Text(r.Note, "Caption"));
            g.Children.Add(name);
            var kind = r.Warn ? PkKind.Warn : r.Share >= 0.25 && r.Share >= top - 1e-9 ? PkKind.Accent : PkKind.Neutral;
            g.Children.Add(At(new Meter { Value = double.IsNaN(r.Share) ? 0 : r.Share, Kind = kind, Height = 8, VerticalAlignment = VerticalAlignment.Center }, 1));
            g.Children.Add(At(Num(r.Value, 15, r.Warn ? "Warn" : "Ink1"), 2));
            FactList.Children.Add(g);
        }
    }

    // ================================================================== диски
    private void ShowDrives(List<GameDrive> drives)
    {
        DrivesEmpty.Text = L.T("Установленных игр не найдено. Программа ищет их в магазинах (Steam, Epic, GOG, Xbox и других) и на дисках; игру, которой нет в списке, можно добавить вручную на вкладке «Сессии».");
        DrivesEmpty.Visibility = drives.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DriveList.Children.Clear();
        foreach (var d in drives)
        {
            var g = new Grid();
            Col(g, Px(40), Px(12), Star(), Auto);
            g.Children.Add(IconBox("disk"));
            var info = At(new StackPanel { VerticalAlignment = VerticalAlignment.Center }, 2);
            info.Children.Add(Text(d.Letter + ": · " + (d.Disk.Length > 0 ? d.Disk : L.T("диск не определён")), "PkCardTitle"));
            info.Children.Add(Text(Fmt.Plural(d.Games.Count, "игра", "игры", "игр") + ": " + (d.Games.Count > 5
                ? string.Format(L.Culture, L.Pick("{0} и ещё {1}", "{0} and {1} more"), string.Join(", ", d.Games.Take(5)), d.Games.Count - 5)
                : string.Join(", ", d.Games)), "Caption"));
            g.Children.Add(info);
            string kind = d.Kind switch { "HDD" => L.T("жёсткий диск"), "SSD" => "SSD", "NVMe" => "NVMe", "USB" => L.T("по USB"), _ => L.T("тип неизвестен") };
            var chip = new Chip
            {
                Text = kind, Margin = new Thickness(12, 0, 0, 0),
                Kind = d.Kind is "HDD" or "USB" ? PkKind.Warn : d.Kind is "SSD" or "NVMe" ? PkKind.Good : PkKind.Neutral,
            };
            g.Children.Add(At(chip, 3));
            var card = Card(g, false, new Thickness(14, 12, 14, 12));
            card.Margin = new Thickness(0, 0, 0, 8);
            DriveList.Children.Add(card);
        }
    }
}
