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
        if (!selfCheck)
        {
            var root = LocalTestWindow.FindProjectRoot();
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..16];
            controllerMutex = new Mutex(true, "Local\\LaboPc-Controller-" + hash, out var created);
            if (!created)
            {
                controllerMutex.Dispose(); controllerMutex = null;
                MessageBox.Show("此项目的控制器窗口已经打开。请使用现有窗口，或先关闭它再打开测试向导。", "Labo PC Driver");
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
        var window = new MainWindow();
        if (selfCheck) { window.Measure(new Size(1100, 800)); window.Close(); Shutdown(0); return; }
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
