using System.Windows;
using System.Windows.Controls;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>Строка таблицы драйверов.</summary>
public sealed class DriverRowView
{
    public string Name { get; set; } = "";
    public string Sub { get; set; } = "";
    public string Installed { get; set; } = "—";
    public string InstalledNote { get; set; } = "";
    public string Latest { get; set; } = "";
    public string LatestNote { get; set; } = "";
    public string Why { get; set; } = "";
    public string LinkText { get; set; } = "";
    public string Url { get; set; } = "";
    public bool HasLink => LinkText != "" && Url != "";
    /// <summary>Разделитель сверху — у всех строк, кроме первой.</summary>
    public Thickness Top { get; set; }
}

/// <summary>
/// Раздел «Драйверы»: что установлено, что новее в официальных каталогах, что сверить самому, и BIOS. Программа ничего не скачивает
/// и не ставит — только ссылки на официальные страницы и в обновления Windows. Обновление самой программы — в «Прочем».
/// </summary>
public partial class DriversPanel : UserControl, ISystemPanel
{
    private PanelHost host;
    private int generation;
    private bool checkingHere, okOpen;
    private List<DriverItem> items = new();

    public DriversPanel()
    {
        InitializeComponent();
        SysLook.FitWidth(this, Root);
        SizeChanged += (_, _) => SysLook.Flow(BiosGrid, ActualWidth >= 640 ? 2 : 1, 10);
        BiosStable.Text = L.T("Если компьютер работает стабильно, обновлять BIOS не обязательно. Отключение питания во время прошивки может вывести плату из строя.");
        BiosReset.Text = L.T("После прошивки настройки BIOS сбрасываются, в том числе профиль разгона памяти (XMP или EXPO): запишите их заранее и включите снова.");
        DriverCheck.Changed += () => host?.Ui(() => { if (!checkingHere) Reload(); });
        VersionCheck.Changed += () => host?.Ui(() => { if (!checkingHere && IsVisible) Reload(); });
    }

    public void Attach(PanelHost h)
    {
        host = h;
        AutoToggle.IsEnabled = h.Admin;
    }

    public void Shown()
    {
        if (host == null) return;
        AutoToggle.IsChecked = DriverCheck.Auto(host.Settings);
        Reload();
        if (DriverCheck.Auto(host.Settings) && DriverCheck.Due() && !DriverCheck.Checking && !checkingHere && !GameHooks.InGame) StartCheck();
    }

    private void Reload()
    {
        int gen = ++generation;
        var hw = host.Hardware();
        var s = host.Settings;
        Task.Run(() =>
        {
            List<DriverItem> list = null;
            BiosInfo bios = null;
            var cat = DriverCheck.Cached();
            DriverStatus nv = null;
            try
            {
                var gpu = VersionCheck.SafeMainGpu();
                nv = VersionCheck.DriverStatusFor(gpu, s);
                bios = VersionCheck.ReadBios(hw);
                list = DriverCheck.Build(DriverCheck.Installed(), cat, gpu, nv, bios);
            }
            catch (Exception ex) { Log.Error("раздел «Драйверы»", ex); }
            host.Ui(() => { if (gen == generation) Show(list ?? new(), cat, nv, bios ?? new BiosInfo()); });
        });
    }

    // ================================================================== показ

    private void Show(List<DriverItem> list, DriverCatalog cat, DriverStatus nv, BiosInfo bios)
    {
        items = list;
        bool busy = checkingHere || DriverCheck.Checking;
        bool known = cat != null || nv is { Checked: true }, complete = DriverCheck.Complete(cat) && nv is not { Error: not "" };
        var fresh = list.Where(i => i.State == DriverState.Newer).ToList();
        var self = list.Where(i => i.State == DriverState.CheckYourself).ToList();
        var ok = list.Where(i => i.State == DriverState.Ok).ToList();

        State.Text = busy && !known ? L.T("Проверяю драйверы…")
            : fresh.Count > 0 ? L.F("Новые версии есть у {0}", Fmt.Plural(fresh.Count, "драйвера", "драйверов", "драйверов"))
            : known && !complete ? L.T("Проверить удалось не всё")
            : known ? L.T("Новее в официальных каталогах нет")
            : L.T("Драйверы ещё не проверялись");
        Pill.Kind = fresh.Count > 0 ? PkKind.Accent : known && !complete ? PkKind.Warn : known ? PkKind.Good : PkKind.Neutral;
        Pill.Text = busy ? L.T("проверяю…") : cat != null ? L.F("проверено {0}", VersionCheck.When(cat.At)) : L.T("ещё не проверялось");
        Pill.Visibility = Visibility.Visible;
        BtnCheck.IsEnabled = !busy;
        Note.Text = busy ? L.T("Спрашиваю Microsoft, NVIDIA, Intel и AMD. Поиск Windows занимает до минуты.") : "";

        NewCount.Text = known ? fresh.Count.ToString(L.Culture) : "—";
        NewCount.SetResourceReference(TextBlock.ForegroundProperty, fresh.Count > 0 ? "Accent" : "Ink1");
        CheckCount.Text = list.Count > 0 ? self.Count.ToString(L.Culture) : "—";
        OkCount.Text = known ? ok.Count.ToString(L.Culture) : "—";

        Fill(NewBlock, NewList, fresh);
        Fill(CheckBlock, CheckList, self);
        OkBlock.Visibility = known && ok.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OkList.ItemsSource = Rows(ok);
        ShowOk(ok.Count);

        var errors = new List<string>();
        if (cat != null)
        {
            // Причины хранятся по-русски, переводятся при показе.
            if (cat.WindowsError != "") errors.Add(L.F("Центр обновления Windows: {0}.", L.T(cat.WindowsError)));
            if (cat.IntelError != "") errors.Add(L.F("Каталог Intel: {0}.", L.T(cat.IntelError)));
            if (cat.AmdError != "") errors.Add(L.F("Сайт AMD: {0}.", L.T(cat.AmdError)));
        }
        if (nv is { Error: not "" }) errors.Add(L.F("Сервис NVIDIA: {0}.", L.T(nv.Error)));
        Errors.Text = string.Join(" ", errors);

        string board = bios.Laptop && bios.SystemModel != "" ? (bios.Maker + " " + bios.SystemModel).Trim() : (bios.Maker + " " + bios.Model).Trim();
        BiosList.ItemsSource = new[] { new DriverRowView
        {
            Name = board == "" ? "BIOS" : board, Sub = bios.Laptop ? L.T("BIOS ноутбука") : L.T("BIOS платы"),
            Installed = bios.Version == "" ? "—" : bios.Version,
            InstalledNote = bios.Date is DateTime d ? Day(d) : "",
            Why = (bios.Date != null && bios.AgeDays > 0 ? L.F("Выпущен {0} назад.", VersionCheck.BiosAge(bios)) + " " : "") + L.T("Последнюю версию программа не проверяет: сайты производителей плат не отвечают программам."),
            LinkText = bios.PageUrl != "" ? L.T("Страница BIOS") : L.T("Найти в интернете"), Url = bios.PageUrl != "" ? bios.PageUrl : bios.SearchUrl,
        } };
    }

    private void Fill(FrameworkElement block, ItemsControl list, List<DriverItem> rows)
    {
        block.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        list.ItemsSource = Rows(rows);
    }

    private void ShowOk(int n)
    {
        BtnOk.Content = okOpen ? L.T("Скрыть") : L.F("Показать: {0}", Fmt.Plural(n, "драйвер", "драйвера", "драйверов"));
        OkCard.Visibility = okOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private static List<DriverRowView> Rows(List<DriverItem> list) => list.Select((i, n) => new DriverRowView
    {
        Name = i.Name, Sub = i.Source == "" ? i.Kind : i.Kind + " · " + i.Source,
        Installed = i.Installed == "" ? "—" : i.Installed, InstalledNote = i.InstalledDate is DateTime d ? Day(d) : "",
        Latest = i.Latest, LatestNote = string.Join(", ", new[] { i.LatestDate is DateTime l ? Day(l) : "", i.LatestNote }.Where(x => x != "")),
        Why = i.Why, LinkText = i.State == DriverState.Ok ? "" : i.LinkText, Url = i.Url, Top = new Thickness(0, n == 0 ? 0 : 1, 0, 0),
    }).ToList();

    private static string Day(DateTime d) => d.ToString(L.En ? "MMMM d, yyyy" : "d MMMM yyyy", L.Culture);

    // ================================================================== действия

    private void StartCheck()
    {
        if (checkingHere) return;
        checkingHere = true;
        host.BeginBusy();
        Reload();
        var s = host.Settings;
        Task.Run(() =>
        {
            try { DriverCheck.Check(s); }
            catch (Exception ex) { Log.Error("проверка драйверов", ex); }
            finally
            {
                host.EndBusy();
                host.Ui(() => { checkingHere = false; Reload(); });
            }
        });
    }

    private void BtnCheck_Click(object sender, RoutedEventArgs e) { if (host != null) StartCheck(); }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        okOpen = !okOpen;
        ShowOk(items.Count(i => i.State == DriverState.Ok));
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(DriverCheck.AsText(items)); Note.Text = L.T("Список скопирован."); }
        catch { Note.Text = L.T("Не удалось скопировать: буфер обмена занят другой программой."); }
    }

    private void AutoToggle_Click(object sender, RoutedEventArgs e)
    {
        if (host == null || !host.Admin) return;
        host.Settings.SetBool("drivers.auto", AutoToggle.IsChecked == true);
        VersionCheck.SaveSettings(host.Settings);
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DriverRowView r || r.Url == "") return;
        try { GameLibrary.OpenAsUser(r.Url); }
        catch { Note.Text = L.F("Не открылось. Адрес: {0}", r.Url); }
    }
}
