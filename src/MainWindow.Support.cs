using System.Windows;
using System.Windows.Controls;
using PulsePC.Services;

namespace PulsePC;

public partial class MainWindow
{
    private bool supportBuilt;

    /// <summary>Полоса поддержки: тексты (переводятся), узкое окно — только первое предложение.</summary>
    private void SupportBanner_Loaded(object sender, RoutedEventArgs e)
    {
        SupportBold.Text = L.T(Support.Bold) + " ";
        SupportRest.Text = L.T(Support.Rest);
        BtnSupport.Content = L.T(Support.Button);
        if (!supportBuilt)
        {
            supportBuilt = true;
            BuildSupportControls();
        }
        FitSupportText();
        if (supportBeat == null)
        {
            supportBeat = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            supportBeat.Tick += (_, _) => SupportHeartBeat();
            supportBeat.Start();
        }
    }

    /// <summary>
    /// Полоса тоньше прежней (п. 8). Закрыть её нельзя: по решению владельца (07.12.2026) она видна всегда.
    /// </summary>
    private void BuildSupportControls()
    {
        // Тоньше прежнего (48 → 38): поддержка видна, но не занимает низ окна.
        SupportBanner.Height = 38;
        BtnSupport.Height = 28;
        BtnSupport.Padding = new Thickness(14, 0, 14, 0);
        SupportHeart.Width = SupportHeart.Height = 18;
        SupportBanner.Visibility = Visibility.Visible;
    }

    private System.Windows.Threading.DispatcherTimer supportBeat;

    /// <summary>Раз в минуту сердце один раз «бьётся» (1 → 1,15 → 1, 600 мс) — только при включённой анимации и видимой полосе.</summary>
    private void SupportHeartBeat()
    {
        if (!IsVisible || WindowState == WindowState.Minimized || !Motion.On || !Motion.Ambient || SupportBanner.Visibility != Visibility.Visible) return;
        var a = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(1.15, TimeSpan.FromMilliseconds(300), Motion.InOut));
        a.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(1, TimeSpan.FromMilliseconds(600), Motion.InOut));
        SupportHeartScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, a);
        SupportHeartScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, a);
    }

    private void SupportText_SizeChanged(object sender, SizeChangedEventArgs e) => FitSupportText();

    private void FitSupportText()
    {
        if (SupportText == null || SupportText.ActualWidth <= 0) return;
        double room = SupportText.ActualWidth;
        // Меряем полный текст без обрезки: не влезает — оставляем только первое предложение.
        string rest = L.T(Support.Rest);
        var probe = new TextBlock { FontSize = SupportText.FontSize, FontFamily = SupportText.FontFamily, TextWrapping = TextWrapping.NoWrap };
        probe.Inlines.Add(new System.Windows.Documents.Run(L.T(Support.Bold) + " ") { FontWeight = FontWeights.SemiBold, FontSize = 14.5 });
        probe.Inlines.Add(new System.Windows.Documents.Run(rest));
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SupportRest.Text = probe.DesiredSize.Width <= room ? rest : "";
    }

    private void BtnSupport_Click(object sender, RoutedEventArgs e)
    {
        try { GameLibrary.OpenAsUser(Support.BoostyUrl); } catch { }
    }
}
