using System;
using System.Globalization;

namespace WRead {
    // The colours of a reading theme, shared by the Windows and macOS apps. The paper and page text are the
    // reader's own choice and are used exactly; the bars, panels, borders, accent and interface text are worked
    // out from them, so a custom paper gets a window that belongs with it.
    //
    // The work is done in OKLab, with Ottosson's toe-corrected lightness so that equal steps look equal, near
    // black too. Each colour has a rule relative to the paper (see Rule), with depths measured from the presets.
    // The presets were tuned by hand, so what each rule misses for its preset is added back, fading out as the
    // reader's colours move away from the preset ones: the default colours stay exactly as they were, and a small
    // change of paper changes the window a little. Text colours are then checked for WCAG contrast on the 8-bit
    // colours actually shown, and made darker or lighter until they pass.
    public sealed class ThemeColors {
        public static readonly string[] Keys = { "Surface", "Ink", "Muted", "Line", "Accent", "Tint", "Well", "Desk", "Paper" };
        // Day and Sepia are taken from the WRead logo: wine red #6F212B on cream #FDF3E0, with warm neutrals.
        // Night: blue-grey paper #1E272A with text #DDE5E6; the rest was worked out from them by For below,
        // starting from the earlier green night palette, so its sage accent carries over.
        public static readonly string[][] Presets = {
            new[] {"#FBF8F4","#2B2023","#76696B","#E7DDD8","#6F212B","#F4E4E3","#F3EDE8","#EDE6E0","#FFFDFA"},
            new[] {"#FBF4E7","#3A2A24","#7C6A5A","#E8D9C3","#7A2832","#F2DFD3","#F4EADA","#ECE1CE","#FDF3E0"},
            new[] {"#172124","#DDE5E6","#B0BBBD","#2F4147","#B7D3B4","#2D3E31","#212F33","#0F181A","#1E272A"}
        };
        // Positions in Keys.
        const int S = 0, I = 1, M = 2, Ln = 3, A = 4, T = 5, W = 6, D = 7, P = 8;

        public readonly string[] Values; // "#RRGGBB" in Keys order
        public readonly string PageInk;  // the reader's text colour for pages; Ink is the interface text
        public readonly bool Dark;       // dark paper, so light text on darker bars
        public string Surface { get { return Values[S]; } }
        public string Ink { get { return Values[I]; } }
        public string Muted { get { return Values[M]; } }
        public string Line { get { return Values[Ln]; } }
        public string Accent { get { return Values[A]; } }
        public string Tint { get { return Values[T]; } }
        public string Well { get { return Values[W]; } }
        public string Desk { get { return Values[D]; } }
        public string Paper { get { return Values[P]; } }
        ThemeColors(string[] values, string pageInk, bool dark) { Values = values; PageInk = pageInk; Dark = dark; }

        // Minimum WCAG contrast of interface text: Ink is AAA on bars, wells and paper; labels, accent and text on
        // the selection tint are AA.
        const double Strong = 7, Normal = 4.5;
        // Paper darker than this (relative luminance) takes light text: white and black text have equal contrast here.
        static readonly double Crossover = Math.Sqrt(1.05 * 0.05) - 0.05;
        // How far (in OKLab) the reader's colours may move from a preset's before nothing of the preset is kept.
        const double Reach = 0.08;
        // On paper darker than this (toe lightness), wells, borders and the selection rise from this level instead,
        // so they stay visible on black.
        const double DarkFloor = 0.06;

        // The theme's colours for the given paper and text colours; null or invalid ones mean the preset's.
        public static ThemeColors For(int theme, string paper, string ink) {
            theme = Math.Max(0, Math.Min(Presets.Length - 1, theme));
            var preset = Presets[theme];
            string paperHex = Parse(paper) ?? preset[P], inkHex = Parse(ink) ?? preset[I];
            var was = new Lab[Keys.Length];
            for (int i = 0; i < was.Length; i++) was[i] = FromHex(preset[i]);
            Lab paperLab = FromHex(paperHex), inkLab = FromHex(inkHex);
            bool dark = Luminance(paperHex) < Crossover, presetDark = Luminance(preset[P]) < Crossover;
            // Light paper in the night theme (or dark paper in a day one) keeps nothing of the preset.
            double near = dark == presetDark ? Fade(paperLab.Distance(was[P])) : 0;
            double nearInk = dark == presetDark ? Fade(inkLab.Distance(was[I])) : 0;
            double brand = was[A].Hue;
            var lab = new Lab[Keys.Length]; var hex = new string[Keys.Length];
            lab[P] = paperLab; hex[P] = paperHex;
            // A colour's rule for the reader's colours, plus what the same rule misses for the preset's, weighted by w.
            Func<int, double, Lab> keep = (role, w) =>
                Rule(role, paperLab, inkLab, dark, brand, near, lab) + w * (was[role] - Rule(role, was[P], was[I], presetDark, brand, 1, was));
            foreach (int role in new[] { S, D, W, Ln }) { lab[role] = keep(role, near); hex[role] = ToHex(lab[role]); }
            // The tint first, since the accent is text on it.
            lab[T] = keep(T, near); hex[T] = ToHex(lab[T]);
            hex[A] = Readable(keep(A, near), dark, new[] { hex[T], hex[S], hex[P] }, new[] { Normal, Normal, Normal });
            lab[A] = FromHex(hex[A]);
            hex[I] = Readable(keep(I, nearInk), dark, new[] { hex[S], hex[W], hex[P], hex[T] }, new[] { Strong, Strong, Strong, Normal });
            lab[I] = FromHex(hex[I]);
            hex[M] = Readable(keep(M, Math.Min(near, nearInk)), dark, new[] { hex[S], hex[P] }, new[] { Normal, Normal });
            return new ThemeColors(hex, inkHex, dark);
        }

        // One colour for the given paper and text, before anything is kept from a preset. done holds the colours
        // worked out so far; the tint uses the surface and accent, the secondary text the interface text and surface.
        // The depths are those of the presets: Day and Sepia for light paper, Night for dark.
        static Lab Rule(int role, Lab paper, Lab ink, bool dark, double brand, double near, Lab[] done) {
            switch (role) {
                // Bars and panels sit just below the paper, the desk behind the pages lower still. At night wells,
                // borders and the selection rise above the paper instead, as they do in the Night preset.
                // Borders carry a little more of the paper's colour than the bars, like a printed rule.
                case S: return Shade(paper, dark ? -0.026 : -0.012, dark ? 1.0 : 0.7, dark);
                case D: return Shade(paper, dark ? -0.063 : -0.07, dark ? 0.95 : 1.0, dark);
                case W: return Shade(paper, dark ? 0.03 : -0.042, dark ? 1.5 : 0.9, dark);
                case Ln: return Shade(paper, dark ? 0.104 : -0.096, dark ? 1.8 : 1.25, dark);
                // A fixed lightness and chroma, with a hue close to the paper's.
                case A: return new Lab(dark ? 0.81 : 0.295, 0, 0) + (dark ? 0.062 : 0.11) * AccentHue(paper, brand, near);
                // The selection: a light wash of the accent's hue, at least as colourful as the bars around it.
                case T: return new Lab(Lift(paper, dark ? 0.085 : -0.067, dark), 0, 0) + Math.Max(dark ? 0.037 : 0.022, done[S].Chroma) * AccentHue(paper, brand, near);
                // Interface text follows the reader's text colour, with strong colours toned down.
                case I: return Lab.Polar(ink.L, Soften(ink.Chroma, 0.04, 0.03), ink.Hue);
                // Secondary text a third of the way from the text to the bars (a fifth at night, as in the presets).
                case M: return Lerp(done[I], done[S], dark ? 0.2 : 0.36);
            }
            throw new ArgumentOutOfRangeException("role");
        }
        // The paper's hue, lighter or darker by step, with its chroma scaled by k and kept calm.
        static Lab Shade(Lab paper, double step, double k, bool dark) {
            double c = dark ? Soften(k * paper.Chroma, 0.03, 0.025) : Soften(k * paper.Chroma, 0.04, 0.035);
            return Lab.Polar(Lift(paper, step, dark), c, paper.Hue);
        }
        static double Lift(Lab paper, double step, bool dark) {
            return (dark && step > 0 ? Math.Max(paper.L, DarkFloor) : paper.L) + step;
        }
        // Chroma up to the knee is kept; above it, it rises ever more slowly towards knee + width. The curve is
        // smooth, so dragging through the knee does not make the colours jump. Bars reach at most 0.075 on light
        // paper and 0.055 on dark, so even a vivid paper is framed in calm colours.
        static double Soften(double c, double knee, double width) {
            return c <= knee ? c : knee + width * (1 - Math.Exp(-(c - knee) / width));
        }
        // The accent's hue as a direction in the a-b plane: the paper's hue when the paper has a colour, the theme's
        // own accent hue (wine red, or sage at night) when it is nearly grey or still close to the preset paper.
        // The two directions are mixed rather than their angles, so between opposite hues the accent passes
        // through grey instead of jumping round the colour wheel.
        static Lab AccentHue(Lab paper, double brand, double near) {
            double w = Smooth(0.004, 0.03, paper.Chroma) * (1 - near);
            return new Lab(0, (1 - w) * Math.Cos(brand) + w * Math.Cos(paper.Hue), (1 - w) * Math.Sin(brand) + w * Math.Sin(paper.Hue));
        }
        static double Smooth(double from, double to, double x) {
            double t = Math.Max(0, Math.Min(1, (x - from) / (to - from)));
            return t * t * (3 - 2 * t);
        }
        static double Fade(double distance) { return 1 - Smooth(0, Reach, distance); }
        static Lab Lerp(Lab x, Lab y, double t) { return x + t * (y - x); }

        // The colour with c's hue and chroma, and the nearest lightness that has at least needs[i] contrast on
        // backs[i]. It goes away from the paper first (darker on light paper), then the other way. On mid-grey
        // paper neither may be enough; then it keeps the best found on the first way, so the text does not flip
        // between dark and light while the paper is being adjusted.
        static string Readable(Lab c, bool dark, string[] backs, double[] needs) {
            string best = null; double bestScore = -1;
            foreach (int way in dark ? new[] { 1, -1 } : new[] { -1, 1 }) {
                for (int i = 0; ; i++) {
                    double l = Math.Max(0, Math.Min(1, c.L + way * i / 1000.0));
                    string hex = ToHex(new Lab(l, c.A, c.B));
                    double score = double.MaxValue;
                    for (int k = 0; k < backs.Length; k++) score = Math.Min(score, Contrast(hex, backs[k]) / needs[k]);
                    if (score >= 1) return hex;
                    if (best == null || (way == (dark ? 1 : -1) && score > bestScore)) { best = hex; bestScore = score; }
                    if (l == 0 || l == 1) break;
                }
            }
            return best;
        }

        // WCAG 2 contrast ratio of two "#RRGGBB" colours, from 1 to 21.
        public static double Contrast(string a, string b) {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }
        static double Luminance(string hex) {
            var c = Channels(hex);
            return 0.2126 * Linear(c[0]) + 0.7152 * Linear(c[1]) + 0.0722 * Linear(c[2]);
        }
        // "#RRGGBB" in capitals, or null when the text is not a colour.
        static string Parse(string value) {
            string h = (value ?? "").Trim().TrimStart('#');
            if (h.Length != 6) return null;
            foreach (char ch in h) if (!Uri.IsHexDigit(ch)) return null;
            return "#" + h.ToUpperInvariant();
        }
        static double[] Channels(string hex) {
            var c = new double[3];
            for (int i = 0; i < 3; i++) c[i] = int.Parse(hex.Substring(1 + 2 * i, 2), NumberStyles.HexNumber) / 255.0;
            return c;
        }
        static double Linear(double c) { return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        static double Encode(double c) { return c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055; }
        static double Cbrt(double x) { return x < 0 ? -Math.Pow(-x, 1 / 3.0) : Math.Pow(x, 1 / 3.0); }
        // Ottosson's toe: OKLab lightness made to track CIELAB L* (divided by 100) near black, where OKLab's is too coarse.
        const double K1 = 0.206, K2 = 0.03, K3 = (1 + K1) / (1 + K2);
        static double Toe(double x) { return 0.5 * (K3 * x - K1 + Math.Sqrt((K3 * x - K1) * (K3 * x - K1) + 4 * K2 * K3 * x)); }
        static double Untoe(double x) { return (x * x + K1 * x) / (K3 * (x + K2)); }

        // A colour in OKLab with toe-corrected lightness L, from 0 (black) to 1 (white).
        struct Lab {
            public readonly double L, A, B;
            public Lab(double l, double a, double b) { L = l; A = a; B = b; }
            public double Chroma { get { return Math.Sqrt(A * A + B * B); } }
            public double Hue { get { return Math.Atan2(B, A); } }
            public static Lab Polar(double l, double chroma, double hue) { return new Lab(l, chroma * Math.Cos(hue), chroma * Math.Sin(hue)); }
            public double Distance(Lab o) { return Math.Sqrt((L - o.L) * (L - o.L) + (A - o.A) * (A - o.A) + (B - o.B) * (B - o.B)); }
            public static Lab operator +(Lab x, Lab y) { return new Lab(x.L + y.L, x.A + y.A, x.B + y.B); }
            public static Lab operator -(Lab x, Lab y) { return new Lab(x.L - y.L, x.A - y.A, x.B - y.B); }
            public static Lab operator *(double k, Lab x) { return new Lab(k * x.L, k * x.A, k * x.B); }
        }
        static Lab FromHex(string hex) {
            var c = Channels(hex);
            double r = Linear(c[0]), g = Linear(c[1]), b = Linear(c[2]);
            double l = Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
            double m = Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
            double s = Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
            return new Lab(Toe(0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s),
                1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
        }
        // Linear sRGB; a channel outside 0..1 means the screen cannot show the colour.
        static double[] LinearRgb(Lab c) {
            double L = Untoe(c.L);
            double l = L + 0.3963377774 * c.A + 0.2158037573 * c.B;
            double m = L - 0.1055613458 * c.A - 0.0638541728 * c.B;
            double s = L - 0.0894841775 * c.A - 1.2914855480 * c.B;
            l = l * l * l; m = m * m * m; s = s * s * s;
            return new[] {
                4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
                -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
                -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s
            };
        }
        static bool Shown(Lab c) {
            foreach (double v in LinearRgb(c)) if (v < -1e-6 || v > 1 + 1e-6) return false;
            return true;
        }
        // The colour as "#RRGGBB". One the screen cannot show keeps its lightness and hue and loses chroma until it fits.
        static string ToHex(Lab c) {
            c = new Lab(Math.Max(0, Math.Min(1, c.L)), c.A, c.B);
            if (!Shown(c)) {
                double low = 0, high = c.Chroma, hue = c.Hue;
                for (int i = 0; i < 20; i++) {
                    double mid = (low + high) / 2;
                    if (Shown(Lab.Polar(c.L, mid, hue))) low = mid; else high = mid;
                }
                c = Lab.Polar(c.L, low, hue);
            }
            string hex = "#";
            foreach (double v in LinearRgb(c)) hex += ((int)Math.Round(Encode(Math.Max(0, Math.Min(1, v))) * 255)).ToString("X2");
            return hex;
        }
    }
}
