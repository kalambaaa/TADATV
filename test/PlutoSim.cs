// PlutoSDR + QO-100 benzetimi: iiod metin protokolunu konusur. Radyo olmadan suruculerin ve yayin guvenliginin sinanmasi icin.
//   PlutoSim ldpc.txt beacon.ts [port] [lnbKaymaHz]      sunucu; veriye iliskin yazmalari ekrana basar
//   PlutoSim denetle libiio.dll                          ayni sunucuyu Analog Devices'in kendi kitapligiyla yoklar
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Qo100
{
    static class Log { public static void Say(int l, string m) { Console.WriteLine(m); } }
    static class PlutoSim
    {
        const string Phy = "iio:device0", Dac = "iio:device2", Adc = "iio:device3"; static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Dictionary<string, string> at = new Dictionary<string, string>(); static readonly object sync = new object(); static readonly Stopwatch clock = Stopwatch.StartNew();
        static double fs = 1e6, lnb; static long t0; static int stRx, stTx; static byte[] ts; static int tp; static string xml;
        static double V(string k) { string s; lock (at) s = at[k]; int i = s.IndexOf(' '); return double.Parse(i > 0 ? s.Substring(0, i) : s, Inv); }
        static long Now() { return (long)((clock.ElapsedTicks - t0) * fs / Stopwatch.Frequency); }

        static int Main(string[] a)
        {
            if (a[0] == "denetle") return Reference(a[1]);
            Ldpc.TableFile = a[0]; ts = File.ReadAllBytes(a[1]); int port = a.Length > 2 ? int.Parse(a[2]) : 30431; lnb = a.Length > 3 ? double.Parse(a[3], Inv) : 12000; cap = a.Length > 4 ? double.Parse(a[4], Inv) * 1e6 : 0; plain = a.Length > 5 && a[5] == "sade"; timeBeginPeriod(1); Build(); var l = new TcpListener(IPAddress.Loopback, port); l.Start(); Say("hazir " + port);
            while (true) { var c = l.AcceptTcpClient(); new Thread(() => { try { new Client(c).Run(); } catch (IOException) { } catch (SocketException) { } catch (ObjectDisposedException) { } catch (Exception ex) { Say("HATA " + ex); } finally { c.Close(); } }) { IsBackground = true }.Start(); }
        }
        static void Say(string s) { lock (sync) { Console.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff ") + s); Console.Out.Flush(); } }

        static void Build()
        {
            var x = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><!DOCTYPE context [<!ELEMENT context (device | context-attribute)*><!ELEMENT context-attribute EMPTY><!ELEMENT device (channel | attribute | debug-attribute | buffer-attribute)*><!ELEMENT channel (scan-element?, attribute*)><!ELEMENT attribute EMPTY><!ELEMENT scan-element EMPTY><!ELEMENT debug-attribute EMPTY><!ELEMENT buffer-attribute EMPTY><!ATTLIST context name CDATA #REQUIRED description CDATA #IMPLIED><!ATTLIST context-attribute name CDATA #REQUIRED value CDATA #REQUIRED><!ATTLIST device id CDATA #REQUIRED name CDATA #IMPLIED><!ATTLIST channel id CDATA #REQUIRED type (input|output) #REQUIRED name CDATA #IMPLIED><!ATTLIST scan-element index CDATA #REQUIRED format CDATA #REQUIRED scale CDATA #IMPLIED><!ATTLIST attribute name CDATA #REQUIRED filename CDATA #IMPLIED><!ATTLIST debug-attribute name CDATA #REQUIRED><!ATTLIST buffer-attribute name CDATA #REQUIRED>]><context name=\"network\" description=\"Benzetim\" ><context-attribute name=\"hw_model\" value=\"Analog Devices PlutoSDR Rev.B\" /><context-attribute name=\"hw_serial\" value=\"benzetim\" /><context-attribute name=\"fw_version\" value=\"v0.35\" />");
            Action<string, string> dev = (id, n) => x.Append("<device id=\"" + id + "\" name=\"" + n + "\" >");
            Action<string, string, string, string, string> ch = (d, id, dir, extra, list) => { x.Append("<channel id=\"" + id + "\" type=\"" + dir + "\" >" + extra); foreach (var kv in list.Split(';')) { var p = kv.Split('='); x.Append("<attribute name=\"" + p[0] + "\" filename=\"" + (dir == "input" ? "in_" : "out_") + id + "_" + p[0] + "\" />"); at[d + (dir == "input" ? " INPUT " : " OUTPUT ") + id + " " + p[0]] = p[1]; } x.Append("</channel>"); };
            // Acilis durumu bilerek kotu: FIR acik ve hiz dusuk (baska program birakmis), TX osilatoru acik
            dev(Phy, "ad9361-phy"); x.Append("<attribute name=\"filter_fir_config\" />"); at[Phy + " filter_fir_config"] = "FIR Rx: 0,0 Tx: 0,0"; ch(Phy, "altvoltage1", "output", "", "frequency=2450000000;powerdown=0"); ch(Phy, "voltage0", "input", "", "bb_dc_offset_tracking_en=1;filter_fir_en=1;gain_control_mode=slow_attack;hardwaregain=71.000000 dB;quadrature_tracking_en=1;rf_bandwidth=18000000;rf_dc_offset_tracking_en=1;rf_port_select=A_BALANCED;sampling_frequency=1000000");
            ch(Phy, "altvoltage0", "output", "", "frequency=2400000000;powerdown=0"); ch(Phy, "temp0", "input", "", "input=41250"); ch(Phy, "voltage0", "output", "", "hardwaregain=-10.000000 dB;rf_bandwidth=18000000;rf_port_select=A;sampling_frequency=1000000"); ch(Phy, "out", "input", "", "voltage_filter_fir_en=1"); x.Append("<debug-attribute name=\"direct_reg_access\" /></device>");
            dev(Dac, "cf-ad9361-dds-core-lpc"); for (int i = 0; i < 2; i++) ch(Dac, "voltage" + i, "output", "<scan-element index=\"" + i + "\" format=\"le:S16/16&gt;&gt;0\" />", "calibphase=1.0"); for (int i = 0; i < 4; i++) ch(Dac, "altvoltage" + i, "output", "", "frequency=1000000;raw=1;scale=0.250000"); x.Append("<buffer-attribute name=\"length_align_bytes\" /><debug-attribute name=\"direct_reg_access\" /></device>");
            dev(Adc, "cf-ad9361-lpc"); for (int i = 0; i < 2; i++) ch(Adc, "voltage" + i, "input", "<scan-element index=\"" + i + "\" format=\"le:S12/16&gt;&gt;0\" />", "calibbias=0"); x.Append("<buffer-attribute name=\"length_align_bytes\" /><debug-attribute name=\"direct_reg_access\" /></device></context>"); xml = x.ToString();
        }

        static int Set(string k, string v)
        {
            lock (at)
            {
                if (!at.ContainsKey(k)) return -2; double n; double.TryParse(v.Split(' ')[0], NumberStyles.Float, Inv, out n);
                if (k.EndsWith("filter_fir_config")) { var q = v.TrimEnd('\n').Split('\n'); bool ok = q.Length == 130 && q[0] == "RX 3 GAIN -6 DEC 4" && q[1] == "TX 3 GAIN 0 INT 4" && q[2] == "-15,-15" && q[65] == "15921,15921" && q[129] == "-15,-15" && at[Phy + " INPUT out voltage_filter_fir_en"] == "0"; Say("FIR ayari " + q.Length + " satir " + (ok ? "uygun" : "BOZUK")); if (!ok) return -22; return v.Length; }
                if (k.EndsWith("sampling_frequency")) { if (n > 61440000 || n < (at[Phy + " INPUT out voltage_filter_fir_en"] == "1" ? 520833 : 2083333)) return -22; at[Phy + " INPUT voltage0 sampling_frequency"] = at[Phy + " OUTPUT voltage0 sampling_frequency"] = v; lock (sync) { epoch++; fs = n; t0 = clock.ElapsedTicks; rxPos = 0; txPos = 0; Array.Clear(air, 0, air.Length); bcn = null; } Say("hiz " + v); return v.Length; }
                if (k.EndsWith("fir_en") && v == "0" && fs < 2083333) return -22; if (k.EndsWith("OUTPUT voltage0 hardwaregain")) { if (n > 0 || n < -89.75) return -22; Say("TX zayiflatma " + v); v += " dB"; } if (k.EndsWith("INPUT voltage0 hardwaregain")) { if (at[Phy + " INPUT voltage0 gain_control_mode"] != "manual" || n > 73 || n < -1) return -22; v += " dB"; }
                if (k.EndsWith("altvoltage1 powerdown")) Say("TX osilator " + (v == "1" ? "KAPALI" : "ACIK")); if (k.EndsWith("altvoltage1 frequency")) Say("TX frekans " + v); if (k.EndsWith("fir_en")) Say("FIR " + v); at[k] = v; return v.Length;
            }
        }

        // Ag baglantisi: iki yonun toplam bayt hizi ve komut basina gidis donus gecikmesi
        [DllImport("winmm")] static extern uint timeBeginPeriod(uint ms); static double cap; static long busy; static volatile int epoch; static long Ready(long pos) { lock (sync) return t0 + (long)(pos / fs * Stopwatch.Frequency); } static void Wire(int bytes, long ready) { if (cap <= 0) return; long until; lock (sync) { busy = Math.Max(busy, ready) + (long)(bytes / cap * Stopwatch.Frequency); until = busy; } while (clock.ElapsedTicks < until) Thread.Sleep(1); }

        // Banttaki obur yayinlar: genis bant (MHz, kS, dB) ve dar bant (MHz, Hz, dB); sonuncusu surekli ton (SSB dinleyici icin)
        static bool plain; static readonly double[][] others = { new[]{10493.25,1000e3,9}, new[]{10495.25,500e3,7}, new[]{10496.75,333e3,8}, new[]{10498.25,333e3,6}, new[]{10499.0,125e3,9}, new[]{10489.5003,60,33}, new[]{10489.612,2300,14}, new[]{10489.7213,2300,18}, new[]{10489.8113,2300,20}, new[]{10489.9997,60,31} };
        // Her merkez frekansi icin bir kez uretilip dondurulur: gercek zamana yetissin. Kenarda kalan beacon da buradan gelir
        static readonly Simulator sim = new Simulator(); const int Loop = 1 << 18; static readonly Dictionary<string, float[]> made = new Dictionary<string, float[]>(); const double Tone = 10489.671; static double phS;
        static float[] Others(double f, double lo, bool beacon)
        {
            string key = f + "|" + lo + "|" + beacon; float[] o; if (made.TryGetValue(key, out o)) return o; var l = new List<SimSignal>(); if (!plain) foreach (var s in others) { double z = s[0] * 1e6 - 9750e6 + lnb; if (Math.Abs(z - lo) - s[1] * 0.6 < f / 2) l.Add(new SimSignal { Freq = z, Rs = s[1], SnrDb = s[2] }); } if (beacon) l.Add(new SimSignal { Freq = 741.5e6 + lnb, Rs = 1500e3, SnrDb = 11 });
            var a = new float[Loop]; var b = new float[Loop]; sim.Block(a, b, f, lo, l, 0, false); o = new float[2 * Loop]; for (int i = 0; i < Loop; i++) { o[2 * i] = a[i]; o[2 * i + 1] = b[i]; } if (made.Count > 40) made.Clear(); made[key] = o; return o;
        }
        // ---- hava ----
        static readonly short[] air = new short[1 << 23]; const int Mask = (1 << 22) - 1; static long rxPos, txPos; static Dvbs2Tx bcn; static double phB, phT; static float[] noise; static int np;
        static void RxBlock(byte[] o, int n, long s)
        {
            Dvbs2Tx b; double f; lock (sync) { f = fs; b = bcn; if (b == null) b = bcn = new Dvbs2Tx(Mod.Qpsk, "4/5", 1500e3, 0.2, f < 2.18e6 ? 2.4e6 : f); }
            while (b.Queued < 700) { int k = Math.Min(18800, ts.Length - tp); b.Put(ts, tp, k); tp += k; if (tp >= ts.Length) tp = 0; } var bs = new short[2 * n]; b.Read(bs, n);
            if (noise == null) { var r = new Random(5); noise = new float[1 << 20]; for (int i = 0; i < noise.Length; i++) noise[i] = (float)(Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble())); }
            // Gurultu yogunlugu birim; beacon Es/N0 11 dB; kendi sinyalimiz 20 dB zayiflatmada beacon yogunlugunda
            double lo = V(Phy + " OUTPUT altvoltage0 frequency"), up = V(Phy + " OUTPUT altvoltage1 frequency"), g = 2047 * Math.Pow(10, (V(Phy + " INPUT voltage0 hardwaregain") - 40) / 20) * 0.004 * Math.Sqrt(f / 2.5e6), sn = g / Math.Sqrt(2), gb = g * Math.Sqrt(Math.Pow(10, 1.1) * 1500e3 / f) / Dvbs2Tx.Level / 32768;
            bool on = V(Phy + " OUTPUT altvoltage1 powerdown") == 0; double att = -V(Phy + " OUTPUT voltage0 hardwaregain"), gt = on ? g * Math.Sqrt(Math.Pow(10, 1.1 + (20 - att) / 10) * 333e3 / f) / Dvbs2Tx.Level / 32768 : 0, leak = on ? gt * 60 : 0;
            double wb = 2 * Math.PI * (741.5e6 + lnb - lo) / f, wt = 2 * Math.PI * (up + 8089.5e6 - 9750e6 + lnb - lo) / f; bool vis = Math.Abs(wt) < Math.PI, near = Math.Abs(741.5e6 + lnb - lo) - 9e5 < f / 2, bv = Math.Abs(741.5e6 + lnb - lo) + 9e5 < f / 2; var ot = Others(f, lo, near && !bv); double go = g / Math.Sqrt(Simulator.N0 * f), wS = 2 * Math.PI * (Tone * 1e6 - 9750e6 + lnb - lo) / f, am = Math.Abs(wS) < 3 ? Math.Sqrt(Simulator.N0 * 1000 * 100) * go : 0, cs = Math.Cos(phS), ss = Math.Sin(phS), cws = Math.Cos(wS), sws = Math.Sin(wS); int delay = (int)(0.25 * f), q = np = (np + 7919 * 13) & 1048575;
            double cb = Math.Cos(phB), sb = Math.Sin(phB), ct = Math.Cos(phT), st = Math.Sin(phT), cwb = Math.Cos(wb), swb = Math.Sin(wb), cwt = Math.Cos(wt), swt = Math.Sin(wt);
            for (int i = 0; i < n; i++)
            {
                double x = sn * noise[(q + 2 * i) & 1048575], y = sn * noise[(q + 2 * i + 1) & 1048575], c; if (bv) { double u = bs[2 * i] * gb, v = bs[2 * i + 1] * gb; x += u * cb - v * sb; y += u * sb + v * cb; } c = cb * cwb - sb * swb; sb = sb * cwb + cb * swb; cb = c;
                { int k = (int)((s + i) & (Loop - 1)) * 2; x += ot[k] * go + cs * am; y += ot[k + 1] * go + ss * am; c = cs * cws - ss * sws; ss = ss * cws + cs * sws; cs = c; }
                long t = s + i - delay; if (t >= 0) { int p = (int)(t & Mask) * 2; double u = air[p] * gt + leak, v = air[p + 1] * gt; air[p] = air[p + 1] = 0; if (vis) { x += u * ct - v * st; y += u * st + v * ct; } } c = ct * cwt - st * swt; st = st * cwt + ct * swt; ct = c;
                int I = (int)Math.Round(Math.Max(-2048, Math.Min(2047, x))), Q = (int)Math.Round(Math.Max(-2048, Math.Min(2047, y))); o[4 * i] = (byte)I; o[4 * i + 1] = (byte)(I >> 8); o[4 * i + 2] = (byte)Q; o[4 * i + 3] = (byte)(Q >> 8);
            }
            phS = Math.Atan2(ss, cs); phB = Math.Atan2(sb, cb); phT = Math.Atan2(st, ct);
        }

        class Client
        {
            readonly TcpClient c; readonly NetworkStream s; readonly BufferedStream r; readonly Dictionary<string, int> open = new Dictionary<string, int>(), count = new Dictionary<string, int>(); static readonly Dictionary<string, uint> reg = new Dictionary<string, uint>();
            public Client(TcpClient c) { this.c = c; c.NoDelay = true; s = c.GetStream(); r = new BufferedStream(s, 1 << 17); }
            string Line() { var b = new StringBuilder(); int ch; while ((ch = r.ReadByte()) != '\n') { if (ch < 0) throw new IOException(); if (ch != '\r') b.Append((char)ch); } return b.ToString(); }
            byte[] Data(int n) { var d = new byte[n]; int o = 0; while (o < n) { int k = r.Read(d, o, n - o); if (k <= 0) throw new IOException(); o += k; } return d; }
            void Out(string t) { var d = Encoding.ASCII.GetBytes(t); s.Write(d, 0, d.Length); } void Ret(int v) { Out(v + "\n"); }

            public void Run()
            {
                try
                {
                    while (true)
                    {
                        string l = Line(); if (l == "") continue; var p = l.Split(' '); string dv = p.Length > 1 ? p[1] : "";
                        switch (p[0])
                        {
                            case "VERSION": Out("0.23.92d6a35\n"); break;
                            case "PRINT": Out(xml.Length + "\n" + xml + "\n"); break;
                            case "TIMEOUT": Ret(0); break;
                            case "EXIT": return;
                            case "SET": count[dv] = int.Parse(p[3]); Ret(0); break;
                            case "READ":
                                {
                                    string k = l.Substring(5), v; if (k.EndsWith("DEBUG direct_reg_access")) { uint x; reg.TryGetValue(dv, out x); v = "0x" + (x == 0x80000088 ? (dv == Adc ? stRx : stTx) : 0).ToString("X"); } else lock (at) if (!at.TryGetValue(k, out v)) { Ret(-2); break; }
                                    Out((v.Length + 1) + "\n" + v + "\0\n"); break;
                                }
                            case "WRITE":
                                {
                                    int n = int.Parse(p[p.Length - 1]); string v = Encoding.ASCII.GetString(Data(n)).TrimEnd('\0', '\n'), k = l.Substring(6, l.LastIndexOf(' ') - 6); int e;
                                    if (k.EndsWith("DEBUG direct_reg_access")) { var q = v.Split(' '); uint ad = q[0].StartsWith("0x") ? Convert.ToUInt32(q[0].Substring(2), 16) : (uint)long.Parse(q[0]); lock (reg) reg[dv] = ad; if (q.Length > 1 && ad == 0x80000088) { if (dv == Adc) stRx = 0; else stTx = 0; } e = n; } else e = Set(k, v); Ret(e < 0 ? e : n); break;
                                }
                            case "OPEN": if (p[3] != "00000003") { Ret(-22); break; } open[dv] = int.Parse(p[2]); lock (sync) { if (dv == Adc) rxPos = Now(); else txPos = Now(); } Say("AC " + dv + " " + p[2]); Ret(0); break;
                            case "CLOSE": open.Remove(dv); Say("KAPAT " + dv); Ret(0); break;
                            case "READBUF":
                                {
                                    int n = int.Parse(p[2]), sz; if (!open.TryGetValue(dv, out sz)) { Ret(-9); break; } var o = new byte[n]; int k = n / 4, cnt = count.ContainsKey(dv) ? count[dv] : 4; long pos; lock (sync) { pos = rxPos; long lag = Now() - pos - (long)k * cnt; if (lag > 0) { stRx |= 4; Say("RX TASTI " + lag); pos = Now(); } rxPos = pos + k; }
                                    int ep = epoch; long rd = Ready(pos + k); while (ep == epoch && Now() < pos + k) Thread.Sleep(1); lock (sim) RxBlock(o, k, pos); if (ep == epoch) Wire(n, rd);
                                    int half = n / 8 * 4; Out(half + "\n00000003\n"); s.Write(o, 0, half); Out((n - half) + "\n"); s.Write(o, half, n - half); break;       // parca parca da gelebilir
                                }
                            case "WRITEBUF":
                                {
                                    int n = int.Parse(p[2]), sz; if (!open.TryGetValue(dv, out sz)) { Ret(-9); break; } Ret(0); var d = Data(n); Wire(n, clock.ElapsedTicks); int ep = epoch, k = n / 4, cnt = count.ContainsKey(dv) ? count[dv] : 4; long pos; lock (sync) { pos = txPos; long now = Now(); if (pos < now) { if (pos > 0) { stTx |= 1; under++; } pos = now; } txPos = pos + k; }
                                    for (int i = 0; i < k; i++) { int q = (int)((pos + i) & Mask) * 2; air[q] = (short)(d[4 * i] | d[4 * i + 1] << 8); air[q + 1] = (short)(d[4 * i + 2] | d[4 * i + 3] << 8); }
                                    while (ep == epoch && pos + k - Now() > (long)k * (cnt - 1)) Thread.Sleep(1); Ret(n); break;
                                }
                            default: Say("bilinmeyen: " + l); Ret(-22); break;
                        }
                    }
                }
                finally { foreach (var k in open.Keys) Say("KOPTU " + k + (k == Dac ? " (TX yetismeme " + under + ")" : "")); under = 0; }
            }
            static int under;
        }

        // ---- gercek libiio ile denetim ----
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string f, IntPtr h, uint flags);
        const string L = "libiio.dll"; const CallingConvention C = CallingConvention.Cdecl;
        [DllImport(L, CallingConvention = C)] static extern IntPtr iio_create_network_context(string h);
        [DllImport(L, CallingConvention = C)] static extern IntPtr iio_context_find_device(IntPtr c, string n);
        [DllImport(L, CallingConvention = C)] static extern IntPtr iio_device_find_channel(IntPtr d, string n, [MarshalAs(UnmanagedType.I1)] bool o);
        [DllImport(L, CallingConvention = C)] static extern IntPtr iio_channel_attr_read(IntPtr c, string a, byte[] b, IntPtr n);
        [DllImport(L, CallingConvention = C)] static extern int iio_channel_attr_write_longlong(IntPtr c, string a, long v);
        [DllImport(L, CallingConvention = C)] static extern void iio_channel_enable(IntPtr c);
        [DllImport(L, CallingConvention = C)] static extern int iio_device_set_kernel_buffers_count(IntPtr d, uint n);
        [DllImport(L, CallingConvention = C)] static extern IntPtr iio_device_create_buffer(IntPtr d, IntPtr n, [MarshalAs(UnmanagedType.I1)] bool cyc);
        [DllImport(L, CallingConvention = C)] static extern IntPtr iio_buffer_refill(IntPtr b);
        [DllImport(L, CallingConvention = C)] static extern IntPtr iio_buffer_push(IntPtr b);
        [DllImport(L, CallingConvention = C)] static extern IntPtr iio_buffer_start(IntPtr b);
        [DllImport(L, CallingConvention = C)] static extern void iio_buffer_destroy(IntPtr b);
        [DllImport(L, CallingConvention = C)] static extern int iio_device_reg_read(IntPtr d, uint a, out uint v);
        [DllImport(L, CallingConvention = C)] static extern void iio_context_destroy(IntPtr c);
        static int Reference(string dll)
        {
            if (LoadLibraryEx(dll, IntPtr.Zero, 8) == IntPtr.Zero) { Console.WriteLine("kitaplik yuklenmedi " + Marshal.GetLastWin32Error()); return 2; } var x = iio_create_network_context("127.0.0.1"); Console.WriteLine("baglam " + (x != IntPtr.Zero)); if (x == IntPtr.Zero) return 1;
            IntPtr phy = iio_context_find_device(x, "ad9361-phy"), adc = iio_context_find_device(x, "cf-ad9361-lpc"), dac = iio_context_find_device(x, "cf-ad9361-dds-core-lpc"), rx = iio_device_find_channel(phy, "voltage0", false), lo = iio_device_find_channel(phy, "altvoltage0", true); var b = new byte[64];
            long n = (long)iio_channel_attr_read(rx, "hardwaregain", b, (IntPtr)64); Console.WriteLine("kazanc oku: " + n + " '" + Encoding.ASCII.GetString(b, 0, (int)Math.Max(0, n)).TrimEnd('\0') + "'"); Console.WriteLine("hiz yaz: " + iio_channel_attr_write_longlong(rx, "sampling_frequency", 2500000) + ", LO yaz: " + iio_channel_attr_write_longlong(lo, "frequency", 741500000) + ", gecersiz hiz: " + iio_channel_attr_write_longlong(rx, "sampling_frequency", 100));
            uint v; Console.WriteLine("yazmac: " + iio_device_reg_read(adc, 0x80000088, out v) + " deger " + v); bool ok = n > 0;
            foreach (var d in new[] { adc, dac }) { bool t = d == dac; iio_channel_enable(iio_device_find_channel(d, "voltage0", t)); iio_channel_enable(iio_device_find_channel(d, "voltage1", t)); iio_device_set_kernel_buffers_count(d, 8); var bf = iio_device_create_buffer(d, (IntPtr)32768, false); if (bf == IntPtr.Zero) { Console.WriteLine("tampon acilmadi"); return 1; } var sw = Stopwatch.StartNew(); long tot = 0; double pw = 0; for (int i = 0; i < 40; i++) { long k = (long)(t ? iio_buffer_push(bf) : iio_buffer_refill(bf)); if (k < 0) { Console.WriteLine("hata " + k); ok = false; break; } tot += k; if (!t) { var p = iio_buffer_start(bf); for (int j = 0; j < 2000; j++) { double z = Marshal.ReadInt16(p, j * 2); pw += z * z; } } } Console.WriteLine((t ? "veris " : "alis ") + tot + " bayt, " + (tot / 4 / sw.Elapsed.TotalSeconds / 1e6).ToString("0.00", Inv) + " MS/s" + (t ? "" : ", rms " + Math.Sqrt(pw / 80000).ToString("0", Inv))); iio_buffer_destroy(bf); ok &= tot == 40L * 131072; }
            iio_context_destroy(x); Console.WriteLine(ok ? "GECTI" : "KALDI"); return ok ? 0 : 1;
        }
    }
}
