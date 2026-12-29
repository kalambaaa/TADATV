// Tum band taramasinin ve SSB dinleyicinin sinanmasi: icerigi bilinen yapay band taranir, bulunanlar karsilastirilir.
//   csc /unsafe /r:System.Numerics.dll /out:ScanTest.exe ScanTest.cs ..\src\Scan.cs ..\src\Dsp.cs ..\src\Ts.cs
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Qo100
{
    static class Log { public static void Say(int l, string m) { Console.WriteLine(m); } }
    static class Station { public const double Beacon = 10491.5; }
    static class ScanTest
    {
        static int bad; static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static void Check(string n, bool ok, string d) { if (!ok) bad++; Console.WriteLine((ok ? "GECTI " : "KALDI ") + n + "  " + d); }

        // wb: MHz, kS, C/N dB; nb: MHz, genislik Hz, seviye dB
        static void Sweep(string name, double fs, double lnbKhz, double slope, double hump, double gain, double[][] wb, double[][] nb, bool expectSnap)
        {
            var scan = new BandScan(); var sim = new Simulator(); var an = new Analyzer(); var re = new float[131072]; var im = new float[131072]; var plan = BandScan.Plan(fs); var l = new List<SimSignal>();
            foreach (var s in wb) l.Add(new SimSignal { Freq = s[0] * 1e6 + lnbKhz * 1e3, Rs = s[1] * 1e3, SnrDb = s[2] + hump }); foreach (var s in nb) l.Add(new SimSignal { Freq = s[0] * 1e6 + lnbKhz * 1e3, Rs = s[1], SnrDb = s[2] });
            if (hump > 0) l.Add(new SimSignal { Freq = 10495e6 + lnbKhz * 1e3, Rs = 9.0e6, SnrDb = 10 * Math.Log10(Math.Pow(10, hump / 10) - 1), Alpha = 0.05 });
            for (int turn = 0; turn < 2; turn++)
            {
                for (int k = 0; k < plan.Length; k++)
                {
                    double c = Math.Round(plan[k] * 1e6); var vis = l.FindAll(q => q.Rs < 5e6); sim.Block(re, im, fs, c, vis, 1.2);
                    if (hump > 0) { var r = new Random(k); double a = Math.Sqrt(Simulator.N0 * (Math.Pow(10, hump / 10) - 1) * fs / 2); double e = (10490.5e6 + lnbKhz * 1e3 - c) / fs; for (int i = 0; i < re.Length; i++) { double u = Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * a, v = 2 * Math.PI * r.NextDouble(); if (k > 0) { re[i] += (float)(u * Math.Cos(v)); im[i] += (float)(u * Math.Sin(v)); } } }
                    float g = (float)(gain * Math.Pow(10, slope * (plan[k] - 10495) / 200)); for (int i = 0; i < re.Length; i++) { re[i] = re[i] * g + 0.002f * g; im[i] = im[i] * g; }       // DC tepesi de var
                    an.Reset(); an.Spectrum(re, im, fs, 1); scan.Put(k, plan[k], an.Psd, fs);
                }
                scan.Find();
            }
            var left = new List<Found>(scan.List); string miss = "", worst = ""; double ds = 0, dc = 0;
            foreach (var s in wb)
            {
                var f = left.Find(q => !q.Nb && Math.Abs(q.F - s[0] - lnbKhz / 1e3) < 0.012 + s[1] * 0.06e-3 || !q.Nb && Math.Abs(q.F - s[0]) < 1e-6); if (f == null) { miss += " " + s[0].ToString(Inv) + "/" + s[1]; continue; } left.Remove(f); double e = Math.Abs(f.Sr / s[1] - 1); if (e > ds) { ds = e; worst = s[0].ToString(Inv) + ": " + f.Sr + " kS"; } dc = Math.Max(dc, Math.Abs(f.Cn - s[2])); if (expectSnap && f.F != s[0]) miss += " oturmadi:" + f.F.ToString(Inv);
            }
            foreach (var s in nb) { bool line = s[1] < 1200 || BandScan.Mode(s[0]) != "USB"; var f = left.Find(q => q.Nb && Math.Abs(q.F - (line ? s[0] : s[0] - s[1] / 2e6 - 0.0003) - lnbKhz / 1e3) < 0.0012); if (f == null) miss += " NB" + s[0].ToString(Inv); else left.Remove(f); }
            string extra = ""; foreach (var f in left) extra += " " + f.F.ToString(Inv) + "/" + f.Sr.ToString("0.#", Inv) + "/" + f.Cn.ToString("0.0", Inv);
            Check(name, miss == "" && extra == "" && ds < 0.12 && dc < 1.6, plan.Length + " adim, " + scan.List.Length + " yayin, hiz sapmasi %" + (ds * 100).ToString("0.0", Inv) + " " + worst + ", C/N sapmasi " + dc.ToString("0.0", Inv) + " dB, LNB " + scan.LnbKhz.ToString("0.0", Inv) + " kHz" + (miss == "" ? "" : " | EKSIK" + miss) + (extra == "" ? "" : " | FAZLA" + extra));
        }

        static void Ssb(string name, double fs, double carrier, double tone, bool heard)
        {
            var outp = new List<short>(); double pow = 0; var rx = new SsbRx(d => { for (int i = 0; i < d.Length; i += 4) outp.Add(BitConverter.ToInt16(d, i)); }); rx.Tune(fs, carrier); var rnd = new Random(1); var iq = new short[2 * 32768]; long n = 0;
            for (int b = 0; b < (int)(fs * 3 / 32768); b++) { for (int i = 0; i < 32768; i++, n++) { double a = 2 * Math.PI * ((carrier + tone) * n / fs % 1), g = 60 * Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())), v = 2 * Math.PI * rnd.NextDouble(); iq[2 * i] = (short)(400 * Math.Cos(a) + g * Math.Cos(v)); iq[2 * i + 1] = (short)(400 * Math.Sin(a) + g * Math.Sin(v)); } rx.Feed(iq, 32768); }
            int N = 48000, o = outp.Count - N; double best = 0, bf = 0, tot = 0; for (int i = 0; i < N; i++) { double z = outp[o + i]; tot += z * z; } for (double f = 100; f < 4000; f += 10) { double c = 0, s = 0; for (int i = 0; i < N; i += 1) { double a = 2 * Math.PI * f * i / 48000, z = outp[o + i]; c += z * Math.Cos(a); s += z * Math.Sin(a); } double p = (c * c + s * s) * 2 / N; if (p > best) { best = p; bf = f; } } pow = best / tot;
            double secs = outp.Count / 48000.0; Check(name, Math.Abs(secs - 3) < 0.12 && (heard ? Math.Abs(bf - Math.Abs(tone)) < 11 && pow > 0.7 : pow < 0.2), "ses " + secs.ToString("0.00", Inv) + " s, en guclu ton " + bf + " Hz, payi %" + (pow * 100).ToString("0", Inv));
        }

        static int Main()
        {
            var wb = new[] { new[]{10491.5,1500,11}, new[]{10493.25,1000,10.0}, new[]{10495.25,500,7}, new[]{10496.75,333,8.5}, new[]{10497.25,333,4.0}, new[]{10498.25,250,9}, new[]{10498.75,125,8}, new[]{10499.0,66,10}, new[]{10499.25,33,9} }; var full = new List<double[]> { new[]{10491.5,1500,11.0} }; for (int i = 0; i < 14; i++) full.Add(new[] { 10492.75 + i * 0.5, 333, 5.0 + i % 5 });
            var nb = new[] { new[]{10489.5,60,33.0}, new[]{10489.528,60,24}, new[]{10489.5735,500,17}, new[]{10489.612,2300,12}, new[]{10489.6633,2300,17}, new[]{10489.75,700,24}, new[]{10489.8113,2300,20}, new[]{10489.947,2300,11}, new[]{10489.9935,2400,18}, new[]{10489.9999,60,31} }; var none = new double[0][];
            Action[] t = {
                () => Sweep("olagan band, 2,5 MS/s", 2.5e6, 0, 0, 0, 1, wb, nb, true), () => Sweep("RTL-SDR, 2,4 MS/s", 2.4e6, 0, 0, 0, 1, wb, nb, true), () => Sweep("2,1 MS/s", 2.1e6, 0, 0, 0, 1, wb, none, true), () => Sweep("10 MS/s", 10e6, 0, 0, 0, 1, wb, none, true),
                () => Sweep("LNB +7,3 kHz", 2.5e6, 7.3, 0, 0, 1, wb, none, false), () => Sweep("LNB -38 kHz", 2.5e6, -38, 0, 0, 1, wb, none, false), () => Sweep("kazanc egimi 0,3 dB/MHz", 2.5e6, 0, 0.3, 0, 5, wb, nb, true), () => Sweep("transponder gurultusu +2 dB", 2.5e6, 0, 0, 2, 1, wb, none, true),
                () => Sweep("dolu band: 14 kanal", 2.5e6, 0, 0, 0, 1, full.ToArray(), none, true), () => Sweep("bos band", 2.5e6, 0, 0, 0, 1, none, none, true), () => Sweep("bos band, transponder gurultusu", 2.5e6, 0, 0.3, 2, 1, none, none, true),
                () => Ssb("SSB: ust yan bant 1000 Hz", 2.5e6, -640000, 1000, true), () => Ssb("SSB: 2400 Hz, 2,4 MS/s", 2.4e6, 412300, 2400, true), () => Ssb("SSB: alt yan bant bastirilir", 2.5e6, -640000, -1000, false), () => Ssb("SSB: 3500 Hz suzulur", 2.5e6, -640000, 3500, false) };
            System.Threading.Tasks.Parallel.ForEach(t, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 6 }, a => a()); Console.WriteLine(bad == 0 ? "HEPSI GECTI" : bad + " KALDI"); return bad;
        }
    }
}
