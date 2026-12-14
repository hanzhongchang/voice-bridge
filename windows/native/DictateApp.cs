// Voice Bridge for Windows — global push-to-talk dictation.
//
// Hold Right Alt anywhere, speak, release: the recording is sent to the local
// Voice Bridge HTTP service (SenseVoice) and the transcript is pasted into the
// focused application.
//
// Compiled with the .NET Framework 4.8 C# 5 compiler (csc.exe). Keep the syntax
// compatible with C# 5: no string interpolation, no ?. , no expression bodies.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VoiceBridge
{
    internal static class Log
    {
        private static readonly object Gate = new object();
        private static string file;

        public static void Init(string root)
        {
            try
            {
                string dir = Path.Combine(root, "logs");
                Directory.CreateDirectory(dir);
                file = Path.Combine(dir, "dictate.log");
            }
            catch { file = null; }
        }

        public static void Write(string message)
        {
            if (file == null) return;
            try
            {
                lock (Gate)
                {
                    File.AppendAllText(file, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + message + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }
    }

    internal sealed class Config
    {
        public int Port = 17391;
        public string PttKey = "RightAlt";
        public string Language = "auto";
        public double MinRecordSeconds = 0.35;
        public double MaxRecordSeconds = 120;
        public bool Beep = true;
        public bool Overlay = true;
        public string InjectMode = "paste";
        public bool RestoreClipboard = true;
        public int PasteDelayMs = 220;
        public bool Enabled = true;
        public string Root;

        private static object Get(IDictionary<string, object> map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) ? value : null;
        }

        private static IDictionary<string, object> Section(IDictionary<string, object> root, string name)
        {
            return Get(root, name) as IDictionary<string, object>;
        }

        private static string Str(IDictionary<string, object> map, string key, string fallback)
        {
            object value = Get(map, key);
            return value == null ? fallback : Convert.ToString(value);
        }

        private static double Num(IDictionary<string, object> map, string key, double fallback)
        {
            object value = Get(map, key);
            if (value == null) return fallback;
            double parsed;
            return double.TryParse(Convert.ToString(value), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out parsed) ? parsed : fallback;
        }

        private static bool Bool(IDictionary<string, object> map, string key, bool fallback)
        {
            object value = Get(map, key);
            if (value == null) return fallback;
            bool parsed;
            return bool.TryParse(Convert.ToString(value), out parsed) ? parsed : fallback;
        }

        public static Config Load(string root)
        {
            Config config = new Config();
            config.Root = root;
            string path = Path.Combine(root, "config.json");
            try
            {
                if (File.Exists(path))
                {
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    IDictionary<string, object> json = serializer.DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as IDictionary<string, object>;
                    IDictionary<string, object> server = Section(json, "server");
                    IDictionary<string, object> hotkey = Section(json, "hotkey");
                    IDictionary<string, object> inject = Section(json, "inject");
                    config.Port = (int)Num(server, "port", 17391);
                    config.PttKey = Str(hotkey, "pttKey", "RightAlt");
                    config.Language = Str(hotkey, "language", "auto");
                    config.MinRecordSeconds = Num(hotkey, "minRecordSeconds", 0.35);
                    config.MaxRecordSeconds = Num(hotkey, "maxRecordSeconds", 120);
                    config.Beep = Bool(hotkey, "beep", true);
                    config.Overlay = Bool(hotkey, "overlay", true);
                    config.Enabled = Bool(hotkey, "enabled", true);
                    config.InjectMode = Str(inject, "mode", "paste");
                    config.RestoreClipboard = Bool(inject, "restoreClipboard", true);
                    config.PasteDelayMs = (int)Num(inject, "pasteDelayMs", 220);
                }
            }
            catch (Exception error)
            {
                Log.Write("config load failed: " + error.Message);
            }
            return config;
        }
    }

    internal static class Native
    {
        public const int WH_KEYBOARD_LL = 13;
        public const int WM_KEYDOWN = 0x0100;
        public const int WM_KEYUP = 0x0101;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSKEYUP = 0x0105;

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern int GetWindowThreadProcessId(IntPtr hWnd, out int processId);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int command);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const int SW_HIDE = 0;
        public const int SW_SHOWNOACTIVATE = 4;
    }

    /// <summary>Records 16 kHz mono PCM16 from the default capture device.</summary>
    internal sealed class WaveRecorder : IDisposable
    {
        private const int WAVE_MAPPER = -1;
        private const int BYTES_PER_SECOND = 32000; // 16 kHz mono 16-bit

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

        private delegate void WaveInProc(IntPtr hwi, int msg, IntPtr user, IntPtr hdr, IntPtr reserved);

        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr hwi, UIntPtr deviceId, ref WAVEFORMATEX format, WaveInProc callback, IntPtr instance, int flags);

        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr header, int size);

        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr header, int size);

        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr hwi, IntPtr header, int size);

        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInStop(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr hwi);

        private readonly object gate = new object();
        private IntPtr handle = IntPtr.Zero;
        private IntPtr headerPtr = IntPtr.Zero;
        private IntPtr dataPtr = IntPtr.Zero;
        private int capacityBytes;
        private volatile bool running;

        public volatile float Peak;
        public DateTime StartedAt;

        public static int DeviceCount()
        {
            return (int)waveInGetNumDevs();
        }

        [DllImport("winmm.dll")]
        private static extern uint waveInGetNumDevs();

        public void Start(double maxSeconds)
        {
            WAVEFORMATEX format = new WAVEFORMATEX();
            format.wFormatTag = 1;
            format.nChannels = 1;
            format.nSamplesPerSec = 16000;
            format.wBitsPerSample = 16;
            format.nBlockAlign = 2;
            format.nAvgBytesPerSec = 32000;
            format.cbSize = 0;

            int seconds = (int)Math.Ceiling(Math.Max(1, Math.Min(180, maxSeconds)));
            capacityBytes = seconds * BYTES_PER_SECOND;

            int result = waveInOpen(out handle, new UIntPtr(unchecked((uint)WAVE_MAPPER)), ref format, null, IntPtr.Zero, 0);
            if (result != 0) throw new InvalidOperationException("waveInOpen failed with code " + result + " (no microphone or the device is busy)");

            int size = Marshal.SizeOf(typeof(WAVEHDR));
            dataPtr = Marshal.AllocHGlobal(capacityBytes);
            headerPtr = Marshal.AllocHGlobal(size);
            WAVEHDR hdr = new WAVEHDR();
            hdr.lpData = dataPtr;
            hdr.dwBufferLength = (uint)capacityBytes;
            Marshal.StructureToPtr(hdr, headerPtr, false);
            int prepared = waveInPrepareHeader(handle, headerPtr, size);
            if (prepared != 0) throw new InvalidOperationException("waveInPrepareHeader failed: " + prepared);
            int added = waveInAddBuffer(handle, headerPtr, size);
            if (added != 0) throw new InvalidOperationException("waveInAddBuffer failed: " + added);

            Peak = 0f;
            StartedAt = DateTime.UtcNow;
            running = true;
            int started = waveInStart(handle);
            if (started != 0) throw new InvalidOperationException("waveInStart failed: " + started);
        }

        /// <summary>Measure the most recent 100 ms of captured audio for the level meter.</summary>
        public void UpdateLevel()
        {
            if (!running || dataPtr == IntPtr.Zero) return;
            double elapsed = (DateTime.UtcNow - StartedAt).TotalSeconds;
            int written = (int)Math.Min(capacityBytes, elapsed * BYTES_PER_SECOND);
            int window = Math.Min(3200, written);
            if (window < 2) return;
            float peak = 0f;
            int from = written - window;
            for (int i = 0; i + 1 < window; i += 2)
            {
                short sample = (short)(Marshal.ReadByte(dataPtr, from + i) | (Marshal.ReadByte(dataPtr, from + i + 1) << 8));
                float value = Math.Abs(sample / 32768f);
                if (value > peak) peak = value;
            }
            Peak = peak;
        }

        /// <summary>Stop capture and return a complete PCM16 WAV file.</summary>
        public byte[] Stop()
        {
            lock (gate)
            {
                running = false;
                if (handle != IntPtr.Zero)
                {
                    waveInStop(handle);
                    waveInReset(handle);
                }
            }
            Thread.Sleep(60);
            lock (gate)
            {
                int length = 0;
                if (headerPtr != IntPtr.Zero)
                {
                    WAVEHDR hdr = (WAVEHDR)Marshal.PtrToStructure(headerPtr, typeof(WAVEHDR));
                    length = (int)hdr.dwBytesRecorded;
                }
                if (length <= 0)
                {
                    double elapsed = (DateTime.UtcNow - StartedAt).TotalSeconds;
                    length = (int)Math.Min(capacityBytes, elapsed * BYTES_PER_SECOND);
                }
                length = Math.Min(length, capacityBytes);
                length -= length % 2;
                byte[] data = new byte[Math.Max(0, length)];
                if (dataPtr != IntPtr.Zero && data.Length > 0) Marshal.Copy(dataPtr, data, 0, data.Length);
                if (handle != IntPtr.Zero)
                {
                    int size = Marshal.SizeOf(typeof(WAVEHDR));
                    if (headerPtr != IntPtr.Zero) { waveInUnprepareHeader(handle, headerPtr, size); Marshal.FreeHGlobal(headerPtr); headerPtr = IntPtr.Zero; }
                    if (dataPtr != IntPtr.Zero) { Marshal.FreeHGlobal(dataPtr); dataPtr = IntPtr.Zero; }
                    waveInClose(handle);
                    handle = IntPtr.Zero;
                }
                capacityBytes = 0;
                return BuildWav(data);
            }
        }

        private static byte[] BuildWav(byte[] data)
        {
            byte[] wav = new byte[44 + data.Length];
            Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
            BitConverter.GetBytes(36 + data.Length).CopyTo(wav, 4);
            Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(wav, 8);
            BitConverter.GetBytes(16).CopyTo(wav, 16);
            BitConverter.GetBytes((short)1).CopyTo(wav, 20);
            BitConverter.GetBytes((short)1).CopyTo(wav, 22);
            BitConverter.GetBytes(16000).CopyTo(wav, 24);
            BitConverter.GetBytes(32000).CopyTo(wav, 28);
            BitConverter.GetBytes((short)2).CopyTo(wav, 32);
            BitConverter.GetBytes((short)16).CopyTo(wav, 34);
            Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
            BitConverter.GetBytes(data.Length).CopyTo(wav, 40);
            data.CopyTo(wav, 44);
            return wav;
        }

        public void Dispose()
        {
            try { Stop(); } catch { }
        }
    }

    /// <summary>Keyboard/mouse injection into the focused application.</summary>
    internal static class Injector
    {
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, INPUT[] inputs, int size);

        private static void Send(params INPUT[] inputs)
        {
            if (inputs.Length == 0) return;
            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
            if (sent != inputs.Length) Log.Write("SendInput sent " + sent + "/" + inputs.Length + " (error " + Marshal.GetLastWin32Error() + ")");
        }

        private static INPUT Key(ushort vk, bool up)
        {
            INPUT input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.u.ki.wVk = vk;
            input.u.ki.dwFlags = up ? KEYEVENTF_KEYUP : 0;
            return input;
        }

        private static INPUT Unicode(char ch, bool up)
        {
            INPUT input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.u.ki.wScan = ch;
            input.u.ki.dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0);
            return input;
        }

        public static void ReleaseModifiers()
        {
            ushort[] keys = new ushort[] { 0x11, 0x12, 0x10, 0xA2, 0xA3, 0xA0, 0xA1, 0x5B, 0x5C };
            foreach (ushort key in keys) Send(Key(key, true));
            Thread.Sleep(15);
        }

        /// <summary>Type text as Unicode key events (no clipboard involved).</summary>
        public static void TypeText(string text)
        {
            ReleaseModifiers();
            List<INPUT> batch = new List<INPUT>();
            foreach (char ch in text)
            {
                if (ch == '\r') continue;
                batch.Add(Unicode(ch, false));
                batch.Add(Unicode(ch, true));
                if (batch.Count >= 200) { Send(batch.ToArray()); batch.Clear(); Thread.Sleep(5); }
            }
            if (batch.Count > 0) Send(batch.ToArray());
        }

        /// <summary>Paste text through the clipboard, restoring the previous clipboard afterwards.</summary>
        public static bool PasteText(string text, bool restore, int delayMs)
        {
            ReleaseModifiers();
            IDataObject backup = null;
            if (restore)
            {
                for (int i = 0; i < 3 && backup == null; i++)
                {
                    try { backup = Clipboard.GetDataObject(); } catch { Thread.Sleep(30); }
                }
            }

            bool copied = false;
            for (int i = 0; i < 4 && !copied; i++)
            {
                try
                {
                    Clipboard.SetText(text, TextDataFormat.UnicodeText);
                    copied = true;
                }
                catch
                {
                    Thread.Sleep(60);
                }
            }
            if (!copied) { TypeText(text); return false; }

            Thread.Sleep(40);
            Send(
                Key(0x11, false),
                Key(0x56, false),
                Key(0x56, true),
                Key(0x11, true));
            Thread.Sleep(Math.Max(80, delayMs));

            if (restore && backup != null)
            {
                for (int i = 0; i < 3; i++)
                {
                    try { Clipboard.SetDataObject(backup, true); break; }
                    catch { Thread.Sleep(60); }
                }
            }
            return true;
        }
    }

    /// <summary>HTTP client for the local Voice Bridge transcription service.</summary>
    internal static class SpeechClient
    {
        public static string Transcribe(Config config, byte[] wav)
        {
            string url = "http://127.0.0.1:" + config.Port + "/transcribe?language=" + Uri.EscapeDataString(config.Language);
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "audio/wav";
            request.Timeout = 60000;
            request.ReadWriteTimeout = 60000;
            request.Proxy = null;
            request.ContentLength = wav.Length;
            using (Stream stream = request.GetRequestStream())
            {
                stream.Write(wav, 0, wav.Length);
            }
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                string body = reader.ReadToEnd();
                Log.Write("transcribe response: " + body);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> json = serializer.DeserializeObject(body) as Dictionary<string, object>;
                if (json != null && json.ContainsKey("text")) return Convert.ToString(json["text"]);
                throw new InvalidOperationException("Speech service returned no text");
            }
        }
    }

    internal sealed class OverlayForm : Form
    {
        private readonly System.Windows.Forms.Timer timer;
        private readonly Font titleFont = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular);
        private readonly Font hintFont = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
        private string status = "正在聆听";
        private string hint = "松开结束";
        private Color accent = Color.FromArgb(96, 165, 250);
        private DateTime hideAt = DateTime.MaxValue;
        private float level;
        private bool shown;

        public Func<float> LevelSource;

        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(24, 26, 32);
            Opacity = 0.94;
            Width = 320;
            Height = 84;
            DoubleBuffered = true;
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 40;
            timer.Tick += OnTick;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (LevelSource != null)
            {
                float target = LevelSource();
                level = Math.Max(target, level * 0.82f);
            }
            if (DateTime.UtcNow >= hideAt && shown)
            {
                HideNow();
                return;
            }
            Invalidate();
        }

        public void ShowStatus(string title, string sub, Color color, int autoHideMs)
        {
            status = title;
            hint = sub;
            accent = color;
            hideAt = autoHideMs <= 0 ? DateTime.MaxValue : DateTime.UtcNow.AddMilliseconds(autoHideMs);
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Bottom - Height - 96;
            // Never activate: the transcript must be pasted into the window the user was typing in.
            if (!shown)
            {
                Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
                shown = true;
            }
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, Left, Top, Width, Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            timer.Start();
            Invalidate();
        }

        public void HideNow()
        {
            hideAt = DateTime.UtcNow;
            shown = false;
            Native.ShowWindow(Handle, Native.SW_HIDE);
            timer.Stop();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.FromArgb(24, 26, 32));

            int bars = 15;
            int barWidth = 4;
            int gap = 3;
            int barsWidth = bars * barWidth + (bars - 1) * gap;
            int barsLeft = Width - 22 - barsWidth;
            int baseline = Height / 2 + 4;

            float effective = level <= 0.001f ? 0.03f : Math.Min(1f, (float)(Math.Sqrt(level) * 2.4));
            for (int i = 0; i < bars; i++)
            {
                double wave = Math.Sin((i / (double)(bars - 1)) * Math.PI);
                int height = Math.Max(3, (int)(wave * effective * 30));
                int x = barsLeft + i * (barWidth + gap);
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(200, accent)))
                {
                    g.FillRectangle(brush, x, baseline - height, barWidth, height);
                }
            }

            using (SolidBrush micBrush = new SolidBrush(accent))
            {
                g.FillEllipse(micBrush, 20, 26, 12, 16);
                g.FillRectangle(micBrush, 20, 36, 12, 8);
                using (Pen pen = new Pen(accent, 2.2f))
                {
                    g.DrawArc(pen, 15, 30, 22, 20, 0, 180);
                    g.DrawLine(pen, 26, 50, 26, 56);
                    g.DrawLine(pen, 20, 56, 32, 56);
                }
            }

            using (SolidBrush textBrush = new SolidBrush(Color.FromArgb(240, 244, 250)))
            {
                g.DrawString(status, titleFont, textBrush, new PointF(44, 20));
            }
            using (SolidBrush hintBrush = new SolidBrush(Color.FromArgb(160, 170, 186)))
            {
                g.DrawString(hint, hintFont, hintBrush, new PointF(44, 46));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                titleFont.Dispose();
                hintFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class TrayApp : ApplicationContext
    {
        private readonly Config config;
        private readonly NotifyIcon tray;
        private readonly OverlayForm overlay;
        private readonly Control marshal;
        private readonly WaveRecorder recorder = new WaveRecorder();
        private readonly System.Windows.Forms.Timer maxTimer;
        private readonly Icon icon;
        private IntPtr hook = IntPtr.Zero;
        private Native.LowLevelKeyboardProc hookProc;
        private volatile bool pttDown;
        private string state = "idle"; // idle | recording | busy
        private bool enabled;
        private DateTime recordingStarted;
        private IntPtr targetWindow = IntPtr.Zero;
        private readonly ToolStripMenuItem toggleItem;
        private readonly ToolStripMenuItem stateItem;

        public TrayApp(Config config)
        {
            this.config = config;
            enabled = config.Enabled;
            Log.Write("starting: ptt=" + config.PttKey + " port=" + config.Port + " inject=" + config.InjectMode);

            icon = CreateIcon();
            tray = new NotifyIcon();
            tray.Icon = icon;
            tray.Text = "语音输入 · 右 Alt 按住说话";
            tray.Visible = true;

            ContextMenuStrip menu = new ContextMenuStrip();
            stateItem = new ToolStripMenuItem("按住 右 Alt 说话，松开输入");
            stateItem.Enabled = false;
            toggleItem = new ToolStripMenuItem("暂停热键");
            toggleItem.Click += delegate { SetEnabled(!enabled); };
            ToolStripMenuItem configItem = new ToolStripMenuItem("打开配置");
            configItem.Click += delegate { OpenPath(Path.Combine(config.Root, "config.json")); };
            ToolStripMenuItem logItem = new ToolStripMenuItem("打开日志");
            logItem.Click += delegate { OpenPath(Path.Combine(config.Root, "logs", "dictate.log")); };
            ToolStripMenuItem readmeItem = new ToolStripMenuItem("使用说明");
            readmeItem.Click += delegate { OpenPath(Path.Combine(config.Root, "README.md")); };
            ToolStripMenuItem quitItem = new ToolStripMenuItem("退出");
            quitItem.Click += delegate { ExitThread(); };
            menu.Items.Add(stateItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(toggleItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(configItem);
            menu.Items.Add(logItem);
            menu.Items.Add(readmeItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(quitItem);
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { SetEnabled(!enabled); };

            overlay = new OverlayForm();
            overlay.LevelSource = delegate { recorder.UpdateLevel(); return recorder.Peak; };
            overlay.CreateControl();
            marshal = new Control();
            IntPtr handle = marshal.Handle; // force handle creation for BeginInvoke marshalling

            maxTimer = new System.Windows.Forms.Timer();
            maxTimer.Interval = 250;
            maxTimer.Tick += delegate { EnforceMaxDuration(); };
            maxTimer.Start();

            hookProc = new Native.LowLevelKeyboardProc(HookCallback);
            hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, hookProc, Native.GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
            {
                Log.Write("hook install failed: " + Marshal.GetLastWin32Error());
                tray.ShowBalloonTip(4000, "语音输入", "全局热键注册失败，请查看日志。", ToolTipIcon.Error);
            }
            else
            {
                Log.Write("keyboard hook installed");
            }

            SetEnabled(enabled);
            tray.ShowBalloonTip(2500, "语音输入已就绪", "按住 右 Alt 说话，松开后自动输入到当前窗口。", ToolTipIcon.Info);
            ThreadPool.QueueUserWorkItem(delegate { ProbeServer(); });
        }

        private void ProbeServer()
        {
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + config.Port + "/health");
                request.Timeout = 4000;
                request.Proxy = null;
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    Log.Write("speech service reachable: " + (int)response.StatusCode);
                }
            }
            catch (Exception error)
            {
                Log.Write("speech service probe failed: " + error.Message);
                Post(delegate
                {
                    tray.ShowBalloonTip(5000, "识别服务未运行", "请运行 windows\\start.ps1 启动本地识别服务。", ToolTipIcon.Warning);
                });
            }
        }

        private void SetEnabled(bool value)
        {
            enabled = value;
            toggleItem.Text = value ? "暂停热键" : "恢复热键";
            tray.Text = value ? "语音输入 · 右 Alt 按住说话" : "语音输入 · 已暂停";
            stateItem.Text = value ? "按住 右 Alt 说话，松开输入" : "热键已暂停（双击托盘恢复）";
            Log.Write("hotkey " + (value ? "enabled" : "paused"));
        }

        private bool IsPttKey(uint vk)
        {
            string key = (config.PttKey ?? "RightAlt").Trim().ToLowerInvariant();
            if (key == "rightalt" || key == "ralt") return vk == 0xA5;
            if (key == "leftalt" || key == "lalt") return vk == 0xA4;
            if (key == "alt") return vk == 0xA5 || vk == 0xA4 || vk == 0x12;
            if (key == "rightctrl") return vk == 0xA3;
            if (key == "capslock") return vk == 0x14;
            if (key == "f8") return vk == 0x77;
            if (key == "f9") return vk == 0x78;
            if (key == "f10") return vk == 0x79;
            if (key.StartsWith("0x"))
            {
                int parsed;
                if (int.TryParse(key.Substring(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out parsed)) return vk == (uint)parsed;
            }
            return vk == 0xA5;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                Native.KBDLLHOOKSTRUCT data = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                if (IsPttKey(data.vkCode))
                {
                    int message = wParam.ToInt32();
                    Log.Write("ptt key vk=0x" + data.vkCode.ToString("X") + " msg=0x" + message.ToString("X"));
                    if (message == Native.WM_KEYDOWN || message == Native.WM_SYSKEYDOWN)
                    {
                        if (!pttDown && enabled)
                        {
                            pttDown = true;
                            BeginCapture();
                        }
                        return new IntPtr(1);
                    }
                    if (message == Native.WM_KEYUP || message == Native.WM_SYSKEYUP)
                    {
                        pttDown = false;
                        if (enabled) EndCapture();
                        return new IntPtr(1);
                    }
                }
            }
            return Native.CallNextHookEx(hook, nCode, wParam, lParam);
        }

        private void BeginCapture()
        {
            if (state != "idle") return;
            try
            {
                recorder.Start(config.MaxRecordSeconds + 2);
                recordingStarted = DateTime.UtcNow;
                targetWindow = Native.GetForegroundWindow();
                state = "recording";
                Beep(880, 40);
                overlay.ShowStatus("正在聆听", "松开右 Alt 结束", Color.FromArgb(96, 165, 250), 0);
                Log.Write("record start");
            }
            catch (Exception error)
            {
                state = "idle";
                Log.Write("record start failed: " + error.Message);
                tray.ShowBalloonTip(4000, "无法录音", error.Message, ToolTipIcon.Error);
            }
        }

        private void EnforceMaxDuration()
        {
            if (state != "recording") return;
            if ((DateTime.UtcNow - recordingStarted).TotalSeconds > config.MaxRecordSeconds)
            {
                Log.Write("max duration reached");
                EndCapture();
            }
        }

        private void EndCapture()
        {
            if (state != "recording") return;
            state = "busy";
            double seconds = (DateTime.UtcNow - recordingStarted).TotalSeconds;
            byte[] wav;
            try { wav = recorder.Stop(); }
            catch (Exception error)
            {
                state = "idle";
                Log.Write("record stop failed: " + error.Message);
                overlay.ShowStatus("录音失败", error.Message, Color.FromArgb(248, 113, 113), 2500);
                return;
            }
            Beep(660, 30);

            if (seconds < config.MinRecordSeconds || wav.Length <= 44)
            {
                state = "idle";
                overlay.ShowStatus("说话时间太短", "按住右 Alt 说完整一句话", Color.FromArgb(251, 191, 36), 1400);
                return;
            }

            overlay.ShowStatus("正在识别", "本地 SenseVoice 模型", Color.FromArgb(167, 139, 250), 0);
            Log.Write("record stop: " + seconds.ToString("F2") + "s, " + wav.Length + " bytes");
            ThreadPool.QueueUserWorkItem(delegate { Transcribe(wav, seconds); });
        }

        private void Transcribe(byte[] wav, double seconds)
        {
            string text = null;
            string error = null;
            try
            {
                text = SpeechClient.Transcribe(config, wav);
                Log.Write("transcribe ok in " + seconds.ToString("F2") + "s audio");
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Write("transcribe failed: " + ex);
            }
            Post(delegate { Finish(text, error); });
        }

        private void Finish(string text, string error)
        {
            state = "idle";
            if (error != null)
            {
                overlay.ShowStatus("识别服务不可用", "请运行 windows\\start.ps1", Color.FromArgb(248, 113, 113), 3500);
                tray.ShowBalloonTip(4000, "识别失败", error, ToolTipIcon.Error);
                return;
            }
            text = (text ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                overlay.ShowStatus("没有识别到语音", "请靠近麦克风重试", Color.FromArgb(251, 191, 36), 1600);
                return;
            }

            try
            {
                if (targetWindow != IntPtr.Zero && Native.GetForegroundWindow() != targetWindow)
                {
                    Native.SetForegroundWindow(targetWindow);
                    Thread.Sleep(60);
                }
                if (string.Equals(config.InjectMode, "type", StringComparison.OrdinalIgnoreCase))
                {
                    Injector.TypeText(text);
                }
                else
                {
                    Injector.PasteText(text, config.RestoreClipboard, config.PasteDelayMs);
                }
                Log.Write("injected " + text.Length + " chars");
                overlay.ShowStatus("已输入", text.Length > 18 ? text.Substring(0, 18) + "…" : text, Color.FromArgb(52, 211, 153), 900);
            }
            catch (Exception ex)
            {
                Log.Write("inject failed: " + ex);
                overlay.ShowStatus("输入失败", ex.Message, Color.FromArgb(248, 113, 113), 3000);
            }
        }

        private void Post(Action action)
        {
            try { marshal.BeginInvoke(action); }
            catch (Exception error) { Log.Write("marshal failed: " + error.Message); }
        }

        private static void Beep(int frequency, int duration)
        {
            try { Console.Beep(frequency, duration); } catch { }
        }

        private static void OpenPath(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception error) { Log.Write("open failed " + path + ": " + error.Message); }
        }

        private static Icon CreateIcon()
        {
            using (Bitmap bitmap = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (SolidBrush background = new SolidBrush(Color.FromArgb(47, 111, 237)))
                    {
                        g.FillEllipse(background, 0, 0, 31, 31);
                    }
                    using (SolidBrush white = new SolidBrush(Color.White))
                    {
                        g.FillEllipse(white, 12, 7, 8, 12);
                        g.FillRectangle(white, 12, 14, 8, 5);
                        using (Pen pen = new Pen(Color.White, 1.8f))
                        {
                            g.DrawArc(pen, 9, 12, 14, 12, 0, 180);
                            g.DrawLine(pen, 16, 26, 16, 29);
                            g.DrawLine(pen, 13, 29, 19, 29);
                        }
                    }
                }
                IntPtr handle = bitmap.GetHicon();
                try
                {
                    using (Icon temporary = Icon.FromHandle(handle))
                    {
                        return (Icon)temporary.Clone();
                    }
                }
                finally
                {
                    Native.DestroyIcon(handle);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook); } catch { }
                try { maxTimer.Dispose(); } catch { }
                try { recorder.Dispose(); } catch { }
                try { tray.Visible = false; tray.Dispose(); } catch { }
                try { overlay.Dispose(); } catch { }
                try { marshal.Dispose(); } catch { }
                try { icon.Dispose(); } catch { }
                Log.Write("exited");
            }
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Native.SetProcessDPIAware();
            string root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            root = Path.GetFullPath(Path.Combine(root, ".."));
            Log.Init(root);

            if (args.Length > 0 && args[0] == "--record")
            {
                RecordToFile(root, args);
                return;
            }
            if (args.Length > 0 && args[0] == "--inject")
            {
                string text = args.Length > 1 ? args[1] : "Voice Bridge injection test";
                Thread.Sleep(300);
                Injector.PasteText(text, false, 220);
                return;
            }
            if (args.Length > 0 && args[0] == "--selftest")
            {
                SelfTest(root);
                return;
            }
            if (args.Length > 0 && args[0] == "--hooktest")
            {
                HookTest();
                return;
            }
            if (args.Length > 1 && args[0] == "--dictate-file")
            {
                DictateFile(root, args[1]);
                return;
            }

            bool created;
            using (Mutex mutex = new Mutex(true, "Global\\VoiceBridgeDictate", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
                {
                    Log.Write("ui exception: " + e.Exception);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
                {
                    Log.Write("unhandled: " + e.ExceptionObject);
                };
                Config config = Config.Load(root);
                Application.Run(new TrayApp(config));
            }
        }

        /// <summary>Diagnostic mode: log every key the global hook sees, then exit.</summary>
        private static Native.LowLevelKeyboardProc hookTestProc;

        private static void HookTest()
        {
            hookTestProc = delegate(int code, IntPtr w, IntPtr l)
            {
                if (code >= 0)
                {
                    Native.KBDLLHOOKSTRUCT data = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(l, typeof(Native.KBDLLHOOKSTRUCT));
                    Log.Write("hooktest vk=0x" + data.vkCode.ToString("X") + " msg=0x" + w.ToInt32().ToString("X"));
                }
                return Native.CallNextHookEx(IntPtr.Zero, code, w, l);
            };
            IntPtr hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, hookTestProc, Native.GetModuleHandle(null), 0);
            Log.Write("hooktest install=" + hook + " error=" + Marshal.GetLastWin32Error());
            Form form = new Form();
            form.ShowInTaskbar = false;
            form.WindowState = FormWindowState.Minimized;
            form.Opacity = 0;
            form.Show();
            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
            timer.Interval = 8000;
            timer.Tick += delegate { Application.Exit(); };
            timer.Start();
            Application.Run();
            Native.UnhookWindowsHookEx(hook);
            GC.KeepAlive(hookTestProc);
            Log.Write("hooktest done");
        }

        /// <summary>Transcribe an existing WAV file and paste the transcript into the focused window.</summary>
        private static void DictateFile(string root, string file)
        {
            Config config = Config.Load(root);
            byte[] wav = File.ReadAllBytes(file);
            Console.WriteLine("transcribing " + file + " (" + wav.Length + " bytes)");
            Thread.Sleep(500);
            string text = SpeechClient.Transcribe(config, wav);
            Console.WriteLine("text: " + text);
            string trimmed = (text ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                Console.WriteLine("no speech recognized");
                return;
            }
            Injector.PasteText(trimmed, config.RestoreClipboard, config.PasteDelayMs);
            Console.WriteLine("injected " + trimmed.Length + " chars");
        }

        private static void RecordToFile(string root, string[] args)
        {
            double seconds = 5;
            string output = Path.Combine(root, "recording.wav");
            for (int i = 1; i < args.Length - 1; i++)
            {
                if (args[i] == "--seconds")
                {
                    double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out seconds);
                }
                if (args[i] == "--out") output = Path.GetFullPath(args[i + 1]);
            }
            Console.WriteLine("recording " + seconds + "s to " + output);
            WaveRecorder recorder = new WaveRecorder();
            recorder.Start(seconds + 2);
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(100);
                recorder.UpdateLevel();
                Console.Write("\rlevel " + (int)(Math.Sqrt(recorder.Peak) * 100) + "%   ");
            }
            byte[] wav = recorder.Stop();
            File.WriteAllBytes(output, wav);
            Console.WriteLine();
            Console.WriteLine("wrote " + wav.Length + " bytes");
        }

        private static void SelfTest(string root)
        {
            Console.WriteLine("root: " + root);
            Config config = Config.Load(root);
            Console.WriteLine("config: ptt=" + config.PttKey + " port=" + config.Port + " language=" + config.Language + " inject=" + config.InjectMode);
            Console.WriteLine("capture devices: " + WaveRecorder.DeviceCount());
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + config.Port + "/health");
                request.Timeout = 5000;
                request.Proxy = null;
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (StreamReader reader = new StreamReader(response.GetResponseStream()))
                {
                    Console.WriteLine("service: " + reader.ReadToEnd());
                }
            }
            catch (Exception error)
            {
                Console.WriteLine("service: unreachable (" + error.Message + ")");
            }
            Console.WriteLine("selftest done");
        }
    }
}
