using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PulsePC.Panels;
using PulsePC.Services;
using Geom = PulsePC.CapsuleCard.Geom;

namespace PulsePC;

/// <summary>
/// Вкладка «Играть» (по одобренному макету B): до трёх последних игр плитками с настоящими обложками
/// (<see cref="GameCovers"/>: свой файл, кэш Steam на этом ПК, при разрешении — картинка из магазина; нет обложки —
/// крупный значок exe игры на размытом фоне его же цветов), под ними «Перед игрой» (память, программы к разгрузке,
/// максимальное питание на время игры, «Подготовить») и «Во время игры» (запись, оверлей, блокировка Win, «Не беспокоить»).
/// Щелчок по плитке запускает игру. Опрос — раз в секунду, пока вкладка видна: «Перед игрой» перечитывается раз в 10 с, не в игре.
/// </summary>
internal sealed class TabPlay : ICapsuleTab
{
    public string Id => "play";

    private Look K;
    private PanelHost host;
    private CapsuleWindow w;

    private sealed class Cell
    {
        public GameSession Session;
        public ContentControl Holder;
        public GameEntry Entry;
        public byte[] Icon;
        public bool IconTried;
        public string CoverFile;      // по какому файлу нарисована плитка сейчас (для обновления по Ready)
    }

    private readonly List<Cell> cells = new();
    private bool libraryLoaded;
    private bool subscribed;

    // «Перед игрой»
    private TextBlock memText, progText, status;
    private Button prepare;
    private long beforeAt;
    private int beforeBusy;

    /// <summary>Список игр программы (для запуска и значка). Подменяется в снимках: настоящая библиотека не читается.</summary>
    internal static Func<List<GameEntry>> Library = GameLibrary.Load;

    /// <summary>Включить или выключить режим питания «по игре» (в фоне). Подменяется в проверках и снимках.</summary>
    internal static Func<PanelHost, string, string> PowerSet = PowerAuto.SetMode;

    /// <summary>Оверлей включить или выключить. Подменяется в проверках и снимках.</summary>
    internal static Action<AppSettings, bool> OverlaySet = (s, on) =>
    {
        if (Overlay.Ready) Overlay.SetEnabled(on);
        else { s.SetBool(OverlayOptions.KOn, on); s.Save(); }
    };

    // ================================================================== чистые помощники (проверяются)

    /// <summary>До n последних игр: у каждой — самая свежая сессия, новые выше; повтор названия без учёта регистра — одна игра.</summary>
    internal static List<GameSession> Recent(IEnumerable<GameSession> sessions, int n, ICollection<string> hidden = null) =>
        (sessions ?? Array.Empty<GameSession>())
            .Where(s => !string.IsNullOrEmpty(s.Game))
            .Where(s => hidden == null || !hidden.Any(h => string.Equals(h, s.Game.Replace("|", " ").Trim(), StringComparison.OrdinalIgnoreCase)))
            .GroupBy(s => s.Game, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(s => s.End).First())
            .OrderByDescending(s => s.End).Take(n).ToList();

    /// <summary>«FPS 144 · 1 % 97»; нет средней частоты — пусто.</summary>
    internal static string FpsLine(GameSession s)
    {
        if (s?.AvgFps is not double f) return "";
        return s.Low1Fps is double low ? L.F("FPS {0} · 1 % {1}", Math.Round(f), Math.Round(low)) : L.F("FPS {0}", Math.Round(f));
    }

    private static readonly Regex NotGame = new(@"unins|setup|install|crash|redist|vc_?redist|dxsetup|launcher|helper|update|report|cef|webview", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>exe, с которого берётся значок: цель запуска, если это exe, иначе самый большой «настоящий» exe в папке игры (и на уровень глубже).</summary>
    internal static string ExeFor(GameEntry g)
    {
        if (g == null) return null;
        try
        {
            if (!string.IsNullOrEmpty(g.Target) && g.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(g.Target)) return g.Target;
            if (string.IsNullOrEmpty(g.InstallDir) || !Directory.Exists(g.InstallDir)) return null;
            var files = new List<FileInfo>();
            void Take(string dir) { foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.exe")) files.Add(f); }
            Take(g.InstallDir);
            foreach (var d in Directory.EnumerateDirectories(g.InstallDir).Take(20)) { try { Take(d); } catch { } }
            var good = files.Where(f => !NotGame.IsMatch(f.Name)).OrderByDescending(f => f.Length).FirstOrDefault()
                       ?? files.OrderByDescending(f => f.Length).FirstOrDefault();
            return good?.FullName;
        }
        catch { return null; }
    }

    // ================================================================== сборка
    public FrameworkElement Build(PanelHost h, CapsuleWindow win)
    {
        host = h; w = win; K = win.Look;
        cells.Clear(); libraryLoaded = false; beforeAt = 0; launched = false;
        Detach();
        GameCovers.Ready += OnCover;
        subscribed = true;

        var col = new StackPanel();
        gamesHolder = new ContentControl { Focusable = false, Content = Games() };
        col.Children.Add(gamesHolder);
        var two = CardParts.Gapped(CardParts.Three(Before(), During()));
        col.Children.Add(two);
        LoadLibrary();
        RefreshBefore();
        return col;
    }

    public void Closed()
    {
        Detach();
        cells.Clear();
        K = null; host = null; w = null;
    }

    private void Detach()
    {
        if (subscribed) GameCovers.Ready -= OnCover;
        subscribed = false;
    }

    public void Tick() { if (K != null) RefreshBefore(); }

    // ================================================================== недавние игры
    private ContentControl gamesHolder;

    /// <summary>Крестик на плитке: игра уходит из «Играть» (вернуть — «Капсула» → «Скрытые в «Играть»»), на её место встаёт следующая.</summary>
    private void Hide(GameSession s)
    {
        var st = host?.Settings;
        if (st == null || gamesHolder == null || !Capsule.HidePlay(st, s.Game)) return;
        st.Save();
        cells.Clear();
        gamesHolder.Content = Games();
        LoadLibrary();
    }

    private FrameworkElement Games()
    {
        var all = host.Sessions();
        var last = Recent(all, 3, Capsule.PlayHidden(host.Settings));
        if (last.Count == 0)
        {
            var empty = K.Text(Recent(all, 1).Count > 0
                ? L.T("Все недавние игры скрыты. Вернуть их можно в настройках капсулы: «Скрытые в «Играть»».")
                : L.T("Здесь появятся игры, когда программа запишет первую сессию."), 13, K.Ink2B);
            empty.TextWrapping = TextWrapping.Wrap; empty.TextTrimming = TextTrimming.None;
            return K.Tile(empty, new Thickness(16, 18, 16, 18));
        }
        var g = new UniformGrid { Columns = 3, Margin = new Thickness(-4, 0, -4, 0) };
        foreach (var s in last)
        {
            var cell = new Cell { Session = s, Holder = new ContentControl { Margin = new Thickness(4, 0, 4, 0), Focusable = false, Height = 150 } };
            cells.Add(cell);
            Paint(cell);
            g.Children.Add(cell.Holder);
            if (cell.CoverFile == null) GameCovers.Want(s.Game);
        }
        return g;
    }

    /// <summary>Приходит НЕ из потока окна: переносим в окно и перерисовываем плитку этой игры.</summary>
    private void OnCover(string game)
    {
        var win = w;
        win?.Dispatcher.BeginInvoke(() =>
        {
            if (w != win) return;
            foreach (var c in cells.Where(c => string.Equals(c.Session.Game, game, StringComparison.OrdinalIgnoreCase))) Paint(c);
        });
    }

    private void LoadLibrary()
    {
        if (cells.Count == 0) return;
        var win = w;
        Task.Run(() => { try { return Library() ?? new List<GameEntry>(); } catch { return new List<GameEntry>(); } }).ContinueWith(t => win.Dispatcher.BeginInvoke(() =>
        {
            if (w != win) return;
            libraryLoaded = true;
            foreach (var c in cells)
            {
                c.Entry = t.Result.FirstOrDefault(x => string.Equals(x.Title, c.Session.Game, StringComparison.OrdinalIgnoreCase));
                Paint(c);
                if (c.CoverFile == null && c.Entry != null) LoadIcon(c);
            }
        }));
    }

    /// <summary>Значок exe — только если обложки нет: читается в фоне один раз.</summary>
    private void LoadIcon(Cell c)
    {
        if (c.IconTried) return;
        c.IconTried = true;
        var win = w; var entry = c.Entry;
        Task.Run(() => { try { return RemoteIcons.Png(ExeFor(entry)); } catch { return null; } }).ContinueWith(t => win.Dispatcher.BeginInvoke(() =>
        {
            if (w != win || !t.IsCompletedSuccessfully || t.Result == null) return;
            c.Icon = t.Result;
            Paint(c);
        }));
    }

    private void Paint(Cell c)
    {
        var s = c.Session;
        string file = GameCovers.CoverPath(s.Game);
        ImageSource cover = file != null ? Load(file, 640) : null;
        c.CoverFile = cover != null ? file : null;
        ImageSource icon = cover == null && c.Icon != null ? CapsuleWindow.Picture(c.Icon, 96) : null;

        var layers = new Grid();
        var back = new Border { CornerRadius = new CornerRadius(14), Background = K.TileB };
        if (cover != null) back.Background = new ImageBrush(cover) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
        else if (icon is BitmapSource bs) back.Background = Blurred(bs);
        layers.Children.Add(back);
        // Без обложки фон — размытые цвета значка, поверх ещё затемнение цветом основы, чтобы текст читался.
        byte A(int x) => (byte)x;
        var fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        fade.GradientStops.Add(new GradientStop(Color.FromArgb(0, K.Base.R, K.Base.G, K.Base.B), cover != null ? 0.30 : 0.0));
        fade.GradientStops.Add(new GradientStop(Color.FromArgb(A(cover != null ? 220 : 110), K.Base.R, K.Base.G, K.Base.B), cover != null ? 0.68 : 0.7));
        fade.GradientStops.Add(new GradientStop(Color.FromArgb(A(cover != null ? 242 : 170), K.Base.R, K.Base.G, K.Base.B), 1.0));
        layers.Children.Add(new Border { CornerRadius = new CornerRadius(14), Background = fade, IsHitTestVisible = false });

        if (cover == null)
        {
            FrameworkElement mark;
            if (icon != null) mark = new Image { Source = icon, Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, 12, 0, 0) };
            else
            {
                var letter = K.Text(s.Game.Length > 0 ? s.Game[..1].ToUpper(L.Culture) : "?", 30, K.Ink2B, FontWeights.SemiBold);
                letter.FontFamily = K.Display;
                mark = new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(14), Background = K.TileHoverB, Child = letter, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, 14, 0, 0) };
                letter.HorizontalAlignment = HorizontalAlignment.Center; letter.VerticalAlignment = VerticalAlignment.Center;
            }
            layers.Children.Add(mark);
        }

        var ago = K.Text(ProgramUsage.Ago(s.End, DateTime.Now), 11, K.Ink1B, FontWeights.SemiBold);
        layers.Children.Add(new Border
        {
            Child = ago, Background = new SolidColorBrush(Color.FromArgb(215, K.Base.R, K.Base.G, K.Base.B)), CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 2, 8, 3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 10, 0),
        });

        var foot = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(14, 0, 12, 11) };
        var title = K.Text(s.Game, 14.5, K.Ink1B, FontWeights.SemiBold); title.FontFamily = K.Display;
        foot.Children.Add(title);
        string fps = FpsLine(s);
        if (fps != "") { var f = K.Text(fps, 12, K.Ink2B); f.FontFamily = K.Num; f.Margin = new Thickness(0, 2, 0, 0); foot.Children.Add(f); }
        layers.Children.Add(foot);

        var face = new Border { Child = layers, CornerRadius = new CornerRadius(14), Height = 150 };
        var card = c;
        var button = K.Press(face, () => Launch(card), card.Entry != null ? L.F("Играть: {0}", s.Game) : s.Game, null, null);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        if (card.Entry == null) button.Cursor = System.Windows.Input.Cursors.Arrow;

        // Крестик «Скрыть» — поверх плитки, а не внутри кнопки запуска: щелчок по нему игру не запускает. Виден при наведении и с клавиатуры.
        var cross = K.Text("✕", 12, K.Ink1B, FontWeights.SemiBold);
        cross.HorizontalAlignment = HorizontalAlignment.Center; cross.VerticalAlignment = VerticalAlignment.Center;
        var hide = K.Press(new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Child = cross,
            Background = new SolidColorBrush(Color.FromArgb(215, K.Base.R, K.Base.G, K.Base.B)),
        }, () => Hide(card.Session), L.F("Скрыть {0} из «Играть»", s.Game), null, null);
        hide.HorizontalAlignment = HorizontalAlignment.Left; hide.VerticalAlignment = VerticalAlignment.Top;
        hide.Margin = new Thickness(8, 8, 0, 0); hide.ToolTip = L.T("Скрыть из «Играть»");
        hide.Opacity = 0; hide.IsHitTestVisible = false;          // невидимый крестик не нажимается (касание угла плитки на сенсорном экране)
        var over = new Grid();
        over.Children.Add(button); over.Children.Add(hide);
        void Show(bool on) { bool v = on || hide.IsKeyboardFocused; hide.Opacity = v ? 1 : 0; hide.IsHitTestVisible = v; }
        over.MouseEnter += (_, _) => Show(true);
        over.MouseLeave += (_, _) => Show(false);
        hide.GotKeyboardFocus += (_, _) => Show(true);
        hide.LostKeyboardFocus += (_, _) => Show(over.IsMouseOver);
        c.Holder.Content = over;
    }

    /// <summary>Запуск игры (подменяется в проверках).</summary>
    internal static Action<GameEntry> LaunchGame = GameLibrary.Launch;

    private bool launched;

    private void Launch(Cell c) => Start(c.Entry, () => w?.CloseCard());

    /// <summary>Щелчок по плитке: один запуск за открытие карточки (второй щелчок при закрытии ничего не делает).</summary>
    internal bool Start(GameEntry game, Action close)
    {
        if (game == null || launched) return false;
        launched = true;
        try { close(); } catch (Exception ex) { Log.Info("капсула: закрытие карточки — " + ex.Message); }
        try { LaunchGame(game); } catch (Exception ex) { Log.Error("капсула: запуск игры", ex); }
        return true;
    }

    private static ImageSource Load(string file, int px)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = px; b.UriSource = new Uri(file); b.EndInit(); b.Freeze();
            return b;
        }
        catch { return null; }
    }

    /// <summary>Размытие значка: картинка уменьшается до нескольких пикселей и растягивается плавной интерполяцией (как фон музыки).</summary>
    private Brush Blurred(BitmapSource src)
    {
        try
        {
            double k = 6.0 / Math.Max(1, src.PixelWidth);
            var tiny = new TransformedBitmap(src, new ScaleTransform(k, k));
            tiny.Freeze();
            var brush = new ImageBrush(tiny) { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            brush.Freeze();
            return brush;
        }
        catch { return K.TileHoverB; }
    }

    /// <summary>Подпись «Освободить память», пока числа нет: в игре замер не идёт, число появится после игры.</summary>
    internal static string MemWaiting(bool inGame) => inGame ? L.T("после игры") : L.T("считаю…");

    // ================================================================== «Перед игрой»
    private FrameworkElement Before()
    {
        var col = new StackPanel();
        col.Children.Add(K.Label(L.T("Перед игрой")));
        memText = K.Text(MemWaiting(GameHooks.InGame), 12.5, K.Ink3B);
        col.Children.Add(CardParts.Line(K.Text(L.T("Освободить память"), 13, K.Ink1B), memText));
        progText = K.Text("", 12.5, K.Ink3B); progText.TextWrapping = TextWrapping.Wrap; progText.TextTrimming = TextTrimming.None;
        var prog = new StackPanel(); prog.Children.Add(progText); prog.Visibility = Visibility.Collapsed;
        col.Children.Add(prog);
        progHolder = prog;

        bool on = PowerAuto.ModeOf(host.Settings) != PowerAuto.ModeOff;
        col.Children.Add(CardParts.Line(K.Text(L.T("Максимальное питание на время игры"), 13, K.Ink1B),
            K.Switch(on, v => { var h = host; Task.Run(() => { try { PowerSet(h, v ? PowerAuto.ModeGame : PowerAuto.ModeOff); } catch (Exception ex) { Log.Info("капсула: питание — " + ex.Message); } }); }, L.T("Максимальное питание на время игры"))));

        var row = CardParts.Row(); row.Margin = new Thickness(0, 10, 0, 0);
        prepare = K.Pill(L.T("Подготовить"), Boost, true, 34);
        status = K.Text("", 12, K.Ink3B); status.Margin = new Thickness(12, 0, 0, 0); status.VerticalAlignment = VerticalAlignment.Center;
        status.TextWrapping = TextWrapping.Wrap; status.TextTrimming = TextTrimming.None; status.MaxWidth = 260;
        row.Children.Add(prepare); row.Children.Add(status);
        col.Children.Add(row);
        return K.Tile(col);
    }

    private StackPanel progHolder;

    private void Boost()
    {
        if (MemoryBoost.Running) return;
        status.Text = L.T("Идёт очистка…");
        prepare.IsEnabled = false;
        var win = w; var p = prepare; var st = status;
        Task.Run(() => MemoryBoost.Boost(true, 0, "", false)).ContinueWith(t => win.Dispatcher.BeginInvoke(() =>
        {
            p.IsEnabled = true;
            st.Text = t.IsCompletedSuccessfully ? MemoryBoost.Describe(t.Result) : L.T("Память не освобождена: неизвестная ошибка.");
            beforeAt = Environment.TickCount64;
        }));
    }

    private void RefreshBefore()
    {
        if (memText == null || MemoryBoost.Running) return;
        if (GameHooks.InGame) { if (memText.Text == MemWaiting(false)) memText.Text = MemWaiting(true); return; }   // в игре замер не идёт: «считаю…» не висит
        if (beforeAt != 0 && Environment.TickCount64 - beforeAt < 10_000) return;
        if (Interlocked.Exchange(ref beforeBusy, 1) != 0) return;
        beforeAt = Environment.TickCount64;
        var h = host; var win = w; var mem = memText;
        Task.Run(() => TabMain.BeforeSource(h)).ContinueWith(t =>
        {
            Interlocked.Exchange(ref beforeBusy, 0);
            if (!t.IsCompletedSuccessfully) return;
            var (gb, names) = t.Result;
            double free = double.NaN;
            try { var live = h.Live(); if (live.RamFreeGb > 0) free = live.RamFreeGb; } catch { }
            win.Dispatcher.BeginInvoke(() =>
            {
                if (w != win || memText != mem) return;
                var parts = new List<string>();
                if (!double.IsNaN(free)) parts.Add(L.F("свободно {0}", MemoryBoost.Gb(free)));
                if (gb >= 0.1) parts.Add(L.F("освободит ~{0}", MemoryBoost.Gb(gb)));
                mem.Text = parts.Count > 0 ? string.Join(" · ", parts) : "—";
                progText.Text = names.Count > 0 ? L.F("Разгрузит: {0}", string.Join(", ", names)) : "";
                progHolder.Visibility = names.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            });
        });
    }

    // ================================================================== «Во время игры»
    private FrameworkElement During()
    {
        var col = new StackPanel();
        col.Children.Add(K.Label(L.T("Во время игры")));
        var s = host.Settings;

        var recLabel = CardParts.Row();
        recLabel.Children.Add(K.Dot(K.BadB, 9)); recLabel.Children.Add(CardParts.Spacer(8));
        recLabel.Children.Add(K.Text(L.T("Записывать игры"), 13, K.Ink1B));
        col.Children.Add(CardParts.Line(recLabel, K.Switch(s.RecordSessions, on => Modules.Set(s, Modules.Record, on), L.T("Записывать игры"))));

        col.Children.Add(CardParts.Line(K.Text(L.T("Оверлей с FPS"), 13, K.Ink1B),
            K.Switch(s.GetBool(OverlayOptions.KOn), on => OverlaySet(s, on), L.T("Оверлей с FPS"))));

        var win = K.Switch(s.GetBool(InputTuning.WinLockKey), on =>
        {
            var h = host;
            Task.Run(() => { try { InputTuning.SetWinLock(h.Settings, on); } catch (Exception ex) { Log.Info("капсула: блокировка Win — " + ex.Message); } });
        }, L.T("Блокировать Win и свои клавиши"));
        if (!host.Admin) { win.IsEnabled = false; win.Opacity = 0.45; win.ToolTip = L.T("Нужны права администратора"); }
        col.Children.Add(CardParts.Line(K.Text(L.T("Блокировать Win и свои клавиши"), 13, K.Ink1B), win));

        col.Children.Add(CardParts.Line(K.Text(L.T("Не беспокоить в игре"), 13, K.Ink1B),
            K.Switch(Capsule.GameQuiet(s), on => { s.SetBool(Capsule.KGameQuiet, on); s.Save(); }, L.T("Не беспокоить в игре"))));
        var note = K.Text(L.T("Уведомления в игре копятся в «Событиях»."), 11.5, K.Ink3B);
        note.Margin = new Thickness(0, 6, 0, 0); note.TextWrapping = TextWrapping.Wrap; note.TextTrimming = TextTrimming.None;
        col.Children.Add(note);
        return K.Tile(col);
    }
}
