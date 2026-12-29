// Istasyon: alici, verici, olcum dongusu ve yayin guvenligi.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace Qo100
{
    class Station
    {
        // QO-100 genis bant transponderi (AMSAT-DL / BATC bant plani, surum 3)
        public const double Shift = 8089.5, Beacon = 10491.5, BeaconSr = 1500e3, BandLo = 10490.5, BandHi = 10499.5, UserLo = 10492.45;

        public readonly Config Cfg;
        public readonly Player RxPlayer = new Player("Alıcı ekranı", 720, true), TxPlayer = new Player("Verici monitörü", 400, true);
        readonly TsAnalyzer rxTs = new TsAnalyzer(); readonly TxEncoder enc, demoEnc;
        readonly Analyzer an = new Analyzer(); readonly IqRing ring = new IqRing(18); readonly Simulator sim = new Simulator();
        readonly object radioLock = new object(), recLock = new object(); FileStream rec; string recName = ""; long recBytes;
        volatile bool quit;

        // alici
        RxRadio radio; volatile bool rxWanted, rxRunning, rxDirty = true; string rxErr = "", rxHw = ""; DateTime rxRetry, iqAt, iqMark, iqSaid; long iqN, iqLost;
        double fs = 3e6, centerIf = 741.5e6, afcHz, temp = double.NaN; DateTime ringValid = DateTime.MaxValue;
        Dvbs2Rx s2; string s2Key = ""; DateTime s2At, sigAt; volatile bool s2Feed; float[] fI = new float[32768], fQ = new float[32768]; int fN;
        // verici: 0 kapali, 1 hazir (kodlayici calisir), 2 yayinda
        volatile int txState; volatile bool txAbort; bool armed; volatile TxRadio sink, stuck; volatile Dvbs2Tx modu; string txHw = "", txErr = ""; DateTime txStart, txSaid; volatile bool attDirty;
        DateTime limAt; int limN;
        // tum bandi tarama: MeterLoop olcer, OpsLoop bir sonraki parcaya gecirir; dar bant dinleyici
        readonly BandScan scan = new BandScan(); readonly Analyzer sa = new Analyzer(); volatile bool scanOn, scanHop; volatile int scanAt; int scanSkip, starve; double scanFs, rateCap = double.MaxValue; volatile double[] scanPlan = new double[0]; object scanSpec; readonly SsbRx ssb;
        // olcum
        double refDensity = double.NaN; string refKey = ""; double relDb = double.NaN; int uiClients; DateTime uiSeen = DateTime.UtcNow;
        double demoDrift; public volatile string StateJson = "{}"; public readonly object Tick = new object(); public int TickNo;
        readonly List<SimSignal> demoSig = new List<SimSignal> {
            new SimSignal{Freq=10491.5,Rs=1500e3,SnrDb=11.5,Fec="4/5"}, new SimSignal{Freq=10493.25,Rs=1000e3,SnrDb=10.2,Mod=Mod.Psk8,Fec="3/4"},
            new SimSignal{Freq=10495.25,Rs=500e3,SnrDb=7.4,Fec="3/4"}, new SimSignal{Freq=10496.75,Rs=333e3,SnrDb=8.6,Fec="2/3"},
            new SimSignal{Freq=10498.25,Rs=333e3,SnrDb=9.3,Fec="4/5"}, new SimSignal{Freq=10499.0,Rs=125e3,SnrDb=8.0,Fec="3/4"} };
        // dar bant transponderi: uc beacon, CW, sayisal kipler ve SSB (Rs = isgal edilen genislik)
        static readonly double[][] demoNb = { new[]{10489.5003,60,33}, new[]{10489.515,60,30}, new[]{10489.5282,60,24}, new[]{10489.5405,300,22}, new[]{10489.5735,500,17}, new[]{10489.612,2300,12}, new[]{10489.6633,2300,17}, new[]{10489.6893,2300,13}, new[]{10489.7213,2300,19}, new[]{10489.75,700,24}, new[]{10489.7763,2300,15}, new[]{10489.8113,2300,20}, new[]{10489.8953,2300,14}, new[]{10489.947,2300,11}, new[]{10489.9935,2400,18}, new[]{10489.9997,60,31} };

        public Station(Config c)
        {
            Cfg = c; FF.Path = FF.Find(c.S("ffmpeg"));
            if (FF.Path == null) Log.Say(2, "FFmpeg bulunamadı: görüntü ve yayın kodlaması çalışmaz.");
            enc = new TxEncoder(OnTxTs); demoEnc = new TxEncoder(d => { if (Demo && rxWanted) RxTs(d); });
            s2 = new Dvbs2Rx(d => { if (!Demo && rxRunning) RxTs(d); }); ssb = new SsbRx(d => { if (!Demo && rxRunning && !scanOn) RxPlayer.Sound(d); });
            Go(OpsLoop, "radyo"); Go(MeterLoop, "olcum");
        }
        static readonly System.Globalization.CultureInfo Tr = new System.Globalization.CultureInfo("tr-TR"); static string N(double v, string f) { return v.ToString(f, Tr); }
        static void Go(ThreadStart f, string n) { new Thread(f) { IsBackground = true, Name = n }.Start(); }
        bool Demo { get { return Cfg.B("demo"); } }

        // ---- frekans hesabi ----
        double If(double dl) { return (dl - Cfg.D("lnbLo")) * 1e6 + Cfg.D("lnbCorr") * 1e3; }
        double DlOf(double f) { return Cfg.D("lnbLo") + (f - Cfg.D("lnbCorr") * 1e3) / 1e6; }

        bool Narrow { get { return BandScan.IsNb(Cfg.D("rxFreq")); } }      // dar bant transponderi: goruntu degil SSB/CW dinlenir
        double PickRate() { return Math.Round(Math.Max(Math.Min(Cfg.D("rate") * 1e6, rateCap), Math.Max(Cfg.D("rxSr") * (rateCap < 1e9 ? 1400 : 1600), Cfg.D("txSr") * 1450))); }      // beacon'in iki yaninda gurultu de gorunsun
        double ScanRate() { double r = Math.Round(Math.Min(Cfg.D("rate") * 1e6, rateCap)); return rxHw == "RTLSDR" && !Demo ? Math.Min(r, 2.4e6) : r; }
        // Yayinda ornekler iki yone akar. Kendi kanalimiz dar ise hiz dusurulur, ag baglantisi ferahlar
        double AirRate() { double r = PickRate(), s = Math.Max(Cfg.D("rxSr"), Cfg.D("txSr")); return Math.Abs(Cfg.D("rxFreq") - Cfg.D("txFreq")) > 0.001 ? r : Math.Min(r, Math.Round(s <= 510 ? Math.Max(6e5, s * 3200) : Math.Max(1.6e6, s * 1600))); }
        double PickCenter(double rate)
        {
            if (Narrow) return Math.Round(If(BandScan.Gap));      // dar bandin tamami goruste, DC tepesi iki transponderin arasinda
            double f = Cfg.D("rxFreq"), rs = Cfg.D("rxSr") * 1e3, b = If(Beacon), x = If(f), lo = Math.Min(b - 9e5, x - rs * 0.6), hi = Math.Max(b + 9e5, x + rs * 0.6);
            if (Math.Abs(f - Beacon) > 0.05 && hi - lo < rate * 0.88) return Math.Round((lo + hi) / 2);   // beacon da goruste kalsin
            return Math.Round(rs * 1.2 > rate * 0.38 ? x : x - rs * 0.6 - Math.Min(1e5, rate * 0.04));                             // DC tepesi kanalin disina
        }

        // ---- TS ve IQ akislari ----
        void RxTs(byte[] d)
        {
            if (rxTs.IdleSeconds > 4 && rxTs.TotalPackets > 0) { rxTs.Reset(); RxPlayer.Restart(); }   // yeni istasyon: kodek degismis olabilir
            rxTs.Feed(d, 0, d.Length); RxPlayer.Feed(d);
            lock (recLock) if (rec != null) try { rec.Write(d, 0, d.Length); recBytes += d.Length; } catch (IOException ex) { Log.Say(2, "Kayıt durdu: " + ex.Message); StopRec(); }
        }
        void OnTxTs(byte[] d)
        {
            TxPlayer.Feed(d);
            if (Demo) { if (txState == 2 && rxWanted && Math.Abs(Cfg.D("rxFreq") - Cfg.D("txFreq")) < 0.05) RxTs(d); }
            else { var m = modu; if (m != null) m.Put(d, 0, d.Length); }
        }

        void TakeIq(short[] d, int n)
        {
            if (Demo || !rxRunning) return; iqAt = DateTime.UtcNow; iqN += n; ring.Write(d, n); if (scanOn) return; if (Narrow) { ssb.Tune(fs, If(Cfg.D("rxFreq")) - centerIf - BandScan.Bfo(Cfg.D("rxFreq"))); ssb.Feed(d, n); return; } if (!s2Feed) return;
            for (int i = 0; i < 2 * n; i += 2) { fI[fN] = d[i] / 32768f; fQ[fN] = d[i + 1] / 32768f; if (++fN == fI.Length) { s2.Feed(fI, fQ); fI = new float[fN]; fQ = new float[fN]; fN = 0; } }
        }
        // Alicinin merkezini olculen tasiyicida tutar; sinyal yokken cozucuyu bosuna calistirmaz
        void SteerS2(double f0, double c0, double fr, double rs)
        {
            var now = DateTime.UtcNow; if (cr.Present) sigAt = now; s2Feed = (now - sigAt).TotalSeconds < 3;
            double w = dr.Locked ? dr.FreqHz : s2.Locked ? s2.FreqHz - fr : cr.Present ? cr.CoarseHz : afcHz, al = Cfg.D("rxAlpha"); if (!Cfg.B("afc") || Math.Abs(w) > rs * 0.4) w = 0;
            string key = f0 + "|" + c0 + "|" + fr + "|" + rs + "|" + al; if (key != s2Key) s2Key = key; else if (Math.Abs(w - afcHz) < rs * 0.025 || (now - s2At).TotalSeconds < 2) return;
            afcHz = w; s2At = now; s2.Configure(f0, fr + w, rs, al);
        }

        // ---- radyolar ----
        static string[] Split(string dev) { var p = dev.Split('|'); return new[] { p[0], p.Length > 1 ? p[1] : "" }; }

        List<string[]> rtlSeen = new List<string[]>();
        public object[] Radios(int dir)
        {
            string h = Cfg.S("pluto"), cur = Cfg.S(dir == 0 ? "rxDev" : "txDev"); var l = new List<object>(); l.Add(new object[] { "PlutoSDR, " + h + (Pluto.Reachable(h) ? "" : " (bağlı değil)"), "PlutoSDR|" });
            if (dir == 0)
            {
                if (!(radio is RtlRx)) try { rtlSeen = RtlRx.List(); } catch (Exception ex) { Log.Say(1, "RTL-SDR: " + ex.Message); }
                bool has = false; foreach (var r in rtlSeen) { l.Add(new object[] { r[0], "RTLSDR|" + r[1] }); has |= cur == "RTLSDR|" + r[1]; } if (cur.StartsWith("RTLSDR|") && !has) l.Add(new object[] { "RTL-SDR " + cur.Substring(7) + " (takılı değil)", cur });
                l.Add(new object[] { "IQ dosyası (.sdriq)", "FileInput|" });
            }
            else l.Add(new object[] { "Dosyaya yaz (RF çıkışı yok)", "FileOutput|" });
            return l.ToArray();
        }

        string[] Choose(int dir)
        {
            string c = Cfg.S(dir == 0 ? "rxDev" : "txDev"); if (c != "") return Split(c); if (Pluto.Reachable(Cfg.S("pluto"))) return new[] { "PlutoSDR", "" };
            if (dir == 0 && RtlRx.List().Count > 0) return new[] { "RTLSDR", "" };
            throw new AppException(dir == 0 ? "Bağlı alıcı bulunamadı (PlutoSDR " + Cfg.S("pluto") + " ya da RTL-SDR)." : "Bağlı verici bulunamadı (PlutoSDR " + Cfg.S("pluto") + ").");
        }

        void StartRx()
        {
            StopRx(); var d = Choose(0); rxHw = d[0]; radio = d[0] == "PlutoSDR" ? new PlutoRx(Cfg.S("pluto")) : d[0] == "RTLSDR" ? new RtlRx(d[1]) : (RxRadio)new FileRx(Cfg.S("iqFile"));
            radio.OnIq = TakeIq; ApplyRx(); rxTs.Reset(); an.Reset(); afcHz = 0; iqLost = 0; iqAt = DateTime.UtcNow; iqMark = DateTime.UtcNow.AddSeconds(1); rxRunning = true; radio.Start(); rxErr = "";
            Log.Say(0, "Alıcı açık: " + radio.Name + ", " + N(fs / 1e6, "0.000") + " MS/s");
        }

        void ApplyRx()
        {
            rxDirty = false; var t = sink; double rate = PickRate(); if (rxHw == "RTLSDR") rate = Math.Min(rate, 2.4e6); if (rxHw == "PlutoSDR" && t is PlutoTx && txState == 2) rate = t.Fs;      // yayindayken ortak ornek hizi degismez
            Hop(rate, PickCenter(rate));
        }
        void Hop(double rate, double center)
        {
            radio.Tune(rate, center, (int)Math.Round(Cfg.D("rxGain"))); if (radio.Fs == fs && radio.Center == centerIf && rxRunning) return;
            if (radio.Fs != fs) { iqN = 0; iqMark = DateTime.UtcNow.AddSeconds(1); } fs = radio.Fs; centerIf = radio.Center; ring.Clear(); ringValid = DateTime.UtcNow.AddMilliseconds(300);
        }

        // ---- tum bandi tarama ----
        Dictionary<string, object> Sweep(bool on)
        {
            if (!on) { EndSweep(); return Ok(); } if (scanOn) return Ok(); if (txState == 2) return Err("Yayındayken band taranamaz. Önce yayını kesin."); if (!Demo && Cfg.S("rxDev") == "FileInput|") return Err("IQ dosyasıyla band taranamaz. Servis kapağından alıcı olarak radyonuzu seçin.");
            scan.Clear(); scanSpec = null; scanPlan = new double[0]; scanAt = scanSkip = 0; scanFs = 0; if (!rxWanted) { rxErr = ""; rxRetry = DateTime.MinValue; rxWanted = true; } scanHop = true; scanOn = true; s2Feed = false; s2Key = ""; ssb.Stop(); rxTs.Reset(); RxPlayer.Restart(); return Ok();
        }
        void EndSweep() { if (!scanOn) return; scanOn = false; scanSpec = null; s2Key = ""; an.Reset(); rxDirty = true; }
        void NextHop()
        {
            double rate = ScanRate(); if (rate != scanFs) { scanFs = rate; scanPlan = BandScan.Plan(rate); scanAt = 0; } if (!Demo) Hop(rate, Math.Round(If(scanPlan[scanAt]))); scanHop = false;
        }
        void SweepTick(float[] re, float[] im, bool demo)
        {
            cr = new ChannelResult(); dr = new DemodResult(); sMer = sPe = sDf = relDb = double.NaN; rxModcod = ""; if (demo && scanHop) NextHop(); if (scanHop || scanPlan.Length == 0) return; int k = scanAt; double c0 = demo ? Math.Round(If(scanPlan[k])) : centerIf, f0 = demo ? scanFs : fs;
            if (demo) { if (++scanSkip < 3) return; scanSkip = 0; DemoBlock(re, im, f0, c0); } else if (DateTime.UtcNow < ringValid || (DateTime.UtcNow - iqAt).TotalSeconds > 1.5 || !ring.Snapshot(re, im)) return;
            sa.Reset(); sa.Spectrum(re, im, f0, 1); scan.Put(k, DlOf(c0), sa.Psd, f0); scanSpec = Spec(sa, f0, c0, Analyzer.NFft); if (++k == scanPlan.Length) { scan.Find(); k = 0; } scanAt = k; scanHop = true;
        }

        void StopRx() { rxRunning = s2Feed = false; s2Key = ""; var r = radio; radio = null; if (r != null) r.Dispose(); ring.Clear(); temp = double.NaN; }

        void Poll()
        {
            var now = DateTime.UtcNow;
            if (rxRunning)
            {
                if (radio.Error != null) throw new AppException(radio.Error); if ((now - iqAt).TotalSeconds > 3) throw new AppException(radio.Name + " örnek göndermiyor."); if (radio.Check() > 0) iqLost++; temp = radio.Temp;
                double t = (now - iqMark).TotalSeconds; if (t < 0) iqN = 0;
                else if (t > 4) { double r = iqN / t / fs; iqN = 0; iqMark = now; if (r > 0.975) starve = 0; else if (++starve > 1) { starve = 0; Starve(r, now); } }      // tek seferlik takilma sayilmaz
            }
            var s = sink; if (txState == 2 && s != null && s.Error == null && s.Check() > 0 && (now - txStart).TotalSeconds > 1.5 && (now - txSaid).TotalSeconds > 20) { txSaid = now; Log.Say(1, "Vericiye örnek yetişmiyor, yayın bozuk çıkabilir. Daha düşük sembol hızı seçin ya da Pluto'yu doğrudan USB'den bağlayın."); }
        }

        // Baglanti akisa yetmiyorsa ornek hizi kendiliginden bir basamak iner
        void Starve(double r, DateTime now)
        {
            double t = Math.Max(2.1e6, Math.Round(fs * 0.9 / 1e5) * 1e5); double old = rateCap; rateCap = t; if (txState != 2 && rxHw == "PlutoSDR" && (scanOn ? ScanRate() : PickRate()) < fs - 2e4) { t = scanOn ? ScanRate() : PickRate(); rxDirty = true; Log.Say(1, "Radyodan gelen veri eksik (%" + N(r * 100, "0") + "): örnek hızı " + N(t / 1e6, "0.0") + " MS/s yapıldı."); }
            else { rateCap = old; if ((now - iqSaid).TotalSeconds < 60) return; iqSaid = now; Log.Say(1, "Radyodan gelen veri eksik (%" + N(r * 100, "0") + "). Bağlantı bu örnek hızına yetişmiyor; Pluto'yu doğrudan USB'den bağlayın."); }
        }

        void OpsLoop()
        {
            DateTime poll = DateTime.MinValue, again = DateTime.MinValue;
            while (!quit)
            {
                Thread.Sleep(scanOn ? 10 : 40);
                try
                {
                    var k = stuck; if (k != null && DateTime.UtcNow > again) { again = DateTime.UtcNow.AddSeconds(1); try { k.Stop(); stuck = null; txErr = ""; Log.Say(1, "Verici sonunda durduruldu."); } catch { } }
                    var tx = sink; if (txState == 2 && tx != null && tx.Error != null) TxOff(tx.Error + " Yayın kesildi.");       // alicidan bagimsiz, once verici
                    if (Demo) { if (rxRunning) lock (radioLock) StopRx(); continue; }
                    if (attDirty && txState == 2) { attDirty = false; var s = sink; if (s != null) s.SetAtt(Cfg.D("txAtt")); }
                    if (rxWanted && !rxRunning) { if (DateTime.UtcNow < rxRetry) continue; lock (radioLock) StartRx(); }
                    else if (!rxWanted && rxRunning) lock (radioLock) StopRx();
                    else if (rxRunning && scanOn) { if (scanHop) lock (radioLock) NextHop(); }
                    else if (rxRunning && rxDirty) lock (radioLock) ApplyRx();
                    if (DateTime.UtcNow > poll && (rxRunning || txState == 2)) { poll = DateTime.UtcNow.AddMilliseconds(500); lock (radioLock) Poll(); }
                }
                catch (Exception ex) { if (ex.Message != rxErr) Log.Say(2, ex.Message); rxErr = ex.Message; rxRetry = DateTime.UtcNow.AddSeconds(4); lock (radioLock) try { StopRx(); } catch { } }
            }
        }

        // ---- verici ----
        public static string BandCheck(double f, double sr, double alpha, out string warn)
        {
            warn = null; double h = sr * (1 + alpha) / 2000, lo = f - h, hi = f + h;
            if (lo < UserLo) return "Yayın beacon bölgesine taşıyor. En düşük frekans: " + N(UserLo + h, "0.00") + " MHz.";
            if (hi > BandHi) return "Yayın transponder dışına taşıyor. En yüksek frekans: " + N(BandHi - h, "0.00") + " MHz.";
            if (sr >= 1400 && lo < 10493.7) warn = "1500 kS için 10494–10497 MHz önerilir.";
            else if (sr >= 500 && hi > 10497.1) warn = "500 kS ve üzeri 10497 MHz altında kalmalı.";
            else if (sr <= 333 && f < 10497) warn = "333 kS ve altı için önce 10497 MHz üstünü kullanın.";
            return null;
        }
        static readonly Regex CallRx = new Regex(@"^(?=.*\d)[A-Z0-9]{3,10}(/[A-Z0-9]{1,4})?$");

        EncoderSettings EncCfg()
        {
            return new EncoderSettings { Source = Cfg.S("txSrc"), Call = Cfg.S("call"), Cam = Cfg.S("cam"), Mic = Cfg.S("mic"), CamSize = Cfg.S("camSize"), File = Cfg.S("file"), Codec = Cfg.S("codec"), Hw = Cfg.B("hw"), MicGain = Cfg.D("micGain"), AudioK = (int)Cfg.D("audioK"), RateBps = Dvb.Rate(Cfg.D("txSr") * 1e3, Array.IndexOf(Dvb.ModNames, Cfg.S("txMod")), Cfg.S("txFec")) };
        }

        void Standby(bool on)
        {
            if (on) { var e = EncCfg(); if (!enc.Running || enc.Key != e.Key()) { TxPlayer.Restart(); enc.Start(e); } if (txState == 0) txState = 1; txErr = ""; }
            else { if (txState == 2) TxOff(null); txState = 0; enc.Stop(); TxPlayer.Restart(); }
        }

        Dictionary<string, object> Ptt(bool force)
        {
            string warn, e = BandCheck(Cfg.D("txFreq"), Cfg.D("txSr"), Cfg.D("txAlpha"), out warn); if (txState == 2) return Ok();
            if (!armed) return Err("Önce EMNİYET anahtarını açın.");
            if (scanOn) return Err("Band taranırken yayına geçilemez. Önce TARA tuşuyla taramayı durdurun.");
            if (e != null) return Err(e);
            if (!Dvb.Valid(Cfg.S("txMod"), Cfg.S("txFec"))) return Err("DVB-S2'de " + Cfg.S("txMod") + " " + Cfg.S("txFec") + " yok.");
            if (stuck != null) return Err("Önceki yayının vericisi durdurulamadı. Pluto'nun bağlantısını denetleyin.");
            if (!Demo && !CallRx.IsMatch(Cfg.S("call"))) return Err("Yayın için servis kapağından çağrı işaretinizi girin.");
            if (txState != 1 || !enc.Running) return Err("Kodlayıcı hazır değil. Önce HAZIRLIK'ı açın.");
            if (!enc.Ts.Active) return Err("Kodlayıcı henüz görüntü üretmiyor.");
            if (!force)
            {
                double f = If(Cfg.D("txFreq")) - (Demo ? demoCenter : centerIf), rs = Cfg.D("txSr") * 1e3; bool rx = Demo ? rxWanted : rxRunning && ring.Count > 0;
                if (!rx || !an.InSpan(f, rs)) return Err("Verici kanalı şu an alıcının görüş alanında değil. Kanalın boş olduğunu BATC spektrum monitöründen doğrulayın.", "unseen");
                ChannelResult c; lock (an) c = an.Channel(f, rs); if (c.Present) return Err("Bu kanalda zaten bir yayın var (" + N(c.CnDb, "0.0") + " dB C/N).", "busy");
                if (Cfg.B("txLimit") && double.IsNaN(refDensity)) return Err("Beacon bu kazançta henüz ölçülmedi, bu yüzden güç sınırlayıcı çalışamaz. Önce BEACON düğmesine basıp birkaç saniye bekleyin.", "noref");
            }
            txAbort = false;
            lock (radioLock)
            {
                if (txState == 2) return Ok(); txAbort = false; string x; if (Cfg.B("link") && rxWanted && Math.Abs(Cfg.D("rxFreq") - Cfg.D("txFreq")) < 0.001 && Cfg.D("rxSr") != Cfg.D("txSr")) { Cfg.Set("rxSr", Cfg.D("txSr"), out x); rxDirty = true; Log.Say(0, "Alıcı kendi yayınınızın sembol hızına alındı: " + Cfg.D("txSr") + " kS"); }
                if (!Demo) try { StartTx(); } catch (Exception ex) { txErr = ex.Message; Log.Say(2, "Yayın başlatılamadı: " + ex.Message); Cut(); return Err(ex.Message); }
                txStart = DateTime.UtcNow; limAt = txStart.AddSeconds(3); limN = 0; txErr = ""; txState = 2;
            }
            if (txAbort) { TxOff("Yayın iptal edildi."); return Err("Yayın iptal edildi."); }
            Log.Say(1, "YAYINDA: " + N(Cfg.D("txFreq") - Shift, "0.000") + " MHz, " + Cfg.D("txSr") + " kS, " + Cfg.S("txMod") + " " + Cfg.S("txFec") + (Demo ? " (deneme)" : ""));
            return Ok();
        }

        void StartTx()
        {
            var d = Choose(1); txHw = d[0]; TxRadio t = d[0] == "PlutoSDR" ? new PlutoTx(Cfg.S("pluto")) : (TxRadio)new FileTx(Path.Combine(RecDir(), "yayin-deneme.sdriq"));
            sink = t; double rate = PickRate(); if (t is PlutoTx) { rate = AirRate(); try { t.Prepare(rate); } catch (AppException ex) { if (rate == PickRate()) throw; Log.Say(1, ex.Message + " " + N(PickRate() / 1e6, "0.0") + " MS/s kullanılıyor."); t.Prepare(rate = PickRate()); } if (rxRunning && radio is PlutoRx) { rxDirty = false; Hop(rate, PickCenter(rate)); } } else t.Prepare(rate); double up = Math.Round((Cfg.D("txFreq") - Shift) * 1e6 + Cfg.D("txCorr") * 1e3);
            var m = new Dvbs2Tx((Mod)Array.IndexOf(Dvb.ModNames, Cfg.S("txMod")), Cfg.S("txFec"), Cfg.D("txSr") * 1e3, Cfg.D("txAlpha"), t.Fs); attDirty = false; if (txAbort) return; modu = m; t.Start(m, up, Cfg.D("txAtt"));
        }

        // Kilit beklemez: yayin kesme her zaman hemen calisir
        void Cut()
        {
            modu = null; var t = sink; sink = null; if (t == null) return;
            try { t.Stop(); } catch (Exception ex) { stuck = t; txErr = ex.Message; Log.Say(2, "VERİCİNİN SUSTUĞU DOĞRULANAMADI! Güç katının elektriğini kesin. (" + ex.Message + ")"); }
        }
        public void TxOff(string why)
        {
            txAbort = true; if (txState != 2) return; txState = 1; relDb = double.NaN; Cut(); rxDirty = true; Log.Say(why == null ? 0 : 1, why ?? "Yayın bitti.");
        }

        void Guard()
        {
            if (uiClients > 0) uiSeen = DateTime.UtcNow;
            if (txState != 2) return;
            if ((DateTime.UtcNow - uiSeen).TotalSeconds > 8) TxOff("Panel bağlantısı koptu, yayın kesildi.");
            else if ((DateTime.UtcNow - txStart).TotalMinutes >= Cfg.D("txMax")) TxOff("Süre sınırı doldu (" + Cfg.D("txMax") + " dk), yayın kesildi.");
            else if (!enc.Running) TxOff("Kodlayıcı durdu, yayın kesildi.");
        }

        // Bant plani: QPSK yogunlugu beacon'dan en az 1 dB dusuk olmali. Yalnizca gucu azaltir.
        void Limiter()
        {
            if (txState != 2 || !Cfg.B("txLimit") || double.IsNaN(relDb) || DateTime.UtcNow < limAt) { limN = 0; return; }
            if (relDb <= -0.8) { limN = 0; return; }
            if (++limN < 5) return;
            double a = Math.Min(80, Cfg.D("txAtt") + relDb + 1.2); string e; Cfg.Set("txAtt", Math.Round(a * 4) / 4, out e); attDirty = true; limN = 0; limAt = DateTime.UtcNow.AddSeconds(2.5);
            Log.Say(1, "Güç sınırlayıcı: sinyal beacon'a göre " + N(relDb, "+0.0;-0.0") + " dB, zayıflatma " + N(Cfg.D("txAtt"), "0.0#") + " dB yapıldı.");
        }

        // ---- olcum dongusu ----
        double demoCenter; string demoKey = ""; DemodResult dr = new DemodResult(); ChannelResult cr = new ChannelResult(); double sMer = double.NaN, sPe = double.NaN, sDf = double.NaN; string rxModcod = "";
        static double Ema(double o, double n, double a) { return double.IsNaN(n) ? double.NaN : double.IsNaN(o) ? n : o + (n - o) * a; }

        void MeterLoop()
        {
            var re = new float[65536]; var im = new float[65536]; var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!quit)
            {
                long t0 = clock.ElapsedMilliseconds;
                try
                {
                    bool demo = Demo, on = demo ? rxWanted : rxRunning; double rs = Cfg.D("rxSr") * 1e3; int n = rs < 60e3 || scanOn && on ? 131072 : 65536; if (re.Length != n) { re = new float[n]; im = new float[n]; }
                    bool got = false; double f0 = fs, c0 = centerIf;
                    if (scanOn && on && n == 131072) SweepTick(re, im, demo);
                    else if (scanOn) { }
                    else if (on && demo) { f0 = PickRate(); c0 = demoCenter = PickCenter(f0); DemoBlock(re, im, f0, c0); got = true; }
                    else if (on && DateTime.UtcNow > ringValid && (DateTime.UtcNow - iqAt).TotalSeconds < 1.5) got = ring.Snapshot(re, im);
                    if (got) Measure(re, im, f0, c0, rs, demo);
                    else if (!on && !scanOn) { cr = new ChannelResult(); dr = new DemodResult(); sMer = sPe = sDf = double.NaN; relDb = double.NaN; an.Reset(); }
                    DemoVideo(demo && on && !scanOn); rxTs.Tick(); enc.Ts.Tick(); Guard(); Limiter(); Publish(on, got, f0, c0);
                }
                catch (Exception ex) { Log.Say(2, "Ölçüm: " + ex.Message); Thread.Sleep(500); }
                int left = 80 - (int)(clock.ElapsedMilliseconds - t0); Thread.Sleep(Math.Max(5, left));
            }
        }

        void Measure(float[] re, float[] im, double f0, double c0, double rs, bool demo)
        {
            lock (an) an.Spectrum(re, im, f0, 0.35);
            double fr = If(Cfg.D("rxFreq")) - c0; bool nb = Narrow; if (nb) { rs = 2600; fr += BandScan.Mode(Cfg.D("rxFreq")) == "USB" ? 1550 : 0; } cr = an.Channel(fr, rs); string mod = "QPSK", fec = "3/4"; bool known = false; PlFrame pf = !demo && s2.Locked ? s2.Current : null;
            if (demo) { var s = DemoTuned(); if (s != null) { mod = Dvb.ModNames[(int)s.Mod]; fec = s.Fec; known = true; } }
            else if (pf != null) { mod = Dvb.ModNames[(int)pf.Mod]; fec = pf.Fec; known = true; }
            dr = cr.Present && !nb ? an.Demod(re, im, f0, fr, cr.CoarseHz, rs, Cfg.D("rxAlpha"), (Mod)Array.IndexOf(Dvb.ModNames, mod), fec) : new DemodResult();
            rxModcod = known && (dr.Locked || pf != null) ? mod + " " + fec : ""; if (nb) { s2Feed = false; s2Key = ""; rxModcod = ""; } else if (!demo) SteerS2(f0, c0, fr, rs);
            sMer = Ema(sMer, pf != null && double.IsNaN(dr.Mer) ? s2.SnrDb : dr.Mer, 0.3); sPe = Ema(sPe, dr.PhaseErr, 0.3); sDf = Ema(sDf, dr.FreqHz, 0.3);

            // Beacon referansi: gorusteyken surekli, degilken ayni kazancta hatirlanir
            string key = demo + "|" + Cfg.S("rxDev") + "|" + Cfg.D("rxGain"); if (key != refKey) { refKey = key; refDensity = double.NaN; }
            double fb = If(Beacon) - c0; if (an.InSpan(fb, BeaconSr)) { var b = an.Channel(fb, BeaconSr); if (b.Present && b.CnDb > 2) refDensity = Ema(refDensity, b.DensityDb, 0.1); }
            double own = txState == 2 ? If(Cfg.D("txFreq")) - c0 : fr, ors = txState == 2 ? Cfg.D("txSr") * 1e3 : rs; double r = double.NaN;
            if ((txState == 2 || !nb) && an.InSpan(own, ors)) { var o = txState == 2 ? an.Channel(own, ors) : cr; if (o.Present) r = o.DensityDb - refDensity; }      // dinlenen SSB/CW, DATV beacon'iyla kiyaslanmaz
            relDb = Ema(relDb, r, 0.25);
        }

        // ---- deneme modu ----
        void DemoBlock(float[] re, float[] im, double rate, double center)
        {
            double t = Environment.TickCount / 1000.0; demoDrift = 4200 + 1600 * Math.Sin(t / 23) + 250 * Math.Sin(t / 3.1); var l = new List<SimSignal>(); int k = 0;
            foreach (var s in demoSig) l.Add(new SimSignal { Freq = (s.Freq - Cfg.D("lnbLo")) * 1e6 + demoDrift, Rs = s.Rs, Mod = s.Mod, Fec = s.Fec, SnrDb = s.SnrDb + 0.4 * Math.Sin(t / (4 + k++)) });
            if (center < If(10491.4)) foreach (var s in demoNb) l.Add(new SimSignal { Freq = (s[0] - Cfg.D("lnbLo")) * 1e6 + Cfg.D("lnbCorr") * 1e3, Rs = s[1], SnrDb = s[2] + (s[1] > 2e3 ? 3 * Math.Sin(t / (1.7 + k++ % 5)) : 0) });
            if (txState == 2 && (DateTime.UtcNow - txStart).TotalSeconds > 0.5) l.Add(new SimSignal { Freq = (Cfg.D("txFreq") - Cfg.D("lnbLo")) * 1e6 + demoDrift, Rs = Cfg.D("txSr") * 1e3, Mod = (Mod)Array.IndexOf(Dvb.ModNames, Cfg.S("txMod")), Fec = Cfg.S("txFec"), Alpha = Cfg.D("txAlpha"), SnrDb = 32 - Cfg.D("txAtt") });
            double g = Math.Pow(10, (Cfg.D("rxGain") - 40) / 20); sim.Block(re, im, rate, center, l, 1.2); if (g != 1) for (int i = 0; i < re.Length; i++) { re[i] *= (float)g; im[i] *= (float)g; }
        }
        bool TunedToOwn() { return txState == 2 && Math.Abs(Cfg.D("rxFreq") - Cfg.D("txFreq")) < 0.05 && Cfg.D("rxSr") == Cfg.D("txSr"); }
        SimSignal DemoTuned()
        {
            if (TunedToOwn()) return new SimSignal { Mod = (Mod)Array.IndexOf(Dvb.ModNames, Cfg.S("txMod")), Fec = Cfg.S("txFec") };
            foreach (var s in demoSig) if (Math.Abs(s.Freq - Cfg.D("rxFreq")) < 0.05 && Math.Abs(s.Rs / 1e3 - Cfg.D("rxSr")) < 2) return s; return null;
        }
        void DemoVideo(bool on)
        {
            var s = on ? DemoTuned() : null; bool ok = s != null && dr.Locked && !TunedToOwn() && sMer > Dvb.Threshold(Dvb.ModNames[(int)s.Mod], s.Fec); string key = ok ? s.Freq + "|" + s.Rs : "";
            if (key == demoKey) return; demoKey = key; demoEnc.Stop(); rxTs.Reset(); RxPlayer.Restart(); if (!ok || FF.Path == null) return;
            try { demoEnc.Start(new EncoderSettings { Source = "test", Call = "DENEME", Demo = true, Cam = "", Mic = "", CamSize = "auto", File = "", Codec = "h264", Hw = false, AudioK = 32, RateBps = Dvb.Rate(s.Rs, (int)s.Mod, s.Fec) }); } catch (Exception ex) { Log.Say(1, ex.Message); }
        }

        // ---- panele giden durum ----
        void Publish(bool on, bool got, double f0, double c0)
        {
            bool tsOk = on && rxTs.Active; double thr = double.NaN; string mc = rxModcod; if (mc != "") { int i = mc.IndexOf(' '); thr = Dvb.Threshold(mc.Substring(0, i), mc.Substring(i + 1)); }
            string warn, block = BandCheck(Cfg.D("txFreq"), Cfg.D("txSr"), Cfg.D("txAlpha"), out warn); string mod = Cfg.S("txMod"); double cap = Dvb.Rate(Cfg.D("txSr") * 1e3, Array.IndexOf(Dvb.ModNames, mod), Cfg.S("txFec"));
            var st = new Dictionary<string, object> {
                {"demo", Demo}, {"scan", ScanState()}, {"cfg", Cfg.All()}, {"log", Log.Tail(12)}, {"ff", FF.Path != null},
                {"rx", new Dictionary<string, object> { {"want", rxWanted}, {"on", on}, {"nb", Narrow}, {"mode", BandScan.Mode(Cfg.D("rxFreq"))}, {"err", Demo || on ? "" : rxErr}, {"sig", cr.Present}, {"lock", dr.Locked || on && !Demo && s2.Locked}, {"it", on && !Demo && s2.Decoding ? (object)Math.Round(s2.Iter, 1) : 0}, {"lost", s2.FramesBad}, {"drop", s2.Dropped + iqLost}, {"ts", tsOk}, {"video", RxPlayer.Fresh},
                    {"pow", got ? Json.R(cr.PowerDb, 1) : null}, {"cn", got ? Json.R(cr.CnDb, 1) : null}, {"mer", Json.R(sMer, 2)}, {"thr", Json.R(thr, 2)}, {"df", Json.R(sDf, 0)}, {"pe", Json.R(sPe, 1)}, {"ph", Json.R(dr.Phase, 1)}, {"mc", mc},
                    {"kbps", tsOk ? (object)Math.Round(rxTs.Kbps) : 0}, {"err_s", Math.Round(rxTs.ErrorsPerSec, 1)}, {"errs", rxTs.TotalErrors}, {"nul", Math.Round(rxTs.NullPct)}, {"svc", tsOk ? rxTs.Service : ""}, {"prov", tsOk ? rxTs.Provider : ""}, {"vc", tsOk ? rxTs.VideoCodec : ""}, {"ac", tsOk ? rxTs.AudioCodec : ""}, {"vu", Math.Round(RxPlayer.Vu, 1)}, {"rec", rec != null}, {"recName", recName}, {"recMb", Math.Round(recBytes / 1e6, 1)}, {"temp", Json.R(temp, 1)} } },
                {"tx", new Dictionary<string, object> { {"state", txState}, {"armed", armed}, {"err", enc.Error ?? txErr}, {"block", block ?? ""}, {"warn", warn ?? ""}, {"cap", Math.Round(cap / 1000)}, {"kbps", txState > 0 && enc.Ts.Active ? (object)Math.Round(enc.Ts.Kbps) : 0}, {"nul", Math.Round(enc.Ts.NullPct)}, {"info", txState > 0 ? enc.Info : ""}, {"video", TxPlayer.Fresh}, {"vu", Math.Round(TxPlayer.Vu, 1)},
                    {"modp", txState == 2 ? Json.R(Demo ? -7.0 : modu != null ? modu.RmsDb : double.NaN, 1) : null}, {"rel", Json.R(relDb, 1)}, {"ref", !double.IsNaN(refDensity)}, {"sec", txState == 2 ? (object)Math.Round((DateTime.UtcNow - txStart).TotalSeconds) : 0}, {"up", Math.Round(Cfg.D("txFreq") - Shift, 4)}, {"fecs", Dvb.FecsFor(mod)} } } };
            object sp = scanSpec; if (scanOn && sp != null) st["spec"] = sp; else if (got) st["spec"] = Spec(an, f0, c0, Narrow ? Analyzer.NFft : 512);
            if (dr.I != null) { int n = Math.Min(400, dr.I.Length); var b = new byte[n * 2]; for (int i = 0; i < n; i++) { b[2 * i] = B(dr.I[i] * 60 + 128); b[2 * i + 1] = B(dr.Q[i] * 60 + 128); } st["con"] = Convert.ToBase64String(b); }
            string j = Json.Write(st); lock (Tick) { StateJson = j; TickNo++; Monitor.PulseAll(Tick); }
        }
        static byte B(double v) { return (byte)Math.Max(0, Math.Min(255, Math.Round(v))); }

        object ScanState()
        {
            var l = scan.List; var o = new object[l.Length]; for (int i = 0; i < o.Length; i++) o[i] = new object[] { l[i].F, l[i].Sr, Math.Round(l[i].Cn, 1), l[i].Nb ? 1 : 0 };
            return new Dictionary<string, object> { { "on", scanOn }, { "i", scanAt }, { "n", scanPlan.Length }, { "sweeps", scan.Sweeps }, { "lnb", Json.R(scan.LnbKhz, 1) }, { "list", o } };
        }
        object Spec(Analyzer an, double f0, double c0, int N)
        {
            int K = Analyzer.NFft / N; var b = new byte[N]; var p = an.Psd;
            for (int i = 0; i < N; i++) { double s = 0; for (int k = 0; k < K; k++) s += p[i * K + k]; b[i] = B((10 * Math.Log10(Math.Max(s / K / an.NoiseDensity, 1e-3)) + 4) * 6); }
            return new Dictionary<string, object> { { "c", Math.Round(DlOf(c0), 6) }, { "s", f0 / 1e6 }, { "d", Convert.ToBase64String(b) } };
        }

        // ---- komutlar ----
        static Dictionary<string, object> Ok() { return new Dictionary<string, object> { { "ok", true } }; }
        static Dictionary<string, object> Err(string m, string code = "") { return new Dictionary<string, object> { { "ok", false }, { "err", m }, { "code", code } }; }

        static readonly HashSet<string> RxKeys = new HashSet<string> { "rxFreq", "rxSr", "rxGain", "lnbLo", "lnbCorr", "rate" };
        static readonly HashSet<string> TxLocked = new HashSet<string> { "txFreq", "txSr", "txMod", "txFec", "txAlpha", "txSrc", "cam", "mic", "camSize", "micGain", "file", "codec", "hw", "audioK", "call", "txDev", "rxDev", "demo", "link", "lnbLo", "txCorr", "rate", "pluto", "iqFile", "ffmpeg", "txMax" };
        static readonly HashSet<string> EncKeys = new HashSet<string> { "txSr", "txMod", "txFec", "txSrc", "cam", "mic", "camSize", "micGain", "file", "codec", "hw", "audioK", "call" };

        public Dictionary<string, object> Command(Dictionary<string, object> c)
        {
            try
            {
                string cmd = Convert.ToString(Json.Get(c, "cmd")); bool on = Json.Get(c, "on") is bool && (bool)Json.Get(c, "on");
                switch (cmd)
                {
                    case "set": return SetMany(Json.Get(c, "v") as Dictionary<string, object>);
                    case "scan": return Sweep(on);
                    case "rx": if (!on) EndSweep(); rxWanted = on; rxErr = ""; rxRetry = DateTime.MinValue; if (!on) { if (txState == 2 && !Demo) Log.Say(1, "Alıcı kapandı: güç sınırlayıcı artık ölçüm yapamaz."); StopRec(); } return Ok();
                    case "standby": Standby(on); return Ok();
                    case "arm": armed = on; if (!on) TxOff(null); return Ok();
                    case "ptt": if (!on) { TxOff(null); return Ok(); } return Ptt(Json.Get(c, "force") is bool && (bool)Json.Get(c, "force"));
                    case "rec": return on ? StartRec() : StopRec();
                    case "cal":
                        if (Demo) return Err("Kalibrasyon deneme modunda kapalı.");
                        if (Math.Abs(Cfg.D("rxFreq") - Beacon) > 0.001 || !dr.Locked || double.IsNaN(sDf)) return Err("Önce beacon'a (10491,500 MHz, 1500 kS) ayarlayıp kilitlenmesini bekleyin.");
                        { string e; double k = Cfg.D("lnbCorr") + sDf / 1000; Cfg.Set("lnbCorr", Math.Round(k, 3), out e); afcHz = 0; rxDirty = true; Cfg.Save(); Log.Say(0, "LNB düzeltmesi: " + N(k, "0.00") + " kHz"); return Ok(); }
                    
                    default: return Err("Bilinmeyen komut");
                }
            }
            catch (Exception ex) { Log.Say(2, ex.Message); return Err(ex.Message); }
        }

        Dictionary<string, object> SetMany(Dictionary<string, object> v)
        {
            if (v == null) return Err("Boş ayar"); bool encCh = false, rxCh = false;
            foreach (var k in v.Keys) if (txState == 2 && TxLocked.Contains(k)) return Err("Yayındayken bu ayar kilitli.");
            if (v.ContainsKey("rxFreq") || v.ContainsKey("txFreq") && Cfg.B("link")) EndSweep();      // bir yere ayarlanmak taramayi bitirir
            foreach (var kv in v)
            {
                string old = Cfg.S(kv.Key == "" ? "call" : kv.Key), e; if (!Cfg.Set(kv.Key, kv.Value, out e)) return Err(e); if (Cfg.S(kv.Key) == old) continue;
                if (RxKeys.Contains(kv.Key)) rxCh = true; if (EncKeys.Contains(kv.Key)) encCh = true; if (kv.Key == "txAtt") attDirty = true;
                if (kv.Key == "demo" || kv.Key == "rxDev" || kv.Key == "pluto" || kv.Key == "rate") rateCap = double.MaxValue; if (kv.Key == "demo" || kv.Key == "rxDev") { EndSweep(); scan.Clear(); }
                if (kv.Key == "demo") { Standby(false); armed = false; demoEnc.Stop(); demoKey = ""; rxWanted = false; rxTs.Reset(); RxPlayer.Restart(); ring.Clear(); an.Reset(); }
                if (kv.Key == "rxDev" || kv.Key == "iqFile" || kv.Key == "pluto") { if (rxRunning) lock (radioLock) StopRx(); rxErr = ""; rxRetry = DateTime.MinValue; }
                if (kv.Key == "ffmpeg") FF.Path = FF.Find(Cfg.S("ffmpeg"));
                if (kv.Key == "rxFreq" || kv.Key == "rxSr") { afcHz = 0; sMer = sPe = sDf = double.NaN; if (!Demo) { rxTs.Reset(); RxPlayer.Restart(); } }
                if (kv.Key == "txMod" && !Dvb.Valid(Cfg.S("txMod"), Cfg.S("txFec"))) Cfg.Set("txFec", "3/4", out e);
                if (Cfg.B("link") && txState != 2 && (kv.Key == "rxFreq" || kv.Key == "link") && Cfg.D("rxFreq") > UserLo) Cfg.Set("txFreq", Cfg.D("rxFreq"), out e);
                if (Cfg.B("link") && kv.Key == "txFreq") { Cfg.Set("rxFreq", Cfg.D("txFreq"), out e); rxCh = true; }
            }
            if (rxCh) rxDirty = true; Cfg.Save();
            if (encCh && txState == 1) try { Standby(true); } catch (Exception ex) { Standby(false); return Err(ex.Message); }
            return Ok();
        }

        string RecDir() { string d = Cfg.S("recDir"); if (d == "") d = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "kayitlar"); Directory.CreateDirectory(d); return d; }
        Dictionary<string, object> StartRec()
        {
            if (!rxTs.Active) return Err("Kaydedilecek yayın yok."); string s = Regex.Replace(rxTs.Service, @"[^A-Za-z0-9\-]", "_");
            lock (recLock) { if (rec != null) return Ok(); recName = DateTime.Now.ToString("yyyyMMdd-HHmmss") + (s == "" ? "" : "-" + s) + ".ts"; recBytes = 0; rec = new FileStream(Path.Combine(RecDir(), recName), FileMode.CreateNew); } Log.Say(0, "Kayıt: " + recName); return Ok();
        }
        Dictionary<string, object> StopRec() { lock (recLock) if (rec != null) { rec.Dispose(); rec = null; Log.Say(0, "Kayıt bitti: " + recName); } return Ok(); }

        public void UiJoin(int d) { Interlocked.Add(ref uiClients, d); uiSeen = DateTime.UtcNow; }
        public int UiClients { get { return uiClients; } }
        public double UiIdle { get { return uiClients > 0 ? 0 : (DateTime.UtcNow - uiSeen).TotalSeconds; } }

        public void Shutdown()
        {
            if (quit) return; TxOff("Program kapanıyor, yayın kesildi."); quit = true; StopRec(); enc.Stop(); demoEnc.Stop(); s2.Dispose(); RxPlayer.Dispose(); TxPlayer.Dispose();
            try { StopRx(); } catch { } Cfg.Save();
        }
    }
}
