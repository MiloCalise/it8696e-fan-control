using System;
using System.Collections.Generic;
using LibreHardwareMonitor.Hardware;

namespace GpuFanControl
{
    public class FanChannelState
    {
        public FanChannelConfig Config { get; set; }
        public ISensor ControlSensor { get; set; }
        public ISensor RpmSensor { get; set; }
        public double FilteredHotspotC { get; set; }
        public double FilteredVramC { get; set; }
        public double CurrentPwm { get; set; }
        public double TargetPwm { get; set; }
        public int CurrentRpm { get; set; }
        public bool Initialized { get; set; }
        public bool IsControlled { get; set; }
    }

    public sealed class MotherboardFanController : IDisposable
    {
        private readonly Computer _computer;
        private readonly List<IHardware> _subHardware = new List<IHardware>();
        private readonly Dictionary<string, ISensor> _sensorsById = new Dictionary<string, ISensor>(StringComparer.OrdinalIgnoreCase);
        private readonly List<FanChannelState> _channels = new List<FanChannelState>();
        private AppConfig _config;
        private DateTime _lastTickUtc = DateTime.UtcNow;

        public IReadOnlyList<FanChannelState> Channels { get { return _channels; } }
        public string MotherboardName { get; private set; }
        public string SuperIoName { get; private set; }

        public MotherboardFanController(AppConfig config)
        {
            _config = config;
            _computer = new Computer
            {
                IsMotherboardEnabled = true,
                IsCpuEnabled = false,
                IsGpuEnabled = false,
                IsMemoryEnabled = false,
                IsStorageEnabled = false,
                IsNetworkEnabled = false,
                IsControllerEnabled = false,
                IsPsuEnabled = false,
                IsBatteryEnabled = false
            };
            _computer.Open();
            DiscoverHardware();
            BindConfig(config);
        }

        private void DiscoverHardware()
        {
            _subHardware.Clear();
            _sensorsById.Clear();

            foreach (var hw in _computer.Hardware)
            {
                hw.Update();
                MotherboardName = hw.Name;
                RegisterSensors(hw);
                foreach (var sub in hw.SubHardware)
                {
                    sub.Update();
                    SuperIoName = sub.Name;
                    _subHardware.Add(sub);
                    RegisterSensors(sub);
                }
            }
        }

        private void RegisterSensors(IHardware hw)
        {
            foreach (var s in hw.Sensors)
            {
                if (s.SensorType == SensorType.Control || s.SensorType == SensorType.Fan)
                {
                    _sensorsById[s.Identifier.ToString()] = s;
                }
            }
        }

        public void BindConfig(AppConfig config)
        {
            RestoreAllDefault();
            _config = config;
            _channels.Clear();

            foreach (var fc in config.Fans)
            {
                ISensor ctrl = null;
                ISensor rpm = null;
                if (!string.IsNullOrEmpty(fc.ControlId)) _sensorsById.TryGetValue(fc.ControlId, out ctrl);
                if (!string.IsNullOrEmpty(fc.RpmId)) _sensorsById.TryGetValue(fc.RpmId, out rpm);

                _channels.Add(new FanChannelState
                {
                    Config = fc,
                    ControlSensor = ctrl,
                    RpmSensor = rpm,
                    Initialized = false,
                    IsControlled = false
                });
            }
            _lastTickUtc = DateTime.UtcNow;
        }

        public void UpdateRpmOnly()
        {
            foreach (var sub in _subHardware)
                sub.Update();

            foreach (var ch in _channels)
            {
                if (ch.RpmSensor != null && ch.RpmSensor.Value.HasValue)
                    ch.CurrentRpm = (int)Math.Round(ch.RpmSensor.Value.Value);
            }
        }

        public void ApplyTemps(GpuTemps temps, bool forceTurbo)
        {
            DateTime now = DateTime.UtcNow;
            double dt = (now - _lastTickUtc).TotalSeconds;
            if (dt <= 0.05 || dt > 10.0) dt = _config.PollIntervalMs / 1000.0;
            _lastTickUtc = now;

            bool emergency = temps.HotspotC >= _config.EmergencyHotspotC || temps.VramC >= _config.EmergencyVramC;

            foreach (var ch in _channels)
            {
                if (!ch.Config.Enabled || ch.ControlSensor == null || ch.ControlSensor.Control == null)
                    continue;

                if (!ch.Initialized)
                {
                    ch.FilteredHotspotC = temps.HotspotC;
                    ch.FilteredVramC = temps.VramC;
                    ch.CurrentPwm = EvaluateTargetPwm(ch.Config, ch.FilteredHotspotC, ch.FilteredVramC);
                    ch.Initialized = true;
                }
                else
                {
                    ch.FilteredHotspotC = ApplyHysteresis(ch.FilteredHotspotC, temps.HotspotC, _config.HysteresisC);
                    ch.FilteredVramC = ApplyHysteresis(ch.FilteredVramC, temps.VramC, _config.HysteresisC);
                }

                double target = (forceTurbo || emergency)
                    ? 100.0
                    : EvaluateTargetPwm(ch.Config, ch.FilteredHotspotC, ch.FilteredVramC);

                ch.TargetPwm = target;

                if (forceTurbo || emergency)
                {
                    ch.CurrentPwm = 100.0;
                }
                else if (target > ch.CurrentPwm)
                {
                    double maxStep = _config.RampUpPerSec * dt;
                    ch.CurrentPwm = Math.Min(target, ch.CurrentPwm + maxStep);
                }
                else if (target < ch.CurrentPwm)
                {
                    double maxStep = _config.RampDownPerSec * dt;
                    ch.CurrentPwm = Math.Max(target, ch.CurrentPwm - maxStep);
                }

                float pwmToWrite = (float)Math.Round(Clamp(ch.CurrentPwm, ch.Config.MinPwm, ch.Config.MaxPwm));
                if (forceTurbo || emergency) pwmToWrite = 100.0f;

                ch.ControlSensor.Control.SetSoftware(pwmToWrite);
                ch.IsControlled = true;
            }

            UpdateRpmOnly();
        }

        private static double ApplyHysteresis(double current, double measured, double hysteresis)
        {
            if (measured >= current)
                return measured; // Monte tout de suite
            if (current - measured >= hysteresis)
                return measured; // Descend seulement au-delà du seuil d'hystérésis
            return current;
        }

        private static double EvaluateTargetPwm(FanChannelConfig fc, double hotspotC, double vramC)
        {
            double pHotspot = Interpolate(fc.HotspotCurve, hotspotC);
            double pVram = Interpolate(fc.VramCurve, vramC);
            double maxP = Math.Max(pHotspot, pVram);
            return Clamp(maxP, fc.MinPwm, fc.MaxPwm);
        }

        private static double Interpolate(List<CurvePoint> curve, double temp)
        {
            if (curve == null || curve.Count == 0)
                return 0.0;

            if (temp <= curve[0].Temp)
                return curve[0].Pwm;

            int last = curve.Count - 1;
            if (temp >= curve[last].Temp)
                return curve[last].Pwm;

            for (int i = 0; i < last; i++)
            {
                var p0 = curve[i];
                var p1 = curve[i + 1];
                if (temp >= p0.Temp && temp <= p1.Temp)
                {
                    double span = p1.Temp - p0.Temp;
                    if (span <= 0.0001) return p1.Pwm;
                    double t = (temp - p0.Temp) / span;
                    return p0.Pwm + t * (p1.Pwm - p0.Pwm);
                }
            }
            return curve[last].Pwm;
        }

        private static double Clamp(double val, double min, double max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }

        public void RestoreAllDefault()
        {
            foreach (var ch in _channels)
            {
                try
                {
                    if (ch.IsControlled && ch.ControlSensor != null && ch.ControlSensor.Control != null)
                    {
                        ch.ControlSensor.Control.SetDefault();
                        ch.IsControlled = false;
                    }
                }
                catch { }
            }
        }

        public void ResetChannelInit()
        {
            foreach (var ch in _channels)
                ch.Initialized = false;
        }

        public void Dispose()
        {
            RestoreAllDefault();
            try { _computer.Close(); } catch { }
        }
    }
}
