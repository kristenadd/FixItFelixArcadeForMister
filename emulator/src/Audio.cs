// SPDX-License-Identifier: GPL-3.0-or-later
// Resampler from the sound chip's 31250 Hz to 48 kHz, and a waveOut player.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace FelixEmu
{
    // Windowed-sinc low pass at 8 kHz, the cutoff of the board's own output filter
    public sealed class Resampler
    {
        public const int OutRate = 48000;
        const int Taps = 48, Phases = 256;
        const double Cutoff = 8000.0;
        static readonly float[] table = MakeTable();
        readonly List<float> hist = new List<float>(4096);
        double pos;

        static float[] MakeTable()
        {
            float[] t = new float[(Phases + 1) * Taps];
            double fc = 2 * Cutoff / Board.SoundRate;
            for (int p = 0; p <= Phases; p++)
            {
                double sum = 0;
                double[] c = new double[Taps];
                for (int i = 0; i < Taps; i++)
                {
                    double x = i - (Taps / 2 - 1) - (double)p / Phases;
                    double s = Math.Abs(x) < 1e-9 ? fc : Math.Sin(Math.PI * fc * x) / (Math.PI * x);
                    double u = x / (Taps / 2.0);
                    double w = Math.Abs(u) >= 1 ? 0 : 0.42 + 0.5 * Math.Cos(Math.PI * u) + 0.08 * Math.Cos(2 * Math.PI * u);
                    c[i] = s * w;
                    sum += c[i];
                }
                for (int i = 0; i < Taps; i++) t[p * Taps + i] = (float)(c[i] / sum);
            }
            return t;
        }

        public Resampler() { hist.AddRange(new float[Taps]); }

        // speed is near 1; the player nudges it to keep its queue length steady
        public void Run(List<float> input, List<float> output, double speed)
        {
            hist.AddRange(input);
            input.Clear();
            double step = Board.SoundRate / (double)OutRate * speed;
            while ((int)pos + Taps <= hist.Count)
            {
                int i0 = (int)pos, k = (int)((pos - i0) * Phases + 0.5) * Taps;
                float a = 0;
                for (int i = 0; i < Taps; i++) a += hist[i0 + i] * table[k + i];
                output.Add(a);
                pos += step;
            }
            int drop = Math.Min((int)pos, hist.Count);
            hist.RemoveRange(0, drop);
            pos -= drop;
        }

        public static short ToPcm(float v, float volume)
        {
            v *= volume * 0.45f;
            // Leave normal levels alone and round off the peaks when many voices play at once
            float m = Math.Abs(v);
            if (m > 0.7f) v = Math.Sign(v) * (0.7f + 0.3f * (float)Math.Tanh((m - 0.7f) / 0.3f));
            return (short)(v * 32767);
        }
    }

    public sealed class WaveOut : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct WaveFormat { public short Tag, Channels; public int Rate, BytesPerSec; public short Align, Bits, Extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct WaveHdr
        {
            public IntPtr Data; public int Length, Recorded; public IntPtr User; public int Flags, Loops; public IntPtr Next, Reserved;
        }
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int dev, ref WaveFormat f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);

        const int Buffers = 16, MaxSamples = 2048, Done = 1, Target = Resampler.OutRate * 60 / 1000;
        static readonly int HdrSize = Marshal.SizeOf(typeof(WaveHdr));
        static readonly int FlagsAt = (int)Marshal.OffsetOf(typeof(WaveHdr), "Flags");
        static readonly int LengthAt = (int)Marshal.OffsetOf(typeof(WaveHdr), "Length");
        IntPtr dev;
        readonly IntPtr[] hdr = new IntPtr[Buffers], data = new IntPtr[Buffers];
        readonly int[] count = new int[Buffers];
        int next, retry;

        public bool IsOpen { get { return dev != IntPtr.Zero; } }

        void Open()
        {
            WaveFormat f = new WaveFormat();
            f.Tag = 1; f.Channels = 1; f.Rate = Resampler.OutRate; f.Bits = 16; f.Align = 2; f.BytesPerSec = f.Rate * 2;
            if (waveOutOpen(out dev, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0) != 0) { dev = IntPtr.Zero; return; }
            for (int i = 0; i < Buffers; i++)
            {
                data[i] = Marshal.AllocHGlobal(MaxSamples * 2);
                hdr[i] = Marshal.AllocHGlobal(HdrSize);
                WaveHdr h = new WaveHdr();
                h.Data = data[i]; h.Length = MaxSamples * 2;
                Marshal.StructureToPtr(h, hdr[i], false);
                waveOutPrepareHeader(dev, hdr[i], HdrSize);
                count[i] = 0;
            }
            next = 0;
            Write(new short[Target]);
        }

        bool Free(int i) { return count[i] == 0 || (Marshal.ReadInt32(hdr[i], FlagsAt) & Done) != 0; }

        public int Queued
        {
            get { int n = 0; for (int i = 0; i < Buffers; i++) if (!Free(i)) n += count[i]; return n; }
        }

        // Resampling ratio that steers the queue back to its target length
        public double Speed
        {
            get
            {
                if (!IsOpen) return 1;
                double e = (Queued - Target) / (double)Target;
                return 1 + 0.005 * Math.Max(-1, Math.Min(1, e));
            }
        }

        void Write(short[] s)
        {
            for (int at = 0; at < s.Length; )
            {
                if (!Free(next)) return;                    // queue full: drop the rest
                int n = Math.Min(MaxSamples, s.Length - at);
                Marshal.Copy(s, at, data[next], n);
                Marshal.WriteInt32(hdr[next], LengthAt, n * 2);
                Marshal.WriteInt32(hdr[next], FlagsAt, Marshal.ReadInt32(hdr[next], FlagsAt) & ~Done);
                count[next] = n;
                if (waveOutWrite(dev, hdr[next], HdrSize) != 0) { count[next] = 0; Close(); return; }
                next = (next + 1) % Buffers;
                at += n;
            }
        }

        public void Play(List<float> samples, float volume)
        {
            if (!IsOpen)
            {
                if (retry > 0) { retry--; return; }         // no device: look again every few seconds
                Open();
                if (!IsOpen) { retry = 180; return; }
            }
            if (Queued == 0) Write(new short[Target]);      // ran dry (slept, window dragged): rebuild the cushion
            if (!IsOpen) return;
            short[] s = new short[samples.Count];
            for (int i = 0; i < s.Length; i++) s[i] = Resampler.ToPcm(samples[i], volume);
            Write(s);
        }

        void Close()
        {
            if (!IsOpen) return;
            waveOutReset(dev);
            for (int i = 0; i < Buffers; i++)
            {
                waveOutUnprepareHeader(dev, hdr[i], HdrSize);
                Marshal.FreeHGlobal(hdr[i]);
                Marshal.FreeHGlobal(data[i]);
            }
            waveOutClose(dev);
            dev = IntPtr.Zero;
        }

        public void Dispose() { Close(); }
    }
}
