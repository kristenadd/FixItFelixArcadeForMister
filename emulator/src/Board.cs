// SPDX-License-Identifier: GPL-3.0-or-later
// The Tobikomi board: memory map, video, sprites, X1-010 PCM sound and inputs.
// Behaviour follows core/cores/felix/hdl and the board model in game/tools/tobikomi.h.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace FelixEmu
{
    public sealed class RomSet
    {
        public byte[] Main, Tiles, Sprites, Samples, Pal;

        static byte[] Region(Dictionary<string, byte[]> files, int chip, params string[] names)
        {
            byte[] all = new byte[chip * names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                byte[] d;
                if (!files.TryGetValue(names[i], out d))
                    throw new InvalidDataException("This is not a felixjr.zip ROM set: " + names[i] + " is missing.");
                if (d.Length != chip)
                    throw new InvalidDataException(names[i] + " is " + d.Length + " bytes, expected " + chip + ".");
                Buffer.BlockCopy(d, 0, all, i * chip, chip);
            }
            return all;
        }

        public static RomSet Load(string path)
        {
            Dictionary<string, byte[]> files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    if (!e.Name.StartsWith("fj-", StringComparison.OrdinalIgnoreCase) || e.Length > 0x80000) continue;
                    using (Stream s = e.Open())
                    using (MemoryStream m = new MemoryStream())
                    {
                        s.CopyTo(m);
                        files[e.Name] = m.ToArray();
                    }
                }
            RomSet r = new RomSet();
            r.Main = Region(files, 0x8000, "fj-p1.1d", "fj-p2.1e", "fj-p3.1f", "fj-p4.1g");
            r.Tiles = Region(files, 0x8000, "fj-t1.5h", "fj-t2.5j");
            r.Sprites = Region(files, 0x8000, "fj-s1.7a", "fj-s2.7b", "fj-s3.7c", "fj-s4.7d",
                                              "fj-s5.7e", "fj-s6.7f", "fj-s7.7g", "fj-s8.7h");
            r.Samples = Region(files, 0x80000, "fj-v1.3a", "fj-v2.3b", "fj-v3.3c", "fj-v4.3d");
            r.Pal = Region(files, 0x400, "fj-pl.6b", "fj-ph.6c");
            return r;
        }
    }

    public sealed class Board : Z80
    {
        public const int Width = 240, Height = 320;
        public const int Clock = 48000000, CpuDiv = 6, LineClk = 3073, Lines = 262;
        public const int SoundClk = 1536, SoundRate = Clock / SoundClk;     // 31250 Hz
        public const double FrameRate = (double)Clock / (LineClk * Lines);  // 59.62 Hz
        const int VBlankLine = 240, DmaLine = 238, DmaClk = 356 * 7, LateEnd = 258;
        const int CellBudget = 48;

        readonly RomSet rom;
        readonly int[] colours = new int[1024];
        readonly byte[] ram = new byte[0x1000], obj = new byte[0x400], objCopy = new byte[0x280];
        readonly byte[][] fg = { new byte[0x1000], new byte[0x1000] }, bg = { new byte[0x1000], new byte[0x1000] };
        public readonly byte[] NvRam = new byte[0x400];
        public volatile bool NvDirty;

        // Set by the front end. Ports 0-2: IN0 IN1 IN2, 3 4 6: DIP banks, 7: pause
        public readonly byte[] Input = new byte[8];

        // Finished picture, 0xRRGGBB, rows of 240
        public readonly int[] Frame = new int[Width * Height];
        public int FrameCount;
        public readonly List<float> Sound = new List<float>(2048);

        int bank, sndBank, scrollX, scrollY, video, videoReq;
        int fgShow, fgReq, fgCpu, bgShow, bgReq, bgCpu;
        bool fgBoth, bgBoth, intEnable, intPending, commitPending, commitMode, copied;
        int line, clk, sndClk;

        readonly byte[] x1 = new byte[0x100];
        readonly int[] x1Pos = new int[16];

        readonly int[] colPal = new int[Height];
        readonly bool[] colBehind = new bool[Height];

        public Board(RomSet r)
        {
            rom = r;
            for (int i = 0; i < 1024; i++)
            {
                int w = r.Pal[i] | r.Pal[0x400 + i] << 8;
                colours[i] = Expand(w >> 10) << 16 | Expand(w >> 5) << 8 | Expand(w);
            }
            for (int i = 0; i < NvRam.Length; i++) NvRam[i] = 0xFF;
            Reset();
        }

        static int Expand(int c) { c &= 31; return c << 3 | c >> 2; }

        public void Reset()
        {
            ResetCpu();
            Array.Clear(ram, 0, ram.Length);
            Array.Clear(obj, 0, obj.Length);
            Array.Clear(objCopy, 0, objCopy.Length);
            for (int i = 0; i < 2; i++) { Array.Clear(fg[i], 0, 0x1000); Array.Clear(bg[i], 0, 0x1000); }
            Array.Clear(x1, 0, x1.Length);
            Array.Clear(x1Pos, 0, x1Pos.Length);
            bank = 2;
            sndBank = scrollX = scrollY = 0;
            video = videoReq = 0x0E;
            fgShow = fgReq = fgCpu = bgShow = bgReq = bgCpu = 0;
            fgBoth = bgBoth = intEnable = intPending = commitPending = commitMode = copied = false;
            line = clk = sndClk = 0;
        }

        protected override int Rd(int a)
        {
            if (a < 0x8000) return rom.Main[a];
            if (a < 0xC000) return rom.Main[bank * 0x4000 + (a & 0x3FFF)];
            if (a < 0xD000) return ram[a & 0xFFF];
            if (a < 0xE000) return bg[bgCpu][a & 0xFFF];
            if (a < 0xF000) return fg[fgCpu][a & 0xFFF];
            if (a < 0xF400) return obj[a & 0x3FF];
            if (a < 0xF800) return NvRam[a & 0x3FF];
            if (a < 0xF808)
            {
                if (a == 0xF805) return 0;
                if (a != 0xF802) return Input[a & 7];
                return (Input[2] & 0x3F) | (line >= VBlankLine ? 0x80 : 0) | (commitPending ? 0x40 : 0);
            }
            if (a >= 0xF900 && a < 0xFA00) return x1[a & 0xFF];
            return 0xFF;
        }

        protected override void Wr(int a, int v)
        {
            byte b = (byte)v;
            if (a < 0xC000) return;
            if (a < 0xD000) { ram[a & 0xFFF] = b; return; }
            if (a < 0xE000)
            {
                if (bgBoth || bgCpu == 0) bg[0][a & 0xFFF] = b;
                if (bgBoth || bgCpu == 1) bg[1][a & 0xFFF] = b;
                return;
            }
            if (a < 0xF000)
            {
                if (fgBoth || fgCpu == 0) fg[0][a & 0xFFF] = b;
                if (fgBoth || fgCpu == 1) fg[1][a & 0xFFF] = b;
                return;
            }
            if (a < 0xF400) { obj[a & 0x3FF] = b; return; }
            if (a < 0xF800)
            {
                if (NvRam[a & 0x3FF] != b) { NvRam[a & 0x3FF] = b; NvDirty = true; }
                return;
            }
            if (a >= 0xF900 && a < 0xFA00) { SoundWrite(a & 0xFF, b); return; }
            switch (a)
            {
                case 0xF810: scrollY = (scrollY & 0x100) | b; break;
                case 0xF811: scrollY = (scrollY & 0xFF) | (b & 1) << 8; break;
                case 0xF812: scrollX = b; break;
                case 0xF813:
                    videoReq = b;
                    video = (video & 1) | (b & 0x0E);       // flip waits for vblank, the layer enables do not
                    commitMode = (b & 0x10) != 0;
                    break;
                case 0xF814:
                    intEnable = (b & 1) != 0;
                    if (!intEnable) intPending = false;
                    break;
                case 0xF816:
                    commitPending = true;
                    if (copied && line >= DmaLine && line < LateEnd) SpriteCopy();
                    break;
                case 0xF817:
                    fgReq = b & 1; fgCpu = b >> 1 & 1; fgBoth = (b & 4) != 0;
                    bgReq = b >> 3 & 1; bgCpu = b >> 4 & 1; bgBoth = (b & 0x20) != 0;
                    break;
                case 0xF818: bank = b & 7; break;
                case 0xF819: sndBank = b & 1; break;
            }
        }

        void SpriteCopy()
        {
            if (!commitMode || commitPending) Buffer.BlockCopy(obj, 0, objCopy, 0, objCopy.Length);
            commitPending = false;
        }

        // ---- sound -------------------------------------------------------------------------------

        void SoundWrite(int a, byte v)
        {
            if (a < 0x80 && (a & 7) == 0 && (x1[a] & 1) == 0 && (v & 1) != 0) x1Pos[a >> 3] = 0;
            x1[a] = v;
        }

        void SoundTick()
        {
            int sum = 0;
            for (int ch = 0; ch < 0x80; ch += 8)
            {
                int ctrl = x1[ch];
                if ((ctrl & 3) != 1) continue;              // off, or wavetable mode, which the game never uses
                int pos = x1Pos[ch >> 3], addr = x1[ch + 4] * 0x1000 + (pos >> 4);
                if (addr >= (0x100 - x1[ch + 5]) * 0x1000) { x1[ch] = (byte)(ctrl & 0xFE); continue; }
                sum += (sbyte)rom.Samples[(sndBank << 20) + (addr & 0xFFFFF)] * (x1[ch + 1] >> 4);
                x1Pos[ch >> 3] = pos + (x1[ch + 2] >> (ctrl >> 7));
            }
            Sound.Add(sum / 1920f);                         // one voice at full level is about 1.0
        }

        // ---- video -------------------------------------------------------------------------------

        // The monitor is on its side, so one raster line is one column of the upright picture
        void DrawColumn(int raster)
        {
            bool flip = (video & 1) != 0, bgOn = (video & 2) != 0, fgOn = (video & 4) != 0, objOn = (video & 8) != 0;
            int x = flip ? raster : Width - 1 - raster;
            for (int y = 0; y < Height; y++) colPal[y] = 0;
            if (objOn) DrawSprites(x);

            byte[] bm = bg[bgShow], fm = fg[fgShow], tiles = rom.Tiles;
            int bx = (x + scrollX) & 255;
            for (int y = 0; y < Height; y++)
            {
                int pal = 0, bgPen = 0;
                if (bgOn)
                {
                    int by = (y + scrollY) & 511, m = (by >> 3) * 64 + (bx >> 3) * 2;
                    int e = bm[m] | bm[m + 1] << 8;
                    int t = tiles[(e & 0x7FF) * 32 + (bx & 7) * 4 + (by >> 1 & 3)];
                    bgPen = (by & 1) != 0 ? t >> 4 : t & 15;
                    pal = (e >> 11) * 16 + bgPen;
                }
                if (colPal[y] != 0 && !(colBehind[y] && bgPen != 0)) pal = colPal[y];
                if (fgOn)
                {
                    int m = (y >> 3) * 64 + (x >> 3) * 2;
                    int e = fm[m] | fm[m + 1] << 8;
                    int t = tiles[(e & 0x7FF) * 32 + (x & 7) * 4 + (y >> 1 & 3)];
                    int pen = (y & 1) != 0 ? t >> 4 : t & 15;
                    if (pen != 0) pal = (e >> 11) * 16 + pen;
                }
                int sx = Width - 1 - raster, sy = flip ? Height - 1 - y : y;
                Frame[sy * Width + sx] = colours[pal];
            }
        }

        // Lower numbered sprites win. A line has time for 48 cells; the first sprite that does not fit ends the list.
        void DrawSprites(int x)
        {
            int cost = 0;
            for (int n = 0; n < 128; n++)
            {
                int o = n * 4, attr = objCopy[o + 3], size = objCopy[0x200 + n];
                int w = Math.Min(size & 3, 2), h = Math.Min(size >> 2 & 3, 2);
                int sx = objCopy[o] | (size & 0x10) << 4, sy = objCopy[o + 1] | (attr & 4) << 6;
                int col = (x - sx) & 511, height = 16 << h;
                if (col >= 16 << w || !(sy < Height || sy > 512 - height)) continue;
                if (cost + (1 << h) > CellBudget) return;
                cost += 1 << h;
                int code = (objCopy[o + 2] | (attr & 3) << 8 | (size & 0x20) << 5) + ((col >> 4) << h);
                int pal = 512 + (attr >> 3) * 16;
                bool behind = (size & 0x40) != 0;
                for (int i = 0; i < height; i++)
                {
                    int y = (sy + i) & 511;
                    if (y >= Height || colPal[y] != 0) continue;
                    int t = rom.Sprites[((code + (i >> 4)) & 2047) * 128 + (col & 15) * 8 + (i >> 1 & 7)];
                    int pen = (i & 1) != 0 ? t >> 4 : t & 15;
                    if (pen == 0) continue;
                    colPal[y] = pal + pen;
                    colBehind[y] = behind;
                }
                if (cost == CellBudget) return;
            }
        }

        // ---- timing ------------------------------------------------------------------------------

        void RunTo(int end)
        {
            while (clk < end)
            {
                int t = intPending ? Interrupt() : 0;
                if (t == 0) t = Step();
                clk += t * CpuDiv;
                sndClk += t * CpuDiv;
                while (sndClk >= SoundClk) { sndClk -= SoundClk; SoundTick(); }
            }
        }

        // Run one video frame. The picture is in Frame and the samples are appended to Sound.
        public void RunFrame()
        {
            copied = false;
            for (line = 0; line < Lines; line++)
            {
                if (line == VBlankLine)
                {
                    fgShow = fgReq;
                    bgShow = bgReq;
                    video = (video & ~1) | (videoReq & 1);
                    if (intEnable) intPending = true;
                }
                if (line < VBlankLine) DrawColumn(line);
                if (line == DmaLine)
                {
                    RunTo(DmaClk);
                    copied = true;
                    SpriteCopy();
                }
                RunTo(LineClk);
                clk -= LineClk;
            }
            line = 0;
            FrameCount++;
        }
    }
}
