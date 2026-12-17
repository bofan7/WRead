using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;

namespace WRead {
    // The same three reading themes as the Windows app, from the shared ThemeColors (src/ThemeColors.cs):
    // custom paper and text colours are used on the page, and the rest of the window is worked out from them.
    public sealed class Palette {
        public Color Surface, Ink, Muted, Line, Accent, Tint, Well, Desk, Paper;
        public Color PageInk; // the reader's text colour for pages; Ink is the interface text
        public bool Dark;     // dark paper: the window uses the dark variant
        public bool Night;    // the night theme, whose PDF pages are drawn in greys
        static Color C(string hex) { return Color.Parse(hex); }
        public static Palette For(Preferences pref) {
            int t = Math.Max(0, Math.Min(2, pref.Theme));
            string paper = pref.PaperColors != null && pref.PaperColors.Length > t ? pref.PaperColors[t] : null;
            string ink = pref.TextColors != null && pref.TextColors.Length > t ? pref.TextColors[t] : null;
            var c = ThemeColors.For(t, paper, ink);
            return new Palette {
                Surface = C(c.Surface), Ink = C(c.Ink), Muted = C(c.Muted), Line = C(c.Line), Accent = C(c.Accent),
                Tint = C(c.Tint), Well = C(c.Well), Desk = C(c.Desk), Paper = C(c.Paper), PageInk = C(c.PageInk),
                Dark = c.Dark, Night = t == 2
            };
        }
        public static Color Swatch(int theme, bool paper) { return C(ThemeColors.Presets[theme][paper ? 8 : 1]); }
        public static IBrush B(Color c) { return new SolidColorBrush(c); }
    }

    static class Fonts {
        static bool Mac { get { return OperatingSystem.IsMacOS(); } }
        static HashSet<string> installed;
        static readonly Dictionary<string, string> chosen = new Dictionary<string, string>();
        // The first of the given families that is installed and has a regular-weight face.
        // Only installed families are tried: asking macOS for one of its download-on-demand fonts
        // (Kaiti SC is one) can block, and some families answer a regular request with a medium face.
        static string Pick(string key, params string[] names) {
            string found;
            if (chosen.TryGetValue(key, out found)) return found;
            if (installed == null) installed = new HashSet<string>(FontManager.Current.SystemFonts.Select(f => f.Name));
            found = null;
            foreach (var n in names) {
                if (!installed.Contains(n)) continue;
                IGlyphTypeface face;
                if (FontManager.Current.TryGetGlyphTypeface(new Typeface(n, FontStyle.Normal, FontWeight.Normal), out face) && (int)face.Weight <= 450) { found = n; break; }
            }
            chosen[key] = found;
            return found;
        }
        static string List(params string[] names) { return string.Join(", ", names.Where(n => n != null)); }
        // On macOS the Chinese family comes first: its Latin letters are fine, and Avalonia does not
        // reliably fall back from a Latin family to the next one for Chinese characters.
        public static string Serif { get { return Mac ? List(Pick("serif", "Songti SC", "STSong", "Hiragino Mincho ProN"), "Times New Roman") : "Georgia, Noto Serif SC, SimSun"; } }
        // On Windows the lists are the Windows app's (Reader.SerifFonts, SansFonts, KaiFonts); FontRuns picks the family per character.
        public static string Sans { get { return Mac ? List(Pick("sans", "PingFang SC", "Hiragino Sans GB", "Heiti SC"), "Helvetica Neue") : "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"; } }
        // LXGW WenKai, free and heavier on screen than Kaiti SC, when installed. Its screen-reading builds are left
        // out here: their author warns they can look smudged on macOS.
        static readonly string[] KaiNames = { "LXGW WenKai GB", "LXGW WenKai", "Kaiti SC", "STKaiti", "Kaiti TC", "BiauKai" };
        public static string Kai { get { return Mac ? (Pick("kai", KaiNames) ?? Serif) : "Georgia, LXGW WenKai GB Screen, LXGW WenKai Screen, LXGW WenKai GB, LXGW WenKai, KaiTi, STKaiti, SimSun"; } }
        public static bool HasKai { get { return !Mac || Pick("kai", KaiNames) != null; } }
        public static string Interface { get { return Mac ? List(Pick("sans", "PingFang SC", "Hiragino Sans GB", "Heiti SC"), "Helvetica Neue") : "Microsoft YaHei UI, Segoe UI"; } }

        // The three body fonts on Windows come from the "fonts" folder next to the app (AppFonts): LXGW ZhiSong
        // (霞鹜致宋), Source Han Serif Regular (思源宋体) and LXGW WenKai (霞鹜文楷). Each has the earlier list behind it,
        // for characters it lacks and for a computer without the folder, where the buttons show 宋体 / 黑体 / 楷体 again.
        sealed class Choice { public string Font, Zh, En, List; }
        static readonly Choice[] downloaded = {
            new Choice { Font = "LXGW ZhiSong CL", Zh = "霞鹜致宋", En = "LXGW ZhiSong", List = "LXGW ZhiSong CL, Source Han Serif CN, Noto Serif SC, SimSun" },
            new Choice { Font = "Source Han Serif CN", Zh = "思源宋体", En = "Source Han Serif", List = "Source Han Serif CN, Noto Serif SC, SimSun" },
            new Choice { Font = "LXGW WenKai", Zh = "霞鹜文楷", En = "LXGW WenKai", List = "LXGW WenKai, KaiTi, SimSun" },
        };
        static bool Installed(string family) {
            if (AppFonts.Has(family)) return true;
            if (installed == null) installed = new HashSet<string>(FontManager.Current.SystemFonts.Select(f => f.Name));
            return installed.Contains(family);
        }
        // On macOS the bundled font is followed by the system list (Songti SC, PingFang SC...), which has no SimSun.
        static string Chosen(int i, string earlier) {
            if (!Installed(downloaded[i].Font)) return earlier;
            return Mac ? downloaded[i].Font + ", " + earlier : downloaded[i].List;
        }
        // The names on the three font buttons: the downloaded font's own name when it is installed.
        public static string[] Labels() {
            string[][] earlier = { new[] { "宋体", "Serif" }, new[] { "黑体", "Sans" }, new[] { "楷体", "Kai" } };
            return Enumerable.Range(0, 3).Select(i => Installed(downloaded[i].Font) ? Text.L(downloaded[i].Zh, downloaded[i].En) : Text.L(earlier[i][0], earlier[i][1])).ToArray();
        }
        // An imported font (Preferences.BodyFamily) overrides the three buttons while it is there; the serif list
        // behind it draws the characters it lacks.
        public static bool UsesImported(Preferences p) { return !string.IsNullOrEmpty(p.BodyFamily) && AppFonts.Imported.Contains(p.BodyFamily); }
        public static string Body(Preferences p) {
            if (UsesImported(p)) return p.BodyFamily + ", " + Chosen(0, Serif);
            return p.Kai ? Chosen(2, Kai) : p.Serif ? Chosen(0, Serif) : Chosen(1, Sans);
        }
        public static string Mono { get { return Mac ? "Menlo, " + Sans : "Consolas, Microsoft YaHei UI"; } }
    }

    static class Text {
        static Dictionary<string, string[]> table;
        // Interface text by key from the table shared with the Windows app.
        public static string T(string key) {
            if (table == null) {
                table = new Dictionary<string, string[]>();
                foreach (var row in UiText.All) table[row[0]] = row;
            }
            string[] r;
            return table.TryGetValue(key, out r) ? (Lang.English ? r[2] : r[1]) : key;
        }
        public static string L(string zh, string en) { return Lang.L(zh, en); }
    }
}
