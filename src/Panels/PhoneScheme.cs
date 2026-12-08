using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>Что рисует схема связи: этот компьютер (адрес, FPS идущей игры), до 4 телефонов, сколько ещё и гостей.</summary>
public sealed record SchemeData(string PcAddress, string PcFps, IReadOnlyList<SchemePhone> Phones, int MoreCount, int Guests);

/// <summary>
/// Телефон на схеме: Links — его соединения (wifi / tls / cable и задержка, null — замера нет), у телефона не на связи пусто;
/// Channel — «браузер · без шифрования»; Rights — права метками (On = действует, иначе охра: опасное право не по защищённому каналу);
/// LastSeen — «был вчера в 22:40» у телефона не на связи.
/// </summary>
public sealed record SchemePhone(string Id, string Name, bool Online, IReadOnlyList<(string Via, int? Ms)> Links, string Channel,
    IReadOnlyList<(string Right, bool On)> Rights, string LastSeen);

/// <summary>
/// Схема связи раздела «Телефон» (макет телефон-2.html, вариант A): на чертёжной сетке слева «этот компьютер», справа телефоны,
/// к каждому — линия на соединение: Wi-Fi — сплошная зелёная, кабель — зелёный пунктир, не на связи — тусклая точечная;
/// на линии подпись канала и задержки. Справа QR-код «новый телефон». Щелчок по телефону — PhoneClicked (его Id),
/// по «ещё N» — MoreClicked, по коду — AddClicked. Рисуется в OnRender, цвета — только кисти темы, без таймеров.
/// </summary>
public sealed class PhoneScheme : FrameworkElement
{
    // QR читается только при фиксированном контрасте (тёмные модули на белом), поэтому это не цвета темы.
    private static readonly Brush QrPaper = Frozen(Brushes.White), QrInk = Frozen(new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)));
    private static Brush Frozen(Brush b) { if (b.CanFreeze) b.Freeze(); return b; }
    public event Action<string> PhoneClicked;
    public event Action MoreClicked;
    public event Action AddClicked;

    /// <summary>Подпись под «+», когда кода нет (страница не работает): «вкладка «Подключение»» или «щелчок — включить».</summary>
    public string AddHint
    {
        get => addHint;
        set { if (addHint == value) return; addHint = value; InvalidateVisual(); }
    }
    private string addHint;

    private SchemeData data = new("", "", Array.Empty<SchemePhone>(), 0, 0);
    private string sig = "";
    private bool[,] qr;
    private string hover;
    private readonly List<(Rect Box, string Id)> hits = new();

    /// <summary>Сверху место под подписи карточки («Схема», подсказка справа) — их кладёт раздел поверх.</summary>
    public const double Top = 40;
    private const double Pad = 18, RowH = 84, GuestH = 56, MoreH = 30, IconW = 30, IconH = 52, TextGap = 12, QrCol = 136;

    public PhoneScheme()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;
        Focusable = false;
        System.Windows.Automation.AutomationProperties.SetName(this, L.T("Схема связи с телефонами"));
    }

    public void Set(SchemeData d)
    {
        d ??= new SchemeData("", "", Array.Empty<SchemePhone>(), 0, 0);
        string s = Sig(d);
        if (s == sig) return;
        bool rows = Rows(d) != Rows(data);
        data = d; sig = s;
        if (rows) InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Модули QR-кода «новый телефон» (адрес страницы); null — страница не запущена, вместо кода пунктирная рамка.</summary>
    public bool[,] Qr
    {
        get => qr;
        set { if (ReferenceEquals(qr, value)) return; qr = value; InvalidateVisual(); }
    }

    private static string Sig(SchemeData d) =>
        string.Join("\u0001", new[] { d.PcAddress, d.PcFps, d.MoreCount.ToString(), d.Guests.ToString() }
            .Concat(d.Phones.Select(p => string.Join("\u0002", p.Id, p.Name, p.Online, p.Channel, p.LastSeen,
                string.Join(",", p.Links.Select(l => l.Via + ":" + l.Ms)), string.Join(",", p.Rights.Select(r => r.Right + ":" + r.On))))));

    private static double Rows(SchemeData d) => Math.Max(1, d.Phones.Count) * RowH + (d.Guests > 0 ? GuestH : 0) + (d.MoreCount > 0 ? MoreH : 0);

    private static double Content(SchemeData d) => Math.Max(Rows(d), 176);

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsInfinity(available.Width) ? 700 : available.Width;
        return new Size(w, Top + Content(data) + 16);
    }

    // ───── Разметка по ширине ─────
    private readonly record struct Geo(double PcX, double LineX0, double PhoneX, double TextW, double QrX, double Cy, double RowsTop);

    private Geo Layout()
    {
        double w = ActualWidth;
        bool qrShown = w >= 640;
        double qrCol = qrShown ? QrCol : 0;
        double pcX = Pad + 86;                                   // середина монитора
        double textW = Math.Clamp(w * 0.26, 176, 240);
        double phoneX = w - Pad - qrCol - (qrShown ? 18 : 0) - textW - TextGap - IconW;
        double content = Content(data);
        double cy = Top + content / 2;
        double rowsTop = Top + (content - Rows(data)) / 2;
        return new Geo(pcX, pcX + 64, phoneX, textW, qrShown ? w - Pad - qrCol / 2 : -1, cy, rowsTop);
    }

    // ───── Отрисовка ─────
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 360 || h < 60) return;
        hits.Clear();
        DrawGrid(dc, w, h);
        var g = Layout();
        var good = GV.B(this, "Good");
        var lineStrong = GV.B(this, "LineStrong");

        // Строки справа: телефоны, гости, «ещё N». Сначала линии (под узлами), потом узлы и подписи на линиях.
        var phones = data.Phones;
        var ends = new List<(double Y, string Via, int? Ms, bool Online, bool Guest)>();
        double y = g.RowsTop;
        var rowsY = new List<double>();
        if (phones.Count == 0)
        {
            rowsY.Add(y + RowH / 2);
            y += RowH;
        }
        for (int i = 0; i < phones.Count; i++)
        {
            double cy = y + RowH / 2;
            rowsY.Add(cy);
            var p = phones[i];
            if (p.Online && p.Links.Count > 0)
            {
                int k = p.Links.Count;
                for (int j = 0; j < k; j++) ends.Add((cy + (j - (k - 1) / 2.0) * 28, p.Links[j].Via, p.Links[j].Ms, true, false));
            }
            else ends.Add((cy, "", null, false, false));
            y += RowH;
        }
        double guestY = -1;
        if (data.Guests > 0) { guestY = y + GuestH / 2; ends.Add((guestY, "", null, true, true)); y += GuestH; }
        double moreY = data.MoreCount > 0 ? y + MoreH / 2 : -1;

        // Начала линий — по правому краю экрана монитора, сверху вниз в том же порядке, что концы.
        double sTop = g.Cy - 52, sBottom = g.Cy + 8;
        double x0 = g.LineX0, x1 = g.PhoneX - 6;
        var labels = new List<(double Y, string Text, bool Online, string Via)>();
        for (int i = 0; i < ends.Count; i++)
        {
            var e = ends[i];
            double sy = ends.Count == 1 ? g.Cy - 22 : sTop + (sBottom - sTop) * i / (ends.Count - 1);
            Pen pen;
            if (e.Guest) pen = GV.P(GV.A(this, "LineStrong", 0.7), 1.2);
            else if (!e.Online) pen = Dots(lineStrong);
            else if (e.Via == "cable") pen = GV.P(good, 2, new[] { 3.0, 2.0 });
            else pen = GV.P(good, 2);
            double ex = e.Guest ? x1 + 6 : x1;
            var curve = Curve(new Point(x0, sy), new Point(ex, e.Y));
            dc.DrawGeometry(null, pen, curve);
            if (!e.Guest && (e.Online || phones.Count > 0))
                labels.Add((sy + (e.Y - sy) * Ease(LabelAt), e.Online ? LinkText(e.Via, e.Ms) : L.T("не на связи"), e.Online, e.Via));
        }
        // Подписи на линиях — в одной вертикали; раздвигаются, чтобы не легли друг на друга.
        double lx = x0 + (x1 - x0) * LabelAt;
        labels.Sort((a, b) => a.Y.CompareTo(b.Y));
        for (int i = 1; i < labels.Count; i++)
            if (labels[i].Y - labels[i - 1].Y < 24) labels[i] = labels[i] with { Y = labels[i - 1].Y + 24 };
        if (x1 - x0 > 120)
            foreach (var l in labels) LinkTag(dc, lx, l.Y, l.Text, l.Online ? "Good" : "Ink3", l.Online ? "GoodTint" : "Raised", l.Online ? "Good" : "Line");

        DrawPc(dc, g);
        if (phones.Count == 0) DrawEmpty(dc, g, rowsY[0]);
        for (int i = 0; i < phones.Count; i++) DrawPhone(dc, g, phones[i], rowsY[i]);
        if (guestY > 0) DrawGuests(dc, g, guestY);
        if (moreY > 0)
        {
            var t = GV.Text(this, L.F("ещё {0}", data.MoreCount) + " →", 12.5, GV.B(this, "Accent"), bold: true);
            double tx = g.PhoneX + IconW + TextGap;
            dc.DrawText(t, new Point(tx, moreY - t.Height / 2));
            var box = new Rect(tx - 4, moreY - 12, t.Width + 8, 24);
            hits.Add((box, "\u0001more"));
            if (hover == "\u0001more") dc.DrawLine(GV.P(GV.B(this, "Accent"), 1), new Point(tx, moreY + t.Height / 2 - 1), new Point(tx + t.Width, moreY + t.Height / 2 - 1));
        }
        if (g.QrX > 0) DrawQr(dc, g);
    }

    /// <summary>Где на линии подпись: ближе к телефонам, где линии уже разошлись по строкам.</summary>
    private const double LabelAt = 0.7;

    private static double Ease(double t) => 3 * t * t - 2 * t * t * t;

    private static Geometry Curve(Point a, Point b)
    {
        var s = new StreamGeometry();
        using (var c = s.Open())
        {
            double dx = (b.X - a.X) * 0.5;
            c.BeginFigure(a, false, false);
            c.BezierTo(new Point(a.X + dx, a.Y), new Point(b.X - dx, b.Y), b, true, true);
        }
        s.Freeze();
        return s;
    }

    private static Pen Dots(Brush b)
    {
        var p = new Pen(b, 1.6) { DashStyle = new DashStyle(new[] { 0.0, 2.6 }, 0), DashCap = PenLineCap.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }

    /// <summary>«Wi-Fi · 12 мс», «кабель · 3 мс»; без замера — только канал.</summary>
    internal static string LinkText(string via, int? ms)
    {
        string ch = via == "cable" ? L.T("кабель") : "Wi-Fi";
        return ms is int v ? ch + " · " + L.F("{0:0} мс", v) : ch;
    }

    private void LinkTag(DrawingContext dc, double cx, double cy, string text, string ink, string fill, string stroke)
    {
        var t = GV.Text(this, text, 11.5, GV.B(this, ink));
        double w = t.Width + 18, h = 20, r = GV.Corner(this, 10);
        var box = new Rect(Math.Round(cx - w / 2) + 0.5, Math.Round(cy - h / 2) + 0.5, Math.Round(w), h);
        dc.DrawRoundedRectangle(GV.B(this, fill), GV.P(GV.B(this, stroke), 1), box, r, r);
        dc.DrawText(t, new Point(box.X + (box.Width - t.Width) / 2, box.Y + (h - t.Height) / 2));
    }

    private void DrawGrid(DrawingContext dc, double w, double h)
    {
        const double step = 16;
        var minor = GV.P(GV.B(this, "GridMinor"), 1);
        var major = GV.P(GV.B(this, "GridMajor"), 1);
        int i = 0;
        for (double x = step; x < w; x += step) { i++; if (i % 5 != 0) dc.DrawLine(minor, new Point(Math.Round(x) + 0.5, 0), new Point(Math.Round(x) + 0.5, h)); }
        i = 0;
        for (double y = step; y < h; y += step) { i++; if (i % 5 != 0) dc.DrawLine(minor, new Point(0, Math.Round(y) + 0.5), new Point(w, Math.Round(y) + 0.5)); }
        for (double x = step * 5; x < w; x += step * 5) dc.DrawLine(major, new Point(Math.Round(x) + 0.5, 0), new Point(Math.Round(x) + 0.5, h));
        for (double y = step * 5; y < h; y += step * 5) dc.DrawLine(major, new Point(0, Math.Round(y) + 0.5), new Point(w, Math.Round(y) + 0.5));
    }

    /// <summary>Этот компьютер: монитор (на экране FPS идущей игры), подставка, подпись и адрес.</summary>
    private void DrawPc(DrawingContext dc, Geo g)
    {
        double cx = g.PcX, cy = g.Cy;
        var ink = GV.B(this, "Ink1");
        var frame = GV.P(GV.B(this, "LineStrong"), 2);
        var outer = new Rect(cx - 64, cy - 62, 128, 84);
        double r = GV.Corner(this, 6);
        dc.DrawRoundedRectangle(GV.B(this, "Raised"), frame, outer, r, r);
        var screen = new Rect(outer.X + 7, outer.Y + 7, outer.Width - 14, outer.Height - 14);
        dc.DrawRectangle(GV.B(this, "Base"), null, screen);
        if (!string.IsNullOrEmpty(data.PcFps))
        {
            var big = GV.Text(this, data.PcFps, 26, ink, "Din", bold: true);
            var cap = GV.Text(this, "FPS", 10.5, GV.B(this, "Ink3"), "Din");
            double top = screen.Y + (screen.Height - big.Height - cap.Height + 4) / 2;
            dc.DrawText(big, new Point(cx - big.Width / 2, top));
            dc.DrawText(cap, new Point(cx - cap.Width / 2, top + big.Height - 4));
        }
        else
        {
            // Игры нет — на экране строки окна программы.
            var track = GV.B(this, "Track");
            dc.DrawRectangle(track, null, new Rect(screen.X + 10, screen.Y + 12, 50, 7));
            dc.DrawRectangle(track, null, new Rect(screen.X + 10, screen.Y + 26, screen.Width - 20, 5));
            dc.DrawRectangle(track, null, new Rect(screen.X + 10, screen.Y + 36, screen.Width - 44, 5));
            dc.DrawRectangle(GV.B(this, "Accent"), null, new Rect(screen.X + 10, screen.Y + 50, 18, 5));
        }
        // подставка
        var stand = new StreamGeometry();
        using (var c = stand.Open())
        {
            c.BeginFigure(new Point(cx - 9, outer.Bottom), false, false);
            c.LineTo(new Point(cx - 14, outer.Bottom + 14), true, true);
            c.LineTo(new Point(cx + 14, outer.Bottom + 14), true, true);
            c.LineTo(new Point(cx + 9, outer.Bottom), true, true);
        }
        stand.Freeze();
        dc.DrawGeometry(null, frame, stand);
        dc.DrawLine(frame, new Point(cx - 28, outer.Bottom + 14), new Point(cx + 28, outer.Bottom + 14));

        var name = GV.Text(this, L.T("этот компьютер"), 13, ink, bold: true);
        name.MaxTextWidth = 200; name.MaxLineCount = 1; name.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(name, new Point(cx - name.Width / 2, outer.Bottom + 22));
        if (!string.IsNullOrEmpty(data.PcAddress))
        {
            var addr = GV.Text(this, data.PcAddress, 12, GV.B(this, "Ink3"), "Din");
            dc.DrawText(addr, new Point(cx - addr.Width / 2, outer.Bottom + 22 + name.Height + 1));
        }
    }

    private FormattedText Line(string s, double size, Brush b, double width, bool bold = false, string font = "TextFont")
    {
        var t = GV.Text(this, s, size, b, font, bold);
        t.MaxTextWidth = Math.Max(20, width); t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    /// <summary>Значок телефона: на связи — рамка тушью, плитки на экране и зелёная точка; не на связи — пунктирная рамка.</summary>
    private void PhoneIcon(DrawingContext dc, double x, double cy, bool online, bool hovered)
    {
        var box = new Rect(x + 0.5, Math.Round(cy - IconH / 2) + 0.5, IconW, IconH);
        double r = 5;
        if (online)
        {
            dc.DrawRoundedRectangle(GV.B(this, "Raised"), GV.P(GV.B(this, hovered ? "Accent" : "Ink1"), 1.5), box, r, r);
            var track = GV.B(this, "Track");
            double tw = (IconW - 12) / 2;
            for (int row = 0; row < 3; row++)
                for (int col = 0; col < 2; col++)
                    dc.DrawRectangle(row == 1 && col == 0 ? GV.B(this, "Accent") : track, null, new Rect(box.X + 4 + col * (tw + 3), box.Y + 6 + row * 11, tw, 8));
            dc.DrawLine(GV.P(GV.B(this, "LineStrong"), 1.5), new Point(box.X + 11, box.Bottom - 5), new Point(box.Right - 11, box.Bottom - 5));
            dc.DrawEllipse(GV.B(this, "Good"), GV.P(GV.B(this, "Raised"), 1.5), new Point(box.Right, box.Bottom), 4.5, 4.5);
        }
        else
        {
            var pen = GV.P(GV.B(this, hovered ? "Accent" : "LineStrong"), 1.5, new[] { 2.0, 2.0 });
            dc.DrawRoundedRectangle(null, pen, box, r, r);
        }
    }

    private void DrawPhone(DrawingContext dc, Geo g, SchemePhone p, double cy)
    {
        bool hov = hover == p.Id;
        double tx = g.PhoneX + IconW + TextGap;
        var nodeBox = new Rect(g.PhoneX - 8, cy - IconH / 2 - 6, IconW + TextGap + g.TextW + 16, IconH + 12);
        hits.Add((nodeBox, p.Id));
        if (hov) { double r = GV.Corner(this, 6); dc.DrawRoundedRectangle(GV.A(this, "Track", 0.85), null, nodeBox, r, r); }
        PhoneIcon(dc, g.PhoneX, cy, p.Online, hov);

        var name = Line(p.Name, 14, GV.B(this, p.Online ? "Ink1" : "Ink2"), g.TextW, bold: true);
        double top = cy - IconH / 2 - 1;
        dc.DrawText(name, new Point(tx, top));
        var subT = Line(p.Online ? p.Channel : p.LastSeen, 12, GV.B(this, "Ink3"), g.TextW);
        dc.DrawText(subT, new Point(tx, top + 20));
        if (p.Rights.Count == 0)
        {
            var none = Line(L.T("только смотрит"), 11.5, GV.B(this, "Ink3"), g.TextW);
            dc.DrawText(none, new Point(tx, top + 38));
        }
        else Chips(dc, tx, top + 38, g.TextW, p.Rights, p.Online);
    }

    /// <summary>Права метками в одну строку: что не влезло — «+N».</summary>
    private void Chips(DrawingContext dc, double x, double y, double width, IReadOnlyList<(string Right, bool On)> rights, bool online)
    {
        double cx = x, h = 17, r = GV.Corner(this, 3);
        for (int i = 0; i < rights.Count; i++)
        {
            var (right, on) = rights[i];
            string ink = !online ? "Ink3" : on ? "Good" : "Warn";
            var t = GV.Text(this, right, 11, GV.B(this, ink));
            double w = Math.Ceiling(t.Width) + 12;
            var rest = GV.Text(this, "+" + (rights.Count - i), 11, GV.B(this, "Ink3"));
            double restW = Math.Ceiling(rest.Width) + 12;
            bool last = i == rights.Count - 1;
            if (cx + w > x + width || (!last && cx + w + 4 + restW > x + width))
            {
                Chip(dc, cx, y, restW, h, r, rest, "Ink3", null, "Line");
                return;
            }
            Chip(dc, cx, y, w, h, r, t, ink, !online ? null : on ? "GoodTint" : "WarnTint", !online ? "Line" : on ? "Good" : "Warn");
            cx += w + 4;
        }
    }

    private void Chip(DrawingContext dc, double x, double y, double w, double h, double r, FormattedText t, string ink, string fill, string stroke)
    {
        var box = new Rect(Math.Round(x) + 0.5, Math.Round(y) + 0.5, w, h);
        dc.DrawRoundedRectangle(fill == null ? null : GV.A(this, fill, 0.9), GV.P(GV.A(this, stroke, 0.75), 1), box, r, r);
        dc.DrawText(t, new Point(box.X + (w - t.Width) / 2, box.Y + (h - t.Height) / 2));
    }

    private void DrawEmpty(DrawingContext dc, Geo g, double cy)
    {
        PhoneIcon(dc, g.PhoneX, cy, false, false);
        double tx = g.PhoneX + IconW + TextGap;
        var name = Line(L.T("Телефонов пока нет"), 14, GV.B(this, "Ink2"), g.TextW, bold: true);
        dc.DrawText(name, new Point(tx, cy - 20));
        var sub = Line(g.QrX > 0 && qr != null ? L.T("наведите камеру на код справа") : L.T("подключение — во вкладке «Подключение»"), 12, GV.B(this, "Ink3"), g.TextW);
        dc.DrawText(sub, new Point(tx, cy + 1));
    }

    private void DrawGuests(DrawingContext dc, Geo g, double cy)
    {
        var faint = GV.B(this, "Ink4");
        var c = new Point(g.PhoneX + IconW / 2, cy);
        dc.DrawEllipse(null, GV.P(faint, 1.3, new[] { 2.0, 2.0 }), c, 12, 12);
        dc.DrawEllipse(null, GV.P(faint, 1.3), new Point(c.X, c.Y - 3), 3.5, 3.5);
        dc.DrawLine(GV.P(faint, 1.3), new Point(c.X - 6, c.Y + 7), new Point(c.X + 6, c.Y + 7));
        double tx = g.PhoneX + IconW + TextGap;
        var name = Line(L.F("гости: {0}", data.Guests), 13, GV.B(this, "Ink3"), g.TextW, bold: true);
        dc.DrawText(name, new Point(tx, cy - 18));
        var sub = Line(L.T("видят только показатели"), 11.5, faint, g.TextW);
        dc.DrawText(sub, new Point(tx, cy + 1));
    }

    /// <summary>QR-код «новый телефон»: модуль — целое число точек (код не размывается), всегда чёрное на белом.</summary>
    private void DrawQr(DrawingContext dc, Geo g)
    {
        const double target = 112;
        double cx = g.QrX, cy = g.Cy - 18;
        double side;
        Rect box;
        if (qr != null)
        {
            int n = qr.GetLength(0);
            const int quiet = 3;
            double m = Math.Max(2, Math.Floor(target / (n + 2 * quiet)));
            side = m * (n + 2 * quiet);
            box = new Rect(Math.Round(cx - side / 2), Math.Round(cy - side / 2), side, side);
            dc.DrawRectangle(QrPaper, null, box);
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        if (!qr[y, x]) continue;
                        int from = x;
                        while (x + 1 < n && qr[y, x + 1]) x++;
                        double X = box.X + (from + quiet) * m, Y = box.Y + (y + quiet) * m, W = (x - from + 1) * m;
                        ctx.BeginFigure(new Point(X, Y), true, true);
                        ctx.LineTo(new Point(X + W, Y), false, false); ctx.LineTo(new Point(X + W, Y + m), false, false); ctx.LineTo(new Point(X, Y + m), false, false);
                    }
            geo.Freeze();
            dc.PushGuidelineSet(new GuidelineSet(new[] { box.X }, new[] { box.Y }));
            dc.DrawGeometry(QrInk, null, geo);
            dc.Pop();
            dc.DrawRectangle(null, GV.P(GV.B(this, "Line"), 1), new Rect(box.X - 0.5, box.Y - 0.5, side + 1, side + 1));
        }
        else
        {
            side = 92;
            box = new Rect(Math.Round(cx - side / 2) + 0.5, Math.Round(cy - side / 2) + 0.5, side, side);
            dc.DrawRectangle(null, GV.P(GV.B(this, "LineStrong"), 1.3, new[] { 3.0, 2.5 }), box);
            var plus = GV.P(GV.B(this, "Ink3"), 1.6);
            dc.DrawLine(plus, new Point(cx - 10, cy), new Point(cx + 10, cy));
            dc.DrawLine(plus, new Point(cx, cy - 10), new Point(cx, cy + 10));
        }
        bool hov = hover == "\u0001add";
        var t1 = Line(L.T("новый телефон"), 12.5, GV.B(this, hov ? "Accent" : "Ink1"), QrCol, bold: true);
        var t2 = Line(qr != null ? L.T("камерой на код") : AddHint ?? L.T("вкладка «Подключение»"), 11.5, GV.B(this, "Ink3"), QrCol);
        double ty = box.Bottom + 8;
        dc.DrawText(t1, new Point(cx - t1.Width / 2, ty));
        dc.DrawText(t2, new Point(cx - t2.Width / 2, ty + t1.Height));
        hits.Add((new Rect(cx - QrCol / 2, box.Y - 4, QrCol, box.Height + 12 + t1.Height + t2.Height), "\u0001add"));
    }

    // ───── Мышь ─────
    private string HitAt(Point p)
    {
        foreach (var (box, id) in hits) if (box.Contains(p)) return id;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string h = HitAt(e.GetPosition(this));
        Cursor = h != null ? Cursors.Hand : null;
        if (h != hover) { hover = h; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (hover != null) { hover = null; InvalidateVisual(); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        string h = HitAt(e.GetPosition(this));
        if (h == null) return;
        e.Handled = true;
        if (h == "\u0001more") MoreClicked?.Invoke();
        else if (h == "\u0001add") AddClicked?.Invoke();
        else PhoneClicked?.Invoke(h);
    }

    // Пустые места схемы тоже ловят мышь (наведение на телефон считается по прямоугольникам выше).
    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);
}

/// <summary>Картинка телефона для карточки «Включить телефон в домашней сети»: корпус и плитки раскладки, цвета темы.</summary>
public sealed class PhoneSketch : FrameworkElement
{
    public PhoneSketch() { Width = 112; Height = 196; SnapsToDevicePixels = true; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = 16;
        var body = new Rect(1, 1, w - 2, h - 2);
        dc.DrawRoundedRectangle(GV.B(this, "Raised"), GV.P(GV.B(this, "Ink1"), 2), body, r, r);
        var screen = new Rect(body.X + 9, body.Y + 18, body.Width - 18, body.Height - 34);
        dc.DrawRoundedRectangle(GV.B(this, "Base"), null, screen, 4, 4);
        dc.DrawLine(GV.P(GV.B(this, "LineStrong"), 2), new Point(w / 2 - 12, body.Y + 9), new Point(w / 2 + 12, body.Y + 9));
        // плитки: крупная сверху (показатели игры), под ней 2×3, одна — акцентом
        var track = GV.B(this, "Track");
        double gx = screen.X + 7, gy = screen.Y + 7, gw = screen.Width - 14;
        dc.DrawRectangle(track, null, new Rect(gx, gy, gw, 38));
        var big = GV.Text(this, "144", 20, GV.B(this, "Ink1"), "Din", bold: true);
        dc.DrawText(big, new Point(gx + 7, gy + (38 - big.Height) / 2));
        double tw = (gw - 6) / 2, th = 26;
        for (int row = 0; row < 3; row++)
            for (int col = 0; col < 2; col++)
            {
                var b = row == 0 && col == 1 ? GV.B(this, "Accent") : row == 2 && col == 0 ? GV.B(this, "GoodTint") : track;
                dc.DrawRectangle(b, null, new Rect(gx + col * (tw + 6), gy + 46 + row * (th + 6), tw, th));
            }
    }
}
