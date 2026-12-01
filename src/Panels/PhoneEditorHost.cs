using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Вкладка «Раскладка»: страница редактора (Web\panel\editor, задача 2) в WebView2.
///  • WebView2 создаётся, только когда вкладка на экране, и освобождается, когда раздел закрыт или окно свёрнуто (Close):
///    его процессы не держат память, пока редактор не нужен. Папка данных — %LOCALAPPDATA%\PulsePC\WebView2.
///  • Переходить можно только на адрес PanelEditor.Url() (рамке — в папку editor/): остальное отменяется, новые окна не открываются.
///  • Мост: страница шлёт {t:'key?'} (ключ — ответом), {t:'addApp'} — здесь диалог выбора .exe/.lnk и AppCatalog.AddCustom,
///    {t:'shown', device, orient} — какой телефон и поворот она показывает. Программа шлёт ей {t:'theme'} (цвета обвязки из темы
///    программы: при открытии — ещё до первой отрисовки, и при смене темы или стиля), {t:'device', id} и {t:'orient', o}.
///  • Над редактором — строка WPF (макет телефон-вкладки.html): метки телефонов (чью раскладку править), «вертикально /
///    горизонтально» и «Скопировать с…» (то же копирование, что в «Телефонах и правах»). Видна, пока редактор открыт.
///  • Без среды WebView2 (LTSC, вырезана твикером) — кнопка «Открыть редактор в браузере» (GameLibrary.OpenAsUser).
///  • Адрес редактора содержит ключ: он не пишется в журнал программы ни здесь, ни при ошибках.
///  • В режиме снимков (--render-panel) — неподвижная заглушка: WebView2 в снимок не попадает.
/// </summary>
public sealed class PhoneEditorHost : Grid
{
    // ── строка над редактором
    private readonly Grid bar = new() { Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
    private readonly WrapPanel pills = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly (Border Box, RadioButton[] Items) orientSeg;
    private readonly Button copyFrom = PhoneUi.Button(L.T("Скопировать с…"));
    /// <summary>Чью раскладку показывает редактор (его ответ shown или выбор в строке); null — ещё не известно (первый телефон).</summary>
    private string device;
    private string orient = "p";
    private string chosenOrient = "p";     // поворот, который выбрал пользователь: при перезагрузке страницы возвращается он (SendChoice)
    private string pillsShown = "";
    private bool syncing;
    private string themeSent;
    private string themeScript, themeScriptJson;
    private CoreWebView2 themeCore;           // ядро, которому принадлежит номер themeScript
    /// <summary>Попросить раздел открыть вкладку «Подключение» (сервер выключен — редактору некуда подключиться).</summary>
    public event Action WantConnect;
    /// <summary>«Открыть снова» на заглушке «Редактор закрыт на время игры».</summary>
    public event Action WantReopen;

    private readonly Border cover = new() { Padding = new Thickness(28, 24, 28, 24), BorderThickness = new Thickness(1) };
    private WebView2 view;
    private string url;
    private bool opening;
    private int generation;
    private PanelHost host;
    /// <summary>Что показано вместо редактора: placeholder, server, runtime (нет среды), startfail (не запустилась), crash; null — заглушки нет.</summary>
    private string coverKind;

    public PhoneEditorHost()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        cover.SetResourceReference(Border.BorderBrushProperty, "Line");
        cover.SetResourceReference(Border.BackgroundProperty, "Raised");
        SetRow(cover, 1);
        Children.Add(cover);

        // Строка над редактором: «Раскладка телефона» · метки телефонов · вертикально / горизонтально · Скопировать с…
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var cap = PhoneUi.Text(L.T("Раскладка телефона"), "Caption");
        cap.VerticalAlignment = VerticalAlignment.Center;
        cap.Margin = new Thickness(0, 0, 12, 0);
        bar.Children.Add(cap);
        System.Windows.Automation.AutomationProperties.SetName(pills, L.T("Чью раскладку править"));
        pills.Margin = new Thickness(0, 0, 12, 0);
        SetColumn(pills, 1);
        bar.Children.Add(pills);
        orientSeg = Bits.Seg("phone-orient-" + GetHashCode(), L.T("вертикально"), L.T("горизонтально"));
        orientSeg.Box.VerticalAlignment = VerticalAlignment.Center;
        orientSeg.Items[0].IsChecked = true;
        orientSeg.Items[0].Checked += (_, _) => SetOrient("p");
        orientSeg.Items[1].Checked += (_, _) => SetOrient("l");
        SetColumn(orientSeg.Box, 2);
        bar.Children.Add(orientSeg.Box);
        copyFrom.Margin = new Thickness(10, 0, 0, 0);
        copyFrom.VerticalAlignment = VerticalAlignment.Center;
        copyFrom.ToolTip = L.T("Заменить раскладку этого телефона копией раскладки другого");
        copyFrom.Click += (_, _) => PhoneRightsView.CopyLayoutMenu(copyFrom, Current());
        SetColumn(copyFrom, 3);
        bar.Children.Add(copyFrom);
        Children.Add(bar);
    }

    public void Attach(PanelHost host) => this.host = host;

    /// <summary>Вкладка на экране: создать WebView2 (если ещё нет) и открыть редактор; адрес сменился (новый ключ) — открыть заново.</summary>
    public async void Open()
    {
        if (PanelHarness.Rendering) { ShowCover("placeholder", Placeholder); return; }
        string want = PanelEditor.UrlNoKey();
        if (want == null) { Close(); ShowCover("server", ServerOff); return; }
        if (view != null)
        {
            if (want != url && view.CoreWebView2 != null) { url = want; view.CoreWebView2.Navigate(url); }
            RefreshBar();
            return;
        }
        if (opening) return;
        if (!RuntimeInstalled()) { ShowCover("runtime", NoRuntime); return; }

        opening = true;
        int gen = ++generation;
        var v = new WebView2 { AllowExternalDrop = false };          // файл, брошенный на редактор, не открывается в нём
        // До загрузки страницы — цвет бумаги программы, а не белый.
        if (TryFindResource("Base") is System.Windows.Media.SolidColorBrush paper)
            v.DefaultBackgroundColor = System.Drawing.Color.FromArgb(paper.Color.A, paper.Color.R, paper.Color.G, paper.Color.B);
        SetRow(v, 1);
        Children.Add(v);
        try
        {
            // Переносная версия — рядом с программой, в её папке Data; обычная — %LOCALAPPDATA%\PulsePC\WebView2.
            string data = Portable.Enabled && Portable.DataDir.Length > 0
                ? System.IO.Path.Combine(Portable.DataDir, "WebView2")
                : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PulsePC", "WebView2");
            // Чужие переменные окружения (другая среда, папка данных, ключи запуска) редактору не нужны: в программе с правами
            // администратора они подменили бы среду.
            foreach (var name in new[] { "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", "WEBVIEW2_USER_DATA_FOLDER", "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "WEBVIEW2_RELEASE_CHANNEL_PREFERENCE" })
                Environment.SetEnvironmentVariable(name, null, EnvironmentVariableTarget.Process);
            var env = await CoreWebView2Environment.CreateAsync(null, data);
            await v.EnsureCoreWebView2Async(env);
            if (gen != generation) { Children.Remove(v); v.Dispose(); return; }        // пока создавался, вкладку закрыли
            var core = v.CoreWebView2;
            var s = core.Settings;
            s.IsReputationCheckingRequired = false;
#if !DEBUG
            s.AreDevToolsEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;                 // F5, Ctrl+P, Ctrl+F и прочие клавиши браузера
#endif
            s.AreDefaultContextMenusEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.AreHostObjectsAllowed = false;
            s.IsBuiltInErrorPageEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) => { if (!PhoneSection.EditorNavigationAllowed(e.Uri, url, false)) e.Cancel = true; };
            core.FrameNavigationStarting += (_, e) => { if (!PhoneSection.EditorNavigationAllowed(e.Uri, url, true)) e.Cancel = true; };
            core.DownloadStarting += (_, e) => e.Cancel = true;
            // Программа работает с правами администратора: камера, микрофон, уведомления, буфер и прочее странице не нужны.
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.WebMessageReceived += OnMessage;
            // Цвета темы — до первой отрисовки (страница берёт window.__pulseTheme), после загрузки — ещё раз сообщением,
            // и выбор телефона и поворот из строки над редактором.
            await SetThemeScript(v);
            if (gen != generation) { Children.Remove(v); v.Dispose(); return; }    // пока ждали, вкладку закрыли
            core.NavigationCompleted += (_, e) => { if (e.IsSuccess && view == v) { themeSent = null; SendTheme(); SendChoice(); } };
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)) return;
                host?.Ui(() => { if (view == v) { Close(); ShowCover("crash", Crashed); } });
            };
            view = v;
            url = PanelEditor.UrlNoKey();                                // ключа в адресе нет: страница просит его по мосту
            if (url == null) { Close(); ShowCover("server", ServerOff); return; }
            core.Navigate(url);
            cover.Visibility = Visibility.Collapsed;
            coverKind = null;
            RefreshBar();
        }
        catch (Exception ex)
        {
            // Текст ошибки без адреса: в адресе редактора ключ.
            Log.Error("телефон: редактор раскладки (WebView2)", new Exception(ex.GetType().Name + ": " + ex.Message));
            Children.Remove(v);
            try { v.Dispose(); } catch { }
            // Среда есть, но не запустилась (папка данных, политика, сбой) — своё сообщение, не «нет среды».
            if (gen == generation) { view = null; url = null; failure = ex.GetType().Name; ShowCover("startfail", StartFailed); }
        }
        finally { if (gen == generation) opening = false; }
    }

    /// <summary>Освободить WebView2 (раздел закрыт, окно свёрнуто к часам или свёрнуто).</summary>
    public void Close()
    {
        generation++;
        opening = false;
        if (coverKind is "runtime" or "crash" or "startfail") coverKind = "";      // при следующем входе в раздел — проверить заново
        if (view == null) return;
        var v = view;
        view = null; url = null; themeSent = null; themeScript = null; themeScriptJson = null; themeCore = null;
        bar.Visibility = Visibility.Collapsed;
        Children.Remove(v);
        try { v.Dispose(); } catch (Exception ex) { Log.Error("телефон: закрытие редактора", ex); }
    }

    /// <summary>Сервер включили или выключили, ключ сменился — открыть, закрыть или перейти на новый адрес.</summary>
    public void Refresh()
    {
        if (!IsVisible && !PanelHarness.Rendering) return;
        RefreshBar();
        SendTheme();
        // После сбоя WebView2 сам не перезапускается (кнопка «Открыть снова»), без среды — проверяется заново при входе в раздел.
        if (coverKind is "crash" or "runtime" or "startfail" or "placeholder") return;
        string want = PanelEditor.UrlNoKey();
        if (view == null && !opening) Open();
        else if (view != null && want == null) { Close(); ShowCover("server", ServerOff); }
        else if (view != null && want != url) Open();
    }

    /// <summary>Идёт игра: WebView2 не держится (процессы и память), на его месте заглушка с «Открыть снова».</summary>
    public void ShowGame()
    {
        if (coverKind == "game" && view == null) return;
        Close();
        ShowCover("game", GameCover);
    }

    private UIElement GameCover()
    {
        var col = Column();
        col.Children.Add(PhoneUi.Strong(L.T("Редактор закрыт на время игры"), 16));
        var t = PhoneUi.Text(L.T("Окно редактора — отдельный набор процессов браузера, пока идёт игра он не нужен. Раскладки телефонов не пострадали, телефон работает как обычно."), "Body");
        t.Margin = new Thickness(0, 6, 0, 14);
        col.Children.Add(t);
        var again = PhoneUi.Button(L.T("Открыть снова"));
        again.Click += (_, _) => { coverKind = null; WantReopen?.Invoke(); };
        col.Children.Add(again);
        return col;
    }

    private static bool RuntimeInstalled()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch { return false; }
    }

    /// <summary>Мост страницы: только {t:'addApp'} со своей страницы — выбрать программу на этом ПК.</summary>
    private void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (view == null || !PhoneSection.EditorNavigationAllowed(e.Source, url, false)) return;
        string json;
        try { json = e.WebMessageAsJson; } catch { return; }
        if (PhoneSection.IsKeyRequest(json))
        {
            // Ключ — только своей странице, по мосту: в адрес и в папку данных WebView2 он не попадает.
            try { view.CoreWebView2.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new { t = "key", key = PanelEditor.Token() })); }
            catch (Exception ex) { Log.Error("телефон: ключ редактору", new Exception(ex.GetType().Name)); }
            return;
        }
        if (PhoneSection.EditorShownChoice(json, out var shownDevice, out var shownOrient))
        {
            // Страница сменила телефон (свой исчез, первый вход) или поворот — строка над редактором отмечает их.
            // «shown» с пустым телефоном (страница шлёт его при загрузке) выбором не считается: EditorShownChoice его отбрасывает.
            device = shownDevice;
            orient = chosenOrient = shownOrient;
            pillsShown = "";
            RefreshBar();
            return;
        }
        if (!PhoneSection.IsAddApp(json)) return;
        // Диалог — не внутри обработчика сообщения WebView2 (вложенный цикл сообщений в нём), а следом.
        Dispatcher.BeginInvoke(new Action(PickApp));
    }

    private bool picking;

    /// <summary>«Добавить свою программу…»: выбор .exe/.lnk, AppCatalog.AddCustom и ответ странице {t:'appAdded', id, name}.</summary>
    private void PickApp()
    {
        if (picking || view == null) return;
        picking = true;
        try { PickAppCore(); } finally { picking = false; }
    }

    private void PickAppCore()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("Своя программа для кнопки"),
            Filter = L.T("Программы и ярлыки") + " (*.exe; *.lnk)|*.exe;*.lnk",
            DereferenceLinks = false, CheckFileExists = true, Multiselect = false,
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        string id = AppCatalog.AddCustom(dlg.FileName);
        if (id == null) MessageBox.Show(Window.GetWindow(this), L.T("Эту программу добавить нельзя: нужен файл .exe или ярлык .lnk, который есть на диске."), L.T("Пульс ПК"), MessageBoxButton.OK, MessageBoxImage.Warning);
        else
        {
            Log.Info("телефон: своя программа добавлена из редактора раскладки");
            try { view?.CoreWebView2?.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new { t = "appAdded", id, name = AppCatalog.Find(id)?.Name ?? "" })); }
            catch (Exception ex) { Log.Error("телефон: ответ редактору", new Exception(ex.GetType().Name)); }
        }
    }

    // ================================================================== строка над редактором
    /// <summary>Телефон, чью раскладку правят: выбранный (ответ страницы или метка), иначе первый.</summary>
    private string Current()
    {
        var list = Remote.Devices();
        return list.Any(d => d.Id == device) ? device : list.FirstOrDefault()?.Id;
    }

    /// <summary>Метки телефонов, поворот и «Скопировать с…»; строка видна, пока редактор открыт (или в снимке) и телефоны есть.</summary>
    private void RefreshBar()
    {
        var list = Remote.Devices();
        bool show = (view != null || coverKind == "placeholder") && list.Count > 0;
        bar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        string cur = Current();
        string sig = string.Join("|", list.Select(d => d.Id + "/" + d.Name + "/" + PhoneUi.Online(d))) + "#" + cur;
        if (sig != pillsShown)
        {
            pillsShown = sig;
            pills.Children.Clear();
            foreach (var d in list) pills.Children.Add(Pill(d, d.Id == cur));
        }
        syncing = true;
        try { orientSeg.Items[orient == "l" ? 1 : 0].IsChecked = true; }
        finally { syncing = false; }
        copyFrom.IsEnabled = list.Count > 1 && cur != null;
    }

    /// <summary>Метка телефона, как фильтры «Журнала»: выбранная — рамка тушью; точка — на связи.</summary>
    private Button Pill(RemoteDevice d, bool on)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var dot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, PhoneUi.Online(d) ? "Good" : "Ink4");
        row.Children.Add(dot);
        var t = PhoneUi.Text(d.Name, "Caption");
        t.TextWrapping = TextWrapping.NoWrap;
        t.MaxWidth = 180;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        t.SetResourceReference(TextBlock.ForegroundProperty, on ? "Ink1" : "Ink2");
        if (on) t.FontWeight = FontWeights.SemiBold;
        row.Children.Add(t);
        var box = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(10, 4, 12, 5), Child = row };
        box.SetResourceReference(Border.BorderBrushProperty, on ? "Ink1" : "Line");
        box.SetResourceReference(Border.BackgroundProperty, on ? "Raised" : "Base");
        var b = new Button { Content = box, Margin = new Thickness(0, 3, 8, 3), Style = PhoneUi.PlainButton, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(b, d.Name);
        string id = d.Id;
        b.Click += (_, _) =>
        {
            if (id == Current()) return;
            device = id;
            pillsShown = "";
            RefreshBar();
            Post(new { t = "device", id });
        };
        return b;
    }

    private void SetOrient(string o)
    {
        if (syncing || o == orient) return;
        orient = chosenOrient = o;
        Post(new { t = "orient", o });
    }

    /// <summary>Страница загрузилась заново: показать тот же телефон и поворот, что выбраны в строке.</summary>
    private void SendChoice()
    {
        string cur = Current();
        if (cur != null) Post(new { t = "device", id = cur });
        if (chosenOrient == "l") Post(new { t = "orient", o = chosenOrient });
    }

    private void Post(object message)
    {
        try { view?.CoreWebView2?.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(message)); }
        catch (Exception ex) { Log.Error("телефон: сообщение редактору", new Exception(ex.GetType().Name)); }
    }

    // ================================================================== цвета темы для обвязки редактора
    /// <summary>Цвета темы программы сейчас (кисти Base, Raised, Line, Ink1–4, Accent, Good, Warn, Bad) — сообщение theme.</summary>
    private string ThemeJson() => PhoneSection.EditorTheme(key => TryFindResource(key) is SolidColorBrush b ? b.Color : null, Theme.Dark);

    /// <summary>Отдать цвета странице, если они сменились (тема или стиль); каждые 2 с — сравнение строки, без отправки.</summary>
    private void SendTheme()
    {
        if (view?.CoreWebView2 == null) return;
        string json = ThemeJson();
        if (json == themeSent) return;
        themeSent = json;
        try { view.CoreWebView2.PostWebMessageAsJson(json); }
        catch (Exception ex) { Log.Error("телефон: цвета редактору", new Exception(ex.GetType().Name)); }
        if (themeScript != null && themeScriptJson != json) _ = SetThemeScript(view);
    }

    /// <summary>
    /// Цвета до первой отрисовки: скрипт программы при создании документа кладёт их в window.__pulseTheme (editor.js берёт
    /// их сразу; CSP страницы на скрипты программы не действует). Без него страница мигнула бы тёмными цветами в светлой теме.
    /// </summary>
    private async System.Threading.Tasks.Task SetThemeScript(Microsoft.Web.WebView2.Wpf.WebView2 v)
    {
        try
        {
            var core = v.CoreWebView2;
            if (core == null) return;
            if (themeScript != null && themeCore == core) core.RemoveScriptToExecuteOnDocumentCreated(themeScript);
            string json = ThemeJson();
            string id = await core.AddScriptToExecuteOnDocumentCreatedAsync("window.__pulseTheme=" + json + ";");
            // Пока ждали, окно могли пересоздать: номер скрипта храним, только если ядро то же (чужой номер удалить нельзя).
            bool same;
            try { same = v.CoreWebView2 == core; } catch { same = false; }
            if (same) { themeCore = core; themeScript = id; themeScriptJson = json; }
        }
        catch (Exception ex) { Log.Error("телефон: цвета редактору до загрузки", new Exception(ex.GetType().Name)); }
    }

    // ================================================================== заглушки
    private void ShowCover(string kind, Func<UIElement> make)
    {
        // Заглушка снимка — сами карточки редактора, без рамки сообщения.
        bool plain = kind == "placeholder";
        cover.Padding = plain ? new Thickness(0) : new Thickness(28, 24, 28, 24);
        cover.BorderThickness = new Thickness(plain ? 0 : 1);
        if (plain) cover.Background = Brushes.Transparent; else cover.SetResourceReference(Border.BackgroundProperty, "Raised");
        if (coverKind != kind || cover.Child == null) cover.Child = make();
        coverKind = kind;
        cover.Visibility = Visibility.Visible;
        RefreshBar();
    }

    private static StackPanel Column() => new() { MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };

    private UIElement NoRuntime()
    {
        var col = Column();
        col.Children.Add(PhoneUi.Strong(L.T("Редактор раскладки откроется в браузере"), 16));
        var t = PhoneUi.Text(L.T("На этом компьютере нет среды Microsoft Edge WebView2, в которой редактор показывается прямо в окне программы (её убирают сборки Windows LTSC и твикеры). В браузере редактор тот же: плитки, страницы, программы для кнопок. Адрес работает только на этом компьютере."), "Body");
        t.Margin = new Thickness(0, 6, 0, 14);
        col.Children.Add(t);
        col.Children.Add(BrowserButton("Primary"));
        var hint = PhoneUi.Text(L.T("Свою программу для кнопки в браузере не добавить — только из окна программы, со средой WebView2."), "Caption");
        hint.Margin = new Thickness(0, 12, 0, 0);
        col.Children.Add(hint);
        return col;
    }

    private string failure = "";

    private UIElement StartFailed()
    {
        var col = Column();
        col.Children.Add(PhoneUi.Strong(L.T("Редактор раскладки не запустился"), 16));
        var t = PhoneUi.Text(L.F("Среда Microsoft Edge WebView2 на компьютере есть, но открыть в ней редактор не получилось ({0}). Подробности — в журнале программы. Редактор можно открыть в браузере — он тот же.", failure), "Body");
        t.Margin = new Thickness(0, 6, 0, 14);
        col.Children.Add(t);
        var row = new WrapPanel();
        var again = PhoneUi.Button(L.T("Попробовать снова"));
        again.Click += (_, _) => { coverKind = null; Open(); };
        row.Children.Add(again);
        row.Children.Add(BrowserButton("Outline"));
        col.Children.Add(row);
        return col;
    }

    /// <summary>«Открыть редактор в браузере» (GameLibrary.OpenAsUser — с обычными правами, адрес не пишется в журнал).</summary>
    private Button BrowserButton(string style)
    {
        var open = PhoneUi.Button(L.T("Открыть редактор в браузере"), style);
        open.Click += (_, _) =>
        {
            string u = PanelEditor.Url();
            if (u == null) { WantConnect?.Invoke(); return; }
            try { GameLibrary.OpenAsUser(u); }
            catch (Exception ex) { Log.Error("телефон: открыть редактор в браузере", new Exception(ex.GetType().Name)); }
        };
        return open;
    }

    private UIElement Crashed()
    {
        var col = Column();
        col.Children.Add(PhoneUi.Strong(L.T("Редактор раскладки закрылся из-за сбоя WebView2"), 16));
        var t = PhoneUi.Text(L.T("Раскладки телефонов не пострадали: каждая правка сохраняется сразу."), "Body");
        t.Margin = new Thickness(0, 6, 0, 14);
        col.Children.Add(t);
        var again = PhoneUi.Button(L.T("Открыть снова"));
        again.Click += (_, _) => { coverKind = null; Open(); };
        col.Children.Add(again);
        return col;
    }

    private UIElement ServerOff()
    {
        var col = Column();
        col.Children.Add(PhoneUi.Strong(L.T("Редактору нужна включённая страница для телефона"), 16));
        var t = PhoneUi.Text(L.T("Раскладку правят здесь, а хранятся и отправляются на телефон они через страницу для телефона. Включите её во вкладке «Подключение» — управление с телефона при этом может оставаться выключенным."), "Body");
        t.Margin = new Thickness(0, 6, 0, 14);
        col.Children.Add(t);
        var go = PhoneUi.Button(L.T("Перейти к подключению"));
        go.Click += (_, _) => WantConnect?.Invoke();
        col.Children.Add(go);
        return col;
    }

    /// <summary>
    /// Заглушка снимка (--render-panel): три карточки редактора, как на макете — плитки, телефон на чертёжной сетке
    /// со страницами-метками, «Выбранная плитка». Сама страница (WebView2) в снимок не попадает.
    /// </summary>
    private UIElement Placeholder()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(214) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Border Card(int col, Thickness margin)
        {
            var b = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Margin = margin, Padding = new Thickness(12) };
            b.SetResourceReference(Border.BorderBrushProperty, "Line");
            b.SetResourceReference(Border.BackgroundProperty, "Raised");
            Grid.SetColumn(b, col);
            g.Children.Add(b);
            return b;
        }
        TextBlock Head(string text)
        {
            var t = PhoneUi.Text(text, "Caption");
            t.FontWeight = FontWeights.SemiBold;
            t.Margin = new Thickness(0, 0, 0, 10);
            return t;
        }

        // Плитки: строки-заготовки
        var lib = new StackPanel();
        lib.Children.Add(Head(L.T("Плитки")));
        for (int i = 0; i < 6; i++)
        {
            var row = new Border { Height = 28, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 0, 5) };
            row.SetResourceReference(Border.BorderBrushProperty, "Line");
            row.SetResourceReference(Border.BackgroundProperty, "Base");
            lib.Children.Add(row);
        }
        Card(0, new Thickness(0, 0, 12, 0)).Child = lib;

        // Телефон на чертёжной сетке
        var mid = Card(1, new Thickness(0));
        mid.Padding = new Thickness(0);
        mid.Background = Grid12(TryFindResource("Base") as SolidColorBrush, TryFindResource("Line") as SolidColorBrush);
        var phone = new Rectangle { Width = 246, Height = 440, RadiusX = 30, RadiusY = 30, StrokeThickness = 2, Margin = new Thickness(0, 18, 0, 18), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        phone.SetResourceReference(Shape.StrokeProperty, "Ink3");
        mid.Child = phone;

        // Выбранная плитка
        var props = new StackPanel();
        props.Children.Add(Head(L.T("Выбранная плитка")));
        Card(2, new Thickness(12, 0, 0, 0)).Child = props;

        var note = PhoneUi.Text(L.T("Здесь в программе открывается редактор раскладки (WebView2). В снимке раздела он не рисуется."), "Caption");
        note.HorizontalAlignment = HorizontalAlignment.Center;
        note.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(note, 1);
        Grid.SetColumnSpan(note, 3);
        g.Children.Add(note);
        return g;
    }

    /// <summary>Чертёжная сетка, как фон телефона в редакторе: клетка 12 px, крупная — 60 px; цвета — от линии к бумаге темы.</summary>
    private static Brush Grid12(SolidColorBrush paper, SolidColorBrush line)
    {
        Color p = paper?.Color ?? Colors.Black, l = line?.Color ?? Colors.Gray;
        Color Mix(double k) => Color.FromRgb((byte)(l.R * k + p.R * (1 - k)), (byte)(l.G * k + p.G * (1 - k)), (byte)(l.B * k + p.B * (1 - k)));
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(p), null, new RectangleGeometry(new Rect(0, 0, 60, 60))));
        var minor = new Pen(new SolidColorBrush(Mix(0.42)), 1);
        for (int i = 12; i < 60; i += 12)
        {
            group.Children.Add(new GeometryDrawing(null, minor, new LineGeometry(new Point(0, i + 0.5), new Point(60, i + 0.5))));
            group.Children.Add(new GeometryDrawing(null, minor, new LineGeometry(new Point(i + 0.5, 0), new Point(i + 0.5, 60))));
        }
        group.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(Mix(0.85)), 1), Geometry.Parse("M0,0.5 H60 M0.5,0 V60")));
        var brush = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 60, 60), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 60, 60), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None };
        brush.Freeze();
        return brush;
    }
}
