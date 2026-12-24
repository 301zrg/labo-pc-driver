using System.Xml.Linq;
using LaboPc.Core;
using Xunit;

namespace LaboPc.Tests;

public sealed class Fh6WheelProfileInstallerTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "labo-fh6-" + Guid.NewGuid().ToString("N"));
    private string Profiles => Path.Combine(root, "InputTranslationManager_A", "Profiles");
    private string Backups => Path.Combine(root, "backups");
    private readonly ControllerMappingProfile profile = ControllerMappingProfile.CreateDefaultForzaHorizon6VJoy();

    public Fh6WheelProfileInstallerTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Profiles)!);
        var slots = Enumerable.Range(1, 3).Select(n => new XElement("RawGameControllerInputMappingProfile",
            new XAttribute("Version", 3), new XAttribute("Id", Guid.NewGuid()),
            new XAttribute("UserFacingName", $"IDS_CustomWheelProfile_{n}"), new XAttribute("IsDefaultProfile", 0),
            new XAttribute("PrimaryDeviceVidPid", n == 1 ? "305446573" : "1"),
            new XAttribute("FFBDeviceVidPid", n == 1 ? "305446573" : "1"),
            new XAttribute("FFBMotorIndex", 0), new XAttribute("WheelVidPid", 1), new XElement("Layout"),
            n == 1 ? new XElement("Context", new XAttribute("Context", "INPUTCONTEXT_RACING"),
                new XElement("Value", new XAttribute("Key", "INPUTCMD_GAS"),
                    new XElement("InputCmdLow", new XAttribute("InputType", "Axis"), new XAttribute("Index", 1)))) : null));
        var doc = new XElement("Profiles", new XElement("KeyboardProfile"), new XElement("WheelProfile",
            new XAttribute("UserFacingName", "IDS_CustomWheelProfile_2")), slots);
        // Same shape as the real save: leading CRLF, no declaration, no BOM, CRLF indentation.
        File.WriteAllText(Profiles, "\r\n" + doc.ToString().ReplaceLineEndings("\r\n"));
    }

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch { }
    }

    private int Apply() => Fh6WheelProfileInstaller.Install(Profiles, Backups, profile);
    private int Restore() => Fh6WheelProfileInstaller.Restore(Profiles, Backups);
    private XElement Load() => XElement.Load(Profiles);
    private static XElement Slot(XElement doc, int n) => doc.Elements("RawGameControllerInputMappingProfile")
        .Single(s => (string?)s.Attribute("UserFacingName") == $"IDS_CustomWheelProfile_{n}");

    [Fact]
    public void UsesAnEmptyRawSlotAndRestoresOriginalBytes()
    {
        var bytes = File.ReadAllBytes(Profiles);
        var before = Load();
        Assert.Equal(2, Apply());
        var after = Load();
        Assert.True(XNode.DeepEquals(Slot(before, 1), Slot(after, 1)));
        Assert.True(XNode.DeepEquals(before.Element("WheelProfile"), after.Element("WheelProfile")));
        var slot = Slot(after, 2);
        Assert.Equal(Slot(before, 2).Attribute("Id")!.Value, slot.Attribute("Id")!.Value);
        Assert.Equal("305446573", slot.Attribute("PrimaryDeviceVidPid")!.Value);
        Assert.Equal("305446573", slot.Attribute("FFBDeviceVidPid")!.Value);
        var race = slot.Elements("Context").Single(c => (string?)c.Attribute("Context") == "INPUTCONTEXT_RACING");
        XElement Input(string key) => race.Elements("Value").Single(v => (string?)v.Attribute("Key") == key).Element("InputCmdLow")!;
        Assert.Equal("0", Input("INPUTCMD_STEERING").Attribute("Index")!.Value);
        Assert.Equal("0.000000", Input("INPUTCMD_STEERING").Attribute("InnerDeadzone")!.Value);
        Assert.Equal("1.000000", Input("INPUTCMD_STEERING").Attribute("OuterDeadzone")!.Value);
        Assert.Equal("1", Input("INPUTCMD_STEERING").Attribute("DeadzonesAroundCenter")!.Value);
        Assert.Equal("1", Input("INPUTCMD_GAS").Attribute("Index")!.Value);
        Assert.Equal("0.050000", Input("INPUTCMD_GAS").Attribute("InnerDeadzone")!.Value);
        Assert.Equal("0.950000", Input("INPUTCMD_GAS").Attribute("OuterDeadzone")!.Value);
        Assert.Equal("5", Input("INPUTCMD_BRAKE").Attribute("Index")!.Value);
        Assert.Equal("0.050000", Input("INPUTCMD_BRAKE").Attribute("InnerDeadzone")!.Value);
        Assert.Equal("0.950000", Input("INPUTCMD_BRAKE").Attribute("OuterDeadzone")!.Value);
        Assert.Equal("10", Input("INPUTCMD_HANDBRAKE").Attribute("Index")!.Value);
        Assert.All(slot.Descendants("InputCmdLow"), input => Assert.Equal("1", input.Attribute("IsPrimary")!.Value));
        Assert.All(slot.Descendants("InputCmdLow").Where(i => (string?)i.Attribute("InputType") == "Button"),
            i => Assert.InRange(int.Parse(i.Attribute("Index")!.Value), 0, 31));

        var written = File.ReadAllBytes(Profiles);
        Assert.Equal(2, Apply());
        Assert.Equal(written, File.ReadAllBytes(Profiles));
        Assert.Equal(2, Fh6WheelProfileInstaller.InstalledSlot(Profiles, Backups));
        Assert.Equal(2, Restore());
        Assert.Equal(bytes, File.ReadAllBytes(Profiles));
        Assert.False(Fh6WheelProfileInstaller.HasBackup(Profiles, Backups));
    }

    [Fact]
    public void KeepsSourceFormattingConventions()
    {
        Apply();
        var text = File.ReadAllText(Profiles);
        Assert.StartsWith("\r\n<Profiles>", text);
        Assert.DoesNotContain("<?xml", text);
        Assert.DoesNotMatch("(?<!\r)\n", text);
        Assert.False(File.ReadAllBytes(Profiles).AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
    }

    [Fact]
    public void ChangedPresetRewritesManagedSlotAndRestoreStillWorks()
    {
        var bytes = File.ReadAllBytes(Profiles);
        Apply();
        var changed = ControllerMappingProfile.CreateDefaultForzaHorizon6VJoy();
        changed.Bindings = changed.Bindings.Where(b => b.ActionId != "car.pull").ToList();
        Assert.Equal(2, Fh6WheelProfileInstaller.Install(Profiles, Backups, changed));
        Assert.Equal(2, Fh6WheelProfileInstaller.InstalledSlot(Profiles, Backups));
        Assert.Equal(2, Restore());
        Assert.Equal(bytes, File.ReadAllBytes(Profiles));
    }

    [Fact]
    public void RestoreKeepsChangesMadeToOtherProfiles()
    {
        Apply();
        var doc = Load();
        doc.Element("KeyboardProfile")!.SetAttributeValue("newSetting", 1);
        doc.Save(Profiles);
        Restore();
        Assert.Equal("1", Load().Element("KeyboardProfile")!.Attribute("newSetting")!.Value);
        Assert.Empty(Slot(Load(), 2).Elements("Context"));
    }

    [Fact]
    public void UserEditsInManagedSlotSurviveReinstallAndRestore()
    {
        Apply();
        var doc = Load();
        Slot(doc, 2).Descendants("InputCmdLow").First().SetAttributeValue("Index", 31);
        doc.Save(Profiles);
        var edited = File.ReadAllBytes(Profiles);
        Assert.Throws<InvalidOperationException>(() => Apply());
        Assert.Throws<InvalidOperationException>(() => Restore());
        Assert.Equal(edited, File.ReadAllBytes(Profiles));
    }

    [Fact]
    public void RejectsFullOrUnrecognizedSlotsBeforeCreatingBackup()
    {
        var doc = Load();
        Slot(doc, 2).SetAttributeValue("Version", 4);
        Slot(doc, 3).Element("Layout")!.SetAttributeValue("custom", 1);
        doc.Save(Profiles);
        var original = File.ReadAllBytes(Profiles);
        Assert.Throws<InvalidOperationException>(() => Apply());
        Assert.Equal(original, File.ReadAllBytes(Profiles));
        Assert.False(Fh6WheelProfileInstaller.HasBackup(Profiles, Backups));
    }

    [Fact]
    public void DiscoversOnlyTheAccountNamedInTheSavePointer()
    {
        var gameData = Path.Combine(root, "ForzaHorizon6");
        var metadata = Directory.CreateDirectory(Path.Combine(gameData, "SaveFolderMetadata_A"));
        File.WriteAllText(Path.Combine(metadata.FullName, "LastSaveFolderLocation"), root);
        var wrongAccount = Directory.CreateDirectory(Path.Combine(root, "InputTranslationManager_B"));
        File.Copy(Profiles, Path.Combine(wrongAccount.FullName, "Profiles"));
        Assert.Equal([Profiles], Fh6WheelProfileInstaller.FindProfiles(gameData));
    }

    [Theory]
    [InlineData(ControllerSetupMode.TwoController, TwoControllerBrakeMode.CarSideLeverHold)]
    [InlineData(ControllerSetupMode.TwoController, TwoControllerBrakeMode.CarPullAnalog)]
    [InlineData(ControllerSetupMode.TwoController, TwoControllerBrakeMode.AuxPlaneAnalog)]
    [InlineData(ControllerSetupMode.TwoController, TwoControllerBrakeMode.KeyboardOrButton)]
    [InlineData(ControllerSetupMode.ThreeController, TwoControllerBrakeMode.CarSideLeverHold)]
    [InlineData(ControllerSetupMode.ThreeController, TwoControllerBrakeMode.CarPullAnalog)]
    [InlineData(ControllerSetupMode.ThreeController, TwoControllerBrakeMode.AuxPlaneAnalog)]
    [InlineData(ControllerSetupMode.ThreeController, TwoControllerBrakeMode.KeyboardOrButton)]
    public void SetupAndBrakeMatrixNeverWritesDisconnectedAuxOrBrakeOccupiedButtonsAndAvoidsCollisions(
        ControllerSetupMode setupMode,
        TwoControllerBrakeMode brakeMode)
    {
        var p = ControllerMappingProfile.CreateDefaultForzaHorizon6VJoy();
        p.SetupMode = setupMode;
        p.TwoControllerBrake = brakeMode;
        Assert.Empty(p.FindConflicts());

        Assert.Equal(2, Fh6WheelProfileInstaller.Install(Profiles, Backups, p));
        var slot = Slot(Load(), 2);

        var activeButtons = p.Bindings
            .Where(b => Fh6WheelProfileInstaller.IsBindingActive(p, b))
            .Select(b => b.VJoyButton)
            .ToHashSet();

        if (setupMode == ControllerSetupMode.TwoController)
        {
            Assert.DoesNotContain(p.Bindings.Where(b => Fh6WheelProfileInstaller.IsBindingActive(p, b)),
                b => b.ActionId.StartsWith("aux.", StringComparison.Ordinal));
        }

        if (brakeMode == TwoControllerBrakeMode.CarPullAnalog)
            Assert.DoesNotContain(p.Bindings.Where(b => Fh6WheelProfileInstaller.IsBindingActive(p, b)), b => b.ActionId == "car.pull");

        var sideLeverIsBrake = brakeMode == TwoControllerBrakeMode.CarSideLeverHold
            || (brakeMode == TwoControllerBrakeMode.AuxPlaneAnalog && setupMode == ControllerSetupMode.TwoController);
        if (sideLeverIsBrake)
            Assert.DoesNotContain(p.Bindings.Where(b => Fh6WheelProfileInstaller.IsBindingActive(p, b)), b => b.ActionId == "car.sideLever");

        // Every written button across all 5 FH6 contexts must belong to an active, genuinely triggerable binding.
        foreach (var btnNode in slot.Descendants("InputCmdLow").Where(i => (string?)i.Attribute("InputType") == "Button"))
        {
            var vjoyBtn = int.Parse(btnNode.Attribute("Index")!.Value) + 1;
            Assert.Contains(vjoyBtn, activeButtons);
        }

        var race = slot.Elements("Context").Single(c => (string?)c.Attribute("Context") == "INPUTCONTEXT_RACING");
        var hideSeek = slot.Elements("Context").Single(c => (string?)c.Attribute("Context") == "INPUTCONTEXT_HIDE_SEEK");
        var ui = slot.Elements("Context").Single(c => (string?)c.Attribute("Context") == "INPUTCONTEXT_UI");

        static int BtnOf(XElement ctx, string key) =>
            int.Parse(ctx.Elements("Value").Single(v => (string?)v.Attribute("Key") == key).Element("InputCmdLow")!.Attribute("Index")!.Value) + 1;

        // Mandatory & core FH6 commands must always be bound and non-colliding!
        var pauseBtn = BtnOf(race, "INPUTCMD_PAUSE_GAME");
        var handbrakeBtn = BtnOf(race, "INPUTCMD_HANDBRAKE");
        var rewindBtn = BtnOf(race, "INPUTCMD_MULLIGAN");
        var activateBtn = BtnOf(race, "INPUTCMD_ACTIVATE");
        var hideSeekBtn = BtnOf(hideSeek, "INPUTCMD_HIDESEEK_PING_OR_CHASEBREAK");

        var distinctRacingCore = new[] { pauseBtn, handbrakeBtn, rewindBtn, activateBtn };
        Assert.Equal(distinctRacingCore.Length, distinctRacingCore.Distinct().Count());
        Assert.InRange(hideSeekBtn, 1, 32);

        // Right Knob F (B6) must NEVER be bound to INPUTCMD_SWITCH_CAMERA in Racing (prevents phantom camera flips while steering)!
        var switchCamVal = race.Elements("Value").SingleOrDefault(v => (string?)v.Attribute("Key") == "INPUTCMD_SWITCH_CAMERA");
        if (setupMode == ControllerSetupMode.TwoController)
        {
            Assert.Null(switchCamVal);
        }
        else
        {
            Assert.NotNull(switchCamVal);
            Assert.NotEqual(6, BtnOf(race, "INPUTCMD_SWITCH_CAMERA")); // Uses exposed aux.key.R (B13), never F knob (B6)
        }

        var uiOk = BtnOf(ui, "INPUTCMD_UI_OK_PRESS");
        var uiCancel = BtnOf(ui, "INPUTCMD_UI_CANCEL_PRESS");
        var uiPrevCat = BtnOf(ui, "INPUTCMD_PREV_CATEGORY");
        var uiNextCat = BtnOf(ui, "INPUTCMD_NEXT_CATEGORY");
        var uiStart = BtnOf(ui, "INPUTCMD_UI_START_PRESS");
        var uiX = BtnOf(ui, "INPUTCMD_UI_X_PRESS");
        var distinctUiCore = new[] { uiOk, uiCancel, uiPrevCat, uiNextCat, uiStart, uiX };
        Assert.Equal(distinctUiCore.Length, distinctUiCore.Distinct().Count());

        if (setupMode == ControllerSetupMode.TwoController)
        {
            // Verify 2-controller core controls use Car mechanisms + the sole exposed Car Key R button (never buried face buttons!).
            var reachableCore = new HashSet<string>
            {
                "wheel.key.R", "car.leftPaddle", "car.rightPaddle",
                "car.leftKnob.cw", "car.leftKnob.ccw", "car.rightKnob.cw",
                "car.pull", "car.sideLever"
            };
            var reachableButtons = p.Bindings
                .Where(b => Fh6WheelProfileInstaller.IsBindingActive(p, b) && reachableCore.Contains(b.ActionId))
                .Select(b => b.VJoyButton)
                .ToHashSet();

            Assert.All(distinctRacingCore, b => Assert.Contains(b, reachableButtons));
            Assert.All(distinctUiCore, b => Assert.Contains(b, reachableButtons));
        }

        // Simulate FH6 re-saving Profiles with reversed <Context> and <Value> order: reinstall & restore must still succeed!
        var resavedDoc = Load();
        var resavedSlot = Slot(resavedDoc, 2);
        var reversedContexts = resavedSlot.Elements("Context").Reverse().Select(c =>
        {
            var reversedValues = c.Elements("Value").Reverse().ToArray();
            c.Elements("Value").Remove();
            c.Add(reversedValues);
            return c;
        }).ToArray();
        resavedSlot.Elements("Context").Remove();
        resavedSlot.Add(reversedContexts);
        resavedDoc.Save(Profiles);

        Assert.Equal(2, Fh6WheelProfileInstaller.InstalledSlot(Profiles, Backups));
        Assert.Equal(2, Fh6WheelProfileInstaller.Install(Profiles, Backups, p));
        Assert.Equal(2, Restore());
    }
}
