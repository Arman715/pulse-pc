using System.Windows;
using System.Windows.Controls;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// «Проверка дисков» (1.6, по одобренному макету 29.11.2026): у каждого диска — его собственное состояние (ошибки чтения,
/// износ) и проверка файловой системы средствами Windows; исправление — отдельной кнопкой, на системном — при перезагрузке.
/// </summary>
public sealed class DisksPanel : UserControl, ISystemPanel
{
    private PanelHost host;
    private readonly StackPanel root = new() { MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock verdict = Bits.Verdict(L.T("Проверка дисков"));
    private readonly StatusPill pill = new() { Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly StackPanel cards = new();
    private readonly Callout admin = new() { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
    private List<PhysDisk> phys = new();
    private readonly HashSet<string> busy = new();
    private readonly Dictionary<string, string> said = new();

    public DisksPanel()
    {
        var top = new WrapPanel();
        top.Children.Add(verdict); top.Children.Add(pill);
        root.Children.Add(top);
        root.Children.Add(Bits.Sub(L.T("Проверка читает диск средствами Windows (chkdsk /scan) и ничего не меняет. Исправление — отдельной кнопкой: ошибки в записях файловой системы Windows чинит сама. Физический износ диска программа не чинит — это лечится только заменой.")));
        admin.Text = L.T("Проверять и исправлять диски можно только с правами администратора.");
        root.Children.Add(admin);
        root.Children.Add(Bits.Head(L.T("Диски"), L.T("последняя проверка — у каждого своя")));
        root.Children.Add(cards);
        root.Children.Add(Bits.Head(L.F("Системный диск {0}", DiskCheck.SystemLetter + ":")));
        var sys = Bits.Body(L.F("На системном диске Windows исправляет ошибки только при перезагрузке, до входа в систему. Кнопка «Исправить при перезагрузке» назначит это, а перезагрузку вы делаете сами, когда удобно."), 13.5);
        sys.Margin = new Thickness(0, 10, 0, 0);
        root.Children.Add(sys);
        var note = Bits.Caption(L.T("Проверка занимает 1–10 минут и почти не нагружает компьютер. Во время игры не запускается."));
        note.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(note);
        var risk = new Callout { Kind = PkKind.Warn, Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
            Text = L.T("Исправление делается на ваш страх и риск. Перед ним скопируйте важное с диска; если у диска есть ошибки чтения, сначала сделайте копию, а исправлять — потом или не исправлять вовсе и заменить диск.") };
        root.Children.Add(risk);
        Content = root;
    }

    public void Attach(PanelHost h)
    {
        host = h;
        admin.Visibility = h.Admin ? Visibility.Collapsed : Visibility.Visible;
    }

    public void Shown()
    {
        if (host == null) return;
        Fill();
        Task.Run(Metrics.QueryDisks).ContinueWith(t => host.Ui(() => { phys = t.IsCompletedSuccessfully ? t.Result : new(); Fill(); }));
    }

    private void Fill()
    {
        cards.Children.Clear();
        var vols = DiskCheck.Volumes();
        int bad = 0;
        foreach (var v in vols)
        {
            string l = v.Name[..1].ToUpperInvariant();
            var last = DiskCheck.Last(host.Settings, l);
            var pd = phys.FirstOrDefault(p => p.Letters.Any(x => x.Equals(l, StringComparison.OrdinalIgnoreCase)));
            bool fsBad = last?.State is DiskCheck.State.SpotFix or DiskCheck.State.FullRepair;
            bool wearBad = pd != null && pd.Bad;
            if (fsBad || wearBad) bad++;
            cards.Children.Add(Card(v, l, last, pd, fsBad, wearBad));
        }
        if (vols.Count == 0) cards.Children.Add(Bits.Body(L.T("Windows не отдала список дисков."), 13.5));
        verdict.Text = bad == 0 ? L.T("Проверка дисков") : L.F("Проблемы на дисках: {0}", bad);
        (pill.Text, pill.Kind) = bad == 0 ? (L.T("ошибок не найдено"), PkKind.Good) : (L.T("есть что исправить"), PkKind.Warn);
        pill.Visibility = vols.Any(v => DiskCheck.Last(host.Settings, v.Name[..1]) != null) || bad > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement Card(DriveInfo v, string l, DiskCheck.Result last, PhysDisk pd, bool fsBad, bool wearBad)
    {
        var col = new StackPanel();
        // Заголовок: буква, модель · размер · роль, итог
        var head = new DockPanel();
        var letter = new TextBlock { Text = l + ":", FontSize = 22, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        letter.SetResourceReference(StyleProperty, "PkNum"); letter.FontSize = 22;
        DockPanel.SetDock(letter, Dock.Left);
        bool isSys = l == DiskCheck.SystemLetter;
        string label = string.Join(" · ", new[] { pd?.Name ?? v.VolumeLabel, $"{v.TotalSize / 1e9:0} " + L.T("ГБ"), isSys ? L.T("система") : (v.VolumeLabel.Length > 0 && pd != null ? v.VolumeLabel : "") }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var title = new TextBlock { Text = label, FontSize = 15.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var status = new StatusPill { VerticalAlignment = VerticalAlignment.Center };
        (status.Text, status.Kind) = busy.Contains(l) ? (L.T("проверяю…"), PkKind.Accent)
            : fsBad ? (L.F("найдены ошибки · {0:d MMMM}", last.At), PkKind.Warn)
            : last?.Note == "boot" ? (L.T("исправление при перезагрузке"), PkKind.Accent)
            : last?.State == DiskCheck.State.Fine ? (L.F("ошибок нет · {0:d MMMM}", last.At), PkKind.Good)
            : last?.State == DiskCheck.State.Failed ? (L.T("проверка не удалась"), PkKind.Warn)
            : (L.T("ещё не проверялся"), PkKind.Neutral);
        DockPanel.SetDock(status, Dock.Right);
        head.Children.Add(letter); head.Children.Add(status); head.Children.Add(title);
        col.Children.Add(head);

        // Состояние диска и файловой системы
        var grid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        string health = pd == null ? L.T("Windows не сообщает")
            : pd.ReportsFailure ? L.F("диск сообщает о неисправности («{0}») — скопируйте важное", pd.Health)
            : pd.ReadErrors > 0 ? L.F("ошибки чтения: {0:0} — диск изнашивается", pd.ReadErrors)
            : pd.Wear >= 80 ? L.F("износ {0:0} % — ресурс почти исчерпан", pd.Wear)
            : pd.HealthKnown && pd.ReadErrors == 0 ? L.T("в порядке, ошибок чтения нет")
            : pd.HealthKnown ? L.T("в порядке по данным диска; счётчик ошибок чтения не прочитан") : L.T("Windows не сообщает");
        string fs = busy.Contains(l) ? L.T("проверяется — обычно 1–10 минут")
            : last == null ? L.T("ещё не проверялась")
            : last.Note == "boot" ? L.T("исправление назначено на следующую перезагрузку")
            : last.State switch
            {
                DiskCheck.State.Fine => L.F("{0}, ошибок нет", v.DriveFormat),
                DiskCheck.State.SpotFix or DiskCheck.State.FullRepair => L.T("найдены ошибки в записях о файлах"),
                DiskCheck.State.ScanNeeded => L.T("Windows просит проверить ещё раз"),
                DiskCheck.State.Failed => L.F("проверка не удалась: {0}", last.Note),
                _ => L.T("итог неизвестен"),
            };
        Row(grid, 0, L.T("Состояние диска"), health, wearBad);
        Row(grid, 1, L.T("Файловая система"), fs, fsBad);
        col.Children.Add(grid);

        if (fsBad || wearBad)
        {
            string why = (fsBad ? (isSys ? L.T("Записи файловой системы Windows исправит при следующей перезагрузке, до входа в систему.")
                                         : L.F("Записи файловой системы Windows исправит сама: пока идёт исправление, диск {0} будет недоступен 5–20 минут — закройте игры и программы с него.", l + ":")) : "")
                         + (wearBad ? (fsBad ? " " : "") + L.T("Износ так не исправить: скопируйте важное с этого диска.") : "");
            var w = Bits.Body(why, 13.5); w.Margin = new Thickness(0, 10, 0, 0); w.MaxWidth = 860;
            col.Children.Add(w);
        }
        if (said.TryGetValue(l, out var msg)) { var m = Bits.Body(msg, 13.5); m.Margin = new Thickness(0, 10, 0, 0); col.Children.Add(m); }

        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        if (fsBad && last.Note != "boot")
        {
            var fix = Bits.Button(isSys ? L.T("Исправить при перезагрузке") : L.T("Исправить ошибки"), primary: true);
            fix.IsEnabled = host.Admin && !busy.Contains(l);
            fix.Click += (_, _) => Repair(l, isSys, last.State);
            buttons.Children.Add(fix);
        }
        var scan = Bits.Button(last == null ? L.T("Проверить") : L.T("Проверить ещё раз"));
        scan.IsEnabled = host.Admin && !busy.Contains(l);
        scan.Click += (_, _) => Scan(l);
        buttons.Children.Add(scan);
        col.Children.Add(buttons);

        var card = Bits.CardBox(col, new Thickness(22, 18, 22, 18));
        card.Margin = new Thickness(0, 12, 0, 0);
        if (fsBad || wearBad) card.SetResourceReference(Border.BorderBrushProperty, "Warn");
        return card;
    }

    private static void Row(Grid g, int r, string name, string value, bool warn)
    {
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var a = Bits.Body(name, 13.5); a.SetResourceReference(TextBlock.ForegroundProperty, "Ink3"); a.Margin = new Thickness(0, 3, 0, 3);
        var b = Bits.Body(value, 13.5); b.Margin = new Thickness(0, 3, 0, 3);
        if (warn) b.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        Grid.SetRow(a, r); Grid.SetRow(b, r); Grid.SetColumn(b, 1);
        g.Children.Add(a); g.Children.Add(b);
    }

    private void Scan(string l)
    {
        if (GameHooks.InGame) { said[l] = L.T("Идёт игра — проверку лучше сделать, когда игра закрыта."); Fill(); return; }
        busy.Add(l); said.Remove(l); Fill();
        host.BeginBusy();
        Capsule.Progress("disk:" + l, L.F("Проверка диска {0}", l + ":"), double.NaN, L.T("обычно 1–10 минут"));
        Task.Run(() => DiskCheck.Scan(host.Settings, l)).ContinueWith(t => host.Ui(() =>
        {
            Capsule.Finish("disk:" + l);
            host.EndBusy();
            busy.Remove(l);
            if (!t.IsCompletedSuccessfully) said[l] = L.T("Проверка не запустилась.");
            Fill();
        }));
    }

    private void Repair(string l, bool isSys, DiskCheck.State found)
    {
        // Предупреждение и советы — перед любым исправлением (просьба 29.11.2026): решение и риск — за человеком.
        bool worn = phys.FirstOrDefault(p => p.Letters.Any(x => x.Equals(l, StringComparison.OrdinalIgnoreCase)))?.Bad == true;
        string text = L.T("Исправление выполняет сама Windows, но делается на ваш страх и риск: программа не отвечает за данные на диске.") + "\n\n"
            + L.T("Перед исправлением:") + "\n"
            + "• " + L.T("Скопируйте важные файлы с этого диска на другой диск или в облако.") + "\n"
            + (worn ? "• " + L.T("У этого диска есть ошибки чтения или износ: сначала обязательно сделайте копию — долгая работа может его добить. Такой диск лучше заменить.") + "\n" : "")
            + (isSys ? "• " + L.T("Исправление пройдёт при следующей перезагрузке, до входа в Windows. Не выключайте компьютер, пока оно идёт.") + "\n"
                     : "• " + L.F("Закройте игры и программы, которые работают с диска {0}: на 5–20 минут он будет недоступен.", l + ":") + "\n"
                       + "• " + L.T("Не выключайте компьютер, пока идёт исправление.") + "\n")
            + "• " + L.T("Файлы, записи о которых испорчены, Windows может переложить в папку found.000 в корне диска.") + "\n\n"
            + L.T("Начать?");
        if (MessageBox.Show(Window.GetWindow(this), text, L.T("Исправление диска"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        busy.Add(l); said.Remove(l); Fill();
        host.BeginBusy();
        if (!isSys) Capsule.Progress("disk:" + l, L.F("Исправление диска {0}", l + ":"), double.NaN, L.T("до 20 минут"));
        Task.Run(() => DiskCheck.Repair(host.Settings, l, found)).ContinueWith(t => host.Ui(() =>
        {
            Capsule.Finish("disk:" + l);
            host.EndBusy();
            busy.Remove(l);
            said[l] = t.IsCompletedSuccessfully ? t.Result.Text : L.T("Исправление не запустилось.");
            Fill();
        }));
    }
}
