using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PulsePC.Panels;
using PulsePC.Services;
using Geom = PulsePC.CapsuleCard.Geom;

namespace PulsePC;

/// <summary>
/// Общие части вкладок карточки капсулы: ряды и отступы, время трека, плитка «Программы» (закреплённые программы), поток звука
/// и каталог программ на время открытой карточки, переход в окно программы, подтверждение и системные вызовы (блокировка, сон).
/// Старые разделы прежней карточки (до вкладок) удалены вместе с вкладкой «События» — ими больше никто не пользуется.
/// </summary>
internal static class CardParts
{
    private static bool startedAudio, startedCatalog;

    /// <summary>Вид открытой карточки (задаёт <see cref="CapsuleCard.Build"/>).</summary>
    internal static Look K { get; set; }

    /// <summary>Карточка закрылась: поток звука нужен был только ей — отпускаем, если панель телефона его не держит.</summary>
    internal static void Release()
    {
        if (startedAudio && !PhoneServer.Enabled) { try { AudioWorker.Stop(); } catch { } }
        if (startedCatalog && !PhoneServer.Enabled) { try { AppCatalog.Stop(); } catch { } }      // наблюдение за «Пуском» — только пока открыта карточка
        startedAudio = startedCatalog = false;
    }

    /// <summary>Поток звука для громкости программ (нужен карточке, пока она открыта; отпускается в <see cref="Release"/>).</summary>
    internal static void StartAudio()
    {
        if (startedAudio || PhoneServer.Enabled) return;
        try { AudioWorker.Start(); startedAudio = true; } catch (Exception ex) { Log.Info("капсула: звук — " + ex.Message); }
    }

    internal static FrameworkElement Gapped(FrameworkElement e) { e.Margin = new Thickness(0, 12, 0, 0); return e; }

    internal static Grid Three(params FrameworkElement[] tiles)
    {
        var g = new Grid();
        for (int i = 0; i < tiles.Length; i++)
        {
            if (i > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(tiles[i], i * 2);
            g.Children.Add(tiles[i]);
        }
        return g;
    }

    internal static StackPanel Row(double gap = 0) => new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

    internal static FrameworkElement Spacer(double w = 8, double h = 0) => new Border { Width = w, Height = h };

    internal static string Clock(long ms) => TimeSpan.FromMilliseconds(ms).ToString(ms >= 3600000 ? @"h\:mm\:ss" : @"m\:ss");

    // ================================================================== свои программы
    internal static FrameworkElement Programs(PanelHost host, CapsuleWindow w, bool row = false, Action<Action> addHook = null)
    {
        if (!AppCatalog.Watching) { try { AppCatalog.Start(); startedCatalog = true; } catch (Exception ex) { Log.Error("капсула: каталог программ", ex); } }
        var holder = new ContentControl();
        Border tile = null;     // в строке: пустой список — блока нет (добавить можно кнопкой из addHook)
        void Grid()
        {
            FrameworkElement g;
            var cells = new List<FrameworkElement>();
            var cols = new UniformGrid { Columns = row ? 9 : 4 };
            foreach (var id in Capsule.Pins(host.Settings))
            {
                var a = AppCatalog.Find(id);
                if (a == null) continue;
                var b = AppButton(a.Name, id, () => { w.CloseCard(); try { AppCatalog.Launch(a); } catch (Exception ex) { Log.Error("капсула: запуск " + a.Name, ex); } });
                var menu = new ContextMenu();
                var del = new MenuItem { Header = L.T("Убрать из капсулы") };
                del.Click += (_, _) => { Capsule.SetPins(host.Settings, Capsule.Pins(host.Settings).Where(x => x != id)); Grid(); };
                menu.Items.Add(del);
                b.ContextMenu = menu;
                cells.Add(b);
            }
            if (cells.Count < 8 && !(row && cells.Count == 0)) cells.Add(AppButton(L.T("Добавить"), null, Search));
            if (row)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var c in cells) { c.Width = 76; line.Children.Add(c); }
                g = line;
                if (tile != null) tile.Visibility = cells.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                foreach (var c in cells) cols.Children.Add(c);
                g = cols;
            }
            holder.Content = g;
        }
        void Search()
        {
            var col = new StackPanel();
            var box = new TextBox
            {
                Background = Brushes.Transparent, Foreground = K.Ink1B, CaretBrush = K.Ink1B, BorderThickness = new Thickness(0),
                FontSize = 13, FontFamily = K.Font, VerticalContentAlignment = VerticalAlignment.Center,
            };
            System.Windows.Automation.AutomationProperties.SetName(box, L.T("Имя программы"));
            var field = new Border { Child = box, Background = K.TileHoverB, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 8) };
            var list = new StackPanel();
            void Find()
            {
                list.Children.Clear();
                var (items, _) = AppCatalog.Search(box.Text, null, 0, 5);
                if (items.Count == 0) list.Children.Add(K.Text(AppCatalog.All().Count == 0 ? L.T("Список программ ещё собирается…") : L.T("Ничего не нашлось."), 12.5, K.Ink3B));
                foreach (var a in items)
                {
                    var face = new Border { Child = K.Text(a.Name, 13), Height = 32, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 0, 10, 0) };
                    list.Children.Add(K.Press(face, () => { Capsule.SetPins(host.Settings, Capsule.Pins(host.Settings).Append(a.Id)); Grid(); }, a.Name, Brushes.Transparent, K.TileHoverB));
                }
            }
            box.TextChanged += (_, _) => Find();
            col.Children.Add(field);
            col.Children.Add(list);
            var back = K.Pill(L.T("Готово"), Grid, false, 30); back.HorizontalAlignment = HorizontalAlignment.Left; back.Margin = new Thickness(0, 8, 0, 0);
            col.Children.Add(back);
            holder.Content = col;
            if (tile != null) tile.Visibility = Visibility.Visible;
            Find();
            box.Dispatcher.BeginInvoke(() => box.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        }
        Grid();
        if (!row) return K.Section(L.T("Программы"), holder);
        tile = K.Tile(holder, new Thickness(8, 4, 8, 4));
        addHook?.Invoke(Search);
        Grid();
        return tile;
    }

    internal static Button AppButton(string name, string id, Action click)
    {
        var icon = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(12), Background = K.TileHoverB, HorizontalAlignment = HorizontalAlignment.Center };
        if (id == null) icon.Child = K.Icon("M7,1 V13 M1,7 H13", 16, K.Ink2B);
        else
        {
            var img = new Image { Width = 30, Height = 30 };
            icon.Child = img;
            Task.Run(() => RemoteIcons.Png(AppCatalog.IconSource(id))).ContinueWith(t => img.Dispatcher.BeginInvoke(() => img.Source = CapsuleWindow.Picture(t.IsCompletedSuccessfully ? t.Result : null, 64)));
        }
        var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        col.Children.Add(icon);
        var t = K.Text(name, 11, K.Ink2B); t.MaxWidth = 64; t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 5, 0, 0);
        col.Children.Add(t);
        var face = new Border { Child = col, CornerRadius = new CornerRadius(12), Padding = new Thickness(2, 4, 2, 4) };
        return K.Press(face, click, name, Brushes.Transparent, K.TileB);
    }

    internal static UIElement Line(FrameworkElement left, FrameworkElement right)
    {
        var d = new DockPanel { Margin = new Thickness(0, 4, 0, 4), LastChildFill = true };
        DockPanel.SetDock(right, Dock.Right);
        right.VerticalAlignment = VerticalAlignment.Center;
        right.Margin = new Thickness(10, 0, 0, 0);
        d.Children.Add(right);
        d.Children.Add(left);
        return d;
    }

    // ================================================================== общее
    internal static bool Ask(string q) => MessageBox.Show(q, "Пульс ПК", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Показать окно программы и перейти в раздел (null — просто показать).</summary>
    internal static void OpenApp(PanelHost host, string target)
    {
        if (Application.Current?.MainWindow is MainWindow mw) mw.ShowFromTray();
        if (target != null) host.Open(target);
    }

    [DllImport("user32.dll")] internal static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] internal static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);
}
