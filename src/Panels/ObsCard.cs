using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Карточка «OBS» вкладки «Подключение»: состояние, адрес, порт и пароль сервера WebSocket в OBS, «Сохранить и проверить», сцены.
/// Пароль вводит человек; программа хранит его зашифрованным для его учётной записи Windows и показывает только «пароль сохранён».
/// </summary>
public sealed class ObsCard : Border
{
    private readonly TextBox hostBox = new(), portBox = new();
    private readonly PasswordBox pass = new() { PasswordChar = '•' };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button save = new() { Content = L.T("Сохранить и проверить") };
    private readonly Chip chip = new() { Text = "не настроено", Kind = PkKind.Neutral };
    private readonly TextBlock scenes = PhoneUi.Text("", "Body");
    private readonly StackPanel scenesRow = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };

    public ObsCard()
    {
        this.SetResourceReference(StyleProperty, "PkCard");
        Padding = new Thickness(16, 14, 16, 14);
        var col = new StackPanel();
        col.Children.Add(ConnectKit.Head("OBS", chip));
        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12),
            Text = L.T("В OBS откройте «Сервис» → «Настройки сервера WebSocket», включите сервер и задайте пароль. Здесь — тот же порт и пароль. На телефоне заработают плитки OBS: эфир, запись, сцены и звук источников. Программа подключается к OBS, только пока эти плитки открыты на телефоне."),
        };
        intro.SetResourceReference(StyleProperty, "Caption");
        col.Children.Add(intro);
        var row = new WrapPanel();
        row.Children.Add(Field(L.T("Адрес"), hostBox, 130));
        row.Children.Add(Field(L.T("Порт"), portBox, 70));
        row.Children.Add(Field(L.T("Пароль"), pass, 140));
        col.Children.Add(row);
        save.SetResourceReference(StyleProperty, "Primary");
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Click += async (_, _) => await SaveAndCheck();
        col.Children.Add(save);
        status.SetResourceReference(StyleProperty, "Body");
        col.Children.Add(status);
        var sc = PhoneUi.Text(L.T("Сцены"), "Caption");
        scenesRow.Children.Add(sc);
        scenes.TextWrapping = TextWrapping.Wrap;
        scenesRow.Children.Add(scenes);
        col.Children.Add(scenesRow);
        Child = col;
        AutomationProperties_Set();
    }

    private void AutomationProperties_Set()
    {
        System.Windows.Automation.AutomationProperties.SetName(hostBox, L.T("Адрес OBS"));
        System.Windows.Automation.AutomationProperties.SetName(portBox, L.T("Порт OBS"));
        System.Windows.Automation.AutomationProperties.SetName(pass, L.T("Пароль OBS"));
    }

    private FrameworkElement Field(string label, Control box, double width)
    {
        var st = new StackPanel { Margin = new Thickness(0, 0, 10, 8) };
        var cap = new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) };
        cap.SetResourceReference(StyleProperty, "Caption");
        st.Children.Add(cap);
        box.Width = width; box.Height = 34; box.Padding = new Thickness(8, 0, 8, 0);
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.BorderThickness = new Thickness(1);
        box.SetResourceReference(Control.BackgroundProperty, "Base");
        box.SetResourceReference(Control.BorderBrushProperty, "LineStrong");
        box.SetResourceReference(Control.ForegroundProperty, "Ink1");
        if (box is TextBox t) t.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Ink1");
        if (box is PasswordBox p) p.SetResourceReference(PasswordBox.CaretBrushProperty, "Ink1");
        st.Children.Add(box);
        return st;
    }

    /// <summary>Показать сохранённое (пароль — только «сохранён»).</summary>
    public void Refresh()
    {
        var (h, port, hasPass) = Obs.Settings();
        hostBox.Text = h; portBox.Text = port.ToString();
        pass.Password = "";
        pass.Tag = hasPass;
        System.Windows.Automation.AutomationProperties.SetHelpText(pass, hasPass ? L.T("пароль сохранён") : "");
        if (!Obs.Configured) { Status(L.T("Не настроено."), null); return; }
        _ = Check();
    }

    private async Task SaveAndCheck()
    {
        int.TryParse(portBox.Text.Trim(), out int port);
        // Пустое поле пароля при сохранённом пароле — не менять его.
        string pw = pass.Password.Length > 0 ? pass.Password : (pass.Tag is true ? null : "");
        Obs.Save(hostBox.Text, port, pw);
        pass.Password = "";
        pass.Tag = Obs.Settings().HasPassword;
        await Check();
    }

    private async Task Check()
    {
        save.IsEnabled = false;
        Status(L.T("Проверяю подключение к OBS…"), null);
        var s = await Obs.TryConnect();
        save.IsEnabled = true;
        if (s.Connected)
        {
            scenes.Text = string.Join(", ", s.Scenes);
            Status(L.F("OBS подключён: сцен {0}, {1}.", s.Scenes.Count, s.Streaming ? L.T("идёт эфир") : L.T("эфира нет")) + (Obs.Settings().HasPassword ? " " + L.T("Пароль сохранён.") : ""), true);
            scenesRow.Visibility = s.Scenes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        else Status(s.Problem.Length > 0 ? s.Problem : L.T("OBS не отвечает."), false);
    }

    private void Status(string text, bool? ok)
    {
        status.Text = text;
        status.SetResourceReference(TextBlock.ForegroundProperty, ok == true ? "Good" : ok == false ? "Warn" : "Ink2");
        chip.Kind = ok == true ? PkKind.Good : ok == false ? PkKind.Warn : PkKind.Neutral;
        chip.Text = ok == true ? "подключено" : ok == false ? "не отвечает" : Obs.Configured ? "проверяю…" : "не настроено";
        if (ok != true) scenesRow.Visibility = Visibility.Collapsed;
    }
}
