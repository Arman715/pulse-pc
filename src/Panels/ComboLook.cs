using System.Windows;
using System.Windows.Markup;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Вид выпадающего списка, как в «Оверлее» и «Звуке» (там он задан в разметке раздела), для разделов, собранных в коде.
/// Подключается к ресурсам программы один раз.
/// </summary>
internal static class ComboLook
{
    private static bool added;

    public static void Ensure()
    {
        if (added || Application.Current == null) return;
        added = true;
        try { Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Xaml)); }
        catch (Exception ex) { Log.Error("вид выпадающего списка", ex); }
    }

    private const string Xaml = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
        <Style x:Key="KeyItem" TargetType="ComboBoxItem">
            <Setter Property="Foreground" Value="{DynamicResource Ink1}"/>
            <Setter Property="FontFamily" Value="{DynamicResource TextFont}"/>
            <Setter Property="FontSize" Value="13.5"/>
            <Setter Property="FontWeight" Value="Normal"/>
            <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="ComboBoxItem">
                        <Border x:Name="b" Background="Transparent" Padding="10,5">
                            <ContentPresenter/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsHighlighted" Value="True">
                                <Setter TargetName="b" Property="Background" Value="{DynamicResource Track}"/>
                            </Trigger>
                            <Trigger Property="IsSelected" Value="True">
                                <Setter Property="FontWeight" Value="SemiBold"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        <Style x:Key="KeyList" TargetType="ComboBox">
            <Setter Property="Foreground" Value="{DynamicResource Ink1}"/>
            <Setter Property="FontFamily" Value="{DynamicResource TextFont}"/>
            <Setter Property="FontSize" Value="13.5"/>
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="Height" Value="30"/>
            <Setter Property="Width" Value="104"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="MaxDropDownHeight" Value="264"/>
            <Setter Property="SnapsToDevicePixels" Value="True"/>
            <Setter Property="FocusVisualStyle" Value="{DynamicResource FocusDash}"/>
            <Setter Property="ItemContainerStyle" Value="{DynamicResource KeyItem}"/>
            <Setter Property="ScrollViewer.HorizontalScrollBarVisibility" Value="Disabled"/>
            <Setter Property="ScrollViewer.VerticalScrollBarVisibility" Value="Auto"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="ComboBox">
                        <Grid>
                            <ToggleButton Focusable="False" ClickMode="Press"
                                          IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
                                <ToggleButton.Template>
                                    <ControlTemplate TargetType="ToggleButton">
                                        <Grid Background="Transparent">
                                            <Border x:Name="hover" Background="{DynamicResource Track}" Opacity="0"/>
                                            <Rectangle x:Name="frame" Stroke="{DynamicResource Ink1}" StrokeThickness="1"/>
                                            <Path x:Name="arrow" Data="M 0,0 L 4,4 L 8,0" Stroke="{DynamicResource Ink1}" StrokeThickness="1.25"
                                                  HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,1,10,0"/>
                                        </Grid>
                                        <ControlTemplate.Triggers>
                                            <Trigger Property="IsMouseOver" Value="True">
                                                <Setter TargetName="hover" Property="Opacity" Value="1"/>
                                            </Trigger>
                                            <Trigger Property="IsEnabled" Value="False">
                                                <Setter TargetName="frame" Property="Stroke" Value="{DynamicResource Ink4}"/>
                                                <Setter TargetName="frame" Property="StrokeDashArray" Value="2 2"/>
                                                <Setter TargetName="arrow" Property="Stroke" Value="{DynamicResource Ink4}"/>
                                            </Trigger>
                                        </ControlTemplate.Triggers>
                                    </ControlTemplate>
                                </ToggleButton.Template>
                            </ToggleButton>
                            <ContentPresenter Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"
                                              ContentStringFormat="{TemplateBinding SelectionBoxItemStringFormat}"
                                              ContentTemplateSelector="{TemplateBinding ItemTemplateSelector}"
                                              IsHitTestVisible="False" VerticalAlignment="Center" Margin="10,0,26,1"/>
                            <Popup x:Name="PART_Popup" IsOpen="{TemplateBinding IsDropDownOpen}" Placement="Bottom" VerticalOffset="-1"
                                   AllowsTransparency="False" Focusable="False" PopupAnimation="None">
                                <Border Background="{DynamicResource Raised}" BorderBrush="{DynamicResource Ink1}" BorderThickness="1"
                                        MinWidth="{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}"
                                        MaxHeight="{TemplateBinding MaxDropDownHeight}">
                                    <ScrollViewer CanContentScroll="True">
                                        <ItemsPresenter KeyboardNavigation.DirectionalNavigation="Contained"/>
                                    </ScrollViewer>
                                </Border>
                            </Popup>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsEnabled" Value="False">
                                <Setter Property="Foreground" Value="{DynamicResource Ink4}"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
</ResourceDictionary>
""";
}
