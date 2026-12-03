using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Colours and small control factories for the bridge window, from the mockup's :root (design/mockups/
    /// bridge-window.html; D-010). Every brush is created once and frozen (DESIGN §6: unfrozen brushes shared across
    /// NinjaTrader's UI threads throw).
    /// </summary>
    internal static class BridgeWindowStyle
    {
        public static readonly Brush Page = Frozen(0x0a, 0x0a, 0x0c);
        public static readonly Brush Ink = Frozen(0x0f, 0x0f, 0x12);
        public static readonly Brush Card = Frozen(0x17, 0x17, 0x1b);
        public static readonly Brush Card2 = Frozen(0x1d, 0x1d, 0x22);
        public static readonly Brush Line = Frozen(0x2a, 0x2a, 0x31);
        public static readonly Brush Line2 = Frozen(0x34, 0x34, 0x3c);
        public static readonly Brush Text = Frozen(0xe6, 0xe6, 0xe6);
        public static readonly Brush Sub = Frozen(0xa0, 0xa0, 0xa8);
        public static readonly Brush Muted = Frozen(0x6e, 0x6e, 0x78);
        public static readonly Brush Green = Frozen(0x3f, 0xb9, 0x50);
        public static readonly Brush Amber = Frozen(0xe8, 0xa3, 0x3d);
        public static readonly Brush Err = Frozen(0xf8, 0x51, 0x49);
        public static readonly Brush Blue = Frozen(0x00, 0x8c, 0xff);
        public static readonly Brush Neutral = Frozen(0x55, 0x55, 0x5e);
        public static readonly Brush ButtonFill = Frozen(0x23, 0x23, 0x29);
        public static readonly Brush FilterOn = Frozen(0x2a, 0x2a, 0x31);
        public static readonly Brush White = Frozen(0xff, 0xff, 0xff);
        public static readonly Brush Transparent = Freeze(new SolidColorBrush(Colors.Transparent));

        public static readonly FontFamily Ui = new FontFamily("Segoe UI");
        public static readonly FontFamily Mono = new FontFamily("Consolas");
        public static readonly FontFamily Icons = new FontFamily("Segoe MDL2 Assets");

        private static Brush Frozen(byte r, byte g, byte b) { return Freeze(new SolidColorBrush(Color.FromRgb(r, g, b))); }

        private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

        public static TextBlock Label(string text, Brush fg, double size = 12, bool bold = false)
        {
            return new TextBlock
            {
                Text = text, Foreground = fg, FontSize = size, FontFamily = Ui,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
            };
        }

        /// <summary>Uppercase small label, as on the mockup's tiles and table heads.</summary>
        public static TextBlock Caps(string text)
        {
            var t = Label(text.ToUpperInvariant(), Muted, 10.5);
            t.Margin = new Thickness(0);
            return t;
        }

        public static Border Dot(Brush fill)
        {
            return new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = fill, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        }

        public static Border Box(Brush background, double radius, UIElement child, Thickness padding)
        {
            return new Border
            {
                Background = background, BorderBrush = Line, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(radius), Padding = padding, Child = child,
            };
        }

        /// <summary>A flat button like the mockup's .btn (ghost = transparent background).</summary>
        public static Button FlatButton(string text, bool ghost = false)
        {
            var content = new Border
            {
                Background = ghost ? Transparent : ButtonFill, BorderBrush = Line2, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5), Padding = new Thickness(12, 4, 12, 4),
                Child = Label(text, Text),
            };
            var b = new Button { Content = content, Cursor = System.Windows.Input.Cursors.Hand, Focusable = false };
            b.Template = BareTemplate();
            return b;
        }

        /// <summary>A small chip like the mockup's .chip.sim.</summary>
        public static Border Chip(string text)
        {
            return new Border
            {
                Background = ButtonFill, BorderBrush = Line2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = Label(text, Sub, 11),
            };
        }

        /// <summary>A chip with a lock glyph, shown in place of a switch that cannot be used now (D-043).</summary>
        public static Border LockChip(string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Glyph(GlyphLock, Sub, 11));
            sp.Children.Add(Label(text, Sub, 11));
            return new Border
            {
                Background = ButtonFill, BorderBrush = Line2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2, 9, 2), VerticalAlignment = VerticalAlignment.Center, Child = sp,
            };
        }

        /// <summary>An amber outlined chip for a state the trader must not miss (e.g. NOT ACTIVE YET).</summary>
        public static Border WarnChip(string text)
        {
            return new Border
            {
                Background = Transparent, BorderBrush = Amber, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 0, 6, 1), VerticalAlignment = VerticalAlignment.Center, Child = Label(text, Amber, 10.5, true),
            };
        }

        /// <summary>A small ghost button that shows one icon glyph (e.g. the ✕ that removes a risk row).</summary>
        public static Button IconButton(string glyph, string tip)
        {
            var content = new Border
            {
                Background = Transparent, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 4, 6, 4),
                Child = Glyph(glyph, Sub, 10),
            };
            // MinWidth/MinHeight 0: NinjaTrader's button style (inferred) sets a minimum width, which left the glyph at the
            // left of a wide invisible button (the eye sat ~65 px in from the edge, 2026-09-28).
            return new Button { Content = content, Template = BareTemplate(), Cursor = System.Windows.Input.Cursors.Hand, Focusable = false, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, MinHeight = 0 };
        }

        /// <summary>One Segoe MDL2 Assets glyph (Windows 10 and later; inferred present on every NinjaTrader 8.1 PC).</summary>
        public static TextBlock Glyph(string glyph, Brush fg, double size)
        {
            return new TextBlock { Text = glyph, FontFamily = Icons, FontSize = size, Foreground = fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        }

        public const string GlyphLock = "";
        public const string GlyphClose = "";
        public const string GlyphInfo = "";
        public const string GlyphView = "";   // eye: numbers shown (D-042)
        public const string GlyphHide = "";   // struck-out eye: numbers hidden

        /// <summary>A button template that draws only its content (no WPF chrome, no hover glow).</summary>
        public static ControlTemplate BareTemplate()
        {
            var t = new ControlTemplate(typeof(Button));
            t.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
            return t;
        }
    }

    /// <summary>
    /// An on/off pill (D-043): green track with the knob on the right when on, grey with the knob on the left when off.
    /// The knob slides only when the state changes, so the window's 2-second refresh does not replay the animation.
    /// </summary>
    internal sealed class PillToggle
    {
        private const double Travel = 16;   // track 38 - borders 2 - knob 14 - margins 3 + 3
        public readonly Button Button;
        private readonly Border track;
        private readonly Border knob;
        private readonly TranslateTransform shift = new TranslateTransform();
        private bool? shown;

        public PillToggle()
        {
            knob = new Border
            {
                Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = BridgeWindowStyle.Sub,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 3, 0), RenderTransform = shift,
            };
            track = new Border
            {
                Width = 38, Height = 20, CornerRadius = new CornerRadius(10), Background = BridgeWindowStyle.ButtonFill,
                BorderBrush = BridgeWindowStyle.Line2, BorderThickness = new Thickness(1), Child = knob,
            };
            Button = new Button
            {
                Content = track, Template = BridgeWindowStyle.BareTemplate(), Cursor = System.Windows.Input.Cursors.Hand,
                Focusable = false, VerticalAlignment = VerticalAlignment.Center,
            };
        }

        public void Show(bool on)
        {
            if (shown == on) return;
            bool animate = shown.HasValue;
            shown = on;
            track.Background = on ? BridgeWindowStyle.Green : BridgeWindowStyle.ButtonFill;
            track.BorderBrush = on ? BridgeWindowStyle.Green : BridgeWindowStyle.Line2;
            knob.Background = on ? BridgeWindowStyle.White : BridgeWindowStyle.Sub;
            double to = on ? Travel : 0;
            if (animate)
            {
                var a = new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(140))
                {
                    EasingFunction = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
                };
                shift.BeginAnimation(TranslateTransform.XProperty, a);
            }
            else
            {
                shift.BeginAnimation(TranslateTransform.XProperty, null);
                shift.X = to;
            }
        }
    }
}
