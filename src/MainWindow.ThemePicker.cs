using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PulsePC.Styles;

namespace PulsePC;

/// <summary>
/// Выбор оформления (кнопка темы в заголовке): карточки стилей в их цветах и шрифтах и режим «светлая / тёмная / как в Windows».
/// Карточки сразу показывают выбранный режим; «Применить» перезапускает программу один раз (запись и настройки сохраняются).
/// </summary>
public partial class MainWindow
{
    private Popup themePicker;

    /// <summary>Содержимое открытого выбора оформления — для служебных снимков.</summary>
    internal FrameworkElement ThemePickerVisual => themePicker?.Child as FrameworkElement;

    private void ShowThemePicker()
    {
        if (titlePopup != null) titlePopup.IsOpen = false;
        if (themePicker != null) themePicker.IsOpen = false;

        string curStyle = Theme.Style?.Id ?? StyleCatalog.Blueprint;
        string curMode = settings.Get(Theme.SettingKey) is "light" or "dark" ? settings.Get(Theme.SettingKey) : "";
        string pickStyle = curStyle, pickMode = curMode;

        var root = new StackPanel { Width = 548 };
        var title = new TextBlock { Text = L.T("Оформление"), FontSize = 18, Margin = new Thickness(0, 0, 0, 12) };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        title.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
        root.Children.Add(title);

        // ── режим ──
        var modes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        root.Children.Add(modes);
        // ── стили ──
        var cards = new WrapPanel { Margin = new Thickness(-5, 0, -5, 0) };
        root.Children.Add(cards);

        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 12, 0, 12) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Ink3");
        root.Children.Add(note);
        var apply = new Button { Content = L.T("Применить"), Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0) };
        var cancel = new Button { Content = L.T("Отмена"), Margin = new Thickness(10, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(apply); buttons.Children.Add(cancel);
        root.Children.Add(buttons);

        bool DarkOf(string mode) => Theme.Resolve(mode) == "dark";

        void Rebuild()
        {
            modes.Children.Clear();
            foreach (var (mode, label) in new[] { ("light", L.T("Светлая")), ("dark", L.T("Тёмная")), ("", L.T("Как в Windows")) })
            {
                var b = new ToggleButton { Content = label, IsChecked = mode == pickMode, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(14, 5, 14, 5), Cursor = Cursors.Hand };
                b.Template = PillTemplate();
                string m = mode;
                b.Click += (_, _) => { pickMode = m; Rebuild(); };
                modes.Children.Add(b);
            }
            cards.Children.Clear();
            bool dark = DarkOf(pickMode);
            cards.Children.Add(Card(StyleCatalog.Blueprint, L.T("Чертёж"), L.T("тушь и бумага"), dark));
            foreach (var s in StyleCatalog.All) cards.Children.Add(Card(s.Id, L.En ? s.En : s.Name, s.Tag, dark));
            bool changed = pickStyle != curStyle || pickMode != curMode;
            apply.IsEnabled = changed;
            note.Text = changed
                ? L.T("Программа перезапустится за пару секунд — запись игры и настройки сохранятся.")
                : L.T("Выберите стиль и режим. Сейчас выбрано то, что отмечено.");
        }

        FrameworkElement Card(string id, string name, string tag, bool dark)
        {
            var style = id == StyleCatalog.Blueprint ? null : StyleCatalog.Get(id);
            Color C(string styleKey, string appKey) => style != null
                ? StyleCatalog.ColorOf(style, dark, styleKey, Colors.Gray)
                : Theme.BlueprintColor(appKey, dark);
            Color bas = C("base", "Base"), raised = C("raised", "Raised"), ink = C("ink1", "Ink1"), ink3 = C("ink3", "Ink3"), accent = C("accent", "Accent"), line = C("line", "Line");
            var (font, weight, upper) = Theme.HeroFontOf(id);

            var g = new Grid { Width = 170, Height = 104 };
            var face = new Border { Background = new SolidColorBrush(bas), CornerRadius = new CornerRadius(id == "sakura" ? 12 : id == "volcano" ? 8 : id == "arcade" ? 6 : 2), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(line) };
            g.Children.Add(face);
            var inner = new Grid { Margin = new Thickness(12, 10, 12, 10) };
            // полоса «окна»: плашка, акцент и строки — миниатюра раскладки
            var plate = new Border { Background = new SolidColorBrush(raised), Height = 30, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(id == "sakura" ? 8 : 3) };
            var bar = new Border { Background = new SolidColorBrush(accent), Height = 4, Width = 46, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 9), CornerRadius = new CornerRadius(2) };
            var line2 = new Border { Background = new SolidColorBrush(Color.FromArgb(90, ink.R, ink.G, ink.B)), Height = 3, Width = 62, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 19) };
            inner.Children.Add(plate); inner.Children.Add(bar); inner.Children.Add(line2);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = upper ? name.ToUpperInvariant() : name, FontFamily = font, FontWeight = weight, FontSize = id == "arcade" ? 13 : 19, Foreground = new SolidColorBrush(ink), Margin = new Thickness(0, id == "arcade" ? 4 : 0, 0, 2) });
            text.Children.Add(new TextBlock { Text = tag, FontSize = 11.5, Foreground = new SolidColorBrush(ink3) });
            inner.Children.Add(text);
            g.Children.Add(inner);
            bool on = id == pickStyle;
            if (on)
            {
                face.BorderBrush = new SolidColorBrush(accent);
                face.BorderThickness = new Thickness(2);
                g.Children.Add(new TextBlock { Text = "✓", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(accent), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 10, 0) });
            }
            var btn = new Button { Content = g, Margin = new Thickness(5), Cursor = Cursors.Hand, Focusable = true, ToolTip = name, Height = double.NaN, Padding = new Thickness(0), Background = Brushes.Transparent };
            btn.Template = BareTemplate();
            btn.Click += (_, _) => { pickStyle = id; Rebuild(); };
            AutomationPropertiesName(btn, name);
            return btn;
        }

        apply.Click += (_, _) =>
        {
            themePicker.IsOpen = false;
            settings.Set(Theme.StyleKey, pickStyle);
            settings.Set(Theme.SettingKey, pickMode);
            settings.Save();
            App.Restart();
        };
        cancel.Click += (_, _) => themePicker.IsOpen = false;
        Rebuild();

        var border = new Border { Padding = new Thickness(18, 16, 18, 16), BorderThickness = new Thickness(1), Child = root };
        border.SetResourceReference(Border.BackgroundProperty, "Raised");
        border.SetResourceReference(Border.BorderBrushProperty, "LineStrong");
        System.Windows.Documents.TextElement.SetFontFamily(border, (FontFamily)FindResource("TextFont"));
        System.Windows.Documents.TextElement.SetFontSize(border, 13.5);
        System.Windows.Documents.TextElement.SetForeground(border, (Brush)FindResource("Ink1"));
        themePicker = new Popup
        {
            PlacementTarget = BtnTheme, Placement = PlacementMode.Bottom, HorizontalOffset = -470, StaysOpen = false,
            AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade, Child = border,
        };
        themePicker.IsOpen = true;
    }

    private static void AutomationPropertiesName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

    /// <summary>Кнопка-обёртка без своего оформления (карточка рисует всё сама), с рамкой фокуса.</summary>
    private static ControlTemplate BareTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        t.VisualTree = cp;
        return t;
    }

    /// <summary>Пилюля режима: выбранная — акцентом.</summary>
    private ControlTemplate PillTemplate()
    {
        var t = new ControlTemplate(typeof(ToggleButton));
        var b = new FrameworkElementFactory(typeof(Border), "b");
        b.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
        b.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        b.SetResourceReference(Border.BorderBrushProperty, "LineStrong");
        b.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        b.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        b.AppendChild(cp);
        t.VisualTree = b;
        var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        on.Setters.Add(new Setter(Border.BackgroundProperty, FindResource("Accent"), "b"));
        on.Setters.Add(new Setter(Border.BorderBrushProperty, FindResource("Accent"), "b"));
        on.Setters.Add(new Setter(Control.ForegroundProperty, FindResource("OnRed")));
        t.Triggers.Add(on);
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BorderBrushProperty, FindResource("Ink1"), "b"));
        t.Triggers.Add(hover);
        return t;
    }

    // ================================================================== подсказка «где стили» (п. 42)

    private const string StylesHintKey = "hint.styles";

    /// <summary>
    /// «Где менять внешку?» — кнопку оформления в заголовке не находили. Один раз, когда окно впервые открыто после
    /// первого осмотра, под кнопкой появляется подсказка со стилями и кнопкой «Выбрать стиль». Кто уже выбрал стиль — не видит её.
    /// </summary>
    private void InitStylesHint()
    {
        if (settings.GetBool(StylesHintKey)) return;
        bool waiting = false;
        DependencyPropertyChangedEventHandler check = null;
        check = (_, _) =>
        {
            if (waiting || !IsVisible || startingHidden || !settings.FirstScanDone) return;
            waiting = true;
            var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            wait.Tick += (_, _) =>
            {
                wait.Stop();
                waiting = false;
                // Окно заняли (открыт другой список, окно не впереди) — попробуем при следующем открытии.
                if (ShowStylesHint()) IsVisibleChanged -= check;
            };
            wait.Start();
        };
        IsVisibleChanged += check;
        if (IsVisible) check(this, default);
    }

    /// <summary>true — подсказка показана или больше не нужна.</summary>
    private bool ShowStylesHint()
    {
        if (settings.GetBool(StylesHintKey)) return true;
        if (!IsVisible || WindowState == WindowState.Minimized || themePicker?.IsOpen == true || titlePopup?.IsOpen == true || !IsActive) return false;
        settings.SetBool(StylesHintKey, true);
        settings.Save();
        if ((Theme.Style?.Id ?? StyleCatalog.Blueprint) != StyleCatalog.Blueprint) return true;     // стиль уже выбирали — знают, где он
        string names = string.Join(", ", StyleCatalog.All.Where(s => s.Id != StyleCatalog.Blueprint).Select(s => L.En ? s.En : s.Name));
        ShowTitlePopup(BtnTheme, L.F("У программы есть стили оформления: {0}. Стиль и светлая или тёмная тема — здесь, кнопка с палитрой.", names), new[]
        {
            (L.T("Выбрать стиль"), true, (Action)ShowThemePicker),
            (L.T("Понятно"), false, (Action)null),
        });
        return true;
    }
}
