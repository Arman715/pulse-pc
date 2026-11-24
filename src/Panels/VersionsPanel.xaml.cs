using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>Ссылка под строкой версии: сайт производителя или программа (NVIDIA App).</summary>
public sealed class VersionLink
{
    public string Label { get; set; } = "";
    public string Url { get; set; } = "";
}

/// <summary>Карточка версии программы.</summary>
public sealed class VersionRowView
{
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Installed { get; set; } = "—";
    public string InstalledNote { get; set; } = "";
    public string Latest { get; set; } = "—";
    public string LatestNote { get; set; } = "";
    public string Verdict { get; set; } = "";
    public Severity Level { get; set; } = Severity.Info;
    public Brush LatestInk { get; set; } = Palette.Ink1;
    public Brush VerdictInk { get; set; } = Palette.Ink2;
    public List<VersionLink> Links { get; set; } = new();
    public bool HasLinks => Links.Count > 0;
    /// <summary>Значок карточки (контур 24×24).</summary>
    public Geometry Icon { get; set; }
    /// <summary>Чип в углу карточки: «последняя», «новая», «сверьте сами»; пусто — без чипа.</summary>
    public string ChipText { get; set; } = "";
    public PkKind ChipKind { get; set; } = PkKind.Neutral;

    public static readonly Geometry PulseIcon = Make("M2,12 H6 L9,5 L14,19 L17,12 H22");

    private static Geometry Make(string d) { var g = Geometry.Parse(d); g.Freeze(); return g; }
}

/// <summary>
/// Раздел «Обновление программы»: что установлено, что последнее, что нового. Драйверы и BIOS — в разделе «Драйверы».
/// Проверка по сети — в фоне (раз в сутки или кнопкой); открытие раздела ничего не меняет в системе.
/// Обновление программы — по кнопке: скачать, сверить SHA-256, запустить установщик и выйти.
/// </summary>
public partial class VersionsPanel : UserControl, ISystemPanel
{
    private PanelHost host;
    private bool checkingHere, updating, feedLoaded;

    public VersionsPanel()
    {
        InitializeComponent();
        SysLook.FitWidth(this, Root);
        SizeChanged += (_, _) => Layout();
        // Ключ «Обновить» в словаре — «Refresh» (обновить список); здесь это установка новой версии — «Update».
        BtnUpdate.Content = L.Pick("Обновить", "Update");
        VersionCheck.Changed += () => host?.Ui(() => { if (!checkingHere) Shown(); });
    }

    public void Attach(PanelHost h)
    {
        host = h;
        bool admin = h.Admin;
        AutoToggle.IsEnabled = FeedBox.IsEnabled = BtnUpdate.IsEnabled = admin;
        AdminNote.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;
        if (Portable.Enabled) AdminNote.Text = L.T("Это переносная версия: история и настройки — в папке Data рядом с программой, новые версии ставятся вручную.");
    }

    public void Shown()
    {
        if (host == null) return;
        Show();
        // Раз в сутки — и при открытии раздела, если плановая проверка ещё не успела.
        if (VersionCheck.AutoCheck(host.Settings) && VersionCheck.Due(host.Settings) && !VersionCheck.Checking && !checkingHere) StartCheck();
    }

    /// <summary>Широко — обновление рядом с «что нового»; узко — одно под другим.</summary>
    private void Layout()
    {
        double w = ActualWidth;
        SysLook.Flow(Rows, 1, 12);
        SysLook.Flow(UpdateBlock, w >= 820 ? 2 : 1, 12, w >= 820 ? new[] { 1.3, 1.0 } : null);
    }

    /// <summary>Карточки версий: «установлена → последняя», вывод и ссылки.</summary>
    private void ShowCards(IEnumerable<VersionRowView> rows)
    {
        Rows.Children.Clear();
        var template = (DataTemplate)FindResource("VersionCard");
        foreach (var r in rows) Rows.Children.Add(new ContentPresenter { Content = r, ContentTemplate = template });
        Layout();
    }

    /// <summary>«проверено сегодня в 12:53» — в пилюле у заголовка и в подписи раздела «Версии».</summary>
    private void ShowChecked(string text)
    {
        CheckedText.Text = text;
        VersionsHead.Note = text;
        Pill.Text = text;
        Pill.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    // ================================================================== показ

    private void Show()
    {
        var s = host.Settings;
        var app = VersionCheck.AppStatus(s);
        ShowCards(new[] { AppRow(app) });

        bool busy = checkingHere || VersionCheck.Checking;
        var last = VersionCheck.LastChecked(s);
        ShowChecked(busy ? L.T("проверяю…") : last is DateTime t ? L.F("проверено {0}", VersionCheck.When(t)) : L.T("ещё не проверялось"));
        BtnCheck.IsEnabled = !busy;

        bool newApp = app.Release != null && app.Diff > 0, known = app.Release != null;
        bool failed = app.Kind is FeedKind.Manifest or FeedKind.GitHub && app.Release == null && app.Error != "";
        State.Text = newApp ? L.F("Вышла новая версия «Пульс ПК» — {0}", app.Release.Version)
            : busy && !known ? L.T("Проверяю версию программы…")
            : known ? L.T("Программа последней версии")
            : failed ? L.T("Проверить новую версию не удалось")
            : L.T("Новая версия ещё не проверялась");
        Pill.Kind = newApp ? PkKind.Accent : failed ? PkKind.Warn : known ? PkKind.Good : PkKind.Neutral;

        // Обновление программы
        var auto = VersionCheck.AutoState(host.Admin);
        UpdateBlock.Visibility = newApp ? Visibility.Visible : Visibility.Collapsed;
        if (newApp)
        {
            UpdateLabel.Source = L.F("ПУЛЬС ПК {0}: ЧТО НОВОГО", app.Release.Version);
            UpdateHead.Note = Installer.Version + " → " + app.Release.Version;
            NotesHead.Note = L.F("Пульс ПК {0}", app.Release.Version);
            NotesList.ItemsSource = app.Release.Notes.Count > 0 ? app.Release.Notes : new List<string> { L.T("Описание изменений источник не прислал.") };
            BtnUpdate.IsEnabled = host.Admin && !updating;
            UpdateButtons.Visibility = Portable.Enabled ? Visibility.Collapsed : Visibility.Visible;
            PortableButtons.Visibility = Portable.Enabled ? Visibility.Visible : Visibility.Collapsed;
        }
        // Один вопрос: при первой найденной новой версии, если ставить самой здесь вообще можно.
        AskBlock.Visibility = newApp && auto.Ok && !VersionCheck.AutoAsked(s) ? Visibility.Visible : Visibility.Collapsed;
        ShowAutoInstall(s, auto, newApp ? app.Release.Version : null);
        ShowWhatsNew(s);

        AutoToggle.IsChecked = VersionCheck.AutoCheck(s);
        FeedHint.Text = L.T("Откуда программа узнаёт о своих новых версиях: адрес файла update.json (https://…/update.json) или репозиторий GitHub в виде «владелец/репозиторий».")
                        + " " + L.F("Сам установщик скачивается всегда из официальных выпусков {0} на GitHub и ставится, только если совпали контрольная сумма и подпись автора.", VersionCheck.DefaultFeed)
                        + " " + (app.Kind == FeedKind.None ? L.T("Пока источник не задан, новые версии нужно скачивать самому.") : L.T("Чтобы убрать источник, очистите поле и сохраните."));
        if (!feedLoaded || !FeedBox.IsKeyboardFocused && !BtnFeed.IsEnabled)
        {
            FeedBox.Text = VersionCheck.Feed(s);
            feedLoaded = true;
            BtnFeed.IsEnabled = false;
        }
    }

    private static string Day(DateTime? d) => d is DateTime x ? L.F("от {0}", Date(x)) : "";

    /// <summary>Дата цифрами в культуре языка: 17.11.2026 / 11/17/2026.</summary>
    private static string Date(DateTime d) => d.ToString("d", L.Culture);

    private static VersionRowView AppRow((FeedKind Kind, AppRelease Release, int Diff, string Error, DateTime? CheckedAt) a)
    {
        var row = new VersionRowView { Title = L.T("Пульс ПК"), Subtitle = Portable.Enabled ? L.T("эта программа, переносная версия") : L.T("эта программа"), Installed = Installer.Version, Icon = VersionRowView.PulseIcon };
        switch (a.Kind)
        {
            case FeedKind.None:
                row.LatestNote = L.T("источник не задан");
                row.Verdict = L.T("Источник обновлений не настроен. Пока новые версии программы нужно скачивать самому.");
                return row;
            case FeedKind.Invalid:
                row.Level = Severity.Warn;
                row.VerdictInk = Palette.Warn;
                row.Verdict = L.T("Источник обновлений записан непонятно — исправьте его ниже, в «Проверке».");
                return row;
        }
        if (a.Release == null)
        {
            row.Verdict = a.Error != "" ? L.F("Источник обновлений не ответил: {0}.", L.T(a.Error)) : L.T("Ещё не проверялось: нажмите «Проверить сейчас».");
            return row;
        }
        row.Latest = a.Release.Version;
        row.LatestNote = DateTime.TryParseExact(a.Release.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? Day(d) : "";
        if (a.Diff > 0)
        {
            row.Level = Severity.Warn;
            row.LatestInk = Palette.Accent;
            row.ChipText = L.T("новая"); row.ChipKind = PkKind.Accent;
            row.Verdict = Portable.Enabled
                ? L.T("Вышла новая версия. Переносная версия обновляется вручную: что изменилось и ссылка на страницу выпусков — ниже.")
                : L.T("Вышла новая версия. Что в ней изменилось и кнопка «Обновить» — ниже.");
        }
        else
        {
            row.Level = Severity.Ok;
            row.ChipText = L.T("последняя"); row.ChipKind = PkKind.Good;
            row.Verdict = L.T("Установлена последняя версия.");
        }
        return row;
    }

    // ================================================================== проверка

    private void StartCheck()
    {
        if (checkingHere) return;
        checkingHere = true;
        BtnCheck.IsEnabled = false;
        ShowChecked(L.T("проверяю…"));
        host.BeginBusy();
        var s = host.Settings;
        Task.Run(() =>
        {
            try { VersionCheck.Check(s, driver: false); }
            catch { }
            finally
            {
                host.EndBusy();
                host.Ui(() => { checkingHere = false; Shown(); });
            }
        });
    }

    private void BtnCheck_Click(object sender, RoutedEventArgs e)
    {
        if (host == null) return;
        Result.Text = "";
        StartCheck();
    }

    // ================================================================== настройки

    private void AutoToggle_Click(object sender, RoutedEventArgs e)
    {
        if (host == null || !host.Admin) return;
        host.Settings.SetBool("versions.auto", AutoToggle.IsChecked == true);
        VersionCheck.SaveSettings(host.Settings);
        Result.Text = AutoToggle.IsChecked == true ? L.T("Программа будет проверять новые версии сама раз в сутки.") : L.T("Сама программа больше не проверяет новые версии — только по кнопке «Проверить сейчас».");
    }

    private void FeedBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (host == null || !feedLoaded) return;
        BtnFeed.IsEnabled = host.Admin && FeedBox.Text.Trim() != VersionCheck.Feed(host.Settings);
        FeedResult.Text = "";
    }

    private void FeedBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && BtnFeed.IsEnabled) { BtnFeed_Click(sender, e); e.Handled = true; }
    }

    private void BtnFeed_Click(object sender, RoutedEventArgs e)
    {
        if (host == null || !host.Admin) return;
        string value = FeedBox.Text.Trim();
        var kind = VersionCheck.Classify(value, out string norm);
        if (kind == FeedKind.Invalid)
        {
            FeedResult.Text = L.T("Не понимаю такой источник. Нужен адрес https://…/update.json или «владелец/репозиторий» на GitHub. Файлы на диске и адреса http не принимаются.");
            FeedResult.Foreground = Palette.Warn;
            return;
        }
        if (kind == FeedKind.GitHub) value = norm;
        host.Settings.Set("update.feed", value == VersionCheck.DefaultFeed ? null : value);
        VersionCheck.SaveSettings(host.Settings);
        FeedBox.Text = value;
        BtnFeed.IsEnabled = false;
        FeedResult.Foreground = Palette.Ink3;
        if (kind == FeedKind.None)
        {
            FeedResult.Text = L.T("Источник убран: программа не будет искать свои новые версии.");
            Shown();
        }
        else
        {
            FeedResult.Text = L.T("Сохранено. Проверяю источник…");
            StartCheck();
        }
    }

    // ================================================================== обновление

    private void BtnUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (host == null || !host.Admin || updating) return;
        var rel = VersionCheck.AppStatus(host.Settings).Release;
        if (rel == null) return;
        if (GameHooks.InGame)
        {
            Result.Text = L.T("Сейчас идёт игра, и программа её записывает. Обновите после игры: при обновлении программа закроется.");
            return;
        }
        updating = true;
        BtnUpdate.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Progress.Target = 0;
        Result.Foreground = Palette.Ink3;
        Result.Text = L.T("Сверяю с официальным выпуском на GitHub…");
        host.BeginBusy();
        string folder = VersionCheck.UpdateFolder;
        Task.Run(() =>
        {
            var lastUi = DateTime.MinValue;
            try
            {
                if (!VersionCheck.UpdateFolderProtected)
                {
                    host.Ui(() => Finish(L.T("Не удалось создать защищённую папку %ProgramData%\\PulsePC — скачивать установщик в папку пользователя небезопасно. Обновите программу вручную, скачав установщик с GitHub."), Palette.Warn));
                    return;
                }
                // Адрес и контрольную сумму берём не из settings.json (его может переписать любая программа), а заново из выпуска.
                var official = VersionCheck.QueryOfficial(out string error);
                if (official == null)
                {
                    host.Ui(() => Finish(L.F("Официальный выпуск на GitHub не ответил: {0}. Ничего не скачано.", L.T(error)), Palette.Warn));
                    return;
                }
                if (VersionCheck.CompareVersions(official.Version, Installer.Version) <= 0)
                {
                    host.Ui(() => Finish(L.F("В официальном выпуске на GitHub нет версии новее установленной {0} (там {1}). Ничего не скачано.", Installer.Version, official.Version), Palette.Ink3));
                    return;
                }
                host.Ui(() => Result.Text = L.F("Скачиваю установщик {0}…", official.Version));
                var d = VersionCheck.Download(official, folder, (done, total) =>
                {
                    if ((DateTime.UtcNow - lastUi).TotalMilliseconds < 200) return;
                    lastUi = DateTime.UtcNow;
                    host.Ui(() =>
                    {
                        Result.Text = total > 0 ? L.F("Скачано {0} из {1}…", Fmt.Size(done), Fmt.Size(total)) : L.F("Скачано {0}…", Fmt.Size(done));
                        Progress.Target = total > 0 ? (double)done / total : 0;
                    });
                });
                if (!d.Ok)
                {
                    host.Ui(() => Finish(L.T(d.Message), Palette.Warn));
                    return;
                }
                using var run = VersionCheck.Launch(d.Path, official);
                if (!run.Started)
                {
                    host.Ui(() => Finish(L.T(d.Message) + " " + L.T(run.Message), Palette.Warn));
                    return;
                }
                host.Ui(() => Result.Text = L.T(d.Message) + " " + L.T(run.Message));
                // Выходим, только когда окно установщика открылось (он сам подаёт знак), а не через фиксированное время.
                var wait = VersionCheck.WaitForInstaller(run);
                host.Ui(() => Finish(L.T(d.Message) + " " + L.T(wait.Message), wait.Ready ? Palette.Ink1 : Palette.Warn));
                if (wait.Ready) VersionCheck.RequestExit();
            }
            catch (Exception ex) { host.Ui(() => Finish(L.F("Обновление не удалось: {0}", ex.Message), Palette.Warn)); }
            finally { host.EndBusy(); }
        });
    }

    private void Finish(string text, Brush ink)
    {
        updating = false;
        Progress.Visibility = Visibility.Collapsed;
        BtnUpdate.IsEnabled = host.Admin;
        Result.Text = text;
        Result.Foreground = ink;
    }

    // ================================================================== обновление без нажатия

    private void ShowAutoInstall(AppSettings s, (bool Ok, string Why) auto, string newVersion)
    {
        bool on = VersionCheck.AutoInstall(s);
        AutoInstallToggle.IsChecked = on && auto.Ok;
        AutoInstallToggle.IsEnabled = host.Admin && auto.Ok;
        if (!auto.Ok)
        {
            AutoInstallState.Text = auto.Why;
            return;
        }
        string error = s.Get(VersionCheck.KAutoError), failed = s.Get(VersionCheck.KAutoFailed);
        AutoInstallState.Text =
            !on ? (VersionCheck.AutoAsked(s) ? L.T("Выключено: новые версии ставятся только кнопкой «Обновить».") : "")
            : newVersion != null && failed == newVersion ? L.F("Версия {0} не встала сама ({1}). Обновите её кнопкой «Обновить» выше.", newVersion, L.T(error))
            : newVersion != null && error != "" ? L.F("Версия {0} пока не скачана: {1}. Программа попробует снова через час.", newVersion, L.T(error))
            : newVersion != null ? L.F("Версия {0} поставится сама: в первые минуты после запуска программы или когда вы отойдёте от компьютера — не во время игры.", newVersion)
            : L.T("Включено. Когда выйдет новая версия, она поставится сама — не во время игры.");
    }

    private void ShowWhatsNew(AppSettings s)
    {
        var recent = VersionCheck.RecentUpdate(s);
        WhatsNewBlock.Visibility = recent.Recent ? Visibility.Visible : Visibility.Collapsed;
        if (!recent.Recent) return;
        WhatsNewLabel.Source = L.F("ЧТО НОВОГО В {0}", Installer.Version);
        string when = recent.At is DateTime at ? VersionCheck.When(at) : "";
        WhatsNewText.Text = recent.From != "" ? L.F("Программа обновлена {0}: была версия {1}, теперь {2}.", when, recent.From, Installer.Version)
                                              : L.F("Программа обновлена {0} до версии {1}.", when, Installer.Version);
        var notes = VersionCheck.WhatsNew(s);
        WhatsNewList.ItemsSource = notes.Count > 0 ? notes : new List<string> { L.T("Описания изменений нет — оно на странице выпусков на GitHub.") };
    }

    private void SetAuto(bool on)
    {
        if (host == null || !host.Admin) return;
        VersionCheck.SetAutoInstall(host.Settings, on);
        Result.Foreground = Palette.Ink3;
        Result.Text = on ? L.T("Новые версии будут ставиться сами — не во время игры. После обновления придёт короткое уведомление.")
                         : L.T("Новые версии ставятся только кнопкой «Обновить».");
        Shown();
    }

    private void AutoYes_Click(object sender, RoutedEventArgs e) => SetAuto(true);
    private void AutoNo_Click(object sender, RoutedEventArgs e) => SetAuto(false);
    private void AutoInstallToggle_Click(object sender, RoutedEventArgs e) => SetAuto(AutoInstallToggle.IsChecked == true);

    private void Releases_Click(object sender, RoutedEventArgs e)
    {
        try { GameLibrary.OpenAsUser(Portable.ReleasesUrl); }
        catch { Result.Text = L.F("Не открылось. Адрес: {0}", Portable.ReleasesUrl); }
    }

    // ================================================================== ссылки

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not VersionLink link || link.Url == "") return;
        try { GameLibrary.OpenAsUser(link.Url); }
        catch { Result.Text = L.F("Не открылось. Адрес: {0}", link.Url); }
    }
}
