using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Карточки «Погода» и «Ночной режим панели» вкладки «Подключение»: город для плитки «Погода» (поиск по названию — Open-Meteo,
/// уходит только набранное название) и ночной режим панели: выключен, включён, по расписанию «с — до», автозатемнение через
/// 10 минут без касаний (выключено по умолчанию). Ночной режим уходит на телефоны сразу (PanelNight → patch «night»).
/// Две отдельные карточки (Weather, Night) — вкладка кладёт их в сетку 2×2.
/// </summary>
public sealed class PhoneExtrasCard
{
    public Border Weather { get; }
    public Border Night { get; }

    private readonly TextBox cityBox = new();
    private readonly Button findBtn = Bits.Button(L.T("Найти"));
    private readonly Button clearBtn = PhoneUi.Button(L.T("Убрать город"), "Link");
    private readonly Button changeBtn = PhoneUi.Button(L.T("Сменить город"));
    private readonly StackPanel searchBox = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly ComboBox found = Bits.Combo(240, L.T("Найденные города"));
    private readonly TextBlock cityName = PhoneUi.Strong("", 20);
    private readonly TextBlock cityNow = Bits.Caption("");
    private readonly TextBlock cityNote = Bits.Caption("");
    private readonly TextBlock nightNote = Bits.Caption("");
    private readonly TextBlock nightSummary = Bits.Caption("");
    private readonly (Border Box, RadioButton[] Items) mode = Bits.Seg("night", L.T("Выключен"), L.T("Включён"), L.T("По расписанию"));
    private readonly TextBox fromBox = new(), toBox = new();
    private readonly StackPanel schedRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
    private readonly CheckBox dim = new() { VerticalAlignment = VerticalAlignment.Center };
    private bool loading, searchOpened;
    private CancellationTokenSource search;

    public PhoneExtrasCard()
    {
        // ── Погода
        var w = new StackPanel();
        w.Children.Add(ConnectKit.Head(L.T("Погода"), PhoneUi.Text(L.T("Open-Meteo, без ключа"), "Caption")));
        var cityRow = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        cityRow.ColumnDefinitions.Add(new ColumnDefinition());
        cityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(cityName);
        cityNow.Margin = new Thickness(0, 2, 0, 0);
        names.Children.Add(cityNow);
        cityRow.Children.Add(names);
        changeBtn.Margin = new Thickness(12, 0, 0, 0);
        changeBtn.VerticalAlignment = VerticalAlignment.Center;
        changeBtn.Click += (_, _) => { searchOpened = searchBox.Visibility != Visibility.Visible; searchBox.Visibility = searchOpened ? Visibility.Visible : Visibility.Collapsed; if (searchBox.Visibility == Visibility.Visible) cityBox.Focus(); };
        Grid.SetColumn(changeBtn, 1);
        cityRow.Children.Add(changeBtn);
        w.Children.Add(cityRow);
        clearBtn.Margin = new Thickness(0, 6, 0, 0);
        clearBtn.Click += (_, _) => { PanelWeather.SetCity(null); Refresh(); };
        w.Children.Add(clearBtn);

        var why = Bits.Caption(L.T("Погода — бесплатный сервис Open-Meteo без регистрации. Туда уходит только город, который вы выберете здесь; прогноз обновляется раз в 30 минут и только пока плитка «Погода» открыта на телефоне."));
        why.Margin = new Thickness(0, 10, 0, 0);
        w.Children.Add(why);

        var row = new WrapPanel();
        StyleBox(cityBox, 190);
        System.Windows.Automation.AutomationProperties.SetName(cityBox, L.T("Город"));
        cityBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) _ = Find(); };
        row.Children.Add(cityBox);
        findBtn.Margin = new Thickness(10, 0, 0, 0);
        findBtn.Click += async (_, _) => await Find();
        row.Children.Add(findBtn);
        searchBox.Children.Add(row);
        found.Margin = new Thickness(0, 10, 0, 0);
        found.HorizontalAlignment = HorizontalAlignment.Left;
        found.Visibility = Visibility.Collapsed;
        found.SelectionChanged += (_, _) => Choose();
        searchBox.Children.Add(found);
        cityNote.Margin = new Thickness(0, 6, 0, 0);
        searchBox.Children.Add(cityNote);
        w.Children.Add(searchBox);
        Weather = ConnectKit.Card(w);

        // ── Ночной режим
        var n = new StackPanel();
        n.Children.Add(ConnectKit.Head(L.T("Ночной режим панели"), nightSummary));
        var nightWhy = Bits.Caption(L.T("Ночью плитки гаснут до чёрного, остаются тонкие края, цифры — вполсилы. Касание будит панель на минуту. Раз в 3 минуты рисунок сдвигается на 2 точки, чтобы экран не выгорал."));
        nightWhy.Margin = new Thickness(0, 8, 0, 12);
        n.Children.Add(nightWhy);
        mode.Box.HorizontalAlignment = HorizontalAlignment.Left;
        n.Children.Add(mode.Box);
        foreach (var r in mode.Items) r.Checked += (_, _) => SaveNight();
        StyleBox(fromBox, 70); StyleBox(toBox, 70);
        System.Windows.Automation.AutomationProperties.SetName(fromBox, L.T("Ночь с"));
        System.Windows.Automation.AutomationProperties.SetName(toBox, L.T("Ночь до"));
        // «Ночь с 23:00 — 08:00»: подписи с контекстом (отдельные «с» и «до» переводятся не так).
        schedRow.Children.Add(Label(L.T("Ночь с")));
        schedRow.Children.Add(fromBox);
        schedRow.Children.Add(Label("—"));
        schedRow.Children.Add(toBox);
        fromBox.LostFocus += (_, _) => SaveNight();
        toBox.LostFocus += (_, _) => SaveNight();
        n.Children.Add(schedRow);
        nightNote.Margin = new Thickness(0, 6, 0, 0);
        nightNote.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        n.Children.Add(nightNote);
        // Переключатель, как «Управление с телефона»: подпись слева, переключатель справа.
        dim.SetResourceReference(FrameworkElement.StyleProperty, "Toggle");
        System.Windows.Automation.AutomationProperties.SetName(dim, L.T("Гасить панель через 10 минут без касаний"));
        dim.Click += (_, _) => SaveNight();
        n.Children.Add(PhoneUi.Hairline(new Thickness(0, 14, 0, 0)));
        var dimRow = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        dimRow.ColumnDefinitions.Add(new ColumnDefinition());
        dimRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var dimText = Bits.Body(L.T("Гасить панель через 10 минут без касаний"));
        dimText.VerticalAlignment = VerticalAlignment.Center;
        dimText.Margin = new Thickness(0, 0, 14, 0);
        dimRow.Children.Add(dimText);
        Grid.SetColumn(dim, 1);
        dimRow.Children.Add(dim);
        n.Children.Add(dimRow);
        Night = ConnectKit.Card(n);
    }

    private static TextBlock Label(string text)
    {
        var t = Bits.Body(text);
        t.VerticalAlignment = VerticalAlignment.Center;
        t.Margin = new Thickness(0, 0, 8, 0);
        if (text.Length <= 3) t.Margin = new Thickness(8, 0, 8, 0);
        else t.Margin = new Thickness(0, 0, 10, 0);
        return t;
    }

    private static void StyleBox(TextBox box, double width)
    {
        box.Width = width; box.Height = 34; box.Padding = new Thickness(8, 0, 8, 0);
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.BorderThickness = new Thickness(1);
        box.SetResourceReference(Control.BackgroundProperty, "Base");
        box.SetResourceReference(Control.BorderBrushProperty, "LineStrong");
        box.SetResourceReference(Control.ForegroundProperty, "Ink1");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Ink1");
    }

    /// <summary>Показать сохранённое: город и ночной режим.</summary>
    public void Refresh()
    {
        loading = true;
        try
        {
            var c = PanelWeather.City();
            cityName.Text = c == null ? L.T("Город не выбран") : c.Name;
            cityNow.Text = c == null ? L.T("Плитка «Погода» попросит выбрать его здесь.") : (PanelWeather.Settings()?.Get(PanelWeather.KPlace) is { Length: > 0 } pl ? pl : L.T("город для плитки «Погода»"));
            changeBtn.Content = c == null ? L.T("Выбрать город") : L.T("Сменить город");
            if (c == null) searchBox.Visibility = Visibility.Visible; else if (!searchOpened) searchBox.Visibility = Visibility.Collapsed;
            clearBtn.Visibility = c == null ? Visibility.Collapsed : Visibility.Visible;
            var n = PanelNight.Get();
            mode.Items[n.Mode == PanelNight.On ? 1 : n.Mode == PanelNight.Schedule ? 2 : 0].IsChecked = true;
            fromBox.Text = n.From; toBox.Text = n.To;
            dim.IsChecked = n.Dim;
            schedRow.Visibility = n.Mode == PanelNight.Schedule ? Visibility.Visible : Visibility.Collapsed;
            nightSummary.Text = n.Mode == PanelNight.On ? L.T("Включён") : n.Mode == PanelNight.Schedule ? n.From + " – " + n.To : L.T("Выключен");
        }
        finally { loading = false; }
    }

    private async Task Find()
    {
        string q = cityBox.Text.Trim();
        if (q.Length < 2) { cityNote.Text = L.T("Наберите хотя бы две буквы названия."); return; }
        // Своя отмена (новый поиск) и свой срок (15 с): срок вышел — человеку сообщение, новый поиск — молча.
        search?.Cancel();
        search = new CancellationTokenSource();
        var token = search.Token;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(15000);
        findBtn.IsEnabled = false;
        cityNote.Text = L.T("Ищу город…");
        try
        {
            var list = await PanelWeather.Search(q, limit.Token);
            if (token.IsCancellationRequested) return;
            found.Items.Clear();
            foreach (var p in list)
                found.Items.Add(new ComboBoxItem { Content = string.Join(", ", new[] { p.Name, p.Region, p.Country }.Where(x => x.Length > 0)), Tag = p });
            found.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            cityNote.Text = list.Count == 0 ? L.T("Такой город не нашёлся. Попробуйте написать иначе.") : L.T("Выберите город из списка.");
            if (list.Count > 0) found.IsDropDownOpen = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            Log.Info("погода: поиск города — " + ex.Message);
            cityNote.Text = L.T("Сервис погоды не ответил. Проверьте интернет и попробуйте ещё раз.");
        }
        catch (OperationCanceledException) { }
        finally { findBtn.IsEnabled = true; }
    }

    private void Choose()
    {
        if (found.SelectedItem is not ComboBoxItem { Tag: PanelWeather.Place p }) return;
        PanelWeather.SetCity(p);
        found.Visibility = Visibility.Collapsed;
        searchOpened = true;
        cityBox.Text = "";
        cityNote.Text = L.T("Город сохранён. Плитка «Погода» на телефоне обновится сама.");
        Refresh();
    }

    private void SaveNight()
    {
        if (loading) return;
        string m = mode.Items[1].IsChecked == true ? PanelNight.On : mode.Items[2].IsChecked == true ? PanelNight.Schedule : PanelNight.Off;
        // Время — ЧЧ:ММ; неверное или «с» = «до» — сказать (сохраняется прежнее или по умолчанию, ночь при равных не наступит).
        string f = PanelNight.Hhmm(fromBox.Text, ""), t = PanelNight.Hhmm(toBox.Text, "");
        nightNote.Text = m != PanelNight.Schedule ? ""
            : f.Length == 0 || t.Length == 0 ? L.T("Время пишется так: 23:00. Неверное время заменено на прежнее.")
            : f == t ? L.T("Начало и конец ночи совпадают — по расписанию ночь не наступит.") : "";
        PanelNight.Save(new PanelNight.Prefs(m, fromBox.Text, toBox.Text, dim.IsChecked == true));
        Refresh();
    }
}
