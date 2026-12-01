using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>Только для служебного рендера (--render-panel CapsulePreview): язычок во всех состояниях и раскрытая карточка. В меню не входит.</summary>
public sealed class CapsulePreview : UserControl, ISystemPanel
{
    public void Attach(PanelHost host)
    {
        var w = new CapsuleWindow(host);
        var root = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x40, 0x48)) };
        foreach (var (name, view, mini) in w.Samples())
        {
            var row = new Grid { Height = 64 };
            var label = Bits.Caption(name); label.Margin = new Thickness(16, 8, 0, 0); label.Foreground = Brushes.White;
            row.Children.Add(label);
            row.Children.Add(w.TabLike(view, mini));
            root.Children.Add(row);
        }
        root.Children.Add(CapsuleCard.Build(host, w));
        root.Children.Add(new Border { Height = 30 });
        Content = root;
    }

    public void Shown() { }
}
