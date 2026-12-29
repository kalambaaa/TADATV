// DVB-S2 alicisi (EN 302 307): IQ -> sembol -> PL cercevesi -> yumusak LDPC -> TS.
// Yumusak kararli, kuramsal esige yakin calisan cozucu.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Qo100
{
    // LDPC: 360'lik yari-cevrimsel katmanlar halinde, SIMD (Vector4) ile katmanli mesaj gecirme
    unsafe class Ldpc
    {
        const int Z = 360; public readonly int N, K, M, Q; readonly int[] ls, eb, er; readonly int maxDeg;
        static readonly Dictionary<string, Ldpc> Cache = new Dictionary<string, Ldpc>(); static Dictionary<string, string[]> tables;
        public static string TableFile = null;     // yalniz sinamalar icin

        static Dictionary<string, string[]> Tables()
        {
            if (tables != null) return tables; string t;
            if (TableFile != null) t = File.ReadAllText(TableFile); else using (var s = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("ldpc.txt"))) t = s.ReadToEnd();
            var d = new Dictionary<string, string[]>(); foreach (var l in t.Split('\n')) { var p = l.Trim().Split(' '); if (p.Length == 4) d[p[0] + p[1]] = p; } return tables = d;
        }
        public static Ldpc Get(string fec, bool shortFrame)
        {
            string key = (shortFrame ? "S" : "N") + fec; lock (Cache) { Ldpc l; if (Cache.TryGetValue(key, out l)) return l; string[] p; if (!Tables().TryGetValue(key, out p)) return null; return Cache[key] = new Ldpc(shortFrame ? 16200 : 64800, int.Parse(p[2]), p[3]); }
        }

        // Kenar: denetim c0 + Q*m (m = 0..359), degisken eb + (er + m) mod 360. Eslik bitleri K + c0*360 + m sirasina dizilir.
        Ldpc(int n, int k, string rows)
        {
            N = n; K = k; M = n - k; Q = M / Z; var bs = new List<int>[Q]; var rt = new List<int>[Q]; for (int i = 0; i < Q; i++) { bs[i] = new List<int>(); rt[i] = new List<int>(); } int g = 0;
            foreach (var row in rows.Split(';')) { foreach (var a in row.Split(',')) { int x = int.Parse(a); bs[x % Q].Add(g * Z); rt[x % Q].Add((Z - x / Q) % Z); } g++; }
            if (g * Z != K) throw new InvalidDataException("LDPC tablosu bozuk");
            ls = new int[Q + 1]; var b = new List<int>(); var r = new List<int>();
            for (int c = 0; c < Q; c++) { ls[c] = b.Count; b.AddRange(bs[c]); r.AddRange(rt[c]); b.Add(K + c * Z); r.Add(0); b.Add(K + (c > 0 ? c - 1 : Q - 1) * Z); r.Add(c > 0 ? 0 : Z - 1); maxDeg = Math.Max(maxDeg, b.Count - ls[c]); }
            ls[Q] = b.Count; eb = b.ToArray(); er = r.ToArray();
        }

        public void Encode(byte[] bits)       // sinama icin: ilk K bit bilgi, gerisi (standart sirada) eslik
        {
            byte prev = 0; for (int c = 0; c < M; c++) { int c0 = c % Q, m = c / Q; byte p = prev; for (int e = ls[c0]; e < ls[c0 + 1] - 2; e++) p ^= bits[eb[e] + (er[e] + m) % Z]; bits[K + c] = p; prev = p; }
        }

        static Vector4 Sgn(Vector4 x) { return Vector4.Min(Vector4.Max(x * 1e20f, -Vector4.One), Vector4.One); }
        static Vector4 Corr(Vector4 d) { return Vector4.Max(Vector4.Zero, new Vector4(0.6f) - 0.24f * d); }        // ln(1 + e^-d) yaklasimi
        static Vector4 Box(Vector4 a, Vector4 b) { return Vector4.Max(Vector4.Zero, Vector4.Min(a, b) + Corr(a + b) - Corr(Vector4.Abs(a - b))); }
        public bool Exact { get { return K * 5 <= N * 3; } }

        // llr: standart sirada (olcekli); L: calisma alani, sonunda ilk K deger bilgi bitleri. Donus: tur sayisi, cozulmediyse -1.
        // Dusuk oranlarda min-sum birkac bitte takildigi icin duzeltmeli (kutu-toplam) hesap yapilir.
        public int Decode(float[] llr, float[] work, float[] msg, int maxIter)
        {
            Buffer.BlockCopy(llr, 0, work, 0, K * 4); for (int c = 0; c < Q; c++) for (int m = 0; m < Z; m++) work[K + c * Z + m] = llr[K + c + Q * m];
            Array.Clear(msg, 0, eb.Length * Z); bool exact = Exact; Vector4* s = stackalloc Vector4[maxDeg], a = stackalloc Vector4[maxDeg], fw = stackalloc Vector4[maxDeg]; int* of = stackalloc int[maxDeg]; var k75 = new Vector4(0.75f);
            fixed (float* L = work, R = msg) fixed (int* st = ls, B = eb, T = er)
            {
                for (int it = 1; it <= maxIter; it++)
                {
                    var all = Vector4.One;
                    for (int c = 0; c < Q; c++)
                    {
                        int e0 = st[c], n = st[c + 1] - e0;
                        for (int m = 0; m < Z; m += 4)
                        {
                            Vector4 S = Vector4.One, P = Vector4.One; float* r = R + e0 * Z + m; bool end = c == 0 && m == 0;     // ilk denetimin onceki eslik biti yok
                            for (int j = 0; j < n; j++, r += Z)
                            {
                                int o = T[e0 + j] + m; if (o >= Z) o -= Z; of[j] = o; float* p = L + B[e0 + j]; Vector4 l; if (o <= Z - 4) l = *(Vector4*)(p + o); else { l = new Vector4(p[o], p[(o + 1) % Z], p[(o + 2) % Z], p[(o + 3) % Z]); if (end && j == n - 1) l.X = 1e6f; }
                                Vector4 x = l - *(Vector4*)r, sg = Sgn(x); P *= Sgn(l); s[j] = sg; S *= sg; a[j] = Vector4.Abs(x);
                            }
                            all = Vector4.Min(all, P); fw[0] = a[0]; Vector4 bw = a[n - 1]; r -= Z;
                            if (exact) for (int j = 1; j < n - 1; j++) fw[j] = Box(fw[j - 1], a[j]); else for (int j = 1; j < n - 1; j++) fw[j] = Vector4.Min(fw[j - 1], a[j]);
                            for (int j = n - 1; j >= 0; j--, r -= Z)
                            {
                                Vector4 g; if (j == n - 1) g = fw[n - 2]; else if (j == 0) g = bw; else if (exact) { g = Box(fw[j - 1], bw); bw = Box(bw, a[j]); } else { g = Vector4.Min(fw[j - 1], bw); bw = Vector4.Min(bw, a[j]); }
                                if (!exact) g *= k75; g = g * S * s[j]; Vector4 d = g - *(Vector4*)r; *(Vector4*)r = g; int o = of[j]; float* p = L + B[e0 + j];
                                if (o <= Z - 4) *(Vector4*)(p + o) += d; else { if (!(end && j == n - 1)) p[o] += d.X; else r[0] = 0; p[(o + 1) % Z] += d.Y; p[(o + 2) % Z] += d.Z; p[(o + 3) % Z] += d.W; }
                            }
                        }
                    }
                    if (all.X > 0 && all.Y > 0 && all.Z > 0 && all.W > 0 && Check(L, st, B, T)) return it;
                }
                return Check(L, st, B, T) ? maxIter : -1;
            }
        }
        bool Check(float* L, int* st, int* B, int* T)
        {
            for (int c = 0; c < Q; c++) for (int m = 0; m < Z; m += 4)
                {
                    var P = Vector4.One; for (int e = st[c]; e < st[c + 1]; e++) { int o = T[e] + m; if (o >= Z) o -= Z; float* p = L + B[e]; Vector4 l; if (o <= Z - 4) l = *(Vector4*)(p + o); else { l = new Vector4(p[o], p[(o + 1) % Z], p[(o + 2) % Z], p[(o + 3) % Z]); if (c == 0 && m == 0 && e == st[1] - 1) l.X = 1; } P *= Sgn(l); }
                    if (!(P.X > 0 && P.Y > 0 && P.Z > 0 && P.W > 0)) return false;
                }
            return true;
        }
        public int Edges { get { return eb.Length * Z; } }
    }
    // Fiziksel katman cercevesinin turu
    class PlFrame
    {
        public int Pls; public Mod Mod; public string Fec; public bool Short, Pilots; public int Data, Slots, Len; public double[][] Pts; public float[] Qx, Qy; public float[] HdrI = new float[90], HdrQ = new float[90];
        static readonly string[] Names = { "", "QPSK 1/4", "QPSK 1/3", "QPSK 2/5", "QPSK 1/2", "QPSK 3/5", "QPSK 2/3", "QPSK 3/4", "QPSK 4/5", "QPSK 5/6", "QPSK 8/9", "QPSK 9/10", "8PSK 3/5", "8PSK 2/3", "8PSK 3/4", "8PSK 5/6", "8PSK 8/9", "8PSK 9/10", "16APSK 2/3", "16APSK 3/4", "16APSK 4/5", "16APSK 5/6", "16APSK 8/9", "16APSK 9/10", "32APSK 3/4", "32APSK 4/5", "32APSK 5/6", "32APSK 8/9", "32APSK 9/10" };
        static readonly uint[] G = { 0x55555555, 0x33333333, 0x0F0F0F0F, 0x00FF00FF, 0x0000FFFF, 0xFFFFFFFF };
        public const uint Sof = 0x18D2E82; public const ulong Scr = 0x719D83C953422DFA;
        public static readonly PlFrame[] All = Make();
        public static int PlsOf(string modcod, bool sh, bool pil) { return Array.IndexOf(Names, modcod) << 2 | (sh ? 2 : 0) | (pil ? 1 : 0); }

        static PlFrame[] Make()
        {
            var a = new PlFrame[128];
            for (int p = 0; p < 128; p++)
            {
                int mc = p >> 2; if (mc < 1 || mc > 28) continue; bool sh = (p & 2) != 0; var n = Names[mc].Split(' '); if (sh && n[1] == "9/10") continue;
                var f = new PlFrame { Pls = p, Mod = (Mod)Array.IndexOf(Dvb.ModNames, n[0]), Fec = n[1], Short = sh, Pilots = (p & 1) != 0 }; f.Data = (sh ? 16200 : 64800) / Dvb.Bits[(int)f.Mod]; f.Slots = f.Data / 90; f.Len = 90 + f.Data + (f.Pilots ? (f.Slots - 1) / 16 * 36 : 0); f.Pts = Label(f.Mod, f.Fec); var qx = new List<float>(); var qy = new List<float>(); foreach (var z in f.Pts) if (z[0] > -1e-6 && z[1] > -1e-6) { qx.Add((float)z[0]); qy.Add((float)z[1]); } f.Qx = qx.ToArray(); f.Qy = qy.ToArray();
                uint w = 0; for (int b = 0; b < 6; b++) if ((p & (0x40 >> b)) != 0) w ^= G[b];
                for (int i = 0; i < 90; i++)
                {
                    int bit; if (i < 26) bit = (int)(Sof >> (25 - i)) & 1; else { int k = i - 26; bit = (int)(w >> (31 - k / 2)) & 1; if ((k & 1) == 1) bit ^= p & 1; bit ^= (int)(Scr >> (63 - k)) & 1; }
                    float v = bit == 0 ? 0.70710678f : -0.70710678f; f.HdrI[i] = (i & 1) == 0 ? v : -v; f.HdrQ[i] = v;
                }
                a[p] = f;
            }
            return a;
        }

        // Etiket sirasiyla (MSB once) yildiz noktalari
        static double[][] Label(Mod m, string fec)
        {
            double g1, g2; Gammas(m, fec, out g1, out g2); double P = Math.PI; double[] r = null, a = null;
            switch (m)
            {
                case Mod.Qpsk: r = new double[] { 1, 1, 1, 1 }; a = new[] { P / 4, -P / 4, 3 * P / 4, -3 * P / 4 }; break;
                case Mod.Psk8: r = new double[] { 1, 1, 1, 1, 1, 1, 1, 1 }; a = new[] { P / 4, 0, P, 5 * P / 4, P / 2, 7 * P / 4, 3 * P / 4, 3 * P / 2 }; break;
                case Mod.Apsk16: r = new[] { g1, g1, g1, g1, g1, g1, g1, g1, g1, g1, g1, g1, 1, 1, 1, 1 }; a = new[] { P / 4, -P / 4, 3 * P / 4, -3 * P / 4, P / 12, -P / 12, 11 * P / 12, -11 * P / 12, 5 * P / 12, -5 * P / 12, 7 * P / 12, -7 * P / 12, P / 4, -P / 4, 3 * P / 4, -3 * P / 4 }; break;
                case Mod.Apsk32:
                    r = new[] { g1, g1, g1, g1, g1, g1, g1, g1, g2, g2, g2, g2, g2, g2, g2, g2, g1, 1, g1, 1, g1, 1, g1, 1, g2, g2, g2, g2, g2, g2, g2, g2 };
                    a = new[] { P / 4, 5 * P / 12, -P / 4, -5 * P / 12, 3 * P / 4, 7 * P / 12, -3 * P / 4, -7 * P / 12, P / 8, 3 * P / 8, -P / 4, -P / 2, 3 * P / 4, P / 2, -7 * P / 8, -5 * P / 8, P / 12, P / 4, -P / 12, -P / 4, 11 * P / 12, 3 * P / 4, -11 * P / 12, -3 * P / 4, 0, P / 4, -P / 8, -3 * P / 8, 7 * P / 8, 5 * P / 8, P, -3 * P / 4 }; break;
            }
            double s = 0; foreach (var x in r) s += x * x; s = Math.Sqrt(s / r.Length); var o = new double[r.Length][]; for (int i = 0; i < o.Length; i++) o[i] = new[] { r[i] / s * Math.Cos(a[i]), r[i] / s * Math.Sin(a[i]) }; return o;
        }
        static void Gammas(Mod m, string fec, out double g1, out double g2)
        {
            g1 = g2 = 1; if (m < Mod.Apsk16) return; var p = Dvb.Points(m, fec); g1 = Math.Sqrt((p[4][0] * p[4][0] + p[4][1] * p[4][1]) / (p[0][0] * p[0][0] + p[0][1] * p[0][1])); if (m == Mod.Apsk32) g2 = Math.Sqrt((p[16][0] * p[16][0] + p[16][1] * p[16][1]) / (p[0][0] * p[0][0] + p[0][1] * p[0][1]));
        }

        // PL karistirma dizisi (n = 0): 0..3 -> 1, j, -1, -j
        public static readonly byte[] Rot = MakeRot();
        static byte[] MakeRot()
        {
            const int L = (1 << 18) - 1; var x = new byte[L + 18]; var y = new byte[L + 18]; x[0] = 1; for (int i = 0; i < 18; i++) y[i] = 1;
            for (int i = 0; i < L; i++) { x[i + 18] = (byte)(x[i + 7] ^ x[i]); y[i + 18] = (byte)(y[i + 10] ^ y[i + 7] ^ y[i + 5] ^ y[i]); }
            var r = new byte[66420]; for (int i = 0; i < r.Length; i++) { int a = x[i % L] ^ y[i % L], b = x[(i + 131072) % L] ^ y[(i + 131072) % L]; r[i] = (byte)(2 * b + a); } return r;
        }

        // Dizilim: sembol j'nin k. biti kod sozcugunde nerede
        public int BitPos(int j, int k) { int b = Dvb.Bits[(int)Mod]; if (b == 2) return 2 * j + k; if (Mod == Mod.Psk8 && Fec == "3/5") k = 2 - k; return k * Data + j; }
        public int Kbch(int k) { return k - (Short ? 168 : Fec == "2/3" || Fec == "5/6" ? 160 : Fec == "8/9" || Fec == "9/10" ? 128 : 192); }
        public string Name { get { return Dvb.ModNames[(int)Mod] + " " + Fec; } }
    }

    // BBFRAME -> TS paketleri
    class BbParser
    {
        static readonly byte[] crcTab = MakeCrc(); public static readonly byte[] Prbs = MakePrbs(); readonly byte[] part = new byte[188]; int fill = -1; byte[] pend; readonly Action<byte[]> sink; readonly List<byte> outb = new List<byte>(); public long Bad, Good;
        public BbParser(Action<byte[]> s) { sink = s; }
        static byte[] MakeCrc() { var t = new byte[256]; for (int i = 0; i < 256; i++) { int c = i; for (int k = 0; k < 8; k++) c = (c & 0x80) != 0 ? (c << 1) ^ 0xD5 : c << 1; t[i] = (byte)c; } return t; }
        static byte[] MakePrbs() { var o = new byte[58192]; int sr = 0x4A80; for (int i = 0; i < o.Length; i++) { int b = ((sr) ^ (sr >> 1)) & 1; o[i] = (byte)b; sr >>= 1; if (b != 0) sr |= 0x4000; } return o; }
        public static byte Crc(byte[] d, int o, int n) { byte c = 0; for (int i = 0; i < n; i++) c = crcTab[c ^ d[o + i]]; return c; }

        public void Reset() { fill = -1; pend = null; }
        public void Frame(byte[] b, int n)
        {
            if (Crc(b, 0, 9) != b[9]) { Bad++; Reset(); return; }
            int upl = b[2] << 8 | b[3], dfl = (b[4] << 8 | b[5]) / 8, sd = b[7] << 8 | b[8]; if (upl != 1504 || (b[0] & 0xC0) != 0xC0 || dfl > n - 10 || b[6] != 0x47) { Reset(); return; }
            int p = 10, end = 10 + dfl; if (sd == 0xFFFF) sd = dfl * 8; sd /= 8;
            if (fill >= 0 && fill + sd == 188) { Buffer.BlockCopy(b, p, part, fill, sd); Packet((byte[])part.Clone()); } else if (fill > 0) pend = null;
            p += sd; while (p + 188 <= end) { var k = new byte[188]; Buffer.BlockCopy(b, p, k, 0, 188); Packet(k); p += 188; }
            fill = end - p; if (fill >= 0) Buffer.BlockCopy(b, p, part, 0, fill);
            if (outb.Count > 0) { sink(outb.ToArray()); outb.Clear(); }
        }
        // Paketin ilk bayti bir onceki paketin CRC-8'idir
        void Packet(byte[] k) { byte c = k[0]; k[0] = 0x47; if (pend != null) { if (Crc(pend, 1, 187) != c) { pend[1] |= 0x80; Bad++; } else Good++; outb.AddRange(pend); } pend = k; }
    }

    class Dvbs2Rx : IDisposable
    {
        readonly BlockingCollection<float[][]> inq = new BlockingCollection<float[][]>(64); readonly BlockingCollection<Task<Out>> outq = new BlockingCollection<Task<Out>>(24); readonly ConcurrentBag<float[][]> pool = new ConcurrentBag<float[][]>();
        readonly BbParser bb; volatile bool stop; class Cfg { public double Fs, Off, Rs, Alpha; } Cfg next; readonly object sync = new object();
        class Out { public byte[] Bytes; public int N, It; }
        public volatile PlFrame Current; public long FramesOk, FramesBad, Dropped; public double Iter; DateTime lastOk = DateTime.MinValue, lastHdr = DateTime.MinValue; public int MaxIter = 40; public bool Wait;
        public bool Locked { get { return Current != null && (DateTime.UtcNow - lastHdr).TotalSeconds < 0.7 + LenSec * 4; } } public bool Decoding { get { return (DateTime.UtcNow - lastOk).TotalSeconds < 1 + LenSec * 5; } } double LenSec;
        public double FreqHz { get { return off0 + freq * rs / (2 * Math.PI); } }

        public Dvbs2Rx(Action<byte[]> ts) { bb = new BbParser(ts); new Thread(Run) { IsBackground = true, Name = "dvbs2", Priority = ThreadPriority.AboveNormal }.Start(); new Thread(Emit) { IsBackground = true, Name = "bbframe" }.Start(); }
        public void Configure(double fs, double offset, double symRate, double alpha) { lock (sync) next = new Cfg { Fs = fs, Off = offset, Rs = symRate, Alpha = alpha }; }
        public void Feed(float[] i, float[] q) { var b = new[] { i, q }; if (Wait) inq.Add(b); else if (!inq.TryAdd(b)) Dropped++; }
        public void Dispose() { stop = true; try { inq.CompleteAdding(); } catch { } }
        public int Backlog { get { return inq.Count + outq.Count; } }

        // ---- on uc: karistirici, uyumlu suzgec, Gardner ----
        const int Span = 8, Ph = 128; double fs = 1, rs = 1, off0, sps, u, ncoR = 1, ncoI, dR = 1, dI; int taps; float[][] bank; float[] hi = new float[0], hq = new float[0]; int hn; bool warm; double agc = 1, tInt; float pI, pQ;
        float[] si = new float[1 << 18], sq = new float[1 << 18]; int sn;

        void Setup(Cfg c)
        {
            fs = c.Fs; rs = c.Rs; off0 = c.Off; sps = fs / rs; int real = (int)Math.Ceiling(2 * Span * sps) + 1; taps = (real + 3) & ~3; var h = new Rrc(c.Alpha); bank = new float[Ph + 1][]; double e = 0; for (int k = 0; k < taps; k++) { double v = h.At((k - Span * sps) / sps); e += v * v; } e = 1 / e;
            for (int p = 0; p <= Ph; p++) { bank[p] = new float[taps]; for (int k = 0; k < taps; k++) bank[p][k] = (float)(h.At((k - Span * sps - (double)p / Ph) / sps) * e); }
            double w = -2 * Math.PI * off0 / fs; dR = Math.Cos(w); dI = Math.Sin(w); ncoR = 1; ncoI = 0; hn = 0; sn = 0; warm = false; u = 0; tInt = 0; agc = 0; Unlock(); bb.Reset();
        }
        void Unlock() { Current = null; at = 0; miss = 0; freq = 0; }

        unsafe void Fir(double t, out float r, out float q)
        {
            int n = (int)t, p = (int)((t - n) * Ph + 0.5); float a = 0, b = 0; fixed (float* h = bank[p], x = &hi[n], y = &hq[n]) { Vector4 A = Vector4.Zero, B = Vector4.Zero; for (int k = 0; k < taps; k += 4) { Vector4 c = *(Vector4*)(h + k); A += c * *(Vector4*)(x + k); B += c * *(Vector4*)(y + k); } a = Vector4.Dot(A, Vector4.One); b = Vector4.Dot(B, Vector4.One); }
            r = a; q = b;
        }

        void Front(float[] i, float[] q)
        {
            int n = i.Length; if (hi.Length < hn + n) { Array.Resize(ref hi, hn + n + 65536); Array.Resize(ref hq, hi.Length); }
            for (int k = 0; k < n; k++) { double r = i[k] * ncoR - q[k] * ncoI, m = i[k] * ncoI + q[k] * ncoR; hi[hn] = (float)r; hq[hn++] = (float)m; double t = ncoR * dR - ncoI * dI; ncoI = ncoR * dI + ncoI * dR; ncoR = t; }
            double g = 1 / Math.Sqrt(ncoR * ncoR + ncoI * ncoI); ncoR *= g; ncoI *= g; double lim = hn - taps - 2 - sps;
            if (!warm)
            {
                int L = (int)Math.Min(4096, lim / sps - 2); if (L < 512) return; double sr = 0, sj = 0, pw = 0; float a, b;
                for (int k = 0; k < 4 * L; k++) { Fir(k * sps / 4, out a, out b); double p = a * a + b * b; pw += p; switch (k & 3) { case 0: sr += p; break; case 1: sj -= p; break; case 2: sr -= p; break; default: sj += p; break; } }
                double tau = -Math.Atan2(sj, sr) / (2 * Math.PI); u = (tau < 0 ? tau + 1 : tau) * sps; agc = pw / (4 * L); if (agc < 1e-14) { hn = 0; return; } warm = true; Fir(u, out pI, out pQ);
            }
            if (sn + (int)((lim - u) / sps) + 8 > si.Length) { Array.Resize(ref si, si.Length * 2); Array.Resize(ref sq, si.Length); }
            while (u + sps < lim)
            {
                float mI, mQ, yI, yQ; Fir(u + sps / 2, out mI, out mQ); Fir(u + sps, out yI, out yQ); double p = yI * yI + yQ * yQ; agc += (p - agc) * 0.0005; double e = agc > 0 ? ((pI - yI) * mI + (pQ - yQ) * mQ) / agc : 0; if (e > 1) e = 1; else if (e < -1) e = -1;
                tInt += e * 2e-7; if (tInt > 1e-4) tInt = 1e-4; else if (tInt < -1e-4) tInt = -1e-4; u += sps * (1 + tInt + e * 0.004); pI = yI; pQ = yQ; float s = (float)(1 / Math.Sqrt(agc + 1e-20)); si[sn] = yI * s; sq[sn++] = yQ * s;
            }
            int d = (int)u - 1; if (d > 0) { Buffer.BlockCopy(hi, d * 4, hi, 0, (hn - d) * 4); Buffer.BlockCopy(hq, d * 4, hq, 0, (hn - d) * 4); hn -= d; u -= d; }
        }

        // ---- cerceve esleme ----
        const int MaxLen = 33282 + 90; int at, miss; double freq, phase;      // freq: rad/sembol
        static readonly float[] eI = new float[57], eQ = new float[57]; static readonly int[] ePos = new int[57];
        static Dvbs2Rx() { var f = PlFrame.All[4]; int n = 0; for (int k = 0; k < 89; k++) { if (k == 25 || k > 25 && (k & 1) == 1) continue; ePos[n] = k; eI[n] = f.HdrI[k + 1] * f.HdrI[k] + f.HdrQ[k + 1] * f.HdrQ[k]; eQ[n++] = f.HdrQ[k + 1] * f.HdrI[k] - f.HdrI[k + 1] * f.HdrQ[k]; } }

        // Baslik cozumu: her PLS icin 90 sembolluk tutarli ilinti, frekans FFT ile taranir
        PlFrame Header(int p, PlFrame only, out double rho, out double w, out double ph)
        {
            double en = 0; for (int k = 0; k < 90; k++) en += si[p + k] * si[p + k] + sq[p + k] * sq[p + k]; rho = 0; w = 0; ph = 0; PlFrame best = null; if (en <= 0) return null; const int NF = 256; var zr = new double[NF]; var zi = new double[NF];
            for (int c = 0; c < 128; c++)
            {
                var f = PlFrame.All[c]; if (f == null || only != null && f != only) continue; Array.Clear(zr, 0, NF); Array.Clear(zi, 0, NF);
                for (int k = 0; k < 90; k++) { double a = si[p + k], b = sq[p + k], x = f.HdrI[k], y = f.HdrQ[k]; zr[k] = a * x + b * y; zi[k] = b * x - a * y; }
                Fft.Run(zr, zi); for (int i = 0; i < NF; i++) { int s = i < NF / 2 ? i : i - NF; if (Math.Abs(s) > 20) continue; double m = Math.Sqrt((zr[i] * zr[i] + zi[i] * zi[i]) / (90 * en)); if (m > rho) { rho = m; best = f; w = 2 * Math.PI * s / NF; } }
            }
            if (best == null) return null; double bw = w, bm = -1;                 // ince frekans
            for (int s = -4; s <= 4; s++) { double r, i, wt = w + s * Math.PI / NF / 4; Corr(p, best, wt, out r, out i); double m = r * r + i * i; if (m > bm) { bm = m; bw = wt; ph = Math.Atan2(i, r); } }
            w = bw; return best;
        }
        // Faz basligin ortasina (44,5) gore verilir
        void Corr(int p, PlFrame f, double w, out double r, out double i) { r = i = 0; for (int k = 0; k < 90; k++) { double a = si[p + k], b = sq[p + k], x = f.HdrI[k], y = f.HdrQ[k], zr = a * x + b * y, zi = b * x - a * y, t = -w * (k - 44.5), c = Math.Cos(t), s = Math.Sin(t); r += zr * c - zi * s; i += zr * s + zi * c; } }

        bool Acquire()
        {
            int n = Math.Min(sn - 91, MaxLen); var top = new List<KeyValuePair<double, int>>(); var dr = new float[n + 90]; var di = new float[n + 90];
            for (int k = 0; k < n + 89; k++) { dr[k] = si[k + 1] * si[k] + sq[k + 1] * sq[k]; di[k] = sq[k + 1] * si[k] - si[k + 1] * sq[k]; }
            for (int p = 0; p < n; p++)
            {
                double ar = 0, ai = 0, br = 0, bi = 0; for (int k = 0; k < 57; k++) { float x = dr[p + ePos[k]], y = di[p + ePos[k]]; double r = x * eI[k] + y * eQ[k], i = y * eI[k] - x * eQ[k]; if (k < 25) { ar += r; ai += i; } else { br += r; bi += i; } }
                double m = Math.Max((ar + br) * (ar + br) + (ai + bi) * (ai + bi), (ar - br) * (ar - br) + (ai - bi) * (ai - bi)); if (top.Count < 8 || m > top[top.Count - 1].Key) { top.Add(new KeyValuePair<double, int>(m, p)); top.Sort((a, b) => b.Key.CompareTo(a.Key)); if (top.Count > 8) top.RemoveAt(8); }
            }
            double br2 = 0; foreach (var c in top) { double rho, w, ph; var f = Header(c.Value, null, out rho, out w, out ph); if (f != null && rho > 0.48 && rho > br2) { br2 = rho; Current = Last = f; at = c.Value; freq = w; phase = ph; r2 = rho * rho; } }
            if (br2 > 0) { miss = 0; LenSec = Current.Len / rs; return true; }
            sn = at = 0; warm = false; tInt = 0; return false;      // sinyal yok: zamanlamayi da bastan kestir
        }
        void Drop(int n) { if (n <= 0) return; Buffer.BlockCopy(si, n * 4, si, 0, (sn - n) * 4); Buffer.BlockCopy(sq, n * 4, sq, 0, (sn - n) * 4); sn -= n; at -= n; }

        void Frames()
        {
            while (!stop)
            {
                if (Current == null) { if (sn < MaxLen + 200) return; at = 0; if (!Acquire()) continue; fresh = true; }
                var f = Current; if (sn < at + f.Len + 100) { if (at > 100000) Drop(at - 8); return; }
                double fb = Interlocked.Exchange(ref feedback, double.NaN); if (!double.IsNaN(fb) && !fresh) freq = fb;
                int p0 = at + 90, n = f.Len - 90, nx = at + f.Len; var x = new float[n]; var y = new float[n]; var rot = PlFrame.Rot;
                for (int k = 0; k < n; k++) { float a = si[p0 + k], b = sq[p0 + k]; switch (rot[k]) { case 0: x[k] = a; y[k] = b; break; case 1: x[k] = b; y[k] = -a; break; case 2: x[k] = -a; y[k] = -b; break; default: x[k] = -b; y[k] = a; break; } }
                if (relook && !fresh && at >= 0) { double rh, w, ph; if (Header(at, f, out rh, out w, out ph) != null && rh > 0.48) { freq = w; phase = ph; fresh = true; } } if (fresh) { relook = false; freq += Refine(f, x, y, phase, freq, r2); fresh = false; }
                double w0 = freq, ph0 = phase, ph1 = double.NaN, best = 0; int bo = 0;
                for (int o = -2; o <= 2; o++) { double r, i, en = 0; if (nx + o < 0) continue; Corr(nx + o, f, freq, out r, out i); for (int k = 0; k < 90; k++) en += si[nx + o + k] * si[nx + o + k] + sq[nx + o + k] * sq[nx + o + k]; double m = Math.Sqrt((r * r + i * i) / (90 * en + 1e-12)); if (m > best) { best = m; bo = o; phase = Math.Atan2(i, r); } }
                PlFrame g = f; bool lost = false;
                if (best > 0.42) { miss = 0; ph1 = phase; r2 += (best * best - r2) * 0.15; lastHdr = DateTime.UtcNow; }
                else
                {
                    double rho, w, ph; var h = Header(nx, null, out rho, out w, out ph); bo = 0;
                    if (h != null && rho > 0.48) { g = h; LenSec = g.Len / rs; freq = w; phase = ph; r2 = rho * rho; fresh = true; miss = 0; lastHdr = DateTime.UtcNow; } else { phase = ph0 + w0 * f.Len; lost = ++miss > (r2 > 0.6 ? 0 : 3); }
                }
                double q2 = r2; var task = new Task<Out>(() => Decode(f, x, y, ph0, ph1, w0, q2)); task.Start(); if (Wait) outq.Add(task); else if (!outq.TryAdd(task, 200)) Dropped++;
                if (lost) { Drop(p0); Unlock(); continue; }       // kopma: bu cerceveden sonraki ilk basliga yeniden kilitlen
                Current = g; Last = g; at = nx + bo; if (at > 60000) Drop(at - 8);
            }
        }
        bool fresh; volatile bool relook; double r2 = 0.5, feedback = double.NaN; public volatile PlFrame Last;      // r2: S/(S+N), basliklardan
        public double SnrDb { get { double r = Math.Min(0.99999, Math.Max(1e-3, r2)); return 10 * Math.Log10(r / (1 - r)); } }

        // ---- faz izleme: 64 durumlu ileri-geri (forward-backward) kestirim, iki ucta basliklarin fazi ----
        const int NS = 64; static readonly float[] cT = Tab(true), sT = Tab(false);
        static float[] Tab(bool c) { var t = new float[NS]; for (int i = 0; i < NS; i++) { double a = 2 * Math.PI * i / NS; t[i] = (float)(c ? Math.Cos(a) : Math.Sin(a)); } return t; }
        // Bir pencerenin 64 faz varsayimi icin log-olabilirligi (veri pi/2 bakisimli: 16 faz yeter; pilotlar mutlak)
        static Vector4 Lse(Vector4 a, Vector4 b) { return Vector4.Max(a, b) + Vector4.Max(Vector4.Zero, new Vector4(0.6f) - 0.24f * Vector4.Abs(a - b)); }
        static readonly Vector4[] vC = Vec(cT), vS = Vec(sT); static Vector4[] Vec(float[] t) { var v = new Vector4[4]; for (int i = 0; i < 4; i++) v[i] = new Vector4(t[4 * i], t[4 * i + 1], t[4 * i + 2], t[4 * i + 3]); return v; }
        static void Table(PlFrame f, float[] x, float[] y, int k0, int k1, double s2, double[] T, int o)
        {
            double pr = 0, pi = 0; float c2 = (float)(0.70710678 / s2), i2 = (float)(1 / s2), h2 = (float)(-0.5 / s2); float[] qx = f.Qx, qy = f.Qy; int nq = qx.Length; Mod mod = f.Mod;
            for (int g = 0; g < 4; g++)
            {
                Vector4 c = vC[g], s = vS[g], D = Vector4.Zero;
                for (int k = k0; k < k1; k++)
                {
                    float a = x[k], b = y[k]; if (f.Pilots && k % 1476 >= 1440) { if (g == 0) { pr += (a + b) * 0.70710678; pi += (b - a) * 0.70710678; } continue; }
                    Vector4 u = a * c + b * s, v = b * c - a * s;
                    if (mod == Mod.Qpsk) { u *= c2; v *= c2; D += Vector4.SquareRoot(Vector4.One + u * u) + Vector4.SquareRoot(Vector4.One + v * v); }       // ln cosh yaklasimi
                    else if (mod == Mod.Psk8) { u = Vector4.Abs(u) * i2; v = Vector4.Abs(v) * i2; D += Lse(Lse(u, v), Lse((u + v) * 0.70710678f, Vector4.Abs(u - v) * 0.70710678f)); }
                    else { u = Vector4.Abs(u); v = Vector4.Abs(v); var d = new Vector4(-1e6f); for (int q = 0; q < nq; q++) { Vector4 e = u - new Vector4(qx[q]), h = v - new Vector4(qy[q]); d = Lse(d, (e * e + h * h) * h2); } D += d; }
                }
                for (int s4 = 0; s4 < NS; s4 += 16) { T[o + s4 + 4 * g] = D.X; T[o + s4 + 4 * g + 1] = D.Y; T[o + s4 + 4 * g + 2] = D.Z; T[o + s4 + 4 * g + 3] = D.W; }
            }
            if (f.Pilots) for (int s = 0; s < NS; s++) T[o + s] += (pr * cT[s] + pi * sT[s]) / s2;
        }        static double Prep(float[] x, float[] y, double w, double r2, float[] rx, float[] ry, int n)
        {
            r2 = Math.Min(0.9995, Math.Max(0.2, r2)); double p = 0; for (int k = 0; k < n; k++) p += x[k] * x[k] + y[k] * y[k]; double g = 1 / Math.Sqrt(p / n * r2 + 1e-20), t = -w * 45.5, c = Math.Cos(t) * g, s = Math.Sin(t) * g, dc = Math.Cos(-w), ds = Math.Sin(-w);
            for (int k = 0; k < n; k++) { double a = x[k], b = y[k]; rx[k] = (float)(a * c - b * s); ry[k] = (float)(a * s + b * c); double z = c * dc - s * ds; s = c * ds + s * dc; c = z; } return (1 - r2) / (2 * r2);
        }

        // Tek basliktan gelen kaba frekansi ilk 4096 sembolle inceltir
        static double Refine(PlFrame f, float[] x, float[] y, double ph, double w, double r2)
        {
            const int W = 64; int J = Math.Min(64, x.Length / W), n = W * J; var rx = new float[n]; var ry = new float[n]; double s2 = Prep(x, y, w, r2, rx, ry, n); var T = new double[J * NS]; for (int j = 0; j < J; j++) Table(f, rx, ry, j * W, (j + 1) * W, s2, T, j * NS);
            double best = double.MinValue, df = 0; int R = (int)Math.Min(60, 5 * Math.Sqrt(12 * s2 / 729000) / 0.0002 + 2); if (f.Mod != Mod.Qpsk) R = Math.Min(R, f.Mod == Mod.Psk8 ? 29 : 18); R *= 4; for (int i = -R; i <= R; i++) for (int o = -4; o <= 4; o++) { double d = i * 0.00005, a = ph + o * 0.05, m = 90 / s2 * Math.Cos(o * 0.05); for (int j = 0; j < J; j++) { double z = (a + d * (j * W + W / 2 + 45)) * NS / (2 * Math.PI); int q = (int)Math.Floor(z); double fr = z - q; m += T[j * NS + (q & 63)] * (1 - fr) + T[j * NS + (q + 1 & 63)] * fr; } if (m > best) { best = m; df = d; } } if (Trace != null) Trace(string.Format("w={0:0.00000} df={1:0.00000} s2={2:0.000}", w, df, s2)); return df;
        }

        public static Action<string> Trace; public static Action<PlFrame, float[]> OnCode;      // yalniz sinamalar icin
        double[] Track(PlFrame f, float[] x, float[] y, double ph0, double ph1, double s2, int W, int nw)
        {
            int n = x.Length; var T = new double[nw * NS]; for (int j = 0; j < nw; j++) Table(f, x, y, j * W, Math.Min(n, j * W + W), s2, T, j * NS);
            double sg = Math.Min(0.25, Math.Max(0.06, 2 * Math.PI * 60 * W / rs)); const int H = 8; var K = new double[2 * H + 1]; double ks = 0; for (int i = -H; i <= H; i++) { double d = i * 2 * Math.PI / NS / sg; ks += K[i + H] = Math.Exp(-0.5 * d * d); } for (int i = 0; i < K.Length; i++) K[i] = K[i] / ks + 1e-7;
            var F = new double[(nw + 1) * NS]; var B = new double[NS]; var t = new double[NS]; var o = new double[nw + 2]; Prior(F, ph0, s2);
            for (int j = 0; j < nw; j++) { double mx = double.MinValue, sum = 0; for (int s = 0; s < NS; s++) mx = Math.Max(mx, T[j * NS + s]); for (int s = 0; s < NS; s++) { double v = 0; for (int i = -H; i <= H; i++) v += F[j * NS + (s + i & 63)] * K[i + H]; sum += F[(j + 1) * NS + s] = v * (T[j * NS + s] = Math.Exp(T[j * NS + s] - mx) + 1e-30); } for (int s = 0; s < NS; s++) F[(j + 1) * NS + s] /= sum; }
            if (double.IsNaN(ph1)) for (int s = 0; s < NS; s++) B[s] = 1; else Prior(B, ph1, s2);
            for (int j = nw - 1; j >= 0; j--)
            {
                for (int s = 0; s < NS; s++) { double v = 0; for (int i = -H; i <= H; i++) v += B[s + i & 63] * K[i + H]; t[s] = v; } double re = 0, im = 0, sum = 0; for (int s = 0; s < NS; s++) { double p = t[s] * F[(j + 1) * NS + s]; re += p * cT[s]; im += p * sT[s]; }
                o[j + 1] = Math.Atan2(im, re); for (int s = 0; s < NS; s++) sum += B[s] = t[s] * T[j * NS + s]; for (int s = 0; s < NS; s++) B[s] /= sum;
            }
            for (int j = 0; j < nw; j++)       // izgara adimindan ince: pencere basina bir EM adimi
            {
                double c = Math.Cos(o[j + 1]), s = Math.Sin(o[j + 1]), cr = 0, ci = 0; float q = (float)(0.70710678 / s2);
                for (int k = j * W; k < Math.Min(n, j * W + W); k++) { double a = x[k] * c + y[k] * s, b = y[k] * c - x[k] * s, rx, ry; if (f.Pilots && k % 1476 >= 1440) rx = ry = 0.70710678; else if (f.Mod == Mod.Qpsk) { rx = 0.70710678 * Math.Tanh(a * q); ry = 0.70710678 * Math.Tanh(b * q); } else { var d = f.Pts[Near(f.Pts, a, b)]; rx = d[0]; ry = d[1]; } cr += a * rx + b * ry; ci += b * rx - a * ry; }
                o[j + 1] += Math.Atan2(ci, cr);
            }
            for (int j = 2; j <= nw; j++) o[j] -= 2 * Math.PI * Math.Round((o[j] - o[j - 1]) / (2 * Math.PI)); o[0] = nw > 1 ? 2 * o[1] - o[2] : o[1]; o[nw + 1] = nw > 1 ? 2 * o[nw] - o[nw - 1] : o[nw]; return o;
        }
        static void Prior(double[] p, double ph, double s2) { double k = 90 / s2, sum = 0; for (int s = 0; s < NS; s++) sum += p[s] = Math.Exp(k * (Math.Cos(2 * Math.PI * s / NS - ph) - 1)) + 1e-9; for (int s = 0; s < NS; s++) p[s] /= sum; }

        static int Near(double[][] p, double x, double y) { int b = 0; double d = 1e9; for (int i = 0; i < p.Length; i++) { double a = x - p[i][0], c = y - p[i][1], e = a * a + c * c; if (e < d) { d = e; b = i; } } return b; }

        Out Decode(PlFrame f, float[] x, float[] y, double ph0, double ph1, double w, double q2)
        {
            var code = Ldpc.Get(f.Fec, f.Short); if (code == null) return new Out { It = -1 };
            int n = x.Length, W = rs < 100e3 ? 32 : rs < 200e3 ? 64 : 128, nw = (n + W - 1) / W; double s2 = Prep(x, y, w, q2, x, y, n); var phs = Track(f, x, y, ph0, double.IsNaN(ph1) ? ph1 : ph1 - w * f.Len, s2, W, nw);
            float[][] buf; if (!pool.TryTake(out buf)) buf = new[] { new float[64800], new float[300000], new float[64800] };
            try
            {
                var L = buf[0]; float lq = (float)(1.41421356 / s2), lh = (float)(0.5 / s2); int nb = Dvb.Bits[(int)f.Mod], m = 0, np = f.Pts.Length; var m0 = new float[nb]; var m1 = new float[nb]; var px = new float[np]; var py = new float[np]; for (int i = 0; i < np; i++) { px[i] = (float)f.Pts[i][0]; py[i] = (float)f.Pts[i][1]; }
                for (int j = 0; j <= nw; j++)
                {
                    int a0 = Math.Max(0, j * W - W / 2), a1 = Math.Min(n, j * W + W / 2); double st = (phs[j + 1] - phs[j]) / W, t = -(phs[j] + st * (a0 - (j * W - W / 2 - 0.5))), co = Math.Cos(t), s = Math.Sin(t), dc = Math.Cos(-st), ds = Math.Sin(-st);
                    for (int k = a0; k < a1; k++)
                    {
                        if (!f.Pilots || k % 1476 < 1440)
                        {
                            float a = (float)(x[k] * co - y[k] * s), b = (float)(x[k] * s + y[k] * co);
                            if (nb == 2) { L[2 * m] = a * lq; L[2 * m + 1] = b * lq; }
                            else { for (int l = 0; l < nb; l++) m0[l] = m1[l] = 1e9f; for (int i = 0; i < np; i++) { float dx = a - px[i], dy = b - py[i], d = dx * dx + dy * dy; for (int l = 0; l < nb; l++) if ((i >> (nb - 1 - l) & 1) == 0) { if (d < m0[l]) m0[l] = d; } else if (d < m1[l]) m1[l] = d; } for (int l = 0; l < nb; l++) L[f.BitPos(m, l)] = (m1[l] - m0[l]) * lh; }
                            m++;
                        }
                        double z = co * dc - s * ds; s = co * ds + s * dc; co = z;
                    }
                }
                int it = code.Decode(L, buf[2], buf[1], MaxIter), kb = f.Kbch(code.K) / 8; if (it > 0) Interlocked.Exchange(ref feedback, w + (phs[nw] - phs[1]) / ((nw - 1) * W)); else relook = true;
                L = buf[2]; if (OnCode != null && it > 0) OnCode(f, L); var o = new byte[kb]; for (int i = 0; i < kb * 8; i++) if ((L[i] < 0 ? 1 : 0) != BbParser.Prbs[i]) o[i >> 3] |= (byte)(0x80 >> (i & 7)); return new Out { Bytes = o, N = kb, It = it };
            }
            finally { pool.Add(buf); }
        }
        void Emit()
        {
            while (!stop) { Task<Out> t; if (!outq.TryTake(out t, 200)) continue; Out r; try { r = t.Result; } catch (AggregateException) { continue; } if (r.It > 0) { FramesOk++; Iter += (r.It - Iter) * 0.1; lastOk = DateTime.UtcNow; } else FramesBad++; if (r.Bytes != null) try { bb.Frame(r.Bytes, r.N); } catch (Exception ex) { Log.Say(1, "BBFRAME: " + ex.Message); bb.Reset(); } }
        }
        public long BadPackets { get { return bb.Bad; } }

        void Run()
        {
            while (!stop)
            {
                Cfg c; lock (sync) { c = next; next = null; } if (c != null) Setup(c);
                float[][] b; try { if (!inq.TryTake(out b, 100)) continue; } catch (InvalidOperationException) { return; } if (bank == null) continue;
                try { Front(b[0], b[1]); Frames(); } catch (Exception ex) { Log.Say(1, "Alıcı: " + ex.Message); hn = sn = 0; warm = false; Unlock(); }
            }
        }
    }
}
