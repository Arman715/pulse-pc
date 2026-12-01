using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// «Время в программах» (1.6, по одобренному макету 29.11.2026): сколько окно каждой программы было впереди — за сегодня,
/// неделю, месяц; по группам (игры, браузер, общение, работа, прочее). Группу программы можно сменить нажатием.
/// </summary>
public sealed class AppTimePanel : UserControl, ISystemPanel
{
    private PanelHost host;
    private readonly StackPanel root = new() { MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock verdict = Bits.Verdict(L.T("Время в программах"));
    private readonly StatusPill pill = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly Grid bar = new() { Height = 14 };
    private readonly UniformGrid totals = new() { Columns = 5, Margin = new Thickness(0, 16, 0, 0) };
    private readonly StackPanel list = new();
    private readonly Button more = Bits.Button(L.T("Показать все программы"));
    private readonly CheckBox track = Bits.Toggle(L.T("Считать время в программах"), false);
    private readonly Border summary;
    private RadioButton day, week, month;
    private bool all;

    private static readonly Dictionary<string, string> GroupBrush = new()
    {
        [AppTime.Games] = "Accent", [AppTime.Browser] = "Ink2", [AppTime.Chat] = "Warn", [AppTime.Work] = "Good", [AppTime.Other] = "Ink4",
    };

    public AppTimePanel()
    {
        var top = new WrapPanel();
        top.Children.Add(verdict); top.Children.Add(pill);
        root.Children.Add(top);
        root.Children.Add(Bits.Sub(L.T("Сколько времени окно каждой программы было впереди. Время без мыши и клавиатуры дольше 5 минут не считается — кроме игр и окон во весь экран.")));

        var (seg, items) = Bits.Seg("AppTimePeriod", L.T("Сегодня"), L.T("Неделя"), L.T("Месяц"));
        day = items[0]; week = items[1]; month = items[2];
        day.IsChecked = true;
        seg.Margin = new Thickness(0, 20, 0, 16);
        foreach (var r in items) r.Click += (_, _) => Fill();
        root.Children.Add(seg);

        var sumBox = new StackPanel();
        sumBox.Children.Add(bar); sumBox.Children.Add(totals);
        summary = Bits.CardBox(sumBox, new Thickness(20, 18, 20, 18));
        root.Children.Add(summary);

        root.Children.Add(Bits.Head(L.T("Программы"), L.T("группу можно сменить: нажмите на неё")));
        root.Children.Add(list);
        more.Margin = new Thickness(0, 10, 0, 0);
        more.Click += (_, _) => { all = true; Fill(); };
        root.Children.Add(more);

        root.Children.Add(Bits.Head(L.T("Учёт")));
        var clear = Bits.Button(L.T("Удалить всё записанное"));
        clear.Margin = new Thickness(0, 10, 0, 0);
        clear.Click += (_, _) =>
        {
            if (MessageBox.Show(L.T("Удалить всё записанное время в программах? Вернуть его будет нельзя."), L.T("Пульс ПК"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            AppTime.Clear(); Fill();
        };
        root.Children.Add(Bits.Card("clock", L.T("Считать время в программах"),
            L.T("Записывается только имя программы и сколько минут её окно было впереди. Заголовки окон, сайты и файлы не записываются. Всё хранится на этом компьютере 90 дней и никуда не отправляется."),
            track, clear));
        Content = root;

        track.Click += (_, _) => { if (host == null) return; Modules.Set(host.Settings, Modules.AppTime, track.IsChecked == true); Fill(); };
    }

    public void Attach(PanelHost h) => host = h;

    public void Shown() { all = false; Fill(); }

    private void Fill()
    {
        if (host == null) return;
        bool on = Modules.On(host.Settings, Modules.AppTime);
        track.IsChecked = on;
        int days = month.IsChecked == true ? 30 : week.IsChecked == true ? 7 : 1;
        Task.Run(() => AppTime.Summary(days)).ContinueWith(t => host.Ui(() => Show(t.IsCompletedSuccessfully ? t.Result : new(), days, on)));
    }

    private void Show(List<AppTime.Row> rows, int days, bool on)
    {
        int total = rows.Sum(r => r.Seconds);
        verdict.Text = total == 0 ? L.T("Время в программах")
            : days == 1 ? L.F("Сегодня за компьютером {0}", AppTime.Duration(total))
            : L.F("За {0} дней за компьютером {1}", days, AppTime.Duration(total));
        (pill.Text, pill.Kind) = on ? (L.T("учёт включён"), PkKind.Good) : (L.T("учёт выключен"), PkKind.Neutral);

        var groups = AppTime.Groups.Select(g => (G: g, Sec: rows.Where(r => r.Group == g).Sum(r => r.Seconds))).ToList();
        bar.ColumnDefinitions.Clear(); bar.Children.Clear(); totals.Children.Clear();
        int col = 0;
        foreach (var (g, sec) in groups)
        {
            if (sec > 0)
            {
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(sec, GridUnitType.Star) });
                var piece = new Rectangle { Margin = new Thickness(0, 0, 2, 0) };
                piece.SetResourceReference(Shape.FillProperty, GroupBrush[g]);
                Grid.SetColumn(piece, col++); bar.Children.Add(piece);
            }
            var cell = new StackPanel();
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = new Rectangle { Width = 10, Height = 10, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Shape.FillProperty, GroupBrush[g]);
            label.Children.Add(dot); label.Children.Add(Bits.Caption(AppTime.GroupTitle(g)));
            var num = new TextBlock { Text = sec > 0 ? AppTime.Duration(sec) : "—", Margin = new Thickness(0, 4, 0, 0) };
            num.SetResourceReference(StyleProperty, "PkNum"); num.FontSize = 20;
            cell.Children.Add(label); cell.Children.Add(num);
            totals.Children.Add(cell);
        }
        summary.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;

        list.Children.Clear();
        if (rows.Count == 0)
        {
            list.Children.Add(Bits.Body(on ? L.T("Пока ничего не записано: время появится через несколько минут работы.") : L.T("Учёт выключен. Включите его ниже — и здесь появится, сколько времени в какой программе."), 13.5));
            list.Children[0].SetValue(MarginProperty, new Thickness(0, 10, 0, 0));
        }
        int max = rows.Count > 0 ? rows[0].Seconds : 1;
        foreach (var r in all ? rows : rows.Take(8)) list.Children.Add(Line(r, max));
        more.Visibility = !all && rows.Count > 8 ? Visibility.Visible : Visibility.Collapsed;
        more.Content = L.F("Ещё программ: {0}", rows.Count - 8);
    }

    private FrameworkElement Line(AppTime.Row r, int max)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 0), Height = 46 };
        foreach (var w in new[] { 40.0, -1, 130, 340, 120 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        var tile = new Border { Width = 30, Height = 30, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        tile.SetResourceReference(Border.BackgroundProperty, "Raised");
        var letter = new TextBlock { Text = r.Name.Length > 0 ? r.Name[..1].ToUpperInvariant() : "?", FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        letter.SetResourceReference(TextBlock.ForegroundProperty, GroupBrush[r.Group]);
        tile.Child = letter;
        var name = Bits.Body(r.Name, 14); name.VerticalAlignment = VerticalAlignment.Center; name.TextTrimming = TextTrimming.CharacterEllipsis; name.TextWrapping = TextWrapping.NoWrap;
        var group = Bits.Button(AppTime.GroupTitle(r.Group));
        group.Padding = new Thickness(10, 2, 10, 2); group.VerticalAlignment = VerticalAlignment.Center; group.FontSize = 12; group.MinHeight = 0; group.Height = 28;
        group.ToolTip = L.T("Сменить группу");
        group.Click += (_, _) => { AppTime.NextGroup(r.Exe, r.Group); Fill(); };
        var track = new Grid { Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, r.Seconds), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, max - r.Seconds), GridUnitType.Star) });
        var back = new Rectangle(); back.SetResourceReference(Shape.FillProperty, "Line"); Grid.SetColumnSpan(back, 2);
        var fill = new Rectangle(); fill.SetResourceReference(Shape.FillProperty, GroupBrush[r.Group]);
        track.Children.Add(back); track.Children.Add(fill);
        var time = new TextBlock { Text = AppTime.Duration(r.Seconds), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        time.SetResourceReference(StyleProperty, "PkNum"); time.FontSize = 15;
        Grid.SetColumn(name, 1); Grid.SetColumn(group, 2); Grid.SetColumn(track, 3); Grid.SetColumn(time, 4);
        g.Children.Add(tile); g.Children.Add(name); g.Children.Add(group); g.Children.Add(track); g.Children.Add(time);
        var line = new Border { Child = g, BorderThickness = new Thickness(0, 0, 0, 1) };
        line.SetResourceReference(Border.BorderBrushProperty, "Line");
        return line;
    }
}
