using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GpuFanControl
{
    public sealed class TrayAppContext : ApplicationContext
    {
        private readonly string _configPath;
        private readonly string _logPath;
        private AppConfig _config;
        private readonly AdlSensorReader _adl;
        private readonly MotherboardFanController _fans;
        private readonly NotifyIcon _trayIcon;
        private readonly ToolStripMenuItem _miGpuStatus;
        private readonly ToolStripMenuItem _miFanStatus;
        private readonly ToolStripMenuItem _miPause;
        private readonly ToolStripMenuItem _miTurbo;
        private readonly System.Windows.Forms.Timer _timer;
        private FileSystemWatcher _watcher;

        private bool _paused;
        private bool _turbo;
        private bool _suspended;
        private int _adlFailCount;
        private Icon _currentIcon;
        private DateTime _lastReloadRequest = DateTime.MinValue;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        public TrayAppContext(string baseDir)
        {
            _configPath = Path.Combine(baseDir, "config.json");
            _logPath = Path.Combine(baseDir, "gpufancontrol.log");

            _config = AppConfig.LoadOrCreate(_configPath);
            _adl = new AdlSensorReader();
            _fans = new MotherboardFanController(_config);

            _miGpuStatus = new ToolStripMenuItem("GPU : lecture...") { Enabled = false };
            _miFanStatus = new ToolStripMenuItem("Ventilos : ...") { Enabled = false };

            _miPause = new ToolStripMenuItem("Pause (rendre la main au BIOS)");
            _miPause.Click += OnTogglePause;

            _miTurbo = new ToolStripMenuItem("Forcer 100% (Turbo)");
            _miTurbo.Click += OnToggleTurbo;

            var miEdit = new ToolStripMenuItem("Ouvrir config.json");
            miEdit.Click += (s, e) => OpenConfigFile();

            var miReload = new ToolStripMenuItem("Recharger config.json");
            miReload.Click += (s, e) => ReloadConfig(true);

            var miExit = new ToolStripMenuItem("Quitter (retour BIOS)");
            miExit.Click += (s, e) => ExitThread();

            var menu = new ContextMenuStrip();
            menu.Items.Add(_miGpuStatus);
            menu.Items.Add(_miFanStatus);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_miPause);
            menu.Items.Add(_miTurbo);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miEdit);
            menu.Items.Add(miReload);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miExit);

            _trayIcon = new NotifyIcon
            {
                ContextMenuStrip = menu,
                Visible = true,
                Text = "GpuFanControl"
            };
            UpdateTrayIcon(0, false, false);

            SetupWatcher(baseDir);

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionEnding += OnSessionEnding;
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

            _timer = new System.Windows.Forms.Timer { Interval = _config.PollIntervalMs };
            _timer.Tick += OnTick;
            _timer.Start();

            Log("Demarre. MB=" + _fans.MotherboardName + " SuperIO=" + _fans.SuperIoName);
            OnTick(this, EventArgs.Empty);
        }

        private void SetupWatcher(string baseDir)
        {
            try
            {
                _watcher = new FileSystemWatcher(baseDir, "config.json")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                    EnableRaisingEvents = true
                };
                _watcher.Changed += (s, e) => ScheduleAutoReload();
            }
            catch { }
        }

        private void ScheduleAutoReload()
        {
            _lastReloadRequest = DateTime.UtcNow;
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (_lastReloadRequest != DateTime.MinValue && (DateTime.UtcNow - _lastReloadRequest).TotalMilliseconds > 500)
            {
                _lastReloadRequest = DateTime.MinValue;
                ReloadConfig(false);
            }

            if (_suspended)
                return;

            GpuTemps temps = _adl.Read();
            if (!temps.Valid)
            {
                _adlFailCount++;
                if (_adlFailCount == 5)
                {
                    Log("Lecture ADL echouee 5x -> reinit ADL + retour BIOS temporaire.");
                    _fans.RestoreAllDefault();
                    _adl.Initialize();
                }
                else if (_adlFailCount > 5 && _adlFailCount % 10 == 0)
                {
                    _adl.Initialize();
                }

                _fans.UpdateRpmOnly();
                _miGpuStatus.Text = "GPU : capteur indisponible (BIOS actif)";
                UpdateStatusUI(temps, false);
                return;
            }

            _adlFailCount = 0;

            if (_paused)
            {
                _fans.UpdateRpmOnly();
            }
            else
            {
                _fans.ApplyTemps(temps, _turbo);
            }

            UpdateStatusUI(temps, true);
        }

        private void UpdateStatusUI(GpuTemps temps, bool valid)
        {
            if (valid)
            {
                _miGpuStatus.Text = string.Format("9070 XT | HS: {0}°C | VRAM: {1}°C | Edge: {2}°C",
                    temps.HotspotC, temps.VramC, temps.EdgeC);
            }

            string fanMenu = "";
            string fanTip = "";
            foreach (var ch in _fans.Channels)
            {
                if (!ch.Config.Enabled) continue;
                string pwmText = _paused ? "BIOS" : string.Format("{0:0}%", ch.CurrentPwm);
                if (fanMenu.Length > 0) fanMenu += "  |  ";
                fanMenu += string.Format("{0}: {1} ({2} RPM)", ch.Config.Name, pwmText, ch.CurrentRpm);

                string shortName = ch.Config.Name.Replace("SYS_FAN", "F");
                if (fanTip.Length > 0) fanTip += " ";
                fanTip += string.Format("{0}:{1}({2})", shortName, pwmText, ch.CurrentRpm);
            }
            _miFanStatus.Text = fanMenu.Length > 0 ? fanMenu : "Aucun ventilateur actif";

            string tip = valid
                ? string.Format("HS:{0}C VRAM:{1}C\n{2}", temps.HotspotC, temps.VramC, fanTip)
                : string.Format("GPU N/A (BIOS)\n{0}", fanTip);
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            _trayIcon.Text = tip;

            int hotTemp = valid ? Math.Max(temps.HotspotC, temps.VramC) : 0;
            UpdateTrayIcon(hotTemp, _paused, _turbo);
        }

        private void UpdateTrayIcon(int tempC, bool paused, bool turbo)
        {
            Color bg;
            if (paused) bg = Color.FromArgb(100, 110, 120);
            else if (turbo || tempC >= 90) bg = Color.FromArgb(215, 45, 45);
            else if (tempC >= 78) bg = Color.FromArgb(230, 130, 20);
            else if (tempC >= 62) bg = Color.FromArgb(40, 145, 220);
            else bg = Color.FromArgb(35, 165, 90);

            string text = paused ? "II" : (tempC > 0 ? Math.Min(tempC, 99).ToString() : "--");

            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            using (var brush = new SolidBrush(bg))
            using (var font = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.Transparent);
                g.FillEllipse(brush, 1, 1, 30, 30);
                g.DrawString(text, font, Brushes.White, new RectangleF(0, 1, 32, 31), sf);

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    var newIcon = (Icon)Icon.FromHandle(hIcon).Clone();
                    var oldIcon = _currentIcon;
                    _currentIcon = newIcon;
                    _trayIcon.Icon = newIcon;
                    if (oldIcon != null) oldIcon.Dispose();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private void OnTogglePause(object sender, EventArgs e)
        {
            _paused = !_paused;
            _miPause.Checked = _paused;
            if (_paused)
            {
                _turbo = false;
                _miTurbo.Checked = false;
                _fans.RestoreAllDefault();
                Log("Mis en pause -> retour BIOS.");
            }
            else
            {
                _fans.ResetChannelInit();
                Log("Reprise du controle logiciel.");
            }
            OnTick(this, EventArgs.Empty);
        }

        private void OnToggleTurbo(object sender, EventArgs e)
        {
            _turbo = !_turbo;
            _miTurbo.Checked = _turbo;
            if (_turbo)
            {
                _paused = false;
                _miPause.Checked = false;
                Log("Mode Turbo 100% active.");
            }
            else
            {
                Log("Mode Turbo desactive.");
            }
            OnTick(this, EventArgs.Empty);
        }

        private void OpenConfigFile()
        {
            try { Process.Start("notepad.exe", _configPath); } catch { }
        }

        private void ReloadConfig(bool showBalloon)
        {
            try
            {
                var newCfg = AppConfig.LoadOrCreate(_configPath);
                _config = newCfg;
                _timer.Interval = _config.PollIntervalMs;
                _fans.BindConfig(_config);
                Log("config.json recharge.");
                if (showBalloon)
                    _trayIcon.ShowBalloonTip(2000, "GpuFanControl", "config.json rechargé.", ToolTipIcon.Info);
                OnTick(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Log("Erreur chargement config.json: " + ex.Message);
                if (showBalloon)
                    _trayIcon.ShowBalloonTip(3500, "GpuFanControl - Erreur config", ex.Message, ToolTipIcon.Error);
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                _suspended = true;
                _fans.RestoreAllDefault();
                Log("Mise en veille -> retour BIOS.");
            }
            else if (e.Mode == PowerModes.Resume)
            {
                _suspended = false;
                _fans.ResetChannelInit();
                _adl.Initialize();
                Log("Sortie de veille -> reprise controle.");
            }
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            CleanupHardware();
        }

        private void OnProcessExit(object sender, EventArgs e)
        {
            CleanupHardware();
        }

        private void CleanupHardware()
        {
            try { _fans.RestoreAllDefault(); } catch { }
        }

        protected override void ExitThreadCore()
        {
            _timer.Stop();
            if (_watcher != null) _watcher.Dispose();
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionEnding -= OnSessionEnding;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;

            Log("Fermeture -> retour controle BIOS.");
            _fans.Dispose();
            _adl.Dispose();

            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            if (_currentIcon != null) _currentIcon.Dispose();

            base.ExitThreadCore();
        }

        private void Log(string msg)
        {
            try
            {
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg + Environment.NewLine;
                File.AppendAllText(_logPath, line);
            }
            catch { }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool createdNew;
            using (var mutex = new Mutex(true, "Global\\GpuFanControl_SingleInstance", out createdNew))
            {
                if (!createdNew)
                    return;

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                string baseDir = AppDomain.CurrentDomain.BaseDirectory;

                // Mode test CLI optionnel : --test-once (affiche 1 lecture et quitte sans modifier les ventilos)
                if (args.Length > 0 && args[0] == "--status")
                {
                    RunStatusCheck(baseDir);
                    return;
                }

                try
                {
                    Application.Run(new TrayAppContext(baseDir));
                }
                catch (Exception ex)
                {
                    try { File.AppendAllText(Path.Combine(baseDir, "gpufancontrol.log"), DateTime.Now + " FATAL: " + ex + Environment.NewLine); } catch { }
                    MessageBox.Show("Erreur GpuFanControl :\n" + ex.Message, "GpuFanControl", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private static void RunStatusCheck(string baseDir)
        {
            var cfg = AppConfig.LoadOrCreate(Path.Combine(baseDir, "config.json"));
            using (var adl = new AdlSensorReader())
            using (var fans = new MotherboardFanController(cfg))
            {
                var t = adl.Read();
                fans.UpdateRpmOnly();
                var lines = new System.Text.StringBuilder();
                lines.AppendLine(string.Format("GPU={0} Valid={1} Edge={2}C Hotspot={3}C VRAM={4}C", t.GpuName, t.Valid, t.EdgeC, t.HotspotC, t.VramC));
                lines.AppendLine(string.Format("MB={0} SuperIO={1}", fans.MotherboardName, fans.SuperIoName));
                foreach (var ch in fans.Channels)
                {
                    lines.AppendLine(string.Format("{0}: CtrlFound={1} RpmFound={2} RPM={3}",
                        ch.Config.Name, ch.ControlSensor != null, ch.RpmSensor != null, ch.CurrentRpm));
                }
                File.WriteAllText(Path.Combine(baseDir, "status.txt"), lines.ToString());
            }
        }
    }
}
