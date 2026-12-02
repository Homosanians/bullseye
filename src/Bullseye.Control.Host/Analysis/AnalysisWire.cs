using Bullseye.Control.Domain.Analysis;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Analysis;

/// <summary>The <see cref="AnalysisPlan"/> in the AI host's contract. Field for field: everything it carries comes from the analysis plan.</summary>
public static class AnalysisWire
{
    public static Wire.AnalysisConfiguration ToWire(AnalysisPlan plan, long version)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var configuration = new Wire.AnalysisConfiguration
        {
            Version = version,
            SiteId = plan.SiteId,
            Model = plan.Model,
            HwDecode = plan.HardwareDecode,
        };
        foreach (CameraAnalysisPlan camera in plan.Cameras)
        {
            var wire = new Wire.CameraAnalysis
            {
                CameraId = camera.CameraId,
                Detector = camera.Detector,
                MotionSource = camera.MotionSource,
                WakeAlways = DetectorWake.Has(camera.Wake, DetectorWake.Always),
                WakeMotion = DetectorWake.Has(camera.Wake, DetectorWake.Motion),
                WakeCameraEvents = DetectorWake.Has(camera.Wake, DetectorWake.CameraEvents),
                WakeSound = DetectorWake.Has(camera.Wake, DetectorWake.Sound),
                MeasureMotion = camera.MeasureMotion,
                MotionSensitivity = camera.MotionSensitivity,
                MotionEventSensitivity = camera.MotionEventSensitivity,
                RateFps = camera.RateFps,
                MinScore = camera.MinScore,
                MinBoxHeight = camera.MinBoxHeight,
                Ptz = camera.Ptz,
                PtzAwayAlerts = camera.PtzAwayAlerts,
                WeakFloor = camera.WeakFloor,
                MotionLookbackSeconds = camera.MotionLookbackSeconds,
                RecheckSkipped = camera.RecheckSkipped,
            };
            wire.Labels.AddRange(camera.Labels);
            wire.Modules.AddRange(camera.ModulesOn);
            foreach (ZoneAnalysisPlan zone in camera.Zones)
            {
                var wireZone = new Wire.Zone { Id = zone.Id, Kind = zone.Kind, MinBoxHeight = zone.MinBoxHeight };
                wireZone.Points.AddRange(zone.Points.Select(point => new Wire.Point { X = (float)point.X, Y = (float)point.Y }));
                wireZone.Labels.AddRange(zone.Labels);
                wire.Zones.Add(wireZone);
            }

            configuration.Cameras.Add(wire);
        }

        return configuration;
    }
}
