using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace WRead {
    // PDF on macOS (and on Windows when this app is run there for development): pages drawn by PDFium.
    public partial class Book {
        internal PdfiumDocument Pdf;
        public bool IsPdf { get { return Pdf != null; } }
        int PdfPageCount { get { return Pdf.PageCount; } }
        async Task OpenPdf(string path) {
            Pdf = await Task.Run(() => PdfiumDocument.Open(path));
            // Each page's text goes into Pages as it is read, so search and copying work as for other books.
            int count = PdfPageCount;
            layouts = new TaskCompletionSource<PdfPageLayout>[count];
            for (int n = 0; n < count; n++) { Pages.Add(new LeafPage("", "", false)); layouts[n] = new TaskCompletionSource<PdfPageLayout>(); }
            pdfText = Task.Run(ReadLayouts);
        }

        // Where each page's characters are, from PDFium, read in the background: pages asked for first, then the rest.
        TaskCompletionSource<PdfPageLayout>[] layouts;
        Task pdfText;
        readonly System.Collections.Generic.List<int> wanted = new System.Collections.Generic.List<int>();
        public Task<PdfPageLayout> PdfLayout(int n) {
            lock (wanted) if (!layouts[n].Task.IsCompleted) wanted.Add(n);
            return layouts[n].Task;
        }
        // Finishes once every page's text is in Pages.
        public Task PdfTextRead { get { return pdfText ?? Task.FromResult(true); } }
        // Whether any page has text; a scanned book without a text layer has none.
        public bool PdfHasText { get { return Pages.Exists(p => p.Body.Length > 0); } }
        void ReadLayouts() {
            int next = 0;
            for (int left = layouts.Length; left > 0; left--) {
                int n = -1;
                lock (wanted) {
                    while (wanted.Count > 0 && n < 0) {
                        int asked = wanted[wanted.Count - 1]; wanted.RemoveAt(wanted.Count - 1);
                        if (!layouts[asked].Task.IsCompleted) n = asked;
                    }
                }
                if (n < 0) { while (layouts[next].Task.IsCompleted) next++; n = next; }
                var layout = PdfPageLayout.Empty;
                try { layout = Pdf.Text(n); } catch (Exception) { }
                Pages[n].Body = layout.Text;
                layouts[n].TrySetResult(layout);
            }
        }
        // Page size in points (1/72 inch).
        public Size PdfPageSize(int index) { return Pdf.PageSize(index); }
        // The text of each page, for conversion: the same reader as on Windows (PdfText.cs), so both give the same result.
        public static Task<System.Collections.Generic.List<string>> PdfText(string path) {
            return Task.Run(() => PdfTextReader.Read(path));
        }
        // Draws a page at the given pixel width. Ink and paper recolour the page for the reading theme.
        public Task<WriteableBitmap> RenderPdf(int index, int width, Avalonia.Media.Color ink, Avalonia.Media.Color paper, bool night) {
            return Task.Run(() => Pdf.Render(index, width, ink, paper, night));
        }
    }

    // A thin wrapper over the PDFium C API. PDFium is not thread-safe, so every call takes one lock.
    sealed class PdfiumDocument {
        static readonly object Gate = new object();
        static bool initialised;
        IntPtr doc;
        public int PageCount { get; private set; }

        public static PdfiumDocument Open(string path) {
            lock (Gate) {
                if (!initialised) { Native.FPDF_InitLibrary(); initialised = true; }
                var d = new PdfiumDocument();
                // PDFium wants a UTF-8 path on macOS and Linux and the active code page on Windows,
                // so read the file into memory, which works for every path everywhere.
                byte[] data = File.ReadAllBytes(path);
                d.buffer = GCHandle.Alloc(data, GCHandleType.Pinned);
                d.doc = Native.FPDF_LoadMemDocument(d.buffer.AddrOfPinnedObject(), data.Length, null);
                if (d.doc == IntPtr.Zero) {
                    d.buffer.Free();
                    uint error = Native.FPDF_GetLastError();
                    throw new InvalidDataException(error == 4
                        ? Lang.L("这个 PDF 设有密码，暂时无法打开。", "This PDF is password protected and cannot be opened yet.")
                        : Lang.L("无法读取这个 PDF 文件。", "This PDF file cannot be read."));
                }
                d.PageCount = Native.FPDF_GetPageCount(d.doc);
                return d;
            }
        }
        GCHandle buffer;

        public Size PageSize(int index) {
            lock (Gate) {
                double w, h;
                if (Native.FPDF_GetPageSizeByIndex(doc, index, out w, out h) == 0) return new Size(612, 792);
                return new Size(Math.Max(1, w), Math.Max(1, h));
            }
        }

        public WriteableBitmap Render(int index, int width, Avalonia.Media.Color ink, Avalonia.Media.Color paper, bool night) {
            lock (Gate) {
                var size = PageSize(index);
                width = Math.Max(1, Math.Min(4096, width));
                int height = Math.Max(1, Math.Min(4096, (int)Math.Round(width * size.Height / size.Width)));
                IntPtr page = Native.FPDF_LoadPage(doc, index);
                if (page == IntPtr.Zero) throw new InvalidDataException(Lang.L("无法读取这一页。", "This page cannot be read."));
                var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                try {
                    using (var locked = bitmap.Lock()) {
                        // Draw straight into the bitmap's memory: PDFium's BGRA layout matches Avalonia's Bgra8888.
                        IntPtr target = Native.FPDFBitmap_CreateEx(width, height, 4, locked.Address, locked.RowBytes);
                        Native.FPDFBitmap_FillRect(target, 0, 0, width, height, 0xFFFFFFFF);
                        const int Annotations = 0x01, LcdText = 0x02;
                        Native.FPDF_RenderPageBitmap(target, page, 0, 0, width, height, 0, Annotations | LcdText);
                        Native.FPDFBitmap_Destroy(target);
                        Tint(locked.Address, locked.RowBytes, width, height, ink, paper, night);
                    }
                } finally { Native.FPDF_ClosePage(page); }
                return bitmap;
            }
        }

        // A page's text and where each character is, as fractions of the page as it is drawn (rotation included).
        // PDFium adds a line break between printed lines; those, and spaces it adds, have no box.
        public PdfPageLayout Text(int index) {
            lock (Gate) {
                IntPtr page = Native.FPDF_LoadPage(doc, index);
                if (page == IntPtr.Zero) return PdfPageLayout.Empty;
                IntPtr text = Native.FPDFText_LoadPage(page);
                try {
                    if (text == IntPtr.Zero) return PdfPageLayout.Empty;
                    var size = PageSize(index);
                    const int W = 10000;
                    int H = (int)Math.Round(W * size.Height / size.Width);
                    int count = Native.FPDFText_CountChars(text);
                    var chars = new System.Text.StringBuilder(count);
                    var boxes = new System.Collections.Generic.List<float>(count * 4);
                    for (int i = 0; i < count; i++) {
                        uint code = Native.FPDFText_GetUnicode(text, i);
                        if (code == '\r') continue; // \r\n line ends become \n
                        if (code == 0 || code == 0xFFFE || code == 0xFFFF) continue;
                        string ch = code > 0xFFFF ? char.ConvertFromUtf32((int)code) : ((char)code).ToString();
                        double l = 0, r = 0, b = 0, t = 0;
                        bool boxed = code != '\n' && code != ' ' && Native.FPDFText_GetCharBox(text, i, out l, out r, out b, out t) != 0 && r > l;
                        float x1 = float.NaN, y1 = float.NaN, x2 = float.NaN, y2 = float.NaN;
                        if (boxed) {
                            int ax, ay, bx, by;
                            Native.FPDF_PageToDevice(page, 0, 0, W, H, 0, l, t, out ax, out ay);
                            Native.FPDF_PageToDevice(page, 0, 0, W, H, 0, r, b, out bx, out by);
                            x1 = Math.Min(ax, bx) / (float)W; x2 = Math.Max(ax, bx) / (float)W;
                            y1 = Math.Min(ay, by) / (float)H; y2 = Math.Max(ay, by) / (float)H;
                        }
                        foreach (char c in ch) { chars.Append(c); boxes.Add(x1); boxes.Add(y1); boxes.Add(x2); boxes.Add(y2); }
                    }
                    return new PdfPageLayout { Text = chars.ToString(), Boxes = boxes.ToArray() };
                } finally {
                    if (text != IntPtr.Zero) Native.FPDFText_ClosePage(text);
                    Native.FPDF_ClosePage(page);
                }
            }
        }

        // The same mapping as the Windows app: white paper becomes the theme's paper and black text its ink.
        // At night the page is turned to greyscale first, so bright pictures do not glare.
        static unsafe void Tint(IntPtr address, int stride, int width, int height, Avalonia.Media.Color ink, Avalonia.Media.Color paper, bool night) {
            byte[] inks = { ink.B, ink.G, ink.R }, papers = { paper.B, paper.G, paper.R };
            var lut = new byte[3, 256];
            for (int c = 0; c < 3; c++)
                for (int v = 0; v < 256; v++) lut[c, v] = (byte)(inks[c] + (papers[c] - inks[c]) * v / 255);
            for (int y = 0; y < height; y++) {
                byte* row = (byte*)address + y * stride;
                for (int x = 0; x < width; x++) {
                    byte* p = row + x * 4;
                    if (night) {
                        int lum = (p[0] * 19 + p[1] * 183 + p[2] * 54) >> 8;
                        p[0] = lut[0, lum]; p[1] = lut[1, lum]; p[2] = lut[2, lum];
                    } else { p[0] = lut[0, p[0]]; p[1] = lut[1, p[1]]; p[2] = lut[2, p[2]]; }
                    p[3] = 255;
                }
            }
        }

        static class Native {
            const string Lib = "pdfium";
            [DllImport(Lib)] public static extern void FPDF_InitLibrary();
            [DllImport(Lib)] public static extern IntPtr FPDF_LoadMemDocument(IntPtr data, int size, string password);
            [DllImport(Lib)] public static extern uint FPDF_GetLastError();
            [DllImport(Lib)] public static extern int FPDF_GetPageCount(IntPtr document);
            [DllImport(Lib)] public static extern int FPDF_GetPageSizeByIndex(IntPtr document, int index, out double width, out double height);
            [DllImport(Lib)] public static extern IntPtr FPDF_LoadPage(IntPtr document, int index);
            [DllImport(Lib)] public static extern void FPDF_ClosePage(IntPtr page);
            [DllImport(Lib)] public static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr buffer, int stride);
            [DllImport(Lib)] public static extern void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);
            [DllImport(Lib)] public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int rotate, int flags);
            [DllImport(Lib)] public static extern void FPDFBitmap_Destroy(IntPtr bitmap);
            [DllImport(Lib)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
            [DllImport(Lib)] public static extern void FPDFText_ClosePage(IntPtr textPage);
            [DllImport(Lib)] public static extern int FPDFText_CountChars(IntPtr textPage);
            [DllImport(Lib)] public static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);
            [DllImport(Lib)] public static extern int FPDFText_GetCharBox(IntPtr textPage, int index, out double left, out double right, out double bottom, out double top);
            [DllImport(Lib)] public static extern int FPDF_PageToDevice(IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, double pageX, double pageY, out int deviceX, out int deviceY);
        }
    }
}
