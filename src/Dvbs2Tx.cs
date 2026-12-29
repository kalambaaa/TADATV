// DVB-S2 modulatoru (EN 302 307): TS -> BBFRAME -> BCH -> LDPC -> PL cercevesi -> darbe sekillendirme -> 16 bit IQ.
// Normal cerceve, CCM, pilotsuz. TS yetismezse araya bos paket konur; tasiyici hic kesilmez.
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Qo100
{
    // Sistematik BCH kodlayici. Uretec, alfa^1, alfa^3 ... alfa^(2t-1) koklerinin en kucuk polinomlarinin carpimidir.
    class Bch
    {
        static readonly Dictionary<int, Bch> Cache = new Dictionary<int, Bch>(); readonly ulong g0, g1, g2; public readonly int R;
        public static Bch Get(bool shortFrame, int parity) { lock (Cache) { int k = parity * 2 + (shortFrame ? 1 : 0); Bch b; if (!Cache.TryGetValue(k, out b)) Cache[k] = b = new Bch(shortFrame ? 14 : 16, shortFrame ? 0x402B : 0x1002D, parity / (shortFrame ? 14 : 16)); return b; } }

        Bch(int m, int prim, int t)
        {
            int n = (1 << m) - 1; var ex = new int[2 * n]; var lg = new int[n + 1]; int x = 1; for (int i = 0; i < n; i++) { ex[i] = ex[i + n] = x; lg[x] = i; x <<= 1; if ((x & (1 << m)) != 0) x ^= prim; }
            var g = new List<int> { 1 };                                  // dusuk dereceden yukseye, katsayilar 0/1
            for (int i = 1; i < 2 * t; i += 2)
            {
                var p = new List<int> { 1 }; int e = i; do { var q = new List<int>(new int[p.Count + 1]); for (int k = 0; k < p.Count; k++) { q[k + 1] ^= p[k]; if (p[k] != 0) q[k] ^= ex[lg[p[k]] + e]; } p = q; e = e * 2 % n; } while (e != i);
                var r = new int[g.Count + p.Count - 1]; for (int a = 0; a < g.Count; a++) if (g[a] != 0) for (int b = 0; b < p.Count; b++) r[a + b] ^= p[b]; g = new List<int>(r);
            }
            R = g.Count - 1; var w = new ulong[3]; for (int k = 0; k < R; k++) if (g[R - 1 - k] != 0) w[k >> 6] |= 1UL << (63 - (k & 63)); g0 = w[0]; g1 = w[1]; g2 = w[2];
        }

        // bits[0..k-1] bilgi; eslik bits[k..k+R-1]'e yazilir
        public void Encode(byte[] bits, int k)
        {
            ulong a = 0, b = 0, c = 0; for (int i = 0; i < k; i++) { bool f = ((a >> 63) ^ bits[i]) != 0; a = a << 1 | b >> 63; b = b << 1 | c >> 63; c <<= 1; if (f) { a ^= g0; b ^= g1; c ^= g2; } }
            for (int i = 0; i < R; i++) bits[k + i] = (byte)((i < 64 ? a >> (63 - i) : i < 128 ? b >> (127 - i) : c >> (191 - i)) & 1);
        }
    }

    unsafe class Dvbs2Tx
    {
        public readonly PlFrame F; public readonly double Rs, Fs; readonly Ldpc code; readonly Bch bch; readonly int kbch, ro;
        readonly object sync = new object(); readonly Queue<byte[]> fifo = new Queue<byte[]>(); readonly byte[] part = new byte[188]; int fill;
        public long DataPk, NullPk, DropPk; public double RmsDb = double.NaN, PeakDb = double.NaN; public volatile bool Mute; public const double Level = 0.45;      // RMS genlik: tepeler tam olcegin ~1 dB altinda

        public Dvbs2Tx(Mod mod, string fec, double rs, double alpha, double fs, bool pilots = false, bool shortFrame = false)
        {
            int pls = PlFrame.PlsOf(Dvb.ModNames[(int)mod] + " " + fec, shortFrame, pilots); F = pls > 0 ? PlFrame.All[pls] : null; if (F == null || !Dvb.Valid(Dvb.ModNames[(int)mod], fec)) throw new ArgumentException("DVB-S2'de " + mod + " " + fec + " yok"); if (fs < rs * 1.4) throw new ArgumentException("Örnek hızı düşük");
            Rs = rs; Fs = fs; code = Ldpc.Get(F.Fec, F.Short); kbch = F.Kbch(code.K); bch = Bch.Get(F.Short, code.K - kbch); ro = alpha > 0.3 ? 0 : alpha > 0.22 ? 1 : 2; MakeFilter(alpha);
            bits = new byte[code.N]; sI = new float[F.Len * 2 + T]; sQ = new float[sI.Length]; sn = T;       // bastaki T sembol sifir: yumusak baslangic
        }

        // ---- TS girisi ----
        public void Put(byte[] d, int off, int n)
        {
            lock (sync) while (n > 0)
                {
                    if (fill == 0) { while (n > 0 && d[off] != 0x47) { off++; n--; } if (n == 0) return; } int k = Math.Min(n, 188 - fill); Buffer.BlockCopy(d, off, part, fill, k); fill += k; off += k; n -= k;
                    if (fill == 188) { fill = 0; if (fifo.Count >= 4000) { fifo.Dequeue(); DropPk++; } fifo.Enqueue((byte[])part.Clone()); }
                }
        }
        public int Queued { get { lock (sync) return fifo.Count; } }
        public void Flush() { lock (sync) { fifo.Clear(); fill = 0; } }

        // ---- BBFRAME ----
        readonly byte[] up = new byte[188]; int upPos = 188; byte crc; readonly byte[] bits;
        void NextPacket()
        {
            byte[] p = null; lock (sync) if (fifo.Count > 0) p = fifo.Dequeue(); if (p == null) { p = new byte[188]; for (int i = 4; i < 188; i++) p[i] = 0xFF; p[0] = 0x47; p[1] = 0x1F; p[2] = 0xFF; p[3] = 0x10; NullPk++; } else DataPk++;
            Buffer.BlockCopy(p, 0, up, 0, 188); up[0] = crc; crc = BbParser.Crc(p, 1, 187); upPos = 0;       // sync baytinin yerine onceki paketin CRC'si
        }

        void NextFrame()
        {
            int dfl = kbch - 80, sd = (188 - upPos) * 8; var h = new byte[10]; h[0] = (byte)(0xF0 | ro); h[2] = 1504 >> 8; h[3] = 1504 & 255; h[4] = (byte)(dfl >> 8); h[5] = (byte)dfl; h[6] = 0x47; h[7] = (byte)(sd >> 8); h[8] = (byte)sd; h[9] = BbParser.Crc(h, 0, 9);
            int o = 0; foreach (var b in h) for (int k = 7; k >= 0; k--) bits[o++] = (byte)(b >> k & 1);
            for (int i = 0; i < dfl / 8; i++) { if (upPos == 188) NextPacket(); byte b = up[upPos++]; for (int k = 7; k >= 0; k--) bits[o++] = (byte)(b >> k & 1); }
            for (int i = 0; i < kbch; i++) bits[i] ^= BbParser.Prbs[i]; bch.Encode(bits, kbch); code.Encode(bits);

            for (int i = 0; i < 90; i++) { sI[sn] = F.HdrI[i]; sQ[sn++] = F.HdrQ[i]; } int j = 0, nb = Dvb.Bits[(int)F.Mod]; const float P = 0.70710678f;
            for (int k = 0; k < F.Len - 90; k++)
            {
                float x, y; if (F.Pilots && k % 1476 >= 1440) x = y = P; else { int v = 0; for (int b = 0; b < nb; b++) v = v << 1 | bits[F.BitPos(j, b)]; x = (float)F.Pts[v][0]; y = (float)F.Pts[v][1]; j++; }
                switch (PlFrame.Rot[k]) { case 0: sI[sn] = x; sQ[sn] = y; break; case 1: sI[sn] = -y; sQ[sn] = x; break; case 2: sI[sn] = -x; sQ[sn] = -y; break; default: sI[sn] = y; sQ[sn] = -x; break; } sn++;
            }
        }

        // ---- darbe sekillendirme: pencerelenmis karekok yukseltilmis kosinus, +-24 sembol ----
        const int T = 48; float[][] bank; int ph; double frac; readonly float[] sI, sQ; int sn, sp;
        void MakeFilter(double a)
        {
            double r = Fs / Rs; int L = Math.Abs(r - Math.Round(r)) < 1e-9 ? (int)Math.Round(r) : 0; exact = L > 0; ph = exact ? L : 2048; bank = new float[ph][]; double e = 0;
            for (int p = 0; p < ph; p++) { bank[p] = new float[T]; for (int j = 0; j < T; j++) { double t = (double)p / ph + T / 2 - 1 - j, w = Bessel(8 * Math.Sqrt(Math.Max(0, 1 - t * t / (T * T / 4.0)))) / Bessel(8), v = Srrc(t, a) * w; bank[p][j] = (float)v; e += v * v; } }
            float g = (float)(Level / Math.Sqrt(e / ph)); foreach (var b in bank) for (int j = 0; j < T; j++) b[j] *= g;
        }
        bool exact; int pIdx;
        static double Bessel(double x) { double s = 1, t = 1; for (int k = 1; k < 40; k++) { t *= x / 2 / k * (x / 2 / k); s += t; } return s; }
        static double Srrc(double t, double a)
        {
            t = Math.Abs(t); if (t < 1e-9) return 1 + a * (4 / Math.PI - 1); if (Math.Abs(t - 1 / (4 * a)) < 1e-7) return a / Math.Sqrt(2) * ((1 + 2 / Math.PI) * Math.Sin(Math.PI / (4 * a)) + (1 - 2 / Math.PI) * Math.Cos(Math.PI / (4 * a)));
            double p = Math.PI * t; return (Math.Sin(p * (1 - a)) + 4 * a * t * Math.Cos(p * (1 + a))) / (p * (1 - 16 * a * a * t * t));
        }

        // n adet I/Q ornegi uretir (I,Q,I,Q... 16 bit)
        public void Read(short[] o, int n)
        {
            double pw = 0, pk = 0, step = Rs / Fs; bool mute = Mute;
            for (int i = 0; i < n; i++)
            {
                if (sp + T > sn) { int keep = sn - sp; Buffer.BlockCopy(sI, sp * 4, sI, 0, keep * 4); Buffer.BlockCopy(sQ, sp * 4, sQ, 0, keep * 4); sn = keep; sp = 0; NextFrame(); }
                float a, b; int p = exact ? pIdx : (int)(frac * ph); fixed (float* h = bank[p], x = &sI[sp], y = &sQ[sp]) { Vector4 A = Vector4.Zero, B = Vector4.Zero; for (int k = 0; k < T; k += 4) { Vector4 c = *(Vector4*)(h + k); A += c * *(Vector4*)(x + k); B += c * *(Vector4*)(y + k); } a = Vector4.Dot(A, Vector4.One); b = Vector4.Dot(B, Vector4.One); }
                if (exact) { if (++pIdx == ph) { pIdx = 0; sp++; } } else { frac += step; if (frac >= 1) { frac -= 1; sp++; } }
                if (mute) { a = b = 0; } double m = a * a + b * b; pw += m; if (m > pk) pk = m; if (a > 0.999f) a = 0.999f; else if (a < -0.999f) a = -0.999f; if (b > 0.999f) b = 0.999f; else if (b < -0.999f) b = -0.999f;
                o[2 * i] = (short)(a * 32767); o[2 * i + 1] = (short)(b * 32767);
            }
            RmsDb = 10 * Math.Log10(pw / n + 1e-12); PeakDb = 10 * Math.Log10(pk + 1e-12);
        }
    }
}
