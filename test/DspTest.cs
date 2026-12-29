// Olcum motoru sinamasi: gercegi bilinen sinyallerle karsilastirir. Kullanim: DspTest.exe [dosya.sdriq] [dosya.ts]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Qo100
{
    static class Log { public static void Say(int l, string m) { Console.WriteLine(m); } }
    static class DspTest
    {
        static int fails;
        static void Check(string name, double got, double want, double tol)
        {
            bool ok = Math.Abs(got - want) <= tol; if (!ok) fails++;
            Console.WriteLine("{0} {1,-46} olculen {2,9:0.00}  gercek {3,9:0.00}  (+-{4})", ok ? "GECTI" : "KALDI", name, got, want, tol);
        }

        static void Main(string[] a)
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            Check("DVB-S2 hizi 1500k QPSK 4/5 (SDRangel)", Dvb.Rate(1.5e6, 1, "4/5"), 2380794, 1);
            Check("DVB-S2 hizi 333k QPSK 3/4 (SDRangel)", Dvb.Rate(333e3, 1, "3/4"), 495329, 1);

            Case("1500k QPSK 12 dB", 3e6, 0, 1.5e6, Mod.Qpsk, "4/5", 12, 4200, 65536);
            Case("1500k QPSK 6 dB", 3e6, 0, 1.5e6, Mod.Qpsk, "4/5", 6, -23000, 65536);
            Case("333k QPSK 8 dB, ofset 700k", 2.997e6, 7e5, 333e3, Mod.Qpsk, "3/4", 8, 11000, 65536);
            Case("333k QPSK 3 dB", 2.997e6, 3e5, 333e3, Mod.Qpsk, "1/2", 3, 2500, 65536);
            Case("125k QPSK 10 dB", 3e6, 5e5, 125e3, Mod.Qpsk, "3/4", 10, -6000, 65536);
            Case("33k QPSK 12 dB", 2.97e6, 5e5, 33e3, Mod.Qpsk, "3/4", 12, 1500, 131072);
            Case("500k 8PSK 14 dB", 3e6, 4e5, 500e3, Mod.Psk8, "3/4", 14, 5000, 65536);
            Case("333k 16APSK 17 dB", 2.997e6, 4e5, 333e3, Mod.Apsk16, "3/4", 17, -3000, 65536);
            Case("333k 32APSK 21 dB", 2.997e6, 4e5, 333e3, Mod.Apsk32, "3/4", 21, 2000, 65536);
            PhaseCase(); NoSignal(); BeaconRelative();
            if (a.Length > 0 && File.Exists(a[0])) RealFile(a[0]);
            if (a.Length > 1 && File.Exists(a[1])) RealTs(a[1]);
            Console.WriteLine(fails == 0 ? "\nTUM SINAMALAR GECTI" : "\n" + fails + " SINAMA KALDI");
            Environment.Exit(fails);
        }

        static void Case(string name, double fs, double f, double rs, Mod m, string fec, double snr, double df, int n)
        {
            var sim = new Simulator(); var an = new Analyzer(); var re = new float[n]; var im = new float[n];
            var sig = new List<SimSignal> { new SimSignal { Freq = f + df, Rs = rs, SnrDb = snr, Mod = m, Fec = fec } };
            double mer = 0, dfm = 0, cn = 0; int ok = 0, tot = 12; long ms = 0;
            for (int i = 0; i < tot; i++)
            {
                sim.Block(re, im, fs, 0, sig, 0); var sw = Stopwatch.StartNew(); an.Spectrum(re, im, fs, 0.3); var c = an.Channel(f, rs);
                var d = an.Demod(re, im, fs, f, c.CoarseHz, rs, 0.2, m, fec); ms += sw.ElapsedMilliseconds;
                if (d.Locked) { ok++; mer += d.Mer; dfm += d.FreqHz; }
                cn = c.CnDb;
            }
            Console.WriteLine("-- {0}: kilit {1}/{2}, {3} ms/blok", name, ok, tot, ms / tot);
            if (ok < tot - 1) { fails++; Console.WriteLine("KALDI kilit orani"); if (ok == 0) return; }
            Check("MER (dB)", mer / ok, snr, snr > 15 ? 1.5 : 0.8); Check("Frekans kaymasi (Hz)", dfm / ok, df, rs * 0.0005 + 20); Check("C/N (dB)", cn, snr, 1.5);
        }

        static void PhaseCase()
        {
            // Yalniz gurultuden gelen beklenen faz hatasi: 1/sqrt(2 SNR) rad
            var sim = new Simulator(); var an = new Analyzer(); var re = new float[65536]; var im = new float[65536]; double p = 0; int n = 10;
            var sig = new List<SimSignal> { new SimSignal { Freq = 0, Rs = 1e6, SnrDb = 20 } };
            for (int i = 0; i < n; i++) { sim.Block(re, im, 3e6, 0, sig, 0); an.Spectrum(re, im, 3e6, 0.3); var c = an.Channel(0, 1e6); p += an.Demod(re, im, 3e6, 0, c.CoarseHz, 1e6, 0.2, Mod.Qpsk, "3/4").PhaseErr; }
            Console.WriteLine("-- faz hatasi"); Check("Faz hatasi @20 dB (derece RMS)", p / n, 180 / Math.PI / Math.Sqrt(2 * 100), 0.6);
        }

        static void NoSignal()
        {
            var sim = new Simulator(); var an = new Analyzer(); var re = new float[65536]; var im = new float[65536]; int falseLock = 0, present = 0;
            for (int i = 0; i < 40; i++) { sim.Block(re, im, 3e6, 0, new List<SimSignal>(), 0); an.Spectrum(re, im, 3e6, 0.3); var c = an.Channel(0, 333e3); if (c.Present) present++; if (an.Demod(re, im, 3e6, 0, c.CoarseHz, 333e3, 0.2, Mod.Qpsk, "3/4").Locked) falseLock++; }
            Console.WriteLine("-- bos bant"); Check("Yanlis kilit (40 blokta)", falseLock, 0, 0); Check("Yanlis sinyal (40 blokta)", present, 0, 0);
        }

        static void BeaconRelative()
        {
            var sim = new Simulator(); var an = new Analyzer(); var re = new float[65536]; var im = new float[65536];
            var sig = new List<SimSignal> { new SimSignal { Freq = -9e5, Rs = 1.5e6, SnrDb = 10 }, new SimSignal { Freq = 4e5, Rs = 333e3, SnrDb = 7 } };
            for (int i = 0; i < 12; i++) { sim.Block(re, im, 4e6, 0, sig, 0); an.Spectrum(re, im, 4e6, 0.3); }
            Console.WriteLine("-- beacon'a gore yogunluk"); Check("Sinyal - beacon (dB)", an.Channel(4e5, 333e3).DensityDb - an.Channel(-9e5, 1.5e6).DensityDb, -3, 0.6);
        }

        static void RealFile(string path)
        {
            using (var fs = File.OpenRead(path))
            {
                var h = new byte[32]; fs.Read(h, 0, 32); double rate = BitConverter.ToUInt32(h, 0);
                fs.Seek(32 + 4L * (long)rate * 4, SeekOrigin.Begin);   // FileOutput ilk ~2 saniyeyi bos yazar
                var b = new byte[65536 * 4]; fs.Read(b, 0, b.Length);
                var re = new float[65536]; var im = new float[65536];
                for (int i = 0; i < 65536; i++) { re[i] = BitConverter.ToInt16(b, i * 4) / 32768f; im[i] = BitConverter.ToInt16(b, i * 4 + 2) / 32768f; }
                Console.WriteLine("-- SDRangel DVB-S2 dosyasi, " + rate + " ornek/s, merkez " + BitConverter.ToUInt64(h, 4));
                var an = new Analyzer(); an.Spectrum(re, im, rate, 1); var c = an.Channel(0, 1.5e6); var d = an.Demod(re, im, rate, 0, c.CoarseHz, 1.5e6, 0.2, Mod.Qpsk, "4/5");
                Console.WriteLine("   guc {0:0.0} dBFS, MER {1:0.0} dB, faz {2:0.0} der, Q {3:0}", c.PowerDb, d.Mer, d.PhaseErr, d.LineQ);
                Check("Frekans kaymasi (Hz)", d.FreqHz, 0, 50); Check("Temiz sinyalde MER > 18", d.Mer > 18 ? 1 : 0, 1, 0);
            }
        }

        static void RealTs(string path)
        {
            var t = new TsAnalyzer(); var b = File.ReadAllBytes(path); t.Feed(b, 0, b.Length / 188 * 188);
            Console.WriteLine("-- TS: servis '{0}' saglayici '{1}' {2}/{3}, {4} paket, {5} hata", t.Service, t.Provider, t.VideoCodec, t.AudioCodec, t.TotalPackets, t.TotalErrors);
            Check("Servis adi okundu", t.Service == "TA1TEST" ? 1 : 0, 1, 0); Check("Kodekler", t.VideoCodec == "H.264" && t.AudioCodec == "AAC" ? 1 : 0, 1, 0);
        }
    }
}
