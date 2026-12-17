using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace WRead {
    public static class Program {
        [STAThread]
        public static int Main(string[] args) {
            // GBK and other Chinese code pages for TXT files; .NET on macOS only has Unicode built in.
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            // --parse <book>: time to read and paginate a book without the window, for tests/bench.ps1.
            if (args.Length == 2 && args[0] == "--parse") { BenchParse.Run(args[1]); return 0; }
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        public static AppBuilder BuildAvaloniaApp() {
            return AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
        }
    }

    public class App : Application {
        public override void Initialize() {
            Name = "WRead";
            Styles.Add(new FluentTheme());
            SystemFaces.Register();
            RequestedThemeVariant = ThemeVariant.Light;
        }
        public override void OnFrameworkInitializationCompleted() {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
                var args = desktop.Args ?? new string[0];
                // --self-test <output folder> <files...>: open the files, check the main features, save screenshots
                // and quit with 0 when everything works. The build runs this on macOS against the packaged app.
                // --bench <output folder> <book>: the reading benchmark compared with the WPF app by tests/bench.ps1.
                if (args.Length == 3 && args[0] == "--bench") {
                    System.IO.Directory.CreateDirectory(args[1]);
                    BenchLog.Open(System.IO.Path.Combine(args[1], "avalonia.log"));
                    BenchLog.Note("Avalonia " + typeof(Application).Assembly.GetName().Version + " on .NET " + Environment.Version + " " + Environment.OSVersion);
                    var prefs = Preferences.Read(System.IO.Path.Combine(args[1], "settings-avalonia"));
                    prefs.Zoom = 100; prefs.RestReminder = false; prefs.Remember = false; prefs.Layout = 0;
                    var window = new MainWindow(prefs, new string[0]) { WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(30, 30), Width = 1000, Height = 800 };
                    desktop.MainWindow = window;
                    window.Opened += async delegate {
                        int code = await Bench.Run(window, prefs, args[1], args[2]);
                        desktop.Shutdown(code);
                    };
                } else if (args.Length >= 2 && args[0] == "--self-test") {
                    AppFonts.ImportFolder = System.IO.Path.Combine(args[1], "imported-fonts");
                    if (System.IO.Directory.Exists(AppFonts.ImportFolder)) System.IO.Directory.Delete(AppFonts.ImportFolder, true);
                    var window = new MainWindow(Preferences.Read(System.IO.Path.Combine(args[1], "settings")), new string[0]);
                    desktop.MainWindow = window;
                    window.Opened += async delegate {
                        int code = await SelfTest.Run(window, args[1], args[2..]);
                        desktop.Shutdown(code);
                    };
                } else {
                    var window = new MainWindow(Preferences.Read(), args);
                    desktop.MainWindow = window;
                    // Files opened from Finder ("Open With", or dropped on the Dock icon) arrive here on macOS.
                    if (this.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
                        activatable.Activated += (s, e) => {
                            if (e is FileActivatedEventArgs files)
                                window.OpenStorageItems(files.Files);
                        };
                }
            }
            base.OnFrameworkInitializationCompleted();
        }
    }
}
