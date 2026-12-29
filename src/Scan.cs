// Tum bandi tarama: QO-100'un iki transponderini parca parca olcer, birlestirir, icindeki yayinlari bulur.
// Dar bant bolumu icin SSB/CW dinleyici de buradadir.
using System;
using System.Collections.Generic;

namespace Qo100
{
    class Found { public double F, Sr, Cn; public bool Nb; }      // MHz, kS (dar bantta kHz genislik), dB

    class BandScan
    {
        public const double Lo = 10489.35, Hi = 10499.65, NbLo = 10489.5, NbHi = 10490.0, Gap = 10490.25, Hz = 500; const int N = 20600;
        static readonly double[] Std = { 33, 66, 125, 250, 333, 500, 1000, 1500, 2000 };
        readonly double[] raw = new double[N], x = new double[N]; readonly int[] step = new int[N]; readonly Dictionary<Found, int> age = new Dictionary<Found, int>();
        public volatile Found[] List = new Found[0]; public double LnbKhz = double.NaN; public int Sweeps; readonly List<double> lnbs = new List<double>();      // tek turda birkac kHz oynar, son turlarin ortancasi alinir

        public static bool IsNb(double f) { return f < Gap; }
        static int Ix(double mhz) { return Math.Max(0, Math.Min(N - 1, (int)Math.Round((mhz - Lo) * 1e6 / Hz))); }
        static double Mhz(double i) { return Lo + i * Hz / 1e6; }

        // Ilk pencere dar bandi butun gosterir; ortasindaki DC tepesi iki transponderin arasina duser
        public static double[] Plan(double fs)
        {
            double u = fs / 1e6 * 0.40, a = Gap + u, b = Hi - 0.05; int n = (int)Math.Ceiling((b - a) / (2 * u)); var l = new List<double> { Gap }; for (int i = 0; i < n; i++) l.Add(a + (b - a) * (i + 0.5) / n); return l.ToArray();
        }

        public void Clear() { Array.Clear(raw, 0, N); List = new Found[0]; age.Clear(); lnbs.Clear(); LnbKhz = double.NaN; Sweeps = 0; }

        public void Put(int k, double center, double[] psd, double fs)
        {
            int M = psd.Length; int i0 = Ix(center - fs * 0.40e-6), i1 = Ix(center + fs * 0.40e-6);
            for (int i = i0; i <= i1; i++)
            {
                double p = ((Mhz(i) - center) * 1e6 / fs + 0.5) * M; int j = (int)Math.Floor(p); if (j < 0 || j + 1 >= M) continue; double w = p - j;
                if (Math.Abs(p - M / 2) < 4) { raw[i] = (psd[M / 2 - 5] + psd[M / 2 + 5]) / 2; } else raw[i] = psd[j] * (1 - w) + psd[j + 1] * w;      // DC tepesi sayilmaz
                step[i] = k;
            }
        }

        static double Low(List<double> l, double q) { l.Sort(); return Math.Max(l[(int)(l.Count * q)], 1e-30); }

        // raw -> x: gurultuye bolunmus, kutu suzgeciyle yumusatilmis
        void Norm(int a, int b, int box, double[] n)
        {
            double s = 0; int h = box / 2; for (int i = a; i <= Math.Min(b, a + h); i++) s += raw[i] / n[i]; int c = Math.Min(b, a + h) - a + 1;
            for (int i = a; i <= b; i++) { x[i] = s / c; int q = i + h + 1, r = i - h; if (q <= b) { s += raw[q] / n[q]; c++; } if (r >= a) { s -= raw[r] / n[r]; c--; } }
        }

        // Tam bir tur bitince cagrilir
        public void Find()
        {
            var l = new List<Found>(); int steps = 0; foreach (int s in step) steps = Math.Max(steps, s + 1);
            // Genis bant gurultusu: pencerelerin alt dilimlerinden gecen tek bir dogru (LNB'nin kazanc egimi). Beacon gibi pencereyi dolduran yayinlar dogruyu bozamaz
            int a = Ix(10490.62), b = Ix(10499.4); var at = new double[steps]; var per = new List<double>[steps]; for (int i = 0; i < steps; i++) per[i] = new List<double>(); for (int i = a; i + 10 <= b; i += 10) { double m = 0; for (int j = 0; j < 10; j++) m += raw[i + j]; per[step[i]].Add(m / 10); at[step[i]] += i; }
            var ps = new List<int>(); var db = new double[steps]; for (int i = 0; i < steps; i++) if (per[i].Count > 40) { at[i] /= per[i].Count; db[i] = Math.Log(Low(per[i], 0.05) * 1.07); ps.Add(i); } if (ps.Count == 0) return;
            var sl = new List<double>(); foreach (int p in ps) foreach (int q in ps) if (q > p) sl.Add((db[q] - db[p]) / (at[q] - at[p])); sl.Sort(); double k1 = ps.Count < 4 ? 0 : sl[sl.Count / 2]; var rs = new List<double>(); foreach (int p in ps) rs.Add(db[p] - k1 * at[p]); rs.Sort(); double k0 = rs[(int)((rs.Count - 1) * 0.4)]; var n = new double[N]; for (int i = 0; i < N; i++) n[i] = Math.Exp(k0 + k1 * i);
            a = Ix(10490.35); b = Ix(10499.6); Norm(a, b, 15, n);
            for (int i = a; i <= b; i++) if (x[i] > 1.45) { int e = End(i, b, 1.45, 12); Split(i, e, l, 0); i = e; }
            foreach (var f in l) if (Math.Abs(f.F - Station.Beacon) < 0.2 && f.Sr > 1300 && f.Sr < 1700) { lnbs.Add((f.F - Station.Beacon) * 1e3); if (lnbs.Count > 7) lnbs.RemoveAt(0); var q = lnbs.ToArray(); Array.Sort(q); LnbKhz = (q[(q.Length - 1) / 2] + q[q.Length / 2]) / 2; break; }
            foreach (var f in l) Snap(f);
            // Dar bant: gurultu bandin kendisinden; tasiyicilar tek cizgi, SSB en cok 2,7 kHz
            var nl = new List<double>(); int c0 = Ix(NbLo - 0.003), c1 = Ix(NbHi + 0.003); for (int i = c0; i <= c1; i++) nl.Add(raw[i]); double nn = Low(nl, 0.25) * 1.1; var na = new double[N]; for (int i = c0; i <= c1; i++) na[i] = nn; Norm(c0, c1, 3, na);
            for (int i = c0; i <= c1; i++) if (x[i] > 2.8)
                {
                    int e = End(i, c1, 2.8, 2); while (true) { int q = e + 1; while (q <= c1 && q - e <= 3 && x[q] <= 2.8) q++; if (q > c1 || q - e > 3) break; int z = End(q, c1, 2.8, 2); if ((z - i) * Hz > 3100) break; e = z; }
                    double pk = 0, sw = 0, sf = 0; for (int j = i; j <= e; j++) { pk = Math.Max(pk, x[j]); sw += x[j] - 1; sf += (x[j] - 1) * j; } double w = Math.Max(0.2, (e - i - 1) * Hz / 1e3), mhz = Mhz(sf / sw); bool line = w < 1.3 || Mode(mhz) != "USB";
                    l.Add(new Found { Nb = true, Sr = Math.Round(w, 1), Cn = 10 * Math.Log10(pk - 1), F = line ? Math.Round(mhz, 4) : Math.Round(Mhz(i) + 0.0003, 4) }); i = e;      // SSB'de kadran bastirilmis tasiyiciyi gosterir
                }
            // Konusma aralikli gelir: bulunan yayin iki tur daha listede kalir
            var keep = new List<Found>(l); foreach (var o in List) { int t; age.TryGetValue(o, out t); bool same = false; foreach (var f in l) if (Math.Abs(f.F - o.F) < (f.Nb ? 0.0025 : Math.Max(f.Sr, o.Sr) / 2000)) same = true; if (!same && t < 2) { keep.Add(o); age[o] = t + 1; } else age.Remove(o); }
            foreach (var f in l) age[f] = 0; keep.Sort((p, q) => p.F.CompareTo(q.F)); if (keep.Count > 80) keep.RemoveRange(80, keep.Count - 80); List = keep.ToArray(); Sweeps++;
        }

        // Esigin ustunde suren parcanin sonu; kisa cukurlari atlar
        int End(int i, int b, double t, int gap) { int e = i; for (int j = i; j <= b && j - e <= gap; j++) if (x[j] > t) e = j; return e; }

        // RRC spektrumu yari gucune tam +-Rs/2'de iner: genislik dogrudan sembol hizidir
        void Split(int a, int b, List<Found> l, int depth)
        {
            if ((b - a) * Hz < 14000 || depth > 24) return; var v = new List<double>(); for (int i = a; i <= b; i++) v.Add(x[i]); double top = Low(v, 0.8), half = 1 + (top - 1) / 2; int s0 = a, s1 = a - 1;
            for (int i = a; i <= b; i++) if (x[i] > half) { int e = End(i, b, half, 8); if (e - i > s1 - s0) { s0 = i; s1 = e; } i = e; }
            if (s1 <= s0) return; v.Clear(); int q = (s1 - s0) / 5; for (int i = s0 + q; i <= s1 - q; i++) v.Add(x[i]); top = Low(v, 0.5); half = 1 + (top - 1) / 2;
            int m = (s0 + s1) / 2, c = 0; double lo = s0, hi = s1; for (int i = m; i > a; i--) { c = x[i] < half ? c + 1 : 0; if (c > 8 || i == a + 1) { lo = i + c; break; } } c = 0; for (int i = m; i < b; i++) { c = x[i] < half ? c + 1 : 0; if (c > 8 || i == b - 1) { hi = i - c; break; } }
            if (lo > a && x[(int)lo - 1] < half) lo -= (x[(int)lo] - half) / Math.Max(1e-9, x[(int)lo] - x[(int)lo - 1]); if (hi < b && x[(int)hi + 1] < half) hi += (x[(int)hi] - half) / Math.Max(1e-9, x[(int)hi] - x[(int)hi + 1]);
            double z = (hi - lo) * 0.18; lo = Edge(lo, z, 1); hi = Edge(hi, z, -1); double w = (hi - lo) * Hz / 1e3; if (w >= 20) l.Add(new Found { F = Mhz((lo + hi) / 2), Sr = w, Cn = 10 * Math.Log10(Math.Max(top - 1, 1e-3)) }); int g = (int)Math.Max(6, (hi - lo) * 0.14); Split(a, (int)lo - g, l, depth + 1); Split((int)hi + g, b, l, depth + 1);
        }

        // Gecis bolgesi yari guc noktasina gore simetriktir: alani, kenarin yerini tek noktadan cok daha ince verir
        double Edge(double e, double z, int dir)
        {
            int i0 = Math.Max(0, (int)Math.Round(e - z)), i1 = Math.Min(N - 1, (int)Math.Round(e + z)); double s = 0, top = Mean(e, dir * z * 1.05, dir * z * 2), fl = Mean(e, -dir * z * 1.02, -dir * z * 1.3); if (fl > 1.3 || fl < 0.7) fl = 1; if (top < fl + 0.1) return e;
            for (int i = i0; i <= i1; i++) s += (x[i] - fl) / (top - fl); double r = dir > 0 ? i1 + 0.5 - s : i0 - 0.5 + s; return Math.Abs(r - e) < z * 0.6 ? r : e;
        }
        double Mean(double e, double p, double q)
        {
            int a = (int)(e + Math.Min(p, q)), b = (int)(e + Math.Max(p, q)), m = 0; double s = 0; for (int i = Math.Max(0, a); i <= Math.Min(N - 1, b); i++) { s += x[i]; m++; } return m == 0 ? 0 : s / m;
        }

        // Olculen degeri bant planindaki hiza ve 250 kHz'lik kanala oturtur; LNB kaymasi beacon'dan bilinir
        void Snap(Found f)
        {
            double b = 0, d = 9; foreach (double s in Std) if (Math.Abs(f.Sr / s - 1) < d) { d = Math.Abs(f.Sr / s - 1); b = s; } f.Sr = d < 0.13 ? b : Math.Round(f.Sr / 5) * 5; f.Cn = Math.Round(f.Cn, 1);
            double e = double.IsNaN(LnbKhz) || Math.Abs(LnbKhz) < 8 ? 0 : LnbKhz, g = Math.Round((f.F - e / 1e3) * 4) / 4; f.F = Math.Abs(e) < f.Sr * 0.25 && Math.Abs(f.F - e / 1e3 - g) * 1e3 < Math.Max(5, f.Sr * 0.05) ? g : Math.Round(f.F, 3);
        }

        // Dar bantta dinleme kipi: CW bolumu ve beacon'lar tasiyicinin kendisinde, gerisi ust yan bant
        public static string Mode(double f) { return f < 10489.54 || f >= 10489.9965 ? "CW" : f >= 10489.745 && f < 10489.755 || f >= 10489.99 ? "PSK" : "USB"; }
        public static double Bfo(double f) { string m = Mode(f); return m == "CW" ? 800 : m == "PSK" ? 1550 : 0; }
    }

    // Ust yan bant dinleyici: IQ -> 12 kHz -> 200..2900 Hz -> 48 kHz ses
    class SsbRx
    {
        const double Mid = 1550, Half = 1350; const int Ph = 32;
        class Set { public double Fs, F; public int M; public float[] H, G; public double F2; }
        volatile Set want; Set cur; double ph, dph, t, au, agc = 1e-3; float[] hr = new float[0], hi = new float[0]; int hn; float[] yr = new float[8192], yi = new float[8192]; int yn; readonly byte[] pcm = new byte[3840]; int pn; readonly float[] block = new float[960]; readonly Action<byte[]> sink;
        public SsbRx(Action<byte[]> pcm) { sink = pcm; }

        // f: bastirilmis tasiyicinin IQ icindeki yeri (Hz)
        public void Tune(double fs, double f)
        {
            var w = want; if (w != null && w.Fs == fs && w.F == f) return; var s = new Set { Fs = fs, F = f, M = Math.Max(1, (int)(fs / 12000)) }; if (w != null && w.Fs == fs) { s.H = w.H; s.G = w.G; s.F2 = w.F2; want = s; return; }
            int n = 6 * s.M; s.H = new float[n]; double sum = 0; for (int i = 0; i < n; i++) { double a = 2 * Math.PI * (i + 0.5) / n; sum += s.H[i] = (float)(0.42 - 0.5 * Math.Cos(a) + 0.08 * Math.Cos(2 * a)); } for (int i = 0; i < n; i++) s.H[i] /= (float)sum;
            s.F2 = fs / s.M; int L = (int)(s.F2 * 0.022) & ~1; s.G = new float[(L + 1) * Ph + 1]; for (int i = 0; i < s.G.Length; i++) { double u = (double)i / Ph - (L + 1) / 2.0, a = Math.PI * u / ((L + 1) / 2.0), k = 2 * Half / s.F2; s.G[i] = (float)((Math.Abs(u) < 1e-9 ? k : Math.Sin(Math.PI * k * u) / (Math.PI * u)) * (0.42 + 0.5 * Math.Cos(a) + 0.08 * Math.Cos(2 * a))); } want = s;
        }
        public void Stop() { want = null; }

        public void Feed(short[] d, int n)
        {
            var s = want; if (s == null) { cur = null; return; }
            if (s != cur) { if (cur == null || cur.H != s.H) { hn = yn = 0; t = 0; } cur = s; dph = -2 * Math.PI * (s.F + Mid) / s.Fs; }
            if (hr.Length < hn + n) { Array.Resize(ref hr, hn + n); Array.Resize(ref hi, hn + n); } double c = Math.Cos(ph), q = Math.Sin(ph), dc = Math.Cos(dph), ds = Math.Sin(dph);
            for (int i = 0; i < n; i++) { float a = d[2 * i] / 32768f, b = d[2 * i + 1] / 32768f; hr[hn] = (float)(a * c - b * q); hi[hn++] = (float)(a * q + b * c); double z = c * dc - q * ds; q = q * dc + c * ds; c = z; }
            ph = Math.Atan2(q, c); int p = 0, K = s.H.Length;
            for (; p + K <= hn; p += s.M) { float a = 0, b = 0; for (int i = 0; i < K; i++) { a += hr[p + i] * s.H[i]; b += hi[p + i] * s.H[i]; } if (yn == yr.Length) Shift(yn / 2); yr[yn] = a; yi[yn++] = b; }
            Array.Copy(hr, p, hr, 0, hn - p); Array.Copy(hi, p, hi, 0, hn - p); hn -= p;
            int L = s.G.Length / Ph; double inc = s.F2 / 48000;
            while (t + L + 1 < yn)
            {
                int k = (int)t; double fr = t - k; float a = 0, b = 0; int o = (int)((1 - fr) * Ph + 0.5); for (int i = 0; i < L; i++) { float g = s.G[Math.Min(s.G.Length - 1, i * Ph + o)]; a += yr[k + 1 + i] * g; b += yi[k + 1 + i] * g; }
                block[pn++] = (float)(a * Math.Cos(au) - b * Math.Sin(au)); au += 2 * Math.PI * Mid / 48000; if (au > 2 * Math.PI) au -= 2 * Math.PI; t += inc; if (pn == block.Length) { pn = 0; Emit(); }
            }
            if ((int)t > 0) Shift((int)t);
        }
        void Shift(int k) { k = Math.Min(k, Math.Min(yn, (int)t)); if (k <= 0) { yn = 0; t = 0; return; } Array.Copy(yr, k, yr, 0, yn - k); Array.Copy(yi, k, yi, 0, yn - k); yn -= k; t -= k; }

        // 20 ms'lik parca, otomatik kazanc: hizli iner, yavas acilir
        void Emit()
        {
            double e = 0, pk = 0; foreach (float v in block) { e += v * v; pk = Math.Max(pk, Math.Abs(v)); } double r = Math.Sqrt(e / block.Length) + 1e-9; agc = r > agc ? agc + (r - agc) * 0.5 : agc + (r - agc) * 0.03; double g = Math.Min(0.14 / agc, 0.9 / (pk + 1e-9));
            for (int i = 0; i < block.Length; i++) { short v = (short)(block[i] * g * 32767); pcm[4 * i] = pcm[4 * i + 2] = (byte)v; pcm[4 * i + 1] = pcm[4 * i + 3] = (byte)(v >> 8); } sink((byte[])pcm.Clone());
        }
    }
}
