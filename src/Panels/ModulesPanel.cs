using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// «Модули программы» (1.6, по одобренному макету 29.11.2026): выключенный модуль не запускает свою службу и не показывает
/// раздел. Применяется при запуске программы — после переключения предлагается перезапуск.
/// </summary>
public sealed class ModulesPanel : UserControl, ISystemPanel
{
    private PanelHost host;
    private readonly StackPanel root = new() { MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock verdict = Bits.Verdict("");
    private readonly StatusPill pill = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly UniformGrid grid = new() { Columns = 2, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Callout restart = new() { Kind = PkKind.Accent, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, bool> atStart = new();
    private static readonly int[] MinSecChoices = { 0, 30, 60, 120, 300 };
    private readonly RadioButton[] minSecBtns;
    private readonly TextBox minSecBox;
    private bool syncingMinSec;

    public ModulesPanel()
    {
        var top = new WrapPanel();
        top.Children.Add(verdict); top.Children.Add(pill);
        root.Children.Add(top);
        root.Children.Add(Bits.Sub(L.T("Выключенный модуль не работает в фоне совсем: его служба не запускается, а раздел пропадает из меню. Включить его обратно можно здесь в любой момент — записанное раньше не теряется.")));
        root.Children.Add(Bits.Head(L.T("Модули"), L.T("когда работает")));
        root.Children.Add(grid);
        var go = Bits.Button(L.T("Перезапустить программу"), primary: true);
        go.Click += (_, _) => App.Restart();
        restart.Text = L.T("Изменения вступят в силу после перезапуска программы.");
        restart.More = go;
        root.Children.Add(restart);
        root.Children.Add(Bits.Head(L.T("Запись сессий")));
        var seg = Bits.Seg("min-session", L.T("Сразу"), L.F("{0} с", 30), L.F("{0} мин", 1), L.F("{0} мин", 2), L.F("{0} мин", 5));
        minSecBtns = seg.Items;
        minSecBox = new TextBox
        {
            Width = 56, Height = 30, MaxLength = 4, Padding = new Thickness(4, 0, 4, 0),
            TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = L.T("Своя длительность в секундах (от 0 до 3600)"),
        };
        minSecBox.SetResourceReference(TextBox.ForegroundProperty, "Ink1");
        minSecBox.SetResourceReference(TextBox.CaretBrushProperty, "Ink1");
        minSecBox.SetResourceReference(TextBox.BackgroundProperty, "Bg");
        minSecBox.SetResourceReference(TextBox.BorderBrushProperty, "Line");
        void ApplyMinSec(int sec, bool fromBox)
        {
            if (syncingMinSec || host == null) return;
            syncingMinSec = true;
            try
            {
                sec = Math.Clamp(sec, 0, 3600);
                SessionRecorder.ConfiguredMinSeconds = sec;
                host.Settings.Set("sessions.minSec", sec.ToString());
                host.Settings.Save();
                if (!fromBox) minSecBox.Text = sec.ToString();
                int match = Array.IndexOf(MinSecChoices, sec);
                for (int j = 0; j < minSecBtns.Length; j++) minSecBtns[j].IsChecked = j == match;
            }
            finally { syncingMinSec = false; }
        }
        for (int i = 0; i < minSecBtns.Length; i++)
        {
            int sec = MinSecChoices[i];
            minSecBtns[i].Checked += (_, _) => ApplyMinSec(sec, fromBox: false);
        }
        void CommitBox()
        {
            if (int.TryParse(minSecBox.Text.Trim(), out int val)) ApplyMinSec(val, fromBox: false);
            else if (!syncingMinSec) { syncingMinSec = true; minSecBox.Text = SessionRecorder.ConfiguredMinSeconds.ToString(); syncingMinSec = false; }
        }
        minSecBox.LostFocus += (_, _) => CommitBox();
        minSecBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { CommitBox(); e.Handled = true; } };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(seg.Box);
        minSecBox.Margin = new Thickness(10, 0, 6, 0);
        right.Children.Add(minSecBox);
        var unit = Bits.Caption(L.T("с"));
        unit.VerticalAlignment = VerticalAlignment.Center;
        right.Children.Add(unit);
        var minCard = Bits.Card("", L.T("Минимальная длительность"),
            L.T("Короткие запуски меньше этого времени не попадают в список сессий и сводку за неделю."), right);
        minCard.ShowIcon = false;
        minCard.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(minCard);
        var note = Bits.Caption(L.T("Не выключаются: «Обзор», «Диагностика», «Оптимизация», «Установленные программы» и другие разделы, которые ничего не делают в фоне, пока их не открыть."));
        note.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(note);
        Content = root;
    }

    public void Attach(PanelHost h)
    {
        host = h;
        foreach (var m in Modules.All) atStart[m.Id] = Modules.On(h.Settings, m.Id);
    }

    public void Shown() => Fill();

    private void Fill()
    {
        if (host == null) return;
        grid.Children.Clear();
        foreach (var m in Modules.All)
        {
            bool on = Modules.On(host.Settings, m.Id);
            var t = Bits.Toggle(L.T(m.Title), on);
            var card = Bits.Card("", L.T(m.Title), L.T(m.What), t, Bits.Caption(on ? L.T(m.When) : L.T("выключен · раздел скрыт")));
            card.ShowIcon = false;
            card.Margin = new Thickness(0, 0, 10, 10);
            card.Opacity = on ? 1 : 0.72;
            t.Click += (_, _) => { Modules.Set(host.Settings, m.Id, t.IsChecked == true); Fill(); };
            grid.Children.Add(card);
        }
        int n = Modules.All.Count(m => Modules.On(host.Settings, m.Id)), off = Modules.All.Length - n;
        verdict.Text = L.F("Включено модулей: {0} из {1}", n, Modules.All.Length);
        (pill.Text, pill.Kind) = off == 0 ? (L.T("все включены"), PkKind.Good) : (L.F("выключено: {0}", off), PkKind.Neutral);
        // «Время в программах» и «Запись игр» включаются сразу, остальное — после перезапуска.
        bool needRestart = Modules.All.Any(m => m.Id is not (Modules.AppTime or Modules.Record) && atStart.TryGetValue(m.Id, out bool was) && was != Modules.On(host.Settings, m.Id));
        restart.Visibility = needRestart ? Visibility.Visible : Visibility.Collapsed;
        int curSec = int.TryParse(host.Settings.Get("sessions.minSec"), out int v) ? Math.Clamp(v, 0, 3600) : 120;
        syncingMinSec = true;
        try
        {
            minSecBox.Text = curSec.ToString();
            int idx = Array.IndexOf(MinSecChoices, curSec);
            for (int i = 0; i < minSecBtns.Length; i++) minSecBtns[i].IsChecked = i == idx;
        }
        finally { syncingMinSec = false; }
    }
}
