// Radyo suruculeri. PlutoSDR ag uzerinden (iiod, TCP 30431) dogrudan surulur; RTL-SDR icin rtlsdr.dll kullanilir.
// IQ dosyasi okuma ve dosyaya yayin, radyo olmadan deneme icindir.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Xml;

namespace Qo100
{
    abstract class RxRadio : IDisposable
    {
        public string Name = ""; public double Fs, Center, Temp = double.NaN; public volatile string Error; public Action<short[], int> OnIq;      // I,Q,I,Q... ve ornek sayisi
        public abstract void Tune(double rate, double center, int gain);
        public abstract void Start();
        public virtual int Check() { return 0; }        // son bakistan beri tasma olduysa 1
        public abstract void Dispose();
    }

    abstract class TxRadio : IDisposable
    {
        public string Name = ""; public double Fs; public volatile string Error;
        public abstract void Prepare(double rate);
        public abstract void Start(Dvbs2Tx m, double up, double att);
        public abstract void SetAtt(double att);
        public virtual int Check() { return 0; }        // son bakistan beri ornek yetismediyse 1
        public abstract void Stop();                    // havayi hemen keser; basaramazsa hata verir
        public virtual void Dispose() { }
    }

    // ---- iiod istemcisi (libiio 0.x metin protokolu) ----
    class Iio : IDisposable
    {
        readonly TcpClient c = new TcpClient(); readonly NetworkStream s; readonly byte[] b = new byte[4096]; int rp, rn;
        public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public Iio(string host, int connectMs = 1500)
        {
            int port = 30431, k = host.IndexOf(':'); if (k > 0) { port = int.Parse(host.Substring(k + 1), Inv); host = host.Substring(0, k); }
            try { var r = c.BeginConnect(host, port, null, null); if (!r.AsyncWaitHandle.WaitOne(connectMs)) throw new IOException("süre doldu"); c.EndConnect(r); }
            catch (Exception ex) { c.Close(); throw new IOException("PlutoSDR'ye bağlanılamadı (" + host + "): " + ex.Message); }
            c.NoDelay = true; c.ReceiveBufferSize = c.SendBufferSize = 1 << 20; s = c.GetStream(); s.ReadTimeout = s.WriteTimeout = 3000;
        }
        public void Dispose() { try { c.Client.LingerState = new LingerOption(true, 0); } catch { } c.Close(); }

        int Fill() { rp = 0; rn = s.Read(b, 0, b.Length); if (rn <= 0) { rn = 0; throw new IOException("bağlantı kapandı"); } return rn; }
        string Line() { var t = new StringBuilder(); while (true) { if (rp == rn) Fill(); char ch = (char)b[rp++]; if (ch == '\n') return t.ToString(); if (t.Length > 200) throw new IOException("yanıt anlaşılamadı"); t.Append(ch); } }
        int Int() { while (true) { string l = Line().Trim(); if (l == "") continue; int v; if (!int.TryParse(l, NumberStyles.AllowLeadingSign, Inv, out v)) throw new IOException("yanıt anlaşılamadı: " + l); return v; } }
        void Exact(byte[] d, int n) { int o = 0; while (o < n) { int k = Math.Min(n - o, rn - rp); if (k > 0) { Buffer.BlockCopy(b, rp, d, o, k); rp += k; } else { k = s.Read(d, o, n - o); if (k <= 0) throw new IOException("bağlantı kapandı"); } o += k; } }
        void Send(string t) { var d = Encoding.ASCII.GetBytes(t); s.Write(d, 0, d.Length); }
        static int Chk(int r, string what) { if (r < 0) throw new AppException("Pluto isteği reddetti: " + what + " (" + r + ")"); return r; }

        public string Xml() { Send("PRINT\r\n"); int n = Chk(Int(), "PRINT"); var d = new byte[n + 1]; Exact(d, n + 1); return Encoding.UTF8.GetString(d, 0, n); }
        public string Read(string path) { Send("READ " + path + "\r\n"); int n = Chk(Int(), path); var d = new byte[n + 1]; Exact(d, n + 1); return Encoding.ASCII.GetString(d, 0, n).Trim('\0', '\n', ' '); }
        public void Write(string path, string v) { var d = Encoding.ASCII.GetBytes(v + "\0"); Send("WRITE " + path + " " + d.Length + "\r\n"); s.Write(d, 0, d.Length); Chk(Int(), path + " = " + v); }
        public void Open(string dev, int samples, int buffers) { Send("TIMEOUT 2500\r\n"); Int(); Send("SET " + dev + " BUFFERS_COUNT " + buffers + "\r\n"); Int(); Send("OPEN " + dev + " " + samples + " 00000003\r\n"); Chk(Int(), dev + " açma"); }
        public void WriteRaw(string path, string v) { var d = Encoding.ASCII.GetBytes(v); Send("WRITE " + path + " " + d.Length + "\r\n"); s.Write(d, 0, d.Length); Chk(Int(), path); }
        // Okuma istekleri onceden siraya konur: iiod komutlari sirayla isler, gidis donus suresi akisi bekletmez
        public void Ask(string dev, int bytes) { Send("READBUF " + dev + " " + bytes + "\r\n"); }
        public void Take(byte[] d) { int o = 0; bool mask = false; byte[] part = d; while (o < d.Length) { int n = Chk(Int(), "örnek okuma"); if (n == 0) throw new IOException("örnek gelmedi"); if (!mask) { Line(); mask = true; } if (o + n > d.Length) throw new IOException("yanıt uzun"); if (o == 0) Exact(d, n); else { part = new byte[n]; Exact(part, n); Buffer.BlockCopy(part, 0, d, o, n); } o += n; } }
        public void Put(string dev, byte[] d) { Send("WRITEBUF " + dev + " " + d.Length + "\r\n"); s.Write(d, 0, d.Length); }
        public void Ack() { Chk(Int(), "örnek yazma"); Chk(Int(), "örnek yazma"); }
    }

    // Tek Pluto: alis ve veris ayni aygiti ve ayni ornek hizini paylasir
    class Pluto
    {
        public readonly string Host; public string Info = "", Serial = "", Adc, Dac; public double Fs; string phy; readonly object sync = new object(); Iio ctl; bool known; volatile bool onAir;
        readonly HashSet<string> attrs = new HashSet<string>(); readonly Dictionary<string, string> last = new Dictionary<string, string>();
        static readonly Dictionary<string, Pluto> All = new Dictionary<string, Pluto>();
        public static Pluto Get(string host) { lock (All) { Pluto p; if (!All.TryGetValue(host, out p)) All[host] = p = new Pluto(host); return p; } }
        Pluto(string h) { Host = h; }

        public static bool Reachable(string host) { try { using (new Iio(host, 500)) return true; } catch { return false; } }

        T Do<T>(Func<Iio, T> f)
        {
            lock (sync)
            {
                if (ctl == null) { try { ctl = new Iio(Host); Hello(); } catch (Exception ex) { Drop(); if (ex is AppException) throw; throw new AppException(ex.Message); } }
                try { return f(ctl); } catch (AppException) { throw; } catch (Exception) { Drop(); throw new AppException("PlutoSDR bağlantısı koptu."); }
            }
        }
        void Drop() { if (ctl != null) ctl.Dispose(); ctl = null; last.Clear(); Fs = 0; }

        // Her yeni baglantida verici sessize alinir: Pluto acilista kendiliginden tasiyici sizdirir
        void Hello()
        {
            if (!known)
            {
                var d = new XmlDocument { XmlResolver = null }; using (var r = XmlReader.Create(new StringReader(ctl.Xml()), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null })) d.Load(r); attrs.Clear(); phy = Adc = Dac = null;
                foreach (XmlElement e in d.GetElementsByTagName("context-attribute")) { string n = e.GetAttribute("name"), v = e.GetAttribute("value"); if (n == "hw_serial") Serial = v; else if (n == "fw_version") Info = "yazılım " + v; }
                foreach (XmlElement e in d.GetElementsByTagName("device"))
                {
                    string id = e.GetAttribute("id"); switch (e.GetAttribute("name")) { case "ad9361-phy": phy = id; break; case "cf-ad9361-lpc": Adc = id; break; case "cf-ad9361-dds-core-lpc": Dac = id; break; default: continue; }
                    foreach (XmlNode n in e.ChildNodes)
                    {
                        var x = n as XmlElement; if (x == null) continue; if (x.Name == "attribute") attrs.Add(id + " " + x.GetAttribute("name")); if (x.Name != "channel") continue;
                        foreach (XmlNode m in x.ChildNodes) { var y = m as XmlElement; if (y != null && y.Name == "attribute") attrs.Add(id + (x.GetAttribute("type") == "output" ? " OUTPUT " : " INPUT ") + x.GetAttribute("id") + " " + y.GetAttribute("name")); }
                    }
                }
                if (phy == null || Adc == null || Dac == null) throw new AppException("Bu adresteki aygıt PlutoSDR değil: " + Host); known = true;
            }
            for (int i = 0; i < 8; i++) foreach (var a in new[] { "raw", "scale" }) { string p = Dac + " OUTPUT altvoltage" + i + " " + a; if (attrs.Contains(p)) try { ctl.Write(p, "0"); } catch (AppException) { } }     // deneme tonlari kapali
            if (!onAir) { ctl.Write(phy + " OUTPUT voltage0 hardwaregain", "-89.750000"); ctl.Write(phy + " OUTPUT altvoltage1 powerdown", "1"); }
        }

        // Aygit arada kapanip acilmis olabilir: baglantiyi yoklar, ayarlar silinmisse yeniden yazdirir
        public void Wake()
        {
            for (int t = 0; ; t++) try { Do(c => { double g = Num(c.Read(phy + " INPUT voltage0 sampling_frequency")); if (Math.Abs(g - Fs) > 5) { Fs = 0; last.Clear(); } return 0; }); return; } catch (AppException) { if (t > 0) throw; }
        }

        void W(Iio c, string p, string v, bool opt = false)
        {
            string k = phy + " " + p, o; if (last.TryGetValue(k, out o) && o == v) return; if (opt && !attrs.Contains(k)) return;
            try { c.Write(k, v); last[k] = v; } catch (AppException) { if (!opt) throw; }
        }
        static string F(double v) { return ((long)Math.Round(v)).ToString(Iio.Inv); }
        static double Num(string s) { int i = s.IndexOf(' '); double v; return double.TryParse(i > 0 ? s.Substring(0, i) : s, NumberStyles.Float, Iio.Inv, out v) ? v : double.NaN; }

        public double SetRate(double r)
        {
            return Do(c =>
            {
                if (Math.Abs(Fs - r) < 5) return Fs; string p = phy + " INPUT voltage0 sampling_frequency", v = F(r), fir = null; bool low = r < 2083334;
                foreach (var f in new[] { " INPUT out voltage_filter_fir_en", " in_out_voltage_filter_fir_en", " INPUT voltage0 filter_fir_en" }) if (attrs.Contains(phy + f)) { fir = phy + f; break; }
                if (low && (fir == null || !attrs.Contains(phy + " filter_fir_config"))) throw new AppException("Pluto bu düşük örnek hızını desteklemiyor.");
                // Baska programdan acik kalan FIR suzgeci hizi boler: once kapatilir. 2,083 MS/s altina ancak 4 kat FIR ile inilir (libad9361'in sirasi)
                Fs = 0; try { c.Write(p, low ? "3000000" : v); } catch (AppException) { } if (fir != null) try { c.Write(fir, "0"); } catch (AppException) { }
                if (low) { c.Write(p, "3000000"); c.WriteRaw(phy + " filter_fir_config", FirText()); c.Write(fir, "1"); }
                c.Write(p, v); double g = Num(c.Read(p)); if (!(Math.Abs(g - r) < r * 0.002)) throw new AppException("Pluto örnek hızını kabul etmedi: " + v + " yerine " + g.ToString(Iio.Inv)); return Fs = g;
            });
        }

        // libad9361 (Analog Devices, LGPL) icindeki 4 kat seyreltme suzgeci, ilk yarisi; ikinci yarisi simetrik
        static readonly short[] Fir4 = { -15, -27, -23, -6, 17, 33, 31, 9, -23, -47, -45, -13, 34, 69, 67, 21, -49, -102, -99, -32, 69, 146, 143, 48, -96, -204, -200, -69, 129, 278, 275, 97, -170, -372, -371, -135, 222, 494, 497, 187, -288, -654, -665, -258, 376, 875, 902, 363, -500, -1201, -1265, -530, 699, 1748, 1906, 845, -1089, -2922, -3424, -1697, 2326, 7714, 12821, 15921 };
        static string FirText() { var t = new StringBuilder("RX 3 GAIN -6 DEC 4\nTX 3 GAIN 0 INT 4\n"); for (int i = 0; i < 128; i++) { int k = Fir4[i < 64 ? i : 127 - i]; t.Append(k).Append(',').Append(k).Append('\n'); } return t.Append('\n').ToString(); }

        public void SetRx(double center, double bw, int gain)
        {
            Do(c =>
            {
                W(c, "INPUT voltage0 rf_port_select", "A_BALANCED", true); W(c, "INPUT voltage0 rf_bandwidth", F(bw)); W(c, "OUTPUT altvoltage0 frequency", F(center)); W(c, "OUTPUT altvoltage0 powerdown", "0", true); W(c, "INPUT voltage0 gain_control_mode", "manual");
                foreach (var a in new[] { "quadrature_tracking_en", "rf_dc_offset_tracking_en", "bb_dc_offset_tracking_en" }) W(c, "INPUT voltage0 " + a, "1", true); W(c, "INPUT voltage0 hardwaregain", Math.Min(gain, 71).ToString(Iio.Inv)); return 0;
            });
        }

        public void TxTune(double up, double bw)
        {
            Do(c => { W(c, "OUTPUT voltage0 hardwaregain", "-89.750000"); W(c, "OUTPUT voltage0 rf_port_select", "A", true); W(c, "OUTPUT voltage0 rf_bandwidth", F(Math.Max(2e5, bw))); onAir = true; W(c, "OUTPUT altvoltage1 frequency", F(up)); W(c, "OUTPUT altvoltage1 powerdown", "0"); return 0; });
        }
        public void TxAtt(double att) { Do(c => { if (onAir) W(c, "OUTPUT voltage0 hardwaregain", (-att).ToString("0.000000", Iio.Inv)); return 0; }); }

        // Zayiflatma sonuna kadar, osilator kapali; geri okunarak dogrulanir
        public void TxSafe()
        {
            onAir = false; Do(c =>
            {
                last.Remove(phy + " OUTPUT voltage0 hardwaregain"); last.Remove(phy + " OUTPUT altvoltage1 powerdown"); c.Write(phy + " OUTPUT voltage0 hardwaregain", "-89.750000"); c.Write(phy + " OUTPUT altvoltage1 powerdown", "1");
                double g = Num(c.Read(phy + " OUTPUT voltage0 hardwaregain")); if (!(g < -80)) throw new AppException("Pluto çıkışı kısılmadı (" + g.ToString(Iio.Inv) + " dB)"); return 0;
            });
        }

        public double Temp() { return Do(c => attrs.Contains(phy + " INPUT temp0 input") ? Num(c.Read(phy + " INPUT temp0 input")) / 1000 : double.NaN); }
        // DMA durum yazmaci: veriste bit 0 yetismedi, alista bit 2 tasti. Okununca silinir.
        public int Xflow(string dev, int bit)
        {
            return Do(c => { string p = dev + " DEBUG direct_reg_access"; try { c.Write(p, "0x80000088"); string t = c.Read(p); int v = t.StartsWith("0x") ? Convert.ToInt32(t.Substring(2), 16) : (int)Num(t); if ((v & bit) == 0) return 0; c.Write(p, "0x80000088 0x" + v.ToString("x")); return 1; } catch (AppException) { return 0; } });
        }
    }

    class PlutoRx : RxRadio
    {
        readonly Pluto p; Thread th; volatile bool stop; Iio c; const int N = 32768;
        public PlutoRx(string host) { p = Pluto.Get(host); Name = "PlutoSDR"; p.Wake(); }
        public override void Tune(double rate, double center, int gain)
        {
            bool on = th != null, again = on && Math.Abs(p.Fs - rate) > 5; if (again) Halt(); Fs = p.SetRate(rate); p.SetRx(center, Fs, gain); Center = Math.Round(center); if (again) Start();
        }
        public override void Start()
        {
            stop = false; var k = c = new Iio(p.Host); k.Open(p.Adc, N, 8); p.Xflow(p.Adc, 7);
            th = new Thread(() =>
            {
                var b = new byte[N * 4]; var o = new short[N * 2];
                try { for (int i = 0; i < 3; i++) k.Ask(p.Adc, b.Length); while (!stop) { k.Take(b); k.Ask(p.Adc, b.Length); Buffer.BlockCopy(b, 0, o, 0, b.Length); for (int i = 0; i < o.Length; i++) o[i] = (short)(o[i] << 4); if (!stop) OnIq(o, N); } }     // 12 bit ornek -> 16 bit
                catch (Exception ex) { if (!stop) Error = "PlutoSDR alışı durdu, bağlantı koptu: " + ex.Message; }
            }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "pluto-rx" }; th.Start();
        }
        void Halt() { stop = true; if (c != null) c.Dispose(); if (th != null && th != Thread.CurrentThread) th.Join(1500); th = null; c = null; }
        public override int Check() { Temp = p.Temp(); return p.Xflow(p.Adc, 4); }
        public override void Dispose() { Halt(); }
    }

    class PlutoTx : TxRadio
    {
        readonly Pluto p; Thread th; volatile bool stop; Iio c; const int N = 32768;
        public PlutoTx(string host) { p = Pluto.Get(host); Name = "PlutoSDR"; p.Wake(); }
        public override void Prepare(double rate) { p.TxSafe(); Fs = p.SetRate(rate); }
        public override void Start(Dvbs2Tx m, double up, double att)
        {
            stop = false; m.Mute = true; p.TxTune(up, m.Rs * 1.6); var k = c = new Iio(p.Host); k.Open(p.Dac, N, 6); var o = new short[N * 2]; var b = new byte[N * 4];
            for (int i = 0; i < 4; i++) { m.Read(o, N); Buffer.BlockCopy(o, 0, b, 0, b.Length); k.Put(p.Dac, b); k.Ack(); }
            if (stop) return; th = new Thread(() =>
            {
                try { bool ahead = false; while (!stop) { m.Read(o, N); Buffer.BlockCopy(o, 0, b, 0, b.Length); k.Put(p.Dac, b); if (ahead) k.Ack(); ahead = true; } }
                catch (Exception ex) { if (!stop) Error = "PlutoSDR verişi durdu, bağlantı koptu: " + ex.Message; }
            }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "pluto-tx" }; th.Start(); p.TxAtt(att); p.Xflow(p.Dac, 1); m.Mute = false;
        }
        public override void SetAtt(double att) { if (!stop) p.TxAtt(att); }
        public override int Check() { return p.Xflow(p.Dac, 1); }
        public override void Stop()
        {
            stop = true; Exception err = null; for (int i = 0; i < 2; i++) try { p.TxSafe(); err = null; break; } catch (Exception ex) { err = ex; }
            if (c != null) c.Dispose(); c = null; if (th != null && th != Thread.CurrentThread) th.Join(800); th = null; if (err != null) throw err;       // akis kopunca aygit gondermeyi de birakir
        }
        public override void Dispose() { try { Stop(); } catch { } }
    }

    // ---- RTL-SDR ----
    unsafe class RtlRx : RxRadio
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string f, IntPtr h, uint flags);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h, string n);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate uint DCount();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DStr(uint i, byte[] m, byte[] p, byte[] s);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DOpen(out IntPtr d, uint i);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DDev(IntPtr d);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DU(IntPtr d, uint v);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DI(IntPtr d, int v);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate uint DGetU(IntPtr d);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DGains(IntPtr d, int[] g);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void DCb(IntPtr b, uint n, IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DAsync(IntPtr d, DCb cb, IntPtr ctx, uint num, uint len);
        static IntPtr lib; public static string LibPath = "";
        static T Fn<T>(string n) where T : class { IntPtr a = GetProcAddress(lib, "rtlsdr_" + n); if (a == IntPtr.Zero) throw new AppException("rtlsdr.dll eski: " + n + " yok"); return Marshal.GetDelegateForFunctionPointer(a, typeof(T)) as T; }

        public static bool Load()
        {
            if (lib != IntPtr.Zero) return true;
            foreach (var d in new[] { AppDomain.CurrentDomain.BaseDirectory, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "surucu") }) { string f = Path.Combine(d, "rtlsdr.dll"); if (File.Exists(f) && (lib = LoadLibraryEx(f, IntPtr.Zero, 8)) != IntPtr.Zero) { LibPath = f; return true; } }
            return false;
        }
        static string Z(byte[] b) { int n = Array.IndexOf(b, (byte)0); return Encoding.ASCII.GetString(b, 0, n < 0 ? b.Length : n).Trim(); }
        public static List<string[]> List()
        {
            var l = new List<string[]>(); if (!Load()) return l; uint n = Fn<DCount>("get_device_count")(); var f = Fn<DStr>("get_device_usb_strings");
            for (uint i = 0; i < n; i++) { byte[] m = new byte[256], p = new byte[256], s = new byte[256]; f(i, m, p, s); l.Add(new[] { ("RTL-SDR " + Z(p) + " " + Z(s)).Trim(), Z(s) }); } return l;
        }

        IntPtr dev; Thread th; volatile bool stop; DCb cb; int[] gains; readonly short[] o = new short[32768]; double rate0;
        public RtlRx(string serial)
        {
            if (!Load()) throw new AppException("rtlsdr.dll bulunamadı (program klasöründe olmalı)."); var l = List(); if (l.Count == 0) throw new AppException("RTL-SDR takılı değil."); int k = 0; if (serial != "") { k = l.FindIndex(x => x[1] == serial); if (k < 0) throw new AppException("Seçili RTL-SDR takılı değil: " + serial); }
            if (Fn<DOpen>("open")(out dev, (uint)k) < 0) { dev = IntPtr.Zero; throw new AppException("RTL-SDR açılamadı. Başka bir program kullanıyor olabilir."); }
            Name = "RTL-SDR"; var g = Fn<DGains>("get_tuner_gains"); int n = g(dev, null); gains = new int[Math.Max(n, 0)]; if (n > 0) g(dev, gains); Fn<DI>("set_tuner_gain_mode")(dev, 1); Fn<DI>("set_agc_mode")(dev, 0);
        }
        public override void Tune(double rate, double center, int gain)
        {
            rate = Math.Max(900001, Math.Min(2.4e6, rate)); if (rate != rate0) { if (Fn<DU>("set_sample_rate")(dev, (uint)rate) < 0) throw new AppException("RTL-SDR örnek hızını kabul etmedi."); rate0 = rate; Fs = Fn<DGetU>("get_sample_rate")(dev); }
            if (Fn<DU>("set_center_freq")(dev, (uint)Math.Round(center)) < 0) throw new AppException("RTL-SDR bu frekansa ayarlanamıyor: " + (center / 1e6).ToString("0.000", Iio.Inv) + " MHz"); Center = Fn<DGetU>("get_center_freq")(dev); if (Center == 0) Center = Math.Round(center);
            if (gains.Length > 0) { int b = gains[0]; foreach (int g in gains) if (Math.Abs(g - gain * 10) < Math.Abs(b - gain * 10)) b = g; Fn<DI>("set_tuner_gain")(dev, b); }
        }
        public override void Start()
        {
            Fn<DDev>("reset_buffer")(dev); cb = Block; var f = Fn<DAsync>("read_async");
            th = new Thread(() => { int r = f(dev, cb, IntPtr.Zero, 16, 65536); if (!stop) Error = "RTL-SDR bağlantısı koptu (" + r + ")."; }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "rtl-rx" }; th.Start();
        }
        void Block(IntPtr b, uint n, IntPtr ctx)
        {
            if (stop) return; try { byte* p = (byte*)b; for (uint a = 0; a + 1 < n; ) { int k = (int)Math.Min(n - a, (uint)o.Length) & ~1; for (int i = 0; i < k; i++) o[i] = (short)((p[a + i] * 2 - 255) * 128); OnIq(o, k / 2); a += (uint)k; } } catch (Exception ex) { Error = ex.Message; }
        }
        public override void Dispose() { stop = true; if (dev == IntPtr.Zero) return; if (th != null) { Fn<DDev>("cancel_async")(dev); th.Join(2000); } Fn<DDev>("close")(dev); dev = IntPtr.Zero; }
    }

    // ---- IQ dosyasi (.sdriq: hiz u32 @0, merkez u64 @4, ornek boyu u32 @20, veri @32) ----
    class FileRx : RxRadio
    {
        readonly FileStream f; readonly int bits; Thread th; volatile bool stop;
        public FileRx(string path)
        {
            if (!File.Exists(path)) throw new AppException("IQ dosyası seçilmedi veya bulunamadı."); f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 18); var h = new byte[32]; int n = f.Read(h, 0, 32); Fs = BitConverter.ToUInt32(h, 0); Center = BitConverter.ToUInt64(h, 4); bits = (int)BitConverter.ToUInt32(h, 20); Name = "IQ dosyası";
            if (n < 32 || Fs < 48e3 || Fs > 2e7 || bits != 16 && bits != 24) { f.Dispose(); throw new AppException("IQ dosyası tanınmadı (.sdriq olmalı)."); } if (f.Length < Fs) { f.Dispose(); throw new AppException("IQ dosyası çok kısa."); }
        }
        public override void Tune(double rate, double center, int gain) { }
        public override void Start()
        {
            th = new Thread(() =>
            {
                try
                {
                    int sz = bits == 16 ? 4 : 8, N = 16384; var b = new byte[N * sz]; var o = new short[N * 2]; var sw = Stopwatch.StartNew(); long done = 0;
                    while (!stop)
                    {
                        int n = 0, k; while (n < b.Length && (k = f.Read(b, n, b.Length - n)) > 0) n += k; if (n < b.Length) { f.Position = 32; continue; }
                        if (sz == 4) Buffer.BlockCopy(b, 0, o, 0, n); else for (int i = 0; i < o.Length; i++) o[i] = (short)(BitConverter.ToInt32(b, i * 4) >> 8);
                        OnIq(o, N); done += N; double w = done / Fs * 1000 - sw.Elapsed.TotalMilliseconds; if (w > 5) Thread.Sleep((int)w); else if (w < -500) { sw.Restart(); done = 0; }
                    }
                }
                catch (Exception ex) { if (!stop) Error = "IQ dosyası okunamadı: " + ex.Message; }
            }) { IsBackground = true, Name = "dosya-rx" }; th.Start();
        }
        public override void Dispose() { stop = true; if (th != null) th.Join(1000); f.Dispose(); }
    }

    class FileTx : TxRadio
    {
        readonly string path; Thread th; volatile bool stop;
        public FileTx(string path) { this.path = path; Name = "Dosya"; }
        public override void Prepare(double rate) { Fs = Math.Round(rate); }
        public override void SetAtt(double att) { }
        public override void Start(Dvbs2Tx m, double up, double att)
        {
            stop = false; var w = new BinaryWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 18)); w.Write((uint)Fs); w.Write((ulong)up); w.Write((ulong)0); w.Write(16u); w.Write(0u); w.Write(0u);
            th = new Thread(() =>
            {
                try { const int N = 16384; var o = new short[N * 2]; var b = new byte[N * 4]; var sw = Stopwatch.StartNew(); long done = 0; while (!stop) { m.Read(o, N); Buffer.BlockCopy(o, 0, b, 0, b.Length); w.Write(b); done += N; double t = done / Fs * 1000 - sw.Elapsed.TotalMilliseconds; if (t > 5) Thread.Sleep((int)t); } }
                catch (Exception ex) { if (!stop) Error = "Dosyaya yazılamadı: " + ex.Message; }
                finally { w.Dispose(); }
            }) { IsBackground = true, Name = "dosya-tx" }; th.Start();
        }
        public override void Stop() { stop = true; if (th != null && th != Thread.CurrentThread) th.Join(1500); th = null; }
        public override void Dispose() { Stop(); }
    }
}
