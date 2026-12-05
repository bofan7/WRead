using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Text;

namespace WRead {
    // A formula drawn as a picture for EPUB output, sized in em so it scales with the reader's text.
    public sealed class FormulaPicture {
        public byte[] Png;
        public double Width, Height, Depth; // in em
    }

    // Pictures and formulas written into an EPUB, each once, with their manifest entries.
    sealed class Media {
        readonly ZipWriter zip;
        readonly Dictionary<object, string> written = new Dictionary<object, string>();
        public readonly StringBuilder Manifest = new StringBuilder();
        int count;
        public Media(ZipWriter z) { zip = z; }
        // Draws formulas as pictures; set by the platform (MathView.cs on Windows). Null leaves the TeX as text.
        public static Func<string, bool, FormulaPicture> Formula;

        // The file name of a picture in the book, or null when it cannot be read.
        public string Picture(RichImage image) {
            string name;
            if (written.TryGetValue(image, out name)) return name;
            byte[] data = image.Bytes;
            string type = Formats.ImageType(data);
            if (type == null) return null;
            name = Add(data, type == "jpeg" ? "jpg" : type, "image/" + type, type != "png" && type != "jpeg" && type != "gif");
            written[image] = name;
            return name;
        }
        public string Add(byte[] data, string extension, string mime, bool compress) {
            count++;
            string name = "images/i" + count.ToString("0000") + "." + extension;
            zip.Add("OEBPS/" + name, data, compress);
            Manifest.Append("    <item id=\"i").Append(count).Append("\" href=\"").Append(name).Append("\" media-type=\"").Append(mime).Append("\"/>\n");
            return name;
        }
        readonly Dictionary<string, KeyValuePair<string, FormulaPicture>> formulas = new Dictionary<string, KeyValuePair<string, FormulaPicture>>();
        public KeyValuePair<string, FormulaPicture>? Math(string tex, bool display) {
            if (Formula == null) return null;
            string key = (display ? "D:" : "I:") + tex;
            KeyValuePair<string, FormulaPicture> found;
            if (formulas.TryGetValue(key, out found)) return found;
            FormulaPicture f;
            try { f = Formula(tex, display); } catch (Exception) { f = null; }
            if (f == null || f.Png == null) return null;
            found = new KeyValuePair<string, FormulaPicture>(Add(f.Png, "png", "image/png", false), f);
            formulas[key] = found;
            return found;
        }
    }

    static class Xhtml {
        static string X(string s) { return SecurityElement.Escape(s ?? "") ?? ""; }
        static string Em(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture) + "em"; }

        public static void Blocks(StringBuilder o, List<RichBlock> blocks, Media media) {
            // Open lists, innermost last: their level and whether they are numbered.
            var lists = new List<KeyValuePair<int, bool>>();
            Action closeAll = () => { while (lists.Count > 0) { o.Append("    </li></").Append(lists[lists.Count - 1].Value ? "ol" : "ul").Append(">\n"); lists.RemoveAt(lists.Count - 1); } };
            foreach (var b in blocks) {
                if (b.Kind != BlockKind.Item) closeAll();
                switch (b.Kind) {
                    case BlockKind.Paragraph: o.Append("    <p").Append(b.Centered ? " class=\"center\"" : b.Continued ? " class=\"cont\"" : "").Append('>').Append(Inlines(b.Inlines, media)).Append("</p>\n"); break;
                    case BlockKind.Heading: {
                        int h = Math.Max(3, Math.Min(6, b.Level + 2));
                        o.Append("    <h").Append(h).Append(b.Centered ? " class=\"center\"" : "").Append('>').Append(Inlines(b.Inlines, media)).Append("</h").Append(h).Append(">\n");
                        break;
                    }
                    case BlockKind.Quote: o.Append("    <blockquote><p>").Append(Inlines(b.Inlines, media)).Append("</p></blockquote>\n"); break;
                    case BlockKind.Code: o.Append("    <pre><code>").Append(X(b.Text)).Append("</code></pre>\n"); break;
                    case BlockKind.Caption: o.Append("    <p class=\"caption\">").Append(Inlines(b.Inlines, media)).Append("</p>\n"); break;
                    case BlockKind.Note: o.Append("    <p class=\"note\">").Append(Inlines(b.Inlines, media)).Append("</p>\n"); break;
                    case BlockKind.Rule: o.Append("    <hr/>\n"); break;
                    case BlockKind.Image: {
                        string name = b.Image == null ? null : media.Picture(b.Image);
                        if (name == null) break;
                        string width = b.Image.Fraction > 0 ? " style=\"width:" + (b.Image.Fraction * 100).ToString("0", CultureInfo.InvariantCulture) + "%\"" : "";
                        o.Append("    <div class=\"pic\"><img src=\"../").Append(name).Append("\" alt=\"").Append(X(b.Image.Alt)).Append('"').Append(width).Append("/></div>\n");
                        break;
                    }
                    case BlockKind.Math: {
                        var pic = media.Math(b.Text, true);
                        string tag = b.Tag == null ? "" : "<span class=\"tag\">" + X(b.Tag.Replace("\n", " ")) + "</span>";
                        if (pic == null) o.Append("    <p class=\"math\">").Append(X(b.Text)).Append(tag).Append("</p>\n");
                        else o.Append("    <div class=\"math\">").Append(Img(pic.Value, b.Text, false)).Append(tag).Append("</div>\n");
                        break;
                    }
                    case BlockKind.Table: {
                        o.Append("    <table>\n");
                        for (int r = 0; r < b.Rows.Count; r++) {
                            string cell = r == 0 && b.HeaderRow ? "th" : "td";
                            o.Append("      <tr>");
                            foreach (var c in b.Rows[r]) o.Append('<').Append(cell).Append('>').Append(Inlines(c, media)).Append("</").Append(cell).Append('>');
                            o.Append("</tr>\n");
                        }
                        o.Append("    </table>\n");
                        break;
                    }
                    case BlockKind.Item: {
                        // Continued parts of an item stay inside it; a new item closes the one before.
                        while (lists.Count > 0 && lists[lists.Count - 1].Key > b.Level) { o.Append("    </li></").Append(lists[lists.Count - 1].Value ? "ol" : "ul").Append(">\n"); lists.RemoveAt(lists.Count - 1); }
                        bool same = lists.Count > 0 && lists[lists.Count - 1].Key == b.Level;
                        if (same && b.Continued) { o.Append("      <p>").Append(Inlines(b.Inlines, media)).Append("</p>\n"); break; }
                        if (same && lists[lists.Count - 1].Value != b.Ordered) { o.Append("    </li></").Append(lists[lists.Count - 1].Value ? "ol" : "ul").Append(">\n"); lists.RemoveAt(lists.Count - 1); same = false; }
                        if (same) o.Append("    </li>\n");
                        else {
                            o.Append("    <").Append(b.Ordered ? "ol" : "ul").Append(b.Ordered && b.Number > 1 ? " start=\"" + b.Number + "\"" : "").Append(">\n");
                            lists.Add(new KeyValuePair<int, bool>(b.Level, b.Ordered));
                        }
                        o.Append("    <li>").Append(Inlines(b.Inlines, media));
                        break;
                    }
                }
            }
            closeAll();
        }

        static string Img(KeyValuePair<string, FormulaPicture> pic, string tex, bool inline) {
            var f = pic.Value;
            return "<img class=\"" + (inline ? "imath" : "dmath") + "\" src=\"../" + pic.Key + "\" alt=\"" + X(tex) + "\" style=\"width:" + Em(f.Width) + ";height:" + Em(f.Height)
                + (inline ? ";vertical-align:-" + Em(f.Depth) : "") + "\"/>";
        }

        public static string Inlines(List<RichInline> inlines, Media media) {
            var o = new StringBuilder();
            foreach (var i in inlines) {
                if ((i.Style & InlineStyle.Math) != 0) {
                    var pic = media.Math(i.Text, false);
                    o.Append(pic == null ? "<code>" + X(i.Text) + "</code>" : Img(pic.Value, i.Text, true));
                    continue;
                }
                var open = new StringBuilder(); var close = new StringBuilder();
                Action<string> tag = t => { open.Append('<').Append(t).Append('>'); close.Insert(0, "</" + t.Split(' ')[0] + ">"); };
                if (!string.IsNullOrEmpty(i.Link) && !i.Link.StartsWith("#")) tag("a href=\"" + X(i.Link) + "\"");
                if ((i.Style & InlineStyle.Bold) != 0) tag("b");
                if ((i.Style & InlineStyle.Italic) != 0) tag("i");
                if ((i.Style & InlineStyle.Underline) != 0) tag("u");
                if ((i.Style & InlineStyle.Strike) != 0) tag("s");
                if ((i.Style & InlineStyle.Code) != 0) tag("code");
                if ((i.Style & InlineStyle.Super) != 0) tag("sup");
                if ((i.Style & InlineStyle.Sub) != 0) tag("sub");
                if ((i.Style & InlineStyle.Small) != 0) tag("small");
                o.Append(open).Append(X(i.Text).Replace("\n", "<br/>")).Append(close);
            }
            return o.ToString();
        }
    }
}
