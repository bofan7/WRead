using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WRead {
    // Measures and draws for the formula layout; one per platform (MathView.cs on Windows).
    public interface IMathDevice {
        // Advance width, and ink height above and below the baseline, of text in the math font or the body text font.
        void Measure(string text, double size, bool textFont, out double width, out double ascent, out double descent);
        // Draws text with its baseline at (x, baseline), stretched about that point.
        void Text(string text, double size, bool textFont, double x, double baseline, double scaleX, double scaleY);
        void Rule(double x, double top, double width, double height);
        void Line(double x1, double y1, double x2, double y2, double thickness);
    }

    // TeX math typeset in boxes, following TeX's rules closely enough for reading: fractions, scripts, roots,
    // big operators with limits, stretchy delimiters, accents, matrices and cases, font styles and spacing.
    public static class TexMath {
        public abstract class Box {
            public double W, A, D;
            public abstract void Draw(IMathDevice dev, double x, double baseline);
        }
        sealed class Glyph : Box {
            public string Text; public double Size, ScaleX = 1, ScaleY = 1; public bool TextFont;
            public override void Draw(IMathDevice dev, double x, double b) { dev.Text(Text, Size, TextFont, x, b, ScaleX, ScaleY); }
        }
        sealed class Row : Box {
            public readonly List<KeyValuePair<Box, double[]>> Items = new List<KeyValuePair<Box, double[]>>(); // box, {dx, dy}
            public void Add(Box b, double dx, double dy) { Items.Add(new KeyValuePair<Box, double[]>(b, new[] { dx, dy })); }
            public override void Draw(IMathDevice dev, double x, double b) { foreach (var i in Items) i.Key.Draw(dev, x + i.Value[0], b + i.Value[1]); }
        }
        sealed class Space : Box { public override void Draw(IMathDevice dev, double x, double b) { } }
        sealed class RuleBox : Box {
            public double Top, Height;
            public override void Draw(IMathDevice dev, double x, double b) { dev.Rule(x, b + Top, W, Height); }
        }
        sealed class Lines : Box {
            public readonly List<double[]> Segments = new List<double[]>(); // x1, y1, x2, y2, thickness (y relative to baseline)
            public override void Draw(IMathDevice dev, double x, double b) { foreach (var s in Segments) dev.Line(x + s[0], b + s[1], x + s[2], b + s[3], s[4]); }
        }

        // ---------- Parse tree ----------
        enum Kind { Ord, Op, Bin, Rel, Open, Close, Punct, Inner }
        class Node { public Kind Class = Kind.Ord; public Node Sup, Sub; public bool Limits, NoLimits; }
        sealed class Sym : Node { public string Text; public bool Upright, TextFont; public bool Large; public bool Integral; }
        sealed class Group : Node { public List<Node> Items = new List<Node>(); public int Style = -1; }
        sealed class Frac : Node { public Node Num, Den; public bool Line = true; public int Style = -1; public string Left, Right; }
        sealed class Root : Node { public Node Body, Index; }
        sealed class Fenced : Node { public string Left, Right; public Node Body; public double Fixed; }
        sealed class Accent : Node { public Node Body; public string Mark; public bool Under, Wide, Rule; }
        sealed class Stack : Node { public Node Body, Over, Under; }
        sealed class Matrix : Node { public List<List<Node>> Rows = new List<List<Node>>(); public string Align = "c"; public string Left, Right; public double ColumnGap = 1; public bool Pairs; }
        sealed class Gap : Node { public double Em; }
        sealed class Framed : Node { public Node Body; public bool Phantom; }

        // ---------- Symbols ----------
        static readonly Dictionary<string, string[]> Symbols = new Dictionary<string, string[]>();
        static readonly HashSet<string> Functions = new HashSet<string> { "sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "coth",
            "log", "ln", "lg", "exp", "deg", "arg", "dim", "hom", "ker", "Pr", "det", "gcd", "lim", "liminf", "limsup", "max", "min", "sup", "inf", "mod" };
        static readonly HashSet<string> LimitFunctions = new HashSet<string> { "lim", "liminf", "limsup", "max", "min", "sup", "inf", "det", "gcd", "Pr" };
        static TexMath() {
            const string table =
                "alpha α O|beta β O|gamma γ O|delta δ O|epsilon ϵ O|varepsilon ε O|zeta ζ O|eta η O|theta θ O|vartheta ϑ O|iota ι O|kappa κ O|lambda λ O|mu μ O|nu ν O|xi ξ O|"
                + "omicron ο O|pi π O|varpi ϖ O|rho ρ O|varrho ϱ O|sigma σ O|varsigma ς O|tau τ O|upsilon υ O|phi ϕ O|varphi φ O|chi χ O|psi ψ O|omega ω O|"
                + "Gamma Γ O|Delta Δ O|Theta Θ O|Lambda Λ O|Xi Ξ O|Pi Π O|Sigma Σ O|Upsilon Υ O|Phi Φ O|Psi Ψ O|Omega Ω O|"
                + "pm ± B|mp ∓ B|times × B|div ÷ B|cdot ⋅ B|ast ∗ B|star ⋆ B|circ ∘ B|bullet ∙ B|cap ∩ B|cup ∪ B|uplus ⊎ B|sqcap ⊓ B|sqcup ⊔ B|vee ∨ B|wedge ∧ B|lor ∨ B|land ∧ B|"
                + "setminus ∖ B|oplus ⊕ B|ominus ⊖ B|otimes ⊗ B|oslash ⊘ B|odot ⊙ B|dagger † B|ddagger ‡ B|amalg ⨿ B|wr ≀ B|triangleleft ◁ B|triangleright ▷ B|bmod mod B|"
                + "leq ≤ R|le ≤ R|geq ≥ R|ge ≥ R|neq ≠ R|ne ≠ R|equiv ≡ R|approx ≈ R|cong ≅ R|sim ∼ R|simeq ≃ R|propto ∝ R|ll ≪ R|gg ≫ R|prec ≺ R|succ ≻ R|preceq ⪯ R|succeq ⪰ R|"
                + "subset ⊂ R|supset ⊃ R|subseteq ⊆ R|supseteq ⊇ R|subsetneq ⊊ R|supsetneq ⊋ R|in ∈ R|ni ∋ R|notin ∉ R|perp ⟂ R|parallel ∥ R|mid ∣ R|nmid ∤ R|vdash ⊢ R|dashv ⊣ R|models ⊨ R|"
                + "asymp ≍ R|doteq ≐ R|bowtie ⋈ R|leqslant ⩽ R|geqslant ⩾ R|lesssim ≲ R|gtrsim ≳ R|triangleq ≜ R|coloneqq ≔ R|"
                + "to → R|rightarrow → R|leftarrow ← R|gets ← R|leftrightarrow ↔ R|Rightarrow ⇒ R|Leftarrow ⇐ R|Leftrightarrow ⇔ R|implies ⟹ R|impliedby ⟸ R|iff ⟺ R|"
                + "longrightarrow ⟶ R|longleftarrow ⟵ R|Longrightarrow ⟹ R|Longleftarrow ⟸ R|longleftrightarrow ⟷ R|mapsto ↦ R|longmapsto ⟼ R|uparrow ↑ R|downarrow ↓ R|"
                + "Uparrow ⇑ R|Downarrow ⇓ R|updownarrow ↕ R|nearrow ↗ R|searrow ↘ R|swarrow ↙ R|nwarrow ↖ R|hookrightarrow ↪ R|hookleftarrow ↩ R|rightleftharpoons ⇌ R|leadsto ⇝ R|"
                + "infty ∞ O|partial ∂ O|nabla ∇ O|forall ∀ O|exists ∃ O|nexists ∄ O|emptyset ∅ O|varnothing ∅ O|aleph ℵ O|hbar ℏ O|ell ℓ O|wp ℘ O|Re ℜ O|Im ℑ O|angle ∠ O|"
                + "triangle △ O|neg ¬ O|lnot ¬ O|top ⊤ O|bot ⊥ O|prime ′ O|surd √ O|flat ♭ O|natural ♮ O|sharp ♯ O|clubsuit ♣ O|diamondsuit ♢ O|heartsuit ♡ O|spadesuit ♠ O|"
                + "degree ° O|checkmark ✓ O|square □ O|blacksquare ■ O|Box □ O|therefore ∴ R|because ∵ R|ldots … I|dots … I|cdots ⋯ I|vdots ⋮ O|ddots ⋱ O|imath ı O|jmath ȷ O|"
                + "colon : P|lbrace { F|rbrace } C|langle ⟨ F|rangle ⟩ C|lceil ⌈ F|rceil ⌉ C|lfloor ⌊ F|rfloor ⌋ C|vert BAR O|Vert ‖ O|lvert BAR F|rvert BAR C|lVert ‖ F|rVert ‖ C|"
                + "sum ∑ L|prod ∏ L|coprod ∐ L|bigcup ⋃ L|bigcap ⋂ L|bigoplus ⨁ L|bigotimes ⨂ L|bigodot ⨀ L|biguplus ⨄ L|bigsqcup ⨆ L|bigvee ⋁ L|bigwedge ⋀ L|"
                + "int ∫ N|iint ∬ N|iiint ∭ N|oint ∮ N|oiint ∯ N|"
                + "backslash ∖ O|S § O|P ¶ O|dag † O|ddag ‡ O|copyright © O|pounds £ O|euro € O|yen ¥ O";
            foreach (string entry in table.Split('|')) {
                var p = entry.Split(' ');
                Symbols[p[0]] = new[] { p[1] == "BAR" ? "|" : p[1], p[2] };
            }
        }
        static Kind ClassOf(char c) {
            if ("+-−±∓×÷⋅∗∘∙∩∪⊕⊗∧∨".IndexOf(c) >= 0) return Kind.Bin;
            if ("=<>≤≥≠≡≈∼≃≅∝≪≫⊂⊃⊆⊇∈∋∉→←↔⇒⇐⇔↦∣∥⟂:".IndexOf(c) >= 0) return Kind.Rel;
            if ("([{⟨⌈⌊".IndexOf(c) >= 0) return Kind.Open;
            if (")]}⟩⌉⌋".IndexOf(c) >= 0) return Kind.Close;
            if (",;".IndexOf(c) >= 0) return Kind.Punct;
            return Kind.Ord;
        }

        // ---------- Parser ----------
        sealed class Parser {
            readonly string s; int i;
            public Parser(string text) { s = text; }
            string font = "it";

            void SkipSpace() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
            string Command() {
                int start = ++i;
                if (i < s.Length && !char.IsLetter(s[i])) { i++; return s.Substring(start, 1); }
                while (i < s.Length && char.IsLetter(s[i])) i++;
                return s.Substring(start, i - start);
            }
            // A braced argument as raw text, or one token.
            string Raw() {
                SkipSpace();
                if (i >= s.Length) return "";
                if (s[i] == '{') {
                    int depth = 0, start = i + 1;
                    for (; i < s.Length; i++) { if (s[i] == '\\') { i++; continue; } if (s[i] == '{') depth++; else if (s[i] == '}' && --depth == 0) { i++; return s.Substring(start, i - 1 - start); } }
                    return s.Substring(start);
                }
                if (s[i] == '\\') { int st = i; Command(); return s.Substring(st, i - st); }
                return s[i++].ToString();
            }
            string Optional() {
                SkipSpace();
                if (i >= s.Length || s[i] != '[') return null;
                int depth = 0, start = i + 1;
                for (; i < s.Length; i++) { if (s[i] == '{') depth++; else if (s[i] == '}') depth--; else if (s[i] == ']' && depth == 0) { i++; return s.Substring(start, i - 1 - start); } }
                return null;
            }
            Node Sub(string text, string withFont) {
                var p = new Parser(text) { font = withFont ?? font };
                return p.List(null);
            }
            Node Arg() { return Sub(Raw(), null); }

            public Group List(string stop) {
                var g = new Group();
                while (true) {
                    SkipSpace();
                    if (i >= s.Length) break;
                    char c = s[i];
                    if (c == '}') { i++; continue; } // stray
                    if (stop != null && c == '\\' && Peek(stop)) break;
                    if (c == '&' || (c == '\\' && i + 1 < s.Length && s[i + 1] == '\\')) {
                        if (stop == "cell") break;
                        i += c == '&' ? 1 : 2; continue;
                    }
                    if (c == '^' || c == '_') {
                        i++;
                        var target = g.Items.Count > 0 ? g.Items[g.Items.Count - 1] : null;
                        if (target == null || (c == '^' ? target.Sup != null : target.Sub != null)) { target = new Group(); g.Items.Add(target); }
                        var arg = Atom();
                        if (c == '^') target.Sup = Merge(target.Sup, arg); else target.Sub = Merge(target.Sub, arg);
                        continue;
                    }
                    if (c == '\'') {
                        int n = 0; while (i < s.Length && s[i] == '\'') { n++; i++; }
                        var target = g.Items.Count > 0 ? g.Items[g.Items.Count - 1] : new Group();
                        if (g.Items.Count == 0) g.Items.Add(target);
                        target.Sup = Merge(new Sym { Text = new string('′', n), Upright = true }, target.Sup);
                        continue;
                    }
                    var node = Atom();
                    if (node == null) continue;
                    if (node is Gap && ((Gap)node).Em < -50) { g.Style = (int)(-((Gap)node).Em - 100); continue; } // style switch
                    if (node is Sym && ((Sym)node).Text == "\u0000limits") { if (g.Items.Count > 0) g.Items[g.Items.Count - 1].Limits = true; continue; }
                    if (node is Sym && ((Sym)node).Text == "\u0000nolimits") { if (g.Items.Count > 0) g.Items[g.Items.Count - 1].NoLimits = true; continue; }
                    g.Items.Add(node);
                }
                return g;
            }
            static Node Merge(Node a, Node b) {
                if (a == null) return b;
                if (b == null) return a;
                var g = new Group(); g.Items.Add(a); g.Items.Add(b); return g;
            }
            bool Peek(string word) {
                if (word == "cell") return false;
                return string.CompareOrdinal(s, i, word, 0, word.Length) == 0 && (i + word.Length >= s.Length || !char.IsLetter(s[i + word.Length]));
            }

            Node Atom() {
                SkipSpace();
                if (i >= s.Length) return null;
                char c = s[i];
                if (c == '{') { string inner = Raw(); return Sub(inner, null); }
                if (c == '\\') return Control();
                i++;
                if (char.IsHighSurrogate(c) && i < s.Length) return new Sym { Text = c.ToString() + s[i++], Upright = true };
                if (c == '~') return new Gap { Em = .33 };
                if (char.IsLetter(c) && c < 128) return new Sym { Text = Styled(c, font), Upright = font != "it" || true };
                if (char.IsDigit(c)) return new Sym { Text = Styled(c, font == "it" ? "rm" : font), Upright = true };
                if (c == '-') return new Sym { Text = "−", Class = Kind.Bin, Upright = true };
                if (c == '*') return new Sym { Text = "∗", Class = Kind.Bin, Upright = true };
                // Chinese and other wide characters come from the body font, which has them.
                if (BlockWriter.Wide(c)) return new Sym { Text = c.ToString(), Upright = true, TextFont = true };
                return new Sym { Text = c.ToString(), Class = ClassOf(c), Upright = true };
            }

            Node Control() {
                string name = Command();
                string[] sym;
                switch (name) {
                    case "frac": case "dfrac": case "tfrac": case "cfrac": {
                        var f = new Frac { Num = Arg(), Den = Arg() };
                        if (name == "dfrac" || name == "cfrac") f.Style = 0; else if (name == "tfrac") f.Style = 1;
                        return f;
                    }
                    case "binom": case "dbinom": case "tbinom": return new Frac { Num = Arg(), Den = Arg(), Line = false, Left = "(", Right = ")", Style = name == "dbinom" ? 0 : name == "tbinom" ? 1 : -1 };
                    case "over": case "choose": return new Sym { Text = "/", Upright = true };
                    case "sqrt": { string index = Optional(); return new Root { Index = index == null ? null : Sub(index, null), Body = Arg() }; }
                    case "left": {
                        string l = Delimiter();
                        var body = List("\\right");
                        string r = ".";
                        if (Peek("\\right")) { i += 6; r = Delimiter(); }
                        return new Fenced { Left = l, Right = r, Body = body, Class = Kind.Inner };
                    }
                    case "right": Delimiter(); return null;
                    case "middle": return new Sym { Text = Delimiter(), Class = Kind.Rel, Upright = true };
                    case "big": case "bigl": case "bigr": case "bigm": case "Big": case "Bigl": case "Bigr": case "Bigm":
                    case "bigg": case "biggl": case "biggr": case "Bigg": case "Biggl": case "Biggr": {
                        double size = name.StartsWith("Bigg") ? 3 : name.StartsWith("bigg") ? 2.4 : name.StartsWith("Big") ? 1.8 : 1.2;
                        string d = Delimiter();
                        var k = name.EndsWith("l") ? Kind.Open : name.EndsWith("r") ? Kind.Close : name.EndsWith("m") ? Kind.Rel : Kind.Ord;
                        return new Fenced { Left = d, Right = ".", Body = null, Fixed = size, Class = k };
                    }
                    case "text": case "textrm": case "textnormal": case "mbox": case "textup": case "hbox": return new Sym { Text = Raw(), Upright = true, TextFont = true };
                    case "textbf": return new Sym { Text = Raw(), Upright = true, TextFont = true };
                    case "textit": case "emph": return new Sym { Text = Raw(), Upright = true, TextFont = true };
                    case "mathrm": case "rm": case "mathup": return FontGroup("rm");
                    case "mathit": case "it": return FontGroup("it");
                    case "mathbf": case "bf": case "bm": case "boldsymbol": return FontGroup(name == "boldsymbol" || name == "bm" ? "bi" : "bf");
                    case "mathbb": case "Bbb": return FontGroup("bb");
                    case "mathcal": case "cal": case "mathscr": return FontGroup("cal");
                    case "mathfrak": return FontGroup("frak");
                    case "mathsf": return FontGroup("sf");
                    case "mathtt": case "texttt": return FontGroup("tt");
                    case "operatorname": case "operatorname*": {
                        var op = new Sym { Text = Raw(), Upright = true, Class = Kind.Op };
                        if (i < s.Length && s[i] == '*') i++;
                        return op;
                    }
                    case "mathop": { var a = Arg(); a.Class = Kind.Op; return a; }
                    case "mathrel": { var a = Arg(); a.Class = Kind.Rel; return a; }
                    case "mathbin": { var a = Arg(); a.Class = Kind.Bin; return a; }
                    case "mathord": return Arg();
                    case "limits": return new Sym { Text = "\u0000limits" };
                    case "nolimits": return new Sym { Text = "\u0000nolimits" };
                    case "displaystyle": return new Gap { Em = -100 };
                    case "textstyle": return new Gap { Em = -101 };
                    case "scriptstyle": return new Gap { Em = -102 };
                    case "scriptscriptstyle": return new Gap { Em = -103 };
                    case ",": case "thinspace": return new Gap { Em = 3 / 18.0 };
                    case ":": case ">": case "medspace": return new Gap { Em = 4 / 18.0 };
                    case ";": case "thickspace": return new Gap { Em = 5 / 18.0 };
                    case "!": case "negthinspace": return new Gap { Em = -3 / 18.0 };
                    case " ": return new Gap { Em = .33 };
                    case "quad": return new Gap { Em = 1 };
                    case "qquad": return new Gap { Em = 2 };
                    case "enspace": return new Gap { Em = .5 };
                    case "hspace": case "hspace*": case "kern": case "mkern": case "mspace": Raw(); return new Gap { Em = 1 };
                    case "hat": case "widehat": return new Accent { Body = Arg(), Mark = "ˆ", Wide = name == "widehat" };
                    case "check": return new Accent { Body = Arg(), Mark = "ˇ" };
                    case "tilde": case "widetilde": return new Accent { Body = Arg(), Mark = "˜", Wide = name == "widetilde" };
                    case "acute": return new Accent { Body = Arg(), Mark = "´" };
                    case "grave": return new Accent { Body = Arg(), Mark = "`" };
                    case "dot": return new Accent { Body = Arg(), Mark = "˙" };
                    case "ddot": return new Accent { Body = Arg(), Mark = "¨" };
                    case "breve": return new Accent { Body = Arg(), Mark = "˘" };
                    case "vec": return new Accent { Body = Arg(), Mark = "→" };
                    case "bar": case "overline": return new Accent { Body = Arg(), Rule = true, Wide = name == "overline" };
                    case "underline": return new Accent { Body = Arg(), Rule = true, Under = true, Wide = true };
                    case "overrightarrow": case "vv": return new Accent { Body = Arg(), Mark = "→", Wide = true };
                    case "overleftarrow": return new Accent { Body = Arg(), Mark = "←", Wide = true };
                    case "overbrace": return new Accent { Body = Arg(), Mark = "⏞", Wide = true, Limits = true, Class = Kind.Op };
                    case "underbrace": return new Accent { Body = Arg(), Mark = "⏟", Wide = true, Under = true, Limits = true, Class = Kind.Op };
                    case "overset": case "stackrel": { var over = Arg(); return new Stack { Over = over, Body = Arg(), Class = Kind.Rel }; }
                    case "underset": { var under = Arg(); return new Stack { Under = under, Body = Arg() }; }
                    case "boxed": case "fbox": return new Framed { Body = Arg() };
                    case "phantom": case "hphantom": case "vphantom": return new Framed { Body = Arg(), Phantom = true };
                    case "color": Raw(); return null;
                    case "textcolor": case "colorbox": Raw(); return Arg();
                    case "label": case "tag": case "ref": case "eqref": Raw(); return null;
                    case "nonumber": case "notag": case "displaylimits": case "nobreak": case "allowbreak": case "relax": return null;
                    case "not": {
                        var next = Atom() as Sym;
                        if (next == null) return new Sym { Text = "/", Upright = true };
                        next.Text = next.Text + "\u0338"; next.Class = Kind.Rel; return next;
                    }
                    case "pmod": { var g = new Group(); g.Items.Add(new Gap { Em = .5 }); g.Items.Add(new Sym { Text = "(mod", Upright = true }); g.Items.Add(new Gap { Em = .3 }); g.Items.Add(Arg()); g.Items.Add(new Sym { Text = ")", Upright = true }); return g; }
                    case "begin": return Environment(Raw());
                    case "end": Raw(); return null;
                    case "{": return new Sym { Text = "{", Class = Kind.Open, Upright = true };
                    case "}": return new Sym { Text = "}", Class = Kind.Close, Upright = true };
                    case "|": return new Sym { Text = "‖", Upright = true };
                    case "\\": return null;
                    case "$": case "%": case "#": case "&": case "_": return new Sym { Text = name, Upright = true };
                }
                if (Symbols.TryGetValue(name, out sym)) {
                    var k = sym[1];
                    var node = new Sym { Text = sym[0], Upright = true };
                    if (k == "B") node.Class = Kind.Bin; else if (k == "R") node.Class = Kind.Rel; else if (k == "P") node.Class = Kind.Punct;
                    else if (k == "F") node.Class = Kind.Open; else if (k == "C") node.Class = Kind.Close; else if (k == "I") node.Class = Kind.Inner;
                    else if (k == "L") { node.Class = Kind.Op; node.Large = true; }
                    else if (k == "N") { node.Class = Kind.Op; node.Large = true; node.Integral = true; }
                    if (sym[0] == "mod") node.TextFont = false;
                    return node;
                }
                if (Functions.Contains(name)) return new Sym { Text = name, Upright = true, Class = Kind.Op, Limits = LimitFunctions.Contains(name) };
                // An unknown command shows its name, so nothing silently disappears.
                return new Sym { Text = name, Upright = true };
            }
            Node FontGroup(string f) { return Sub(Raw(), f); }
            string Delimiter() {
                SkipSpace();
                if (i >= s.Length) return ".";
                if (s[i] == '\\') {
                    string n = Command();
                    string[] sym;
                    if (n == "{" || n == "lbrace") return "{"; if (n == "}" || n == "rbrace") return "}";
                    if (n == "|" || n == "Vert") return "‖";
                    if (n == "vert") return "|";
                    if (Symbols.TryGetValue(n, out sym)) return sym[0];
                    return ".";
                }
                return s[i++].ToString();
            }

            Node Environment(string name) {
                string env = name.TrimEnd('*');
                var m = new Matrix();
                switch (env) {
                    case "pmatrix": m.Left = "("; m.Right = ")"; break;
                    case "bmatrix": m.Left = "["; m.Right = "]"; break;
                    case "Bmatrix": m.Left = "{"; m.Right = "}"; break;
                    case "vmatrix": m.Left = "|"; m.Right = "|"; break;
                    case "Vmatrix": m.Left = "‖"; m.Right = "‖"; break;
                    case "cases": case "dcases": m.Left = "{"; m.Right = "."; m.Align = "ll"; break;
                    case "rcases": m.Left = "."; m.Right = "}"; m.Align = "ll"; break;
                    case "aligned": case "align": case "alignat": case "split": case "eqnarray": case "flalign": m.Pairs = true; m.ColumnGap = 0; if (env == "alignat") Raw(); break;
                    case "gathered": case "gather": case "multline": m.Align = "c"; break;
                    case "array": case "tabular": m.Align = new string(Raw().Where(ch => ch == 'l' || ch == 'c' || ch == 'r').ToArray()); if (m.Align.Length == 0) m.Align = "c"; break;
                    case "smallmatrix": case "matrix": break;
                }
                string end = "\\end";
                var row = new List<Node>();
                while (i < s.Length) {
                    var cell = new Parser(s) { font = font };
                    cell.i = i;
                    var content = cell.Cell(end);
                    i = cell.i;
                    row.Add(content);
                    if (i >= s.Length) break;
                    if (s[i] == '&') { i++; continue; }
                    if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] == '\\') { i += 2; Optional(); m.Rows.Add(row); row = new List<Node>(); continue; }
                    if (Peek(end)) { i += end.Length; Raw(); break; }
                    i++;
                }
                if (row.Count > 0 && !(row.Count == 1 && row[0] is Group && ((Group)row[0]).Items.Count == 0)) m.Rows.Add(row);
                if (m.Rows.Count == 0) m.Rows.Add(new List<Node> { new Group() });
                return m;
            }
            // One matrix cell: up to &, \\ or \end, with nested environments kept whole.
            Group Cell(string end) {
                var g = new Group();
                while (true) {
                    SkipSpace();
                    if (i >= s.Length) break;
                    if (s[i] == '&') break;
                    if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] == '\\') break;
                    if (Peek(end)) break;
                    int before = i;
                    var inner = List2();
                    if (inner != null) g.Items.Add(inner);
                    if (i == before) i++;
                }
                return g;
            }
            // The next item of a cell, with its scripts.
            Node List2() {
                char c = s[i];
                if (c == '^' || c == '_' || c == '\'') {
                    // Scripts in a cell attach to a group holding what came before; handled by parsing the cell as one list.
                    i++;
                    var arg = c == '\'' ? new Sym { Text = "′", Upright = true } : Atom();
                    return new Group { Sup = c == '_' ? null : arg, Sub = c == '_' ? arg : null };
                }
                var node = Atom();
                SkipSpace();
                while (node != null && i < s.Length && (s[i] == '^' || s[i] == '_' || s[i] == '\'')) {
                    char k = s[i++];
                    if (k == '\'') { node.Sup = Merge(new Sym { Text = "′", Upright = true }, node.Sup); continue; }
                    var arg = Atom();
                    if (k == '^') node.Sup = Merge(node.Sup, arg); else node.Sub = Merge(node.Sub, arg);
                    SkipSpace();
                }
                return node;
            }
        }

        // Letters and digits in a math alphabet (Unicode's mathematical letters, which the math font has).
        static string Styled(char c, string font) {
            bool upper = c >= 'A' && c <= 'Z', lower = c >= 'a' && c <= 'z', digit = c >= '0' && c <= '9';
            int n = upper ? c - 'A' : lower ? c - 'a' : digit ? c - '0' : -1;
            if (n < 0) return c.ToString();
            switch (font) {
                case "rm": return c.ToString();
                case "it":
                    if (digit) return c.ToString();
                    if (c == 'h') return "\u210E";
                    return char.ConvertFromUtf32((upper ? 0x1D434 : 0x1D44E) + n);
                case "bf": return char.ConvertFromUtf32(digit ? 0x1D7CE + n : (upper ? 0x1D400 : 0x1D41A) + n);
                case "bi": return digit ? char.ConvertFromUtf32(0x1D7CE + n) : char.ConvertFromUtf32((upper ? 0x1D468 : 0x1D482) + n);
                case "sf": return char.ConvertFromUtf32(digit ? 0x1D7E2 + n : (upper ? 0x1D5A0 : 0x1D5BA) + n);
                case "tt": return char.ConvertFromUtf32(digit ? 0x1D7F6 + n : (upper ? 0x1D670 : 0x1D68A) + n);
                case "bb": {
                    if (digit) return char.ConvertFromUtf32(0x1D7D8 + n);
                    if (!upper) return char.ConvertFromUtf32(0x1D552 + n);
                    string special = "C\u2102H\u210DN\u2115P\u2119Q\u211AR\u211DZ\u2124";
                    int k = special.IndexOf(c);
                    return k >= 0 && k % 2 == 0 ? special[k + 1].ToString() : char.ConvertFromUtf32(0x1D538 + n);
                }
                case "cal": {
                    if (!upper) return lower ? char.ConvertFromUtf32(0x1D4B6 + n) : c.ToString();
                    string special = "B\u212CE\u2130F\u2131H\u210BI\u2110L\u2112M\u2133R\u211B";
                    int k = special.IndexOf(c);
                    return k >= 0 && k % 2 == 0 ? special[k + 1].ToString() : char.ConvertFromUtf32(0x1D49C + n);
                }
                case "frak": {
                    if (digit) return c.ToString();
                    if (lower) return char.ConvertFromUtf32(0x1D51E + n);
                    string special = "C\u212DH\u210CI\u2111R\u211CZ\u2128";
                    int k = special.IndexOf(c);
                    return k >= 0 && k % 2 == 0 ? special[k + 1].ToString() : char.ConvertFromUtf32(0x1D504 + n);
                }
            }
            return c.ToString();
        }

        // ---------- Layout ----------
        // Styles: 0 display, 1 text, 2 script, 3 scriptscript.
        static double Scale(int style) { return style <= 1 ? 1 : style == 2 ? .7 : .5; }
        static int Script(int style) { return style <= 1 ? 2 : 3; }
        static int Smaller(int style) { return style == 0 ? 1 : style == 1 ? 2 : 3; }

        public static Box Layout(string tex, bool display, double size, IMathDevice device) {
            var tree = new Parser(tex).List(null);
            return new Layouter(device, size).Node(tree, display ? 0 : 1);
        }

        sealed class Layouter {
            readonly IMathDevice dev;
            readonly double em;
            public Layouter(IMathDevice d, double size) { dev = d; em = size; }
            double Axis(int style) { return .25 * em * Scale(style); }
            double Thick(int style) { return Math.Max(.6, .05 * em * Scale(style)); }

            Glyph Text(string text, double size, bool textFont) {
                double w, a, d;
                dev.Measure(text, size, textFont, out w, out a, out d);
                // Letters of one line share their height, so scripts and fractions line up.
                return new Glyph { Text = text, Size = size, TextFont = textFont, W = w, A = Math.Max(a, size * .45), D = Math.Max(d, 0) };
            }

            public Box Node(Node n, int style) {
                Box b = Nucleus(n, style);
                if (n.Sup == null && n.Sub == null) return b;
                var sym = n as Sym;
                bool limits = (n.Limits || sym != null && sym.Large && !sym.Integral && style == 0) && !n.NoLimits;
                if (n is Accent && ((Accent)n).Limits) limits = true;
                return limits ? WithLimits(b, n.Sup, n.Sub, style) : WithScripts(b, n.Sup, n.Sub, style, sym != null && sym.Integral);
            }

            Box Nucleus(Node n, int style) {
                double size = em * Scale(style);
                var sym = n as Sym;
                if (sym != null) {
                    if (sym.Large) {
                        double big = style == 0 ? (sym.Integral ? 2.0 : 1.55) : (sym.Integral ? 1.35 : 1.15);
                        var g = Text(sym.Text, size * big, false);
                        // Big operators sit centred on the axis.
                        double shift = (g.A - g.D) / 2 - Axis(style);
                        var row = new Row { W = g.W + (sym.Integral ? size * .1 : 0), A = g.A - shift, D = g.D + shift };
                        row.Add(g, 0, shift);
                        return row;
                    }
                    if (sym.Text.Length == 0) return new Space { W = 0, A = 0, D = 0 };
                    return Text(sym.Text, size, sym.TextFont || ContainsWide(sym.Text));
                }
                var group = n as Group;
                if (group != null) return List(group.Items, group.Style >= 0 ? group.Style : style);
                var frac = n as Frac;
                if (frac != null) return Fraction(frac, frac.Style >= 0 ? frac.Style : style);
                var root = n as Root;
                if (root != null) return Radical(root, style);
                var fenced = n as Fenced;
                if (fenced != null) return Fence(fenced, style);
                var accent = n as Accent;
                if (accent != null) return Accented(accent, style);
                var stack = n as Stack;
                if (stack != null) return WithLimits(Node(stack.Body, style), stack.Over, stack.Under, style);
                var matrix = n as Matrix;
                if (matrix != null) return Grid(matrix, style);
                var gap = n as Gap;
                if (gap != null) return new Space { W = gap.Em * size };
                var framed = n as Framed;
                if (framed != null) {
                    var inner = Node(framed.Body, style);
                    if (framed.Phantom) return new Space { W = inner.W, A = inner.A, D = inner.D };
                    double pad = size * .25, t = Thick(style);
                    var row = new Row { W = inner.W + 2 * pad, A = inner.A + pad, D = inner.D + pad };
                    row.Add(inner, pad, 0);
                    var lines = new Lines { W = row.W };
                    lines.Segments.Add(new[] { 0, -row.A, row.W, -row.A, t }); lines.Segments.Add(new[] { 0, row.D, row.W, row.D, t });
                    lines.Segments.Add(new[] { 0, -row.A, 0, row.D, t }); lines.Segments.Add(new[] { row.W, -row.A, row.W, row.D, t });
                    row.Add(lines, 0, 0);
                    return row;
                }
                return new Space();
            }
            static bool ContainsWide(string s) { return s.Any(BlockWriter.Wide); }

            // A list of atoms with TeX's spacing between them.
            Box List(List<Node> items, int style) {
                var row = new Row();
                double x = 0;
                Kind? previous = null;
                double size = em * Scale(style);
                for (int k = 0; k < items.Count; k++) {
                    var n = items[k];
                    var kind = n.Class;
                    // A binary operator with nothing to its left (or after another operator) is an ordinary sign.
                    if (kind == Kind.Bin && (previous == null || previous == Kind.Bin || previous == Kind.Rel || previous == Kind.Open || previous == Kind.Punct || previous == Kind.Op)) kind = Kind.Ord;
                    if (kind == Kind.Bin && k + 1 < items.Count && (items[k + 1].Class == Kind.Rel || items[k + 1].Class == Kind.Close || items[k + 1].Class == Kind.Punct)) kind = Kind.Ord;
                    if (kind == Kind.Bin && k == items.Count - 1) kind = Kind.Ord;
                    if (previous != null) x += Spacing(previous.Value, kind, style) * size / 18;
                    var b = Node(n, style);
                    row.Add(b, x, 0);
                    x += b.W;
                    row.A = Math.Max(row.A, b.A); row.D = Math.Max(row.D, b.D);
                    if (!(n is Gap)) previous = kind;
                }
                row.W = Math.Max(0, x);
                return row;
            }
            static readonly int[,] Spaces = {
                // Ord Op Bin Rel Open Close Punct Inner
                { 0, 3, 4, 5, 0, 0, 0, 3 }, // Ord
                { 3, 3, 0, 5, 0, 0, 0, 3 }, // Op
                { 4, 4, 0, 0, 4, 0, 0, 4 }, // Bin
                { 5, 5, 0, 0, 5, 0, 0, 5 }, // Rel
                { 0, 0, 0, 0, 0, 0, 0, 0 }, // Open
                { 0, 3, 4, 5, 0, 0, 0, 3 }, // Close
                { 3, 3, 0, 3, 3, 3, 3, 3 }, // Punct
                { 3, 3, 4, 5, 3, 0, 3, 3 }  // Inner
            };
            static double Spacing(Kind left, Kind right, int style) {
                int mu = Spaces[(int)left, (int)right];
                // In scripts only the thin spaces around operators stay.
                if (style >= 2 && !(mu == 3 && (left == Kind.Op || right == Kind.Op))) return 0;
                return mu;
            }

            Box WithScripts(Box b, Node sup, Node sub, int style, bool integral) {
                double size = em * Scale(style);
                int ss = Script(style);
                double ssize = em * Scale(ss);
                var row = new Row { W = b.W, A = b.A, D = b.D };
                row.Add(b, 0, 0);
                Box up = sup == null ? null : Node(sup, ss), down = sub == null ? null : Node(sub, ss);
                bool simple = b is Glyph;
                double upShift = 0, downShift = 0;
                if (up != null) upShift = Math.Max(Math.Max(size * .38, simple ? 0 : b.A - ssize * .25), up.D + size * .25);
                if (down != null) downShift = Math.Max(Math.Max(size * .16, simple ? 0 : b.D + ssize * .1), down.A - size * .36);
                if (up != null && down != null) {
                    double gap = (upShift - up.D) - (down.A - downShift);
                    if (gap < size * .16) downShift += size * .16 - gap;
                }
                // Scripts of an italic letter or an integral sit a little to the right.
                double kern = integral ? -size * .12 : 0, x = b.W + (simple ? -size * .02 : size * .03);
                double w = 0;
                if (up != null) { row.Add(up, x + (integral ? size * .1 : 0), -upShift); w = Math.Max(w, up.W + (integral ? size * .1 : 0)); row.A = Math.Max(row.A, upShift + up.A); }
                if (down != null) { row.Add(down, x + kern, downShift); w = Math.Max(w, down.W + kern); row.D = Math.Max(row.D, downShift + down.D); }
                row.W = x + w + size * .05;
                return row;
            }

            Box WithLimits(Box b, Node over, Node under, int style) {
                double size = em * Scale(style);
                int ss = Script(style);
                Box up = over == null ? null : Node(over, ss), down = under == null ? null : Node(under, ss);
                double w = Math.Max(b.W, Math.Max(up == null ? 0 : up.W, down == null ? 0 : down.W));
                var row = new Row { W = w, A = b.A, D = b.D };
                row.Add(b, (w - b.W) / 2, 0);
                double gap = size * .12;
                if (up != null) { double y = -(b.A + gap + up.D); row.Add(up, (w - up.W) / 2, y); row.A = b.A + gap + up.D + up.A; }
                if (down != null) { double y = b.D + gap + down.A; row.Add(down, (w - down.W) / 2, y); row.D = b.D + gap + down.A + down.D; }
                return row;
            }

            Box Fraction(Frac f, int style) {
                double size = em * Scale(style);
                int inner = Smaller(style);
                Box num = Node(f.Num, inner), den = Node(f.Den, inner);
                double t = f.Line ? Thick(style) : 0, gap = style == 0 ? size * .2 : size * .12, axis = Axis(style);
                double pad = size * .12, w = Math.Max(num.W, den.W) + 2 * pad;
                var row = new Row { W = w };
                double numShift = axis + t / 2 + gap + num.D, denShift = -axis + t / 2 + gap + den.A;
                if (style == 0) { numShift = Math.Max(numShift, size * .68); denShift = Math.Max(denShift, size * .69); }
                row.Add(num, (w - num.W) / 2, -numShift);
                row.Add(den, (w - den.W) / 2, denShift);
                if (f.Line) row.Add(new RuleBox { W = w, Top = -axis - t / 2, Height = t }, 0, 0);
                row.A = numShift + num.A; row.D = denShift + den.D;
                if (f.Left != null) return Wrap(row, f.Left, f.Right, style, 0);
                return row;
            }

            Box Radical(Root r, int style) {
                double size = em * Scale(style);
                var body = Node(r.Body, style == 0 ? 1 : style);
                double t = Thick(style), clear = style == 0 ? size * .2 : size * .12;
                double top = body.A + clear + t, bottom = body.D + size * .05;
                double sign = size * .62, rise = top + bottom;
                double x0 = 0;
                Box index = null;
                if (r.Index != null) { index = Node(r.Index, 3); x0 = Math.Max(0, index.W - sign * .45); }
                var row = new Row { W = x0 + sign + body.W + size * .1, A = top + t / 2, D = bottom };
                var lines = new Lines { W = row.W };
                double h = rise;
                // The tick, the short stroke down, the long stroke up, then the bar over the content.
                lines.Segments.Add(new[] { x0, bottom - h * .45, x0 + sign * .22, bottom - h * .55, t * 1.1 });
                lines.Segments.Add(new[] { x0 + sign * .22, bottom - h * .55, x0 + sign * .48, bottom, t * 1.9 });
                lines.Segments.Add(new[] { x0 + sign * .48, bottom, x0 + sign * .92, -top, t * 1.1 });
                lines.Segments.Add(new[] { x0 + sign * .92, -top, row.W, -top, t });
                row.Add(lines, 0, 0);
                row.Add(body, x0 + sign, 0);
                if (index != null) { double y = bottom - h * .55 - index.D - size * .05; row.Add(index, 0, y); row.A = Math.Max(row.A, -y + index.A); }
                return row;
            }

            Box Fence(Fenced f, int style) {
                double size = em * Scale(style);
                if (f.Body == null) {
                    // \big( and friends: a delimiter of a set size.
                    double h = f.Fixed * size * 1.2;
                    var holder = new Row();
                    var d = Delim(f.Left, Axis(style) + h / 2, Axis(style) - h / 2, size);
                    if (d.Key == null) return new Space { W = size * .1 };
                    holder.Add(d.Key, 0, d.Value); holder.W = d.Key.W; holder.A = Axis(style) + h / 2; holder.D = h / 2 - Axis(style);
                    return holder;
                }
                var body = Node(f.Body, style);
                return Wrap(body, f.Left, f.Right, style, 0);
            }
            // Content between delimiters that grow to its height, centred on the axis.
            Box Wrap(Box body, string left, string right, int style, double extra) {
                double size = em * Scale(style), axis = Axis(style);
                double half = Math.Max(body.A - axis, body.D + axis) + extra;
                half = Math.Max(half, size * .5);
                double top = axis + half * 1.04, bottom = axis - half * 1.04;
                var row = new Row();
                double x = 0;
                var l = Delim(left, top, bottom, size);
                if (l.Key != null) { row.Add(l.Key, x, l.Value); x += l.Key.W + size * .04; }
                row.Add(body, x, 0); x += body.W;
                var r = Delim(right, top, bottom, size);
                if (r.Key != null) { x += size * .04; row.Add(r.Key, x, r.Value); x += r.Key.W; }
                row.W = x; row.A = Math.Max(body.A, top); row.D = Math.Max(body.D, -bottom);
                return row;
            }
            // A delimiter covering top to bottom (heights above the baseline), stretched when it has to be.
            KeyValuePair<Box, double> Delim(string d, double top, double bottom, double size) {
                if (string.IsNullOrEmpty(d) || d == ".") return new KeyValuePair<Box, double>(null, 0);
                var g = Text(d, size, false);
                double w, a, de;
                dev.Measure(d, size, false, out w, out a, out de);
                double ink = Math.Max(1, a + de), need = top - bottom;
                if (need <= ink * 1.08) {
                    // Natural size, centred on the space.
                    double shift = (a - de) / 2 - (top + bottom) / 2;
                    var box = new Glyph { Text = d, Size = size, W = w, A = a - shift, D = de + shift };
                    return new KeyValuePair<Box, double>(box, shift);
                }
                double scale = need / ink;
                var stretched = new Glyph { Text = d, Size = size, ScaleY = scale, W = w * Math.Min(1.4, 1 + (scale - 1) * .08), A = top, D = -bottom };
                // Baseline so the stretched ink runs from top to bottom.
                double baseline = -top + a * scale;
                return new KeyValuePair<Box, double>(stretched, baseline);
            }

            Box Accented(Accent ac, int style) {
                double size = em * Scale(style);
                var body = Node(ac.Body, style);
                var row = new Row { W = body.W, A = body.A, D = body.D };
                row.Add(body, 0, 0);
                double gap = size * .08, t = Thick(style);
                if (ac.Rule) {
                    double w = ac.Wide ? body.W : Math.Max(size * .4, body.W * .9), rx = (body.W - w) / 2;
                    if (ac.Under) { row.Add(new RuleBox { W = w, Top = body.D + gap, Height = t }, rx, 0); row.D = body.D + gap + t; }
                    else { row.Add(new RuleBox { W = w, Top = -(body.A + gap + t), Height = t }, rx, 0); row.A = body.A + gap + t; }
                    return row;
                }
                bool arrow = ac.Mark == "→" || ac.Mark == "←", brace = ac.Mark == "⏞" || ac.Mark == "⏟";
                double markSize = arrow ? size * .75 : size;
                double mw, ma, md;
                dev.Measure(ac.Mark, markSize, false, out mw, out ma, out md);
                double scaleX = ac.Wide && mw > 0 ? Math.Max(1, body.W / mw) : 1;
                var mark = new Glyph { Text = ac.Mark, Size = markSize, ScaleX = scaleX, W = mw * scaleX, A = ma, D = md };
                double x = (body.W - mark.W) / 2 + (ac.Wide || arrow || brace ? 0 : size * .06);
                if (ac.Under) {
                    double y = body.D + gap + ma;
                    row.Add(mark, x, y); row.D = y + md;
                } else {
                    double y = -(Math.Max(body.A, size * .45) + gap + md);
                    row.Add(mark, x, y); row.A = -y + ma;
                }
                row.W = Math.Max(row.W, mark.W);
                return row;
            }

            Box Grid(Matrix m, int style) {
                double size = em * Scale(style);
                int cellStyle = m.Pairs || m.Align == "ll" || style == 0 ? (style == 0 ? 0 : 1) : 1;
                if (m.Left == null && m.Right == null && !m.Pairs && m.Align == "c" && style > 1) cellStyle = style;
                // In aligned equations the right-hand cells start with a relation, which keeps its space after the invisible &.
                if (m.Pairs) foreach (var r in m.Rows) for (int c = 1; c < r.Count; c += 2) { var g = r[c] as Group; if (g != null && g.Items.Count > 0 && g.Items[0].Class == Kind.Rel) g.Items.Insert(0, new Group()); }
                var cells = m.Rows.Select(r => r.Select(c => Node(c, cellStyle)).ToList()).ToList();
                int columns = cells.Max(r => r.Count);
                var widths = new double[columns];
                foreach (var r in cells) for (int c = 0; c < r.Count; c++) widths[c] = Math.Max(widths[c], r[c].W);
                double rowGap = size * (style == 0 ? .45 : .3), colGap = size * m.ColumnGap;
                var heights = cells.Select(r => new[] { Math.Max(size * .7, r.Count == 0 ? 0 : r.Max(b => b.A)), Math.Max(size * .3, r.Count == 0 ? 0 : r.Max(b => b.D)) }).ToList();
                double total = heights.Sum(h => h[0] + h[1]) + rowGap * (cells.Count - 1);
                var grid = new Row();
                double y = -total / 2 - Axis(style) * 0;
                double top = 0;
                double xEnd = 0;
                for (int r = 0; r < cells.Count; r++) {
                    double baseline = top + heights[r][0];
                    double x = 0;
                    for (int c = 0; c < columns; c++) {
                        if (c > 0) x += m.Pairs ? (c % 2 == 0 ? size * 1.5 : 0) : colGap;
                        if (c >= cells[r].Count) { x += widths[c]; continue; }
                        var b = cells[r][c];
                        char align = m.Pairs ? (c % 2 == 0 ? 'r' : 'l') : c < m.Align.Length ? m.Align[c] : m.Align[m.Align.Length - 1];
                        double dx = align == 'l' ? 0 : align == 'r' ? widths[c] - b.W : (widths[c] - b.W) / 2;
                        grid.Add(b, x + dx, baseline);
                        x += widths[c];
                    }
                    xEnd = Math.Max(xEnd, x);
                    top = baseline + heights[r][1] + rowGap;
                }
                // Centre the grid on the axis.
                double shift = -total / 2 - Axis(style);
                var centred = new Row { W = xEnd, A = -shift, D = total + shift };
                centred.Add(grid, 0, shift);
                if (m.Left != null || m.Right != null) return Wrap(centred, m.Left, m.Right, style, size * .1);
                return centred;
            }
        }
    }
}
