// SPDX-License-Identifier: GPL-3.0-or-later
// Window, menus, controls, settings and the emulation thread.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("FelixEmu")]
[assembly: AssemblyDescription("Emulator for the Tobikomi board (Fix-It Felix Jr. MiSTer core)")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace FelixEmu
{
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("winmm.dll")] public static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] public static extern int timeEndPeriod(int ms);
        [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] public static extern int StretchDIBits(IntPtr dc, int dx, int dy, int dw, int dh,
            int sx, int sy, int sw, int sh, int[] bits, ref BitmapInfo info, int usage, int rop);
        [StructLayout(LayoutKind.Sequential)]
        public struct BitmapInfo
        {
            public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, Xppm, Yppm, Used, Important, Pad;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct PadState { public int Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
        [DllImport("xinput1_4.dll")] public static extern int XInputGetState(int user, out PadState s);
    }

    enum Act { P1Up, P1Down, P1Left, P1Right, P1Jump, P1Fix, P2Up, P2Down, P2Left, P2Right, P2Jump, P2Fix,
               Start1, Start2, CoinA, CoinB, ServiceCoin, Test, Count }

    sealed class Settings
    {
        public readonly Keys[] Map = {
            Keys.Up, Keys.Down, Keys.Left, Keys.Right, Keys.Z, Keys.X,
            Keys.R, Keys.F, Keys.D, Keys.G, Keys.A, Keys.S,
            Keys.D1, Keys.D2, Keys.D5, Keys.D6, Keys.D9, Keys.F2 };
        public int Dip1, Dip2, Dip3, Volume = 100;
        public bool Integer = true, Shared = true;
        public string Rom = "";
        readonly string path;

        public Settings(string file)
        {
            path = file;
            if (!File.Exists(path)) return;
            foreach (string line in File.ReadAllLines(path))
            {
                int eq = line.IndexOf('=');
                if (eq < 1 || line[0] == ';') continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                int n;
                bool num = int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
                Act a; Keys key;
                if (k == "Rom") Rom = v;
                else if (num && k == "Dip1") Dip1 = n & 0xFF;
                else if (num && k == "Dip2") Dip2 = n & 0xFF;
                else if (num && k == "Dip3") Dip3 = n & 0xFF;
                else if (num && k == "Volume") Volume = Math.Max(0, Math.Min(100, n));
                else if (num && k == "IntegerScale") Integer = n != 0;
                else if (num && k == "SharedControls") Shared = n != 0;
                else if (k.StartsWith("Key.") && Enum.TryParse(k.Substring(4), out a) && a >= 0 && a < Act.Count
                         && Enum.TryParse(v, true, out key)) Map[(int)a] = key;
            }
        }

        public void Save()
        {
            List<string> o = new List<string>();
            o.Add("; FelixEmu settings. Key names are .NET names: Up, Z, Space, ControlKey, ShiftKey, NumPad0. D1 is the 1 key.");
            o.Add("Rom=" + Rom);
            o.Add("Dip1=" + Dip1); o.Add("Dip2=" + Dip2); o.Add("Dip3=" + Dip3);
            o.Add("Volume=" + Volume);
            o.Add("IntegerScale=" + (Integer ? 1 : 0));
            o.Add("SharedControls=" + (Shared ? 1 : 0));
            for (int i = 0; i < Map.Length; i++) o.Add("Key." + (Act)i + "=" + Map[i]);
            File.WriteAllLines(path, o.ToArray());
        }
    }

    sealed class Screen240 : Control
    {
        public readonly int[] Pixels = new int[Board.Width * Board.Height];
        public bool Integer = true, HasPicture;
        Native.BitmapInfo info;

        public Screen240()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Black;
            info.Size = 40; info.Width = Board.Width; info.Height = -Board.Height; info.Planes = 1; info.Bits = 32;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int cw = ClientSize.Width, ch = ClientSize.Height;
            double s = Math.Min(cw / (double)Board.Width, ch / (double)Board.Height);
            if (Integer && s >= 1) s = Math.Floor(s);
            int w = Math.Max(1, (int)(Board.Width * s)), h = Math.Max(1, (int)(Board.Height * s)), x = (cw - w) / 2, y = (ch - h) / 2;
            if (!HasPicture)
            {
                e.Graphics.FillRectangle(Brushes.Black, ClientRectangle);
                TextRenderer.DrawText(e.Graphics, "Open felixjr.zip from the File menu,\nor drop it on this window.", Font,
                    ClientRectangle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            e.Graphics.FillRectangle(Brushes.Black, 0, 0, cw, y);
            e.Graphics.FillRectangle(Brushes.Black, 0, y + h, cw, ch - y - h);
            e.Graphics.FillRectangle(Brushes.Black, 0, y, x, h);
            e.Graphics.FillRectangle(Brushes.Black, x + w, y, cw - x - w, h);
            IntPtr dc = e.Graphics.GetHdc();
            Native.SetStretchBltMode(dc, 3);
            lock (Pixels)
                Native.StretchDIBits(dc, x, y, w, h, 0, 0, Board.Width, Board.Height, Pixels, ref info, 0, 0x00CC0020);
            e.Graphics.ReleaseHdc(dc);
        }
    }

    sealed class MainForm : Form
    {
        readonly string dir = AppDomain.CurrentDomain.BaseDirectory;
        readonly Settings cfg;
        readonly Screen240 screen = new Screen240();
        readonly MenuStrip menu = new MenuStrip();
        readonly bool[] down = new bool[(int)Act.Count];
        readonly object gate = new object();            // guards board
        Board board;
        Thread thread;
        volatile bool quit, paused, resetReq;
        int paintQueued;
        bool full, saveFailed;
        FormBorderStyle oldBorder; Rectangle oldBounds; FormWindowState oldState;

        string NvPath { get { return Path.Combine(dir, "felixjr.nv"); } }

        public MainForm(string romArg)
        {
            cfg = new Settings(Path.Combine(dir, "FelixEmu.ini"));
            Text = "FelixEmu";
            BackColor = Color.Black;
            KeyPreview = true;
            AllowDrop = true;
            screen.Dock = DockStyle.Fill;
            screen.Integer = cfg.Integer;
            Controls.Add(screen);
            Controls.Add(menu);
            MainMenuStrip = menu;
            BuildMenu();
            StartPosition = FormStartPosition.CenterScreen;
            int room = Screen.PrimaryScreen.WorkingArea.Height - 100;
            SetScale(Math.Max(1, room / Board.Height));

            DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] f = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (f != null && f.Length > 0) OpenRom(f[0], true);
            };
            Deactivate += delegate { ReleaseKeys(); };
            Shown += delegate { FindRom(romArg); };
            FormClosing += delegate { Shutdown(); };
        }

        void FindRom(string arg)
        {
            if (arg != null) { OpenRom(arg, true); return; }
            string own = Path.Combine(dir, "felixjr.zip");
            if (File.Exists(own)) OpenRom(own, true);
            else if (cfg.Rom != "" && File.Exists(cfg.Rom)) OpenRom(cfg.Rom, true);
        }

        void OpenRom(string path, bool report)
        {
            RomSet r;
            try { r = RomSet.Load(path); }
            catch (Exception e)
            {
                if (report) MessageBox.Show(this, path + "\n\n" + e.Message, "Cannot open ROM", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            StopThread();
            SaveNv();
            Board b = new Board(r);
            try
            {
                if (File.Exists(NvPath))
                {
                    byte[] d = File.ReadAllBytes(NvPath);
                    if (d.Length == b.NvRam.Length) Buffer.BlockCopy(d, 0, b.NvRam, 0, d.Length);
                }
            }
            catch (IOException) { }
            lock (gate) board = b;
            cfg.Rom = Path.GetFullPath(path);
            screen.HasPicture = true;
            SetPaused(false);
            quit = false;
            thread = new Thread(Emulate);
            thread.IsBackground = true;
            thread.Priority = ThreadPriority.AboveNormal;
            thread.Start();
        }

        void StopThread()
        {
            quit = true;
            if (thread != null) thread.Join();
            thread = null;
        }

        void SaveNv()
        {
            byte[] d;
            lock (gate)
            {
                if (board == null || !board.NvDirty) return;
                d = (byte[])board.NvRam.Clone();
                board.NvDirty = false;
            }
            try
            {
                string tmp = NvPath + ".tmp";
                File.WriteAllBytes(tmp, d);
                if (File.Exists(NvPath)) File.Replace(tmp, NvPath, null); else File.Move(tmp, NvPath);
            }
            catch (Exception) { saveFailed = true; }
        }

        void Shutdown()
        {
            StopThread();
            SaveNv();
            try { cfg.Save(); } catch (Exception) { saveFailed = true; }
            if (saveFailed)
                MessageBox.Show(this, "High scores or settings could not be saved in\n" + dir +
                    "\n\nMove FelixEmu to a folder you can write to.", "FelixEmu", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // ---- emulation thread ----------------------------------------------------------------------

        void Emulate()
        {
            Resampler rs = new Resampler();
            List<float> pcm = new List<float>(4096);
            Stopwatch sw = Stopwatch.StartNew();
            double next = 0, period = 1000.0 / Board.FrameRate;
            int[] padWait = new int[2];
            int nvTimer = 0;
            Native.timeBeginPeriod(1);
            try
            {
                using (WaveOut audio = new WaveOut())
                    while (!quit)
                    {
                        lock (gate)
                        {
                            if (resetReq) { resetReq = false; board.Reset(); }
                            ReadInputs(board.Input, padWait);
                            board.RunFrame();
                            rs.Run(board.Sound, pcm, audio.Speed);
                            lock (screen.Pixels) Buffer.BlockCopy(board.Frame, 0, screen.Pixels, 0, board.Frame.Length * 4);
                        }
                        audio.Play(pcm, cfg.Volume / 100f);
                        pcm.Clear();
                        if (Interlocked.Exchange(ref paintQueued, 1) == 0)
                            BeginInvoke((MethodInvoker)delegate { Interlocked.Exchange(ref paintQueued, 0); screen.Refresh(); });
                        if (++nvTimer >= 300) { nvTimer = 0; SaveNv(); }

                        next += period;
                        if (sw.Elapsed.TotalMilliseconds - next > 100) next = sw.Elapsed.TotalMilliseconds;
                        while (true)
                        {
                            double left = next - sw.Elapsed.TotalMilliseconds;
                            if (left <= 0) break;
                            if (left > 2) Thread.Sleep(1); else Thread.SpinWait(50);
                        }
                    }
            }
            catch (InvalidOperationException) { if (!quit) throw; }     // window went away
            finally { Native.timeEndPeriod(1); }
        }

        bool K(Act a) { return down[(int)a]; }

        void ReadInputs(byte[] port, int[] padWait)
        {
            int p1 = Stick(Act.P1Up), p2 = Stick(Act.P2Up), sys = 0;
            for (int i = 0; i < 2; i++)
            {
                Native.PadState s;
                if (padWait[i] > 0) { padWait[i]--; continue; }
                try { if (Native.XInputGetState(i, out s) != 0) { padWait[i] = 120; continue; } }
                catch (DllNotFoundException) { padWait[i] = int.MaxValue; continue; }
                int b = s.Buttons, v = 0;
                if ((b & 8) != 0) v |= 1;
                if ((b & 4) != 0) v |= 2;
                if ((b & 2) != 0) v |= 4;
                if ((b & 1) != 0) v |= 8;
                if (v == 0 && Math.Max(Math.Abs((int)s.LX), Math.Abs((int)s.LY)) > 14000)   // 4-way: strongest direction
                    v = Math.Abs((int)s.LX) > Math.Abs((int)s.LY) ? (s.LX > 0 ? 1 : 2) : (s.LY > 0 ? 8 : 4);
                if ((b & 0x1000) != 0) v |= 0x10;               // A
                if ((b & 0x6000) != 0) v |= 0x20;               // B or X
                if ((b & 0x20) != 0) sys |= 1 << i;             // Back: coin
                if ((b & 0x10) != 0) sys |= 4 << i;             // Start
                if (i == 0) p1 |= v; else p2 |= v;
            }
            if (K(Act.CoinA)) sys |= 1;
            if (K(Act.CoinB)) sys |= 2;
            if (K(Act.Start1)) sys |= 4;
            if (K(Act.Start2)) sys |= 8;
            if (K(Act.ServiceCoin)) sys |= 0x10;
            if (K(Act.Test)) sys |= 0x20;
            port[0] = (byte)p1;
            port[1] = (byte)(cfg.Shared ? p1 | p2 : p2);
            port[2] = (byte)sys;
            port[3] = (byte)cfg.Dip1;
            port[4] = (byte)cfg.Dip2;
            port[6] = (byte)cfg.Dip3;
            port[7] = (byte)(paused ? 1 : 0);
        }

        int Stick(Act up)
        {
            return (K(up + 3) ? 1 : 0) | (K(up + 2) ? 2 : 0) | (K(up + 1) ? 4 : 0) | (K(up) ? 8 : 0) | (K(up + 4) ? 0x10 : 0) | (K(up + 5) ? 0x20 : 0);
        }

        // ---- keyboard ------------------------------------------------------------------------------

        void ReleaseKeys() { Array.Clear(down, 0, down.Length); }

        bool SetKey(Keys k, bool on)
        {
            bool hit = false;
            for (int i = 0; i < cfg.Map.Length; i++) if (cfg.Map[i] == k) { down[i] = on; hit = true; }
            return hit;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            const int WM_KEYDOWN = 0x100;
            bool repeat = ((long)msg.LParam & 0x40000000) != 0;
            if (key == (Keys.Alt | Keys.Enter) || key == Keys.F11) { if (!repeat) ToggleFull(); return true; }
            if (key == Keys.Escape && full) { ToggleFull(); return true; }
            if (msg.Msg == WM_KEYDOWN && (key & Keys.Alt) == 0)
            {
                if (SetKey(key & Keys.KeyCode, true)) return true;
                if (!repeat && key == Keys.P) { SetPaused(!paused); return true; }
                if (!repeat && key == Keys.F3) { resetReq = true; return true; }
            }
            return base.ProcessCmdKey(ref msg, key);
        }

        protected override void OnKeyUp(KeyEventArgs e) { SetKey(e.KeyCode, false); base.OnKeyUp(e); }

        // ---- window and menus ----------------------------------------------------------------------

        void SetScale(int n)
        {
            if (full) ToggleFull();
            WindowState = FormWindowState.Normal;
            ClientSize = new Size(Board.Width * n, Board.Height * n + menu.Height);
        }

        void ToggleFull()
        {
            if (!full)
            {
                oldBorder = FormBorderStyle; oldState = WindowState; WindowState = FormWindowState.Normal; oldBounds = Bounds;
                menu.Visible = false;
                FormBorderStyle = FormBorderStyle.None;
                Bounds = Screen.FromControl(this).Bounds;
                Cursor.Hide();
            }
            else
            {
                FormBorderStyle = oldBorder; Bounds = oldBounds; WindowState = oldState;
                menu.Visible = true;
                Cursor.Show();
            }
            full = !full;
        }

        void SetPaused(bool on) { paused = on; Text = on ? "FelixEmu - paused" : "Fix-It Felix Jr. - FelixEmu"; }

        static ToolStripMenuItem Item(string text, string keys, EventHandler click)
        {
            ToolStripMenuItem m = new ToolStripMenuItem(text, null, click);
            m.ShortcutKeyDisplayString = keys;
            return m;
        }

        // A submenu whose entries each store one value and show a tick on the current one
        static ToolStripMenuItem Choice(string text, string[] names, Func<int> get, Action<int> set)
        {
            ToolStripMenuItem m = new ToolStripMenuItem(text);
            for (int i = 0; i < names.Length; i++)
            {
                int v = i;
                m.DropDownItems.Add(new ToolStripMenuItem(names[i], null, delegate { set(v); }));
            }
            m.DropDownOpening += delegate
            {
                for (int i = 0; i < m.DropDownItems.Count; i++) ((ToolStripMenuItem)m.DropDownItems[i]).Checked = get() == i;
            };
            return m;
        }

        ToolStripMenuItem Dip(string text, int bank, int shift, int bits, params string[] names)
        {
            int mask = (1 << bits) - 1;
            Func<int> get = delegate { return (bank == 1 ? cfg.Dip1 : bank == 2 ? cfg.Dip2 : cfg.Dip3) >> shift & mask; };
            return Choice(text, names, get, delegate(int v)
            {
                if (bank == 1) cfg.Dip1 = (cfg.Dip1 & ~(mask << shift)) | v << shift;
                else if (bank == 2) cfg.Dip2 = (cfg.Dip2 & ~(mask << shift)) | v << shift;
                else cfg.Dip3 = (cfg.Dip3 & ~(mask << shift)) | v << shift;
            });
        }

        void BuildMenu()
        {
            ToolStripMenuItem file = new ToolStripMenuItem("&File"), dips = new ToolStripMenuItem("&DIP switches"),
                view = new ToolStripMenuItem("&View"), opts = new ToolStripMenuItem("&Options"), help = new ToolStripMenuItem("&Help");
            file.DropDownItems.Add(Item("&Open ROM...", "", delegate
            {
                using (OpenFileDialog d = new OpenFileDialog())
                {
                    d.Filter = "ROM set (*.zip)|*.zip";
                    if (d.ShowDialog(this) == DialogResult.OK) OpenRom(d.FileName, true);
                }
            }));
            file.DropDownItems.Add(Item("&Pause", "P", delegate { SetPaused(!paused); }));
            file.DropDownItems.Add(Item("&Reset", "F3", delegate { resetReq = true; }));
            file.DropDownItems.Add(new ToolStripSeparator());
            file.DropDownItems.Add(Item("E&xit", "Alt+F4", delegate { Close(); }));

            string[] coin = { "1 coin 1 credit (original)", "2 coins 1 credit", "3 coins 1 credit", "4 coins 1 credit", "1 coin 2 credits",
                              "1 coin 3 credits", "1 coin 4 credits", "1 coin 5 credits", "1 coin 6 credits", "Free play" };
            string[] coinB = new string[9];
            Array.Copy(coin, coinB, 9);
            dips.DropDownItems.Add(Dip("Lives", 1, 0, 2, "3 (original)", "2", "4", "5"));
            dips.DropDownItems.Add(Dip("Bonus life", 1, 2, 2, "Every 5,000 (original)", "Every 10,000", "Every 20,000", "None"));
            dips.DropDownItems.Add(Dip("Difficulty", 1, 4, 2, "Normal (original)", "Easy", "Hard", "Hardest"));
            dips.DropDownItems.Add(Dip("Demo sounds", 1, 6, 1, "On", "Off"));
            dips.DropDownItems.Add(Dip("Cabinet", 1, 7, 1, "Upright", "Cocktail (flips for player 2)"));
            dips.DropDownItems.Add(Dip("Coin A", 2, 0, 4, coin));
            dips.DropDownItems.Add(Dip("Coin B", 2, 4, 4, coinB));
            dips.DropDownItems.Add(Dip("Invulnerability", 3, 0, 1, "Off", "On"));

            for (int i = 1; i <= 4; i++) { int n = i; view.DropDownItems.Add(Item(n + "x", "", delegate { SetScale(n); })); }
            view.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem whole = Item("Whole pixels only", "", null);
            whole.Checked = cfg.Integer;
            whole.Click += delegate { cfg.Integer = screen.Integer = whole.Checked = !whole.Checked; screen.Invalidate(); };
            view.DropDownItems.Add(whole);
            view.DropDownItems.Add(Item("&Full screen", "F11", delegate { ToggleFull(); }));

            string[] vol = { "Mute", "25%", "50%", "75%", "100%" };
            opts.DropDownItems.Add(Choice("Volume", vol, delegate { return cfg.Volume / 25; }, delegate(int v) { cfg.Volume = v * 25; }));
            ToolStripMenuItem shared = Item("Player 2 can use player 1's controls", "", null);
            shared.Checked = cfg.Shared;
            shared.Click += delegate { cfg.Shared = shared.Checked = !shared.Checked; };
            opts.DropDownItems.Add(shared);

            help.DropDownItems.Add(Item("&Controls", "", delegate { ShowControls(); }));
            menu.Items.AddRange(new ToolStripItem[] { file, dips, view, opts, help });
        }

        void ShowControls()
        {
            string t = "";
            for (int i = 0; i < cfg.Map.Length; i++) t += (Act)i + ":  " + cfg.Map[i].ToString().Replace("D1", "1").Replace("D2", "2")
                .Replace("D5", "5").Replace("D6", "6").Replace("D9", "9") + "\n";
            MessageBox.Show(this, t + "\nPause: P    Reset: F3    Full screen: F11 or Alt+Enter\n\n" +
                "Xbox pad: D-pad or stick, A jump, B or X fix, Back coin, Start start.\n\n" +
                "To change keys, close FelixEmu and edit FelixEmu.ini.", "Controls");
        }
    }

    static class Program
    {
        // FelixEmu.exe --headless rom.zip frames outdir [frame,frame,...] [frame:port=hex,...]
        // Runs without a window and writes PNG pictures and sound.wav, for testing.
        static int Headless(string[] a)
        {
            Board b = new Board(RomSet.Load(a[1]));
            int frames = int.Parse(a[2]);
            Directory.CreateDirectory(a[3]);
            HashSet<int> shots = new HashSet<int>();
            if (a.Length > 4) foreach (string s in a[4].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) shots.Add(int.Parse(s));
            List<int[]> ev = new List<int[]>();
            if (a.Length > 5)
                foreach (string s in a[5].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] p = s.Split(':', '=');
                    ev.Add(new[] { int.Parse(p[0]), int.Parse(p[1]), Convert.ToInt32(p[2], 16) });
                }
            Resampler rs = new Resampler();
            List<float> pcm = new List<float>();
            Stopwatch sw = Stopwatch.StartNew();
            for (int f = 0; f < frames; f++)
            {
                foreach (int[] e in ev) if (e[0] == f) b.Input[e[1]] = (byte)e[2];
                b.RunFrame();
                rs.Run(b.Sound, pcm, 1);
                if (!shots.Contains(f)) continue;
                using (Bitmap bmp = new Bitmap(Board.Width, Board.Height, PixelFormat.Format32bppRgb))
                {
                    BitmapData d = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, bmp.PixelFormat);
                    Marshal.Copy(b.Frame, 0, d.Scan0, b.Frame.Length);
                    bmp.UnlockBits(d);
                    bmp.Save(Path.Combine(a[3], "f" + f.ToString("D6") + ".png"), ImageFormat.Png);
                }
            }
            double ms = sw.Elapsed.TotalMilliseconds;
            using (BinaryWriter w = new BinaryWriter(File.Create(Path.Combine(a[3], "sound.wav"))))
            {
                w.Write(0x46464952); w.Write(36 + pcm.Count * 2); w.Write(0x45564157); w.Write(0x20746D66); w.Write(16);
                w.Write((short)1); w.Write((short)1); w.Write(Resampler.OutRate); w.Write(Resampler.OutRate * 2); w.Write((short)2); w.Write((short)16);
                w.Write(0x61746164); w.Write(pcm.Count * 2);
                foreach (float v in pcm) w.Write(Resampler.ToPcm(v, 1));
            }
            File.WriteAllText(Path.Combine(a[3], "log.txt"), frames + " frames in " + (int)ms + " ms, " + (ms / frames).ToString("F2") +
                " ms per frame; pc " + b.PC.ToString("X4") + "\r\n");
            return 0;
        }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length >= 4 && args[0] == "--headless") return Headless(args);
            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
            return 0;
        }
    }
}
