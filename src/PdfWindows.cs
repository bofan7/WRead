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
