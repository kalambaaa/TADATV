// Olcum motoru: spektrum, kanal gucu, C/N, frekans kaymasi, faz hatasi, MER.
// Butun degerler gercek IQ orneklerinden blok blok (geri beslemesiz) hesaplanir.
using System;
using System.Collections.Generic;

namespace Qo100
{
    static class Fft
    {
        static readonly Dictionary<int, double[][]> Tw = new Dictionary<int, double[][]>();

        static double[][] Twiddle(int n)
        {
            lock (Tw)
            {
                double[][] t;
                if (Tw.TryGetValue(n, out t)) return t;
                t = new[] { new double[n / 2], new double[n / 2] };
                for (int i = 0; i < n / 2; i++)
                {
                    t[0][i] = Math.Cos(2 * Math.PI * i / n);
                    t[1][i] = -Math.Sin(2 * Math.PI * i / n);
                }
                Tw[n] = t;
                return t;
            }
        }

        public static void Run(double[] re, double[] im)
        {
            int n = re.Length;
            double[][] tw = Twiddle(n);
            double[] c = tw[0], s = tw[1];
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j)
                {
                    double t = re[i]; re[i] = re[j]; re[j] = t;
                    t = im[i]; im[i] = im[j]; im[j] = t;
                }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                int half = len >> 1, step = n / len;
                for (int i = 0; i < n; i += len)
                    for (int k = 0, w = 0; k < half; k++, w += step)
                    {
                        int a = i + k, b = a + half;
                        double xr = re[b] * c[w] - im[b] * s[w];
                        double xi = re[b] * s[w] + im[b] * c[w];
                        re[b] = re[a] - xr; im[b] = im[a] - xi;
                        re[a] += xr; im[a] += xi;
                    }
            }
        }
    }

    // Kok yukseltilmis kosinus darbesi, tablo + dogrusal ara deger
    class Rrc
    {
        public const int Span = 8;      // her yonde sembol
        const int Over = 128;
        readonly float[] tab = new float[(Span * Over) + 2];

        public Rrc(double alpha)
        {
            for (int i = 0; i < tab.Length; i++) tab[i] = (float)Calc((double)i / Over, alpha);
        }

        static double Calc(double t, double a)
        {
            if (t < 1e-9) return 1 + a * (4 / Math.PI - 1);
            if (a > 0 && Math.Abs(t - 1 / (4 * a)) < 1e-6)
                return a / Math.Sqrt(2) * ((1 + 2 / Math.PI) * Math.Sin(Math.PI / (4 * a)) + (1 - 2 / Math.PI) * Math.Cos(Math.PI / (4 * a)));
            double p = Math.PI * t;
            return (Math.Sin(p * (1 - a)) + 4 * a * t * Math.Cos(p * (1 + a))) / (p * (1 - 16 * a * a * t * t));
        }

        public float At(double t)
        {
            if (t < 0) t = -t;
            if (t >= Span) return 0;
            double x = t * Over;
            int i = (int)x;
            float f = (float)(x - i);
            return tab[i] + (tab[i + 1] - tab[i]) * f;
        }
    }

    enum Mod { Bpsk = 0, Qpsk = 1, Psk8 = 2, Apsk16 = 3, Apsk32 = 4 }

    // DVB-S2 (EN 302 307) yildiz kumeleri ve hiz tablolari
    static class Dvb
    {
        public static readonly string[] ModNames = { "BPSK", "QPSK", "8PSK", "16APSK", "32APSK" };
        public static readonly int[] Bits = { 1, 2, 3, 4, 5 };

        static readonly Dictionary<string, int> Kbch = new Dictionary<string, int> {
            {"1/4",16008},{"1/3",21408},{"2/5",25728},{"1/2",32208},{"3/5",38688},{"2/3",43040},
            {"3/4",48408},{"4/5",51648},{"5/6",53840},{"8/9",57472},{"9/10",58192} };

        // Ideal Es/N0 esikleri (dB), EN 302 307 Tablo 13
        static readonly Dictionary<string, double> Thr = new Dictionary<string, double> {
            {"QPSK 1/4",-2.35},{"QPSK 1/3",-1.24},{"QPSK 2/5",-0.30},{"QPSK 1/2",1.00},{"QPSK 3/5",2.23},{"QPSK 2/3",3.10},
            {"QPSK 3/4",4.03},{"QPSK 4/5",4.68},{"QPSK 5/6",5.18},{"QPSK 8/9",6.20},{"QPSK 9/10",6.42},
            {"8PSK 3/5",5.50},{"8PSK 2/3",6.62},{"8PSK 3/4",7.91},{"8PSK 5/6",9.35},{"8PSK 8/9",10.69},{"8PSK 9/10",10.98},
            {"16APSK 2/3",8.97},{"16APSK 3/4",10.21},{"16APSK 4/5",11.03},{"16APSK 5/6",11.61},{"16APSK 8/9",12.89},{"16APSK 9/10",13.13},
            {"32APSK 3/4",12.73},{"32APSK 4/5",13.64},{"32APSK 5/6",14.28},{"32APSK 8/9",15.69},{"32APSK 9/10",16.05} };

        public static bool Valid(string mod, string fec) { return Thr.ContainsKey(mod + " " + fec); }

        public static double Threshold(string mod, string fec)
        {
            double v; return Thr.TryGetValue(mod + " " + fec, out v) ? v : double.NaN;
        }

        public static List<string> FecsFor(string mod)
        {
            var l = new List<string>();
            foreach (var k in Kbch.Keys) if (Valid(mod, k)) l.Add(k);
            return l;
        }

        // Normal cerceve, pilotsuz net TS hizi (bit/s)
        public static double Rate(double symRate, int mod, string fec)
        {
            int k; if (!Kbch.TryGetValue(fec, out k)) return 0;
            return symRate * (k - 80) / (90.0 + 64800.0 / Bits[mod]);
        }

        static double Gamma16(string fec)
        {
            switch (fec) { case "2/3": return 3.15; case "4/5": return 2.75; case "5/6": return 2.70; case "8/9": return 2.60; case "9/10": return 2.57; default: return 2.85; }
        }
        static double[] Gamma32(string fec)
        {
            switch (fec) { case "4/5": return new[] { 2.72, 4.87 }; case "5/6": return new[] { 2.64, 4.64 }; case "8/9": return new[] { 2.54, 4.33 }; case "9/10": return new[] { 2.53, 4.30 }; default: return new[] { 2.84, 5.27 }; }
        }

        static void Ring(List<double[]> l, int n, double r, double off)
        {
            for (int i = 0; i < n; i++) { double a = off + 2 * Math.PI * i / n; l.Add(new[] { r * Math.Cos(a), r * Math.Sin(a) }); }
        }

        // Ortalama gucu 1 olan yildiz kumesi
        public static double[][] Points(Mod m, string fec)
        {
            var l = new List<double[]>();
            switch (m)
            {
                case Mod.Bpsk: Ring(l, 2, 1, Math.PI / 4); break;
                case Mod.Qpsk: Ring(l, 4, 1, Math.PI / 4); break;
                case Mod.Psk8: Ring(l, 8, 1, 0); break;
                case Mod.Apsk16: Ring(l, 4, 1, Math.PI / 4); Ring(l, 12, Gamma16(fec), Math.PI / 12); break;
                case Mod.Apsk32: { var g = Gamma32(fec); Ring(l, 4, 1, Math.PI / 4); Ring(l, 12, g[0], Math.PI / 12); Ring(l, 16, g[1], 0); break; }
            }
            double p = 0; foreach (var c in l) p += c[0] * c[0] + c[1] * c[1];
            p = Math.Sqrt(p / l.Count);
            foreach (var c in l) { c[0] /= p; c[1] /= p; }
            return l.ToArray();
        }
    }

    // Tek yazarli, tek okuyuculu IQ halkasi
    class IqRing
    {
        readonly float[] re, im; readonly int mask; long count;
        public IqRing(int log2) { int n = 1 << log2; re = new float[n]; im = new float[n]; mask = n - 1; }
        public long Count { get { lock (re) return count; } }

        public void Write(short[] d, int n)
        {
            lock (re) for (int i = 0; i < 2 * n; i += 2) { int p = (int)(count++ & mask); re[p] = d[i] / 32768f; im[p] = d[i + 1] / 32768f; }
        }
        public bool Snapshot(float[] r, float[] q)
        {
            lock (re)
            {
                if (count < r.Length || r.Length > re.Length) return false;
                long s = count - r.Length;
                for (int i = 0; i < r.Length; i++) { int p = (int)((s + i) & mask); r[i] = re[p]; q[i] = im[p]; }
                return true;
            }
        }
        public void Clear() { lock (re) count = 0; }
    }

    class DemodResult
    {
        public double Mer = double.NaN;        // dB
        public double FreqHz = double.NaN;     // nominalden kayma
        public double PhaseErr = double.NaN;   // derece RMS
        public double Phase = double.NaN;      // izlenen tasiyici fazi, derece
        public double LineQ;                   // tasiyici cizgisinin guvenilirligi
        public bool Locked;
        public float[] I, Q;                   // cizim icin noktalar
    }

    class ChannelResult
    {
        public double PowerDb = double.NaN;    // dBFS, kanal bandinda toplam
        public double CnDb = double.NaN;       // sembol hizi bandinda S/N
        public double DensityDb = double.NaN;  // sinyal yogunlugu, dBFS/Hz (gurultu cikarilmis)
        public double CoarseHz;                // agirlik merkezinden kaba kayma
        public bool Present;
    }

    class Analyzer
    {
        public const int NFft = 4096;
        readonly double[] win = new double[NFft], psd = new double[NFft];
        bool have; double winPow;
        public double NoiseDensity;            // guc / Hz
        public double Fs;
        Rrc rrc; double rrcAlpha = -1;

        public Analyzer()
        {
            for (int i = 0; i < NFft; i++)
            {
                double x = 2 * Math.PI * i / NFft;   // Blackman-Harris: guclu beacon yaninda zayif sinyali gosterir
                win[i] = 0.35875 - 0.48829 * Math.Cos(x) + 0.14128 * Math.Cos(2 * x) - 0.01168 * Math.Cos(3 * x);
                winPow += win[i] * win[i];
            }
        }

        public void Reset() { have = false; }
        public double[] Psd { get { return psd; } }   // guc/Hz, -fs/2 .. +fs/2

        public void Spectrum(float[] re, float[] im, double fs, double smooth)
        {
            if (fs != Fs) { have = false; Fs = fs; }
            var acc = new double[NFft]; int seg = 0;
            var a = new double[NFft]; var b = new double[NFft];
            for (int s = 0; s + NFft <= re.Length; s += NFft / 2, seg++)
            {
                for (int i = 0; i < NFft; i++) { a[i] = re[s + i] * win[i]; b[i] = im[s + i] * win[i]; }
                Fft.Run(a, b);
                for (int i = 0; i < NFft; i++) acc[i] += a[i] * a[i] + b[i] * b[i];
            }
            if (seg == 0) return;
            double k = 1.0 / (seg * winPow * fs), w = have ? smooth : 1;
            for (int i = 0; i < NFft; i++)
            {
                double v = acc[(i + NFft / 2) & (NFft - 1)] * k;
                psd[i] += (v - psd[i]) * w;
            }
            have = true;

            // Gurultu tabani: kenarlar haric, yumusatilmis spektrumun alt %7'si
            int lo = NFft * 8 / 100, hi = NFft - lo; const int box = 25;
            var l = new List<double>();
            for (int i = lo; i + box < hi; i += box) { double m = 0; for (int j = 0; j < box; j++) m += psd[i + j]; l.Add(m / box); }
            l.Sort();
            NoiseDensity = Math.Max(l[l.Count * 7 / 100], 1e-30);
        }

        int Bin(double f) { return Math.Max(0, Math.Min(NFft - 1, (int)Math.Round((f / Fs + 0.5) * NFft))); }

        double MeanPsd(double f0, double f1)
        {
            int a = Bin(f0), b = Bin(f1); double s = 0;
            for (int i = a; i <= b; i++) s += psd[i];
            return s / (b - a + 1);
        }

        public bool InSpan(double f, double rs) { return Math.Abs(f) + rs * 0.55 < Fs * 0.46; }

        // Nominal frekans cevresinde kanal olcumu
        public ChannelResult Channel(double f, double rs)
        {
            var r = new ChannelResult();
            if (!have || Math.Abs(f) > Fs * 0.48) return r;
            double fc = f;
            // Kaba merkez: gurultu ustunde kalan spektrumun agirlik merkezi, iki tur
            for (int it = 0; it < 3; it++)
            {
                double half = rs * (it == 0 ? 0.85 : 0.7), sw = 0, sf = 0;
                int a = Bin(fc - half), b = Bin(fc + half);
                for (int i = a; i <= b; i++)
                {
                    double v = psd[i] - NoiseDensity * 1.25;
                    if (v <= 0) continue;
                    sw += v; sf += v * (((double)i / NFft - 0.5) * Fs);
                }
                if (sw <= 0) break;
                double nf = sf / sw;
                if (Math.Abs(nf - f) > rs * 0.6) break;
                fc = nf;
            }
            double d = MeanPsd(fc - rs * 0.3, fc + rs * 0.3);
            double snr = d / NoiseDensity - 1;
            r.CoarseHz = fc - f;
            r.PowerDb = 10 * Math.Log10(Math.Max(MeanPsd(f - rs * 0.6, f + rs * 0.6) * rs * 1.2, 1e-20));
            r.CnDb = snr > 0.01 ? 10 * Math.Log10(snr) : -20;
            r.Present = snr > 0.41;   // > 1.5 dB yukselme
            if (r.Present) r.DensityDb = 10 * Math.Log10(d - NoiseDensity);
            return r;
        }

        // Tam blok demodulasyon: uyumlu suzgec, sembol zamani, tasiyici frekansi ve fazi
        public DemodResult Demod(float[] re, float[] im, double fs, double fNom, double coarse, double rs, double alpha, Mod mod, string fec)
        {
            var res = new DemodResult();
            if (alpha != rrcAlpha) { rrc = new Rrc(alpha); rrcAlpha = alpha; }
            double sps = fs / rs;
            if (sps < 1.25) return res;
            int L = (int)Math.Floor(re.Length / sps) - 2 * Rrc.Span - 2;
            L = Math.Min(L, 2048);
            if (L < 256) return res;
            double fc = fNom + coarse;

            int need = (int)Math.Min(re.Length, Math.Ceiling((L + 2 * Rrc.Span + 2) * sps) + 2);
            var xr = new double[need]; var xi = new double[need];
            double dphi = -2 * Math.PI * fc / fs, cr = 1, ci = 0, dr = Math.Cos(dphi), di = Math.Sin(dphi);
            for (int i = 0; i < need; i++)
            {
                xr[i] = re[i] * cr - im[i] * ci; xi[i] = re[i] * ci + im[i] * cr;
                double t = cr * dr - ci * di; ci = cr * di + ci * dr; cr = t;
                if ((i & 1023) == 1023) { double m = 1 / Math.Sqrt(cr * cr + ci * ci); cr *= m; ci *= m; }
            }

            // Oerder-Meyr sembol zamani (4 ornek/sembol)
            double start = Rrc.Span * sps, sr = 0, si = 0;
            for (int k = 0; k < 4 * L; k++)
            {
                double yr, yi; Filter(xr, xi, start + k * sps / 4, sps, out yr, out yi);
                double p = yr * yr + yi * yi;
                switch (k & 3) { case 0: sr += p; break; case 1: si -= p; break; case 2: sr -= p; break; default: si += p; break; }
            }
            double tau = -Math.Atan2(si, sr) / (2 * Math.PI);
            if (tau < 0) tau += 1;

            var a = new double[L]; var b = new double[L]; double pow = 0;
            for (int k = 0; k < L; k++) { Filter(xr, xi, start + (k + tau) * sps, sps, out a[k], out b[k]); pow += a[k] * a[k] + b[k] * b[k]; }
            pow = Math.Sqrt(pow / L); if (pow <= 0) return res;
            for (int k = 0; k < L; k++) { a[k] /= pow; b[k] /= pow; }

            // M. kuvvet ile modulasyonu kaldir, FFT ile ince frekans
            int M = mod == Mod.Bpsk ? 2 : mod == Mod.Qpsk ? 4 : mod == Mod.Psk8 ? 8 : 12;
            double refAng = mod == Mod.Bpsk ? Math.PI / 2 : mod == Mod.Psk8 ? 0 : Math.PI;
            const int NF = 8192;
            var zr = new double[NF]; var zi = new double[NF]; double zp = 0;
            var pts = Dvb.Points(mod, fec);
            double rMid = 0, rTol = 0;
            if (mod == Mod.Apsk32) { rMid = Math.Sqrt(pts[4][0] * pts[4][0] + pts[4][1] * pts[4][1]); rTol = 0.2; }
            for (int k = 0; k < L; k++)
            {
                double r = Math.Sqrt(a[k] * a[k] + b[k] * b[k]), an = Math.Atan2(b[k], a[k]) * M, w = Math.Min(r, 1.4);
                if (rMid > 0 && Math.Abs(r - rMid) > rTol) w = 0;
                zr[k] = w * Math.Cos(an); zi[k] = w * Math.Sin(an); zp += w * w;
            }
            var fr = (double[])zr.Clone(); var fi = (double[])zi.Clone();
            Fft.Run(fr, fi);
            int pk = 0; double best = -1;
            for (int i = 0; i < NF; i++) { double p = fr[i] * fr[i] + fi[i] * fi[i]; if (p > best) { best = p; pk = i; } }
            res.LineQ = zp > 0 ? best / zp : 0;
            double y0 = Mag(fr, fi, pk - 1), y1 = Mag(fr, fi, pk), y2 = Mag(fr, fi, pk + 1), den = y0 - 2 * y1 + y2;
            double frac = Math.Abs(den) > 1e-12 ? 0.5 * (y0 - y2) / den : 0;
            double bin = pk + frac; if (bin > NF / 2) bin -= NF;
            double fz = bin / NF;                              // M*f, cevrim/sembol
            res.FreqHz = coarse + fz / M * rs;
            res.Locked = res.LineQ > 22;
            if (!res.Locked) return Raw(res, a, b, L);

            double pr = 0, pi = 0;
            for (int k = 0; k < L; k++) { double t = -2 * Math.PI * fz * k, c = Math.Cos(t), s = Math.Sin(t); pr += zr[k] * c - zi[k] * s; pi += zr[k] * s + zi[k] * c; }
            double th = (Math.Atan2(pi, pr) - refAng) / M;

            // APSK'da 30 derecelik belirsizligi en kucuk hatayla coz
            int cand = M == 12 ? 3 : 1; double bestErr = double.MaxValue; double[] sr2 = null, si2 = null; int[] dec = null;
            for (int c = 0; c < cand; c++)
            {
                var ur = new double[L]; var ui = new double[L]; var d = new int[L];
                for (int k = 0; k < L; k++)
                {
                    double t = -(th + c * Math.PI / 6 + 2 * Math.PI * fz / M * k), co = Math.Cos(t), s = Math.Sin(t);
                    ur[k] = a[k] * co - b[k] * s; ui[k] = a[k] * s + b[k] * co;
                }
                double e = 0;
                for (int it = 0; it < 3; it++)
                {
                    double num = 0, dn = 0; e = 0;
                    for (int k = 0; k < L; k++)
                    {
                        int q = Nearest(pts, ur[k], ui[k]); d[k] = q; double ex = ur[k] - pts[q][0], ey = ui[k] - pts[q][1];
                        e += ex * ex + ey * ey; num += ur[k] * pts[q][0] + ui[k] * pts[q][1]; dn += pts[q][0] * pts[q][0] + pts[q][1] * pts[q][1];
                    }
                    double g = num / dn; if (g < 0.2 || double.IsNaN(g)) break;
                    for (int k = 0; k < L; k++) { ur[k] /= g; ui[k] /= g; }
                }
                if (e < bestErr) { bestErr = e; sr2 = ur; si2 = ui; dec = d; }
            }

            // Faz izleme: 64 sembolluk pencereler, aralari dogrusal
            const int W = 64; int nw = L / W; var ph = new double[nw];
            double pe = 0;
            for (int w = 0; w < nw; w++)
            {
                double cR = 0, cI = 0;
                for (int k = w * W; k < (w + 1) * W; k++)
                {
                    double px = pts[dec[k]][0], py = pts[dec[k]][1];
                    double rr = sr2[k] * px + si2[k] * py, ii = si2[k] * px - sr2[k] * py;
                    cR += rr; cI += ii; double an = Math.Atan2(ii, rr); pe += an * an;
                }
                ph[w] = Math.Atan2(cI, cR);
            }
            res.PhaseErr = Math.Sqrt(pe / (nw * W)) * 180 / Math.PI;
            var sm = new double[nw];
            for (int w = 0; w < nw; w++) { double s = 0; int n = 0; for (int j = Math.Max(0, w - 1); j <= Math.Min(nw - 1, w + 1); j++) { s += ph[j]; n++; } sm[w] = s / n; }
            res.Phase = sm[nw - 1] * 180 / Math.PI;

            double err = 0, sig = 0, ax = 0, ax2 = 0; int cnt = nw * W;
            res.I = new float[Math.Min(cnt, 512)]; res.Q = new float[res.I.Length];
            for (int k = 0; k < cnt; k++)
            {
                double pos = (k - W / 2.0) / W; int w0 = (int)Math.Floor(pos); double fw = pos - w0;
                double p0 = sm[Math.Max(0, Math.Min(nw - 1, w0))], p1 = sm[Math.Max(0, Math.Min(nw - 1, w0 + 1))];
                double t = -(p0 + (p1 - p0) * fw), co = Math.Cos(t), s = Math.Sin(t);
                double x = sr2[k] * co - si2[k] * s, y = sr2[k] * s + si2[k] * co;
                int q = Nearest(pts, x, y); double ex = x - pts[q][0], ey = y - pts[q][1];
                err += ex * ex + ey * ey; sig += pts[q][0] * pts[q][0] + pts[q][1] * pts[q][1];
                ax += Math.Abs(x) + Math.Abs(y); ax2 += x * x + y * y;
                if (k < res.I.Length) { res.I[k] = (float)x; res.Q[k] = (float)y; }
            }
            res.Mer = mod == Mod.Qpsk ? QpskMer(ax / (2 * cnt), ax2 / (2 * cnt)) : 10 * Math.Log10(sig / Math.Max(err, 1e-9));
            return res;
        }

        static DemodResult Raw(DemodResult r, double[] a, double[] b, int L)
        {
            int n = Math.Min(512, L); r.I = new float[n]; r.Q = new float[n];
            for (int i = 0; i < n; i++) { r.I[i] = (float)a[i]; r.Q[i] = (float)b[i]; }
            r.FreqHz = double.NaN;
            return r;
        }

        static double Mag(double[] r, double[] i, int k) { k &= r.Length - 1; return Math.Sqrt(r[k] * r[k] + i[k] * i[k]); }

        static int Nearest(double[][] p, double x, double y)
        {
            int b = 0; double bd = double.MaxValue;
            for (int i = 0; i < p.Length; i++) { double dx = x - p[i][0], dy = y - p[i][1], d = dx * dx + dy * dy; if (d < bd) { bd = d; b = i; } }
            return b;
        }

        // Karar yonelimli MER dusuk S/N'de iyimserdir. QPSK'da katlanmis normal dagilimin
        // momentlerinden (E|x|, E x^2) yansiz Es/N0 bulunur.
        static double QpskMer(double m1, double m2)
        {
            double t = m1 * m1 / m2;
            if (t <= 2 / Math.PI + 1e-6) return -5;
            double lo = 0, hi = 300;
            for (int i = 0; i < 60; i++)
            {
                double r = (lo + hi) / 2;
                double e = Math.Sqrt(2 / Math.PI) * Math.Exp(-r * r / 2) + r * Erf(r / Math.Sqrt(2));
                if (e * e / (1 + r * r) < t) lo = r; else hi = r;
            }
            return 20 * Math.Log10(Math.Max(lo, 0.3));
        }

        static double Erf(double x)
        {
            double t = 1 / (1 + 0.3275911 * Math.Abs(x));
            double y = 1 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x);
            return x < 0 ? -y : y;
        }

        void Filter(double[] xr, double[] xi, double u, double sps, out double yr, out double yi)
        {
            int a = Math.Max(0, (int)Math.Ceiling(u - Rrc.Span * sps)), b = Math.Min(xr.Length - 1, (int)Math.Floor(u + Rrc.Span * sps));
            double r = 0, q = 0, inv = 1 / sps, t = (a - u) * inv;
            for (int i = a; i <= b; i++, t += inv) { float h = rrc.At(t); r += xr[i] * h; q += xi[i] * h; }
            yr = r; yi = q;
        }
    }

    // DENEME modu: gercekci yapay transponder. Olcum motoru bunu gercek IQ gibi isler.
    class SimSignal
    {
        public double Freq, Rs, SnrDb, Alpha = 0.2; public Mod Mod = Mod.Qpsk; public string Fec = "3/4";
    }

    class Simulator
    {
        readonly Random rnd = new Random(100);
        readonly Dictionary<double, Rrc> pulses = new Dictionary<double, Rrc>();
        public const double N0 = 1e-10;       // guc/Hz (yaklasik -35 dBFS @ 3 MHz)

        double Gauss()
        {
            double u, v, s;
            do { u = 2 * rnd.NextDouble() - 1; v = 2 * rnd.NextDouble() - 1; s = u * u + v * v; } while (s >= 1 || s == 0);
            return u * Math.Sqrt(-2 * Math.Log(s) / s);
        }

        // phaseNoise: derece/karekok(ms) rastgele yuruyus
        public void Block(float[] re, float[] im, double fs, double center, IList<SimSignal> sigs, double phaseNoise, bool noise = true)
        {
            int n = re.Length; double ns = Math.Sqrt(N0 * fs / 2);
            if (!noise) ns = 0; for (int i = 0; i < n; i++) { re[i] = noise ? (float)(Gauss() * ns) : 0; im[i] = noise ? (float)(Gauss() * ns) : 0; }
            foreach (var s in sigs)
            {
                double f = s.Freq - center; if (Math.Abs(f) - s.Rs * 0.6 > fs / 2) continue;
                Rrc h; if (!pulses.TryGetValue(s.Alpha, out h)) pulses[s.Alpha] = h = new Rrc(s.Alpha);
                bool edge = Math.Abs(f) + s.Rs * 0.6 > fs / 2;   // kenara denk gelen yayinin yalnizca gorunen kismi uretilir
                double inv = s.Rs / fs / (edge ? 2 : 1); const int H = 6, T = 63; int nn = edge ? 2 * n + T : n;
                int ns2 = (int)(nn * inv) + 2 * H + 3; var pts = Dvb.Points(s.Mod, s.Fec);
                var sr = new float[ns2]; var si = new float[ns2];
                for (int k = 0; k < ns2; k++) { var p = pts[rnd.Next(pts.Length)]; sr[k] = (float)p[0]; si[k] = (float)p[1]; }
                double amp = Math.Sqrt(N0 * s.Rs * Math.Pow(10, s.SnrDb / 10)), t = H + rnd.NextDouble();
                double ph = rnd.NextDouble() * 2 * Math.PI, w = 2 * Math.PI * f / fs;
                double pn = phaseNoise * Math.PI / 180 * Math.Sqrt(32 * 1000.0 / fs);
                if (edge)
                {
                    // Iki kat hizda taban bant, alicinin penceresine duseni geciren suzgec, sonra seyreltme ve kaydirma
                    var xr = new float[nn]; var xi = new float[nn]; for (int i = 0; i < nn; i++, t += inv) { int k0 = (int)t - H + 1; double a = 0, b = 0; for (int k = k0; k < k0 + 2 * H; k++) { float g = h.At(t - k); a += sr[k] * g; b += si[k] * g; } xr[i] = (float)a; xi[i] = (float)b; }
                    var hr = new double[T]; var hi = new double[T]; for (int i = 0; i < T; i++) { double z = i - (T - 1) / 2.0, g = (z == 0 ? 0.5 : Math.Sin(Math.PI * z / 2) / (Math.PI * z)) * (0.54 + 0.46 * Math.Cos(2 * Math.PI * z / (T - 1))); hr[i] = g * Math.Cos(w / 2 * z); hi[i] = g * Math.Sin(w / 2 * z); }
                    for (int i = 0; i < n; i++) { double a = 0, b = 0; for (int j = 0; j < T; j++) { double p = xr[2 * i + j], q = xi[2 * i + j]; a += p * hr[j] - q * hi[j]; b += p * hi[j] + q * hr[j]; } double an = w * i + ph, c = Math.Cos(an) * amp, d = Math.Sin(an) * amp; re[i] += (float)(a * c - b * d); im[i] += (float)(a * d + b * c); }
                    continue;
                }
                for (int i = 0; i < n; i++, t += inv)
                {
                    int k0 = (int)t - H + 1; double a = 0, b = 0;
                    for (int k = k0; k < k0 + 2 * H; k++) { float g = h.At(t - k); a += sr[k] * g; b += si[k] * g; }
                    if ((i & 31) == 0 && pn > 0) ph += Gauss() * pn;
                    double an = w * i + ph, c = Math.Cos(an) * amp, d = Math.Sin(an) * amp;
                    re[i] += (float)(a * c - b * d); im[i] += (float)(a * d + b * c);
                }
            }
        }
    }
}
