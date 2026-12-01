using System.Windows;
using System.Windows.Controls;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// «Пульс ПК вместе с Windows» прямо в программе (просьба 30.11.2026: раньше включалось только при установке).
/// Та же задача планировщика, что ставит установщик: программа работает с правами администратора, а запись Run такие
/// программы при входе не запускает. Проверка и переключение идут в фоне — schtasks отвечает не мгновенно.
/// </summary>
internal static class SelfAutostart
{
    private const string Tag = "self-autostart";

    /// <summary>Карточка в начале раздела «Автозагрузка».</summary>
    public static void Attach(Panel body)
    {
        if (body.Children.OfType<FrameworkElement>().Any(c => Tag.Equals(c.Tag))) return;
        var toggle = Bits.Toggle(L.T("Пульс ПК вместе с Windows"), false);
        toggle.IsEnabled = false;
        var card = Bits.Card("", L.T("Пульс ПК вместе с Windows"), L.T("Проверяю…"), toggle);
        card.ShowIcon = false;
        card.Tag = Tag;
        body.Children.Insert(0, card);
        const string about = "Программа запускается при входе в Windows и сразу прячется к часам: игры записываются с первой минуты, капсула и телефон работают без ручного запуска.";
        bool busy = false;
        Task.Run(Installer.AutostartOn).ContinueWith(t => card.Dispatcher.BeginInvoke(() =>
        {
            bool on = t.IsCompletedSuccessfully && t.Result;
            toggle.IsChecked = on;
            toggle.IsEnabled = true;
            card.Text = L.T(about);
            void Switch(bool want)
            {
                if (busy) return;
                busy = true;
                toggle.IsEnabled = false;
                Task.Run(() => Installer.SetAutostart(want)).ContinueWith(r => card.Dispatcher.BeginInvoke(() =>
                {
                    string err = r.IsCompletedSuccessfully ? r.Result : L.T("не получилось");
                    if (err != null)
                    {
                        toggle.IsChecked = !want;                       // вернуть как было
                        card.Text = L.F("Не получилось: {0}", err);
                    }
                    else card.Text = L.T(about);
                    toggle.IsEnabled = true;
                    busy = false;
                }));
            }
            toggle.Checked += (_, _) => { if (!busy) Switch(true); };
            toggle.Unchecked += (_, _) => { if (!busy) Switch(false); };
        }));
    }
}
