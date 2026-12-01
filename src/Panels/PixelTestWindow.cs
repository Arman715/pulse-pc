using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Битые пиксели (1.6, просьба 29.11.2026). Окно во весь экран того монитора, где программа:
/// проверка — заливка чёрным, белым, красным, зелёным, синим (стрелки, пробел или щелчок — следующий цвет);
/// «расшевелить» — квадрат 64×64, меняющий цвета каждый кадр, его можно перетащить мышью на застрявшую точку.
/// Только рисует на экране: в монитор и драйвер ничего не пишется. Esc — выход.
/// </summary>
public sealed class PixelTestWindow : Window
{
    private static readonly (Color Color, string Name)[] Fills =
    {
        (Colors.Black, "Чёрный"), (Colors.White, "Белый"), (Color.FromRgb(255, 0, 0), "Красный"),
        (Color.FromRgb(0, 255, 0), "Зелёный"), (Color.FromRgb(0, 0, 255), "Синий"),
    };
    private static readonly Color[] Flash = { Color.FromRgb(255, 0, 0), Color.FromRgb(0, 255, 0), Color.FromRgb(0, 0, 255), Colors.White, Colors.Black };

    private readonly bool fixer;
    private readonly Canvas canvas = new();
    private readonly Border hint = new() { Background = new SolidColorBrush(Color.FromArgb(200, 20, 20, 20)), Padding = new Thickness(12, 7, 12, 7) };
    private readonly TextBlock hintText = new() { Foreground = Brushes.WhiteSmoke, FontSize = 14 };
    private readonly System.Windows.Shapes.Rectangle square = new() { Width = 64, Height = 64, Cursor = Cursors.SizeAll };
    private readonly SolidColorBrush squareFill = new(Colors.Red);
    private readonly DispatcherTimer hideHint = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DateTime started = DateTime.Now;
    private int fill, frame;
    private Point? drag;

    public static void Show(Window owner, bool fixer)
    {
        var w = new PixelTestWindow(fixer);
        // На тот монитор, где окно программы: окно ставится туда и разворачивается.
        if (owner != null) { w.Left = owner.Left + 40; w.Top = owner.Top + 40; }
        w.Show();
        w.WindowState = WindowState.Maximized;
        w.Activate();
    }

    private PixelTestWindow(bool fixer)
    {
        this.fixer = fixer;
        Title = L.T("Проверка экрана");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        Cursor = fixer ? Cursors.Arrow : Cursors.None;
        Background = new SolidColorBrush(fixer ? Color.FromRgb(16, 16, 16) : Fills[0].Color);
        hint.Child = hintText;
        canvas.Children.Add(hint);
        Content = canvas;
        hideHint.Tick += (_, _) => { hideHint.Stop(); hint.Visibility = Visibility.Collapsed; };
        KeyDown += OnKey;
        Loaded += (_, _) => Place();
        SizeChanged += (_, _) => Place();
        if (fixer)
        {
            square.Fill = squareFill;
            canvas.Children.Add(square);
            square.MouseLeftButtonDown += (_, e) => { drag = e.GetPosition(square); square.CaptureMouse(); };
            square.MouseMove += (_, e) => { if (drag is Point d) { var p = e.GetPosition(canvas); Canvas.SetLeft(square, p.X - d.X); Canvas.SetTop(square, p.Y - d.Y); } };
            square.MouseLeftButtonUp += (_, _) => { drag = null; square.ReleaseMouseCapture(); };
            CompositionTarget.Rendering += Blink;
            clock.Tick += (_, _) => UpdateHint(false);
            clock.Start();
        }
        else MouseLeftButtonDown += (_, _) => Next(1);
        Closed += (_, _) => { CompositionTarget.Rendering -= Blink; clock.Stop(); hideHint.Stop(); };
        UpdateHint(true);
    }

    private void Place()
    {
        Canvas.SetLeft(hint, 24);
        Canvas.SetTop(hint, Math.Max(0, ActualHeight - 64));
        if (fixer && double.IsNaN(Canvas.GetLeft(square)))
        {
            Canvas.SetLeft(square, (ActualWidth - square.Width) / 2);
            Canvas.SetTop(square, (ActualHeight - square.Height) / 2);
        }
    }

    private void Blink(object sender, EventArgs e) => squareFill.Color = Flash[frame++ % Flash.Length];

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); return; }
        if (fixer) { UpdateHint(true); return; }
        if (e.Key is Key.Right or Key.Down or Key.Space or Key.Enter) Next(1);
        else if (e.Key is Key.Left or Key.Up) Next(-1);
        else UpdateHint(true);
    }

    private void Next(int step)
    {
        fill = (fill + step + Fills.Length) % Fills.Length;
        Background = new SolidColorBrush(Fills[fill].Color);
        UpdateHint(true);
    }

    /// <summary>Подпись внизу; show — показать снова (и спрятать через 3 с).</summary>
    private void UpdateHint(bool show)
    {
        var t = DateTime.Now - started;
        hintText.Text = fixer
            ? L.F("Тащите квадрат мышью на застрявшую точку · идёт {0}:{1:00} · Esc — остановить", (int)t.TotalMinutes, t.Seconds)
            : L.F("{0} · {1} из {2} · ← → — цвет · Esc — выход", L.T(Fills[fill].Name), fill + 1, Fills.Length);
        if (!show) return;
        hint.Visibility = Visibility.Visible;
        hideHint.Stop();
        hideHint.Start();
    }
}
