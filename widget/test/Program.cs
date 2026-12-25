using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace OpenCodeWidget
{
    public class WidgetConfig
    {
        public int Lines = 2;
        public string SessionId = "";
        public bool AlwaysOnTop = true;
        public bool Pinned = false;
        public double Opacity = 1.0;
        public bool VoiceEnabled = true;
        public bool UseHex = false;
        public string VoiceLanguage = "ru";
        public int VoiceSendDelay = 3;
        public bool SpeakReplies = true;
        public bool GoogleVoice = false;
        public bool HasPosition = false;
        public int X = 0;
        public int Y = 0;
    }

    public class ApiException : Exception
    {
        public int StatusCode;
        public ApiException(int statusCode, string message, Exception inner) : base(message, inner)
        {
            StatusCode = statusCode;
        }
    }

    public class WidgetForm : Form
    {
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 2;
        private const int WidgetWidth = 920;
        private const int Radius = 18;
        private const int MiniWidth = 280;
        private const int MiniHeight = 38;
        private const int MiniRadius = 12;
        private const int BubbleWidth = 360, BubbleHeight = 122, BubbleGap = 14;
        private Point _miniAnchor;
        private bool _bubbleVisible, _barAtTop;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_LAYERED = 0x80000;
        private const int LWA_ALPHA = 0x2;

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        private readonly System.Windows.Forms.Timer _taskbarCheck = new System.Windows.Forms.Timer { Interval = 150 };

        private readonly string _appDir;
        private readonly string _dataDir;
        private readonly string _configPath;
        private readonly WidgetConfig _config;
        private readonly JavaScriptSerializer _json;
        private readonly object _jsonLock = new object();
        private readonly object _sync = new object();
        private readonly object _sessionLock = new object();
        private readonly object _connLock = new object();

        private VoiceCapture _voice;
        private bool _voiceFocused;
        private readonly System.Windows.Forms.Timer _captureCheck = new System.Windows.Forms.Timer { Interval = 1200 };
        private int _capturePosition, _captureRetries;
        private SpeechSynthesizer _speaker;
        private System.Speech.Synthesis.Prompt _localSpeech;
        private bool _playingReply;
        private string _speechText = "";
        private int _speechOffset;
        private readonly Queue<string> _speechParts = new Queue<string>();
        private int _speechGeneration;
        private HttpWebRequest _audioRequest;
        private string _spokenPrompt;
        private int _spokenGeneration;
        private int _voiceGeneration;
        private string _voiceState = "idle";
        private string _voiceError = "";
        private bool _voiceSpeaking;
        private bool _voiceFinalizing;
        private int _voiceTextGeneration;
        private int _voicePendingFinalCount;
        private int _voiceCurrentSegmentId;
        private readonly List<VoiceTextSegment> _voiceSegments = new List<VoiceTextSegment>();
        private readonly object _voicePartialLock = new object();
        private readonly object _voiceFinalLock = new object();
        private VoiceJob _voicePendingPartial;
        private readonly List<VoiceJob> _voiceFinalJobs = new List<VoiceJob>();
        private Thread _voicePartialWorker;
        private Thread _voiceFinalWorker;
        private readonly AutoResetEvent _voicePartialSignal = new AutoResetEvent(false);
        private readonly AutoResetEvent _voiceFinalSignal = new AutoResetEvent(false);
        private volatile bool _voiceWorkerStop;

        private sealed class VoiceJob
        {
            public bool UseHex;
            public short[] Samples;
            public bool Final;
            public int Generation;
            public int TextGeneration;
            public int SegmentId;
        }

        private sealed class VoiceTextSegment
        {
            public int Id;
            public string Partial = "";
            public string Final;
        }
        private WebView2 _webView;
        private NotifyIcon _tray;
        private ContextMenuStrip _trayMenu;
        private ContextMenuStrip _contextMenu;
        private System.Windows.Forms.Timer _pollTimer;
        private Icon _icon;
        private string _usageSession;
        private object _contextUsage;
        private bool _usageLoading, _usageBusy;
        private DateTime _usageDue;

        private bool _webReady;
        private bool _reallyExit;
        private int _refreshing;
        private volatile bool _posting;
        private bool _waitingForNew;
        private bool _busy;
        private string _status = "idle";
        private string _preview = "";
        private string _error = "";
        private string _baselineAssistantId = "";
        private string _latestAssistantId = "";
        private DateTime _minBusyUntil = DateTime.MinValue;
        private DateTime _sendStartedUtc = DateTime.MinValue;

        private string _baseUrl = "";
        private string _password = "";
        private string _sessionId = "";
        private bool _trayHintShown;
        private bool _minimized;
        private bool _settingsOpen;
        private bool _dialogsOpen;
        private int _sessionGeneration;
        private int _normalX;
        private int _normalY;
        private List<Dictionary<string, object>> _sessions = new List<Dictionary<string, object>>();

        public WidgetForm()
        {
            _appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenCodeWidgetTest");
            Directory.CreateDirectory(_dataDir);
            _configPath = Path.Combine(_dataDir, "config.json");

            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = 16 * 1024 * 1024;
            _json.RecursionLimit = 128;

            _config = LoadConfig();
            _sessionId = _config.SessionId ?? "";

            Text = "OpenCode Widget Test";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(10, 16, 34);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = false;
            TopMost = _config.AlwaysOnTop;

            ClientSize = new Size(WidgetWidth, NormalHeight());
            if (_config.HasPosition && IsPositionUsable(new Rectangle(_config.X, _config.Y, Width, Height)))
            {
                Location = new Point(_config.X, _config.Y);
            }
            else
            {
                PlaceDefault();
            }
            _normalX = Left;
            _normalY = Top;
            if (!_config.HasPosition || _config.X != _normalX || _config.Y != _normalY)
            {
                _config.X = _normalX;
                _config.Y = _normalY;
                _config.HasPosition = true;
                SaveConfig();
            }

            _icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Icon = _icon;

            _webView = new WebView2();
            _webView.Dock = DockStyle.Fill;
            _webView.BackColor = BackColor;
            Controls.Add(_webView);

            _voice = new VoiceCapture();
            _captureCheck.Tick += CheckCapture;
            _taskbarCheck.Tick += KeepAboveTaskbar;
            VisibleChanged += delegate { _taskbarCheck.Enabled = Visible && _minimized; };
            _voice.StatusChanged += OnVoiceStatus;
            _voice.SpeechStarted += OnVoiceSpeechStarted;
            _voice.SpeechPaused += OnVoiceSpeechPaused;
            _voice.AudioPartial += OnVoiceAudioPartial;
            _voice.SegmentEnded += OnVoiceSegmentEnded;
            _voicePartialWorker = new Thread(VoicePartialWorkerLoop);
            _voicePartialWorker.IsBackground = true;
            _voicePartialWorker.Start();
            _voiceFinalWorker = new Thread(VoiceFinalWorkerLoop);
            _voiceFinalWorker.IsBackground = true;
            _voiceFinalWorker.Start();

            SetupTray();
            UpdateRegion();

            Resize += delegate { UpdateRegion(); };
            Load += OnFormLoad;
            FormClosing += OnFormClosing;
            Shown += delegate { KickRefresh(); };
        }

        private static string GetDataDirStatic()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenCodeWidgetTest");
        }

        private WidgetConfig LoadConfig()
        {
            var cfg = new WidgetConfig();
            try
            {
                if (File.Exists(_configPath))
                {
                    string text = File.ReadAllText(_configPath, Encoding.UTF8);
                    var loaded = DeserializeStatic(text) as Dictionary<string, object>;
                    if (loaded != null)
                    {
                        cfg.Lines = ClampLines(ToInt(GetVal(loaded, "Lines"), 2));
                        cfg.SessionId = ToStr(GetVal(loaded, "SessionId"));
                        cfg.AlwaysOnTop = ToBool(GetVal(loaded, "AlwaysOnTop"), true);
                        cfg.Pinned = ToBool(GetVal(loaded, "Pinned"), false);
                        cfg.Opacity = ClampOpacity(ToDouble(GetVal(loaded, "Opacity"), 1.0));
                        cfg.VoiceEnabled = ToBool(GetVal(loaded, "VoiceEnabled"), true);
                        cfg.UseHex = ToBool(GetVal(loaded, "UseHex"), false);
                        string vl = ToStr(GetVal(loaded, "VoiceLanguage")).Trim();
                        cfg.VoiceLanguage = vl.Length > 0 ? vl : "ru";
                        cfg.VoiceSendDelay = ClampVoiceSendDelay(ToInt(GetVal(loaded, "VoiceSendDelay"), 3));
                        cfg.SpeakReplies = ToBool(GetVal(loaded, "SpeakReplies"), true);
                        cfg.GoogleVoice = ToBool(GetVal(loaded, "GoogleVoice"), false);
                        cfg.HasPosition = ToBool(GetVal(loaded, "HasPosition"), false);
                        cfg.X = ToInt(GetVal(loaded, "X"), 0);
                        cfg.Y = ToInt(GetVal(loaded, "Y"), 0);
                    }
                }
            }
            catch
            {
                // broken config: use defaults
            }
            return cfg;
        }

        private void SaveConfig()
        {
            try
            {
                lock (_sync)
                {
                    // Never save the taskbar bar or reply bubble as the normal window.
                    if (!_minimized && IsHandleCreated && Visible)
                    {
                        _normalX = Left;
                        _normalY = Top;
                    }
                    _config.X = _normalX;
                    _config.Y = _normalY;
                    _config.HasPosition = true;
                    _config.SessionId = _sessionId ?? "";
                }
                string json;
                lock (_jsonLock)
                {
                    json = _json.Serialize(_config);
                }
                string tmp = _configPath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(_configPath)) File.Delete(_configPath);
                File.Move(tmp, _configPath);
            }
            catch
            {
            }
        }

        private static int ClampLines(int lines)
        {
            if (lines < 1) return 1;
            if (lines > 12) return 12;
            return lines;
        }

        private static int ClampVoiceSendDelay(int seconds)
        {
            if (seconds < 0) return 0;
            if (seconds > 15) return 15;
            return seconds;
        }

        private static double ClampOpacity(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return 1.0;
            if (value > 1.0) value = value / 100.0;
            if (value < 0.3) return 0.3;
            if (value > 1.0) return 1.0;
            return value;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyOpacity();
        }

        private void ApplyOpacity()
        {
            try
            {
                if (!IsHandleCreated) return;
                int alpha = (int)Math.Round(ClampOpacity(_config.Opacity) * 255.0);
                long ex = GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
                if ((ex & WS_EX_LAYERED) == 0)
                {
                    SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(ex | WS_EX_LAYERED));
                }
                SetLayeredWindowAttributes(Handle, 0, (byte)alpha, LWA_ALPHA);
            }
            catch
            {
            }
        }

        private void SetOpacity(double value)
        {
            _config.Opacity = ClampOpacity(value);
            ApplyOpacity();
            SaveConfig();
            PushState();
        }

        private static readonly string HexCli = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"hex\bin\hex.com");
        private bool _usingHex;

        private void SetVoiceEnabled(bool enabled)
        {
            _config.VoiceEnabled = enabled;
            if (!enabled)
            {
                StopVoiceInput();
            }
            else
            {
                lock (_sync)
                {
                    if (_voiceState == "error")
                    {
                        _voiceState = "idle";
                        _voiceError = "";
                    }
                }
                if (_voiceFocused && Visible)
                {
                    StartVoiceInput();
                }
            }
            SaveConfig();
            PushState();
        }

        private void SetVoiceSendDelay(int seconds)
        {
            _config.VoiceSendDelay = ClampVoiceSendDelay(seconds);
            SaveConfig();
            PushState();
        }

        private void HandleVoiceFocus(bool focused)
        {
            _voiceFocused = focused;
            if (focused && _playingReply) { PushState(); return; }
            if (focused && _config.VoiceEnabled && Visible)
            {
                StartVoiceInput();
            }
            else if (!focused)
            {
                StopVoiceInput();
            }
        }

        private void StartVoiceInput()
        {
            if (_voice == null || !_config.VoiceEnabled || !_voiceFocused || !Visible || _playingReply) return;
            _usingHex = _config.UseHex && File.Exists(HexCli);
            lock (_sync)
            {
                if (_voiceState == "error") return;
                _voiceError = "";
            }
            if (!_captureCheck.Enabled) {
                _captureRetries = 0;
                _capturePosition = 0;
                _captureCheck.Start();
            }
            _voice.Start();
        }

        private void CheckCapture(object sender, EventArgs e)
        {
            if (_voice == null || !_voiceFocused || !_config.VoiceEnabled || !Visible || _playingReply) {
                _captureCheck.Stop();
                return;
            }
            // Even silence advances the recording buffer. A handle alone doesn't prove capture resumed.
            int position = _voice.Position;
            if (position > 0 && position != _capturePosition) {
                _capturePosition = position;
                _captureRetries = 0;
                return;
            }
            if (_captureRetries >= 3) {
                _captureCheck.Stop();
                if (_voiceState != "error") OnVoiceStatus("error", "Нет данных от микрофона. Верните фокус в поле ввода для повтора.");
                return;
            }
            _captureRetries++;
            _capturePosition = 0;
            _voice.Stop();
            _voiceState = "idle";
            _voiceSpeaking = false;
            StartVoiceInput();
        }

        private void StopVoiceInput()
        {
            _captureCheck.Stop();
            if (_voice != null) _voice.Stop();
            ResetVoiceTextInternal(true);
            lock (_sync)
            {
                _voiceGeneration++;
                _voiceSpeaking = false;
                _voiceFinalizing = false;
                _voicePendingFinalCount = 0;
                _voiceState = "idle";
                _voiceError = "";
            }
            PushState();
        }

        private void ResetVoiceTextInternal(bool notifyPage)
        {
            lock (_sync)
            {
                _voiceTextGeneration++;
                _voiceSegments.Clear();
                _voicePendingFinalCount = 0;
                _voiceFinalizing = false;
            }
            lock (_voiceFinalLock)
            {
                _voiceFinalJobs.Clear();
            }
            lock (_voicePartialLock)
            {
                _voicePendingPartial = null;
            }
            if (notifyPage) SendToPage("{\"type\":\"voiceReset\"}");
        }

        private VoiceTextSegment FindVoiceSegmentLocked(int id)
        {
            for (int i = _voiceSegments.Count - 1; i >= 0; i--)
            {
                if (_voiceSegments[i].Id == id) return _voiceSegments[i];
            }
            return null;
        }

        private string ComposeVoiceTranscriptLocked()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < _voiceSegments.Count; i++)
            {
                VoiceTextSegment seg = _voiceSegments[i];
                string t = (seg.Final ?? seg.Partial ?? "").Trim();
                if (t.Length == 0) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(t);
            }
            return sb.ToString();
        }

        private void OnVoiceStatus(string state, string detail)
        {
            BeginInvokeSafe(delegate
            {
                if (state == "error")
                {
                    lock (_sync)
                    {
                        _voiceState = "error";
                        _voiceError = (detail ?? "").Length > 0 ? detail : "Ошибка микрофона";
                        _voiceSpeaking = false;
                        _voicePendingFinalCount = 0;
                        _voiceFinalizing = false;
                        _voiceTextGeneration++;
                        _voiceSegments.Clear();
                    }
                    SendToPage("{\"type\":\"voiceCancel\"}");
                    if (_voice != null)
                    {
                        try { _voice.Stop(); } catch { }
                    }
                    PushState();
                }
                else if (state == "listening")
                {
                    lock (_sync)
                    {
                        _voiceError = "";
                        if (!_voiceSpeaking && !_voiceFinalizing) _voiceState = "listening";
                    }
                    PushState();
                }
            });
        }

        private void OnVoiceSpeechStarted()
        {
            BeginInvokeSafe(delegate
            {
                if (_playingReply || !_voiceFocused || !_config.VoiceEnabled || !Visible) return;
                lock (_sync)
                {
                    _voiceCurrentSegmentId++;
                    _voiceSegments.Add(new VoiceTextSegment { Id = _voiceCurrentSegmentId, Partial = "", Final = null });
                    _voiceSpeaking = true;
                    _voiceError = "";
                    _voiceState = "speech";
                }
                lock (_voicePartialLock)
                {
                    _voicePendingPartial = null;
                }
                SendToPage("{\"type\":\"voiceResume\"}");
                PushState();
            });
        }

        private void OnVoiceAudioPartial(short[] samples)
        {
            if (samples == null) return;
            short[] copy = samples;
            BeginInvokeSafe(delegate
            {
                if (!_voiceFocused || !_config.VoiceEnabled || !Visible) return;
                VoiceJob job;
                lock (_sync)
                {
                    if (!_voiceSpeaking) return;
                    job = new VoiceJob
                    {
                        Samples = copy,
                        Final = false,
                        UseHex = _usingHex,
                        Generation = _voiceGeneration,
                        TextGeneration = _voiceTextGeneration,
                        SegmentId = _voiceCurrentSegmentId
                    };
                }
                lock (_voicePartialLock)
                {
                    if (_voiceWorkerStop) return;
                    _voicePendingPartial = job;
                    _voicePartialSignal.Set();
                }
            });
        }

        private void OnVoiceSegmentEnded(short[] samples)
        {
            if (samples == null) return;
            short[] copy = samples;
            BeginInvokeSafe(delegate
            {
                if (_playingReply || !_voiceFocused || !_config.VoiceEnabled || !Visible) return;
                bool enqueue = false;
                VoiceJob job = null;
                lock (_sync)
                {
                    _voiceSpeaking = false;
                    if (copy.Length >= 1600)
                    {
                        _voicePendingFinalCount++;
                        _voiceFinalizing = true;
                        _voiceState = "transcribing";
                        enqueue = true;
                        job = new VoiceJob
                        {
                            Samples = copy,
                            Final = true,
                            UseHex = _usingHex,
                            Generation = _voiceGeneration,
                            TextGeneration = _voiceTextGeneration,
                            SegmentId = _voiceCurrentSegmentId
                        };
                    }
                    else
                    {
                        VoiceTextSegment seg = FindVoiceSegmentLocked(_voiceCurrentSegmentId);
                        if (seg != null && seg.Final == null) seg.Final = seg.Partial;
                        _voiceFinalizing = _voicePendingFinalCount > 0;
                        _voiceState = _voiceFinalizing ? "transcribing" : "listening";
                    }
                }
                if (enqueue && job != null)
                {
                    // The full recording supersedes any queued preview for this phrase.
                    lock (_voicePartialLock) { _voicePendingPartial = null; }
                    lock (_voiceFinalLock)
                    {
                        if (!_voiceWorkerStop)
                        {
                            _voiceFinalJobs.Add(job);
                            _voiceFinalSignal.Set();
                        }
                    }
                }
                PushState();
            });
        }

        private void OnVoiceSpeechPaused()
        {
            BeginInvokeSafe(delegate
            {
                if (_playingReply || !_voiceFocused || !_config.VoiceEnabled || !Visible) return;
                Dictionary<string, object> msg = new Dictionary<string, object>();
                msg["type"] = "voicePause";
                msg["delay"] = ClampVoiceSendDelay(_config.VoiceSendDelay);
                string json;
                lock (_jsonLock) { json = _json.Serialize(msg); }
                SendToPage(json);
                PushState();
            });
        }

        private void VoicePartialWorkerLoop()
        {
            while (true)
            {
                _voicePartialSignal.WaitOne();
                if (_voiceWorkerStop) return;
                VoiceJob job;
                lock (_voicePartialLock)
                {
                    job = _voicePendingPartial;
                    _voicePendingPartial = null;
                }
                if (job != null) ProcessVoiceJob(job);
            }
        }

        private void VoiceFinalWorkerLoop()
        {
            while (true)
            {
                _voiceFinalSignal.WaitOne();
                if (_voiceWorkerStop) return;
                VoiceJob job = null;
                lock (_voiceFinalLock)
                {
                    if (_voiceFinalJobs.Count > 0)
                    {
                        job = _voiceFinalJobs[0];
                        _voiceFinalJobs.RemoveAt(0);
                    }
                    if (_voiceFinalJobs.Count > 0) _voiceFinalSignal.Set();
                }
                if (job != null) ProcessVoiceJob(job);
            }
        }

        private void ProcessVoiceJob(VoiceJob job)
        {
            string text = "";
            string err = null;
            string wav = Path.Combine(Path.GetTempPath(), "OpenCodeWidgetTest_voice_" + Guid.NewGuid().ToString("N") + ".wav");
            try
            {
                WriteWavFile(wav, job.Samples);
                if (job.UseHex)
                {
                    text = RunTranscriber(HexCli, "transcribe \"" + wav + "\"", "Hex");
                }
                else
                {
                    string cli = Path.Combine(_appDir, @"tools\whisper\Release\whisper-cli.exe");
                    string model = FindVoiceModel(!job.Final);
                    if (!File.Exists(cli)) throw new Exception("Не найден whisper-cli.exe");
                    if (model.Length == 0) throw new Exception("Не найдена модель Whisper");
                    text = RunWhisper(cli, model, wav, _config.VoiceLanguage, job.Final);
                }
            }
            catch (Exception ex)
            {
                err = (ex.Message ?? "").Length > 0 ? ex.Message : "Ошибка распознавания";
            }
            finally
            {
                try { if (File.Exists(wav)) File.Delete(wav); } catch { }
            }
            if (job.Final)
            {
                BeginInvokeSafe(delegate { ApplyVoiceFinalResult(job, text, err); });
            }
            else
            {
                BeginInvokeSafe(delegate { ApplyVoicePartialResult(job, text, err); });
            }
        }

        private void ApplyVoicePartialResult(VoiceJob job, string rawText, string err)
        {
            if (job == null || err != null) return;
            string cleaned = CleanVoiceText(rawText);
            if (cleaned.Length == 0) return;
            bool changed = false;
            lock (_sync)
            {
                if (job.Generation != _voiceGeneration
                    || job.TextGeneration != _voiceTextGeneration
                    || (!_voiceSpeaking && !(job.UseHex && _voiceFinalizing))
                    || job.SegmentId != _voiceCurrentSegmentId
                    || !_voiceFocused
                    || !_config.VoiceEnabled
                    || !Visible) return;
                VoiceTextSegment seg = FindVoiceSegmentLocked(job.SegmentId);
                if (seg == null || seg.Final != null) return;
                if (seg.Partial != cleaned)
                {
                    seg.Partial = cleaned;
                    changed = true;
                }
            }
            if (changed)
            {
                SendVoiceTranscript();
                PushState();
            }
        }

        private void ApplyVoiceFinalResult(VoiceJob job, string rawText, string err)
        {
            if (job == null) return;
            bool current;
            lock (_sync)
            {
                current = job.Generation == _voiceGeneration
                    && job.TextGeneration == _voiceTextGeneration
                    && _voiceFocused && _config.VoiceEnabled && Visible;
            }
            if (!current) return;

            if (err != null)
            {
                lock (_sync)
                {
                    _voicePendingFinalCount = 0;
                    _voiceFinalizing = false;
                    _voiceSpeaking = false;
                    _voiceState = "error";
                    _voiceError = err;
                    _voiceTextGeneration++;
                    _voiceSegments.Clear();
                }
                SendToPage("{\"type\":\"voiceCancel\"}");
                if (_voice != null)
                {
                    try { _voice.Stop(); } catch { }
                }
                PushState();
                return;
            }

            string cleaned = CleanVoiceText(rawText);
            lock (_sync)
            {
                VoiceTextSegment seg = FindVoiceSegmentLocked(job.SegmentId);
                if (seg == null)
                {
                    seg = new VoiceTextSegment { Id = job.SegmentId, Partial = "", Final = null };
                    _voiceSegments.Add(seg);
                }
                if (seg.Final == null)
                {
                    seg.Final = job.UseHex || cleaned.Length > 0 ? cleaned : (seg.Partial ?? "");
                }
                if (_voicePendingFinalCount > 0) _voicePendingFinalCount--;
                _voiceFinalizing = _voicePendingFinalCount > 0;
                if (_voiceSpeaking) _voiceState = "speech";
                else if (_voiceFinalizing) _voiceState = "transcribing";
                else _voiceState = "listening";
            }
            SendVoiceTranscript();
            PushState();
        }

        private void SendVoiceTranscript()
        {
            string text;
            lock (_sync)
            {
                text = ComposeVoiceTranscriptLocked();
            }
            Dictionary<string, object> msg = new Dictionary<string, object>();
            msg["type"] = "voiceTranscript";
            msg["text"] = text;
            string json;
            lock (_jsonLock) { json = _json.Serialize(msg); }
            SendToPage(json);
        }

        private string FindVoiceModel(bool fast)
        {
            try
            {
                string dir = Path.Combine(_appDir, "models");
                if (!Directory.Exists(dir)) return "";
                string[] preferred = fast
                    ? new string[] { "ggml-tiny-q5_1.bin", "ggml-tiny.bin", "ggml-base-q5_1.bin", "ggml-base.bin", "ggml-small-q5_1.bin", "ggml-small.bin" }
                    : new string[] { "ggml-small-q5_1.bin", "ggml-small.bin", "ggml-base-q5_1.bin", "ggml-base.bin", "ggml-tiny-q5_1.bin", "ggml-tiny.bin" };
                for (int i = 0; i < preferred.Length; i++)
                {
                    string p = Path.Combine(dir, preferred[i]);
                    if (File.Exists(p)) return p;
                }
                string[] any = Directory.GetFiles(dir, "ggml-*.bin");
                if (any != null && any.Length > 0) return any[0];
            }
            catch
            {
            }
            return "";
        }

        private static string CleanVoiceText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            StringBuilder sb = new StringBuilder();
            string[] lines = raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = (lines[i] ?? "").Trim();
                if (line.Length == 0) continue;
                line = Regex.Replace(line, @"^\[[0-9:\.\s\->]+\]\s*", "");
                string low = line.ToLowerInvariant();
                if (low.IndexOf("blank_audio") >= 0) continue;
                if (low.StartsWith("[") && low.EndsWith("]")) continue;
                if (low.StartsWith("(") && low.EndsWith(")")) continue;
                if (line.Length == 0) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(line);
            }
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }

        private static void WriteWavFile(string path, short[] samples)
        {
            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (BinaryWriter bw = new BinaryWriter(fs))
            {
                int dataLen = samples.Length * 2;
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + dataLen);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)1);
                bw.Write(16000);
                bw.Write(32000);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(dataLen);
                for (int i = 0; i < samples.Length; i++) bw.Write(samples[i]);
            }
        }

        private static string RunWhisper(string cliPath, string modelPath, string wavPath, string language, bool finalResult)
        {
            int cpu = Environment.ProcessorCount;
            int threads = finalResult
                ? Math.Max(2, Math.Min(12, cpu))
                : Math.Max(2, Math.Min(4, Math.Max(2, cpu / 3)));
            string args = "-m \"" + modelPath + "\" -f \"" + wavPath + "\" -l " + language + " -nt -np -t " + threads + " -bs 1 -bo 1 -nf";
            return RunTranscriber(cliPath, args, "Whisper");
        }

        private static string RunTranscriber(string cliPath, string args, string engine)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = cliPath;
            psi.Arguments = args;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            using (Process p = new Process())
            {
                p.StartInfo = psi;
                p.Start();
                System.Threading.Tasks.Task<string> outTask = p.StandardOutput.ReadToEndAsync();
                System.Threading.Tasks.Task<string> errTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(90000))
                {
                    try { p.Kill(); } catch { }
                    throw new Exception("Распознавание заняло слишком много времени");
                }
                p.WaitForExit();
                string stdout = outTask.Result ?? "";
                string stderr = errTask.Result ?? "";
                if (p.ExitCode != 0)
                {
                    string e = (stderr ?? "").Trim();
                    if (e.Length > 180) e = e.Substring(0, 180) + "…";
                    throw new Exception(engine + ": " + (e.Length > 0 ? e : "код " + p.ExitCode));
                }
                return stdout;
            }
        }


        private int NormalHeight()
        {
            return Math.Max(176, 140 + ClampLines(_config.Lines) * 24) + 14;
        }

        private void PlaceDefault()
        {
            Screen target = null;
            foreach (Screen s in Screen.AllScreens)
            {
                if (s.Bounds.Height > s.Bounds.Width)
                {
                    target = s;
                    break;
                }
            }
            if (target == null) target = Screen.PrimaryScreen;
            Rectangle wa = target.WorkingArea;
            int x = wa.Left + (wa.Width - Width) / 2;
            int y = wa.Bottom - Height - 28;
            Location = new Point(x, y);
        }

        private static bool IsPositionUsable(Rectangle rect)
        {
            foreach (Screen s in Screen.AllScreens)
            {
                Rectangle inter = Rectangle.Intersect(rect, s.WorkingArea);
                if (inter.Width >= 140 && inter.Height >= 60) return true;
            }
            return false;
        }

        private void RefreshUsage(string sid, bool busy)
        {
            if (_usageLoading || sid != _sessionId || string.IsNullOrEmpty(sid)) return;
            if (_usageSession == sid && busy == _usageBusy && DateTime.UtcNow < _usageDue) return;
            _usageLoading = true;
            ThreadPool.QueueUserWorkItem(delegate {
                object usage = null;
                try {
                    string path = "/api/experimental/session/" + Uri.EscapeDataString(sid) + "/context/usage";
                    var data = AsDict(GetVal(AsDict(Deserialize(ApiRequest("GET", path, null))), "data"));
                    var window = AsDict(GetVal(data, "window"));
                    int limit = ToInt(GetVal(window, "limit"), 0);
                    int measured = ToInt(GetVal(window, "measured"), -1);
                    int used = measured >= 0 ? measured : ToInt(GetVal(data, "estimatedTotal"), -1);
                    if (limit > 0 && used >= 0) usage = new { used, limit, estimated = measured < 0,
                        trigger = ToInt(GetVal(window, "compactionTrigger"), 0) };
                } catch (Exception) { /* Usage is optional on older servers. */ }
                BeginInvokeSafe(delegate {
                    _usageLoading = false;
                    if (_sessionId != sid) return;
                    _usageSession = sid;
                    _usageBusy = busy;
                    _usageDue = DateTime.UtcNow.AddSeconds(busy ? 5 : 30);
                    _contextUsage = usage;
                    PushState();
                });
            });
        }

        private void SetupTray()
        {
            _trayMenu = new ContextMenuStrip();
            ToolStripMenuItem openItem = new ToolStripMenuItem("Открыть виджет");
            openItem.Click += delegate { ShowWidget(false); };
            ToolStripMenuItem miniItem = new ToolStripMenuItem("Свернуть на панель задач");
            miniItem.Click += delegate { if (!Visible) Show(); MinimizeToTaskbar(); };
            ToolStripMenuItem settingsItem = new ToolStripMenuItem("Настройки");
            settingsItem.Click += delegate { ShowWidget(true); };
            ToolStripMenuItem hideItem = new ToolStripMenuItem("Скрыть в трей");
            hideItem.Click += delegate { if (!Visible) Show(); HideToTray(); };
            ToolStripMenuItem exitItem = new ToolStripMenuItem("Выход");
            exitItem.Click += delegate
            {
                _reallyExit = true;
                Close();
            };
            _trayMenu.Items.Add(openItem);
            _trayMenu.Items.Add(miniItem);
            _trayMenu.Items.Add(settingsItem);
            ToolStripMenuItem speak = new ToolStripMenuItem("Озвучивать ответы на диктовку");
            speak.CheckOnClick = true;
            speak.Checked = _config.SpeakReplies;
            speak.CheckedChanged += delegate {
                _config.SpeakReplies = speak.Checked;
                if (!speak.Checked) {
                    lock (_sync) { _spokenPrompt = null; }
                    StopSpeech();
                }
                SaveConfig();
            };
            _trayMenu.Items.Add(speak);
            _trayMenu.Items.Add(hideItem);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(exitItem);

            _tray = new NotifyIcon();
            _tray.Icon = _icon;
            _tray.Text = "OpenCode Widget Test";
            _tray.ContextMenuStrip = _trayMenu;
            _tray.Visible = true;
            _tray.DoubleClick += delegate { ShowWidget(false); };
        }

        public void ShowFromTray()
        {
            ShowWidget(false);
        }

        private void ShowWidget(bool openSettings)
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (_minimized) RestoreFromTaskbar();
            TopMost = _config.AlwaysOnTop;
            BringToFront();
            Activate();
            if (openSettings)
            {
                SetSettingsOpen(true);
                SendToPage("{\"type\":\"openSettings\"}");
            }
            else if (_webReady)
            {
                SendToPage("{\"type\":\"focusInput\"}");
            }
        }

        private void ShowContextMenu()
        {
            try
            {
                if (_contextMenu != null)
                {
                    _contextMenu.Dispose();
                    _contextMenu = null;
                }
                ContextMenuStrip menu = new ContextMenuStrip();
                if (_minimized)
                {
                    ToolStripMenuItem expandItem = new ToolStripMenuItem("Развернуть виджет");
                    expandItem.Click += delegate
                    {
                        RestoreFromTaskbar();
                        if (_webReady) SendToPage("{\"type\":\"focusInput\"}");
                    };
                    menu.Items.Add(expandItem);
                }
                else
                {
                    ToolStripMenuItem pinItem = new ToolStripMenuItem(_config.Pinned ? "Открепить положение" : "Закрепить положение");
                    pinItem.Click += delegate { SetPinned(!_config.Pinned); };
                    menu.Items.Add(pinItem);

                    var dialogsItem = new ToolStripMenuItem("Диалоги");
                    dialogsItem.Click += delegate { SetSettingsOpen(true, true); };
                    menu.Items.Add(dialogsItem);

                    ToolStripMenuItem settingsItem = new ToolStripMenuItem("Настройки");
                    settingsItem.Click += delegate
                    {
                        SetSettingsOpen(true);
                        SendToPage("{\"type\":\"openSettings\"}");
                    };
                    menu.Items.Add(settingsItem);
                    menu.Items.Add(new ToolStripSeparator());

                    ToolStripMenuItem miniItem = new ToolStripMenuItem("Свернуть на панель задач");
                    miniItem.Click += delegate { MinimizeToTaskbar(); };
                    menu.Items.Add(miniItem);

                    ToolStripMenuItem hideItem = new ToolStripMenuItem("Скрыть в трей");
                    hideItem.Click += delegate { HideToTray(); };
                    menu.Items.Add(hideItem);
                }
                menu.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem exitItem = new ToolStripMenuItem("Выход");
                exitItem.Click += delegate
                {
                    _reallyExit = true;
                    Close();
                };
                menu.Items.Add(exitItem);
                _contextMenu = menu;
                menu.Show(Cursor.Position);
            }
            catch
            {
            }
        }

        private void HideToTray()
        {
            _voiceFocused = false;
            StopVoiceInput();
            SaveConfig();
            Hide();
            if (!_trayHintShown && _tray != null)
            {
                _trayHintShown = true;
                try { _tray.ShowBalloonTip(2200, "OpenCode Widget", "Виджет свёрнут в трей. Двойной клик — открыть.", ToolTipIcon.None); }
                catch { }
            }
        }

        private static void RoundRect(GraphicsPath path, Rectangle r, int radius)
        {
            int d = radius * 2;
            path.StartFigure();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
        }

        private void UpdateRegion()
        {
            try
            {
                if (Width <= 0 || Height <= 0) return;
                using (GraphicsPath path = new GraphicsPath())
                {
                    if (_minimized && _bubbleVisible) {
                        // Clip the gap and the unused strip beside the input so clicks reach the taskbar.
                        int top = _barAtTop ? MiniHeight + BubbleGap : 0;
                        RoundRect(path, new Rectangle(0, top, BubbleWidth, BubbleHeight), 15);
                        RoundRect(path, new Rectangle(0, _barAtTop ? 0 : Height - MiniHeight, MiniWidth, MiniHeight), MiniRadius);
                        int y = _barAtTop ? top : BubbleHeight;
                        path.AddPolygon(new Point[] { new Point(24, y), new Point(42, y), new Point(33, y + (_barAtTop ? -9 : 9)) });
                    } else RoundRect(path, ClientRectangle, _minimized ? MiniRadius : Radius);
                    Region old = Region;
                    Region = new Region(path);
                    if (old != null) old.Dispose();
                }
            }
            catch
            {
            }
        }

        private async void OnFormLoad(object sender, EventArgs e)
        {
            try
            {
                string wvDir = Path.Combine(_dataDir, "WebView2");
                Directory.CreateDirectory(wvDir);
                var options = new CoreWebView2EnvironmentOptions();
                options.AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required";
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, wvDir, options);
                await _webView.EnsureCoreWebView2Async(env);
                CoreWebView2 core = _webView.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.Settings.IsSwipeNavigationEnabled = false;
                core.SetVirtualHostNameToFolderMapping("widget.local", _appDir, CoreWebView2HostResourceAccessKind.DenyCors);
                core.WebMessageReceived += OnWebMessageReceived;
                _webView.DefaultBackgroundColor = Color.FromArgb(10, 16, 34);

                _pollTimer = new System.Windows.Forms.Timer();
                _pollTimer.Interval = 3500;
                _pollTimer.Tick += delegate { KickRefresh(); };
                _pollTimer.Start();

                _webView.Source = new Uri("https://widget.local/index.html");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось запустить WebView2:\r\n" + ex.Message, "OpenCode Widget Test", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _reallyExit = true;
                Close();
            }
        }

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                Dictionary<string, object> msg;
                lock (_jsonLock)
                {
                    msg = _json.DeserializeObject(e.WebMessageAsJson) as Dictionary<string, object>;
                }
                if (msg == null) return;
                string action = ToStr(GetVal(msg, "action"));
                if (action == "ready")
                {
                    _webReady = true;
                    PushState();
                    KickRefresh();
                }
                else if (action == "send")
                {
                    string text = ToStr(GetVal(msg, "text")).Trim();
                    if (text.Length > 0) HandleSend(text, ToBool(GetVal(msg, "fromVoice"), false));
                }
                else if (action == "setLines")
                {
                    SetLines(ToInt(GetVal(msg, "lines"), _config.Lines));
                }
                else if (action == "setTopmost")
                {
                    bool top = ToBool(GetVal(msg, "topmost"), true);
                    _config.AlwaysOnTop = top;
                    if (!_minimized) TopMost = top;
                    SaveConfig();
                    PushState();
                }
                else if (action == "newChat")
                {
                    if (_settingsOpen || _dialogsOpen) SetSettingsOpen(false);
                    StartNewChat();
                }
                else if (action == "hide")
                {
                    HideToTray();
                }
                else if (action == "minimize")
                {
                    MinimizeToTaskbar();
                }
                else if (action == "restore")
                {
                    RestoreFromTaskbar();
                }
                else if (action == "bubble" && _minimized)
                {
                    SetBubble(ToBool(GetVal(msg, "visible"), false));
                }
                else if (action == "drag")
                {
                    StartDrag();
                }
                else if (action == "settingsOpen")
                {
                    SetSettingsOpen(ToBool(GetVal(msg, "open"), false), ToBool(GetVal(msg, "dialogs"), false));
                }
                else if (action == "setPinned")
                {
                    SetPinned(ToBool(GetVal(msg, "pinned"), false));
                }
                else if (action == "setOpacity")
                {
                    SetOpacity(ToDouble(GetVal(msg, "opacity"), 100.0));
                }
                else if (action == "voiceFocus")
                {
                    HandleVoiceFocus(ToBool(GetVal(msg, "focused"), false));
                }
                else if (action == "loadModels" || action == "switchModel")
                {
                    UpdateModels(ToStr(GetVal(msg, "sessionId")), action == "switchModel" ? msg : null);
                }
                else if (action == "setGoogleVoice")
                {
                    StopSpeech();
                    _config.GoogleVoice = ToBool(GetVal(msg, "enabled"), false);
                    SaveConfig();
                    PushState();
                }
                else if (action == "speechEnded" && ToInt(GetVal(msg, "generation"), -1) == _speechGeneration && _speechParts.Count > 0)
                {
                    if (ToBool(GetVal(msg, "failed"), false)) SpeechFallback();
                    else { _speechOffset += _speechParts.Dequeue().Length; PlayNextPart(); }
                }
                else if (action == "setUseHex")
                {
                    StopVoiceInput();
                    _config.UseHex = ToBool(GetVal(msg, "enabled"), false) && File.Exists(HexCli);
                    SaveConfig();
                    StartVoiceInput();
                    PushState();
                }
                else if (action == "setVoiceEnabled")
                {
                    SetVoiceEnabled(ToBool(GetVal(msg, "enabled"), true));
                }
                else if (action == "setVoiceSendDelay")
                {
                    SetVoiceSendDelay(ToInt(GetVal(msg, "seconds"), _config.VoiceSendDelay));
                }
                else if (action == "contextMenu")
                {
                    ShowContextMenu();
                }
                else if (action == "switchSession")
                {
                    SwitchSession(ToStr(GetVal(msg, "id")));
                }
                else if (action == "deleteSession")
                {
                    DeleteSession(ToStr(GetVal(msg, "id")));
                }
            }
            catch
            {
            }
        }

        private void SetBubble(bool visible)
        {
            _bubbleVisible = visible;
            int extra = visible ? BubbleHeight + BubbleGap : 0;
            SetBounds(_miniAnchor.X, _miniAnchor.Y - (_barAtTop ? 0 : extra),
                visible ? BubbleWidth : MiniWidth, MiniHeight + extra);
            UpdateRegion();
        }

        private Screen GetCurrentScreen()
        {
            return Screen.FromControl(this);
        }

        private static int ClampTop(Screen scr, int top)
        {
            int min = scr.WorkingArea.Top;
            int max = scr.WorkingArea.Bottom - 40;
            if (top < min) return min;
            if (top > max) return max;
            return top;
        }

        private void KeepAboveTaskbar(object sender, EventArgs e)
        {
            if (!_minimized || !Visible || WindowState != FormWindowState.Normal) return;
            // Explorer can raise its own topmost window over the input after a click.
            // Only repair that specific overlap, leaving menus and other apps alone.
            Point center = new Point(_miniAnchor.X + MiniWidth / 2, _miniAnchor.Y + MiniHeight / 2);
            IntPtr root = GetAncestor(WindowFromPoint(center), 2 /* GA_ROOT */);
            if (root == Handle || root == IntPtr.Zero) return;
            var name = new StringBuilder(64);
            GetClassName(root, name, name.Capacity);
            string cls = name.ToString();
            if (cls != "Shell_TrayWnd" && cls != "Shell_SecondaryTrayWnd") return;
            const uint noSize = 1, noMove = 2, noActivate = 0x10;
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, noSize | noMove | noActivate);
        }

        private void MinimizeToTaskbar()
        {
            if (_minimized) return;
            Screen scr = GetCurrentScreen();
            SaveConfig();
            _settingsOpen = false;
            _minimized = true;
            _dialogsOpen = false;
            TopMost = true;
            Rectangle b = scr.Bounds;
            Rectangle wa = scr.WorkingArea;
            int taskbarH = b.Bottom - wa.Bottom;
            int topH = wa.Top - b.Top;
            _barAtTop = taskbarH == 0 && topH > 0;
            int y = _barAtTop ? b.Top + Math.Max(0, (topH - MiniHeight) / 2)
                : taskbarH > 0 ? Math.Min(b.Bottom - MiniHeight, wa.Bottom + (taskbarH - MiniHeight) / 2)
                : wa.Bottom - MiniHeight - 8;
            _miniAnchor = new Point(wa.Left + 8, y);
            SetBubble(false);
            _taskbarCheck.Enabled = Visible;
            PushState();
            if (_webReady) SendToPage("{\"type\":\"miniFocus\"}");
        }

        private void RestoreFromTaskbar()
        {
            if (!_minimized) return;
            _bubbleVisible = false;
            _minimized = false;
            _taskbarCheck.Stop();
            TopMost = _config.AlwaysOnTop;
            ClientSize = new Size(WidgetWidth, NormalHeight());
            Rectangle target = new Rectangle(_normalX, _normalY, Width, Height);
            if (!IsPositionUsable(target))
            {
                PlaceDefault();
                _normalX = Left;
                _normalY = Top;
            }
            else
            {
                Location = new Point(_normalX, _normalY);
            }
            UpdateRegion();
            SaveConfig();
            PushState();
            if (_webReady) SendToPage("{\"type\":\"focusInput\"}");
        }

        private void SetPinned(bool pinned)
        {
            if (_config.Pinned == pinned)
            {
                PushState();
                return;
            }
            _config.Pinned = pinned;
            SaveConfig();
            PushState();
        }

        private void UpdateModels(string sid, Dictionary<string, object> selection)
        {
            if (sid.Length == 0 || sid != _sessionId) return;
            ThreadPool.QueueUserWorkItem(delegate {
                var result = new Dictionary<string, object> { { "type", "models" }, { "sessionId", sid } };
                string path = "/api/session/" + Uri.EscapeDataString(sid);
                try {
                    if (selection != null) {
                        var model = new { providerID = ToStr(GetVal(selection, "providerID")), id = ToStr(GetVal(selection, "id")) };
                        string payload;
                        lock (_jsonLock) { payload = _json.Serialize(new { model = model }); }
                        if (_busy || _posting || sid != _sessionId) throw new Exception("Диалог занят");
                        ApiRequest("POST", path + "/model", payload);
                        result["current"] = model;
                    } else {
                        var session = AsDict(GetVal(AsDict(Deserialize(ApiRequest("GET", path, null))), "data"));
                        var location = AsDict(GetVal(session, "location"));
                        string directory = ToStr(GetVal(location, "directory"));
                        string query = directory.Length == 0 ? "" : "?location%5Bdirectory%5D=" + Uri.EscapeDataString(directory);
                        var current = AsDict(GetVal(session, "model"));
                        if (current == null) current = AsDict(GetVal(AsDict(Deserialize(ApiRequest("GET", "/api/model/default" + query, null))), "data"));
                        result["current"] = new { providerID = ToStr(GetVal(current, "providerID")), id = ToStr(GetVal(current, "id")) };
                        var models = new List<object>();
                        var data = AsArray(AsDict(Deserialize(ApiRequest("GET", "/api/model" + query, null))), "data");
                        foreach (object item in data ?? new object[0]) {
                            var m = AsDict(item);
                            if (!ToBool(GetVal(m, "enabled"), true) || ToStr(GetVal(m, "type")) != "chat") continue;
                            models.Add(new { providerID = ToStr(GetVal(m, "providerID")), id = ToStr(GetVal(m, "id")), name = ToStr(GetVal(m, "name")) });
                        }
                        result["items"] = models;
                    }
                } catch (Exception ex) { result["error"] = FriendlyError(ex); }
                string json;
                lock (_jsonLock) { json = _json.Serialize(result); }
                SendToPage(json);
            });
        }

        private void SetSettingsOpen(bool open, bool dialogs = false)
        {
            if (_minimized)
            {
                if (!open) return;
                RestoreFromTaskbar();
            }
            _dialogsOpen = open && dialogs;
            _settingsOpen = open && !dialogs;
            PushState();
            if (_dialogsOpen) KickRefresh();
        }

        private void StartDrag()
        {
            if (_minimized || _config.Pinned) return;
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
            _normalX = Left;
            _normalY = Top;
            _config.X = _normalX;
            _config.Y = _normalY;
            _config.HasPosition = true;
            SaveConfig();
        }

        private void SetLines(int lines)
        {
            lines = ClampLines(lines);
            if (lines == _config.Lines)
            {
                PushState();
                return;
            }
            Screen scr = GetCurrentScreen();
            int oldNormalH = NormalHeight();
            _config.Lines = lines;
            int newNormalH = NormalHeight();
            int normalBottom = _normalY + oldNormalH;
            _normalY = ClampTop(scr, normalBottom - newNormalH);
            _config.Y = _normalY;
            if (!_minimized)
            {
                int oldBottom = Bottom;
                ClientSize = new Size(WidgetWidth, newNormalH);
                Location = new Point(_normalX, ClampTop(scr, oldBottom - newNormalH));
                _normalY = Top;
                _config.Y = _normalY;
            }
            UpdateRegion();
            SaveConfig();
            PushState();
        }

        private void StartNewChat()
        {
            StopSpeech();
            lock (_sync)
            {
                _sessionGeneration++;
                _preview = "";
                _error = "";
                _waitingForNew = false;
                _baselineAssistantId = "";
                _latestAssistantId = "";
                _busy = false;
                _status = "idle";
                _posting = false;
            }
            PushState();
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string id = CreateSession();
                    lock (_sessionLock)
                    {
                        _sessionId = id;
                        _config.SessionId = id;
                    }
                    List<Dictionary<string, object>> list = FetchSessionsList();
                    lock (_sync)
                    {
                        _sessions = list;
                        _sessionGeneration++;
                        _preview = "";
                        _error = "";
                        _waitingForNew = false;
                        _baselineAssistantId = "";
                        _latestAssistantId = "";
                        _busy = false;
                        _status = "idle";
                        _posting = false;
                    }
                    SaveConfig();
                    PushState();
                    KickRefresh();
                }
                catch (Exception ex)
                {
                    lock (_sync)
                    {
                        _error = FriendlyError(ex);
                        _status = "error";
                    }
                    PushState();
                }
            });
        }

        private void SwitchSession(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            _dialogsOpen = false;
            StopSpeech();
            lock (_sessionLock)
            {
                _sessionId = id;
                _config.SessionId = id;
            }
            lock (_sync)
            {
                _sessionGeneration++;
                _preview = "";
                _error = "";
                _waitingForNew = false;
                _baselineAssistantId = "";
                _latestAssistantId = "";
                _busy = false;
                _status = "idle";
                _posting = false;
            }
            _settingsOpen = false;
            SaveConfig();
            PushState();
            KickRefresh();
        }

        private void DeleteSession(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (id == _sessionId) StopSpeech();
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    ApiRequest("DELETE", "/api/session/" + Uri.EscapeDataString(id), null);
                    List<Dictionary<string, object>> list = FetchSessionsList();
                    bool wasCurrent;
                    lock (_sessionLock) { wasCurrent = (_sessionId == id); }
                    if (wasCurrent)
                    {
                        string nextId = CreateSession();
                        list = FetchSessionsList();
                        lock (_sessionLock)
                        {
                            _sessionId = nextId;
                            _config.SessionId = nextId;
                        }
                        lock (_sync)
                        {
                            _sessionGeneration++;
                            _preview = "";
                            _error = "";
                            _waitingForNew = false;
                            _baselineAssistantId = "";
                            _latestAssistantId = "";
                            _busy = false;
                            _status = "idle";
                            _posting = false;
                        }
                        SaveConfig();
                    }
                    lock (_sync) { _sessions = list; }
                    PushState();
                    KickRefresh();
                }
                catch (Exception ex)
                {
                    lock (_sync) { _error = FriendlyError(ex); }
                    PushState();
                }
            });
        }

        private List<Dictionary<string, object>> FetchSessionsList()
        {
            string listJson = ApiRequest("GET", "/api/session", null);
            object[] data = AsArray(AsDict(Deserialize(listJson)), "data");
            List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
            if (data != null)
            {
                for (int i = 0; i < data.Length; i++)
                {
                    Dictionary<string, object> s = AsDict(data[i]);
                    if (s == null) continue;
                    string parent = ToStr(GetVal(s, "parentID"));
                    if (parent.Length > 0) continue;
                    Dictionary<string, object> time = AsDict(GetVal(s, "time"));
                    Dictionary<string, object> item = new Dictionary<string, object>();
                    string title = ToStr(GetVal(s, "title"));
                    item["id"] = ToStr(GetVal(s, "id"));
                    item["title"] = IsGenericSessionTitle(title) ? "Новый диалог" : title;
                    item["updated"] = ToLong(GetVal(time, "updated"), 0);
                    item["created"] = ToLong(GetVal(time, "created"), 0);
                    result.Add(item);
                }
            }
            result.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                long au = ToLong(GetVal(a, "updated"), 0);
                long bu = ToLong(GetVal(b, "updated"), 0);
                return bu.CompareTo(au);
            });
            return result;
        }

        private void EndPlayback()
        {
            if (!_playingReply) return;
            _playingReply = false;
            _speechText = "";
            StartVoiceInput();
            PushState();
        }

        private void StopSpeech(bool resume = true)
        {
            _speechGeneration++;
            if (_audioRequest != null) { _audioRequest.Abort(); _audioRequest = null; }
            if (_speechParts.Count > 0) SendToPage("{\"type\":\"stopSpeech\"}");
            _speechParts.Clear();
            _localSpeech = null;
            if (_speaker != null) _speaker.SpeakAsyncCancelAll();
            if (resume) EndPlayback();
        }

        private static IEnumerable<string> SplitSpeech(string text)
        {
            int start = 0;
            while (start < text.Length) {
                int end = Math.Min(text.Length, start + 180);
                if (end < text.Length) {
                    int split = text.LastIndexOfAny(new char[] {'.','!','?','\n',';'}, end - 1, 120);
                    if (split < 0) split = text.LastIndexOf(' ', end - 1, 179);
                    if (split >= start) end = split + 1;
                    if (char.IsHighSurrogate(text[end - 1])) end--;
                }
                string part = text.Substring(start, end - start).Trim();
                if (part.Length > 0) yield return part;
                start = end;
            }
        }

        private static HttpWebRequest GoogleRequest(string part)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create("https://translate.google.com/translate_tts?ie=UTF-8&client=tw-ob&tl=ru&q=" + Uri.EscapeDataString(part));
            request.Timeout = request.ReadWriteTimeout = 12000;
            request.AllowAutoRedirect = false;
            return request;
        }

        private static string DownloadSpeech(HttpWebRequest request)
        {
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var audio = new MemoryStream()) {
                if (!response.ContentType.StartsWith("audio/mpeg", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                stream.CopyTo(audio);
                if (audio.Length == 0) throw new InvalidDataException();
                return Convert.ToBase64String(audio.ToArray());
            }
        }

        private void PlayNextPart()
        {
            if (_speechParts.Count == 0) { EndPlayback(); return; }
            int generation = _speechGeneration;
            string part = _speechParts.Peek();
            while (_speechOffset < _speechText.Length && char.IsWhiteSpace(_speechText[_speechOffset])) _speechOffset++;
            var request = _audioRequest = GoogleRequest(part);
            ThreadPool.QueueUserWorkItem(delegate {
                string audio = null;
                try { audio = DownloadSpeech(request); } catch (Exception) { }
                BeginInvokeSafe(delegate {
                    if (generation != _speechGeneration) return;
                    _audioRequest = null;
                    if (audio == null) { SpeechFallback(); return; }
                    string json;
                    lock (_jsonLock) { json = _json.Serialize(new { type = "speech", generation = generation, audio = audio, offset = _speechOffset, length = part.Length }); }
                    SendToPage(json);
                });
            });
        }

        private void SpeechFallback()
        {
            string remaining = _speechText.Substring(_speechOffset);
            StopSpeech(false);
            if (_tray != null) _tray.ShowBalloonTip(2500, "Озвучка", "Google недоступен. Продолжу голосом Windows.", ToolTipIcon.Info);
            SpeakLocally(remaining);
        }

        private void SpeakReply(string text)
        {
            // Give a new dictation priority over playing the previous answer.
            if (!_config.SpeakReplies || _voiceSpeaking || _voiceFinalizing || ComposeVoiceTranscriptLocked().Length > 0) return;
            text = Regex.Replace(text, @"!?\[([^\]]*)\]\([^)]+\)", "$1");
            text = Regex.Replace(text, @"(?m)^\s*#{1,6}\s+|\*\*|`+", "").Trim();
            if (text.Length == 0) return;
            StopSpeech(false);
            _speechText = text;
            _speechOffset = 0;
            _playingReply = true;
            if (_voiceFocused && _config.VoiceEnabled) StopVoiceInput();
            if (_config.GoogleVoice) {
                foreach (string part in SplitSpeech(text)) _speechParts.Enqueue(part);
                PlayNextPart();
            } else SpeakLocally(text);
        }

        private void SpeakLocally(string text)
        {
            try
            {
                if (_speaker == null) {
                    _speaker = new SpeechSynthesizer();
                    _speaker.SpeakProgress += delegate(object sender, SpeakProgressEventArgs args) {
                        BeginInvokeSafe(delegate {
                            if (_localSpeech == null || args.Prompt != _localSpeech) return;
                            int end = _speechOffset + args.CharacterPosition + args.CharacterCount;
                            SendToPage("{\"type\":\"speechProgress\",\"end\":" + end + "}");
                        });
                    };
                    _speaker.SpeakCompleted += delegate(object sender, SpeakCompletedEventArgs args) {
                        BeginInvokeSafe(delegate {
                            if (_localSpeech == null || args.Prompt != _localSpeech) return;
                            _localSpeech = null;
                            EndPlayback();
                        });
                    };
                    _speaker.SelectVoiceByHints(VoiceGender.Female, VoiceAge.NotSet, 0, CultureInfo.GetCultureInfo("ru-RU"));
                    _speaker.SetOutputToDefaultAudioDevice();
                }
                _localSpeech = _speaker.SpeakAsync(text);
            }
            catch (Exception ex) {
                EndPlayback();
                if (_tray != null) _tray.ShowBalloonTip(3000, "Ошибка озвучки", ex.Message, ToolTipIcon.Warning);
            }
        }

        // Messages are newest first. Only read the final answer of a successful turn.
        private static string CompletedReply(object[] messages, string prompt, string baseline)
        {
            if (messages.Length < 3) return "";
            var idle = AsDict(messages[0]);
            if (ToStr(GetVal(idle, "type")) != "idle" || ToStr(GetVal(idle, "outcome")) != "succeeded") return "";
            string answer = null;
            for (int i = 1; i < messages.Length; i++) {
                var message = AsDict(messages[i]);
                string type = ToStr(GetVal(message, "type"));
                if (type == "idle" || ToStr(GetVal(message, "id")) == baseline) break;
                if (type == "user") return ToStr(GetVal(message, "text")).Trim() == prompt ? answer ?? "" : "";
                if (type == "assistant" && answer == null) {
                    string finish = ToStr(GetVal(message, "finish"));
                    if (finish != "stop" && finish != "length") return "";
                    answer = ExtractAssistantText(message);
                }
            }
            return "";
        }

        private void HandleSend(string text, bool fromVoice)
        {
            StopSpeech();
            int gen;
            lock (_sync)
            {
                if (_posting) return;
                gen = _sessionGeneration;
                _spokenPrompt = fromVoice && _config.SpeakReplies ? text : null;
                _spokenGeneration = gen;
                _posting = true;
                _waitingForNew = true;
                _baselineAssistantId = _latestAssistantId ?? "";
                _minBusyUntil = DateTime.UtcNow.AddMilliseconds(1600);
                _sendStartedUtc = DateTime.UtcNow;
                _preview = "";
                _error = "";
                _busy = true;
                _status = "busy";
            }
            ResetVoiceTextInternal(true);
            PushState();
            SetPollInterval(550);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string sid = EnsureSession();
                    string baseline;
                    lock (_sync) { baseline = _baselineAssistantId ?? ""; }
                    if (baseline.Length == 0)
                    {
                        string latest = FetchLatestAssistantId(sid);
                        if (latest.Length > 0)
                        {
                            lock (_sync) { _baselineAssistantId = latest; }
                        }
                    }
                    Dictionary<string, object> body = new Dictionary<string, object>();
                    body["text"] = text;
                    string json;
                    lock (_jsonLock) { json = _json.Serialize(body); }
                    ApiRequest("POST", "/api/session/" + Uri.EscapeDataString(sid) + "/prompt", json);
                    lock (_sync) { _minBusyUntil = DateTime.UtcNow.AddMilliseconds(1800); }
                    MaybeAutoTitle(sid, text);
                }
                catch (Exception ex)
                {
                    lock (_sync)
                    {
                        if (gen != _sessionGeneration) return;
                        _spokenPrompt = null;
                        _posting = false;
                        _waitingForNew = false;
                        _busy = false;
                        _status = "error";
                        _error = FriendlyError(ex);
                    }
                    BeginInvokeSafe(delegate { SetPollInterval(3500); PushState(); });
                    return;
                }
                lock (_sync)
                {
                    if (gen == _sessionGeneration) _posting = false;
                }
                KickRefresh();
            });
        }

        private static bool IsGenericSessionTitle(string title)
        {
            string t = (title ?? "").Trim();
            return t.Length == 0 || t == "OpenCode Widget" || t == "OpenCode Widget Test" || t == "Новый диалог";
        }

        private static string MakeSessionTitle(string text)
        {
            string t = (text ?? "").Trim();
            if (t.Length == 0) return "Новый диалог";
            StringBuilder sb = new StringBuilder();
            bool space = false;
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if (c == '\r' || c == '\n' || c == '\t' || c == ' ')
                {
                    space = true;
                    continue;
                }
                if (space && sb.Length > 0) sb.Append(' ');
                space = false;
                sb.Append(c);
            }
            string s = sb.ToString();
            if (s.Length > 44) s = s.Substring(0, 43).TrimEnd() + "…";
            return s.Length > 0 ? s : "Новый диалог";
        }

        private void MaybeAutoTitle(string sid, string text)
        {
            try
            {
                string info = ApiRequest("GET", "/api/session/" + Uri.EscapeDataString(sid), null);
                Dictionary<string, object> root = AsDict(Deserialize(info));
                Dictionary<string, object> data = AsDict(GetVal(root, "data"));
                string title = ToStr(GetVal(data, "title"));
                if (!IsGenericSessionTitle(title)) return;
                string newTitle = MakeSessionTitle(text);
                Dictionary<string, object> body = new Dictionary<string, object>();
                body["title"] = newTitle;
                string json;
                lock (_jsonLock) { json = _json.Serialize(body); }
                ApiRequest("PATCH", "/api/session/" + Uri.EscapeDataString(sid), json);
            }
            catch
            {
            }
        }

        private string FetchLatestAssistantId(string sid)
        {
            string msgsJson = ApiRequest("GET", "/api/session/" + Uri.EscapeDataString(sid) + "/message?limit=10&order=desc", null);
            object[] msgs = AsArray(AsDict(Deserialize(msgsJson)), "data");
            if (msgs == null) return "";
            for (int i = 0; i < msgs.Length; i++)
            {
                Dictionary<string, object> m = AsDict(msgs[i]);
                if (m != null && ToStr(GetVal(m, "type")) == "assistant")
                {
                    return ToStr(GetVal(m, "id"));
                }
            }
            return "";
        }

        private void SetPollInterval(int ms)
        {
            if (_pollTimer == null) return;
            if (_pollTimer.Interval != ms) _pollTimer.Interval = ms;
            if (!_pollTimer.Enabled) _pollTimer.Start();
        }

        private void KickRefresh()
        {
            if (!_webReady) return;
            if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    DoRefresh();
                }
                finally
                {
                    Interlocked.Exchange(ref _refreshing, 0);
                }
            });
        }

        private void DoRefresh()
        {
            int generation;
            DateTime request;
            lock (_sync) { generation = _sessionGeneration; request = _sendStartedUtc; }
            try
            {
                string sid = EnsureSession();
                string activeJson;
                string msgsJson;
                TryFetchState(sid, out activeJson, out msgsJson);
                bool active = IsSessionActive(activeJson, sid);
                if (_dialogsOpen)
                {
                    try
                    {
                        List<Dictionary<string, object>> freshSessions = FetchSessionsList();
                        lock (_sync) { _sessions = freshSessions; }
                    }
                    catch
                    {
                    }
                }

                Dictionary<string, object> msgsRoot = AsDict(Deserialize(msgsJson));
                object[] msgs = AsArray(msgsRoot, "data");
                if (msgs == null) msgs = new object[0];

                string newestAssistantId = "";
                for (int i = 0; i < msgs.Length; i++)
                {
                    Dictionary<string, object> m = AsDict(msgs[i]);
                    if (m != null && ToStr(GetVal(m, "type")) == "assistant")
                    {
                        newestAssistantId = ToStr(GetVal(m, "id"));
                        break;
                    }
                }

                bool waiting;
                bool posting;
                string baseline;
                DateTime minBusy;
                DateTime sendStarted;
                lock (_sync)
                {
                    waiting = _waitingForNew;
                    posting = _posting;
                    baseline = _baselineAssistantId ?? "";
                    minBusy = _minBusyUntil;
                    sendStarted = _sendStartedUtc;
                }

                int baselineIndex = -1;
                if (waiting)
                {
                    if (baseline.Length == 0)
                    {
                        baselineIndex = msgs.Length;
                    }
                    else
                    {
                        for (int i = 0; i < msgs.Length; i++)
                        {
                            Dictionary<string, object> m = AsDict(msgs[i]);
                            if (m != null && ToStr(GetVal(m, "id")) == baseline)
                            {
                                baselineIndex = i;
                                break;
                            }
                        }
                        if (baselineIndex < 0) baselineIndex = msgs.Length;
                    }
                }

                string candidate = "";
                bool foundNew = false;
                bool inProgress = false;
                if (waiting)
                {
                    for (int i = 0; i < baselineIndex; i++)
                    {
                        Dictionary<string, object> m = AsDict(msgs[i]);
                        if (m == null || ToStr(GetVal(m, "type")) != "assistant") continue;
                        string t = ExtractAssistantText(m);
                        if (t.Length > 0 && !foundNew)
                        {
                            candidate = t;
                            foundNew = true;
                        }
                        if (ToStr(GetVal(m, "finish")).Length == 0)
                        {
                            inProgress = true;
                        }
                    }
                }
                else
                {
                    candidate = FindLatestAssistantText(msgs);
                }

                bool timedOutWaiting = waiting && !foundNew && !active && !posting
                    && DateTime.UtcNow >= minBusy
                    && (DateTime.UtcNow - sendStarted).TotalSeconds > 2.5;

                bool busy = posting || active || inProgress || DateTime.UtcNow < minBusy;

                string finalPreview;
                bool stillWaiting;
                if (waiting && !foundNew && !timedOutWaiting)
                {
                    finalPreview = "";
                    stillWaiting = true;
                }
                else if (waiting && foundNew)
                {
                    finalPreview = candidate;
                    stillWaiting = false;
                }
                else if (timedOutWaiting)
                {
                    finalPreview = FindLatestAssistantText(msgs);
                    stillWaiting = false;
                }
                else
                {
                    finalPreview = candidate;
                    stillWaiting = false;
                }

                string speech = "";
                bool idle = msgs.Length > 0 && ToStr(GetVal(AsDict(msgs[0]), "type")) == "idle";
                bool pending;
                lock (_sync) { pending = _spokenPrompt != null && _spokenGeneration == generation; }
                if (pending && idle && !busy && msgs.Length >= 40 &&
                    !Array.Exists(msgs, m => ToStr(GetVal(AsDict(m), "type")) == "user"))
                {
                    // Long tool runs can push the question out of the preview window.
                    try {
                        string users = ApiRequest("GET", "/api/session/" + Uri.EscapeDataString(sid) + "/message?limit=1&order=desc&type=user", null);
                        object[] latest = AsArray(AsDict(Deserialize(users)), "data");
                        if (latest != null && latest.Length == 1 && ToStr(GetVal(AsDict(latest[0]), "type")) == "user") {
                            Array.Resize(ref msgs, msgs.Length + 1);
                            msgs[msgs.Length - 1] = latest[0];
                        }
                    } catch (Exception) { /* Keep the visible answer on a lookup failure. */ }
                }
                lock (_sync)
                {
                    if (generation != _sessionGeneration || request != _sendStartedUtc) return;
                    if (!busy && !_posting && _spokenPrompt != null && _spokenGeneration == generation && sid == _sessionId && DateTime.UtcNow >= _minBusyUntil) {
                        speech = CompletedReply(msgs, _spokenPrompt, baseline);
                        if (speech.Length == 0 && (idle || timedOutWaiting)) _spokenPrompt = null;
                    }
                    _preview = finalPreview ?? "";
                    _error = "";
                    _busy = busy;
                    _status = busy ? "busy" : "idle";
                    _waitingForNew = stillWaiting;
                    _latestAssistantId = newestAssistantId;
                    if (timedOutWaiting) _posting = false;
                }

                BeginInvokeSafe(delegate
                {
                    SetPollInterval(busy ? 550 : 3500);
                    RefreshUsage(sid, busy);
                    if (speech.Length > 0 && generation == _sessionGeneration && request == _sendStartedUtc) {
                        SpeakReply(speech);
                        lock (_sync) { _spokenPrompt = null; }
                    }
                    PushState();
                });
            }
            catch (Exception ex)
            {
                lock (_sync)
                {
                    _posting = false;
                    _waitingForNew = false;
                    _busy = false;
                    _status = "error";
                    _error = FriendlyError(ex);
                }
                BeginInvokeSafe(delegate
                {
                    SetPollInterval(3500);
                    PushState();
                });
            }
        }

        private void TryFetchState(string sid, out string activeJson, out string msgsJson)
        {
            activeJson = "";
            msgsJson = "";
            try
            {
                activeJson = ApiRequest("GET", "/api/session/active", null);
                msgsJson = ApiRequest("GET", "/api/session/" + Uri.EscapeDataString(sid) + "/message?limit=40&order=desc", null);
            }
            catch (ApiException aex)
            {
                if (aex.StatusCode != 404) throw;
                lock (_sessionLock)
                {
                    _sessionId = "";
                    _config.SessionId = "";
                }
                SaveConfig();
                string freshSid = EnsureSession();
                activeJson = ApiRequest("GET", "/api/session/active", null);
                msgsJson = ApiRequest("GET", "/api/session/" + Uri.EscapeDataString(freshSid) + "/message?limit=40&order=desc", null);
            }
        }

        private string EnsureSession()
        {
            lock (_sessionLock)
            {
                if (!string.IsNullOrEmpty(_sessionId)) return _sessionId;

                string foundId = "";
                try
                {
                    string listJson = ApiRequest("GET", "/api/session", null);
                    object[] data = AsArray(AsDict(Deserialize(listJson)), "data");
                    long best = -1;
                    if (data != null)
                    {
                        for (int i = 0; i < data.Length; i++)
                        {
                            Dictionary<string, object> s = AsDict(data[i]);
                            if (s == null) continue;
                            if (ToStr(GetVal(s, "title")) == "OpenCode Widget Test")
                            {
                                long updated = ToLong(GetVal(AsDict(GetVal(s, "time")), "updated"), 0);
                                if (updated > best)
                                {
                                    best = updated;
                                    foundId = ToStr(GetVal(s, "id"));
                                }
                            }
                        }
                    }
                }
                catch
                {
                    throw;
                }

                if (foundId.Length == 0)
                {
                    foundId = CreateSession();
                }
                if (foundId.Length == 0) throw new Exception("Не удалось создать сессию OpenCode");

                _sessionId = foundId;
                _config.SessionId = foundId;
                SaveConfig();
                return _sessionId;
            }
        }

        private string CreateSession()
        {
            string directory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string path = Path.Combine(_dataDir, "workspace.txt");
            if (File.Exists(path)) {
                string preferred = File.ReadAllText(path).Trim();
                if (Path.IsPathRooted(preferred) && Directory.Exists(preferred)) directory = preferred;
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["title"] = "OpenCode Widget Test";
            Dictionary<string, object> loc = new Dictionary<string, object>();
            loc["directory"] = directory;
            body["location"] = loc;
            string bodyJson;
            lock (_jsonLock) { bodyJson = _json.Serialize(body); }
            string createJson = ApiRequest("POST", "/api/session", bodyJson);
            Dictionary<string, object> root = AsDict(Deserialize(createJson));
            Dictionary<string, object> data = AsDict(GetVal(root, "data"));
            return ToStr(GetVal(data, "id"));
        }

        private string FindLatestAssistantText(object[] msgs)
        {
            for (int i = 0; i < msgs.Length; i++)
            {
                Dictionary<string, object> m = AsDict(msgs[i]);
                if (m == null || ToStr(GetVal(m, "type")) != "assistant") continue;
                string t = ExtractAssistantText(m);
                if (t.Length > 0) return t;
            }
            return "";
        }

        private static string ExtractAssistantText(Dictionary<string, object> m)
        {
            object contentObj = GetVal(m, "content");
            object[] parts = contentObj as object[];
            if (parts == null) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < parts.Length; i++)
            {
                Dictionary<string, object> part = AsDict(parts[i]);
                if (part == null) continue;
                if (ToStr(GetVal(part, "type")) == "text")
                {
                    sb.Append(ToStr(GetVal(part, "text")));
                }
            }
            return sb.ToString();
        }

        private bool IsSessionActive(string activeJson, string sid)
        {
            try
            {
                Dictionary<string, object> root = AsDict(Deserialize(activeJson));
                Dictionary<string, object> data = AsDict(GetVal(root, "data"));
                if (data == null) return false;
                object entryObj;
                if (!data.TryGetValue(sid, out entryObj)) return false;
                Dictionary<string, object> entry = AsDict(entryObj);
                if (entry == null) return false;
                string type = ToStr(GetVal(entry, "type"));
                return type.Length > 0 && type != "idle";
            }
            catch
            {
                return false;
            }
        }

        private string FriendlyError(Exception ex)
        {
            ApiException aex = ex as ApiException;
            if (aex != null)
            {
                if (aex.StatusCode == 401) return "Не удалось авторизоваться в OpenCode";
                if (aex.StatusCode == 0) return "Нет связи с OpenCode. Сервер запущен?";
                string detail = (aex.Message ?? "").Trim();
                detail = detail.Replace("\r", " ").Replace("\n", " ");
                if (detail.Length > 120) detail = detail.Substring(0, 120) + "…";
                return "Ошибка OpenCode" + (detail.Length > 0 ? ": " + detail : "");
            }
            WebException wex = ex as WebException;
            if (wex != null) return "Нет связи с OpenCode. Сервер запущен?";
            string msg = (ex.Message ?? "").Trim();
            if (msg.Length > 140) msg = msg.Substring(0, 140) + "…";
            return "Ошибка: " + msg;
        }

        private string BaseUrl
        {
            get
            {
                lock (_connLock)
                {
                    if (string.IsNullOrEmpty(_baseUrl)) _baseUrl = DiscoverBaseUrl();
                    return _baseUrl;
                }
            }
        }

        private string Password
        {
            get
            {
                lock (_connLock)
                {
                    if (string.IsNullOrEmpty(_password)) _password = ReadPassword();
                    return _password;
                }
            }
        }

        private string DiscoverBaseUrl()
        {
            string fallback = "http://127.0.0.1:28894";
            try
            {
                List<string> candidates = new List<string>();
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string cli1 = Path.Combine(local, @"Programs\ai.opencode.desktop\opencode-cli.exe");
                if (File.Exists(cli1)) candidates.Add(cli1);
                string runeCliDir = Path.Combine(roaming, @"rune-opencode.stable\cli");
                if (Directory.Exists(runeCliDir))
                {
                    try
                    {
                        foreach (string d in Directory.GetDirectories(runeCliDir))
                        {
                            string c = Path.Combine(d, "opencode-cli.exe");
                            if (File.Exists(c)) candidates.Add(c);
                        }
                    }
                    catch { }
                }
                foreach (string cli in candidates)
                {
                    try
                    {
                        ProcessStartInfo psi = new ProcessStartInfo(cli, "service status");
                        psi.UseShellExecute = false;
                        psi.CreateNoWindow = true;
                        psi.RedirectStandardOutput = true;
                        psi.RedirectStandardError = true;
                        using (Process p = Process.Start(psi))
                        {
                            string output = p.StandardOutput.ReadToEnd();
                            p.WaitForExit(4000);
                            Match m = Regex.Match(output ?? "", @"https?://127\.0\.0\.1:\d+");
                            if (m.Success) return m.Value;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            return fallback;
        }

        private string ReadPassword()
        {
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".config\opencode\service.json");
                if (File.Exists(path))
                {
                    string text = File.ReadAllText(path, Encoding.UTF8);
                    Dictionary<string, object> root = AsDict(Deserialize(text));
                    string pw = ToStr(GetVal(root, "password"));
                    if (pw.Length > 0) return pw;
                }
            }
            catch
            {
            }
            return "";
        }

        private string ApiRequest(string method, string path, string body)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    string baseUrl = BaseUrl;
                    string pw = Password;
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(baseUrl + path);
                    req.Method = method;
                    req.Timeout = 20000;
                    req.ReadWriteTimeout = 20000;
                    req.KeepAlive = true;
                    req.Accept = "application/json";
                    if (pw.Length > 0)
                    {
                        req.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("opencode:" + pw));
                    }
                    if (body != null)
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(body);
                        req.ContentType = "application/json; charset=utf-8";
                        req.ContentLength = bytes.Length;
                        using (Stream rs = req.GetRequestStream())
                        {
                            rs.Write(bytes, 0, bytes.Length);
                        }
                    }
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        {
                            return sr.ReadToEnd();
                        }
                    }
                }
                catch (WebException wex)
                {
                    last = wex;
                    string detail = "";
                    int code = 0;
                    HttpWebResponse httpResp = wex.Response as HttpWebResponse;
                    if (wex.Response != null)
                    {
                        try
                        {
                            if (httpResp != null) code = (int)httpResp.StatusCode;
                            using (StreamReader sr = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                            {
                                detail = sr.ReadToEnd();
                            }
                        }
                        catch { }
                    }
                    if (code == 401)
                    {
                        lock (_connLock) { _password = ""; _baseUrl = ""; }
                        if (attempt == 0) continue;
                    }
                    if (attempt == 0 && (httpResp == null || code == 0))
                    {
                        lock (_connLock) { _baseUrl = ""; }
                        continue;
                    }
                    throw new ApiException(code, string.IsNullOrEmpty(detail) ? wex.Message : detail, wex);
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (attempt == 0)
                    {
                        lock (_connLock) { _baseUrl = ""; }
                        continue;
                    }
                    throw;
                }
            }
            throw last ?? new Exception("API request failed");
        }

        private void PushState()
        {
            if (!_webReady) return;
            Dictionary<string, object> d = new Dictionary<string, object>();
            lock (_sync)
            {
                d["type"] = "state";
                d["lines"] = ClampLines(_config.Lines);
                d["topmost"] = _config.AlwaysOnTop;
                d["pinned"] = _config.Pinned;
                d["opacity"] = (int)Math.Round(ClampOpacity(_config.Opacity) * 100.0);
                d["voiceEnabled"] = _config.VoiceEnabled;
                d["googleVoice"] = _config.GoogleVoice;
                bool hexAvailable = File.Exists(HexCli);
                d["hexAvailable"] = hexAvailable;
                d["useHex"] = _config.UseHex && hexAvailable;
                d["voiceSendDelay"] = ClampVoiceSendDelay(_config.VoiceSendDelay);
                d["voiceState"] = _playingReply && _voiceFocused ? "playback" : (_voiceState ?? "idle");
                d["voiceError"] = _voiceError ?? "";
                d["voiceFinishing"] = _voiceFinalizing;
                d["minimized"] = _minimized;
                d["barAtTop"] = _barAtTop;
                d["settingsOpen"] = _settingsOpen;
                d["dialogsOpen"] = _dialogsOpen;
                d["sessionId"] = _sessionId ?? "";
                d["contextUsage"] = _usageSession == _sessionId ? _contextUsage : null;
                d["sessions"] = _sessions ?? new List<Dictionary<string, object>>();
                bool awaitingSpeech = _spokenPrompt != null && _spokenGeneration == _sessionGeneration;
                d["narration"] = _playingReply ? _speechText : "";
                d["preview"] = awaitingSpeech || _playingReply ? "" : (_preview ?? "");
                d["status"] = _status ?? "idle";
                d["error"] = _error ?? "";
            }
            string json;
            lock (_jsonLock) { json = _json.Serialize(d); }
            SendToPage(json);
        }

        private void SendToPage(string json)
        {
            if (!_webReady || _webView == null || _webView.CoreWebView2 == null) return;
            try
            {
                if (InvokeRequired)
                {
                    if (!IsHandleCreated) return;
                    BeginInvoke(new Action(delegate { SendToPage(json); }));
                    return;
                }
                _webView.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch
            {
            }
        }

        private void BeginInvokeSafe(Action action)
        {
            try
            {
                if (!IsHandleCreated || IsDisposed) return;
                if (InvokeRequired) BeginInvoke(action);
                else action();
            }
            catch
            {
            }
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_reallyExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            SaveConfig();
            StopSpeech(false);
            if (_speaker != null) _speaker.Dispose();
            _voiceWorkerStop = true;
            _captureCheck.Dispose();
            _taskbarCheck.Dispose();
            try { _voicePartialSignal.Set(); } catch { }
            try { _voiceFinalSignal.Set(); } catch { }
            if (_voice != null)
            {
                try { _voice.Stop(); } catch { }
                try { _voice.Dispose(); } catch { }
                _voice = null;
            }
            if (_pollTimer != null)
            {
                _pollTimer.Stop();
                _pollTimer.Dispose();
            }
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
            }
            if (_trayMenu != null) _trayMenu.Dispose();
        }

        private object Deserialize(string json)
        {
            lock (_jsonLock)
            {
                return _json.DeserializeObject(json);
            }
        }

        private static object DeserializeStatic(string json)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            return js.DeserializeObject(json);
        }

        private static object GetVal(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object v;
            if (dict.TryGetValue(key, out v)) return v;
            return null;
        }

        private static Dictionary<string, object> AsDict(object o)
        {
            return o as Dictionary<string, object>;
        }

        private static object[] AsArray(Dictionary<string, object> dict, string key)
        {
            return GetVal(dict, key) as object[];
        }

        private static string ToStr(object o)
        {
            if (o == null) return "";
            return Convert.ToString(o, CultureInfo.InvariantCulture) ?? "";
        }

        private static int ToInt(object o, int fallback)
        {
            if (o == null) return fallback;
            try { return Convert.ToInt32(o, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        private static double ToDouble(object o, double fallback)
        {
            if (o == null) return fallback;
            try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        private static long ToLong(object o, long fallback)
        {
            if (o == null) return fallback;
            try { return Convert.ToInt64(o, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        private static bool ToBool(object o, bool fallback)
        {
            if (o == null) return fallback;
            if (o is bool) return (bool)o;
            bool b;
            if (bool.TryParse(Convert.ToString(o, CultureInfo.InvariantCulture), out b)) return b;
            return fallback;
        }
    }

    internal sealed class VoiceCapture : IDisposable
    {
        private const int SampleRate = 16000;
        private const int FrameSamples = 800;
        private const int MaxSeconds = 120;
        private const int MaxSamples = SampleRate * MaxSeconds;
        private const int PauseSilenceSamples = SampleRate * 65 / 100;
        private const int PrerollSamples = SampleRate * 3 / 10;
        private const int TailSamples = SampleRate * 25 / 100;
        private const int PartialIntervalSamples = SampleRate * 22 / 100;
        private const int MinSpeechSamples = SampleRate * 3 / 10;

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr hwi, uint uDeviceID, ref WAVEFORMATEX pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);
        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInStop(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr hwi);

        public event Action<string, string> StatusChanged;
        public event Action SpeechStarted;
        public event Action SpeechPaused;
        public event Action<short[]> AudioPartial;
        public event Action<short[]> SegmentEnded;

        private readonly object _gate = new object();
        private readonly short[] _frame = new short[FrameSamples];
        private IntPtr _hwi = IntPtr.Zero;
        private IntPtr _dataPtr = IntPtr.Zero;
        private IntPtr _hdrPtr = IntPtr.Zero;
        private System.Threading.Timer _timer;
        private bool _prepared;
        private bool _running;
        private int _ticking;
        private int _frameCursor;
        private int _recordedSamples;
        public int Position { get { lock (_gate) return _running ? _recordedSamples : 0; } }
        private int _voiceRun;
        private bool _speechActive;
        private int _speechStartSample;
        private int _lastVoiceEndSample;
        private int _lastSegmentEndSample;
        private int _lastPartialEmitSample;
        private double _noiseFloor = 25.0;

        public void Start()
        {
            string error = null;
            lock (_gate)
            {
                if (_hwi != IntPtr.Zero) return;
                StopLocked();
                WAVEFORMATEX fmt = new WAVEFORMATEX();
                fmt.wFormatTag = 1;
                fmt.nChannels = 1;
                fmt.nSamplesPerSec = SampleRate;
                fmt.wBitsPerSample = 16;
                fmt.nBlockAlign = 2;
                fmt.nAvgBytesPerSec = SampleRate * 2;
                fmt.cbSize = 0;
                IntPtr h = IntPtr.Zero;
                int r = waveInOpen(out h, 0xFFFFFFFF, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
                if (r != 0)
                {
                    error = "Не удалось открыть микрофон (код " + r + ")";
                }
                else
                {
                    _hwi = h;
                    try
                    {
                        int bytes = MaxSamples * 2;
                        _dataPtr = Marshal.AllocHGlobal(bytes);
                        _hdrPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WAVEHDR)));
                        WAVEHDR hdr = new WAVEHDR();
                        hdr.lpData = _dataPtr;
                        hdr.dwBufferLength = (uint)bytes;
                        Marshal.StructureToPtr(hdr, _hdrPtr, false);
                        int r2 = waveInPrepareHeader(_hwi, _hdrPtr, Marshal.SizeOf(typeof(WAVEHDR)));
                        if (r2 != 0) throw new Exception("Не удалось подготовить буфер микрофона (код " + r2 + ")");
                        _prepared = true;
                        r2 = waveInAddBuffer(_hwi, _hdrPtr, Marshal.SizeOf(typeof(WAVEHDR)));
                        if (r2 != 0) throw new Exception("Не удалось запустить буфер микрофона (код " + r2 + ")");
                        r2 = waveInStart(_hwi);
                        if (r2 != 0) throw new Exception("Не удалось включить микрофон (код " + r2 + ")");
                        _frameCursor = 0;
                        _recordedSamples = 0;
                        _voiceRun = 0;
                        _speechActive = false;
                        _speechStartSample = 0;
                        _lastVoiceEndSample = 0;
                        _lastSegmentEndSample = 0;
                        _lastPartialEmitSample = 0;
                        _noiseFloor = 25.0;
                        _running = true;
                        _timer = new System.Threading.Timer(OnTimer, null, 70, 60);
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                        StopLocked();
                    }
                }
            }
            if (error != null) RaiseStatus("error", error);
            else RaiseStatus("listening", "");
        }

        public void Stop()
        {
            lock (_gate)
            {
                StopLocked();
            }
        }

        private void StopLocked()
        {
            _running = false;
            System.Threading.Timer t = _timer;
            _timer = null;
            if (t != null)
            {
                try { t.Dispose(); } catch { }
            }
            IntPtr h = _hwi;
            _hwi = IntPtr.Zero;
            if (h != IntPtr.Zero)
            {
                try { waveInStop(h); } catch { }
                try { waveInReset(h); } catch { }
                if (_prepared && _hdrPtr != IntPtr.Zero)
                {
                    try { waveInUnprepareHeader(h, _hdrPtr, Marshal.SizeOf(typeof(WAVEHDR))); } catch { }
                }
                try { waveInClose(h); } catch { }
            }
            _prepared = false;
            if (_hdrPtr != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(_hdrPtr); } catch { }
                _hdrPtr = IntPtr.Zero;
            }
            if (_dataPtr != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(_dataPtr); } catch { }
                _dataPtr = IntPtr.Zero;
            }
        }

        private void RaiseStatus(string state, string detail)
        {
            Action<string, string> handler = StatusChanged;
            if (handler != null)
            {
                try { handler(state, detail); } catch { }
            }
        }

        private void RaiseSpeechStarted()
        {
            Action handler = SpeechStarted;
            if (handler != null)
            {
                try { handler(); } catch { }
            }
        }

        private void RaiseSpeechPaused()
        {
            Action handler = SpeechPaused;
            if (handler != null)
            {
                try { handler(); } catch { }
            }
        }

        private void RaiseAudioPartial(short[] samples)
        {
            Action<short[]> handler = AudioPartial;
            if (handler != null)
            {
                try { handler(samples); } catch { }
            }
        }

        private void RaiseSegmentEnded(short[] samples)
        {
            Action<short[]> handler = SegmentEnded;
            if (handler != null)
            {
                try { handler(samples); } catch { }
            }
        }

        private static double ComputeRms(short[] samples, int count)
        {
            if (count <= 0) return 0.0;
            double sum = 0.0;
            for (int i = 0; i < count; i++)
            {
                double v = samples[i];
                sum += v * v;
            }
            return Math.Sqrt(sum / count);
        }

        private short[] ExtractRangeLocked(int start, int end)
        {
            if (end > _recordedSamples) end = _recordedSamples;
            if (end < 0) end = 0;
            if (start < 0) start = 0;
            if (start > end) start = end;
            int count = end - start;
            if (count <= 0 || _dataPtr == IntPtr.Zero) return new short[0];
            short[] result = new short[count];
            Marshal.Copy(new IntPtr(_dataPtr.ToInt64() + (long)start * 2L), result, 0, count);
            return result;
        }

        private void OnTimer(object state)
        {
            if (Interlocked.Exchange(ref _ticking, 1) != 0) return;
            try
            {
                bool emitSpeech = false;
                bool paused = false;
                short[] partial = null;
                short[] ended = null;
                lock (_gate)
                {
                    if (_hwi == IntPtr.Zero || !_running || _dataPtr == IntPtr.Zero || _hdrPtr == IntPtr.Zero) return;
                    WAVEHDR hdr = (WAVEHDR)Marshal.PtrToStructure(_hdrPtr, typeof(WAVEHDR));
                    int recorded = (int)(hdr.dwBytesRecorded / 2);
                    if (recorded > MaxSamples) recorded = MaxSamples;
                    _recordedSamples = recorded;
                    while (recorded - _frameCursor >= FrameSamples)
                    {
                        int frameStart = _frameCursor;
                        int frameEnd = frameStart + FrameSamples;
                        Marshal.Copy(new IntPtr(_dataPtr.ToInt64() + (long)frameStart * 2L), _frame, 0, FrameSamples);
                        double rms = ComputeRms(_frame, FrameSamples);
                        double threshold = Math.Max(90.0, _noiseFloor * 3.5);
                        bool voice = rms >= threshold;
                        if (!voice && !_speechActive)
                        {
                            _noiseFloor = _noiseFloor * 0.96 + rms * 0.04;
                            if (_noiseFloor < 8.0) _noiseFloor = 8.0;
                            if (_noiseFloor > 3000.0) _noiseFloor = 3000.0;
                            threshold = Math.Max(90.0, _noiseFloor * 3.5);
                            voice = rms >= threshold;
                        }
                        if (voice) _voiceRun++;
                        else _voiceRun = 0;
                        if (!_speechActive && _voiceRun >= 2)
                        {
                            _speechActive = true;
                            int start = frameStart - PrerollSamples;
                            if (start < _lastSegmentEndSample) start = _lastSegmentEndSample;
                            if (start < 0) start = 0;
                            _speechStartSample = start;
                            _lastVoiceEndSample = frameEnd;
                            _lastPartialEmitSample = frameEnd;
                            emitSpeech = true;
                        }
                        else if (_speechActive && voice)
                        {
                            _lastVoiceEndSample = frameEnd;
                        }
                        _frameCursor = frameEnd;
                        if (_speechActive && frameEnd - _lastVoiceEndSample >= PauseSilenceSamples)
                        {
                            int end = Math.Min(recorded, _lastVoiceEndSample + TailSamples);
                            if (end - _speechStartSample >= MinSpeechSamples)
                            {
                                ended = ExtractRangeLocked(_speechStartSample, end);
                                paused = true;
                            }
                            _lastSegmentEndSample = end;
                            _speechActive = false;
                            _voiceRun = 0;
                            break;
                        }
                    }
                    if (_speechActive && !paused && _frameCursor - _lastPartialEmitSample >= PartialIntervalSamples)
                    {
                        if (_frameCursor - _speechStartSample >= FrameSamples)
                        {
                            partial = ExtractRangeLocked(_speechStartSample, _frameCursor);
                            _lastPartialEmitSample = _frameCursor;
                        }
                    }
                    if (recorded >= MaxSamples - FrameSamples)
                    {
                        if (_speechActive)
                        {
                            int end = Math.Min(recorded, _lastVoiceEndSample + TailSamples);
                            if (end - _speechStartSample >= MinSpeechSamples)
                            {
                                ended = ExtractRangeLocked(_speechStartSample, end);
                                paused = true;
                            }
                            _speechActive = false;
                        }
                        StopLocked();
                        Start();
                    }
                }
                if (emitSpeech) RaiseSpeechStarted();
                if (ended != null)
                {
                    RaiseSegmentEnded(ended);
                    if (paused) RaiseSpeechPaused();
                }
                if (partial != null) RaiseAudioPartial(partial);
            }
            finally
            {
                Interlocked.Exchange(ref _ticking, 0);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                StopLocked();
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); }
            catch { }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "OpenCodeWidgetTest_SingleInstance_Mutex", out createdNew))
            {
                if (!createdNew)
                {
                    try
                    {
                        using (EventWaitHandle ev = EventWaitHandle.OpenExisting("OpenCodeWidgetTest_ShowEvent"))
                        {
                            ev.Set();
                        }
                    }
                    catch
                    {
                    }
                    IntPtr hwnd = FindWindow(null, "OpenCode Widget Test");
                    if (hwnd != IntPtr.Zero)
                    {
                        ShowWindow(hwnd, 9);
                        SetForegroundWindow(hwnd);
                    }
                    return;
                }

                using (EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "OpenCodeWidgetTest_ShowEvent"))
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    WidgetForm form = new WidgetForm();
                    Thread listener = new Thread(delegate()
                    {
                        while (true)
                        {
                            try
                            {
                                showEvent.WaitOne();
                                if (form.IsDisposed) break;
                                form.BeginInvoke(new Action(delegate { form.ShowFromTray(); }));
                            }
                            catch
                            {
                                break;
                            }
                        }
                    });
                    listener.IsBackground = true;
                    listener.Start();
                    Application.Run(form);
                }
            }
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
    }
}
