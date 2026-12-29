// DVB-S2 alici sinamasi.
//   RxTest dosya ldpc.txt kayit.sdriq sembolHizi [ofsetHz] [rolloff]   -> gercek modulatorden gelen dosya
//   RxTest uret  ldpc.txt "QPSK 4/5" kisa(0/1) pilot(0/1) SNRdB [cerceve] -> kendi urettigi cerceveler (kisa/pilot icin)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Qo100
{
    static class Log { public static void Say(int l, string m) { Console.WriteLine("   ! " + m); } }

    static class RxTest
    {
        static int Main(string[] a)
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture; CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture; Ldpc.TableFile = a[1]; if (Environment.GetEnvironmentVariable("IZ") != null) Dvbs2Rx.Trace = z => Console.WriteLine("   " + z); if (a[0] == "ldpc") return LdpcOnly(a); if (a[0] == "mod") return Modulate(a);
            // Cozulen her cercevenin BCH esligini kendi kodlayicimizla yeniden hesaplayip karsilastir
            Dvbs2Rx.OnCode = (f, L) => { var c = Ldpc.Get(f.Fec, f.Short); int kb = f.Kbch(c.K); var b = new byte[c.K]; for (int i = 0; i < kb; i++) b[i] = (byte)(L[i] < 0 ? 1 : 0); Bch.Get(f.Short, c.K - kb).Encode(b, kb); int e = 0; for (int i = kb; i < c.K; i++) if (b[i] != (L[i] < 0 ? 1 : 0)) e++; if (e == 0) Interlocked.Increment(ref bchOk); else Interlocked.Increment(ref bchBad); }; return a[0] == "dosya" ? FromFile(a) : Synth(a);
        }

        static int bchOk, bchBad;
        // kendi modulatorumuz: mod ldpc.txt cikti.sdriq "QPSK 3/4" sembolHizi ornekHizi rolloff girdi.ts saniye pilot kisa
        static int Modulate(string[] a)
        {
            var p = a[3].Split(new[] { (char)32 }); double rs = double.Parse(a[4]), fs = double.Parse(a[5]), al = double.Parse(a[6]), sec = double.Parse(a[8]); var tx = new Dvbs2Tx((Mod)Array.IndexOf(Dvb.ModNames, p[0]), p[1], rs, al, fs, a.Length > 9 && a[9] == "1", a.Length > 10 && a[10] == "1"); var ts = File.ReadAllBytes(a[7]); int tp = 0; long n = (long)(sec * fs); var o = new short[2 * 65536]; var by = new byte[4 * 65536]; var sw = Stopwatch.StartNew(); double pk = -99;
            var re = new double[8192]; var im = new double[8192]; var psd = new double[8192]; int np = 0;
            using (var w = new BinaryWriter(File.Create(a[2])))
            {
                w.Write((uint)fs); w.Write((ulong)741500000); w.Write((ulong)0); w.Write((uint)16); w.Write((uint)0); w.Write((uint)0);
                for (long i = 0; i < n; i += 65536) { while (tx.Queued < 600) { int k = Math.Min(18800, ts.Length - tp); tx.Put(ts, tp, k); tp += k; if (tp >= ts.Length) tp = 0; } tx.Read(o, 65536); pk = Math.Max(pk, tx.PeakDb); Buffer.BlockCopy(o, 0, by, 0, by.Length); w.Write(by); if (i > 0) { for (int k = 0; k < 8192; k++) { double wn = 0.35875 - 0.48829 * Math.Cos(2 * Math.PI * k / 8192) + 0.14128 * Math.Cos(4 * Math.PI * k / 8192) - 0.01168 * Math.Cos(6 * Math.PI * k / 8192); re[k] = o[2 * k] * wn; im[k] = o[2 * k + 1] * wn; } Fft.Run(re, im); for (int k = 0; k < 8192; k++) psd[k] += re[k] * re[k] + im[k] * im[k]; np++; } }
            }
            double inb = 0, wo = 0; int ni = 0; for (int k = 0; k < 8192; k++) { double f = Math.Abs((k < 4096 ? k : k - 8192) * fs / 8192); if (f < rs * (1 - al) / 2 * 0.95) { inb += psd[k]; ni++; } else if (f > rs * (1 + al) / 2 * 1.03) wo = Math.Max(wo, psd[k]); }
            Console.WriteLine("{0,-11} {1} kS rms {2:0.0} tepe {3:0.0} dBFS, bant disi en yuksek {4:0.0} dB, {5:0.0}x gercek zaman", a[3], rs / 1000, tx.RmsDb, pk, 10 * Math.Log10(wo / (inb / ni)), sec / sw.Elapsed.TotalSeconds); return 0;
        }

        // yalniz LDPC: BPSK/QPSK + beyaz gurultu, ideal faz
        static int LdpcOnly(string[] a)
        {
            var c = Ldpc.Get(a[2], a[3] == "1"); var r = new Random(3); var L = new float[c.N]; var w = new float[c.N]; var m = new float[c.Edges]; var b = new byte[c.N]; int fr = 8;
            foreach (var z in a[4].Split(','))
            {
                double sd = Math.Sqrt(Math.Pow(10, -double.Parse(z) / 10)); int ok = 0, it = 0, be = 0; var sw = Stopwatch.StartNew(); double ms = 0;
                for (int k = 0; k < fr; k++) { for (int i = 0; i < c.K; i++) b[i] = (byte)r.Next(2); c.Encode(b); for (int i = 0; i < c.N; i++) L[i] = (float)(2 / (sd * sd) * ((b[i] == 0 ? 1 : -1) + sd * Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble()))); double t0 = sw.Elapsed.TotalMilliseconds; int n = c.Decode(L, w, m, 40); ms += sw.Elapsed.TotalMilliseconds - t0; int e = 0; for (int i = 0; i < c.K; i++) if ((w[i] < 0 ? 1 : 0) != b[i]) e++; be += e; if (n > 0 && e == 0) { ok++; it += n; } }
                Console.WriteLine("LDPC {0} {1} Es/N0 {2} dB: {3}/{4} cerceve, tur {5:0.0}, kalan bilgi biti hatasi {6}, {7:0.0} ms/cerceve", a[3] == "1" ? "kisa" : "normal", a[2], z, ok, fr, ok > 0 ? (double)it / ok : 0, be, ms / fr);
            }
            return 0;
        }

        static int FromFile(string[] a)
        {
            double rs = double.Parse(a[3]), of = a.Length > 4 ? double.Parse(a[4]) : 0, al = a.Length > 5 ? double.Parse(a[5]) : 0.2; var ts = new TsAnalyzer(); long bytes = 0; var rx = new Dvbs2Rx(d => { ts.Feed(d, 0, d.Length); Interlocked.Add(ref bytes, d.Length); }) { Wait = true };
            using (var f = File.OpenRead(a[2]))
            {
                var h = new byte[32]; f.Read(h, 0, 32); double fs = BitConverter.ToUInt32(h, 0); rx.Configure(fs, of, rs, al); var b = new byte[65536 * 4]; int n; long tot = 0; var sw = Stopwatch.StartNew(); string mc = "";
                while ((n = f.Read(b, 0, b.Length) / 4) > 0) { var i = new float[n]; var q = new float[n]; for (int k = 0; k < n; k++) { i[k] = BitConverter.ToInt16(b, 4 * k) / 32768f; q[k] = BitConverter.ToInt16(b, 4 * k + 2) / 32768f; } rx.Feed(i, q); tot += n; if (rx.Current != null) mc = rx.Current.Name; }
                while (rx.Backlog > 0) Thread.Sleep(20); Thread.Sleep(150); if (rx.Current != null) mc = rx.Current.Name; double real = tot / fs, el = sw.Elapsed.TotalSeconds;
                Console.WriteLine("{0,-18} {1,-11} cerceve iyi {2,4} bozuk {3,3} | tur {4,4:0.0} | {5,8} bayt, hata {6}, servis '{7}' {8} | {9:0.0}x gercek zaman | SNR {10:0.0} | BCH ayni {11} farkli {12}", Path.GetFileName(a[2]), mc, rx.FramesOk, rx.FramesBad, rx.Iter, bytes, ts.TotalErrors, ts.Service, ts.VideoCodec, real / el, rx.SnrDb, bchOk, bchBad);
                return rx.FramesOk > 5 && rx.FramesBad <= rx.FramesOk / 20 && ts.Service != "" ? 0 : 1;
            }
        }

        static int Synth(string[] a)
        {
            var f = PlFrame.All[PlFrame.PlsOf(a[2], a[3] == "1", a[4] == "1")]; double snr = double.Parse(a[5]); int nf = a.Length > 6 ? int.Parse(a[6]) : 24; var code = Ldpc.Get(f.Fec, f.Short); if (code == null) { Console.WriteLine(a[2] + " tablo yok"); return 1; }
            var r = new Random(5); int kb = f.Kbch(code.K), dfl = kb - 80; dfl -= dfl % 8; var up = new List<byte>(); int cc = 0; byte crc = 0; long sent = 0; var sI = new List<float>(); var sQ = new List<float>(); int upPos = 0;
            for (int fr = 0; fr < nf + 3; fr++)
            {
                while (up.Count - upPos < dfl / 8 + 400) { var p = new byte[188]; r.NextBytes(p); p[0] = 0x47; p[1] = 1; p[2] = 0; p[3] = (byte)(0x10 | cc); cc = (cc + 1) & 15; byte c = BbParser.Crc(p, 1, 187); p[0] = crc; crc = c; up.AddRange(p); sent++; }
                int sd = (188 - upPos % 188) % 188 * 8; var hd = new byte[10]; hd[0] = 0xF2; hd[2] = 1504 >> 8; hd[3] = 1504 & 255; hd[4] = (byte)(dfl >> 8); hd[5] = (byte)dfl; hd[6] = 0x47; hd[7] = (byte)(sd >> 8); hd[8] = (byte)sd; hd[9] = BbParser.Crc(hd, 0, 9);
                var bits = new byte[code.N]; for (int i = 0; i < 80; i++) bits[i] = (byte)(hd[i >> 3] >> (7 - (i & 7)) & 1); for (int i = 0; i < dfl; i++) bits[80 + i] = (byte)(up[upPos + (i >> 3)] >> (7 - (i & 7)) & 1); upPos += dfl / 8; for (int i = 0; i < kb; i++) bits[i] ^= BbParser.Prbs[i]; code.Encode(bits);
                for (int i = 0; i < 90; i++) { sI.Add(f.HdrI[i]); sQ.Add(f.HdrQ[i]); } int j = 0, nb = Dvb.Bits[(int)f.Mod];
                for (int k = 0; k < f.Len - 90; k++) { double x, y; if (f.Pilots && k % 1476 >= 1440) { x = y = Math.Sqrt(0.5); } else { int v = 0; for (int b = 0; b < nb; b++) v = v << 1 | bits[f.BitPos(j, b)]; x = f.Pts[v][0]; y = f.Pts[v][1]; j++; } switch (PlFrame.Rot[k]) { case 0: sI.Add((float)x); sQ.Add((float)y); break; case 1: sI.Add((float)-y); sQ.Add((float)x); break; case 2: sI.Add((float)-x); sQ.Add((float)-y); break; default: sI.Add((float)y); sQ.Add((float)-x); break; } }
            }
            // Darbe sekillendirme: 2,5 ornek/sembol, 20 ppm saat hatasi, frekans kaymasi, faz gurultusu, beyaz gurultu
            double rs = 1e6, fs = 2.5e6, df = 700; var h = new Rrc(0.2); int n = (int)((sI.Count - 20) * 2.5); var oi = new float[n]; var oq = new float[n]; double amp = 0.2, ns = Math.Sqrt(amp * amp * fs / rs / Math.Pow(10, snr / 10) / 2), ph = 1, step = (rs / fs) * (1 + 20e-6);
            Func<double> gs = () => { double u, v, s; do { u = 2 * r.NextDouble() - 1; v = 2 * r.NextDouble() - 1; s = u * u + v * v; } while (s >= 1 || s == 0); return u * Math.Sqrt(-2 * Math.Log(s) / s); };
            for (int i = 0; i < n; i++) { double t = 8 + i * step; int k0 = (int)t - 7; double x = 0, y = 0; if (k0 + 16 >= sI.Count) break; for (int k = k0; k < k0 + 16; k++) { float g = h.At(t - k); x += sI[k] * g; y += sQ[k] * g; } if (i % 16 == 0) ph += gs() * 0.004; double w = 2 * Math.PI * (df + 3e3) * i / fs + ph, c = Math.Cos(w) * amp, s2 = Math.Sin(w) * amp; oi[i] = (float)(x * c - y * s2 + gs() * ns); oq[i] = (float)(x * s2 + y * c + gs() * ns); }
            long bytes = 0; var ts = new TsAnalyzer(); var rx = new Dvbs2Rx(d => { ts.Feed(d, 0, d.Length); Interlocked.Add(ref bytes, d.Length); }) { Wait = true }; rx.Configure(fs, 3e3, rs, 0.2); var sw = Stopwatch.StartNew(); string mc = "";
            for (int p = 0; p < n; p += 40000) { int m = Math.Min(40000, n - p); var x = new float[m]; var y = new float[m]; Array.Copy(oi, p, x, 0, m); Array.Copy(oq, p, y, 0, m); rx.Feed(x, y); } while (rx.Backlog > 0) Thread.Sleep(20); Thread.Sleep(150); if (rx.Last != null) mc = rx.Last.Name + (rx.Last.Short ? " kisa" : "") + (rx.Last.Pilots ? " pilot" : ""); mc += rx.SnrDb.ToString(" 0.0"); 
            bool ok = rx.FramesOk >= nf - 4 && rx.FramesBad == 0 && ts.TotalErrors == 0; Console.WriteLine("{0} {1,-11}{2,-5}{3,-6} Es/N0 {4,5:0.0} dB (esik {5,5:0.0}) -> {6,-22} iyi {7,3} bozuk {8,2} tur {9,4:0.0} TS {10,5} paket, hata {11}", ok ? "GECTI" : "KALDI", a[2], a[3] == "1" ? " kisa" : "", a[4] == "1" ? " pilot" : "", snr, Dvb.Threshold(a[2].Split(' ')[0], a[2].Split(' ')[1]), mc, rx.FramesOk, rx.FramesBad, rx.Iter, bytes / 188, ts.TotalErrors);
            return ok ? 0 : 1;
        }
    }
}
