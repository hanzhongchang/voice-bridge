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
        public int Threads = 2;
        public string ServerLanguage = "auto";
        public bool Warm = true;
        public long MaxBodyBytes = 16777216L;
        public string Model = "";
        public string Tokens = "";
        public string Vad = "";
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
                    config.Threads = (int)Num(server, "threads", 2);
                    config.ServerLanguage = Str(server, "language", "auto");
                    config.Warm = Bool(server, "warm", true);
                    config.MaxBodyBytes = (long)Num(server, "maxBodyBytes", 16777216);
                    config.Model = Str(server, "model", "");
                    config.Tokens = Str(server, "tokens", "");
                    config.Vad = Str(server, "vad", "");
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

        /** Absolute path for a configured model file, relative to the project root when not absolute. */
        public string ResolvePath(string value, string fallback)
        {
            string target = String.IsNullOrEmpty(value) ? fallback : value;
            try { return Path.GetFullPath(Path.IsPathRooted(target) ? target : Path.Combine(Root, target)); }
            catch { return target; }
        }

        public string ModelPath { get { return ResolvePath(Model, Path.Combine("models", "sensevoice-onnx", "model.int8.onnx")); } }
        public string TokensPath { get { return ResolvePath(Tokens, Path.Combine("models", "sensevoice-onnx", "tokens.txt")); } }
        public string VadPath { get { return ResolvePath(Vad, Path.Combine("models", "silero", "silero_vad.onnx")); } }

        /** Rewrite config.json from the current values, keeping the documented schema. */
        public void Save()
        {
            Dictionary<string, object> server = new Dictionary<string, object>();
            server["port"] = Port;
            server["threads"] = Threads;
            server["language"] = ServerLanguage;
            server["warm"] = Warm;
            server["maxBodyBytes"] = MaxBodyBytes;
            if (!String.IsNullOrEmpty(Model)) server["model"] = Model;
            if (!String.IsNullOrEmpty(Tokens)) server["tokens"] = Tokens;
            if (!String.IsNullOrEmpty(Vad)) server["vad"] = Vad;

            Dictionary<string, object> hotkey = new Dictionary<string, object>();
            hotkey["enabled"] = Enabled;
            hotkey["pttKey"] = PttKey;
            hotkey["language"] = Language;
            hotkey["minRecordSeconds"] = MinRecordSeconds;
            hotkey["maxRecordSeconds"] = MaxRecordSeconds;
            hotkey["beep"] = Beep;
            hotkey["overlay"] = Overlay;

            Dictionary<string, object> inject = new Dictionary<string, object>();
            inject["mode"] = InjectMode;
            inject["restoreClipboard"] = RestoreClipboard;
            inject["pasteDelayMs"] = PasteDelayMs;

            Dictionary<string, object> document = new Dictionary<string, object>();
            document["server"] = server;
            document["hotkey"] = hotkey;
            document["inject"] = inject;

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            string json = serializer.Serialize(document) + Environment.NewLine;
            File.WriteAllText(Path.Combine(Root, "config.json"), json, new UTF8Encoding(false));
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
        public static string Transcribe(Config config, byte[] wav, string source)
        {
            string url = "http://127.0.0.1:" + config.Port + "/transcribe?language=" + Uri.EscapeDataString(config.Language);
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "audio/wav";
            request.Headers["X-Voice-Bridge-Source"] = source;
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

    /// <summary>Restarts the transcription service only; the hotkey host keeps running.</summary>
    internal static class ServiceControl
    {
        public static bool Restart(Config config, int timeoutSeconds)
        {
            string script = Path.Combine(config.Root, "windows", "restart-service.ps1");
            if (!File.Exists(script)) throw new InvalidOperationException("restart-service.ps1 is missing: " + script);
            ProcessStartInfo info = new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"");
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.WorkingDirectory = config.Root;
            using (Process process = Process.Start(info))
            {
                if (process == null) throw new InvalidOperationException("powershell.exe could not be started");
                if (!process.WaitForExit(timeoutSeconds * 1000)) throw new InvalidOperationException("重启服务超时");
            }
            DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < deadline)
            {
                if (Healthy(config.Port)) return true;
                Thread.Sleep(300);
            }
            return false;
        }

        public static bool Healthy(int port)
        {
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/health");
                request.Timeout = 2000;
                request.Proxy = null;
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    return (int)response.StatusCode == 200;
                }
            }
            catch { return false; }
        }
    }

    /// <summary>Edits config.json through a small window; hotkey settings apply immediately.</summary>
    internal sealed class SettingsForm : Form
    {
        private static readonly string[] Languages = new string[] { "auto", "zh", "en", "ja", "ko", "yue" };
        private static readonly string[] Keys = new string[] { "RightAlt", "LeftAlt", "Alt", "RightCtrl", "CapsLock", "F8", "F9", "F10" };
        private static readonly string[] Modes = new string[] { "paste", "type" };

        private readonly Config config;
        private readonly Action onChange;
        private readonly NumericUpDown portBox;
        private readonly NumericUpDown threadBox;
        private readonly ComboBox serverLangBox;
        private readonly CheckBox warmBox;
        private readonly ComboBox keyBox;
        private readonly ComboBox langBox;
        private readonly NumericUpDown minBox;
        private readonly NumericUpDown maxBox;
        private readonly CheckBox beepBox;
        private readonly CheckBox overlayBox;
        private readonly ComboBox modeBox;
        private readonly CheckBox restoreBox;
        private readonly NumericUpDown delayBox;
        private readonly TextBox pathBox;
        private readonly Button saveButton;
        private readonly Button closeButton;
        private readonly Label statusLabel;

        public SettingsForm(Config config, Action onChange)
        {
            this.config = config;
            this.onChange = onChange;

            Text = "Voice Bridge 设置";
            ClientSize = new Size(548, 556);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9f);

            GroupBox serverGroup = MakeGroup("识别服务", 12, 10, 524, 96);
            serverGroup.Controls.Add(MakeLabel("端口", 12, 26));
            portBox = MakeNumber(config.Port, 1024, 65535, 0, 80, 22, 80);
            serverGroup.Controls.Add(portBox);
            serverGroup.Controls.Add(MakeLabel("线程", 192, 26));
            threadBox = MakeNumber(config.Threads, 1, 32, 0, 242, 22, 60);
            serverGroup.Controls.Add(threadBox);
            serverGroup.Controls.Add(MakeLabel("默认语言", 322, 26));
            serverLangBox = MakeCombo(Languages, config.ServerLanguage, 390, 22, 118);
            serverGroup.Controls.Add(serverLangBox);
            warmBox = MakeCheck("启动时加载模型（首句更快）", 12, 56, 250);
            warmBox.Checked = config.Warm;
            serverGroup.Controls.Add(warmBox);
            Button modelsButton = MakeButton("模型目录…", 412, 52, 100, 26);
            modelsButton.Click += delegate { OpenModelsFolder(); };
            serverGroup.Controls.Add(modelsButton);

            GroupBox hotkeyGroup = MakeGroup("全局热键", 12, 116, 524, 150);
            hotkeyGroup.Controls.Add(MakeLabel("按住说话键", 12, 28));
            keyBox = MakeCombo(Keys, config.PttKey, 96, 24, 120);
            hotkeyGroup.Controls.Add(keyBox);
            hotkeyGroup.Controls.Add(MakeLabel("识别语言", 234, 28));
            langBox = MakeCombo(Languages, config.Language, 306, 24, 110);
            hotkeyGroup.Controls.Add(langBox);
            hotkeyGroup.Controls.Add(MakeLabel("最短录音", 12, 64));
            minBox = MakeNumber((decimal)config.MinRecordSeconds, 0.1m, 10m, 2, 92, 60, 70);
            minBox.Increment = 0.05m;
            hotkeyGroup.Controls.Add(minBox);
            hotkeyGroup.Controls.Add(MakeLabel("秒", 168, 64));
            hotkeyGroup.Controls.Add(MakeLabel("最长录音", 210, 64));
            maxBox = MakeNumber((decimal)config.MaxRecordSeconds, 1m, 300m, 0, 290, 60, 70);
            hotkeyGroup.Controls.Add(maxBox);
            hotkeyGroup.Controls.Add(MakeLabel("秒", 366, 64));
            beepBox = MakeCheck("开始/结束提示音", 12, 100, 140);
            beepBox.Checked = config.Beep;
            hotkeyGroup.Controls.Add(beepBox);
            overlayBox = MakeCheck("底部悬浮提示条", 170, 100, 150);
            overlayBox.Checked = config.Overlay;
            hotkeyGroup.Controls.Add(overlayBox);
            Label hint = MakeLabel("支持 RightAlt / LeftAlt / Alt / RightCtrl / CapsLock / F8-F10", 12, 126);
            hint.ForeColor = Color.FromArgb(120, 120, 120);
            hotkeyGroup.Controls.Add(hint);

            GroupBox injectGroup = MakeGroup("文字输入", 12, 276, 524, 92);
            injectGroup.Controls.Add(MakeLabel("方式", 12, 28));
            modeBox = MakeCombo(Modes, config.InjectMode, 72, 24, 120);
            injectGroup.Controls.Add(modeBox);
            injectGroup.Controls.Add(MakeLabel("paste=剪贴板粘贴，type=逐字输入", 210, 28));
            restoreBox = MakeCheck("粘贴后恢复原剪贴板", 12, 60, 190);
            restoreBox.Checked = config.RestoreClipboard;
            injectGroup.Controls.Add(restoreBox);
            injectGroup.Controls.Add(MakeLabel("粘贴等待", 240, 60));
            delayBox = MakeNumber(config.PasteDelayMs, 0, 3000, 0, 320, 56, 76);
            delayBox.Increment = 20m;
            injectGroup.Controls.Add(delayBox);
            injectGroup.Controls.Add(MakeLabel("ms", 404, 60));

            GroupBox modelGroup = MakeGroup("模型文件（仓库自带，只读）", 12, 378, 524, 120);
            pathBox = new TextBox();
            pathBox.Bounds = new Rectangle(12, 22, 500, 58);
            pathBox.Multiline = true;
            pathBox.ReadOnly = true;
            pathBox.ScrollBars = ScrollBars.Vertical;
            pathBox.Font = new Font("Consolas", 8.25f);
            pathBox.Text = "speech: " + config.ModelPath + Environment.NewLine
                + "tokens: " + config.TokensPath + Environment.NewLine
                + "vad:    " + config.VadPath;
            modelGroup.Controls.Add(pathBox);
            Button chooseModels = MakeButton("打开模型目录", 12, 86, 120, 26);
            chooseModels.Click += delegate { OpenModelsFolder(); };
            modelGroup.Controls.Add(chooseModels);
            Label modelsHint = MakeLabel("如需更换，直接编辑 config.json 的 model / tokens / vad。", 144, 92);
            modelsHint.ForeColor = Color.FromArgb(120, 120, 120);
            modelGroup.Controls.Add(modelsHint);

            saveButton = MakeButton("保存并应用", 286, 510, 120, 34);
            saveButton.Click += delegate { SaveAndApply(); };
            closeButton = MakeButton("关闭", 418, 510, 118, 34);
            closeButton.Click += delegate { Close(); };
            statusLabel = MakeLabel("", 12, 518);
            statusLabel.ForeColor = Color.FromArgb(90, 110, 140);
            statusLabel.Width = 260;
            statusLabel.AutoSize = false;

            Controls.Add(serverGroup);
            Controls.Add(hotkeyGroup);
            Controls.Add(injectGroup);
            Controls.Add(modelGroup);
            Controls.Add(saveButton);
            Controls.Add(closeButton);
            Controls.Add(statusLabel);
        }

        private void OpenModelsFolder()
        {
            string directory = Path.GetDirectoryName(config.ModelPath);
            try
            {
                if (!String.IsNullOrEmpty(directory) && Directory.Exists(directory))
                    Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
                else
                    MessageBox.Show("模型目录不存在：" + directory, "模型", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception error) { MessageBox.Show("无法打开模型目录：" + error.Message, "模型", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void SaveAndApply()
        {
            if (minBox.Value >= maxBox.Value)
            {
                MessageBox.Show("最短录音时长必须小于最长录音时长。", "设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            int oldPort = config.Port;
            int oldThreads = config.Threads;
            string oldLanguage = config.ServerLanguage;
            bool oldWarm = config.Warm;

            config.Port = (int)portBox.Value;
            config.Threads = (int)threadBox.Value;
            config.ServerLanguage = Convert.ToString(serverLangBox.SelectedItem);
            config.Warm = warmBox.Checked;
            config.PttKey = Convert.ToString(keyBox.SelectedItem);
            config.Language = Convert.ToString(langBox.SelectedItem);
            config.MinRecordSeconds = (double)minBox.Value;
            config.MaxRecordSeconds = (double)maxBox.Value;
            config.Beep = beepBox.Checked;
            config.Overlay = overlayBox.Checked;
            config.InjectMode = Convert.ToString(modeBox.SelectedItem);
            config.RestoreClipboard = restoreBox.Checked;
            config.PasteDelayMs = (int)delayBox.Value;

            try { config.Save(); }
            catch (Exception error)
            {
                MessageBox.Show("写入 config.json 失败：" + error.Message, "设置", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            Log.Write("settings saved: port=" + config.Port + " key=" + config.PttKey + " lang=" + config.Language + " mode=" + config.InjectMode);
            if (onChange != null) onChange();
            statusLabel.Text = "已保存 · 热键设置立即生效";

            bool serverChanged = oldPort != config.Port || oldThreads != config.Threads
                || !String.Equals(oldLanguage, config.ServerLanguage, StringComparison.OrdinalIgnoreCase) || oldWarm != config.Warm;
            if (!serverChanged) return;
            if (MessageBox.Show("识别服务设置已修改，需要重启服务才能生效。现在重启吗？", "应用设置",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                RestartService();
            }
            else
            {
                statusLabel.Text = "已保存 · 服务设置将在下次启动时生效";
            }
        }

        private void RestartService()
        {
            saveButton.Enabled = false;
            closeButton.Enabled = false;
            statusLabel.Text = "正在重启识别服务…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string message;
                try
                {
                    bool ready = ServiceControl.Restart(config, 60);
                    message = ready ? "识别服务已重启（端口 " + config.Port + "）"
                        : "识别服务未在 60 秒内就绪，请看 logs\\server.err.log";
                }
                catch (Exception error) { message = "重启失败：" + error.Message; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        saveButton.Enabled = true;
                        closeButton.Enabled = true;
                        statusLabel.Text = message;
                        Log.Write("service restart: " + message);
                    });
                }
                catch { }
            });
        }

        private static GroupBox MakeGroup(string title, int x, int y, int width, int height)
        {
            GroupBox group = new GroupBox();
            group.Text = title;
            group.Bounds = new Rectangle(x, y, width, height);
            return group;
        }

        private static Label MakeLabel(string text, int x, int y)
        {
            Label label = new Label();
            label.Text = text;
            label.AutoSize = true;
            label.Location = new Point(x, y);
            return label;
        }

        private static CheckBox MakeCheck(string text, int x, int y, int width)
        {
            CheckBox box = new CheckBox();
            box.Text = text;
            box.Bounds = new Rectangle(x, y, width, 22);
            return box;
        }

        private static Button MakeButton(string text, int x, int y, int width, int height)
        {
            Button button = new Button();
            button.Text = text;
            button.Bounds = new Rectangle(x, y, width, height);
            return button;
        }

        private static NumericUpDown MakeNumber(decimal value, decimal minimum, decimal maximum, int decimals, int x, int y, int width)
        {
            NumericUpDown box = new NumericUpDown();
            box.Bounds = new Rectangle(x, y, width, 24);
            box.DecimalPlaces = decimals;
            box.Minimum = minimum;
            box.Maximum = maximum;
            box.Value = Math.Min(Math.Max(value, minimum), maximum);
            return box;
        }

        private static ComboBox MakeCombo(string[] items, string selected, int x, int y, int width)
        {
            ComboBox box = new ComboBox();
            box.Bounds = new Rectangle(x, y, width, 24);
            box.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (string item in items) box.Items.Add(item);
            int index = Array.IndexOf(items, selected);
            if (index >= 0) box.SelectedIndex = index;
            else
            {
                if (!String.IsNullOrEmpty(selected)) box.Items.Add(selected);
                box.SelectedIndex = box.Items.Count - 1;
            }
            return box;
        }
    }

    /// <summary>Reads logs/transcripts.jsonl written by the local service.</summary>
    internal sealed class TranscriptForm : Form
    {
        private readonly Config config;
        private readonly ListView list;
        private readonly Label countLabel;
        private readonly System.Windows.Forms.Timer refreshTimer;

        public TranscriptForm(Config config)
        {
            this.config = config;

            Text = "识别记录 — Voice Bridge";
            ClientSize = new Size(780, 460);
            MinimumSize = new Size(620, 320);
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9f);

            Button refreshButton = MakeButton("刷新", 8, 8, 76, 28);
            refreshButton.Click += delegate { Reload(); };
            Button copyButton = MakeButton("复制选中", 92, 8, 92, 28);
            copyButton.Click += delegate { CopySelected(); };
            Button openButton = MakeButton("打开文件", 192, 8, 92, 28);
            openButton.Click += delegate { OpenLogFile(); };
            Button clearButton = MakeButton("清空记录", 292, 8, 92, 28);
            clearButton.Click += delegate { ClearLog(); };
            countLabel = new Label();
            countLabel.Bounds = new Rectangle(400, 14, 372, 20);
            countLabel.TextAlign = ContentAlignment.MiddleRight;
            countLabel.ForeColor = Color.FromArgb(100, 110, 125);

            list = new ListView();
            list.Bounds = new Rectangle(8, 44, 764, 408);
            list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.GridLines = true;
            list.MultiSelect = true;
            list.HideSelection = false;
            list.Columns.Add("时间", 132, HorizontalAlignment.Left);
            list.Columns.Add("来源", 66, HorizontalAlignment.Left);
            list.Columns.Add("音频", 66, HorizontalAlignment.Right);
            list.Columns.Add("推理", 66, HorizontalAlignment.Right);
            list.Columns.Add("识别结果", 420, HorizontalAlignment.Left);
            list.DoubleClick += delegate { CopySelected(); };

            Controls.Add(refreshButton);
            Controls.Add(copyButton);
            Controls.Add(openButton);
            Controls.Add(clearButton);
            Controls.Add(countLabel);
            Controls.Add(list);

            refreshTimer = new System.Windows.Forms.Timer();
            refreshTimer.Interval = 10000;
            refreshTimer.Tick += delegate
            {
                if (Visible && !list.Focused) Reload();
            };
            refreshTimer.Start();

            Reload();
        }

        private string LogPath { get { return Path.Combine(config.Root, "logs", "transcripts.jsonl"); } }

        /// <summary>Rows currently displayed; used by the --uicheck smoke test.</summary>
        public int RowCount { get { return list.Items.Count; } }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            refreshTimer.Stop();
            base.OnFormClosed(e);
        }

        private void Reload()
        {
            list.BeginUpdate();
            list.Items.Clear();
            int total = 0;
            int shown = 0;
            try
            {
                string file = LogPath;
                if (File.Exists(file))
                {
                    string[] lines = File.ReadAllLines(file, Encoding.UTF8);
                    total = lines.Length;
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    for (int i = lines.Length - 1; i >= 0 && shown < 500; i--)
                    {
                        string line = lines[i].Trim();
                        if (line.Length == 0) continue;
                        Dictionary<string, object> record = null;
                        try { record = serializer.DeserializeObject(line) as Dictionary<string, object>; }
                        catch { continue; }
                        if (record == null) continue;
                        string text = Str(record, "text");
                        string error = Str(record, "error");
                        double audio = Num(record, "audioSeconds");
                        double inference = Num(record, "inferenceSeconds");
                        ListViewItem item = new ListViewItem(FormatTime(Str(record, "ts")));
                        item.SubItems.Add(Str(record, "source"));
                        item.SubItems.Add(audio > 0 ? audio.ToString("F2") + " s" : "-");
                        item.SubItems.Add(inference > 0 ? inference.ToString("F2") + " s" : "-");
                        item.SubItems.Add(error.Length > 0 ? "[错误] " + error : (text.Length == 0 ? "(空)" : text));
                        item.Tag = text.Length > 0 ? text : error;
                        if (error.Length > 0) item.ForeColor = Color.FromArgb(190, 60, 60);
                        list.Items.Add(item);
                        shown++;
                    }
                }
            }
            catch (Exception error)
            {
                Log.Write("transcript view failed: " + error.Message);
            }
            list.EndUpdate();
            countLabel.Text = "共 " + total + " 条记录 · 显示最近 " + shown + " 条";
        }

        private void CopySelected()
        {
            List<string> texts = new List<string>();
            foreach (ListViewItem item in list.SelectedItems)
            {
                string value = Convert.ToString(item.Tag);
                if (!String.IsNullOrEmpty(value)) texts.Add(value);
            }
            if (texts.Count == 0) return;
            CopyText(String.Join(Environment.NewLine, texts.ToArray()));
        }

        private static void CopyText(string text)
        {
            for (int i = 0; i < 4; i++)
            {
                try { Clipboard.SetText(text, TextDataFormat.UnicodeText); return; }
                catch { Thread.Sleep(60); }
            }
        }

        private void OpenLogFile()
        {
            try
            {
                if (!File.Exists(LogPath))
                {
                    MessageBox.Show("还没有识别记录。", "识别记录", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Process.Start(new ProcessStartInfo(LogPath) { UseShellExecute = true });
            }
            catch (Exception error) { MessageBox.Show("无法打开日志：" + error.Message, "识别记录", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void ClearLog()
        {
            if (MessageBox.Show("清空全部识别记录？此操作不可恢复。", "清空记录",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try
            {
                if (File.Exists(LogPath)) File.Delete(LogPath);
                if (File.Exists(LogPath + ".1")) File.Delete(LogPath + ".1");
                Log.Write("transcripts cleared");
            }
            catch (Exception error) { MessageBox.Show("清空失败：" + error.Message, "识别记录", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            Reload();
        }

        private static string FormatTime(string value)
        {
            DateTime parsed;
            if (DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out parsed))
                return parsed.ToLocalTime().ToString("MM-dd HH:mm:ss");
            return value;
        }

        private static string Str(Dictionary<string, object> record, string key)
        {
            object value;
            if (record != null && record.TryGetValue(key, out value) && value != null) return Convert.ToString(value);
            return "";
        }

        private static double Num(Dictionary<string, object> record, string key)
        {
            object value;
            if (record != null && record.TryGetValue(key, out value) && value != null)
            {
                double parsed;
                if (double.TryParse(Convert.ToString(value), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed)) return parsed;
            }
            return 0;
        }

        private static Button MakeButton(string text, int x, int y, int width, int height)
        {
            Button button = new Button();
            button.Text = text;
            button.Bounds = new Rectangle(x, y, width, height);
            return button;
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
            ToolStripMenuItem settingsItem = new ToolStripMenuItem("设置…");
            settingsItem.Click += delegate { OpenSettings(); };
            ToolStripMenuItem recordsItem = new ToolStripMenuItem("识别记录…");
            recordsItem.Click += delegate { OpenTranscripts(); };
            ToolStripMenuItem configItem = new ToolStripMenuItem("打开配置文件");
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
            menu.Items.Add(settingsItem);
            menu.Items.Add(recordsItem);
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
            tray.ShowBalloonTip(2500, "语音输入已就绪", "按住 " + KeyLabel(config.PttKey) + " 说话，松开后自动输入到当前窗口。", ToolTipIcon.Info);
            ThreadPool.QueueUserWorkItem(delegate { ProbeServer(); });
        }

        private void OpenSettings()
        {
            using (SettingsForm form = new SettingsForm(config, RefreshTrayText))
            {
                form.ShowDialog();
            }
            RefreshTrayText();
        }

        private void OpenTranscripts()
        {
            using (TranscriptForm form = new TranscriptForm(config))
            {
                form.ShowDialog();
            }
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
            RefreshTrayText();
            Log.Write("hotkey " + (value ? "enabled" : "paused"));
        }

        private void RefreshTrayText()
        {
            string label = KeyLabel(config.PttKey);
            tray.Text = enabled ? "语音输入 · " + label + " 按住说话" : "语音输入 · 已暂停";
            stateItem.Text = enabled ? "按住 " + label + " 说话，松开输入" : "热键已暂停（双击托盘恢复）";
        }

        private static string KeyLabel(string key)
        {
            string value = String.IsNullOrEmpty(key) ? "RightAlt" : key.Trim();
            string lower = value.ToLowerInvariant();
            if (lower == "rightalt" || lower == "ralt") return "右 Alt";
            if (lower == "leftalt" || lower == "lalt") return "左 Alt";
            if (lower == "alt") return "Alt";
            if (lower == "rightctrl") return "右 Ctrl";
            if (lower == "capslock") return "CapsLock";
            if (lower.Length == 2 && lower[0] == 'f') return lower.ToUpperInvariant();
            return value.ToUpperInvariant();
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
                text = SpeechClient.Transcribe(config, wav, "hotkey");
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
            if (args.Length > 0 && args[0] == "--uicheck")
            {
                UiCheck(root);
                return;
            }
            if (args.Length > 1 && args[0] == "--shot")
            {
                CaptureWindows(root, args[1]);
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
            string text = SpeechClient.Transcribe(config, wav, "file");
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

        /// <summary>Show each window briefly and save a PNG of it; used for documentation.</summary>
        private static void CaptureWindows(string root, string outDir)
        {
            try
            {
                Directory.CreateDirectory(outDir);
                Config config = Config.Load(root);
                Capture(new SettingsForm(config, null), Path.Combine(outDir, "settings.png"));
                Capture(new TranscriptForm(config), Path.Combine(outDir, "records.png"));
                Log.Write("shot: wrote png files to " + outDir);
            }
            catch (Exception error)
            {
                Log.Write("shot failed: " + error);
            }
        }

        private static void Capture(Form form, string file)
        {
            try
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(80, 80);
                form.TopMost = true;
                form.Show();
                Application.DoEvents();
                Thread.Sleep(500);
                Application.DoEvents();
                // Render the window itself instead of copying screen pixels, so overlapping
                // windows and desktop repaints never leak into the documentation image.
                Rectangle bounds = new Rectangle(0, 0, form.Width, form.Height);
                using (Bitmap bitmap = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bitmap, bounds);
                    bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
                Log.Write("shot: captured " + form.Text + " -> " + file);
            }
            finally
            {
                try { form.Close(); } catch { }
                form.Dispose();
            }
        }

        /// <summary>Smoke test: build both windows and round-trip a copy of config.json.</summary>
        private static void UiCheck(string root)
        {
            try
            {
                Config config = Config.Load(root);
                using (SettingsForm settings = new SettingsForm(config, null))
                {
                    settings.CreateControl();
                    Log.Write("uicheck: settings window " + settings.Width + "x" + settings.Height);
                }
                using (TranscriptForm records = new TranscriptForm(config))
                {
                    records.CreateControl();
                    Log.Write("uicheck: transcript window " + records.Width + "x" + records.Height + ", rows=" + records.RowCount);
                }

                string temp = Path.Combine(Path.GetTempPath(), "voice-bridge-uicheck-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temp);
                File.Copy(Path.Combine(root, "config.json"), Path.Combine(temp, "config.json"), true);
                Config copy = Config.Load(temp);
                copy.Port = 18000;
                copy.PttKey = "F9";
                copy.MinRecordSeconds = 0.5;
                copy.Save();
                Config reloaded = Config.Load(temp);
                bool roundTrip = reloaded.Port == 18000 && reloaded.PttKey == "F9"
                    && Math.Abs(reloaded.MinRecordSeconds - 0.5) < 0.001;
                Log.Write("uicheck: config round trip " + (roundTrip ? "ok" : "FAILED")
                    + " (port=" + reloaded.Port + " key=" + reloaded.PttKey + " min=" + reloaded.MinRecordSeconds.ToString("F2") + ")");
                Directory.Delete(temp, true);
                Log.Write("uicheck: done");
            }
            catch (Exception error)
            {
                Log.Write("uicheck failed: " + error);
            }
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
