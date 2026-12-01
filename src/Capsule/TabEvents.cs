using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PulsePC.Panels;
using PulsePC.Services;
using Geom = PulsePC.CapsuleCard.Geom;

namespace PulsePC;

/// <summary>
/// Вкладка «События» (по одобренному макету B): «Идёт сейчас» — долгие дела и загрузки Steam с полосой и скоростью;
/// «Уведомления» — история (до 50, новые сверху) с фильтром Все / Важное / Игры и действием у тех, у кого оно было;
/// «Тишина» — выкл / 1 ч / до утра с подписью, сколько осталось. Показ вкладки отмечает события прочитанными (число на ярлыке
/// гаснет). Блоки без данных не показываются; нет ничего — одна строка-подсказка. Опрос — раз в секунду, пока вкладка видна:
/// перестраивается только то, у чего поменялась подпись.
/// </summary>
internal sealed class TabEvents : ICapsuleTab
{
    public string Id => "events";

    /// <summary>Снимок --sample: непрочитанные остаются непрочитанными, чтобы на снимке был виден счётчик.</summary>
    internal static bool Sample;

    internal const int RowsShown = 50;

    private Look K;
    private PanelHost host;
    private CapsuleWindow w;
    private string filter = "all";
    private string jobsSig = "", listSig = "", silenceSig = "";
    private Border jobsTile, listTile, silenceTile;
    private StackPanel jobsBody, listBody;
    private ContentControl filterHolder, silenceHolder;
    private TextBlock silenceSub;
    private bool built;

    // ================================================================== логика (проверяется в CapsuleCard.SelfTest)

    /// <summary>Отбор истории: «all» — всё, «warn» — важное, «games» — игры.</summary>
    internal static List<Capsule.Event> Filter(IEnumerable<Capsule.Event> all, string f) =>
        (all ?? Array.Empty<Capsule.Event>()).Where(e => f switch { "warn" => e.Kind == Capsule.Kind.Warn, "games" => e.Group == "games", _ => true }).ToList();

    /// <summary>Время события: сегодня — «20:41», вчера — «вчера, 20:41», раньше — «3 дек, 20:41».</summary>
    internal static string When(DateTime at, DateTime now)
    {
        if (at.Date == now.Date) return at.ToString("HH:mm", L.Culture);
        if (at.Date == now.Date.AddDays(-1)) return L.F("вчера, {0:HH:mm}", at);
        return at.ToString("d MMM, HH:mm", L.Culture);
    }

    /// <summary>Подпись «Тишины»: выключена — пояснение, идёт — до какого часа и сколько осталось.</summary>
    internal static string SilenceText(TimeSpan left, DateTime until, bool quietHours)
    {
        if (left <= TimeSpan.Zero) return quietHours ? L.T("тихие часы с 23:00 до 8:00 — обычные уведомления копятся здесь") : L.T("уведомления всплывают как обычно");
        return L.F("тихо до {0:HH:mm} — осталось {1}; уведомления копятся здесь, капсула не раскрывается", until, Fmt.Duration(left));
    }

    // ================================================================== сборка
    public FrameworkElement Build(PanelHost h, CapsuleWindow win)
    {
        host = h; w = win; K = win.Look;
        filter = "all"; jobsSig = listSig = silenceSig = "";
        var root = new StackPanel();

        jobsBody = new StackPanel();
        var jobs = new StackPanel();
        jobs.Children.Add(K.Label(L.T("Идёт сейчас")));
        jobs.Children.Add(jobsBody);
        jobsTile = K.Tile(jobs); jobsTile.Visibility = Visibility.Collapsed;
        root.Children.Add(jobsTile);

        var list = new StackPanel();
        var head = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = K.Label(L.T("Уведомления")); title.Margin = new Thickness(0);
        filterHolder = new ContentControl { Focusable = false };
        Grid.SetColumn(filterHolder, 1);
        head.Children.Add(title); head.Children.Add(filterHolder);
        list.Children.Add(head);
        listBody = new StackPanel();
        var scroll = new ScrollViewer { Content = listBody, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 262, Focusable = false };
        list.Children.Add(scroll);
        listTile = K.Tile(list);
        listTile.Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(listTile);

        silenceHolder = new ContentControl { Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        silenceTile = SilenceTile();
        silenceTile.Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(silenceTile);

        built = true;
        ShowFilter();
        Tick();
        return root;
    }

    public void Tick()
    {
        if (!built || K == null) return;
        if (!Sample) Capsule.MarkRead();
        ShowJobs();
        ShowList();
        ShowSilence();
    }

    public void Closed() { built = false; }

    // ================================================================== идёт сейчас
    private void ShowJobs()
    {
        var jobs = Capsule.Jobs();
        var steam = Capsule.Steam().ToList();
        string sig = string.Join("#", jobs.Select(j => FormattableString.Invariant($"{j.Key}|{j.Frac:0.00}|{j.Text}")))
            + "##" + string.Join("#", steam.Select(s => FormattableString.Invariant($"{s.Name}|{s.Done >> 22}|{s.Speed:0}")));
        if (sig == jobsSig) return;
        jobsSig = sig;
        jobsBody.Children.Clear();
        jobsTile.Visibility = jobs.Count + steam.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        int n = 0;
        foreach (var s in steam)
        {
            double frac = s.Total > 0 ? s.Done / (double)s.Total : double.NaN;
            string left = !double.IsNaN(s.Speed) && s.Speed > 0 ? " · " + L.F("ещё {0}", Fmt.Duration(TimeSpan.FromSeconds((s.Total - s.Done) / s.Speed))) : "";
            string speed = !double.IsNaN(s.Speed) && s.Speed > 0 ? " · " + L.F("{0}/с", Capsule.Bytes((long)s.Speed)) : "";
            jobsBody.Children.Add(JobRow(L.F("Загрузка Steam: {0}", s.Name), frac, L.F("{0} из {1}", Capsule.Bytes(s.Done), Capsule.Bytes(s.Total)) + speed + left, n++));
        }
        foreach (var j in jobs)
        {
            string right = (double.IsNaN(j.Frac) ? "" : L.F("{0:0} %", j.Frac * 100)) + (string.IsNullOrEmpty(j.Text) ? "" : (double.IsNaN(j.Frac) ? "" : " · ") + j.Text);
            jobsBody.Children.Add(JobRow(j.Title, j.Frac, right, n++));
        }
    }

    private FrameworkElement JobRow(string title, double frac, string right, int index)
    {
        var g = new Grid { Margin = new Thickness(0, index == 0 ? 0 : 12, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        var ring = K.Ring(frac, 22); ring.HorizontalAlignment = HorizontalAlignment.Left;
        g.Children.Add(ring);
        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        mid.Children.Add(K.Text(title, 13.5, K.Ink1B, FontWeights.SemiBold));
        if (!double.IsNaN(frac))
        {
            var bar = K.Bar(frac, double.NaN, K.AccentB); bar.Margin = new Thickness(0, 7, 14, 0);
            mid.Children.Add(bar);
        }
        Grid.SetColumn(mid, 1);
        g.Children.Add(mid);
        var r = K.Text(right, 12, K.Ink2B); r.VerticalAlignment = VerticalAlignment.Center; r.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(r, 2);
        g.Children.Add(r);
        return g;
    }

    // ================================================================== история
    private void ShowFilter()
    {
        filterHolder.Content = Segmented(new[] { (L.T("Все"), "all"), (L.T("Важное"), "warn"), (L.T("Игры"), "games") }, filter, id => { filter = id; listSig = ""; ShowFilter(); ShowList(); });
    }

    private void ShowList()
    {
        var all = Capsule.History();
        var shown = Filter(all, filter);
        var now = Capsule.Now();
        string sig = filter + "|" + all.Count + "|" + (all.Count > 0 ? all[0].At.Ticks + all[0].Title : "") + "|" + now.Date.Ticks;
        if (sig == listSig) return;
        listSig = sig;
        listBody.Children.Clear();
        if (shown.Count == 0)
        {
            var hint = K.Text(all.Count == 0 ? L.T("Пока тихо — уведомления будут появляться здесь.") : L.T("В этом разделе пока ничего нет."), 13, K.Ink3B);
            hint.Margin = new Thickness(0, 4, 0, 6);
            listBody.Children.Add(hint);
            return;
        }
        for (int i = 0; i < shown.Count; i++) listBody.Children.Add(EventRow(shown[i], now, i == shown.Count - 1));
    }

    private FrameworkElement EventRow(Capsule.Event e, DateTime now, bool last)
    {
        var g = new Grid { Margin = new Thickness(0, 7, 0, 7) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bool warn = e.Kind == Capsule.Kind.Warn;
        string geom = warn ? Geom.Alert : e.Group == "games" ? Geom.Game : Geom.Bell;
        var badge = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(9), Background = warn ? K.WarnSoftB : K.AccentSoftB, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        var icon = K.Icon(geom, 15, warn ? K.WarnB : K.AccentB);
        icon.HorizontalAlignment = HorizontalAlignment.Center; icon.VerticalAlignment = VerticalAlignment.Center;
        badge.Child = icon;
        g.Children.Add(badge);

        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(K.Text(e.Title, 13.5, K.Ink1B, FontWeights.SemiBold));
        if (!string.IsNullOrEmpty(e.Text))
        {
            var t = K.Text(e.Text, 12, K.Ink2B); t.Margin = new Thickness(0, 1, 0, 0);
            col.Children.Add(t);
        }
        Grid.SetColumn(col, 1);
        g.Children.Add(col);

        var right = new Grid();
        right.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        right.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        if (e.Click != null)
        {
            var act = e.Click;
            right.Children.Add(K.Pill(L.T("Открыть"), () => { w.CloseCard(); try { act(); } catch (Exception ex) { Log.Error("капсула: действие события", ex); } }, false, 26));
        }
        var time = K.Text(When(e.At, now), 12, K.Ink3B);
        time.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(time, 1);
        right.Children.Add(time);
        Grid.SetColumn(right, 2);
        g.Children.Add(right);

        if (last) return g;
        // тонкая черта между строками
        var line = new Border { BorderBrush = K.StrokeB, BorderThickness = new Thickness(0, 0, 0, 1) };
        line.Child = g;
        return line;
    }

    // ================================================================== тишина
    private Border SilenceTile()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = K.Icon(Geom.BellOff, 18, K.Ink2B); icon.HorizontalAlignment = HorizontalAlignment.Left;
        g.Children.Add(icon);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(K.Text(L.T("Тишина"), 14, K.Ink1B, FontWeights.SemiBold));
        silenceSub = K.Text("", 12, K.Ink3B);
        silenceSub.Margin = new Thickness(0, 1, 14, 0);
        col.Children.Add(silenceSub);
        Grid.SetColumn(col, 1);
        g.Children.Add(col);
        Grid.SetColumn(silenceHolder, 2);
        g.Children.Add(silenceHolder);
        return K.Tile(g, new Thickness(16, 12, 16, 12));
    }

    /// <summary>Выбранный вариант «Тишины»: 0 — выкл, 1 — час, 2 — до утра (включена до ровно 08:00).</summary>
    internal static int SilenceChoice(TimeSpan left, DateTime until) =>
        left <= TimeSpan.Zero ? 0 : until.TimeOfDay == TimeSpan.FromHours(8) ? 2 : 1;

    private void ShowSilence()
    {
        var left = Capsule.SilentLeft;
        var until = Capsule.SilentUntil;
        int cur = SilenceChoice(left, until);
        string sig = cur + "|" + (left <= TimeSpan.Zero ? "" : ((int)left.TotalMinutes).ToString()) + "|" + Capsule.Silent;
        if (sig == silenceSig) return;
        silenceSig = sig;
        silenceSub.Text = SilenceText(left, until, Capsule.Silent);
        silenceHolder.Content = Segmented(new[] { (L.T("Выкл"), "0"), (L.T("1 ч"), "1"), (L.T("До утра"), "2") }, cur.ToString(), id =>
        {
            if (id == "0") Capsule.SilenceFor(TimeSpan.Zero);
            else if (id == "1") Capsule.SilenceFor(TimeSpan.FromHours(1));
            else Capsule.SilenceUntilMorning();
            silenceSig = "";
            ShowSilence();
        });
    }

    // ================================================================== общее
    /// <summary>Сегменты в «таблетке»: выбранный — светлый (как частоты экрана на вкладке «Устройства»).</summary>
    private FrameworkElement Segmented((string Title, string Id)[] items, string current, Action<string> pick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (title, id) in items)
        {
            bool on = id == current;
            var t = K.Text(title, 12.5, on ? K.BaseB : K.Ink2B, on ? FontWeights.SemiBold : FontWeights.Normal);
            t.HorizontalAlignment = HorizontalAlignment.Center; t.TextTrimming = TextTrimming.None;
            var face = new Border { Child = t, Height = 28, MinWidth = 52, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 0, 12, 0), Background = on ? K.Ink1B : Brushes.Transparent };
            string target = id;
            row.Children.Add(K.Press(face, () => { if (target != current) pick(target); }, title, face.Background, on ? K.Ink1B : K.TileB));
        }
        return new Border { Child = row, CornerRadius = new CornerRadius(16), Padding = new Thickness(2), Background = K.TileHoverB };
    }
}
