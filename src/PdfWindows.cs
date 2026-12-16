using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace WRead {
    // PDF on Windows: the system renderer in Windows.Data.Pdf, so no PDF library ships with the app.
    public partial class Book {
        public PdfDocument Pdf;
        public bool IsPdf { get { return Pdf != null; } }
        int PdfPageCount { get { return (int)Pdf.PageCount; } }
        async Task OpenPdf(string path) {
            Pdf = await WinRT.Wait(PdfDocument.LoadFromFileAsync(await WinRT.Wait(StorageFile.GetFileFromPathAsync(path))));
            // Each page's text goes into Pages as it is read, so search and copying work as for other books.
            int count = PdfPageCount;
            layouts = new TaskCompletionSource<PdfPageLayout>[count];
            for (int n = 0; n < count; n++) { Pages.Add(new LeafPage("", "", false)); layouts[n] = new TaskCompletionSource<PdfPageLayout>(); }
            pdfText = Task.Run(() => ReadLayouts(path));
        }

        // Where each page's characters and pictures are (PdfText.cs). Windows.Data.Pdf only draws pages, so the
        // file is read a second time in the background: pages that are asked for first, then the rest in order.
        TaskCompletionSource<PdfPageLayout>[] layouts;
        Task pdfText;
        public bool PdfTextFailed { get; private set; }
        readonly List<int> wanted = new List<int>();
        public Task<PdfPageLayout> PdfLayout(int n) {
            lock (wanted) if (!layouts[n].Task.IsCompleted) wanted.Add(n);
            return layouts[n].Task;
        }
        // Finishes once every page's text is in Pages.
        public Task PdfTextRead { get { return pdfText ?? Task.FromResult(true); } }
        // Whether any page has text; a scanned book without a text layer has none.
        public bool PdfHasText { get { return Pages.Exists(p => p.Body.Length > 0); } }
        void ReadLayouts(string path) {
            PdfTextReader reader = null;
            try { reader = PdfTextReader.Open(path); } catch (Exception) { PdfTextFailed = true; }
            if (reader == null || reader.PageCount != layouts.Length) PdfTextFailed = true;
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
                if (reader != null && n < reader.PageCount) { try { layout = reader.Layout(n); } catch (Exception) { PdfTextFailed = true; } }
                if (reader != null && reader.Incomplete) PdfTextFailed = true;
                Pages[n].Body = layout.Text;
                layouts[n].TrySetResult(layout);
            }
        }
        public async Task<BitmapSource> RenderPdf(int index, int width) {
            using (var page = Pdf.GetPage((uint)index))
            using (var stream = new InMemoryRandomAccessStream()) {
                double ratio = page.Size.Height / Math.Max(1, page.Size.Width);
                uint pixels = (uint)Math.Max(1, Math.Min(Math.Min(4096, width), 4096 / Math.Max(0.01, ratio)));
                await WinRT.Wait(page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = pixels }));
                byte[] png = new byte[stream.Size];
                using (var reader = new DataReader(stream.GetInputStreamAt(0))) {
                    await WinRT.Wait(reader.LoadAsync((uint)png.Length));
                    reader.ReadBytes(png);
                }
                using (var input = new MemoryStream(png)) {
                    var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = input; bitmap.EndInit(); bitmap.Freeze(); return bitmap;
                }
            }
        }
    }
    public partial class Book {
        // The text of each page of a PDF, for conversion. Windows.Data.Pdf only draws pages, and the PDF search
        // filter runs all lines together, so the file is read directly (PdfText.cs).
        public static Task<List<string>> PdfText(string path) { return Task.Run(() => PdfTextReader.Read(path)); }
    }
    // Await WinRT operations without System.Runtime.WindowsRuntime, so the app builds
    // against the metadata in System32\WinMetadata when the Windows SDK is not installed.
    static class WinRT {
        public static Task<T> Wait<T>(Windows.Foundation.IAsyncOperation<T> operation) {
            var done = new TaskCompletionSource<T>();
            operation.Completed = (op, status) => {
                if (status == Windows.Foundation.AsyncStatus.Completed) done.TrySetResult(op.GetResults());
                else if (status == Windows.Foundation.AsyncStatus.Error) done.TrySetException(op.ErrorCode);
                else done.TrySetCanceled();
            };
            return done.Task;
        }
        public static Task Wait(Windows.Foundation.IAsyncAction action) {
            var done = new TaskCompletionSource<bool>();
            action.Completed = (op, status) => {
                if (status == Windows.Foundation.AsyncStatus.Completed) { op.GetResults(); done.TrySetResult(true); }
                else if (status == Windows.Foundation.AsyncStatus.Error) done.TrySetException(op.ErrorCode);
                else done.TrySetCanceled();
            };
            return done.Task;
        }
    }
}
