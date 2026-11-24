using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PulsePC.Styles;

/// <summary>
/// Геймпад раздела «Сессии» в выбранном стиле (pad-&lt;стиль&gt;.svg, 320×200). Анимация — как у сцен «Обзора»:
/// только пока его видно, окно впереди и фоновая анимация не выключена (Motion.Ambient).
/// </summary>
public sealed class StyledPadView : Viewbox
{
    private SvgScene scene;

    public StyledPadView()
    {
        Stretch = Stretch.Uniform;
        Loaded += (_, _) => { Motion.Changed -= Update; Motion.Changed += Update; Update(); };
        Unloaded += (_, _) => { Motion.Changed -= Update; scene?.SetRunning(false); };
        IsVisibleChanged += (_, _) => Update();
        SizeChanged += (_, _) => Update();
    }

    /// <summary>Загрузить геймпад стиля; false — у стиля его нет (остаётся чертёжный).</summary>
    public bool Show(StyleInfo style, bool dark)
    {
        string svg = style == null ? null : StyleCatalog.PadSvg(style.Id);
        if (svg == null) return false;
        scene = SvgScene.Load(svg, StyleCatalog.SceneVars(style, dark));
        var holder = new Canvas { Width = 320, Height = 200, ClipToBounds = false };
        holder.Children.Add(scene.Root);
        Child = holder;
        Update();
        return true;
    }

    private void Update()
    {
        if (scene == null) return;
        double dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        if (ActualHeight > 1) scene.SetCacheScale(ActualHeight / 200 * dpi);
        scene.SetRunning(IsVisible && IsLoaded && Motion.Ambient, Motion.AmbientFps);
    }
}
