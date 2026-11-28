using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LaboPc.Desktop;

public partial class App : Application
{
    private Mutex? controllerMutex;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var selfCheck = e.Args.Contains("--self-check") || e.Args.Contains("--test-wizard-self-check");
        UiLang? forcedLang = null;
        var langIdx = Array.IndexOf(e.Args, "--lang");
        if (langIdx >= 0 && langIdx + 1 < e.Args.Length)
            forcedLang = UiLocalizer.ParseLanguage(e.Args[langIdx + 1]);

        if (!selfCheck)
        {
            var root = LocalTestWindow.FindProjectRoot();
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..16];
            controllerMutex = new Mutex(true, "Local\\LaboPc-Controller-" + hash, out var created);
            if (!created)
            {
                controllerMutex.Dispose(); controllerMutex = null;
                var en = (forcedLang ?? UiLocalizer.DetectDefaultLanguage()) == UiLang.En;
                MessageBox.Show(
                    en
                        ? "The Labo PC Driver console is already open for this folder. Please switch to the existing window or close it first."
                        : "此项目的控制器窗口已经打开。请使用现有窗口，或先关闭它再打开测试向导。",
                    "Labo PC Driver");
                Shutdown(0); return;
            }
        }
        if (e.Args.Contains("--test-wizard") || e.Args.Contains("--test-wizard-self-check") || e.Args.Contains("--ir-research"))
        {
            var wizard = new LocalTestWindow(selfCheck, e.Args.Contains("--ir-research"));
            MainWindow = wizard;
            if (selfCheck)
            {
                var surface = (FrameworkElement)wizard.Content;
                surface.Measure(new Size(1156, 846));
                surface.Arrange(new Rect(0, 0, 1156, 846));
                surface.UpdateLayout();
                var renderIndex = Array.IndexOf(e.Args, "--render-wizard");
                if (renderIndex >= 0 && renderIndex + 1 < e.Args.Length)
                {
                    var bitmap = new RenderTargetBitmap(1180, 870, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render((Visual)wizard.Content);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(e.Args[renderIndex + 1]); encoder.Save(file);
                }
                wizard.Close(); Shutdown(0); return;
            }
            wizard.Show(); return;
        }
        var window = new MainWindow(forcedLang, selfCheck);
        if (selfCheck)
        {
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(1240, 880));
            content.Arrange(new Rect(0, 0, 1240, 880));
            content.UpdateLayout();
            window.SwitchLanguageForSelfCheck(window.IsEnglish ? UiLang.Zh : UiLang.En);
            content.UpdateLayout();
            window.Close(); Shutdown(0); return;
        }
        MainWindow = window; window.Show();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        if (controllerMutex is not null)
        {
            try { controllerMutex.ReleaseMutex(); } catch (ApplicationException) { }
            controllerMutex.Dispose();
        }
        base.OnExit(e);
    }
}
