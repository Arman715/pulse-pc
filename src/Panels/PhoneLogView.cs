using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Вкладка «Журнал»: четыре цифры за сегодня (нажатий с мини-графиком по часам, чаще всего, отказано, управление мышью),
/// фильтр-пилюли («Все», телефоны из записей, «только отказы») и лента Remote.Recent со значком по виду действия,
/// телефоном, что сделано и меткой итога; группы «Сегодня» / «Вчера». Журнал только в памяти: после перезапуска программы пуст.
/// </summary>
public sealed class PhoneLogView : StackPanel
{
    private const string RefusedFilter = "\0refused";

    private readonly WeightedRow kpis = new() { Gap = 12, Columns = 4 };
    private readonly TextBlock kPresses = PhoneUi.Text("—", "PkNum");
    private readonly HourBars bars = new() { Height = 34, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock kTop = PhoneUi.Text("—", "PkNum");
    private readonly TextBlock kTopSub = PhoneUi.Text("", "Caption");
    private readonly TextBlock kRefused = PhoneUi.Text("0", "PkNum");
    private readonly TextBlock kRefusedSub = PhoneUi.Text("", "Caption");
    private readonly TextBlock kTouch = PhoneUi.Text("0", "PkNum");
    private readonly TextBlock kTouchSub = PhoneUi.Text("", "Caption");
    private readonly WrapPanel pills = new();
    private readonly StackPanel feed = new();
    private readonly TextBlock none = PhoneUi.Text(L.T("Пока пусто: здесь появятся нажатия с телефонов и запросы на управление."), "Body");
    private string filter = "";
    private string shown = "";
    private bool narrow;

    public PhoneLogView()
    {
        kTop.TextTrimming = TextTrimming.CharacterEllipsis;
        kpis.Children.Add(Kpi(L.T("нажатий сегодня"), kPresses, null, bars));
        kpis.Children.Add(Kpi(L.T("чаще всего"), kTop, kTopSub));
        kpis.Children.Add(Kpi(L.T("отказано"), kRefused, kRefusedSub));
        kpis.Children.Add(Kpi(L.T("управление мышью"), kTouch, kTouchSub, unit: L.T("мин")));
        Children.Add(kpis);
        SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            kpis.Columns = e.NewSize.Width >= 720 ? 4 : 2;
            bool n = e.NewSize.Width < 640;
            if (n != narrow) { narrow = n; shown = ""; Refresh(); }
        };

        var card = Bits.CardBox(new StackPanel(), new Thickness(18, 14, 18, 8));
        card.Margin = new Thickness(0, 12, 0, 0);
        var inner = (StackPanel)card.Child;
        var top = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(pills);
        var keep = PhoneUi.Text(L.T("Хранится до перезапуска программы, только на этом ПК"), "Caption");
        keep.VerticalAlignment = VerticalAlignment.Center;
        keep.TextWrapping = TextWrapping.Wrap;
        keep.MaxWidth = 240;
        keep.TextAlignment = TextAlignment.Right;
        keep.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(keep, 1);
        top.Children.Add(keep);
        inner.Children.Add(top);
        inner.Children.Add(feed);
        none.Margin = new Thickness(0, 10, 0, 14);
        none.TextWrapping = TextWrapping.Wrap;
        inner.Children.Add(none);
        Children.Add(card);
    }

    public void Attach(PanelHost host) { }

    public void Refresh()
    {
        var all = Remote.Recent();
        ShowStats(Remote.Today());

        var who = all.Select(e => e.Who).Where(w => w.Length > 0 && w != "—").Distinct().ToList();
        if (filter.Length > 0 && filter != RefusedFilter && !who.Contains(filter)) filter = "";
        IEnumerable<Remote.Entry> pick = filter.Length == 0 ? all : filter == RefusedFilter ? all.Where(IsRefusal) : all.Where(e => e.Who == filter);
        var rows = pick.ToList();

        string sig = string.Join("|", who) + "#" + filter + "#" + narrow + "#" + all.Count + "#" + (all.Count > 0 ? all[0].At.Ticks : 0)
            + "#" + DateTime.Now.Date.Ticks;
        if (sig == shown) return;
        shown = sig;

        pills.Children.Clear();
        pills.Children.Add(Pill(L.T("Все"), ""));
        foreach (var w in who) pills.Children.Add(Pill(w, w));
        pills.Children.Add(Pill(L.T("только отказы"), RefusedFilter));

        feed.Children.Clear();
        DateTime group = default;
        foreach (var e in rows)
        {
            if (e.At.Date != group)
            {
                group = e.At.Date;
                var head = PhoneUi.Text(GroupName(group), "Label");
                head.Margin = new Thickness(0, feed.Children.Count == 0 ? 0 : 14, 0, 6);
                feed.Children.Add(head);
            }
            feed.Children.Add(Row(e));
        }
        none.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        none.Text = all.Count > 0 ? L.T("По этому фильтру записей нет.") : L.T("Пока пусто: здесь появятся нажатия с телефонов и запросы на управление.");
    }

    private static bool IsRefusal(Remote.Entry e) => e.Kind is Remote.EntryKind.Refused or Remote.EntryKind.Rejected;

    private void ShowStats(Remote.DayStats d)
    {
        kPresses.Text = d.Presses.ToString(L.Culture);
        bars.Set(d.ByHour);
        kTop.Text = d.TopCount > 0 ? d.Top : "—";
        kTopSub.Text = d.TopCount > 0 ? d.TopCount.ToString(L.Culture) + " " + L.T("раз") : L.T("пока нет нажатий");
        kRefused.Text = d.Refused.ToString(L.Culture);
        kRefusedSub.Text = d.Refused > 0 ? L.T("отказы и отклонённые запросы") : L.T("отказов не было");
        int min = d.TouchToday <= TimeSpan.Zero ? 0 : Math.Max(1, (int)Math.Round(d.TouchToday.TotalMinutes));
        kTouch.Text = min.ToString(L.Culture);
        kTouchSub.Text = min > 0 ? L.T("тачпад, сегодня") : L.T("сегодня не было");
    }

    private static string GroupName(DateTime day)
    {
        var today = DateTime.Now.Date;
        if (day == today) return L.T("Сегодня");
        if (day == today.AddDays(-1)) return L.T("Вчера");
        return day.ToString(L.Pick("d MMMM", "MMMM d"), L.Culture);
    }

    private Button Pill(string text, string value)
    {
        bool on = value == filter;
        var t = PhoneUi.Text(text, "Caption");
        t.TextWrapping = TextWrapping.NoWrap;
        t.SetResourceReference(TextBlock.ForegroundProperty, on ? "Ink1" : "Ink2");
        var box = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(12, 4, 12, 5), Child = t };
        box.SetResourceReference(Border.BorderBrushProperty, on ? "Ink1" : "Line");
        box.SetResourceReference(Border.BackgroundProperty, on ? "Raised" : "Base");
        var b = new Button { Content = box, Margin = new Thickness(0, 0, 8, 6), HorizontalAlignment = HorizontalAlignment.Left, Style = PhoneUi.PlainButton };
        b.Click += (_, _) => { filter = value; shown = ""; Refresh(); };
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        return b;
    }

    private static (string Word, PkKind Tone) Verdict(Remote.EntryKind k) => k switch
    {
        Remote.EntryKind.Allowed => (L.T("разрешён"), PkKind.Warn),
        Remote.EntryKind.Received => (L.T("получен"), PkKind.Good),
        Remote.EntryKind.Refused or Remote.EntryKind.Rejected => (L.T("отказано"), PkKind.Bad),
        _ => (L.T("выполнено"), PkKind.Good),
    };

    private static string IconFor(Remote.ActKind a) => a switch
    {
        Remote.ActKind.Button => "win",
        Remote.ActKind.Sound => "speaker",
        Remote.ActKind.Media => "note",
        Remote.ActKind.Obs => "rec",
        Remote.ActKind.Touchpad => "pointer",
        Remote.ActKind.Tasks => "monitor",
        Remote.ActKind.File => "dl",
        Remote.ActKind.Request => "bell",
        Remote.ActKind.Power => "bolt",
        _ => "clock",
    };

    private UIElement Row(Remote.Entry e)
    {
        var (word, tone) = Verdict(e.Kind);
        var g = new Grid { Margin = new Thickness(0, 10, 0, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = narrow ? new GridLength(0) : new GridLength(120) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var time = PhoneUi.Text(e.At.ToString("HH:mm", L.Culture), "MonoNum");
        time.FontSize = 12.5;
        time.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
        time.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(time);

        var icon = new GameIcon { Kind = IconFor(e.Act), Tone = tone, Box = 30, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(icon, 1);
        g.Children.Add(icon);

        string who = e.Who.Length > 0 ? e.Who : "—";
        if (!narrow)
        {
            var w = PhoneUi.Text(who, "Body");
            w.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
            w.TextTrimming = TextTrimming.CharacterEllipsis;
            w.VerticalAlignment = VerticalAlignment.Center;
            w.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(w, 2);
            g.Children.Add(w);
        }

        var what = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var main = PhoneUi.Strong(e.What, 13.5);
        main.FontWeight = FontWeights.Normal;
        what.Children.Add(main);
        string detail = e.Result;
        if (e.Kind == Remote.EntryKind.Allowed && detail == L.T("разрешён на ПК")) detail = "";
        if (narrow) detail = detail.Length > 0 ? who + " · " + detail : who;
        if (detail.Length > 0)
        {
            var d = PhoneUi.Text(detail, "Caption");
            d.TextWrapping = TextWrapping.Wrap;
            d.Margin = new Thickness(0, 1, 0, 0);
            what.Children.Add(d);
        }
        Grid.SetColumn(what, 3);
        g.Children.Add(what);

        var chip = new Border { CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), Padding = new Thickness(10, 1, 10, 2), VerticalAlignment = VerticalAlignment.Center };
        string key = PkBrushes.Key(tone);
        chip.SetResourceReference(Border.BorderBrushProperty, key);
        var ct = PhoneUi.Text(word, "Caption");
        ct.TextWrapping = TextWrapping.NoWrap;
        ct.SetResourceReference(TextBlock.ForegroundProperty, key);
        chip.Child = ct;
        Grid.SetColumn(chip, 4);
        g.Children.Add(chip);

        var cell = new Grid();
        var line = PhoneUi.Hairline(new Thickness(0), "Line");
        line.VerticalAlignment = VerticalAlignment.Top;
        cell.Children.Add(line);
        cell.Children.Add(g);
        return cell;
    }

    /// <summary>Карточка-цифра как в шапке раздела: подпись, число (и единица), строка пояснения.</summary>
    private static Border Kpi(string label, TextBlock num, TextBlock sub, UIElement extra = null, string unit = "")
    {
        var col = new StackPanel();
        var l = PhoneUi.Text(label, "Caption");
        l.TextWrapping = TextWrapping.NoWrap; l.TextTrimming = TextTrimming.CharacterEllipsis;
        col.Children.Add(l);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        line.Children.Add(num);
        if (unit.Length > 0)
        {
            var u = PhoneUi.Text(unit, "PkUnit");
            u.VerticalAlignment = VerticalAlignment.Bottom;
            u.Margin = new Thickness(6, 0, 0, 3);
            line.Children.Add(u);
        }
        col.Children.Add(line);
        if (sub != null)
        {
            sub.Margin = new Thickness(0, 4, 0, 0);
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
            sub.TextWrapping = TextWrapping.Wrap;
            col.Children.Add(sub);
        }
        if (extra != null) col.Children.Add(extra);
        return Bits.CardBox(col, new Thickness(16, 12, 16, 14));
    }

    /// <summary>Мини-график «нажатий по часам»: 24 столбика цвета Accent, пустой час — тонкая черта.</summary>
    private sealed class HourBars : FrameworkElement
    {
        private int[] hours = new int[24];

        public HourBars()
        {
            SnapsToDevicePixels = true;
            System.Windows.Automation.AutomationProperties.SetName(this, L.T("Нажатия по часам"));
        }

        public void Set(int[] byHour)
        {
            if (byHour != null && byHour.Length == 24 && !byHour.SequenceEqual(hours)) { hours = (int[])byHour.Clone(); InvalidateVisual(); }
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            const int n = 24;
            double gap = w > 140 ? 2 : 1;
            double bw = Math.Max(1, (w - gap * (n - 1)) / n);
            int max = Math.Max(1, hours.Max());
            var accent = GV.B(this, "Accent");
            var stub = GV.B(this, "LineStrong");
            for (int i = 0; i < n; i++)
            {
                double x = i * (bw + gap);
                if (hours[i] <= 0) { dc.DrawRectangle(stub, null, new Rect(x, h - 1.5, bw, 1.5)); continue; }
                double bh = Math.Max(3, h * hours[i] / max);
                dc.DrawRectangle(accent, null, new Rect(x, h - bh, bw, bh));
            }
        }
    }
}
