using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PulsePC.Services;

namespace PulsePC;

/// <summary>
/// «Очистка» по дискам (1.6, по одобренному макету 29.11.2026): выбор диска; на несистемном — кэш шейдеров и временные
/// файлы Steam в его библиотеке и корзина этого диска; «Что занимает место» — самые большие папки, только показ.
/// </summary>
public partial class MainWindow
{
    private string cleanDrive = Cleaner.SystemDrive;
    private bool spaceBusy;

    /// <summary>Пункты очистки выбранного диска (системного — прежние, остальных — свои).</summary>
    private void LoadCleanItems()
    {
        cleanAll = cleanDrive == Cleaner.SystemDrive ? Cleaner.BuildItems() : Cleaner.BuildDriveItems(cleanDrive);
        cleanShown.Clear(); cleanEmpty.Clear();
        foreach (var item in cleanAll)
        {
            item.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(CleanItem.Selected) or nameof(CleanItem.Bytes)) OnUi(UpdateCleanSelection); };
            cleanShown.Add(item);
        }
    }

    /// <summary>Кнопки дисков: «C: · система · 266 ГБ свободно». Один диск — переключатель не нужен.</summary>
    private void BuildCleanDrives()
    {
        CleanDrives.Children.Clear();
        var drives = new List<DriveInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.DriveType == DriveType.Fixed && d.IsReady) drives.Add(d); } catch { }
        }
        CleanDrivesBox.Visibility = drives.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var d in drives)
        {
            string l = d.Name[..1].ToUpperInvariant();
            string text = l + ":" + (l == Cleaner.SystemDrive ? " · " + L.T("система") : d.VolumeLabel.Length > 0 ? " · " + d.VolumeLabel : "")
                          + " · " + L.F("{0} свободно", Fmt.Size(d.AvailableFreeSpace));
            var r = new RadioButton { Content = text, GroupName = "CleanDrive", IsChecked = l == cleanDrive, Tag = l };
            r.SetResourceReference(StyleProperty, "PkSeg");
            r.Click += (_, _) => SwitchCleanDrive(l);
            CleanDrives.Children.Add(r);
        }
    }

    private void SwitchCleanDrive(string letter)
    {
        if (letter == cleanDrive || cleanScanning || busy > 0) { BuildCleanDrives(); return; }
        cleanDrive = letter;
        scanned = false; cleanGained = -1;
        LoadCleanItems();
        CleanEmptyHdr.Visibility = Visibility.Collapsed;
        BtnScan.Style = (Style)FindResource("Primary");
        BtnScan.Content = L.T("Найти мусор");
        BtnClean.Visibility = Visibility.Collapsed;
        Motion.SetText(CleanSummary, cleanDrive == Cleaner.SystemDrive
            ? L.T("Найдите мусор — программа покажет, сколько занимает каждая категория. Сам поиск ничего не удаляет.")
            : L.F("На диске {0} программа ищет только то, что Steam создаёт заново сам, и корзину этого диска. Игры, сохранения и ваши файлы не трогаются.", cleanDrive + ":"));
        SpaceList.Children.Clear();
        SpaceNote.Visibility = Visibility.Visible;
        BtnSpace.Content = L.T("Посмотреть");
        BuildCleanDrives();
        UpdateCleanSelection();
    }

    private async void BtnSpace_Click(object sender, RoutedEventArgs e)
    {
        if (spaceBusy) return;
        spaceBusy = true;
        BtnSpace.IsEnabled = false;
        SpaceNote.Text = L.T("Считаю размеры папок — на большом диске минута-две…");
        BeginBusy();
        string drive = cleanDrive;
        List<Cleaner.SpaceRow> rows;
        try { rows = await Task.Run(() => Cleaner.Space(drive)); }
        catch { rows = new(); }
        finally { EndBusy(); spaceBusy = false; BtnSpace.IsEnabled = true; }
        if (drive != cleanDrive) return;
        ShowSpace(rows);
    }

    private void ShowSpace(List<Cleaner.SpaceRow> rows)
    {
        SpaceList.Children.Clear();
        BtnSpace.Content = L.T("Посчитать заново");
        SpaceNote.Text = rows.Count == 0 ? L.T("Не удалось прочитать папки диска.") : L.T("Удалять ненужное — вручную, в Проводнике.");
        long max = rows.Where(r => !r.Rest).Select(r => r.Bytes).DefaultIfEmpty(1).Max();
        foreach (var r in rows)
        {
            var g = new Grid { Height = 42 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            var name = new TextBlock { Text = r.Rest ? L.F("Остальное · папок: {0}", r.RestCount) : r.Path, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13.5, Margin = new Thickness(0, 0, 14, 0) };
            name.SetResourceReference(TextBlock.ForegroundProperty, r.Rest ? "Ink3" : "Ink1");
            var track = new Grid { Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, Math.Min(r.Bytes, max)), GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, max - Math.Min(r.Bytes, max)), GridUnitType.Star) });
            var back = new Rectangle(); back.SetResourceReference(Shape.FillProperty, "Track"); Grid.SetColumnSpan(back, 2);
            var fill = new Rectangle(); fill.SetResourceReference(Shape.FillProperty, r.Rest ? "Ink4" : "Ink3");
            track.Children.Add(back); track.Children.Add(fill);
            var size = new TextBlock { Text = Fmt.Size(r.Bytes), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) };
            size.SetResourceReference(StyleProperty, "PkNum"); size.FontSize = 14;
            Grid.SetColumn(track, 1); Grid.SetColumn(size, 2);
            g.Children.Add(name); g.Children.Add(track); g.Children.Add(size);
            if (!r.Rest)
            {
                var open = new Button { Content = L.T("Открыть папку"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
                open.SetResourceReference(StyleProperty, "Link");
                string path = r.Path;
                open.Click += (_, _) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true }); } catch { } };
                Grid.SetColumn(open, 3);
                g.Children.Add(open);
            }
            var line = new Border { Child = g, BorderThickness = new Thickness(0, 0, 0, 1) };
            line.SetResourceReference(Border.BorderBrushProperty, "Line");
            SpaceList.Children.Add(line);
        }
    }
}
