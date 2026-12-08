using System.Windows.Threading;
using PulsePC.Services;

namespace PulsePC;

/// <summary>
/// После автозапуска (--minimized): окно не показывается, программа сразу у часов. Люди не находили значок и думали,
/// что автозапуск не работает (п. 46, 07.12.2026). Через 20 с значок добавляется ещё раз (если панель задач при входе
/// была не готова, первую попытку Windows отбросила), и один раз за всё время — подсказка, где искать программу.
/// </summary>
public partial class MainWindow
{
    private const string AutostartNoticeKey = "autostart.noticeShown";

    private void AfterAutostart()
    {
        var once = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        once.Tick += (_, _) =>
        {
            once.Stop();
            if (closed) return;
            tray.Readd();
            if (settings.GetBool(AutostartNoticeKey)) return;
            // Чуть позже повторного добавления: уведомление показывается от значка, он должен уже стоять.
            var notice = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            notice.Tick += (_, _) =>
            {
                notice.Stop();
                if (closed || !Hidden) return;      // окно уже открыли — подсказка не нужна
                // Прямо от значка, мимо капсулы: подсказка — про сам значок (в капсуле наверху экрана она звучала бы странно,
                // а в тихие часы капсула её бы не показала). Отметка «показана» — только когда Windows её приняла.
                if (!tray.Balloon(L.T("Пульс ПК запущен"), L.T("Значок — у часов (если его не видно, нажмите стрелку ^). Нажмите, чтобы открыть."))) return;
                settings.SetBool(AutostartNoticeKey, true);
                settings.Save();
            };
            notice.Start();
        };
        once.Start();
    }
}
