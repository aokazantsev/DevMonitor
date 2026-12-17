using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace DevMonitor
{
    internal sealed class OverlayForm : Form
    {
        private const int WsExLayered = 0x80000;
        private const int WsExToolWindow = 0x80;
        private const int WmNcLButtonDown = 0xA1;
        private const int WmEnterSizeMove = 0x231;
        private const int WmExitSizeMove = 0x232;
        private const int HtCaption = 0x2;
        private const int RefreshIntervalMs = 1000;

        private const int WindowWidth = 232;
        private const int ContentPadding = 12;
        private const int RowHeight = 20;
        private const int LabelGap = 6;
        private const int GroupGap = 11;
        private const int CornerRadius = 14;
        private const float FontSizePx = 13f;

        private static readonly Color Background = Color.FromArgb(232, 246, 248, 251);
        private static readonly Color Border = Color.FromArgb(40, 15, 23, 42);
        private static readonly Color Divider = Color.FromArgb(36, 15, 23, 42);
        private static readonly Color LabelText = Color.FromArgb(255, 71, 85, 105);
        private static readonly Color NormalText = Color.FromArgb(255, 15, 23, 42);
        private static readonly Color WarningText = Color.FromArgb(255, 146, 64, 14);
        private static readonly Color CriticalText = Color.FromArgb(255, 185, 28, 28);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        private readonly MetricsCollector collector = new MetricsCollector();
        private readonly HistoryRecorder recorder = new HistoryRecorder();
        private readonly WeekDayVisibility weekDayVisibility = new WeekDayVisibility();
        private StatisticsForm statisticsForm;
        private SettingsForm settingsForm;
        private readonly WindowPositionStore positionStore = new WindowPositionStore();
        private readonly Timer refreshTimer = new Timer();
        private readonly float scale;
        private readonly Font labelFont;
        private readonly Font valueFont;
        private Bitmap canvas;
        private Graphics canvasGraphics;
        private GraphicsPath backgroundShape;
        private readonly Brush backgroundBrush = new SolidBrush(Background);
        private readonly Brush labelBrush = new SolidBrush(LabelText);
        private readonly Brush normalBrush = new SolidBrush(NormalText);
        private readonly Brush warningBrush = new SolidBrush(WarningText);
        private readonly Brush criticalBrush = new SolidBrush(CriticalText);
        private readonly Pen borderPen;
        private readonly Pen dividerPen;
        private readonly StringFormat leftAligned = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        private readonly StringFormat segmentFormat = CreateSegmentFormat();
        private string lastSignature;
        private readonly NotifyIcon trayIcon = new NotifyIcon();
        private const string OverlayMenuKey = "overlay";
        private readonly MenuClickToggle menuToggle = new MenuClickToggle();
        private readonly ToolStripMenuItem toggleItem = new ToolStripMenuItem();
        private readonly ToolStripMenuItem startupItem = new ToolStripMenuItem("Запускать при входе в Windows");
        private readonly ToolStripMenuItem sensorProblemItem = new ToolStripMenuItem { Enabled = false };
        private readonly ToolStripMenuItem retrySensorsItem = new ToolStripMenuItem("Проверить датчики снова");
        private readonly ToolStripSeparator sensorSeparator = new ToolStripSeparator();
        private readonly List<ToolStripItem> sandboxItems = new List<ToolStripItem>();
        private MetricsSnapshot lastSnapshot;
        private int liftedBy;
        private DateTime lastSlowTickLogUtc = DateTime.MinValue;
        private const int SlowTickMs = 2000;
        private bool? isStartupEnabled;
        private bool startupQueryRunning;
        private const int TrayTextLimit = 63;
        private const string TrayIconResource = "DevMonitor.app.ico";
        private const int BalloonMs = 4000;
        private bool updateBalloonShown;
        private bool usageStarted;
        private Point moveStartLocation;

        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Text = "DevMonitor";

            scale = ReadDpiScale();
            labelFont = new Font("Segoe UI", FontSizePx * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            valueFont = new Font("Segoe UI Semibold", FontSizePx * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            Size = new Size(Scaled(WindowWidth), ContentHeight(MetricRowsFormatter.BaseGroupSizes));
            Location = positionStore.Load(Size);
            ConfigureTrayIcon();

            CreateCanvas();
            borderPen = new Pen(Border, Math.Max(1f, scale));
            dividerPen = new Pen(Divider, Math.Max(1f, scale));

            refreshTimer.Interval = RefreshIntervalMs;
            refreshTimer.Tick += OnRefreshTick;
        }

        private void CreateCanvas()
        {
            canvas = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            canvasGraphics = Graphics.FromImage(canvas);
            canvasGraphics.SmoothingMode = SmoothingMode.AntiAlias;
            canvasGraphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            backgroundShape = RoundedRectangle(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), Scaled(CornerRadius));
        }

        private void DisposeCanvas()
        {
            canvasGraphics.Dispose();
            canvas.Dispose();
            backgroundShape.Dispose();
        }

        private void FitHeight(List<List<MetricRow>> groups)
        {
            var sizes = new int[groups.Count];
            for (int index = 0; index < groups.Count; index++) sizes[index] = groups[index].Count;
            int height = ContentHeight(sizes);
            if (height == Height) return;
            DisposeCanvas();
            int top = Top + liftedBy;
            Rectangle area = Screen.FromPoint(new Point(Left, top)).WorkingArea;
            int overflow = top + height - Math.Max(area.Bottom, top + ContentHeight(MetricRowsFormatter.BaseGroupSizes));
            liftedBy = Math.Max(0, Math.Min(overflow, top - area.Top));
            Bounds = new Rectangle(Left, top - liftedBy, Width, height);
            CreateCanvas();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= WsExLayered | WsExToolWindow;
                return parameters;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            OnRefreshTick(this, EventArgs.Empty);
            refreshTimer.Start();
            StartUsage();
        }

        private void StartUsage()
        {
            if (usageStarted) return;
            usageStarted = true;
            UpdateUsageState();
            Usage.Start();
            UpdateWatcher.Start(OnNewVersion);
        }

        private void OnNewVersion(string version)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((MethodInvoker)delegate { ShowUpdateBalloon(version); });
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void ShowBalloon(string text, ToolTipIcon icon)
        {
            updateBalloonShown = false;
            trayIcon.ShowBalloonTip(BalloonMs, Text, text, icon);
        }

        private void ShowUpdateBalloon(string version)
        {
            trayIcon.ShowBalloonTip(BalloonMs, Text, "Вышла версия " + version + ". Нажми, чтобы скачать и установить.", ToolTipIcon.Info);
            updateBalloonShown = true;
        }

        private void OnBalloonClicked(object sender, EventArgs e)
        {
            if (!updateBalloonShown) return;
            updateBalloonShown = false;
            Usage.Hit("update.notify_open");
            UpdateForm.ShowSingle();
        }

        private void UpdateUsageState()
        {
            if (isStartupEnabled.HasValue) Usage.SetState("autostart", isStartupEnabled.Value);
            else if (!startupQueryRunning)
            {
                startupQueryRunning = true;
                System.Threading.ThreadPool.QueueUserWorkItem(state => OnStartupQueried(QueryStartup()));
            }
            Usage.SetState("auto_update", AutoUpdateCheck.IsEnabled);
            Usage.SetState("crash_reports", CrashReportConsent.IsGiven);
            Usage.SetState("elevated", Program.IsElevated());
            Usage.SetState("overlay_visible", Visible);
            Usage.SetState("hardware_manual", ActiveHardware.IsManualChoice);
            Usage.SetState("cpu_in_catalog", ActiveHardware.IsCpuInCatalog);
            Usage.SetState("gpu_in_catalog", ActiveHardware.IsGpuInCatalog);
            UpdateSensorState();
        }

        private static bool? QueryStartup()
        {
            try
            {
                return Autostart.IsEnabled();
            }
            catch (Exception error)
            {
                AppLog.Append("autostart query failed: " + error.Message);
                return null;
            }
        }

        private void OnStartupQueried(bool? enabled)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((MethodInvoker)delegate
                {
                    startupQueryRunning = false;
                    if (isStartupEnabled.HasValue || !enabled.HasValue) return;
                    isStartupEnabled = enabled;
                    Usage.SetState("autostart", enabled.Value);
                });
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void UpdateSensorState()
        {
            Usage.SetState("cpu_temperature", collector.CpuTemperatureProblem == null);
            Usage.SetState("gpu_sensor", collector.GpuProblem == null);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Right) return;
            if (menuToggle.ConsumeRelease(OverlayMenuKey)) return;
            Usage.Hit("overlay.menu");
            menuToggle.Opened(OverlayMenuKey);
            trayIcon.ContextMenuStrip.Show(this, e.Location);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            menuToggle.PressStarted(e.Button == MouseButtons.Right ? OverlayMenuKey : null, Environment.TickCount);
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
        }

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (message.Msg == WmEnterSizeMove)
            {
                moveStartLocation = Location;
                return;
            }
            if (message.Msg != WmExitSizeMove) return;
            if (Location == moveStartLocation) return;
            liftedBy = 0;
            Usage.Hit("overlay.move");
            positionStore.Save(Location);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                refreshTimer.Dispose();
                collector.Dispose();
                labelFont.Dispose();
                valueFont.Dispose();
                DisposeCanvas();
                borderPen.Dispose();
                dividerPen.Dispose();
                foreach (Brush brush in new[] { backgroundBrush, labelBrush, normalBrush, warningBrush, criticalBrush })
                {
                    brush.Dispose();
                }
                leftAligned.Dispose();
                segmentFormat.Dispose();
            }
            base.Dispose(disposing);
        }

        private void OnRefreshTick(object sender, EventArgs e)
        {
            var watch = Stopwatch.StartNew();
            MetricsSnapshot snapshot = collector.Collect();
            if (watch.ElapsedMilliseconds > SlowTickMs && DateTime.UtcNow - lastSlowTickLogUtc > TimeSpan.FromMinutes(1))
            {
                lastSlowTickLogUtc = DateTime.UtcNow;
                AppLog.Append("slow sensor read: " + watch.ElapsedMilliseconds + " ms");
            }
            lastSnapshot = snapshot;
            recorder.Record(snapshot, DateTime.Now);
            UpdateSensorState();
            List<List<MetricRow>> groups = MetricRowsFormatter.Format(snapshot);
            UpdateTrayText(groups);
            if (!Visible) return;
            string signature = Signature(groups);
            if (signature == lastSignature) return;
            lastSignature = signature;

            FitHeight(groups);
            canvasGraphics.Clear(Color.Transparent);
            canvasGraphics.FillPath(backgroundBrush, backgroundShape);
            canvasGraphics.DrawPath(borderPen, backgroundShape);
            DrawGroups(groups);
            LayeredWindowPainter.Paint(Handle, Location, canvas);
        }

        private void DrawGroups(List<List<MetricRow>> groups)
        {
            float left = Scaled(ContentPadding);
            float right = Width - Scaled(ContentPadding);
            float rowHeight = Scaled(RowHeight);
            float gap = Scaled(GroupGap);
            float top = Scaled(ContentPadding);
            for (int groupIndex = 0; groupIndex < groups.Count; groupIndex++)
            {
                if (groupIndex > 0)
                {
                    float dividerY = (float)Math.Round(top + gap / 2f) + 0.5f;
                    canvasGraphics.DrawLine(dividerPen, left, dividerY, right, dividerY);
                    top += gap;
                }
                foreach (MetricRow row in groups[groupIndex])
                {
                    var cell = new RectangleF(left, top, right - left, rowHeight);
                    float valueLeft = DrawSegmentsRightAligned(row.Segments, cell);
                    float labelWidth = canvasGraphics.MeasureString(row.Label, labelFont, PointF.Empty, segmentFormat).Width;
                    RectangleF labelCell = labelWidth <= valueLeft - left
                        ? cell
                        : new RectangleF(left, top, Math.Max(0f, valueLeft - left - Scaled(LabelGap)), rowHeight);
                    canvasGraphics.DrawString(row.Label, labelFont, labelBrush, labelCell, leftAligned);
                    top += rowHeight;
                }
            }
        }

        private float DrawSegmentsRightAligned(ValueSegment[] segments, RectangleF cell)
        {
            float x = cell.Right;
            for (int index = segments.Length - 1; index >= 0; index--)
            {
                float width = canvasGraphics.MeasureString(segments[index].Text, valueFont, PointF.Empty, segmentFormat).Width;
                x -= width;
                var segmentCell = new RectangleF(x, cell.Top, width + 1f, cell.Height);
                canvasGraphics.DrawString(segments[index].Text, valueFont, BrushOf(segments[index].Severity), segmentCell, segmentFormat);
            }
            return x;
        }

        private static StringFormat CreateSegmentFormat()
        {
            var format = (StringFormat)StringFormat.GenericTypographic.Clone();
            format.LineAlignment = StringAlignment.Center;
            format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
            return format;
        }

        private Brush BrushOf(Severity severity)
        {
            switch (severity)
            {
                case Severity.Critical:
                    return criticalBrush;
                case Severity.Warning:
                    return warningBrush;
                default:
                    return normalBrush;
            }
        }

        private static string Signature(List<List<MetricRow>> groups)
        {
            var builder = new StringBuilder();
            foreach (List<MetricRow> group in groups)
            {
                foreach (MetricRow row in group)
                {
                    builder.Append(row.Label);
                    foreach (ValueSegment segment in row.Segments)
                    {
                        builder.Append('|').Append(segment.Text).Append('#').Append((int)segment.Severity);
                    }
                    builder.Append(';');
                }
            }
            return builder.ToString();
        }

        private int ContentHeight(int[] groupSizes)
        {
            int rows = 0;
            foreach (int size in groupSizes) rows += size;
            int gaps = groupSizes.Length - 1;
            return Scaled(ContentPadding * 2 + RowHeight * rows + GroupGap * gaps);
        }

        private static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
        {
            float diameter = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void ConfigureTrayIcon()
        {
            trayIcon.Icon = LoadTrayIcon();
            trayIcon.Text = Text;
            trayIcon.ContextMenuStrip = BuildMenu();
            trayIcon.MouseClick += OnTrayIconClick;
            trayIcon.BalloonTipClicked += OnBalloonClicked;
            trayIcon.Visible = true;
        }

        private static Icon LoadTrayIcon()
        {
            using (System.IO.Stream stream = typeof(OverlayForm).Assembly.GetManifestResourceStream(TrayIconResource))
            {
                if (stream != null) return new Icon(stream, SystemInformation.SmallIconSize);
            }
            return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }

        private ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Closed += (sender, e) => menuToggle.OnClosed(e.CloseReason, Environment.TickCount);
            retrySensorsItem.Click += delegate
            {
                Usage.Hit("menu.retry_sensors");
                RetrySensors();
            };
            menu.Items.Add(sensorProblemItem);
            menu.Items.Add(retrySensorsItem);
            menu.Items.Add(sensorSeparator);
            toggleItem.Click += delegate
            {
                Usage.Hit(Visible ? "menu.overlay_hide" : "menu.overlay_show");
                ToggleOverlay();
            };
            menu.Items.Add(toggleItem);
            menu.Items.Add("Статистика…", null, delegate
            {
                Usage.Hit("menu.statistics");
                ShowStatistics();
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Настройки…", null, delegate
            {
                Usage.Hit("menu.settings");
                ShowSettings();
            });
            menu.Items.Add("Журнал", null, delegate
            {
                Usage.Hit("menu.journal");
                OpenLog();
            });
            startupItem.Click += delegate
            {
                Usage.Hit(startupItem.Checked ? "menu.autostart_off" : "menu.autostart_on");
                ToggleStartup();
            };
            menu.Items.Add(startupItem);
            menu.Items.Add("Проверить обновление…", null, delegate
            {
                Usage.Hit("menu.update_check");
                UpdateForm.ShowSingle();
            });
            menu.Items.Add("О приложении…", null, delegate
            {
                Usage.Hit("menu.about");
                AboutForm.ShowSingle();
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выход", null, delegate
            {
                Usage.Hit("menu.exit");
                Close();
            });
            menu.Opening += delegate
            {
                toggleItem.Text = Visible ? "Свернуть в трей" : "Развернуть";
                string problem = SensorProblem();
                sensorProblemItem.Text = problem ?? "";
                sensorProblemItem.Visible = problem != null;
                retrySensorsItem.Visible = problem != null;
                ShowSandboxItems(menu);
                sensorSeparator.Visible = problem != null;
                if (!isStartupEnabled.HasValue) isStartupEnabled = Autostart.IsEnabled();
                startupItem.Checked = isStartupEnabled.Value;
            };
            return menu;
        }

        private string SensorProblem()
        {
            var problems = new List<string>();
            if (collector.CpuTemperatureProblem != null) problems.Add("Температура CPU " + collector.CpuTemperatureProblem);
            if (collector.GpuProblem != null) problems.Add("Видеокарта NVIDIA " + collector.GpuProblem);
            return problems.Count == 0 ? null : string.Join(Environment.NewLine, problems.ToArray());
        }

        private void ShowSandboxItems(ContextMenuStrip menu)
        {
            foreach (ToolStripItem item in sandboxItems)
            {
                menu.Items.Remove(item);
                item.Dispose();
            }
            sandboxItems.Clear();
            if (lastSnapshot == null || lastSnapshot.Sandbox == null) return;
            ProcessUsageReport processes = lastSnapshot.Processes;
            foreach (string line in SandboxText.Describe(lastSnapshot.Sandbox, processes == null ? null : processes.WslVm))
            {
                sandboxItems.Add(new ToolStripMenuItem(line.Replace("&", "&&")) { Enabled = false });
            }
            sandboxItems.Add(new ToolStripSeparator());
            for (int index = 0; index < sandboxItems.Count; index++) menu.Items.Insert(index, sandboxItems[index]);
        }

        private void RetrySensors()
        {
            collector.RetrySensors();
            ActiveHardware.RefreshGpuZones();
            lastSignature = null;
            OnRefreshTick(this, EventArgs.Empty);
        }

        private static void OpenLog()
        {
            if (!File.Exists(AppLog.FilePath)) AppLog.Append("log opened");
            try
            {
                Process.Start(new ProcessStartInfo(SystemTools.Notepad, "\"" + AppLog.FilePath + "\"") { UseShellExecute = false });
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                AppLog.Append("notepad failed: " + error.Message);
                MessageBox.Show("Не удалось открыть " + AppLog.FilePath + ": " + error.Message, AppIdentity.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnTrayIconClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Usage.Hit(Visible ? "tray.click_hide" : "tray.click_show");
            ToggleOverlay();
        }

        private void ToggleOverlay()
        {
            if (Visible)
            {
                Hide();
                Usage.SetState("overlay_visible", false);
                return;
            }
            Show();
            Usage.SetState("overlay_visible", true);
            lastSignature = null;
            OnRefreshTick(this, EventArgs.Empty);
        }

        private void UpdateTrayText(List<List<MetricRow>> groups)
        {
            var builder = new StringBuilder(Text);
            for (int index = 0; index < MetricRowsFormatter.BaseGroupSizes.Length && index < groups.Count; index++)
            {
                MetricRow row = groups[index][0];
                if (!HasAnyValue(row)) continue;
                builder.Append('\n').Append(row.Label).Append(' ');
                foreach (ValueSegment segment in row.Segments) builder.Append(segment.Text.Trim());
            }
            string text = builder.ToString().Replace("·", " · ");
            if (text.Length > TrayTextLimit) text = text.Substring(0, TrayTextLimit);
            if (trayIcon.Text != text) trayIcon.Text = text;
        }

        private static bool HasAnyValue(MetricRow row)
        {
            foreach (ValueSegment segment in row.Segments)
            {
                foreach (char symbol in segment.Text)
                {
                    if (char.IsDigit(symbol)) return true;
                }
            }
            return false;
        }

        private void ToggleStartup()
        {
            bool wasEnabled = Autostart.IsEnabled();
            string problem = wasEnabled ? Autostart.Disable() : Autostart.Enable(Application.ExecutablePath);
            isStartupEnabled = Autostart.IsEnabled();
            Usage.SetState("autostart", isStartupEnabled.Value);
            if (problem != null)
            {
                MessageBox.Show(problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string message = isStartupEnabled.Value
                ? "DevMonitor будет запускаться при входе в Windows (через 20 с, с правами администратора)."
                : "Автозапуск при входе в Windows выключен.";
            ShowBalloon(message, ToolTipIcon.Info);
        }

        private void ShowSettings()
        {
            if (settingsForm == null || settingsForm.IsDisposed)
            {
                settingsForm = new SettingsForm(UpdateUsageState);
                settingsForm.Show();
                return;
            }
            if (settingsForm.WindowState == FormWindowState.Minimized) settingsForm.WindowState = FormWindowState.Normal;
            settingsForm.Activate();
        }

        private void ShowStatistics()
        {
            if (statisticsForm == null || statisticsForm.IsDisposed)
            {
                statisticsForm = new StatisticsForm(recorder, weekDayVisibility);
                statisticsForm.Show();
                return;
            }
            if (statisticsForm.WindowState == FormWindowState.Minimized) statisticsForm.WindowState = FormWindowState.Normal;
            statisticsForm.Activate();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            AppLog.Append("exit: " + e.CloseReason);
            recorder.Flush();
            trayIcon.Visible = false;
            trayIcon.Dispose();
            if (statisticsForm != null && !statisticsForm.IsDisposed) statisticsForm.Close();
            if (settingsForm != null && !settingsForm.IsDisposed) settingsForm.Close();
            base.OnFormClosed(e);
        }

        private float ReadDpiScale()
        {
            using (Graphics graphics = CreateGraphics())
            {
                return graphics.DpiX / 96f;
            }
        }

        private int Scaled(int value)
        {
            return (int)Math.Round(value * scale);
        }
    }
}
