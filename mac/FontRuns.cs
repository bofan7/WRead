using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Platform;

namespace WRead {
    // Font lists such as "Georgia, Noto Serif SC, SimSun" work as in WPF: each character is drawn with the first
    // family in the list that has it. Avalonia itself only uses the first installed family and sends every other
    // character to the system fallback, which drew Chinese body text in Microsoft YaHei instead of the chosen serif.
    // A family can carry a weight, "Noto Serif SC:900", so a fallback matches the weight of the font before it.
    static class FontRuns {
        sealed class Face { public FontFamily Family; public IGlyphTypeface Glyphs; public FontWeight? Weight; }
        static readonly Dictionary<string, Face[]> lists = new Dictionary<string, Face[]>();

        // The family names of a list, without weights.
        public static IEnumerable<string> Names(string list) {
            return list.Split(',').Select(n => n.Split(':')[0].Trim()).Where(n => n.Length > 0);
        }

        static Face[] Faces(string list) {
            Face[] faces;
            if (lists.TryGetValue(list, out faces)) return faces;
            var found = new List<Face>();
            foreach (var raw in list.Split(',')) {
                var parts = raw.Split(':');
                string name = parts[0].Trim();
                int w;
                FontWeight? weight = parts.Length > 1 && int.TryParse(parts[1].Trim(), out w) ? (FontWeight)w : (FontWeight?)null;
                if (name.Length == 0) continue;
                var family = SystemFaces.Family(name);
                IGlyphTypeface glyphs;
                if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(family, FontStyle.Normal, weight ?? FontWeight.Normal), out glyphs)) continue;
                if (found.Exists(f => f.Glyphs == glyphs)) continue;
                found.Add(new Face { Family = family, Glyphs = glyphs, Weight = weight });
            }
            faces = found.ToArray();
            lists[list] = faces;
            return faces;
        }

        // The family that draws the whole list when it is one font, or null when characters need different families.
        public static FontFamily Single(string list) {
            var faces = Faces(list);
            return faces.Length == 0 ? new FontFamily(list) : faces.Length == 1 && faces[0].Weight == null ? faces[0].Family : null;
        }
        // The first installed family of the list: the text block's own font, used for its line metrics.
        public static FontFamily Primary(string list) {
            var faces = Faces(list);
            return faces.Length == 0 ? new FontFamily(list) : faces[0].Family;
        }

        static bool HasSpace(Face face) { ushort glyph; return face.Glyphs.TryGetGlyph(' ', out glyph) && glyph != 0; }

        // Calls add(start, length, family, weight) for each stretch of text[start, start + length) drawn by one family.
        // weight is null unless the list gives one; it applies to regular text, not to bold.
        // Spaces and line breaks stay with the text before them, so they do not split runs.
        public static void Split(string text, int start, int length, string list, Action<int, int, FontFamily, FontWeight?> add) {
            if (length <= 0) return;
            var faces = Faces(list);
            if (faces.Length == 0) { add(start, length, new FontFamily(list), null); return; }
            if (faces.Length == 1) { add(start, length, faces[0].Family, faces[0].Weight); return; }
            int end = start + length, runStart = start, current = -1;
            for (int i = start; i < end;) {
                int width = i + 1 < end && char.IsSurrogatePair(text[i], text[i + 1]) ? 2 : 1;
                int code = width == 2 ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
                int pick = current;
                // Spaces and line breaks stay in the run when its font has a space. Some subset fonts (Source Han Serif
                // SC Heavy) have Chinese characters but no space, and Avalonia never finished laying out a page with a
                // line break in such a font; those go to the first font of the list that has a space.
                bool space = code == ' ' || code == '\t' || code == '\n' || code == '\r';
                if (space && current >= 0 && HasSpace(faces[current])) { }
                else if (space && (code == '\n' || code == '\r')) {
                    pick = Array.FindIndex(faces, HasSpace);
                    if (pick < 0) pick = Math.Max(0, current);
                } else {
                    pick = 0;
                    for (int k = 0; k < faces.Length; k++) {
                        ushort glyph;
                        if (faces[k].Glyphs.TryGetGlyph((uint)code, out glyph) && glyph != 0) { pick = k; break; }
                    }
                }
                if (pick != current) {
                    if (current >= 0) add(runStart, i - runStart, faces[current].Family, faces[current].Weight);
                    runStart = i; current = pick;
                }
                i += width;
            }
            add(runStart, end - runStart, faces[current].Family, faces[current].Weight);
        }
    }

    // Body fonts that come with the app, used without installing them (WRead is a portable app). They are built
    // into the exe (fonts/ in the repository, embedded by WRead.Mac.csproj); fonts in a "fonts" folder next to the
    // exe are used too. An embedded font is written once to %LOCALAPPDATA%\WRead\fonts and opened from there,
    // so the 26 MB of a CJK font stay on disk instead of in memory. A family is found by its typographic name
    // ("LXGW WenKai") as well as its older per-weight name ("LXGW WenKai Medium").
    static class AppFonts {
        sealed class FileFace { public SkiaSharp.SKTypeface Typeface; public int Weight; public bool Italic; }
        static Dictionary<string, List<FileFace>> families;
        static readonly Dictionary<string, IGlyphTypeface> made = new Dictionary<string, IGlyphTypeface>();
        static readonly object gate = new object();
        // Avalonia.Skia's IGlyphTypeface for an SKTypeface; its constructor is not public in Avalonia 11.
        static readonly System.Reflection.ConstructorInfo glyphs = Type.GetType("Avalonia.Skia.GlyphTypefaceImpl, Avalonia.Skia")?.GetConstructor(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, null,
            new[] { typeof(SkiaSharp.SKTypeface), typeof(FontSimulations) }, null);
        public static string Folder { get { return System.IO.Path.Combine(AppContext.BaseDirectory, "fonts"); } }

        static bool IsFont(string name) {
            string ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
            return ext == ".ttf" || ext == ".otf" || ext == ".ttc";
        }
        public static string Cache { get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WRead", "fonts"); } }
        public static IEnumerable<string> Embedded { get { return typeof(AppFonts).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("fonts/") && IsFont(n)); } }

        static void Load() {
            if (families != null) return;
            families = new Dictionary<string, List<FileFace>>(StringComparer.OrdinalIgnoreCase);
            if (glyphs == null) return;
            var assembly = typeof(AppFonts).Assembly;
            foreach (var resource in Embedded) {
                SkiaSharp.SKTypeface typeface = null;
                using (var stream = assembly.GetManifestResourceStream(resource)) {
                    // Named with the size, so a changed font in a newer exe is written again.
                    string file = System.IO.Path.Combine(Cache, System.IO.Path.GetFileNameWithoutExtension(resource) + "-" + stream.Length + System.IO.Path.GetExtension(resource));
                    try {
                        if (!System.IO.File.Exists(file) || new System.IO.FileInfo(file).Length != stream.Length) {
                            System.IO.Directory.CreateDirectory(Cache);
                            string part = file + "." + Environment.ProcessId + ".tmp";
                            using (var output = System.IO.File.Create(part)) stream.CopyTo(output);
                            System.IO.File.Move(part, file, true);
                        }
                        typeface = SkiaSharp.SKTypeface.FromFile(file);
                    } catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) {
                        // No writable profile folder: keep the font in memory instead.
                        stream.Position = 0;
                        using (var data = SkiaSharp.SKData.Create(stream)) typeface = SkiaSharp.SKTypeface.FromData(data);
                    }
                }
                Add(typeface);
            }
            if (System.IO.Directory.Exists(Folder))
                foreach (var file in System.IO.Directory.EnumerateFiles(Folder).Where(IsFont)) Add(SkiaSharp.SKTypeface.FromFile(file));
            UnpackLicenses(assembly);
            RemoveOldCopies();
            LoadImported();
        }

        // ---------- Fonts the reader imports ----------
        // Copied to %LOCALAPPDATA%\WRead\imported-fonts, so they stay after the original file is moved.
        // A font removed while open cannot be deleted on Windows; a ".remove" note next to it deletes it on the next start.
        // The self-test points this at its own folder, so it never touches the reader's fonts.
        public static string ImportFolder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WRead", "imported-fonts");
        public const long MaxImportBytes = 100L * 1024 * 1024;
        sealed class ImportedFont { public string Family, File; public SkiaSharp.SKTypeface Typeface; }
        static readonly List<ImportedFont> imported = new List<ImportedFont>();
        // Imported families in the order they were added.
        public static IList<string> Imported { get { lock (gate) { Load(); return imported.Select(p => p.Family).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); } } }
        static string Unreadable { get { return Lang.L("无法读取这个字体文件，它可能已损坏。", "This font file cannot be read. It may be damaged."); } }

        static void LoadImported() {
            if (!System.IO.Directory.Exists(ImportFolder)) return;
            foreach (var note in System.IO.Directory.EnumerateFiles(ImportFolder, "*.remove")) {
                string font = note.Substring(0, note.Length - ".remove".Length);
                try { if (System.IO.File.Exists(font)) System.IO.File.Delete(font); System.IO.File.Delete(note); } catch (System.IO.IOException) { } catch (UnauthorizedAccessException) { }
            }
            foreach (var file in System.IO.Directory.EnumerateFiles(ImportFolder).Where(IsFont).OrderBy(f => System.IO.File.GetCreationTimeUtc(f))) {
                if (System.IO.File.Exists(file + ".remove")) continue;
                var typeface = SkiaSharp.SKTypeface.FromFile(file);
                var family = Add(typeface);
                if (family != null) imported.Add(new ImportedFont { Family = family, File = file, Typeface = typeface });
            }
        }

        // Adds a font file the reader chose and returns its family name. Throws InvalidDataException with a message
        // for the reader when the file is not a usable font.
        public static string Import(string path) {
            var info = new System.IO.FileInfo(path);
            if (!info.Exists) throw new System.IO.FileNotFoundException(Lang.L("找不到这个文件。", "The file was not found."), path);
            if (!IsFont(path)) throw new System.IO.InvalidDataException(Lang.L("只能导入 TTF、OTF 或 TTC 字体文件。", "Only TTF, OTF or TTC font files can be imported."));
            if (info.Length > MaxImportBytes) throw new System.IO.InvalidDataException(Lang.L("字体文件超过 100 MB。", "The font file is larger than 100 MB."));
            // Checked before copying: a file Skia cannot read, or one without glyphs, is not kept.
            using (var probe = SkiaSharp.SKTypeface.FromFile(path))
                if (probe == null || probe.GlyphCount < 2) throw new System.IO.InvalidDataException(Unreadable);
            lock (gate) {
                Load();
                System.IO.Directory.CreateDirectory(ImportFolder);
                string name = System.IO.Path.GetFileNameWithoutExtension(path), ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                string target = System.IO.Path.Combine(ImportFolder, name + ext);
                // The same file imported again is the same font; another file with that name gets a number.
                var same = imported.FirstOrDefault(p => string.Equals(p.File, target, StringComparison.OrdinalIgnoreCase));
                if (same != null && new System.IO.FileInfo(target).Length == info.Length) return same.Family;
                for (int i = 2; System.IO.File.Exists(target); i++) target = System.IO.Path.Combine(ImportFolder, name + "-" + i + ext);
                System.IO.File.Copy(path, target);
                var typeface = SkiaSharp.SKTypeface.FromFile(target);
                var family = Add(typeface);
                if (family == null) {
                    typeface?.Dispose();
                    try { System.IO.File.Delete(target); } catch (System.IO.IOException) { }
                    throw new System.IO.InvalidDataException(Unreadable);
                }
                imported.Add(new ImportedFont { Family = family, File = target, Typeface = typeface });
                return family;
            }
        }

        // Takes an imported family off the list and deletes its files, now or on the next start.
        public static void Remove(string family) {
            lock (gate) {
                Load();
                foreach (var font in imported.Where(p => string.Equals(p.Family, family, StringComparison.OrdinalIgnoreCase)).ToList()) {
                    imported.Remove(font);
                    foreach (var key in families.Keys.ToList()) {
                        families[key].RemoveAll(f => f.Typeface == font.Typeface);
                        if (families[key].Count == 0) families.Remove(key);
                    }
                    try { System.IO.File.WriteAllText(font.File + ".remove", ""); } catch (System.IO.IOException) { } catch (UnauthorizedAccessException) { }
                    try { System.IO.File.Delete(font.File); System.IO.File.Delete(font.File + ".remove"); } catch (System.IO.IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }

        // Copies of fonts that this exe no longer carries (an earlier version's, or a replaced font) are deleted,
        // so the cache holds only what is in use. Files another running copy has open stay until next time.
        // The fonts' licences, unpacked into "licenses" next to the fonts: the IPA and SIL licences ask for a copy
        // to go with every copy of a font (see licenses/README.md in the source).
        public static string LicenseFolder { get { return System.IO.Path.Combine(Cache, "licenses"); } }
        static void UnpackLicenses(System.Reflection.Assembly assembly) {
            const string prefix = "fonts/licenses/";
            foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix))) {
                try {
                    using (var stream = assembly.GetManifestResourceStream(resource)) {
                        string file = System.IO.Path.Combine(LicenseFolder, resource.Substring(prefix.Length));
                        if (System.IO.File.Exists(file) && new System.IO.FileInfo(file).Length == stream.Length) continue;
                        System.IO.Directory.CreateDirectory(LicenseFolder);
                        using (var output = System.IO.File.Create(file)) stream.CopyTo(output);
                    }
                } catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { }
            }
        }
        static void RemoveOldCopies() {
            if (!System.IO.Directory.Exists(Cache)) return;
            var assembly = typeof(AppFonts).Assembly;
            var current = new HashSet<string>(Embedded.Select(r => {
                using (var s = assembly.GetManifestResourceStream(r)) return System.IO.Path.GetFileNameWithoutExtension(r) + "-" + s.Length + System.IO.Path.GetExtension(r);
            }), StringComparer.OrdinalIgnoreCase);
            foreach (var file in System.IO.Directory.EnumerateFiles(Cache)) {
                if (current.Contains(System.IO.Path.GetFileName(file))) continue;
                try { System.IO.File.Delete(file); } catch (System.IO.IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        // Returns the family name to show and choose the font by: Skia's family name, else the name table's.
        static string Add(SkiaSharp.SKTypeface typeface) {
            if (typeface == null) return null;
            var face = new FileFace { Typeface = typeface, Weight = typeface.FontWeight, Italic = typeface.FontSlant != SkiaSharp.SKFontStyleSlant.Upright };
            var names = FamilyNames(typeface).Append(typeface.FamilyName).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count == 0) return null;
            foreach (var name in names) {
                List<FileFace> list;
                if (!families.TryGetValue(name, out list)) families[name] = list = new List<FileFace>();
                // The same font both built in and in the folder next to the exe counts once.
                if (!list.Any(f => f.Weight == face.Weight && f.Italic == face.Italic && f.Typeface.FamilyName == typeface.FamilyName)) list.Add(face);
            }
            return string.IsNullOrWhiteSpace(typeface.FamilyName) ? names[0] : typeface.FamilyName;
        }
        // Family names in the font's name table: typographic (16) and per-weight (1), in US English.
        static IEnumerable<string> FamilyNames(SkiaSharp.SKTypeface typeface) {
            var names = new List<string>();
            byte[] t;
            try { t = typeface.GetTableData(0x6E616D65); } catch { return names; } // 'name'
            if (t == null || t.Length < 6) return names;
            int U16(int at) { return t[at] << 8 | t[at + 1]; }
            int count = U16(2), strings = U16(4);
            for (int i = 0; i < count; i++) {
                int r = 6 + i * 12;
                if (r + 12 > t.Length) break;
                int platform = U16(r), language = U16(r + 4), id = U16(r + 6), length = U16(r + 8), offset = U16(r + 10);
                if (platform != 3 || language != 0x409 || (id != 1 && id != 16) || strings + offset + length > t.Length) continue;
                names.Add(System.Text.Encoding.BigEndianUnicode.GetString(t, strings + offset, length));
            }
            return names;
        }

        public static bool Has(string family) { lock (gate) { Load(); return families.ContainsKey(family); } }
        public static IEnumerable<string> Names { get { lock (gate) { Load(); return families.Keys.ToList(); } } }
        public static bool HasWeight(string family, int weight) {
            lock (gate) { Load(); List<FileFace> list; return families.TryGetValue(family, out list) && list.Any(f => f.Weight == weight && !f.Italic); }
        }
        // The file face nearest the asked style; a weight of 600 or more with no bold file is drawn thicker by Skia.
        public static bool TryGet(string family, FontStyle style, FontWeight weight, out IGlyphTypeface face) {
            face = null;
            lock (gate) {
                Load();
                List<FileFace> list;
                if (!families.TryGetValue(family, out list) || list.Count == 0) return false;
                bool italic = style != FontStyle.Normal;
                int w = (int)weight;
                var best = list.OrderBy(f => f.Italic == italic ? 0 : 1).ThenBy(f => Math.Abs(f.Weight - w)).ThenBy(f => w <= 500 ? f.Weight : -f.Weight).First();
                var sims = FontSimulations.None;
                if (w >= 600 && best.Weight < 600) sims |= FontSimulations.Bold;
                if (italic && !best.Italic) sims |= FontSimulations.Oblique;
                string key = family + "|" + best.Weight + "|" + best.Italic + "|" + sims + "|" + best.Typeface.Handle;
                if (!made.TryGetValue(key, out face)) made[key] = face = (IGlyphTypeface)glyphs.Invoke(new object[] { best.Typeface, sims });
                return true;
            }
        }
    }

    // Installed fonts, each weight asked of the system separately. Avalonia's own collection reads a variable
    // font's weight from its default instance (ExtraLight for Noto Serif SC, which Windows 11 installs), so for
    // bold text it made the ExtraLight face thicker by itself instead of using the font's own Bold.
    sealed class SystemFaces : FontCollectionBase {
        static readonly Uri key = new Uri("fonts:wread-system");
        // IFontManagerImpl.TryCreateGlyphTypeface(name, style, weight, stretch, out face) is not public in Avalonia 11.
        static readonly System.Reflection.MethodInfo create = typeof(IFontManagerImpl).GetMethod("TryCreateGlyphTypeface",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, null,
            new[] { typeof(string), typeof(FontStyle), typeof(FontWeight), typeof(FontStretch), typeof(IGlyphTypeface).MakeByRefType() }, null);
        IFontManagerImpl platform;
        string[] names = new string[0];

        public static void Register() { FontManager.Current.AddFontCollection(new SystemFaces()); }
        public static FontFamily Family(string name) { return new FontFamily(key.AbsoluteUri + "#" + name); }

        public override Uri Key { get { return key; } }
        public override int Count { get { return names.Length; } }
        public override FontFamily this[int index] { get { return Family(names[index]); } }
        public override IEnumerator<FontFamily> GetEnumerator() { return names.Select(Family).GetEnumerator(); }
        public override void Initialize(IFontManagerImpl fontManager) {
            platform = fontManager;
            names = AppFonts.Names.Concat(FontManager.Current.SystemFonts.Select(f => f.Name)).Distinct().ToArray();
        }

        // Skia on Windows draws CJK strokes lighter and softer than WPF (tests/bench.ps1, Noto Serif SC at 18 px and 150 %:
        // 45 per-mille of ink against WPF's 52; hinting settings make no difference). The family's own Medium face gives
        // 52, so regular page text uses it where there is one. Fonts without a Medium face keep their regular face.
        static readonly bool darker = OperatingSystem.IsWindows();
        static readonly ConcurrentDictionary<string, bool> hasMedium = new ConcurrentDictionary<string, bool>();
        static bool HasMedium(string family) {
            if (AppFonts.Has(family)) return AppFonts.HasWeight(family, 500);
            return hasMedium.GetOrAdd(family, name => {
                using (var styles = SkiaSharp.SKFontManager.Default.GetFontStyles(name))
                    return styles.Any(s => s.Weight == 500 && s.Slant == SkiaSharp.SKFontStyleSlant.Upright);
            });
        }

        // A character the run's font lacks, such as a line break, goes to another font already in use that has it,
        // named as it was asked for. The base class names it by the font's own family name instead, and for
        // "Source Han Serif SC" that is "Source Han Serif SC Heavy", which led back to the same font without
        // the character: laying out a page with a line break in such a run never finished.
        public override bool TryMatchCharacter(int codepoint, FontStyle style, FontWeight weight, FontStretch stretch,
            string familyName, System.Globalization.CultureInfo culture, out Typeface match) {
            foreach (var pair in _glyphTypefaceCache) {
                if (pair.Key == familyName) continue;
                foreach (var face in pair.Value.Values) {
                    ushort glyph;
                    if (face != null && face.TryGetGlyph((uint)codepoint, out glyph) && glyph != 0) {
                        match = new Typeface(Family(pair.Key), style, weight, stretch);
                        return true;
                    }
                }
            }
            match = default(Typeface);
            return false;
        }

        public override bool TryGetGlyphTypeface(string familyName, FontStyle style, FontWeight weight, FontStretch stretch,
            [NotNullWhen(true)] out IGlyphTypeface glyphTypeface) {
            if (darker && weight == FontWeight.Normal && HasMedium(familyName)) weight = FontWeight.Medium;
            var faces = _glyphTypefaceCache.GetOrAdd(familyName, _ => new ConcurrentDictionary<FontCollectionKey, IGlyphTypeface>());
            var wanted = new FontCollectionKey(style, weight, stretch);
            if (!faces.TryGetValue(wanted, out glyphTypeface)) {
                glyphTypeface = null;
                // A font in the app's fonts folder comes first, then the installed fonts.
                if (AppFonts.TryGet(familyName, style, weight, out glyphTypeface)) { }
                // The platform asks Skia for this exact style; it only thickens or slants a face that has no such style.
                else if (create != null && platform != null) {
                    var args = new object[] { familyName, style, weight, stretch, null };
                    if ((bool)create.Invoke(platform, args)) glyphTypeface = (IGlyphTypeface)args[4];
                }
                if (glyphTypeface == null) FontManager.Current.SystemFonts.TryGetGlyphTypeface(familyName, style, weight, stretch, out glyphTypeface);
                glyphTypeface = faces.GetOrAdd(wanted, glyphTypeface);
            }
            return glyphTypeface != null;
        }
    }
}
