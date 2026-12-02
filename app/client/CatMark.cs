// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;
using System.Windows.Media;

namespace NekoDrop;

/// <summary>
/// The black cat of the monochrome tray icon (TrayGlyph), drawn at any size
/// for the manga themes: always black with white eyes, never inverted.
/// Same 32-unit geometry as TrayGlyph: a face, two ears, two round eyes.
/// </summary>
public sealed class CatMark : FrameworkElement
{
    static readonly Brush Fur = Frozen(Color.FromRgb(0x11, 0x11, 0x11));
    static readonly Brush Eye = Frozen(Colors.White);
    static readonly Geometry Head = MakeHead();

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    static Geometry MakeHead()
    {
        var g = new GeometryGroup { FillRule = FillRule.Nonzero };
        g.Children.Add(new EllipseGeometry(new Point(16, 19.25), 13, 9.75));
        g.Children.Add(Geometry.Parse("M4,18 L6,2.5 L15.5,11 Z"));
        g.Children.Add(Geometry.Parse("M28,18 L26,2.5 L16.5,11 Z"));
        g.Freeze();
        return g;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var side = Math.Min(ActualWidth, ActualHeight);
        if (side <= 0) return;
        var s = side / 32.0;
        dc.PushTransform(new TranslateTransform((ActualWidth - side) / 2, (ActualHeight - side) / 2));
        dc.PushTransform(new ScaleTransform(s, s));
        dc.DrawGeometry(Fur, null, Head);
        dc.DrawEllipse(Eye, null, new Point(11.5, 19.4), 2.3, 2.3);
        dc.DrawEllipse(Eye, null, new Point(20.5, 19.4), 2.3, 2.3);
        dc.Pop();
        dc.Pop();
    }
}
