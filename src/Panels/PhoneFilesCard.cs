using System.Windows;
using System.Windows.Controls;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Карточка «Файлы» вкладки «Подключение»: куда кладутся файлы с телефона (папка, «Изменить…», «Открыть папку»), сколько
/// получено сегодня и что отдано телефону — «Отправить на телефон…» и список с «Убрать». Перетащить файлы можно на весь раздел
/// «Телефон» (PhoneSuitePanel). Телефон забирает отданное на экране «Файлы и буфер» по одноразовой ссылке (PanelFiles).
/// </summary>
public sealed class PhoneFilesCard : Border
{
    private readonly TextBlock folder = PhoneUi.Text("", "Body");
    private readonly TextBlock today = PhoneUi.Text("", "Body");
    private readonly StackPanel list = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock result = PhoneUi.Text("", "Caption");
    private PanelHost host;

    public PhoneFilesCard()
    {
        SetResourceReference(StyleProperty, "PkCard");
        Padding = new Thickness(16, 14, 16, 14);
        var col = new StackPanel();
        var head = PhoneUi.Text(L.T("телефон и ПК"), "Caption");
        col.Children.Add(ConnectKit.Head(L.T("Файлы"), head));

        // «С телефона — в папку»: подпись, путь и «Изменить…».
        var change = PhoneUi.Button(L.T("Изменить…"), "Link");
        var open = PhoneUi.Button(L.T("Открыть папку"), "Link");
        var reset = PhoneUi.Button(L.T("По умолчанию"), "Link");
        change.Click += (_, _) => Choose();
        open.Click += (_, _) =>
        {
            try { Directory.CreateDirectory(PanelFiles.Folder()); GameLibrary.OpenAsUser(PanelFiles.Folder()); }
            catch (Exception ex) { result.Text = ex.Message; }
        };
        reset.Click += (_, _) => { PanelFiles.SetFolder(""); Refresh(); };
        folder.TextWrapping = TextWrapping.Wrap;
        folder.SetResourceReference(TextBlock.FontFamilyProperty, "Mono");
        folder.FontSize = 12.5;
        var folderLinks = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        change.Margin = new Thickness(0, 0, 14, 0);
        reset.Margin = new Thickness(0, 0, 0, 0);
        folderLinks.Children.Add(change);
        folderLinks.Children.Add(reset);
        col.Children.Add(PhoneUi.Hairline(new Thickness(0, 10, 0, 10)));
        col.Children.Add(PhoneUi.Text(L.T("Файлы с телефона — в папку"), "Caption"));
        folder.Margin = new Thickness(0, 2, 0, 0);
        col.Children.Add(folder);
        col.Children.Add(folderLinks);

        // «Получено сегодня»: число и размер файлов, пришедших в папку сегодня, и «Открыть папку».
        col.Children.Add(PhoneUi.Hairline(new Thickness(0, 10, 0, 10)));
        col.Children.Add(PhoneUi.Text(L.T("Получено сегодня"), "Caption"));
        today.Margin = new Thickness(0, 2, 0, 0);
        col.Children.Add(today);
        open.Margin = new Thickness(0, 4, 0, 0);
        col.Children.Add(open);
        var note = PhoneUi.Text(L.T("Без перезаписи: если имя занято, новое получит «(2)». Файлы помечаются как скачанные из интернета. Только по кабелю или в приложении с шифрованием."), "Caption");
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 6, 0, 0);
        col.Children.Add(note);

        // «С ПК на телефон».
        col.Children.Add(PhoneUi.Hairline(new Thickness(0, 12, 0, 12)));
        var give = PhoneUi.Button(L.T("Отправить на телефон…"), "Primary");
        give.HorizontalAlignment = HorizontalAlignment.Left;
        give.Click += (_, _) => Pick();
        col.Children.Add(give);
        var how = PhoneUi.Text(L.T("Телефон заберёт их на экране «Файлы и буфер». Можно и перетащить файлы на раздел «Телефон». Список живёт до перезапуска программы."), "Caption");
        how.TextWrapping = TextWrapping.Wrap;
        how.Margin = new Thickness(0, 6, 0, 0);
        col.Children.Add(how);
        col.Children.Add(list);
        result.Margin = new Thickness(0, 6, 0, 0);
        result.TextWrapping = TextWrapping.Wrap;
        col.Children.Add(result);
        Child = col;

        PanelFiles.Changed += () => Dispatcher.BeginInvoke(Refresh);
    }

    public void Attach(PanelHost h) { host = h; Refresh(); }

    public void Refresh()
    {
        folder.Text = PanelFiles.Folder();
        today.Text = Received();
        list.Children.Clear();
        foreach (var o in PanelFiles.Offers())
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var t = PhoneUi.Text(o.Name + "  ·  " + Fmt.Size(o.Size), "Body");
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            t.VerticalAlignment = VerticalAlignment.Center;
            t.ToolTip = o.Path;
            row.Children.Add(t);
            var rm = PhoneUi.Button(L.T("Убрать"));
            string id = o.Id;
            rm.Click += (_, _) => PanelFiles.Withdraw(id);
            Grid.SetColumn(rm, 1);
            row.Children.Add(rm);
            list.Children.Add(row);
        }
    }

    /// <summary>«3 файла · 24 МБ» — файлы папки, изменённые сегодня (только верхний уровень, не больше 500 записей).</summary>
    private static string Received()
    {
        try
        {
            string dir = PanelFiles.Folder();
            if (!Directory.Exists(dir)) return L.T("пока ничего");
            int n = 0, seen = 0;
            long size = 0;
            var day = DateTime.Today;
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles())
            {
                if (++seen > 500) break;
                if (f.LastWriteTime >= day) { n++; size += f.Length; }
            }
            return n == 0 ? L.T("пока ничего") : Fmt.Plural(n, "файл", "файла", "файлов") + " · " + Fmt.Size(size);
        }
        catch { return L.T("пока ничего"); }
    }

    private void Choose()
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Куда класть файлы с телефона"), InitialDirectory = PanelFiles.Folder() };
        if (d.ShowDialog(Window.GetWindow(this)) == true) { result.Text = PanelFiles.SetFolder(d.FolderName) ?? ""; Refresh(); }
    }

    private void Pick()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = L.T("Отправить на телефон"), Multiselect = true, CheckFileExists = true };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        Give(d.FileNames);
    }

    /// <summary>Отдать файлы телефону (кнопка или перетаскивание на раздел). Папки пропускаются.</summary>
    public void Give(IEnumerable<string> paths)
    {
        var errors = new List<string>();
        int n = 0;
        foreach (var p in paths ?? Array.Empty<string>())
        {
            if (Directory.Exists(p)) { errors.Add(L.F("{0}: папки не передаются", Path.GetFileName(p))); continue; }
            string e = PanelFiles.Give(p);
            if (e == null) n++; else errors.Add(Path.GetFileName(p) + ": " + e);
        }
        result.Text = (n > 0 ? L.F("Отдано телефону: {0}.", n) + " " : "") + string.Join("; ", errors);
        Refresh();
    }
}
