// SPDX-License-Identifier: GPL-3.0-or-later
// Z80 CPU interpreter. Subclass it and supply the memory bus.
using System;

namespace FelixEmu
{
    public abstract class Z80
    {
        const int SF = 0x80, ZF = 0x40, YF = 0x20, HF = 0x10, XF = 0x08, PF = 0x04, NF = 0x02, CF = 0x01;
        const int XY = YF | XF;

        // B C D E H L F A, so that the 3-bit register field of an opcode is the index (6 is never used that way)
        public readonly int[] R = new int[8];
        const int B = 0, C = 1, D = 2, E = 3, H = 4, L = 5, F = 6, A = 7;
        readonly int[] alt = new int[8];
        public int IX, IY, SP, PC;
        int regI, regR, im;
        bool iff1, iff2, eiDelay, halted;
        int idx;        // 0: HL, 1: IX, 2: IY for the current instruction
        int cycles;

        static readonly byte[] SZXY = new byte[256], SZXYP = new byte[256];

        static readonly byte[] Cyc = {
            4,10,7,6,4,4,7,4, 4,11,7,6,4,4,7,4,
            8,10,7,6,4,4,7,4, 12,11,7,6,4,4,7,4,
            7,10,16,6,4,4,7,4, 7,11,16,6,4,4,7,4,
            7,10,13,6,11,11,10,4, 7,11,13,6,4,4,7,4,
            4,4,4,4,4,4,7,4, 4,4,4,4,4,4,7,4,
            4,4,4,4,4,4,7,4, 4,4,4,4,4,4,7,4,
            4,4,4,4,4,4,7,4, 4,4,4,4,4,4,7,4,
            7,7,7,7,7,7,4,7, 4,4,4,4,4,4,7,4,
            4,4,4,4,4,4,7,4, 4,4,4,4,4,4,7,4,
            4,4,4,4,4,4,7,4, 4,4,4,4,4,4,7,4,
            4,4,4,4,4,4,7,4, 4,4,4,4,4,4,7,4,
            4,4,4,4,4,4,7,4, 4,4,4,4,4,4,7,4,
            5,10,10,10,10,11,7,11, 5,10,10,0,10,17,7,11,
            5,10,10,11,10,11,7,11, 5,4,10,11,10,0,7,11,
            5,10,10,19,10,11,7,11, 5,4,10,4,10,0,7,11,
            5,10,10,4,10,11,7,11, 5,6,10,4,10,0,7,11 };

        static Z80()
        {
            for (int i = 0; i < 256; i++)
            {
                int p = i; p ^= p >> 4; p ^= p >> 2; p ^= p >> 1;
                SZXY[i] = (byte)((i & (SF | XY)) | (i == 0 ? ZF : 0));
                SZXYP[i] = (byte)(SZXY[i] | ((p & 1) == 0 ? PF : 0));
            }
        }

        protected abstract int Rd(int a);
        protected abstract void Wr(int a, int v);
        protected virtual int In(int port) { return 0xFF; }
        protected virtual void Out(int port, int v) { }

        public void ResetCpu()
        {
            Array.Clear(R, 0, 8); Array.Clear(alt, 0, 8);
            R[A] = R[F] = 0xFF;
            IX = IY = PC = 0; SP = 0xFFFF;
            regI = regR = im = 0;
            iff1 = iff2 = eiDelay = halted = false;
        }

        int Rd16(int a) { return Rd(a) | Rd((a + 1) & 0xFFFF) << 8; }
        void Wr16(int a, int v) { Wr(a, v & 0xFF); Wr((a + 1) & 0xFFFF, v >> 8 & 0xFF); }
        int Imm() { int v = Rd(PC); PC = (PC + 1) & 0xFFFF; return v; }
        int Imm16() { int lo = Imm(); return lo | Imm() << 8; }
        int Op() { regR = (regR & 0x80) | ((regR + 1) & 0x7F); return Imm(); }
        void Push(int v) { SP = (SP - 2) & 0xFFFF; Wr16(SP, v); }
        int Pop() { int v = Rd16(SP); SP = (SP + 2) & 0xFFFF; return v; }

        int HLx
        {
            get { return idx == 0 ? R[H] << 8 | R[L] : idx == 1 ? IX : IY; }
            set
            {
                if (idx == 0) { R[H] = value >> 8 & 0xFF; R[L] = value & 0xFF; }
                else if (idx == 1) IX = value & 0xFFFF;
                else IY = value & 0xFFFF;
            }
        }
        int Pair(int p)
        {
            switch (p) { case 0: return R[B] << 8 | R[C]; case 1: return R[D] << 8 | R[E]; case 2: return HLx; default: return SP; }
        }
        void SetPair(int p, int v)
        {
            v &= 0xFFFF;
            switch (p)
            {
                case 0: R[B] = v >> 8; R[C] = v & 0xFF; break;
                case 1: R[D] = v >> 8; R[E] = v & 0xFF; break;
                case 2: HLx = v; break;
                default: SP = v; break;
            }
        }
        int HL { get { return R[H] << 8 | R[L]; } set { R[H] = value >> 8 & 0xFF; R[L] = value & 0xFF; } }

        // Address of the (HL) / (IX+d) operand. The displacement costs 8 more cycles.
        int Ea()
        {
            if (idx == 0) return HL;
            int d = (sbyte)Imm();
            cycles += 8;
            return (HLx + d) & 0xFFFF;
        }
        // Registers named H and L become the index register halves after a DD/FD prefix
        int GetR(int r)
        {
            if (idx != 0 && r == H) return HLx >> 8;
            if (idx != 0 && r == L) return HLx & 0xFF;
            return R[r];
        }
        void SetR(int r, int v)
        {
            if (idx != 0 && r == H) HLx = (HLx & 0xFF) | v << 8;
            else if (idx != 0 && r == L) HLx = (HLx & 0xFF00) | v;
            else R[r] = v;
        }

        bool Cond(int c)
        {
            switch (c)
            {
                case 0: return (R[F] & ZF) == 0;
                case 1: return (R[F] & ZF) != 0;
                case 2: return (R[F] & CF) == 0;
                case 3: return (R[F] & CF) != 0;
                case 4: return (R[F] & PF) == 0;
                case 5: return (R[F] & PF) != 0;
                case 6: return (R[F] & SF) == 0;
                default: return (R[F] & SF) != 0;
            }
        }

        void Alu(int op, int v)
        {
            int a = R[A], r, c = R[F] & CF;
            switch (op)
            {
                case 0: case 1:
                    r = a + v + (op == 1 ? c : 0);
                    R[F] = SZXY[r & 0xFF] | (r >> 8 & CF) | ((a ^ v ^ r) & HF) | (((a ^ r) & (v ^ r) & 0x80) >> 5);
                    R[A] = r & 0xFF;
                    break;
                case 2: case 3: case 7:
                    r = a - v - (op == 3 ? c : 0);
                    R[F] = SZXY[r & 0xFF] | NF | (r >> 8 & CF) | ((a ^ v ^ r) & HF) | (((a ^ v) & (a ^ r) & 0x80) >> 5);
                    if (op == 7) R[F] = (R[F] & ~XY) | (v & XY);
                    else R[A] = r & 0xFF;
                    break;
                case 4: R[A] = a & v; R[F] = SZXYP[R[A]] | HF; break;
                case 5: R[A] = a ^ v; R[F] = SZXYP[R[A]]; break;
                default: R[A] = a | v; R[F] = SZXYP[R[A]]; break;
            }
        }
        int Inc(int v)
        {
            int r = (v + 1) & 0xFF;
            R[F] = (R[F] & CF) | SZXY[r] | ((r & 15) == 0 ? HF : 0) | (r == 0x80 ? PF : 0);
            return r;
        }
        int Dec(int v)
        {
            int r = (v - 1) & 0xFF;
            R[F] = (R[F] & CF) | NF | SZXY[r] | ((r & 15) == 15 ? HF : 0) | (r == 0x7F ? PF : 0);
            return r;
        }
        void Add16(int v)
        {
            int a = HLx, r = a + v;
            R[F] = (R[F] & (SF | ZF | PF)) | (r >> 16 & CF) | ((a ^ v ^ r) >> 8 & HF) | (r >> 8 & XY);
            HLx = r & 0xFFFF;
        }
        void AdcSbc16(bool sub, int v)
        {
            int a = HL, c = R[F] & CF, r = sub ? a - v - c : a + v + c;
            int ov = sub ? (a ^ v) & (a ^ r) : (a ^ r) & (v ^ r);
            R[F] = (r >> 8 & (SF | XY)) | ((r & 0xFFFF) == 0 ? ZF : 0) | ((a ^ v ^ r) >> 8 & HF)
                 | (ov >> 13 & PF) | (sub ? NF : 0) | (r >> 16 & CF);
            HL = r & 0xFFFF;
        }
        void Daa()
        {
            int a = R[A], f = R[F], fix = 0, c = f & CF;
            if ((f & HF) != 0 || (a & 15) > 9) fix = 6;
            if (c != 0 || a > 0x99) { fix |= 0x60; c = CF; }
            int r = ((f & NF) != 0 ? a - fix : a + fix) & 0xFF;
            R[F] = SZXYP[r] | (f & NF) | c | ((a ^ r) & HF);
            R[A] = r;
        }
        int Rot(int op, int v)
        {
            int c = R[F] & CF, r, o;
            switch (op)
            {
                case 0: o = v >> 7; r = v << 1 | o; break;
                case 1: o = v & 1; r = v >> 1 | o << 7; break;
                case 2: o = v >> 7; r = v << 1 | c; break;
                case 3: o = v & 1; r = v >> 1 | c << 7; break;
                case 4: o = v >> 7; r = v << 1; break;
                case 5: o = v & 1; r = v >> 1 | (v & 0x80); break;
                case 6: o = v >> 7; r = v << 1 | 1; break;
                default: o = v & 1; r = v >> 1; break;
            }
            r &= 0xFF;
            R[F] = SZXYP[r] | o;
            return r;
        }

        // Take a maskable interrupt if the CPU accepts it now. Returns the cycles used, 0 if not taken.
        public int Interrupt()
        {
            if (!iff1 || eiDelay) return 0;
            halted = false;
            iff1 = iff2 = false;
            regR = (regR & 0x80) | ((regR + 1) & 0x7F);
            Push(PC);
            if (im == 2) { PC = Rd16(regI << 8 | 0xFF); return 19; }
            PC = 0x38;
            return 13;
        }

        // Run one instruction and return its length in clock cycles
        public int Step()
        {
            eiDelay = false;
            if (halted) { regR = (regR & 0x80) | ((regR + 1) & 0x7F); return 4; }
            idx = 0;
            cycles = 0;
            int op = Op();
            while (op == 0xDD || op == 0xFD) { idx = op == 0xDD ? 1 : 2; cycles += 4; op = Op(); }
            if (op == 0xCB) ExecCB();
            else if (op == 0xED) { idx = 0; ExecED(Op()); }
            else { cycles += Cyc[op]; Exec(op); }
            return cycles;
        }

        void Exec(int op)
        {
            int y = op >> 3 & 7, z = op & 7, p = y >> 1, a, v;
            switch (op >> 6)
            {
                case 0: Exec0(op, y, z, p); return;
                case 1:
                    if (op == 0x76) { halted = true; return; }
                    if (z == 6) R[y] = Rd(Ea());
                    else if (y == 6) Wr(Ea(), R[z]);
                    else SetR(y, GetR(z));
                    return;
                case 2:
                    Alu(y, z == 6 ? Rd(Ea()) : GetR(z));
                    return;
            }
            switch (z)
            {
                case 0: if (Cond(y)) { PC = Pop(); cycles += 6; } break;
                case 1:
                    if ((y & 1) == 0)
                    {
                        v = Pop();
                        if (p == 3) { R[A] = v >> 8; R[F] = v & 0xFF; } else SetPair(p, v);
                    }
                    else if (p == 0) PC = Pop();
                    else if (p == 1)
                    {
                        for (int i = 0; i < 6; i++) { v = R[i]; R[i] = alt[i]; alt[i] = v; }
                    }
                    else if (p == 2) PC = HLx;
                    else SP = HLx;
                    break;
                case 2: a = Imm16(); if (Cond(y)) PC = a; break;
                case 3:
                    switch (y)
                    {
                        case 0: PC = Imm16(); break;
                        case 2: v = Imm(); Out(R[A] << 8 | v, R[A]); break;
                        case 3: v = Imm(); R[A] = In(R[A] << 8 | v); break;
                        case 4: v = Rd16(SP); Wr16(SP, HLx); HLx = v; break;
                        case 5: v = R[D]; R[D] = R[H]; R[H] = v; v = R[E]; R[E] = R[L]; R[L] = v; break;
                        case 6: iff1 = iff2 = false; break;
                        case 7: iff1 = iff2 = true; eiDelay = true; break;
                    }
                    break;
                case 4: a = Imm16(); if (Cond(y)) { Push(PC); PC = a; cycles += 7; } break;
                case 5:
                    if ((y & 1) == 0) Push(p == 3 ? R[A] << 8 | R[F] : Pair(p));
                    else { a = Imm16(); Push(PC); PC = a; }
                    break;
                case 6: Alu(y, Imm()); break;
                default: Push(PC); PC = y << 3; break;
            }
        }

        void Exec0(int op, int y, int z, int p)
        {
            int a, v;
            switch (z)
            {
                case 0:
                    if (y == 0) return;
                    if (y == 1)
                    {
                        v = R[A]; R[A] = alt[A]; alt[A] = v; v = R[F]; R[F] = alt[F]; alt[F] = v;
                        return;
                    }
                    a = (sbyte)Imm();
                    if (y == 2)
                    {
                        R[B] = (R[B] - 1) & 0xFF;
                        if (R[B] == 0) return;
                        cycles += 5;
                    }
                    else if (y > 3)
                    {
                        if (!Cond(y - 4)) return;
                        cycles += 5;
                    }
                    PC = (PC + a) & 0xFFFF;
                    return;
                case 1:
                    if ((y & 1) == 0) SetPair(p, Imm16()); else Add16(Pair(p));
                    return;
                case 2:
                    switch (y)
                    {
                        case 0: Wr(Pair(0), R[A]); break;
                        case 1: R[A] = Rd(Pair(0)); break;
                        case 2: Wr(Pair(1), R[A]); break;
                        case 3: R[A] = Rd(Pair(1)); break;
                        case 4: Wr16(Imm16(), HLx); break;
                        case 5: HLx = Rd16(Imm16()); break;
                        case 6: Wr(Imm16(), R[A]); break;
                        default: R[A] = Rd(Imm16()); break;
                    }
                    return;
                case 3: SetPair(p, Pair(p) + ((y & 1) == 0 ? 1 : -1)); return;
                case 4:
                case 5:
                    if (y == 6) { a = Ea(); v = Rd(a); Wr(a, z == 4 ? Inc(v) : Dec(v)); }
                    else SetR(y, z == 4 ? Inc(GetR(y)) : Dec(GetR(y)));
                    return;
                case 6:
                    if (y == 6)
                    {
                        a = Ea();
                        if (idx != 0) cycles -= 3;
                        Wr(a, Imm());
                    }
                    else SetR(y, Imm());
                    return;
            }
            switch (y)
            {
                case 0: case 1: case 2: case 3:
                    v = R[F] & (SF | ZF | PF);
                    R[A] = Rot(y, R[A]);
                    R[F] = v | (R[F] & CF) | (R[A] & XY);
                    break;
                case 4: Daa(); break;
                case 5: R[A] ^= 0xFF; R[F] = (R[F] & (SF | ZF | PF | CF)) | HF | NF | (R[A] & XY); break;
                case 6: R[F] = (R[F] & (SF | ZF | PF)) | CF | (R[A] & XY); break;
                default: R[F] = (R[F] & (SF | ZF | PF)) | ((R[F] & CF) != 0 ? HF : CF) | (R[A] & XY); break;
            }
        }

        void ExecCB()
        {
            int a = 0, op, v;
            bool mem;
            if (idx != 0)
            {
                a = (HLx + (sbyte)Imm()) & 0xFFFF;
                op = Imm();
                mem = true;
                cycles += op >> 6 == 1 ? 16 : 19;
            }
            else
            {
                op = Op();
                mem = (op & 7) == 6;
                if (mem) a = HL;
                cycles += !mem ? 8 : op >> 6 == 1 ? 12 : 15;
            }
            int y = op >> 3 & 7, z = op & 7;
            v = mem ? Rd(a) : R[z];
            switch (op >> 6)
            {
                case 0: v = Rot(y, v); break;
                case 1:
                    int t = v & 1 << y;
                    R[F] = (R[F] & CF) | HF | (t & SF) | (t == 0 ? ZF | PF : 0) | ((mem ? a >> 8 : v) & XY);
                    return;
                case 2: v &= ~(1 << y); break;
                default: v |= 1 << y; break;
            }
            if (mem) Wr(a, v);
            if (z != 6) R[z] = v;
        }

        void ExecED(int op)
        {
            int y = op >> 3 & 7, z = op & 7, p = y >> 1, a, v;
            if (op >= 0xA0 && op < 0xC0 && z < 4) { Block(y, z); return; }
            if (op >> 6 != 1) { cycles += 8; return; }
            switch (z)
            {
                case 0:
                    cycles += 12;
                    v = In(Pair(0));
                    if (y != 6) R[y] = v;
                    R[F] = (R[F] & CF) | SZXYP[v];
                    break;
                case 1: cycles += 12; Out(Pair(0), y == 6 ? 0 : R[y]); break;
                case 2: cycles += 15; AdcSbc16((y & 1) == 0, Pair(p)); break;
                case 3:
                    cycles += 20;
                    a = Imm16();
                    if ((y & 1) == 0) Wr16(a, Pair(p)); else SetPair(p, Rd16(a));
                    break;
                case 4: cycles += 8; v = R[A]; R[A] = 0; Alu(2, v); break;
                case 5: cycles += 14; PC = Pop(); iff1 = iff2; break;
                case 6: cycles += 8; im = (y & 3) < 2 ? 0 : (y & 3) - 1; break;
                default:
                    switch (y)
                    {
                        case 0: cycles += 9; regI = R[A]; break;
                        case 1: cycles += 9; regR = R[A]; break;
                        case 2:
                        case 3:
                            cycles += 9;
                            R[A] = y == 2 ? regI : regR;
                            R[F] = (R[F] & CF) | SZXY[R[A]] | (iff2 ? PF : 0);
                            break;
                        case 4:
                        case 5:
                            cycles += 18;
                            a = HL; v = Rd(a);
                            if (y == 4) { Wr(a, v >> 4 | (R[A] & 15) << 4); R[A] = (R[A] & 0xF0) | (v & 15); }
                            else { Wr(a, (v << 4 | (R[A] & 15)) & 0xFF); R[A] = (R[A] & 0xF0) | v >> 4; }
                            R[F] = (R[F] & CF) | SZXYP[R[A]];
                            break;
                        default: cycles += 8; break;
                    }
                    break;
            }
        }

        void Block(int y, int z)
        {
            int dir = (y & 1) == 0 ? 1 : -1, v, n, bc;
            bool again;
            cycles += 16;
            switch (z)
            {
                case 0:
                    v = Rd(HL);
                    Wr(R[D] << 8 | R[E], v);
                    SetPair(1, Pair(1) + dir);
                    HL = (HL + dir) & 0xFFFF;
                    bc = (Pair(0) - 1) & 0xFFFF; SetPair(0, bc);
                    n = v + R[A];
                    R[F] = (R[F] & (SF | ZF | CF)) | (bc != 0 ? PF : 0) | (n & XF) | (n << 4 & YF);
                    again = bc != 0;
                    break;
                case 1:
                    v = Rd(HL);
                    HL = (HL + dir) & 0xFFFF;
                    bc = (Pair(0) - 1) & 0xFFFF; SetPair(0, bc);
                    n = (R[A] - v) & 0xFF;
                    int h = (R[A] ^ v ^ n) & HF;
                    int k = n - (h >> 4);
                    R[F] = (R[F] & CF) | NF | (n & SF) | (n == 0 ? ZF : 0) | h | (bc != 0 ? PF : 0) | (k & XF) | (k << 4 & YF);
                    again = bc != 0 && n != 0;
                    break;
                default:
                    if (z == 2) { v = In(Pair(0)); R[B] = (R[B] - 1) & 0xFF; Wr(HL, v); n = v + ((R[C] + dir) & 0xFF); }
                    else { v = Rd(HL); R[B] = (R[B] - 1) & 0xFF; Out(Pair(0), v); n = v + (HL + dir & 0xFF); }
                    HL = (HL + dir) & 0xFFFF;
                    R[F] = SZXY[R[B]] | (v >> 6 & NF) | (n > 255 ? HF | CF : 0) | (SZXYP[(n & 7) ^ R[B]] & PF);
                    again = R[B] != 0;
                    break;
            }
            if (y >= 6 && again) { PC = (PC - 2) & 0xFFFF; cycles += 5; }
        }
    }
}
