using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using Metrics = Qisland.Core.DesignMetrics.Switch;

namespace Qisland.App.Design;

/// <summary>托盘整行和独立开关共用的轨道与滑块，交互由外层 ToggleButton 负责。</summary>
internal sealed class SwitchFace : Grid
{
    private static readonly DependencyProperty OnProperty = State("On");
    private static readonly DependencyProperty OverProperty = State("Over");
    private static readonly DependencyProperty PressedProperty = State("Pressed");

    private readonly Border _track = new() { CornerRadius = new CornerRadius(Metrics.Height / 2) };
    private readonly Ellipse _knob = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TranslateTransform _slide = new();

    public SwitchFace()
    {
        Width = Metrics.Width;
        Height = Metrics.Height;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        Children.Add(_track);
        // 轨道描边和滑块分别布局，开关切换描边时滑块中心不会跳一像素。
        var host = new Grid { Width = Metrics.Height, HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = _slide };
        host.Children.Add(_knob);
        Children.Add(host);
        Bind(OnProperty, nameof(ToggleButton.IsChecked));
        Bind(OverProperty, nameof(IsMouseOver));
        Bind(PressedProperty, nameof(ButtonBase.IsPressed));
        Loaded += (_, _) => { RefreshPalette(); Theme.ThemeChanged += RefreshPalette; };
        Unloaded += (_, _) => Theme.ThemeChanged -= RefreshPalette;
        Paint(animate: false, toggle: false);
    }

    private static DependencyProperty State(string name) => DependencyProperty.Register(name, typeof(bool), typeof(SwitchFace),
        new PropertyMetadata(false, (d, e) => ((SwitchFace)d).Paint(((SwitchFace)d).IsLoaded, e.Property == OnProperty)));

    private void Bind(DependencyProperty property, string source) => SetBinding(property,
        new Binding(source) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ToggleButton), 1) });

    private void RefreshPalette()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(RefreshPalette); return; }
        Paint(animate: false, toggle: true);
    }

    private void Paint(bool animate, bool toggle)
    {
        var on = (bool)GetValue(OnProperty);
        var over = (bool)GetValue(OverProperty);
        var pressed = (bool)GetValue(PressedProperty);
        var size = over || pressed ? Metrics.HoverKnob : Metrics.Knob;
        var fill = on ? (over ? DialogKit.AccentHover : DialogKit.Accent) : DialogKit.SwitchOffFill(over);
        _track.BorderThickness = new Thickness(on ? 0 : 1);
        _track.BorderBrush = on ? null : DialogKit.SwitchOffStroke;
        if (toggle) Motion.Toggle(_track, fill, animate);
        else Motion.Tint(_track, fill, animate);
        _knob.Fill = on ? Brushes.White : DialogKit.SwitchOffKnob;
        Motion.Hover(_knob, WidthProperty, pressed ? Metrics.PressedWidth : size, animate);
        Motion.Hover(_knob, HeightProperty, size, animate);
        if (toggle || !animate)
        {
            var x = on ? Metrics.Width - Metrics.Height : Metrics.Inset + Metrics.Knob / 2 - Metrics.Height / 2;
            if (animate) Motion.Toggle(_slide, x);
            else
            {
                _slide.BeginAnimation(TranslateTransform.XProperty, null);
                _slide.X = x;
            }
        }
    }
}
