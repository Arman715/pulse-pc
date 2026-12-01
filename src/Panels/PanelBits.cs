using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>Детали разделов, собираемых в коде (1.6: «Сценарии», «Время в программах», «Модули программы»): те же стили, что в XAML.</summary>
internal static class Bits
{
    public static TextBlock Verdict(string text) => Styled(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 720, Margin = new Thickness(0, 0, 16, 6), VerticalAlignment = VerticalAlignment.Center }, "Verdict");

    public static TextBlock Sub(string text) => Styled(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, "PkSub");

    public static TextBlock Body(string text, double size = 0) { var t = Styled(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, "Body"); if (size > 0) t.FontSize = size; return t; }

    public static TextBlock Caption(string text) => Styled(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, "Caption");

    public static SectionHead Head(string title, string note = null) => new() { Title = title, Note = note ?? "" };

    public static CheckBox Toggle(string name, bool on)
    {
        // Стиль рисует «включено» по событию Checked: сначала выключенный, потом включаем — иначе включённый выглядит выключенным.
        var c = new CheckBox { IsChecked = false, VerticalAlignment = VerticalAlignment.Top };
        c.SetResourceReference(FrameworkElement.StyleProperty, "Toggle");
        if (on) c.Dispatcher.BeginInvoke(() => c.IsChecked = true, System.Windows.Threading.DispatcherPriority.Loaded);
        System.Windows.Automation.AutomationProperties.SetName(c, name);
        return c;
    }

    public static SetCard Card(string icon, string title, string text, object right = null, object more = null)
    {
        var c = new SetCard { Icon = icon, Title = title, Text = text, Margin = new Thickness(0, 0, 0, 10) };
        if (right != null) c.Right = right;
        if (more != null) c.More = more;
        return c;
    }

    public static Button Button(string text, bool primary = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 10, 0), HorizontalAlignment = HorizontalAlignment.Left };
        b.SetResourceReference(FrameworkElement.StyleProperty, primary ? "Primary" : "Outline");
        return b;
    }

    /// <summary>Переключатель из нескольких вариантов (как «Тише / Сбалансированно / Прохладнее» в «Вентиляторах»).</summary>
    public static (Border Box, RadioButton[] Items) Seg(string group, params string[] options)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var items = options.Select(o => { var r = new RadioButton { Content = o, GroupName = group }; r.SetResourceReference(FrameworkElement.StyleProperty, "PkSeg"); row.Children.Add(r); return r; }).ToArray();
        var box = new Border { Child = row, HorizontalAlignment = HorizontalAlignment.Left };
        box.SetResourceReference(FrameworkElement.StyleProperty, "PkSegBox");
        return (box, items);
    }

    public static ComboBox Combo(double width, string name)
    {
        ComboLook.Ensure();
        var c = new ComboBox { Width = width, VerticalContentAlignment = VerticalAlignment.Center };
        c.SetResourceReference(FrameworkElement.StyleProperty, "KeyList");
        c.Width = width;
        System.Windows.Automation.AutomationProperties.SetName(c, name);
        return c;
    }

    public static Border CardBox(UIElement child, Thickness? pad = null)
    {
        var b = new Border { Child = child, Padding = pad ?? new Thickness(20, 16, 20, 16) };
        b.SetResourceReference(FrameworkElement.StyleProperty, "PkCard");
        return b;
    }

    private static T Styled<T>(T e, string style) where T : FrameworkElement { e.SetResourceReference(FrameworkElement.StyleProperty, style); return e; }
}
