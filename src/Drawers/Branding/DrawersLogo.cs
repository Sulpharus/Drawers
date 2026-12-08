using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static Drawers.Branding.Animator;

namespace Drawers.Branding;

// ============================================================================================
// Drawers: cyan→blue squircle, three frosted drawer fronts; the middle one is pulled out (amber).
// ============================================================================================
public sealed class DrawersLogo : BrandLogo
{
    public override string Name => "Drawers";
    public override string Subtitle => "DESKTOP DRAWERS FOR WINDOWS";
    public override string Tagline => "Your desktop, neatly put away.";
    public override Color A => C(0xFF06B6D4);
    public override Color B => C(0xFF2563EB);

    static readonly Rect Top = new(56, 57, 144, 38), Mid = new(56, 109, 144, 38), Bot = new(56, 161, 144, 38);
    static readonly Rect Pulled = new(40, 103, 176, 50);
    static Brush Front => Solid(0xF2FFFFFF);
    static Brush Amber => Grad(0xFFFDC24F, 0xFFF58A0B);
    Brush HandleOnWhite => F(new SolidColorBrush(Color.FromArgb(0x90, B.R, B.G, B.B)));

    static Geometry Handle(Rect r) => RR(r.X + r.Width / 2 - 20, r.Y + r.Height / 2 - 4, 40, 8, 4);

    protected override void DrawGlyph(DrawingGroup g, bool detailed)
    {
        if (!detailed)
        {
            Fill(g, Front, RR(48, 52, 160, 44, 12));
            Fill(g, Amber, RR(40, 106, 176, 52, 12));
            Fill(g, Front, RR(48, 168, 160, 40, 12));
            return;
        }
        Fill(g, Front, RR(Top.X, Top.Y, Top.Width, Top.Height, 10));
        Fill(g, HandleOnWhite, Handle(Top));
        Fill(g, Front, RR(Bot.X, Bot.Y, Bot.Width, Bot.Height, 10));
        Fill(g, HandleOnWhite, Handle(Bot));
        Fill(g, Solid(0x33000000), RR(Pulled.X + 2, Pulled.Y + 7, Pulled.Width - 4, Pulled.Height, 13));
        Fill(g, Amber, RR(Pulled.X, Pulled.Y, Pulled.Width, Pulled.Height, 13));
        Fill(g, Solid(0xFFFFFFFF), Handle(Pulled));
    }

    public override void BuildGlyph(Canvas c, Animator a)
    {
        Canvas Drawer(Rect r, double begin)
        {
            var l = Layer(c, new TranslateTransform(-300, 0), 0);
            Shape(l, RR(r.X, r.Y, r.Width, r.Height, 10), Front);
            Shape(l, Handle(r), HandleOnWhite);
            a.Add(l, "Opacity", 0, 1, begin, 0.15);
            a.Add(l, "RenderTransform.X", -300, 0, begin, 0.55, Back(0.55));
            return l;
        }
        Drawer(Top, 0.30);
        Drawer(Bot, 0.38);
        var closed = Drawer(Mid, 0.46);

        // 1.00: the middle drawer pulls out toward you and turns amber
        var cx = Pulled.X + Pulled.Width / 2; var cy = Pulled.Y + Pulled.Height / 2;
        var pulled = Layer(c, new ScaleTransform(Mid.Width / Pulled.Width, Mid.Height / Pulled.Height, cx, cy), 0);
        Shape(pulled, RR(Pulled.X + 2, Pulled.Y + 7, Pulled.Width - 4, Pulled.Height, 13), Solid(0x33000000));
        Shape(pulled, RR(Pulled.X, Pulled.Y, Pulled.Width, Pulled.Height, 13), Amber);
        Shape(pulled, Handle(Pulled), Solid(0xFFFFFFFF));
        a.Add(closed, "Opacity", null, 0, 1.02, 0.12);
        a.Add(pulled, "Opacity", 0, 1, 1.00, 0.12);
        a.Add(pulled, "RenderTransform.ScaleX", Mid.Width / Pulled.Width, 1, 1.00, 0.5, Back(1.1));
        a.Add(pulled, "RenderTransform.ScaleY", Mid.Height / Pulled.Height, 1, 1.00, 0.5, Back(1.1));
    }
}
