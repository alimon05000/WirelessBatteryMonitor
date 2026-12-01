using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.DeviceControl;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public sealed class GamepadCalibrationTests
{
    [Fact]
    public void NormalizeRaw_Maps8BitAnd16BitRangesAccurately()
    {
        Assert.Equal(-1.0, StickCalibrationMath.NormalizeRaw(0, 0, 255), 3);
        Assert.Equal(1.0, StickCalibrationMath.NormalizeRaw(255, 0, 255), 3);
        Assert.InRange(StickCalibrationMath.NormalizeRaw(128, 0, 255), -0.01, 0.01);

        Assert.Equal(-1.0, StickCalibrationMath.NormalizeRaw(0, 0, 65535), 3);
        Assert.Equal(1.0, StickCalibrationMath.NormalizeRaw(65535, 0, 65535), 3);
        Assert.InRange(StickCalibrationMath.NormalizeRaw(32768, 0, 65535), -0.001, 0.001);
    }

    [Fact]
    public void ApplyCalibration_EliminatesCenterDriftAndScalesAsymmetricBounds()
    {
        var cal = new StickAxisCalibration
        {
            MinX = 20,
            CenterX = 148, // +20 hardware drift right
            MaxX = 240,
            MinY = 15,
            CenterY = 110, // -18 hardware drift up
            MaxY = 235,
            InnerDeadzonePercent = 5.0,
            OuterDeadzonePercent = 0.0,
            IsCalibrated = true
        };

        // At drifted resting position (148, 110) -> calibrated output is exact zero!
        var (cx, cy) = StickCalibrationMath.ApplyCalibration(148, 110, cal, 0, 255);
        Assert.Equal(0.0, cx, 4);
        Assert.Equal(0.0, cy, 4);

        // Tiny jitter inside 5% deadzone stays zero
        var (jx, jy) = StickCalibrationMath.ApplyCalibration(150, 108, cal, 0, 255);
        Assert.Equal(0.0, jx, 4);
        Assert.Equal(0.0, jy, 4);

        // Reaching calibrated physical outer extremes yields full -1.0 / +1.0
        var (maxX, _) = StickCalibrationMath.ApplyCalibration(240, 110, cal, 0, 255);
        var (minX, _) = StickCalibrationMath.ApplyCalibration(20, 110, cal, 0, 255);
        var (_, maxY) = StickCalibrationMath.ApplyCalibration(148, 235, cal, 0, 255);
        var (_, minY) = StickCalibrationMath.ApplyCalibration(148, 15, cal, 0, 255);

        Assert.Equal(1.0, maxX, 3);
        Assert.Equal(-1.0, minX, 3);
        Assert.Equal(1.0, maxY, 3);
        Assert.Equal(-1.0, minY, 3);
    }

    [Fact]
    public void ApplyCalibration_OuterDeadzoneBoostsUnderReachingStickToFullMagnitude()
    {
        var cal = new StickAxisCalibration
        {
            MinX = 0,
            CenterX = 128,
            MaxX = 255,
            MinY = 0,
            CenterY = 128,
            MaxY = 255,
            InnerDeadzonePercent = 0.0,
            OuterDeadzonePercent = 10.0, // Reaching 0.90 should output 1.00
            IsCalibrated = false
        };

        var (x, y) = StickCalibrationMath.ApplyCalibration(245, 128, cal, 0, 255);
        Assert.Equal(1.0, x, 3);
        Assert.InRange(y, -0.02, 0.02);
    }

    [Fact]
    public void CircularityTracker_ComputesZeroErrorForIdealCircleAndDetectsDeviation()
    {
        var tracker = new CircularityTracker();

        for (int i = 0; i < 360; i += 2)
        {
            double rad = i * Math.PI / 180.0;
            tracker.RecordSample(Math.Cos(rad), Math.Sin(rad));
        }

        Assert.Equal(CircularityTracker.SectorCount, tracker.SampledSectors);
        Assert.Equal(100.0, tracker.CoveragePercent);
        Assert.Equal(0.0, tracker.AverageErrorPercent, 1);
        Assert.Equal(CircularityTracker.SectorCount, tracker.BuildRadarPolygon(78, 60).Count);

        // Now test under-reaching stick (radius 0.85 everywhere -> 15.0% average error)
        tracker.Reset();
        Assert.Equal(0, tracker.SampledSectors);
        for (int i = 0; i < 360; i += 5)
        {
            double rad = i * Math.PI / 180.0;
            tracker.RecordSample(Math.Cos(rad) * 0.85, Math.Sin(rad) * 0.85);
        }

        Assert.Equal(15.0, tracker.AverageErrorPercent, 1);
    }

    [Fact]
    public void WindowsDirectInputCalibrator_EncodesAndDecodes12ByteCalibrationPayload()
    {
        byte[] encoded = WindowsDirectInputCalibrator.EncodeCalibrationBytes(120, 32850, 65400);
        Assert.Equal(12, encoded.Length);

        bool ok = WindowsDirectInputCalibrator.TryDecodeCalibrationBytes(encoded, out int min, out int center, out int max);
        Assert.True(ok);
        Assert.Equal(120, min);
        Assert.Equal(32850, center);
        Assert.Equal(65400, max);

        string axisPath = WindowsDirectInputCalibrator.BuildAxisRegistryPath(0x045E, 0x0B13, 3);
        Assert.EndsWith(@"VID_045E&PID_0B13\Calibration\0\Type\Axes\3", axisPath);
    }

    [Fact]
    public void PlayStationHardwareCalibrator_BuildsVerifiedDualSenseAndDualShock4Reports()
    {
        // DualSense Center Start + Ack
        var ds5Start = PlayStationHardwareCalibrator.BuildDualSenseCalibrationReport(
            PlayStationCalAction.Start, PlayStationCalTarget.StickCenter, 64);
        Assert.Equal(64, ds5Start.Length);
        Assert.Equal(0x82, ds5Start[0]);
        Assert.Equal(1, ds5Start[1]);
        Assert.Equal(1, ds5Start[2]);
        Assert.Equal(1, ds5Start[3]);

        Assert.True(PlayStationHardwareCalibrator.VerifyDualSenseCalibrationAck(
            new byte[] { 0x83, 0x01, 0x01, 0x01 }, PlayStationCalTarget.StickCenter, isFinished: false));
        Assert.True(PlayStationHardwareCalibrator.VerifyDualSenseCalibrationAck(
            new byte[] { 0x83, 0x01, 0x02, 0x02 }, PlayStationCalTarget.StickRange, isFinished: true));
        Assert.False(PlayStationHardwareCalibrator.VerifyDualSenseCalibrationAck(
            new byte[] { 0x83, 0x01, 0x01, 0xFF }, PlayStationCalTarget.StickCenter, isFinished: true));

        // DualSense NVS Unlock exact sequence [0x80, 3, 2, 101, 50, 64, 12]
        var ds5Unlock = PlayStationHardwareCalibrator.BuildDualSenseNvsUnlockReport(64);
        Assert.Equal(new byte[] { 0x80, 3, 2, 101, 50, 64, 12 }, ds5Unlock[..7]);

        // DualShock 4 Range Finish + Dual Ack (0x91 + 0x92)
        var ds4End = PlayStationHardwareCalibrator.BuildDualShock4CalibrationReport(
            PlayStationCalAction.Finish, PlayStationCalTarget.StickRange, 64);
        Assert.Equal(new byte[] { 0x90, 2, 1, 2 }, ds4End[..4]);

        Assert.True(PlayStationHardwareCalibrator.VerifyDualShock4CalibrationAck(
            new byte[] { 0x91, 0x01, 0x02, 0x02 },
            new byte[] { 0x92, 0x01, 0x02, 0x01 },
            PlayStationCalTarget.StickRange,
            isFinished: true));

        // DualShock 4 NVS Unlock exact sequence [0xA0, 10, 2, 0x3E, 0x71, 0x7F, 0x89]
        var ds4Unlock = PlayStationHardwareCalibrator.BuildDualShock4NvsUnlockReport(64);
        Assert.Equal(new byte[] { 0xA0, 10, 2, 0x3E, 0x71, 0x7F, 0x89 }, ds4Unlock[..7]);
    }

    [Fact]
    public void GamepadInputReportParser_ParsesDualShock4AndDualSenseUsbAndBluetoothReports()
    {
        // DualShock 4 Bluetooth extended 0x11 report
        var ds4Bt = new byte[78];
        ds4Bt[0] = 0x11;
        ds4Bt[3] = 10;   // LX
        ds4Bt[4] = 240;  // LY
        ds4Bt[5] = 132;  // RX
        ds4Bt[6] = 124;  // RY
        ds4Bt[10] = 255; // L2
        ds4Bt[11] = 128; // R2

        Assert.True(GamepadInputReportParser.TryParseDualShock4Axes(
            ds4Bt, out int lx, out int ly, out int rx, out int ry, out double l2, out double r2));
        Assert.Equal((10, 240, 132, 124), (lx, ly, rx, ry));
        Assert.Equal(1.0, l2, 3);
        Assert.InRange(r2, 0.49, 0.51);

        // DualSense Bluetooth extended 0x31 report
        var ds5Bt = new byte[78];
        ds5Bt[0] = 0x31;
        ds5Bt[2] = 64;
        ds5Bt[3] = 192;
        ds5Bt[4] = 200;
        ds5Bt[5] = 50;
        ds5Bt[6] = 255;
        ds5Bt[7] = 0;

        Assert.True(GamepadInputReportParser.TryParseDualSenseAxes(
            ds5Bt, isBluetooth: true, out lx, out ly, out rx, out ry, out l2, out r2));
        Assert.Equal((64, 192, 200, 50), (lx, ly, rx, ry));
        Assert.Equal(1.0, l2, 3);
        Assert.Equal(0.0, r2, 3);
    }

    [Fact]
    public void GamepadInputReportParser_MapsXInputToUnifiedUnsignedHidSpace()
    {
        var snap = GamepadInputReportParser.ParseXInputAxes(
            thumbLx: -32768, // Full left -> 0
            thumbLy: 32767,  // Full up -> 0 (screen top!)
            thumbRx: 32767,  // Full right -> 65535
            thumbRy: -32768, // Full down -> 65535 (screen bottom!)
            leftTrigger: 255,
            rightTrigger: 0,
            isWireless: true,
            sourceLabel: "XInput BT");

        Assert.Equal(0, snap.RawLeftX);
        Assert.Equal(0, snap.RawLeftY);
        Assert.Equal(65535, snap.RawRightX);
        Assert.Equal(65535, snap.RawRightY);
        Assert.Equal(1.0, snap.LeftTrigger, 3);
        Assert.Equal(0.0, snap.RightTrigger, 3);
        Assert.True(snap.IsWireless);
        Assert.Equal(DirectInputAxisMap.Xbox, snap.AxisMap);
    }

    [Fact]
    public void DeviceConfigSettings_CloneDeepCopiesGamepadCalibrationAcrossProfiles()
    {
        var original = new DeviceConfigSettings
        {
            GamepadCalibration = new GamepadCalibrationSettings
            {
                AxisRangeMin = 0,
                AxisRangeMax = 65535,
                LeftStick = new StickAxisCalibration
                {
                    MinX = 100,
                    CenterX = 33000,
                    MaxX = 65000,
                    InnerDeadzonePercent = 8.0,
                    IsCalibrated = true
                }
            }
        };

        var clone = original.Clone();
        clone.GamepadCalibration!.LeftStick.InnerDeadzonePercent = 15.0;

        Assert.Equal(8.0, original.GamepadCalibration.LeftStick.InnerDeadzonePercent);
        Assert.Equal(15.0, clone.GamepadCalibration.LeftStick.InnerDeadzonePercent);
    }
}
