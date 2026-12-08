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
        Task.Run(Installer.AutostartState).ContinueWith(t => card.Dispatcher.BeginInvoke(() =>
        {
            var info = t.IsCompletedSuccessfully ? t.Result : new Installer.AutostartInfo();
            toggle.IsChecked = info.On;
            toggle.IsEnabled = true;
            string problem = Problem(info);
            card.Text = L.T(about) + (problem == null ? "" : "\n" + problem);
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

    /// <summary>
    /// Почему автозапуск может не сработать (п. 46): задача запускает другую копию или удалённый файл, выключена,
    /// прошлый запуск не удался, программа запущена прямо из архива. null — всё в порядке.
    /// </summary>
    internal static string Problem(Installer.AutostartInfo a)
    {
        if (Installer.InTemp(Environment.ProcessPath))
            return L.T("Программа запущена из временной папки (прямо из архива) — после перезагрузки её там не будет. Распакуйте архив в постоянную папку.");
        // Папку этой копии может изменить программа без прав администратора (переносная копия на рабочем столе, в «Загрузках»,
        // в D:\Games). Автозапуск такой копии работает, как в 1.6.0, но во включённом состоянии советуем установить программу.
        string open = a.HereOpen;
        if (a.Exists && !a.PointsHere && a.Command != "")
            return a.CommandMissing
                ? L.F("Сейчас при входе запускается файл, которого уже нет: {0}. Включите переключатель — будет запускаться эта копия.", a.Command)
                : L.F("Сейчас при входе запускается другая копия: {0}. Включите переключатель — будет запускаться эта.", a.Command);
        if (a.On && open != null)
            return L.F("Автозапуск открывает эту копию с правами администратора без вопроса Windows, но «{0}» может изменить любая программа без прав администратора. Безопаснее установить Пульс ПК, включить автозапуск в установленной копии, а здесь выключить.", open);
        if (a.Exists && a.PointsHere && !a.Enabled)
            return L.T("Задача автозапуска выключена в планировщике Windows. Включите переключатель — программа создаст её заново.");
        if (a.On && a.LastFailed && a.LastResult is int code)
            return L.F("Прошлый запуск при входе не удался: {0}.", Installer.ResultText(code));
        if (a.On && a.LastRun != DateTime.MinValue)
            return L.F("Последний запуск при входе: {0}. Окно при этом не открывается — значок программы у часов (иногда под стрелкой ^).", RunAt(a.LastRun));
        return null;
    }

    /// <summary>Когда был последний запуск при входе: по-русски «07.12 09:15», по-английски «Dec 7, 9:15 AM» (не «07.12» — его прочли бы как 12 июля).</summary>
    internal static string RunAt(DateTime t) => t.ToString(L.En ? "MMM d, h:mm tt" : "dd.MM HH:mm", L.Culture);
}
