using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace WRead {
    // Formulas from MathML (EPUB, HTML, ODT) and from Word's OMML, turned into TeX for the formula layout in Math.cs.
    public static class MathMarkup {
        static readonly Dictionary<string, string> Named = new Dictionary<string, string> {
            {"∑", "\\sum"}, {"∏", "\\prod"}, {"∐", "\\coprod"}, {"∫", "\\int"}, {"∬", "\\iint"}, {"∭", "\\iiint"}, {"∮", "\\oint"}, {"⋃", "\\bigcup"}, {"⋂", "\\bigcap"},
            {"⋁", "\\bigvee"}, {"⋀", "\\bigwedge"}, {"⨁", "\\bigoplus"}, {"⨂", "\\bigotimes"}, {"lim", "\\lim"}, {"max", "\\max"}, {"min", "\\min"}, {"sup", "\\sup"}, {"inf", "\\inf"},
            {"sin", "\\sin"}, {"cos", "\\cos"}, {"tan", "\\tan"}, {"log", "\\log"}, {"ln", "\\ln"}, {"exp", "\\exp"}, {"det", "\\det"} };
        static string Op(string text) {
            string t = (text ?? "").Trim(), n;
            if (Named.TryGetValue(t, out n)) return n + " ";
            return Escape(t);
        }
        // Characters that mean something in TeX, written so they print as themselves.
        public static string Escape(string text) {
            var b = new StringBuilder();
            foreach (char c in text ?? "") {
                switch (c) {
                    case '{': b.Append("\\{"); break;
                    case '}': b.Append("\\}"); break;
                    case '#': case '%': case '&': case '_': case '$': b.Append('\\').Append(c); break;
                    case '\\': b.Append("\\backslash "); break;
                    case '^': b.Append("\\hat{}"); break;
                    case '\u2061': case '\u2062': case '\u2063': case '\u200B': break; // invisible function application and times
                    case '\u00A0': b.Append('~'); break;
                    default: b.Append(c); break;
                }
            }
            return b.ToString();
        }
        static string Brace(string tex) { return "{" + tex + "}"; }

        // ---------- MathML ----------
        public static string FromMathMl(HtmlNode math) {
            try { return Ml(math).Trim(); } catch (Exception) { return Escape(math.InnerText); }
        }
        static IEnumerable<HtmlNode> Elements(HtmlNode n) { return n.Children.Where(c => c.Name != null); }
        static string Children(HtmlNode n) { return string.Concat(Elements(n).Select(Ml)); }
        static string Ml(HtmlNode n) {
            if (n.Name == null) return Escape(n.Text.Trim());
            var kids = Elements(n).ToList();
            Func<int, string> k = i => i < kids.Count ? Ml(kids[i]) : "";
            switch (n.Name) {
                case "semantics": {
                    // A TeX annotation is the author's own source: use it as it is.
                    var tex = n.Children.FirstOrDefault(c => c.Name == "annotation" && (c.Attr("encoding") ?? "").IndexOf("tex", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (tex != null && tex.InnerText.Trim().Length > 0) return tex.InnerText.Trim();
                    return kids.Count > 0 ? Ml(kids[0]) : "";
                }
                case "annotation": case "annotation-xml": return "";
                case "mi": {
                    string t = n.InnerText.Trim();
                    if (t.Length > 1) return Named.ContainsKey(t) ? Named[t] + " " : "\\mathrm{" + Escape(t) + "}";
                    return (n.Attr("mathvariant") == "normal" ? "\\mathrm{" + Escape(t) + "}" : Escape(t));
                }
                case "mn": return Escape(n.InnerText.Trim());
                case "mo": {
                    string t = n.InnerText.Trim();
                    return Op(t);
                }
                case "mtext": case "ms": return "\\text{" + n.InnerText.Replace("{", "").Replace("}", "") + "}";
                case "mspace": return "\\,";
                case "msup": return Brace(k(0)) + "^" + Brace(k(1));
                case "msub": return Brace(k(0)) + "_" + Brace(k(1));
                case "msubsup": return Brace(k(0)) + "_" + Brace(k(1)) + "^" + Brace(k(2));
                case "mfrac": return (n.Attr("linethickness") == "0" || n.Attr("linethickness") == "0px" ? "\\binom" : "\\frac") + Brace(k(0)) + Brace(k(1));
                case "msqrt": return "\\sqrt" + Brace(Children(n));
                case "mroot": return "\\sqrt[" + k(1) + "]" + Brace(k(0));
                case "mover": {
                    string over = kids.Count > 1 ? kids[1].InnerText.Trim() : "";
                    string accent = Accent(over);
                    if (accent != null) return accent + Brace(k(0));
                    return IsBig(kids) ? k(0) + "\\limits^" + Brace(k(1)) : "\\overset" + Brace(k(1)) + Brace(k(0));
                }
                case "munder": {
                    string under = kids.Count > 1 ? kids[1].InnerText.Trim() : "";
                    if (under == "_" || under == "¯" || under == "‾") return "\\underline" + Brace(k(0));
                    if (under == "⏟") return "\\underbrace" + Brace(k(0));
                    return IsBig(kids) ? k(0) + "\\limits_" + Brace(k(1)) : "\\underset" + Brace(k(1)) + Brace(k(0));
                }
                case "munderover": return k(0) + "\\limits_" + Brace(k(1)) + "^" + Brace(k(2));
                case "mfenced": {
                    string open = n.Attr("open") ?? "(", close = n.Attr("close") ?? ")", sep = n.Attr("separators") ?? ",";
                    return "\\left" + Fence(open) + string.Join(sep.Length > 0 ? sep.Substring(0, 1) : "", kids.Select(Ml)) + "\\right" + Fence(close);
                }
                case "mtable": {
                    var rows = kids.Where(r => r.Name == "mtr" || r.Name == "mlabeledtr").Select(r => string.Join(" & ", Elements(r).Where(c => c.Name == "mtd").Select(c => Children(c))));
                    return "\\begin{matrix}" + string.Join(" \\\\ ", rows) + "\\end{matrix}";
                }
                case "menclose": return (n.Attr("notation") ?? "").Contains("box") ? "\\boxed" + Brace(Children(n)) : Children(n);
                case "mphantom": return "\\phantom" + Brace(Children(n));
                case "mstyle": case "mrow": case "mpadded": case "math": case "merror": case "maction": default: return Children(n);
            }
        }
        static bool IsBig(List<HtmlNode> kids) { return kids.Count > 0 && kids[0].Name == "mo" && Named.ContainsKey(kids[0].InnerText.Trim()); }
        static string Accent(string mark) {
            switch (mark) {
                case "^": case "ˆ": case "\u0302": return "\\hat";
                case "~": case "˜": case "\u0303": return "\\tilde";
                case "¯": case "‾": case "_": case "\u0304": case "\u0305": return "\\overline";
                case "→": case "\u20D7": return "\\vec";
                case "˙": case "\u0307": return "\\dot";
                case "¨": case "\u0308": return "\\ddot";
                case "ˇ": case "\u030C": return "\\check";
                case "⏞": return "\\overbrace";
            }
            return null;
        }
        static string Fence(string d) {
            if (string.IsNullOrEmpty(d)) return ".";
            if (d == "{") return "\\{"; if (d == "}") return "\\}";
            if (d == "‖") return "\\|";
            if (d == "⟨" || d == "〈") return "\\langle"; if (d == "⟩" || d == "〉") return "\\rangle";
            if (d == "⌈") return "\\lceil"; if (d == "⌉") return "\\rceil"; if (d == "⌊") return "\\lfloor"; if (d == "⌋") return "\\rfloor";
            return d;
        }

        // ---------- OMML (Word) ----------
        static string Local(XElement e) { return e.Name.LocalName; }
        static XElement Child(XElement e, string name) { return e == null ? null : e.Elements().FirstOrDefault(x => Local(x) == name); }
        static string Val(XElement e) {
            if (e == null) return null;
            var a = e.Attributes().FirstOrDefault(x => x.Name.LocalName == "val");
            return a == null ? null : a.Value;
        }
        static string Prop(XElement e, string pr, string name) { return Val(Child(Child(e, pr), name)); }

        public static string FromOmml(XElement math) {
            try { return O(math).Trim(); } catch (Exception) { return Escape(math.Value); }
        }
        static string All(XElement e) { return e == null ? "" : string.Concat(e.Elements().Select(O)); }
        static string O(XElement e) {
            switch (Local(e)) {
                case "oMathPara": return string.Join(" \\\\ ", e.Elements().Where(x => Local(x) == "oMath").Select(O));
                case "oMath": case "e": case "num": case "den": case "sup": case "sub": case "deg": case "lim": case "fName": case "box": case "borderBox": return All(e);
                case "r": {
                    var t = e.Elements().Where(x => Local(x) == "t").Select(x => x.Value);
                    string text = string.Concat(t);
                    bool plain = Prop(e, "rPr", "nor") != null || Val(Child(Child(e, "rPr"), "sty")) == "p";
                    if (text.Length > 1 && text.All(char.IsLetter) && plain) return "\\mathrm{" + Escape(text) + "}";
                    return string.Concat(text.Select(c => Op(c.ToString())));
                }
                case "f": {
                    string type = Prop(e, "fPr", "type");
                    string num = All(Child(e, "num")), den = All(Child(e, "den"));
                    if (type == "noBar") return "\\binom{" + num + "}{" + den + "}";
                    if (type == "lin" || type == "skw") return "{" + num + "}/{" + den + "}";
                    return "\\frac{" + num + "}{" + den + "}";
                }
                case "sSup": return Brace(All(Child(e, "e"))) + "^" + Brace(All(Child(e, "sup")));
                case "sSub": return Brace(All(Child(e, "e"))) + "_" + Brace(All(Child(e, "sub")));
                case "sSubSup": return Brace(All(Child(e, "e"))) + "_" + Brace(All(Child(e, "sub"))) + "^" + Brace(All(Child(e, "sup")));
                case "sPre": return "{}_" + Brace(All(Child(e, "sub"))) + "^" + Brace(All(Child(e, "sup"))) + Brace(All(Child(e, "e")));
                case "rad": {
                    string deg = All(Child(e, "deg"));
                    bool hide = Prop(e, "radPr", "degHide") == "1" || Prop(e, "radPr", "degHide") == "on" || deg.Trim().Length == 0;
                    return "\\sqrt" + (hide ? "" : "[" + deg + "]") + Brace(All(Child(e, "e")));
                }
                case "nary": {
                    string chr = Prop(e, "naryPr", "chr") ?? "∫";
                    string sub = All(Child(e, "sub")), sup = All(Child(e, "sup"));
                    string limits = Prop(e, "naryPr", "limLoc") == "undOvr" ? "\\limits" : "";
                    return Op(chr).TrimEnd() + limits + (sub.Length > 0 ? "_" + Brace(sub) : "") + (sup.Length > 0 ? "^" + Brace(sup) : "") + " " + All(Child(e, "e"));
                }
                case "d": {
                    var pr = Child(e, "dPr");
                    string beg = Val(Child(pr, "begChr")) ?? "(", end = Val(Child(pr, "endChr")) ?? ")", sep = Val(Child(pr, "sepChr")) ?? "|";
                    var parts = e.Elements().Where(x => Local(x) == "e").Select(All);
                    return "\\left" + Fence(beg) + string.Join(" " + Op(sep) + " ", parts) + "\\right" + Fence(end);
                }
                case "func": {
                    string name = All(Child(e, "fName")).Trim();
                    if (name.StartsWith("\\mathrm{")) name = "\\operatorname{" + name.Substring(8);
                    return name + " " + All(Child(e, "e"));
                }
                case "acc": {
                    string chr = Prop(e, "accPr", "chr") ?? "\u0302";
                    return (Accent(chr) ?? "\\hat") + Brace(All(Child(e, "e")));
                }
                case "bar": return (Prop(e, "barPr", "pos") == "bot" ? "\\underline" : "\\overline") + Brace(All(Child(e, "e")));
                case "groupChr": {
                    string chr = Prop(e, "groupChrPr", "chr") ?? "⏟";
                    bool top = Prop(e, "groupChrPr", "pos") == "top";
                    if (chr == "⏟" || chr == "⏞") return (top ? "\\overbrace" : "\\underbrace") + Brace(All(Child(e, "e")));
                    return (top ? "\\overset" : "\\underset") + Brace(Op(chr)) + Brace(All(Child(e, "e")));
                }
                case "limLow": return All(Child(e, "e")) + "_" + Brace(All(Child(e, "lim")));
                case "limUpp": return "\\overset" + Brace(All(Child(e, "lim"))) + Brace(All(Child(e, "e")));
                case "m": {
                    var rows = e.Elements().Where(x => Local(x) == "mr").Select(r => string.Join(" & ", r.Elements().Where(x => Local(x) == "e").Select(All)));
                    return "\\begin{matrix}" + string.Join(" \\\\ ", rows) + "\\end{matrix}";
                }
                case "eqArr": {
                    var rows = e.Elements().Where(x => Local(x) == "e").Select(All);
                    return "\\begin{aligned}" + string.Join(" \\\\ ", rows.Select(r => r.Replace("&", "&"))) + "\\end{aligned}";
                }
                case "phant": return "\\phantom" + Brace(All(Child(e, "e")));
                case "rPr": case "fPr": case "radPr": case "naryPr": case "dPr": case "accPr": case "barPr": case "funcPr": case "sSupPr": case "sSubPr": case "sSubSupPr":
                case "mPr": case "eqArrPr": case "limLowPr": case "limUppPr": case "groupChrPr": case "ctrlPr": case "boxPr": case "borderBoxPr": case "oMathParaPr": case "sPrePr": case "phantPr":
                    return "";
            }
            return All(e);
        }
    }
}
