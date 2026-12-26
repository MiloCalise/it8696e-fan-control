using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace GpuFanControl
{
    public class CurvePoint
    {
        public double Temp { get; set; }
        public double Pwm { get; set; }
    }

    public class FanChannelConfig
    {
        public string Name { get; set; }
        public bool Enabled { get; set; }
        public string ControlId { get; set; }
        public string RpmId { get; set; }
        public double MinPwm { get; set; }
        public double MaxPwm { get; set; }
        public List<CurvePoint> HotspotCurve { get; set; }
        public List<CurvePoint> VramCurve { get; set; }
    }

    public class AppConfig
    {
        public int PollIntervalMs { get; set; }
        public double HysteresisC { get; set; }
        public double RampUpPerSec { get; set; }
        public double RampDownPerSec { get; set; }
        public double EmergencyHotspotC { get; set; }
        public double EmergencyVramC { get; set; }
        public List<FanChannelConfig> Fans { get; set; }

        public static AppConfig CreateDefault()
        {
            var defaultHotspot = new List<CurvePoint>
            {
                new CurvePoint { Temp = 45, Pwm = 20 },
                new CurvePoint { Temp = 60, Pwm = 30 },
                new CurvePoint { Temp = 72, Pwm = 45 },
                new CurvePoint { Temp = 82, Pwm = 65 },
                new CurvePoint { Temp = 90, Pwm = 85 },
                new CurvePoint { Temp = 95, Pwm = 100 }
            };

            var defaultVram = new List<CurvePoint>
            {
                new CurvePoint { Temp = 55, Pwm = 20 },
                new CurvePoint { Temp = 70, Pwm = 35 },
                new CurvePoint { Temp = 80, Pwm = 55 },
                new CurvePoint { Temp = 88, Pwm = 80 },
                new CurvePoint { Temp = 94, Pwm = 100 }
            };

            return new AppConfig
            {
                PollIntervalMs = 1000,
                HysteresisC = 2.0,
                RampUpPerSec = 15.0,
                RampDownPerSec = 3.0,
                EmergencyHotspotC = 98.0,
                EmergencyVramC = 96.0,
                Fans = new List<FanChannelConfig>
                {
                    new FanChannelConfig
                    {
                        Name = "SYS_FAN1",
                        Enabled = true,
                        ControlId = "/lpc/it8696e/0/control/1",
                        RpmId = "/lpc/it8696e/0/fan/1",
                        MinPwm = 20,
                        MaxPwm = 100,
                        HotspotCurve = CloneCurve(defaultHotspot),
                        VramCurve = CloneCurve(defaultVram)
                    },
                    new FanChannelConfig
                    {
                        Name = "SYS_FAN2",
                        Enabled = true,
                        ControlId = "/lpc/it8696e/0/control/2",
                        RpmId = "/lpc/it8696e/0/fan/2",
                        MinPwm = 20,
                        MaxPwm = 100,
                        HotspotCurve = CloneCurve(defaultHotspot),
                        VramCurve = CloneCurve(defaultVram)
                    }
                }
            };
        }

        private static List<CurvePoint> CloneCurve(List<CurvePoint> src)
        {
            var list = new List<CurvePoint>();
            foreach (var p in src)
                list.Add(new CurvePoint { Temp = p.Temp, Pwm = p.Pwm });
            return list;
        }

        public static AppConfig LoadOrCreate(string path)
        {
            if (!File.Exists(path))
            {
                var def = CreateDefault();
                Save(path, def);
                return def;
            }

            string json = File.ReadAllText(path, Encoding.UTF8);
            var ser = new JavaScriptSerializer();
            var cfg = ser.Deserialize<AppConfig>(json);
            if (cfg == null || cfg.Fans == null || cfg.Fans.Count == 0)
                throw new InvalidDataException("config.json invalide ou sans ventilateurs.");

            if (cfg.PollIntervalMs < 250) cfg.PollIntervalMs = 250;
            if (cfg.PollIntervalMs > 10000) cfg.PollIntervalMs = 10000;
            if (cfg.RampUpPerSec <= 0) cfg.RampUpPerSec = 15.0;
            if (cfg.RampDownPerSec <= 0) cfg.RampDownPerSec = 3.0;
            if (cfg.EmergencyHotspotC <= 0) cfg.EmergencyHotspotC = 98.0;
            if (cfg.EmergencyVramC <= 0) cfg.EmergencyVramC = 96.0;

            foreach (var f in cfg.Fans)
            {
                if (f.HotspotCurve != null) f.HotspotCurve.Sort((a, b) => a.Temp.CompareTo(b.Temp));
                if (f.VramCurve != null) f.VramCurve.Sort((a, b) => a.Temp.CompareTo(b.Temp));
                if (f.MinPwm < 0) f.MinPwm = 0;
                if (f.MaxPwm <= 0 || f.MaxPwm > 100) f.MaxPwm = 100;
                if (f.MinPwm > f.MaxPwm) f.MinPwm = f.MaxPwm;
            }
            return cfg;
        }

        public static void Save(string path, AppConfig cfg)
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"PollIntervalMs\": " + cfg.PollIntervalMs + ",");
            sb.AppendLine("  \"HysteresisC\": " + cfg.HysteresisC.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"RampUpPerSec\": " + cfg.RampUpPerSec.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"RampDownPerSec\": " + cfg.RampDownPerSec.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"EmergencyHotspotC\": " + cfg.EmergencyHotspotC.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"EmergencyVramC\": " + cfg.EmergencyVramC.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"Fans\": [");
            for (int i = 0; i < cfg.Fans.Count; i++)
            {
                var f = cfg.Fans[i];
                sb.AppendLine("    {");
                sb.AppendLine("      \"Name\": \"" + Escape(f.Name) + "\",");
                sb.AppendLine("      \"Enabled\": " + (f.Enabled ? "true" : "false") + ",");
                sb.AppendLine("      \"ControlId\": \"" + Escape(f.ControlId) + "\",");
                sb.AppendLine("      \"RpmId\": \"" + Escape(f.RpmId) + "\",");
                sb.AppendLine("      \"MinPwm\": " + f.MinPwm.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",");
                sb.AppendLine("      \"MaxPwm\": " + f.MaxPwm.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",");
                sb.AppendLine("      \"HotspotCurve\": [");
                AppendCurve(sb, f.HotspotCurve);
                sb.AppendLine("      ],");
                sb.AppendLine("      \"VramCurve\": [");
                AppendCurve(sb, f.VramCurve);
                sb.AppendLine("      ]");
                sb.AppendLine("    }" + (i < cfg.Fans.Count - 1 ? "," : ""));
            }
            sb.AppendLine("  ]");
            sb.AppendLine("}");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private static void AppendCurve(StringBuilder sb, List<CurvePoint> curve)
        {
            if (curve == null) return;
            for (int j = 0; j < curve.Count; j++)
            {
                var p = curve[j];
                sb.Append("        { \"Temp\": ");
                sb.Append(p.Temp.ToString(System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(", \"Pwm\": ");
                sb.Append(p.Pwm.ToString(System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(" }");
                sb.AppendLine(j < curve.Count - 1 ? "," : "");
            }
        }

        private static string Escape(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }
}
