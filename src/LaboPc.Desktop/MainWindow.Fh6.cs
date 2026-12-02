using System.IO;
using System.Windows;
using LaboPc.Core;

namespace LaboPc.Desktop;

public partial class MainWindow
{
    private string? selectedFh6Profiles;
    private string Fh6BackupDir => Path.Combine(ProfilesRootPath(), "fh6-wheel-backups");

    private string? ResolveFh6Profiles(bool prompt)
    {
        var gameData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForzaHorizon6");
        var paths = Fh6WheelProfileInstaller.FindProfiles(gameData);
        if (paths.Length == 1) return paths[0];
        if (selectedFh6Profiles is not null && File.Exists(selectedFh6Profiles)) return selectedFh6Profiles;
        if (!prompt) return null;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Tr("选择目标玩家的 InputTranslationManager 存档中的 Profiles 文件", "Select the player's InputTranslationManager / Profiles file"),
            Filter = "FH6 Profiles|Profiles",
            InitialDirectory = paths.Length > 0 ? Path.GetDirectoryName(paths[0])! : gameData
        };
        if (dialog.ShowDialog(this) != true) return null;
        if (!string.Equals(Path.GetFileName(dialog.FileName), "Profiles", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected the FH6 Profiles file.");
        return selectedFh6Profiles = dialog.FileName;
    }

    private void RefreshFh6Status()
    {
        ApplyFh6VJoyButton.Content = Tr("一键写入地平线 6 vJoy 方向盘配置", "Apply FH6 vJoy Wheel Profile");
        RestoreFh6Button.Content = Tr("撤销 Labo 写入的方向盘槽", "Restore Labo Wheel Slot");
        // Keep the action available when multiple player saves require the file picker.
        RestoreFh6Button.IsEnabled = true;
        try
        {
            var path = ResolveFh6Profiles(false);
            if (path is null)
            {
                Fh6StatusText.Text = Tr("操作时请选择玩家的 Profiles 存档", "Select the player's Profiles file when prompted");
                return;
            }
            RestoreFh6Button.IsEnabled = Fh6WheelProfileInstaller.HasBackup(path, Fh6BackupDir);
            var slot = Fh6WheelProfileInstaller.InstalledSlot(path, Fh6BackupDir);
            Fh6StatusText.Text = slot.HasValue
                ? Tr($"已写入自定义方向盘配置 {slot}", $"Applied to custom wheel profile {slot}")
                : Tr("可写入空闲自定义方向盘槽", "Apply to an empty custom wheel slot");
        }
        catch (Exception ex) { Fh6StatusText.Text = Tr("检查存档：", "Check save: ") + ex.GetBaseException().Message; }
    }

    private void ApplyFh6VJoy_Click(object sender, RoutedEventArgs e) => UpdateFh6Slot(restore: false);
    private void RestoreFh6_Click(object sender, RoutedEventArgs e) => UpdateFh6Slot(restore: true);

    private void UpdateFh6Slot(bool restore)
    {
        try
        {
            if (Fh6WheelProfileInstaller.IsGameRunning())
            {
                Log(Tr("请先完全退出地平线 6，再操作自定义方向盘槽。", "Quit FH6 before changing wheel slots."));
                return;
            }
            var path = ResolveFh6Profiles(true);
            if (path is null) return;
            if (restore)
            {
                var slot = Fh6WheelProfileInstaller.Restore(path, Fh6BackupDir);
                Log(Tr($"已撤销自定义方向盘配置 {slot} 的 Labo 键位。", $"Restored custom wheel slot {slot}."));
            }
            else
            {
                SyncProfileFromUi();
                if (!isSelfCheckMode)
                {
                    try { profileStore.SaveProfile(drivingAggregator.Profile); } catch { }
                }
                ControllerMappingProfile profile;
                lock (drivingLock) profile = drivingAggregator.Profile;
                var slot = Fh6WheelProfileInstaller.Install(path, Fh6BackupDir, profile);
                var modeDesc = profile.SetupMode == ControllerSetupMode.TwoController
                    ? Tr("2手柄可达键位", "2-Joy-Con reachable layout")
                    : Tr("3手柄完整键位", "3-Joy-Con full layout");
                Log(Tr($"已写入玩家存档（{modeDesc}，转向内/外死区 0/100）。进游戏后在 设置 → 控制 → 方向盘 选择「自定义方向盘配置文件 {slot}」。",
                    $"Profile saved ({modeDesc}, steering deadzones 0/100). In Settings → Controls → Wheel, select Custom Wheel Profile {slot}."));
            }
        }
        catch (Exception ex) { Log(Tr("方向盘存档操作失败：", "Wheel profile operation failed: ") + ex.GetBaseException().Message); }
        RefreshFh6Status();
    }
}
