using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace WRead {
    // Small helpers for building the interface in code, with colours taken from the current palette.
    public partial class MainWindow {
        // Called again after the language or theme changes, so every label and colour is redrawn.
        readonly List<Action> relabel = new List<Action>();
        Palette pal;

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        // Windows 11 can match the caption to the exact palette, beyond the light/dark window variant.
        void StyleCaption(Window window) {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
            var handle = window.TryGetPlatformHandle();
            if (handle == null) return;
            void SetColor(int attribute, Color color) {
                int rgb = color.R | (color.G << 8) | (color.B << 16);
                DwmSetWindowAttribute(handle.Handle, attribute, ref rgb, sizeof(int));
            }
            SetColor(34, pal.Line);
            SetColor(35, pal.Surface);
            SetColor(36, pal.Ink);
        }

        IBrush B(Color c) { return new SolidColorBrush(c); }
        IBrush Faded(Color c, double opacity) { return new SolidColorBrush(c, opacity); }

        TextBlock Label(string key, double size = 13, bool muted = false) {
            var t = new TextBlock { FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            relabel.Add(() => { t.Text = Text.T(key); t.Foreground = B(muted ? pal.Muted : pal.Ink); });
            return t;
        }
        TextBlock Plain(string text, double size = 13, bool muted = false) {
            var t = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            relabel.Add(() => t.Foreground = B(muted ? pal.Muted : pal.Ink));
            return t;
        }
        void Tip(Control c, string key) { relabel.Add(() => ToolTip.SetTip(c, Text.T(key))); }

        // Flat button in the app's style: transparent until hovered, tinted when active.
        Button Flat(object content, Action click, string tipKey = null) {
            var b = new Button {
                Content = content, Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(5),
                Background = Brushes.Transparent, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
            };
            relabel.Add(() => { b.Foreground = B(pal.Ink); b.BorderBrush = Brushes.Transparent; });
            b.Click += (s, e) => click();
            if (tipKey != null) Tip(b, tipKey);
            return b;
        }
        // An icon drawn on a 24×24 grid and scaled as a whole, so flat shapes such as a minus sign keep their length.
        Control IconShape(string path, double size, Func<Color> color) {
            var shape = new Avalonia.Controls.Shapes.Path {
                Data = Geometry.Parse(path), StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round
            };
            relabel.Add(() => shape.Stroke = B(color()));
            var grid = new Canvas { Width = 24, Height = 24 };
            grid.Children.Add(shape);
            return new Viewbox { Child = grid, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        }
        Button Glyph(string path, Action click, string tipKey, double size = 16) {
            var b = Flat(IconShape(path, size, () => pal.Ink), click, tipKey);
            b.Padding = new Thickness(8, 7);
            return b;
        }
        // Theme colours for list rows (contents and bookmarks) instead of Fluent's blue selection.
        readonly List<Avalonia.Styling.IStyle> themeStyles = new List<Avalonia.Styling.IStyle>();
        void ApplyListStyles() {
            foreach (var s in themeStyles) Styles.Remove(s);
            themeStyles.Clear();
            Action<Func<Avalonia.Styling.Selector, Avalonia.Styling.Selector>, AvaloniaProperty, object> add = (sel, prop, value) => {
                var style = new Avalonia.Styling.Style(sel);
                style.Setters.Add(new Avalonia.Styling.Setter(prop, value));
                themeStyles.Add(style); Styles.Add(style);
            };
            add(x => x.OfType<ListBoxItem>(), ListBoxItem.PaddingProperty, new Thickness(9, 9));
            add(x => x.OfType<ListBoxItem>(), ListBoxItem.MarginProperty, new Thickness(0, 2));
            add(x => x.OfType<ListBoxItem>(), ListBoxItem.CornerRadiusProperty, new CornerRadius(5));
            add(x => x.OfType<ListBoxItem>(), ListBoxItem.ForegroundProperty, B(pal.Ink));
            foreach (var state in new[] { ":pointerover", ":selected", ":selected:pointerover", ":pressed", ":selected:pressed" }) {
                bool selected = state.StartsWith(":selected");
                Func<Avalonia.Styling.Selector, Avalonia.Styling.Selector> part = x => {
                    var item = x.OfType<ListBoxItem>();
                    foreach (var c in state.Split(new[] { ':' }, StringSplitOptions.RemoveEmptyEntries)) item = item.Class(":" + c);
                    return item.Template().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Name("PART_ContentPresenter");
                };
                add(part, Avalonia.Controls.Presenters.ContentPresenter.BackgroundProperty, B(selected ? pal.Tint : pal.Well));
                add(part, Avalonia.Controls.Presenters.ContentPresenter.ForegroundProperty, B(selected ? pal.Accent : pal.Ink));
            }
        }
        static string HexOf(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
        Border Rule(double top = 18, double bottom = 18) {
            var r = new Border { Height = 1, Margin = new Thickness(0, top, 0, bottom) };
            relabel.Add(() => r.Background = B(pal.Line));
            return r;
        }
        // A row of option buttons where one is chosen, like the theme and layout choices.
        UniformGrid Options(Func<string[]> names, Func<int> selected, Action<int> choose) {
            var g = new UniformGrid { Rows = 1 };
            Action build = null;
            build = () => {
                g.Children.Clear();
                var labels = names();
                for (int i = 0; i < labels.Length; i++) {
                    int n = i; bool on = selected() == n;
                    var b = new Button {
                        Content = labels[i], FontSize = 12, Margin = new Thickness(1.5, 0), Padding = new Thickness(3, 6),
                        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                        CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                        Background = B(on ? pal.Tint : pal.Surface), Foreground = B(on ? pal.Accent : pal.Ink), BorderBrush = B(on ? pal.Accent : pal.Line)
                    };
                    b.Click += (s, e) => { choose(n); build(); };
                    g.Children.Add(b);
                }
            };
            relabel.Add(build);
            return g;
        }
        CheckBox Check(string key, Func<bool> get, Action<bool> set) {
            var c = new CheckBox { Margin = new Thickness(0, 4, 0, 4) };
            c.IsChecked = get();
            c.IsCheckedChanged += (s, e) => set(c.IsChecked == true);
            relabel.Add(() => { c.Content = Text.T(key); c.Foreground = B(pal.Ink); });
            return c;
        }

        // Fluent's own button colours, replaced with the palette so hovering looks like the Windows app.
        // Also given the converter's window, which is a separate window and does not inherit these.
        void ApplyPaletteResources(IResourceDictionary r = null) {
            r = r ?? Resources;
            r["ButtonBackgroundPointerOver"] = B(pal.Well);
            r["ButtonBackgroundPressed"] = B(pal.Tint);
            r["ButtonBorderBrushPointerOver"] = B(pal.Accent);
            r["ButtonBorderBrushPressed"] = B(pal.Accent);
            r["ButtonForegroundPointerOver"] = B(pal.Ink);
            r["ButtonForegroundPressed"] = B(pal.Ink);
            r["ButtonBackgroundDisabled"] = Brushes.Transparent;
            r["ButtonForegroundDisabled"] = Faded(pal.Ink, .38);
            r["ButtonBorderBrushDisabled"] = Brushes.Transparent;
            r["TextControlBackground"] = B(pal.Well);
            r["TextControlBackgroundPointerOver"] = B(pal.Well);
            r["TextControlBackgroundFocused"] = B(pal.Surface);
            r["TextControlForeground"] = B(pal.Ink);
            r["TextControlForegroundPointerOver"] = B(pal.Ink);
            r["TextControlForegroundFocused"] = B(pal.Ink);
            r["TextControlBorderBrush"] = B(pal.Line);
            r["TextControlBorderBrushPointerOver"] = B(pal.Accent);
            r["TextControlBorderBrushFocused"] = B(pal.Accent);
            r["ListBoxItemBackgroundPointerOver"] = B(pal.Well);
            r["ListBoxItemBackgroundSelected"] = B(pal.Tint);
            r["ListBoxItemBackgroundSelectedPointerOver"] = B(pal.Tint);
            r["ListBoxItemForegroundSelected"] = B(pal.Accent);
            r["CheckBoxCheckBackgroundFillChecked"] = B(pal.Accent);
            r["CheckBoxCheckBackgroundFillCheckedPointerOver"] = B(pal.Accent);
            r["CheckBoxCheckBackgroundStrokeChecked"] = B(pal.Accent);
            r["CheckBoxCheckGlyphForegroundChecked"] = B(pal.Surface);
            r["CheckBoxForegroundUnchecked"] = B(pal.Ink);
            r["CheckBoxForegroundChecked"] = B(pal.Ink);
            r["CheckBoxForegroundUncheckedPointerOver"] = B(pal.Ink);
            r["CheckBoxForegroundCheckedPointerOver"] = B(pal.Ink);
            r["CheckBoxCheckBackgroundStrokeUnchecked"] = B(pal.Muted);
            r["SliderTrackValueFill"] = B(pal.Accent);
            r["SliderThumbBackground"] = B(pal.Accent);
            r["ScrollBarThumbFill"] = Faded(pal.Muted, .55);
            r["MenuFlyoutPresenterBackground"] = B(pal.Surface);
            r["MenuFlyoutItemForeground"] = B(pal.Ink);
            r["ToolTipBackground"] = B(pal.Surface);
            r["ToolTipForeground"] = B(pal.Ink);
            r["ToolTipBorderBrush"] = B(pal.Line);
        }

        // Icon outlines (24×24), drawn with strokes in the ink colour.
        static class Icons {
            public const string Menu = "M4,7 H20 M4,12 H20 M4,17 H20";
            public const string Open = "M14,3 H6 V21 H18 V7 Z M14,3 V7 H18 M12,11 V17 M9,14 L12,11 L15,14";
            public const string Settings = "M4,7 H20 M4,17 H20 M9,4 V10 M15,14 V20";
            public const string Full = "M4,9 V4 H9 M15,4 H20 V9 M20,15 V20 H15 M9,20 H4 V15";
            public const string Prev = "M15,5 L8,12 L15,19";
            public const string Next = "M9,5 L16,12 L9,19";
            public const string Minus = "M5,12 H19";
            public const string Plus = "M5,12 H19 M12,5 V19";
            public const string Star = "M12,3 L14.6,9 L21,9.5 L16,13.8 L17.6,20.5 L12,17 L6.4,20.5 L8,13.8 L3,9.5 L9.4,9 Z";
            public const string Close = "M6,6 L18,18 M18,6 L6,18";
            public const string Up = "M6,15 L12,9 L18,15";
            public const string Down = "M6,9 L12,15 L18,9";
            public const string Search = "M10.5,4 A6.5,6.5 0 1 1 10.49,4 Z M15.5,15.5 L20,20";
            public const string Recent = "M12,7 V12 L15,14 M4,12 A8,8 0 1 0 6.3,6.3 M4,4 V8 H8";
        }
    }
}
