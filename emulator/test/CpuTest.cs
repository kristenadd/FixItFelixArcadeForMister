// SPDX-License-Identifier: GPL-3.0-or-later
// Checks the Z80 core against separately written arithmetic, and a table of instruction lengths and timings.
using System;
using FelixEmu;

sealed class Cpu : Z80
{
    public readonly byte[] M = new byte[0x10000];
    protected override int Rd(int a) { return M[a]; }
    protected override void Wr(int a, int v) { M[a] = (byte)v; }

    static int fails, checks;
    static void Is(bool ok, string what) { checks++; if (!ok && fails++ < 30) Console.WriteLine("FAIL " + what); }

    int Run(params int[] code)
    {
        for (int i = 0; i < code.Length; i++) M[0x100 + i] = (byte)code[i];
        PC = 0x100;
        return Step();
    }
    static bool Parity(int v) { bool even = true; for (int i = 0; i < 8; i++) if ((v >> i & 1) != 0) even = !even; return even; }
    static int Fl(bool s, bool z, bool h, bool p, bool n, bool c)
    { return (s ? 128 : 0) | (z ? 64 : 0) | (h ? 16 : 0) | (p ? 4 : 0) | (n ? 2 : 0) | (c ? 1 : 0); }
    static int Bcd(int v) { return v / 10 * 16 + v % 10; }

    static int Main()
    {
        Cpu c = new Cpu();
        for (int a = 0; a < 256; a++)
        {
            for (int v = 0; v < 256; v++)
                for (int cy = 0; cy < 2; cy++)
                {
                    int sa = (sbyte)a, sv = (sbyte)v;
                    for (int op = 0; op < 8; op++)
                    {
                        c.R[7] = a; c.R[0] = v; c.R[6] = cy;
                        c.Run(0x80 | op << 3);
                        int k = op == 1 || op == 3 ? cy : 0, r, f;
                        if (op < 2)
                        {
                            r = (a + v + k) % 256;
                            f = Fl(r > 127, r == 0, a % 16 + v % 16 + k > 15, sa + sv + k > 127 || sa + sv + k < -128, false, a + v + k > 255);
                        }
                        else if (op == 2 || op == 3 || op == 7)
                        {
                            r = (a - v - k + 512) % 256;
                            f = Fl(r > 127, r == 0, a % 16 < v % 16 + k, sa - sv - k > 127 || sa - sv - k < -128, true, a < v + k);
                        }
                        else
                        {
                            r = op == 4 ? a & v : op == 5 ? a ^ v : a | v;
                            f = Fl(r > 127, r == 0, op == 4, Parity(r), false, false);
                        }
                        Is(c.R[7] == (op == 7 ? a : r) && (c.R[6] & 0xD7) == f, "alu " + op + " " + a + "," + v + "," + cy);
                    }
                }
            for (int cy = 0; cy < 2; cy++)
            {
                for (int op = 0; op < 8; op++)
                {
                    c.R[0] = a; c.R[6] = cy;
                    c.Run(0xCB, op << 3);
                    int hi = a / 128, lo = a % 2, r = 0, o = op % 2 == 0 ? hi : lo;
                    switch (op)
                    {
                        case 0: r = a * 2 % 256 + hi; break;
                        case 1: r = a / 2 + lo * 128; break;
                        case 2: r = a * 2 % 256 + cy; break;
                        case 3: r = a / 2 + cy * 128; break;
                        case 4: r = a * 2 % 256; break;
                        case 5: r = a / 2 + hi * 128; break;
                        case 6: r = a * 2 % 256 + 1; break;
                        case 7: r = a / 2; break;
                    }
                    Is(c.R[0] == r && (c.R[6] & 0xD7) == Fl(r > 127, r == 0, false, Parity(r), false, o == 1), "rot " + op + " " + a);
                }
                c.R[0] = a; c.R[6] = cy; c.Run(0x04);
                int i1 = (a + 1) % 256;
                Is(c.R[0] == i1 && (c.R[6] & 0xD7) == Fl(i1 > 127, i1 == 0, a % 16 == 15, a == 127, false, cy == 1), "inc " + a);
                c.R[0] = a; c.R[6] = cy; c.Run(0x05);
                i1 = (a + 255) % 256;
                Is(c.R[0] == i1 && (c.R[6] & 0xD7) == Fl(i1 > 127, i1 == 0, a % 16 == 0, a == 128, true, cy == 1), "dec " + a);
            }
            for (int b = 0; b < 8; b++)
            {
                c.R[0] = a; c.Run(0xCB, 0x40 | b << 3); Is(((c.R[6] & 64) == 0) == ((a >> b) % 2 == 1), "bit");
                c.Run(0xCB, 0x80 | b << 3); Is(c.R[0] == (a & (255 - (1 << b))), "res");
                c.Run(0xCB, 0xC0 | b << 3); Is(c.R[0] == (a | (1 << b)), "set");
            }
        }
        for (int a = 0; a < 100; a++)
            for (int v = 0; v < 100; v++)
            {
                c.R[7] = Bcd(a); c.R[0] = Bcd(v); c.Run(0x80); c.Run(0x27);
                Is(c.R[7] == Bcd((a + v) % 100) && (c.R[6] & 1) == (a + v) / 100, "daa add " + a + "+" + v);
                c.R[7] = Bcd(a); c.R[0] = Bcd(v); c.Run(0x90); c.Run(0x27);
                Is(c.R[7] == Bcd((a - v + 100) % 100) && (c.R[6] & 1) == (a < v ? 1 : 0), "daa sub " + a + "-" + v);
            }
        Random rnd = new Random(1);
        for (int n = 0; n < 300000; n++)
        {
            int a = n < 1000 ? new[] { 0, 1, 0x7FFF, 0x8000, 0xFFFF }[n % 5] : rnd.Next(65536);
            int v = n < 1000 ? new[] { 0, 1, 0x7FFF, 0x8000, 0xFFFF }[n / 5 % 5] : rnd.Next(65536), cy = rnd.Next(2);
            for (int op = 0; op < 3; op++)
            {
                c.R[4] = a >> 8; c.R[5] = a & 255; c.R[0] = v >> 8; c.R[1] = v & 255; c.R[6] = cy;
                if (op == 0) c.Run(0x09); else c.Run(0xED, op == 1 ? 0x4A : 0x42);
                int k = op == 0 ? 0 : cy, full = op == 2 ? a - v - k : a + v + k, r = full & 0xFFFF;
                int s = op == 2 ? (short)a - (short)v - k : (short)a + (short)v + k;
                bool h = op == 2 ? a % 4096 < v % 4096 + k : a % 4096 + v % 4096 + k > 4095;
                bool carry = full < 0 || full > 65535;
                int f = op == 0 ? Fl(false, false, h, false, false, carry) : Fl(r > 32767, r == 0, h, s > 32767 || s < -32768, op == 2, carry);
                Is((c.R[4] << 8 | c.R[5]) == r && (c.R[6] & 0xD7) == f, "16-bit " + op + " " + a + "," + v + "," + cy);
            }
        }

        // bytes, instruction length, cycles
        object[][] t = {
            new object[]{new[]{0x00},1,4}, new object[]{new[]{0x01,1,2},3,10}, new object[]{new[]{0x22,0,0xC0},3,16},
            new object[]{new[]{0x36,5},2,10}, new object[]{new[]{0x34},1,11}, new object[]{new[]{0xE3},1,19}, new object[]{new[]{0xF9},1,6},
            new object[]{new[]{0xDD,0x7E,5},3,19}, new object[]{new[]{0xFD,0x77,0xFB},3,19}, new object[]{new[]{0xDD,0x36,2,7},4,19},
            new object[]{new[]{0xDD,0x34,3},3,23}, new object[]{new[]{0xDD,0x86,3},3,19}, new object[]{new[]{0xDD,0x21,0,0xC0},4,14},
            new object[]{new[]{0xDD,0x09},2,15}, new object[]{new[]{0xDD,0xE5},2,15}, new object[]{new[]{0xDD,0xE1},2,14},
            new object[]{new[]{0xDD,0xE3},2,23}, new object[]{new[]{0xDD,0xF9},2,10}, new object[]{new[]{0xDD,0x23},2,10},
            new object[]{new[]{0xDD,0xCB,1,0x46},4,20}, new object[]{new[]{0xDD,0xCB,1,0xC6},4,23}, new object[]{new[]{0xCB,0x46},2,12},
            new object[]{new[]{0xCB,0xC6},2,15}, new object[]{new[]{0xCB,0x07},2,8}, new object[]{new[]{0xED,0x44},2,8},
            new object[]{new[]{0xED,0x53,0,0xC0},4,20}, new object[]{new[]{0xED,0x5B,0,0xC0},4,20}, new object[]{new[]{0xED,0x52},2,15},
            new object[]{new[]{0xED,0x57},2,9}, new object[]{new[]{0xED,0x67},2,18}, new object[]{new[]{0xF5},1,11}, new object[]{new[]{0xD9},1,4} };
        foreach (object[] e in t)
        {
            c.SP = 0xD000; c.IX = c.IY = 0xC100; c.R[4] = 0xC2; c.R[5] = 0;
            int cyc = c.Run((int[])e[0]);
            Is(c.PC - 0x100 == (int)e[1] && cyc == (int)e[2], "timing " + BitConverter.ToString(Array.ConvertAll((int[])e[0], delegate(int x) { return (byte)x; })) + " got " + cyc);
        }
        // indexed addressing, block copy and search, calls, taken branches
        c.IX = 0xC100; c.M[0xC0FE] = 0x5A; c.Run(0xDD, 0x66, 0xFE); Is(c.R[4] == 0x5A, "ld h,(ix-2)");
        c.IY = 0x1234; c.Run(0xFD, 0x7C); Is(c.R[7] == 0x12, "ld a,iyh");
        c.M[0xC105] = 0x81; c.Run(0xDD, 0xCB, 5, 0x06); Is(c.M[0xC105] == 3 && (c.R[6] & 1) == 1, "rlc (ix+5)");
        for (int i = 0; i < 10; i++) c.M[0xC200 + i] = (byte)(i + 1);
        c.R[4] = 0xC2; c.R[5] = 0; c.R[2] = 0xC3; c.R[3] = 0; c.R[0] = 0; c.R[1] = 10;
        int total = c.Run(0xED, 0xB0); while (c.PC == 0x100) total += c.Step();
        Is(total == 9 * 21 + 16 && c.M[0xC309] == 10 && c.R[3] == 10 && c.R[1] == 0 && (c.R[6] & 4) == 0, "ldir");
        c.R[4] = 0xC2; c.R[5] = 0; c.R[0] = 0; c.R[1] = 10; c.R[7] = 4;
        c.Run(0xED, 0xB1); while (c.PC == 0x100) c.Step();
        Is(c.R[5] == 4 && c.R[1] == 6 && (c.R[6] & 0x44) == 0x44, "cpir");
        c.SP = 0xD000; Is(c.Run(0xCD, 0x34, 0x12) == 17 && c.PC == 0x1234 && c.M[0xCFFE] == 3 && c.M[0xCFFF] == 1, "call");
        c.M[0x1234] = 0xC9; Is(c.Step() == 10 && c.PC == 0x103 && c.SP == 0xD000, "ret");
        c.R[6] = 64; Is(c.Run(0x28, 0xFE) == 12 && c.PC == 0x100, "jr z taken");
        c.R[6] = 0; Is(c.Run(0x28, 0xFE) == 7 && c.PC == 0x102, "jr z not taken");
        Is(c.Run(0xCC, 0, 0) == 10 && c.Run(0xC4, 0, 0) == 17 && c.Run(0xC8) == 5 && c.Run(0xC0) == 11, "conditional call/ret");
        c.R[0] = 2; Is(c.Run(0x10, 0xFE) == 13 && c.Step() == 8 && c.R[0] == 0, "djnz");
        c.Run(0xED, 0x56); c.Run(0xFB); Is(c.Interrupt() == 0, "no interrupt straight after ei");
        c.Run(0x00); Is(c.Interrupt() == 13 && c.PC == 0x38 && c.Interrupt() == 0, "im 1");
        Console.WriteLine(checks + " checks, " + fails + " failed");
        return fails == 0 ? 0 : 1;
    }
}
