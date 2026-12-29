// Yerel web sunucusu ve program girisi. Panel yalnizca bu bilgisayardan acilir.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("TADATV")]
[assembly: AssemblyProduct("TADATV - QO-100 DATV İstasyonu")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Qo100
{
    class Server
    {
        readonly HttpListener l = new HttpListener(); readonly Station st; readonly string webDir; volatile bool stop;
        public Server(Station s, int port, string web) { st = s; webDir = web; l.Prefixes.Add("http://localhost:" + port + "/"); }
        public void Start() { l.Start(); new Thread(Loop) { IsBackground = true }.Start(); }
        public void Stop() { stop = true; try { l.Close(); } catch { } }

        void Loop() { while (!stop) { HttpListenerContext c; try { c = l.GetContext(); } catch { return; } new Thread(() => { try { Handle(c); } catch { } finally { try { c.Response.Close(); } catch { } } }) { IsBackground = true }.Start(); } }

        void Handle(HttpListenerContext c)
        {
            string p = c.Request.Url.AbsolutePath, site = c.Request.Headers["Sec-Fetch-Site"]; var r = c.Response; r.Headers["Cache-Control"] = "no-store"; r.Headers["X-Content-Type-Options"] = "nosniff";
            // Baska bir web sitesi vericiyi calistiramasin, kamera goruntusunu cekemesin
            if (site != null && site != "same-origin" && site != "none") { r.StatusCode = 403; return; }
            if (c.Request.HttpMethod == "POST")
            {
                if (p == "/bye") { st.TxOff("Panel kapandı, yayın kesildi."); return; }
                if (p != "/cmd" || c.Request.Headers["X-Panel"] != "1") { r.StatusCode = 403; return; }
                using (var sr = new StreamReader(c.Request.InputStream, Encoding.UTF8)) Text(r, Json.Write(st.Command(Json.Read(sr.ReadToEnd()))), "application/json"); return;
            }
            switch (p)
            {
                case "/": File(r, "index.html", "text/html; charset=utf-8"); break;
                case "/panel.css": File(r, "panel.css", "text/css; charset=utf-8"); break;
                case "/panel.js": File(r, "panel.js", "text/javascript; charset=utf-8"); break;
                case "/ping": Text(r, "qo100", "text/plain"); break;
                case "/events": Events(r); break;
                case "/rx.mjpg": Mjpeg(r, st.RxPlayer); break;
                case "/tx.mjpg": Mjpeg(r, st.TxPlayer); break;
                case "/rx.pcm": Pcm(r); break;
                case "/devices": Text(r, Devices(), "application/json"); break;
                default: r.StatusCode = 404; break;
            }
        }

        string Devices()
        {
            var d = new Dictionary<string, object>(); try { d["av"] = FF.Path == null ? null : FF.Devices(); } catch (Exception ex) { d["avErr"] = ex.Message; }
            d["rx"] = st.Radios(0); d["tx"] = st.Radios(1); d["rtl"] = RtlRx.Load(); d["ffExe"] = FF.Path ?? ""; return Json.Write(d);
        }
        static void Text(HttpListenerResponse r, string s, string type) { var b = Encoding.UTF8.GetBytes(s); r.ContentType = type; r.ContentLength64 = b.Length; r.OutputStream.Write(b, 0, b.Length); }
        void File(HttpListenerResponse r, string name, string type)
        {
            byte[] b; if (webDir != null) b = System.IO.File.ReadAllBytes(Path.Combine(webDir, name));
            else using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) { b = new byte[s.Length]; s.Read(b, 0, b.Length); }
            r.ContentType = type; r.ContentLength64 = b.Length; r.OutputStream.Write(b, 0, b.Length);
        }

        void Events(HttpListenerResponse r)
        {
            r.ContentType = "text/event-stream"; r.SendChunked = true; st.UiJoin(1);
            try { int no = 0; while (!stop) { string j; lock (st.Tick) { if (st.TickNo == no) Monitor.Wait(st.Tick, 1000); no = st.TickNo; j = st.StateJson; } var b = Encoding.UTF8.GetBytes("data: " + j + "\n\n"); r.OutputStream.Write(b, 0, b.Length); r.OutputStream.Flush(); } }
            finally { st.UiJoin(-1); }
        }

        void Mjpeg(HttpListenerResponse r, Player p)
        {
            r.ContentType = "multipart/x-mixed-replace; boundary=kare"; r.SendChunked = true; int no = -1;
            while (!stop)
            {
                byte[] f; lock (p) { if (p.FrameNo == no) Monitor.Wait(p, 1000); if (p.FrameNo == no || p.Frame == null) { if (stop) return; f = null; } else { no = p.FrameNo; f = p.Frame; } }
                if (f == null) continue; var h = Encoding.ASCII.GetBytes("--kare\r\nContent-Type: image/jpeg\r\nContent-Length: " + f.Length + "\r\n\r\n"); var o = r.OutputStream; o.Write(h, 0, h.Length); o.Write(f, 0, f.Length); o.Write(new byte[] { 13, 10 }, 0, 2); o.Flush();
            }
        }

        void Pcm(HttpListenerResponse r)
        {
            r.ContentType = "application/octet-stream"; r.SendChunked = true;
            using (var q = new System.Collections.Concurrent.BlockingCollection<byte[]>(50))
            {
                Action<byte[]> h = d => { try { q.TryAdd(d); } catch { } }; st.RxPlayer.Pcm += h;
                try { while (!stop) { byte[] d; if (q.TryTake(out d, 1000)) { r.OutputStream.Write(d, 0, d.Length); r.OutputStream.Flush(); } } } finally { st.RxPlayer.Pcm -= h; }
            }
        }
    }

    static class Program
    {
        static string Arg(string[] a, string n) { int i = Array.IndexOf(a, n); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

        [STAThread]
        static int Main(string[] a)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture; Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            int port; if (!int.TryParse(Arg(a, "--port") ?? "8910", out port)) port = 8910; bool win = Array.IndexOf(a, "--penceresiz") < 0; string url = "http://localhost:" + port + "/";
            string data = Arg(a, "--veri") ?? AppDomain.CurrentDomain.BaseDirectory; Log.Init(data);
            try { var q = WebRequest.Create(url + "ping"); q.Timeout = 800; q.Proxy = null; using (var r = new StreamReader(q.GetResponse().GetResponseStream())) if (r.ReadToEnd() == "qo100") { if (win) Open(url); return 0; } } catch { }

            var st = new Station(new Config(Path.Combine(data, "ayarlar.json"))); var srv = new Server(st, port, Arg(a, "--web"));
            try { srv.Start(); } catch (Exception ex) { st.Shutdown(); MessageBox.Show("Panel sunucusu açılamadı (port " + port + "): " + ex.Message, "TADATV", MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
            AppDomain.CurrentDomain.ProcessExit += (s, e) => st.Shutdown(); AppDomain.CurrentDomain.UnhandledException += (s, e) => { Log.Say(2, "Beklenmeyen hata: " + e.ExceptionObject); st.Shutdown(); };
            Microsoft.Win32.SystemEvents.SessionEnding += (s, e) => st.Shutdown(); Microsoft.Win32.SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode == Microsoft.Win32.PowerModes.Suspend) st.TxOff("Bilgisayar uykuya geçiyor, yayın kesildi."); };
            Log.Say(0, "İstasyon açıldı."); if (win) Open(url);
            // Panel kapaninca program da kapanir
            bool seen = false; DateTime start = DateTime.UtcNow;
            while (true) { Thread.Sleep(500); if (st.UiClients > 0) seen = true; if (win && (seen ? st.UiIdle > 12 : (DateTime.UtcNow - start).TotalMinutes > 3)) break; }
            st.Shutdown(); srv.Stop(); return 0;
        }

        // Profil klasorunun adi eski kaldi: degisirse kullanicinin pencere boyu ve konumu kaybolur
        // Oturum acma kapali: yoksa Edge, Windows hesabina baglanip tarama verisini bu pencereye esitliyor
        static void Open(string url)
        {
            foreach (var b in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
            {
                string e = Path.Combine(Environment.GetFolderPath(b), @"Microsoft\Edge\Application\msedge.exe"); if (!File.Exists(e)) continue;
                try { string prof = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QO100-DATV", "pencere"); Process.Start(new ProcessStartInfo(e, "--app=" + url + " --disable-sync --allow-browser-signin=false --disable-features=msForceBrowserSignIn,msImplicitSignin --user-data-dir=\"" + prof + "\" --no-first-run --no-default-browser-check --autoplay-policy=no-user-gesture-required --window-size=1640,1040") { UseShellExecute = false }); return; } catch { }
            }
            Process.Start(url);
        }
    }
}
