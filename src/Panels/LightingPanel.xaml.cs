using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Подсветка»: живой предпросмотр (плата, вентилятор, мышь), карточки устройств с переключателем «менять»,
/// эффекты плитками с огнями, круг оттенков и готовые цвета, яркость и скорость, сценарии карточками и панель действий.
/// Открытие раздела только ищет устройства; в устройство программа пишет только по кнопке или по включённому сценарию
/// (Services\Lighting.cs). Предпросмотр ничего не отправляет.
/// </summary>
public partial class LightingPanel : UserControl, ISystemPanel
{
    public sealed class RowVm
    {
        public LightDevice Device { get; init; }
        public string Name => Device.Name;
    }

    private PanelHost host;
    /// <summary>Устройства, которыми программа управляет (без выключенных переключателем «менять»): «Поставить» меняет их все.</summary>
    private List<LightDevice> devices = new();
    private List<LightDevice> controllable = new();
    private bool busy, loading = true;
    private byte effect = 1;
    private Color color = Color.FromRgb(0xFF, 0x00, 0x00);
    private ScrollViewer scroller;
    /// <summary>Показывать и непроверенные эффекты MSI (по ссылке «Показать все эффекты платы»).</summary>
    private bool allFx;

    /// <summary>Готовые цвета: название и RGB.</summary>
    private static readonly (string Name, byte R, byte G, byte B)[] Palette =
    {
        ("Красный", 0xFF, 0x00, 0x00), ("Алый", 0xFF, 0x00, 0x40), ("Оранжевый", 0xFF, 0x50, 0x00), ("Янтарный", 0xFF, 0x96, 0x00),
        ("Жёлтый", 0xFF, 0xD2, 0x00), ("Лаймовый", 0x96, 0xFF, 0x00), ("Зелёный", 0x00, 0xFF, 0x00), ("Мятный", 0x00, 0xFF, 0x78),
        ("Бирюзовый", 0x00, 0xFF, 0xC8), ("Голубой", 0x00, 0xB4, 0xFF), ("Синий", 0x00, 0x30, 0xFF), ("Индиго", 0x46, 0x00, 0xFF),
        ("Фиолетовый", 0x90, 0x00, 0xFF), ("Пурпурный", 0xFF, 0x00, 0xFF), ("Розовый", 0xFF, 0x46, 0x96), ("Белый", 0xFF, 0xFF, 0xFF),
    };

    /// <summary>Яркость по ступеням ползунка (в единицах платы 0–10).</summary>
    private static readonly int[] Steps = { 1, 4, 7, 10 };
    private const string KRecent = "lighting.recent";
    internal const string KSkip = "lighting.skip.";

    public LightingPanel()
    {
        InitializeComponent();
        Ring.HuePicked += h => { color = FromHue(h); ShowColor(); };
        Loaded += (_, _) =>
        {
            scroller ??= FindScroller();
            if (scroller != null) { scroller.ScrollChanged -= Stick; scroller.ScrollChanged += Stick; }
            Stick(null, null);
        };
        Unloaded += (_, _) => { if (scroller != null) scroller.ScrollChanged -= Stick; };
        SizeChanged += (_, _) => { Layout(); Stick(null, null); };
    }

    public void Attach(PanelHost h)
    {
        host = h;
        var s = h.Settings;
        if (LightLook.Parse(s.Get(Lighting.KProfile)) is { IsOff: false } p)
        {
            effect = p.Effect;
            color = Color.FromRgb(p.R, p.G, p.B);
            BrightSlider.Value = p.Bright >= 9 ? 3 : p.Bright >= 6 ? 2 : p.Bright >= 3 ? 1 : 0;
            (p.Speed == 0 ? Speed0 : p.Speed == 2 ? Speed2 : Speed1).IsChecked = true;
        }
        Keep.IsChecked = s.GetBool(Lighting.KKeep);
        Temp.IsChecked = s.GetBool(Lighting.KTemp);
        GameOff.IsChecked = s.GetBool(Lighting.KGameOff);
        var night = Lighting.ParseNight(s.Get(Lighting.KNight));
        Night.IsChecked = night != null;
        foreach (var rb in new[] { Night22, Night23, Night0 })
            if (night is { } n && (string)rb.Tag == $"{n.From}-{n.To}") rb.IsChecked = true;
        BuildEffects();
        BuildSwatches();
        BuildRecent();
        ShowColor();
        loading = false;
    }

    public void Shown() => Refresh();

    // ------------------------------------------------------------------ раскладка

    /// <summary>Широко — цвет рядом с яркостью; узко — всё в одну колонку.</summary>
    private void Layout()
    {
        bool wide = ActualWidth >= 880;
        void Two(Grid g, FrameworkElement a, FrameworkElement b, double gap)
        {
            Grid.SetRow(b, wide ? 0 : 1); Grid.SetColumn(b, wide ? 1 : 0); Grid.SetColumnSpan(b, 1);
            Grid.SetColumnSpan(a, wide ? 1 : 2); Grid.SetColumnSpan(b, wide ? 1 : 2);
            a.Margin = new Thickness(0, 0, wide ? gap : 0, 0);
            b.Margin = new Thickness(0, wide ? 0 : 14, 0, 0);
        }
        Two(MidGrid, ColorCol, SetCol, 18);
        ScenGrid.Columns = ActualWidth >= 760 ? 2 : 1;
        foreach (Border c in ScenGrid.Children) c.Margin = new Thickness(0, 0, 0, 10);
        if (ScenGrid.Columns == 2)
            for (int i = 0; i < ScenGrid.Children.Count; i++)
                ((Border)ScenGrid.Children[i]).Margin = new Thickness(i % 2 == 0 ? 0 : 5, 0, i % 2 == 0 ? 5 : 0, 10);
    }

    /// <summary>Панель действий прилипает к низу видимой части раздела, пока её место ниже края (как в макете).</summary>
    private void Stick(object sender, ScrollChangedEventArgs e)
    {
        if (scroller == null || Bar.ActualHeight < 1 || !Bar.IsVisible) { BarShift.Y = 0; return; }
        try
        {
            double y = Bar.TransformToAncestor(scroller).Transform(new Point(0, 0)).Y - BarShift.Y;
            double over = y + Bar.ActualHeight - scroller.ViewportHeight;
            BarShift.Y = over > 0 ? -over : 0;
        }
        catch (InvalidOperationException) { BarShift.Y = 0; }
    }

    private ScrollViewer FindScroller()
    {
        for (DependencyObject d = this; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer sv) return sv;
        return null;
    }

    // ------------------------------------------------------------------ эффекты и цвет

    private void BuildEffects()
    {
        ColorEffects.Children.Clear(); RainbowEffects.Children.Clear();
        // Полный набор — если есть плата MSI; у остальных марок — общие эффекты (статичный, дыхание, мигание, смена цветов, радуга).
        bool full = controllable.Count == 0 || controllable.Any(d => d.Kind == "msi");
        if (!full && !Lighting.CommonEffects.Contains(effect)) effect = 1;
        // Выбранный раньше эффект не из проверенных — показываем весь список, чтобы выбор не пропал.
        if (full && !Lighting.MsiVerified.Contains(effect)) allFx = true;
        AllFxRow.Visibility = full && controllable.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AllFxNote.Text = allFx
            ? L.T("Показаны все эффекты платы. Отмеченные «не проверено» на проверенной плате MSI светятся не так, как в предпросмотре, или не видны.") + " "
            : L.T("Здесь только эффекты, которые плата показывает так же, как предпросмотр. Остальные на проверенной плате MSI светятся иначе или не видны.") + " ";
        AllFxText.Text = allFx ? L.T("Скрыть непроверенные") : L.T("Показать все эффекты платы");
        foreach (var e in Lighting.Effects.Where(e => full ? allFx || Lighting.MsiVerified.Contains(e.Id) : Lighting.CommonEffects.Contains(e.Id)))
        {
            var content = new StackPanel();
            content.Children.Add(new LedStrip { Fx = e.Id, Height = 16, Margin = new Thickness(0, 0, 0, 8) });
            var name = new TextBlock { Text = L.T(e.Name), FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
            content.Children.Add(name);
            if (full && !Lighting.MsiVerified.Contains(e.Id))
            {
                var warn = new TextBlock { Text = L.T("не проверено"), FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
                warn.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
                content.Children.Add(warn);
            }
            var rb = new RadioButton { Style = (Style)FindResource("FxTile"), GroupName = "Effect", Content = content, Tag = e.Id, IsChecked = e.Id == effect };
            System.Windows.Automation.AutomationProperties.SetName(rb, L.T(e.Name));
            rb.Checked += (_, _) => { effect = (byte)rb.Tag; UpdateEffectUi(); };
            (e.UsesColor ? ColorEffects : RainbowEffects).Children.Add(rb);
        }
        UpdateEffectUi();
    }

    private void AllFx_Click(object sender, RoutedEventArgs e)
    {
        allFx = !allFx;
        if (!allFx && !Lighting.MsiVerified.Contains(effect)) effect = 1;
        BuildEffects();
        LightClock.Changed();
    }

    private void UpdateEffectUi()
    {
        var e = Lighting.EffectById(effect);
        bool usesColor = e?.UsesColor != false;
        ColorBlock.Opacity = usesColor ? 1 : 0.38;
        ColorBlock.IsEnabled = usesColor;
        RainbowNote.Visibility = usesColor ? Visibility.Collapsed : Visibility.Visible;
        SpeedBlock.Opacity = e?.HasSpeed == true ? 1 : 0.38;
        SpeedBlock.IsEnabled = e?.HasSpeed == true;
        EffectName.Text = e != null ? L.T(e.Name) : "";
        Stage.Fx = effect;
        ShowNow();
        LightClock.Changed();
    }

    private void BuildSwatches()
    {
        Swatches.Children.Clear();
        foreach (var c in Palette)
        {
            var col = Color.FromRgb(c.R, c.G, c.B);
            var b = new RadioButton { Style = (Style)FindResource("Swatch"), GroupName = "Swatch", Background = new SolidColorBrush(col), ToolTip = L.T(c.Name), Tag = c.Name };
            System.Windows.Automation.AutomationProperties.SetName(b, L.T(c.Name));
            b.Click += (_, _) => { color = col; ShowColor(); };
            Swatches.Children.Add(b);
        }
    }

    /// <summary>Недавние цвета (последние поставленные): кружки рядом с готовыми.</summary>
    private void BuildRecent()
    {
        Recent.Children.Clear();
        var list = (host?.Settings.Get(KRecent) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(ParseHex).Where(c => c != null).Select(c => c.Value).Take(5).ToList();
        RecentRow.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var c in list)
        {
            var b = new Button { Width = 20, Height = 20, Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand, ToolTip = Hex6(c), Padding = new Thickness(0) };
            b.Template = DotTemplate(c);
            b.Click += (_, _) => { color = c; ShowColor(); };
            Recent.Children.Add(b);
        }
    }

    private static ControlTemplate DotTemplate(Color c)
    {
        var t = new ControlTemplate(typeof(Button));
        var e = new FrameworkElementFactory(typeof(Ellipse));
        e.SetValue(Shape.FillProperty, new SolidColorBrush(c));
        e.SetValue(Shape.StrokeProperty, new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)));
        t.VisualTree = e;
        return t;
    }

    private void RememberRecent(Color c)
    {
        if (host == null) return;
        var list = (host.Settings.Get(KRecent) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        list.Remove(Hex6(c));
        list.Insert(0, Hex6(c));
        host.Settings.Set(KRecent, string.Join(",", list.Take(5)));
        BuildRecent();
    }

    private static string Hex6(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>Круг, HEX, название (если это готовый цвет), выбранный кружок и предпросмотр.</summary>
    private void ShowColor()
    {
        Ring.Color = color;
        Hex.Text = Hex6(color);
        string name = null;
        foreach (var child in Swatches.Children)
        {
            if (child is not RadioButton b) continue;
            var p = Palette.First(x => x.Name == (string)b.Tag);
            bool on = p.R == color.R && p.G == color.G && p.B == color.B;
            if (on) name = L.T(p.Name);
            b.IsChecked = on;
        }
        ColorName.Text = name ?? L.T("свой цвет");
        ColorHead.Text = ColorName.Text;
        LightClock.Color = color;
        ShowNow();
        LightClock.Changed();
    }

    /// <summary>Что выбрано: «синий · дыхание · 70 %» в шапке.</summary>
    private void ShowNow()
    {
        if (ColorName == null || BrightText == null) return;
        var e = Lighting.EffectById(effect);
        bool usesColor = e?.UsesColor != false;
        string what = usesColor ? ColorName.Text.ToLowerInvariant() : L.T("радуга");
        NowText.Text = L.F("Выбрано: {0} · {1} · {2} %", what, (e != null ? L.T(e.Name) : "").ToLowerInvariant(), Steps[(int)BrightSlider.Value] * 10);
        NowDot.Fill = new SolidColorBrush(usesColor ? color : Color.FromRgb(0xB4, 0x4C, 0xFF));
        NowDot.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = usesColor ? color : Color.FromRgb(0xB4, 0x4C, 0xFF), BlurRadius = 10, ShadowDepth = 0, Opacity = 0.9 };
        BrightText.Text = $"{Steps[(int)BrightSlider.Value] * 10} %";
    }

    private void Bright_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        LightClock.Bright = Steps[(int)BrightSlider.Value] / 10.0;
        ShowNow();
        LightClock.Changed();
    }

    private void Speed_Checked(object sender, RoutedEventArgs e)
    {
        LightClock.Speed = new[] { 0.55, 1.0, 1.8 }[Speed];
        LightClock.Changed();
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        bool open = MoreBlock.Visibility != Visibility.Visible;
        MoreBlock.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        MoreText.Text = open ? L.T("Скрыть") : L.T("Подробнее");
    }

    /// <summary>Чистый оттенок (насыщенность и яркость полные): светодиоды показывают именно такие цвета.</summary>
    internal static Color FromHue(double hue)
    {
        double h = (hue % 360 + 360) % 360 / 60, x = 1 - Math.Abs(h % 2 - 1);
        var (r, g, b) = (int)h switch { 0 => (1.0, x, 0.0), 1 => (x, 1.0, 0.0), 2 => (0.0, 1.0, x), 3 => (0.0, x, 1.0), 4 => (x, 0.0, 1.0), _ => (1.0, 0.0, x) };
        return Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }

    /// <summary>«#RRGGBB» или «RRGGBB» → цвет; иначе null.</summary>
    internal static Color? ParseHex(string s)
    {
        s = (s ?? "").Trim().TrimStart('#');
        return s.Length == 6 && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)
            ? Color.FromRgb((byte)(v >> 16), (byte)(v >> 8 & 0xFF), (byte)(v & 0xFF)) : null;
    }

    private void Hex_Commit(object sender, RoutedEventArgs e)
    {
        if (ParseHex(Hex.Text) is { } c) color = c;
        ShowColor();
    }

    private void Hex_Key(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) Hex_Commit(sender, e); }

    private int Brightness => Steps[Math.Clamp((int)BrightSlider.Value, 0, 3)];
    private int Speed => int.Parse((string)new[] { Speed0, Speed1, Speed2 }.First(r => r.IsChecked == true).Tag, CultureInfo.InvariantCulture);

    private LightLook Current()
    {
        bool usesColor = Lighting.EffectById(effect)?.UsesColor != false;
        return new LightLook(effect, usesColor ? color.R : (byte)0, usesColor ? color.G : (byte)0, usesColor ? color.B : (byte)0, Brightness,
                             Lighting.EffectById(effect)?.HasSpeed == true ? Speed : 0);
    }

    // ------------------------------------------------------------------ устройства

    private void Refresh()
    {
        Task.Run(() =>
        {
            List<LightDevice> found;
            try { found = Lighting.Find(); } catch (Exception ex) { Log.Error("подсветка: поиск", ex); found = new(); }
            Dispatcher.BeginInvoke(new Action(() => Show(found)));
        });
    }

    private void Show(List<LightDevice> found)
    {
        controllable = found.Where(d => d.CanControl).ToList();
        devices = controllable.Where(d => host?.Settings.GetBool(KSkip + d.Key) != true).ToList();
        BuildEffects();
        BuildCards(found);
        NoneFound.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        WindowsRow.Visibility = found.Any(d => d.WindowsLighting) ? Visibility.Visible : Visibility.Collapsed;
        ControlBlock.Visibility = controllable.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        StageBox.Visibility = controllable.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NowPill.Visibility = ControlBlock.Visibility;
        ShowStage();
        BtnRestore.Visibility = controllable.Any(Lighting.HasSnapshot) ? Visibility.Visible : Visibility.Collapsed;
        BtnApply.IsEnabled = BtnOff.IsEnabled = devices.Count > 0;
        State.Text = controllable.Count > 0 ? L.T("Подсветка")
            : found.Count > 0 ? L.T("Подсветкой этих устройств программа пока не управляет")
            : L.T("Устройств с подсветкой не найдено");
        Layout();
        Dispatcher.BeginInvoke(new Action(() => Stick(null, null)), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>В сцене светится только то, что «Поставить» изменит: выключенное переключателем «менять» — тёмное.</summary>
    private void ShowStage()
    {
        Stage.MouseOn = devices.Any(d => d.Kind == "haste");
        Stage.HeadsetOn = devices.Any(d => d.Kind is "void" or "logi");
        Stage.BoardOn = devices.Any(d => d.Kind is not ("haste" or "void" or "logi"));
        LightClock.Changed();
    }

    /// <summary>Карточка устройства: значок по типу, название, что умеет, пометка «проверено», переключатель «менять» или «Предложить».</summary>
    private void BuildCards(List<LightDevice> found)
    {
        DeviceCards.Children.Clear();
        DeviceCards.MaxColumns = Math.Clamp(found.Count, 1, 3);
        foreach (var d in found)
        {
            var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(14, 12, 14, 12) };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ic = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
            ic.SetResourceReference(Border.BackgroundProperty, "Track");
            var path = new System.Windows.Shapes.Path { Data = Geometry.Parse(IconOf(d)), StrokeThickness = 1.5, Width = 22, Height = 22, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round };
            path.SetResourceReference(Shape.StrokeProperty, "Ink2");
            ic.Child = path;
            g.Children.Add(ic);

            var text = new StackPanel();
            var name = new TextBlock { Text = d.Name, Style = (Style)FindResource("RowTitle") };
            var detail = new TextBlock { Text = d.Detail, Style = (Style)FindResource("Caption"), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
            text.Children.Add(name); text.Children.Add(detail);
            if (d.CanControl)
            {
                var chip = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 7, 1), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
                var chipText = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Text = d.Tested ? L.T("проверено на настоящем устройстве") : L.T("по описанию OpenRGB, не проверено") };
                chip.SetResourceReference(Border.BorderBrushProperty, d.Tested ? "Accent" : "Line");
                chipText.SetResourceReference(TextBlock.ForegroundProperty, d.Tested ? "Accent" : "Ink3");
                chip.Child = chipText;
                text.Children.Add(chip);
            }
            Grid.SetColumn(text, 1);
            g.Children.Add(text);

            if (d.CanControl)
            {
                var tog = new CheckBox { Style = (Style)FindResource("Toggle"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 2, 0, 0),
                                         IsChecked = host?.Settings.GetBool(KSkip + d.Key) != true, ToolTip = L.T("Менять подсветку этого устройства") };
                System.Windows.Automation.AutomationProperties.SetName(tog, L.F("Менять подсветку: {0}", d.Name));
                var dev = d;
                tog.Click += (_, _) =>
                {
                    if (host == null) return;
                    host.Settings.SetBool(KSkip + dev.Key, tog.IsChecked != true);
                    host.Settings.Save();
                    devices = controllable.Where(x => host.Settings.GetBool(KSkip + x.Key) != true).ToList();
                    BtnApply.IsEnabled = BtnOff.IsEnabled = !busy && devices.Count > 0;
                    ShowStage();
                    Result.Text = tog.IsChecked == true ? L.F("«{0}» снова меняется вместе с остальными.", dev.Name) : L.F("«{0}» программа больше не трогает — ни кнопками, ни сценариями.", dev.Name);
                };
                Grid.SetColumn(tog, 2);
                g.Children.Add(tog);
            }
            else if (d.SuggestHw != null)
            {
                var b = new Button { Content = L.T("Предложить"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0),
                                     ToolTip = L.T("Попросить добавить управление этой подсветкой: откроется бот в Telegram"), DataContext = new RowVm { Device = d } };
                b.Click += Suggest_Click;
                Grid.SetColumn(b, 2);
                g.Children.Add(b);
            }
            card.Child = g;
            DeviceCards.Children.Add(card);
        }
    }

    private static string IconOf(LightDevice d) => d.Kind switch
    {
        "haste" => "M6,10 A6,6 0 0 1 18,10 V14 A6,6 0 0 1 6,14 Z M12,4 V10",
        "void" or "logi" => "M4,14 V12 A8,8 0 0 1 20,12 V14 M4,14 H7 V20 H4 Z M17,14 H20 V20 H17 Z",
        _ => "M3,3 H21 V21 H3 Z M8,8 H16 V16 H8 Z M3,8 H5 M3,12 H5 M3,16 H5 M19,8 H21 M19,12 H21 M19,16 H21",
    };

    /// <summary>
    /// Модели, на которых протокол в «Пульс ПК» не проверялся: перед первым изменением — предупреждение (один раз на модель).
    /// false — человек отказался.
    /// </summary>
    private bool ConfirmUntested()
    {
        var s = host?.Settings;
        var fresh = devices.Where(d => !d.Tested && (s == null || !s.GetBool("lighting.ok." + d.Key))).ToList();
        if (fresh.Count == 0) return true;
        string names = string.Join("\n", fresh.Select(d => "  • " + d.Name));
        string text = L.F("Эти устройства в «Пульс ПК» ещё не проверялись:\n\n{0}\n\nКоманды взяты из открытого проекта OpenRGB, где они проверены на таких же устройствах. Программа отправляет только смену эффекта и цвета, без записи в память устройства. Сбой маловероятен, но не исключён.\n\nЕсли что-то пойдёт не так, напишите нам: «Сообщить о проблеме» в заголовке окна.\n\nПродолжить?", names);
        if (MessageBox.Show(Window.GetWindow(this), text, L.T("Подсветка"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
        if (s != null) { foreach (var d in fresh) s.SetBool("lighting.ok." + d.Key, true); s.Save(); }
        return true;
    }

    /// <summary>Одно действие для всех устройств; ответ каждого — своей строкой (если устройств несколько).</summary>
    private void RunAll(Func<LightDevice, string> action, List<LightDevice> targets = null)
    {
        var list = (targets ?? devices).ToList();
        if (list.Count == 0) return;
        Run(() => list.Count == 1 ? action(list[0]) : string.Join("\n", list.Select(d => d.Name + ": " + action(d))));
    }

    private async void Run(Func<string> action)
    {
        if (busy) return;
        busy = true;
        BtnApply.IsEnabled = BtnOff.IsEnabled = BtnRestore.IsEnabled = false;
        Result.Text = L.T("Отправляю команду…");
        string text;
        try { text = await Task.Run(action); }
        catch (Exception ex) { Log.Error("подсветка", ex); text = L.T("Не удалось связаться с контроллером подсветки."); }
        busy = false;
        BtnApply.IsEnabled = BtnOff.IsEnabled = devices.Count > 0;
        BtnRestore.IsEnabled = true;
        if (Lighting.ScenariosOn(host?.Settings) && (Temp.IsChecked == true || GameOff.IsChecked == true || Night.IsChecked == true))
            text += " " + L.T("Включённые сценарии могут сменить подсветку, когда наступит их время.");
        Result.Text = text;
        BtnRestore.Visibility = controllable.Any(Lighting.HasSnapshot) ? Visibility.Visible : Visibility.Collapsed;
        Motion.Reveal(Result, 0, 4);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (ParseHex(Hex.Text) is { } typed && typed != color) { color = typed; ShowColor(); }
        if (!ConfirmUntested()) return;
        var look = Current();
        SaveProfile(look);
        if (Lighting.EffectById(effect)?.UsesColor != false) RememberRecent(color);
        RunAll(d => Lighting.Apply(d, look));
    }

    private void Off_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmUntested()) return;
        SaveProfile(LightLook.Off);
        RunAll(d => Lighting.Apply(d, LightLook.Off));
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        // Возвращается у всех устройств, которые программа меняла, — и у тех, что потом выключили переключателем.
        var back = controllable.Where(Lighting.HasSnapshot).ToList();
        if (busy || back.Count == 0) return;
        // Вернули прежнюю подсветку — сценарии тоже выключаются, иначе они перекрасили бы её снова.
        if (host != null)
        {
            var s = host.Settings;
            s.Set(Lighting.KProfile, null);
            foreach (var k in new[] { Lighting.KKeep, Lighting.KTemp, Lighting.KGameOff }) s.SetBool(k, false);
            s.Set(Lighting.KNight, null);
            s.Save();
        }
        loading = true;
        Keep.IsChecked = Temp.IsChecked = GameOff.IsChecked = Night.IsChecked = false;
        loading = false;
        RunAll(d => Lighting.Restore(d), back);
    }

    private void SaveProfile(LightLook look)
    {
        if (host == null) return;
        host.Settings.Set(Lighting.KProfile, look.ToString());
        host.Settings.Save();
        Lighting.Forget();
    }

    private void Scenario_Click(object sender, RoutedEventArgs e)
    {
        if (loading || host == null) return;
        var s = host.Settings;
        s.SetBool(Lighting.KKeep, Keep.IsChecked == true);
        s.SetBool(Lighting.KTemp, Temp.IsChecked == true);
        s.SetBool(Lighting.KGameOff, GameOff.IsChecked == true);
        string hours = (string)new[] { Night22, Night23, Night0 }.First(r => r.IsChecked == true).Tag;
        s.Set(Lighting.KNight, Night.IsChecked == true ? hours : null);
        // Выбора ещё не было, а сценарий «при запуске» включён — запомнить то, что сейчас выбрано в разделе.
        if (Keep.IsChecked == true && LightLook.Parse(s.Get(Lighting.KProfile)) == null) s.Set(Lighting.KProfile, Current().ToString());
        s.Save();
        Lighting.Forget();
        Result.Text = Lighting.ScenariosOn(s)
            ? L.T("Сценарии включены: программа проверяет их раз в 20 секунд и меняет подсветку, только когда нужно.")
            : L.T("Сценарии выключены: подсветка меняется только кнопками.");
    }

    // ------------------------------------------------------------------ прочее

    /// <summary>Справка «Как помочь добавить устройство»: как записать обмен фирменной программы с устройством.</summary>
    private void HowToHelp_Click(object sender, RoutedEventArgs e) => host?.Open("help:Как помочь добавить устройство");

    /// <summary>«Предложить»: описание контроллера — в буфер обмена, наш бот — в Telegram.</summary>
    private void Suggest_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RowVm r) return;
        bool copied = false;
        try { Clipboard.SetText(Lighting.SuggestText(r.Device)); copied = true; } catch { }
        try { Feedback.OpenTelegram(); }
        catch (Exception ex) { Log.Error("подсветка: предложить", ex); }
        SuggestResult.Text = copied
            ? L.F("Открываю бота в Telegram. Описание «{0}» уже в буфере обмена — вставьте его в чат (Ctrl+V) и отправьте.", r.Name)
            : L.T("Открываю бота в Telegram. Напишите там модель платы или устройства.");
        SuggestResult.Visibility = Visibility.Visible;
        Motion.Reveal(SuggestResult, 0, 4);
    }

    private void WindowsLighting_Click(object sender, RoutedEventArgs e)
    {
        try { GameLibrary.OpenAsUser("ms-settings:personalization-lighting"); }
        catch (Exception ex) { Log.Error("подсветка: параметры Windows", ex); }
    }
}
