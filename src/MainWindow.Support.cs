using System.Windows;
using System.Windows.Controls;
using PulsePC.Services;

namespace PulsePC;

public partial class MainWindow
{
    /// <summary>Полоса поддержки: тексты (переводятся), узкое окно — только первое предложение.</summary>
    private void SupportBanner_Loaded(object sender, RoutedEventArgs e)
    {
        SupportBold.Text = L.T(Support.Bold) + " ";
        SupportRest.Text = L.T(Support.Rest);
        BtnSupport.Content = L.T(Support.Button);
        FitSupportText();
    }

    private void SupportText_SizeChanged(object sender, SizeChangedEventArgs e) => FitSupportText();

    private void FitSupportText()
    {
        if (SupportText == null || SupportText.ActualWidth <= 0) return;
        double room = SupportText.ActualWidth;
        // Меряем полный текст без обрезки: не влезает — оставляем только первое предложение.
        string rest = L.T(Support.Rest);
        var probe = new TextBlock { FontSize = SupportText.FontSize, FontFamily = SupportText.FontFamily, TextWrapping = TextWrapping.NoWrap };
        probe.Inlines.Add(new System.Windows.Documents.Run(L.T(Support.Bold) + " ") { FontWeight = FontWeights.SemiBold });
        probe.Inlines.Add(new System.Windows.Documents.Run(rest));
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SupportRest.Text = probe.DesiredSize.Width <= room ? rest : "";
    }

    private void BtnSupport_Click(object sender, RoutedEventArgs e)
    {
        try { GameLibrary.OpenAsUser(Support.BoostyUrl); } catch { }
    }
}
