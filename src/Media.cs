// FFmpeg katmani: TS -> ekran (MJPEG + PCM) ve kaynak -> TS (yayin kodlayicisi).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Qo100
{
    // Program cokse bile alt surecler (ffmpeg) arkada kalmasin
    static class Job
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string n);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr h, int c, IntPtr i, uint l);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr h, IntPtr p);
        static readonly IntPtr job = Make();
        static IntPtr Make()
        {
            IntPtr h = CreateJobObject(IntPtr.Zero, null); int n = IntPtr.Size == 8 ? 144 : 112; IntPtr m = Marshal.AllocHGlobal(n);
            for (int i = 0; i < n; i++) Marshal.WriteByte(m, i, 0);
            Marshal.WriteInt32(m, 16, 0x2000); SetInformationJobObject(h, 9, m, (uint)n); Marshal.FreeHGlobal(m); return h;
        }
        public static void Add(Process p) { try { AssignProcessToJobObject(job, p.Handle); } catch { } }
    }

    static class FF
    {
        public static string Path;
        public static string Find(string cfg)
        {
            if (!string.IsNullOrEmpty(cfg) && File.Exists(cfg)) return cfg;
            string here = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe"); if (File.Exists(here)) return here;
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) try { string p = System.IO.Path.Combine(d.Trim(), "ffmpeg.exe"); if (d.Trim() != "" && File.Exists(p)) return p; } catch (ArgumentException) { }
            string wg = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Packages");
            try { if (Directory.Exists(wg)) foreach (var d in Directory.GetDirectories(wg, "*FFmpeg*")) { var f = Directory.GetFiles(d, "ffmpeg.exe", SearchOption.AllDirectories); if (f.Length > 0) return f[0]; } } catch { }
            return null;
        }

        public static Process Start(string args, bool stdin)
        {
            if (Path == null) throw new AppException("FFmpeg bulunamadı. Servis kapağından yolunu girin.");
            var p = Process.Start(new ProcessStartInfo(Path, "-hide_banner -nostats " + args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8 });
            Job.Add(p); return p;
        }

        public static void Stop(Process p) { if (p == null) return; try { if (!p.HasExited) p.Kill(); } catch { } try { p.Dispose(); } catch { } }

        // Kamera ve mikrofon listesi: [ad, dshow kimligi]
        public static Dictionary<string, object> Devices()
        {
            var v = new List<object>(); var a = new List<object>();
            var p = Start("-list_devices true -f dshow -i dummy", false); string t = p.StandardError.ReadToEnd(); p.WaitForExit(5000);
            var lines = t.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var m = Regex.Match(lines[i], "\"(.+)\" \\((video|audio|none)\\)"); if (!m.Success) continue;
                string id = m.Groups[1].Value; if (i + 1 < lines.Length) { var n = Regex.Match(lines[i + 1], "Alternative name \"(.+)\""); if (n.Success) id = n.Groups[1].Value; }
                (m.Groups[2].Value == "audio" ? a : v).Add(new object[] { m.Groups[1].Value, id });
            }
            return new Dictionary<string, object> { { "video", v }, { "audio", a } };
        }
    }

    // TS girer; son JPEG kare ve PCM ses cikar. Cozumleyici olurse kendiliginden yeniden kurulur.
    class Player : IDisposable
    {
        class Branch
        {
            public Process P; public BlockingCollection<byte[]> Q; public DateTime Start; public volatile bool Dead;
        }
        readonly string name; readonly int width; readonly bool wantAudio; Branch vid, aud; readonly object sync = new object();
        public byte[] Frame; public int FrameNo; public DateTime FrameTime = DateTime.MinValue;
        public double VuRms = -90, VuPeak = -90; DateTime vuTime;
        public event Action<byte[]> Pcm;
        volatile bool disposed;

        public Player(string name, int width, bool audio) { this.name = name; this.width = width; wantAudio = audio; }
        public bool Fresh { get { return (DateTime.UtcNow - FrameTime).TotalSeconds < 2; } }
        public double Vu { get { return (DateTime.UtcNow - vuTime).TotalSeconds < 0.6 ? VuRms : -90; } }

        public void Feed(byte[] d)
        {
            if (disposed || FF.Path == null) return;
            lock (sync)
            {
                Ensure(ref vid, "-an -vf \"scale=" + width + ":-2:flags=fast_bilinear,fps=25\" -c:v mjpeg -q:v 4 -f image2pipe pipe:1", ReadVideo);
                if (wantAudio) Ensure(ref aud, "-vn -f s16le -ar 48000 -ac 2 pipe:1", ReadAudio);
                Push(vid, d); Push(aud, d);
            }
        }
        static void Push(Branch b, byte[] d) { if (b != null && !b.Dead && !b.Q.TryAdd(d)) { byte[] x; b.Q.TryTake(out x); b.Q.TryAdd(d); } }

        void Ensure(ref Branch b, string outArgs, Action<Branch> reader)
        {
            if (b != null && !b.Dead) return;
            if (b != null) { if ((DateTime.UtcNow - b.Start).TotalSeconds < 2) return; Close(b); }
            var n = new Branch { Q = new BlockingCollection<byte[]>(4000), Start = DateTime.UtcNow };
            try { n.P = FF.Start("-loglevel error -fflags +genpts+discardcorrupt+nobuffer -err_detect ignore_err -analyzeduration 1500000 -probesize 800000 -f mpegts -i pipe:0 " + outArgs, true); }
            catch (Exception ex) { Log.Say(2, name + ": " + ex.Message); n.Dead = true; b = n; return; }
            b = n;
            Go(() => { try { var s = n.P.StandardInput.BaseStream; foreach (var d in n.Q.GetConsumingEnumerable()) { s.Write(d, 0, d.Length); if (n.Q.Count == 0) s.Flush(); } s.Close(); } catch { } n.Dead = true; });
            Go(() => { try { reader(n); } catch { } n.Dead = true; });
            Go(() => { try { while (n.P.StandardError.ReadLine() != null) { } } catch { } });
        }
        static void Go(ThreadStart f) { new Thread(f) { IsBackground = true }.Start(); }

        void ReadVideo(Branch b)
        {
            var s = b.P.StandardOutput.BaseStream; var buf = new byte[65536]; var ms = new MemoryStream(); int prev = 0, n; bool inside = false;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
                for (int i = 0; i < n; i++)
                {
                    int c = buf[i];
                    if (!inside) { if (prev == 0xFF && c == 0xD8) { inside = true; ms.SetLength(0); ms.WriteByte(0xFF); ms.WriteByte(0xD8); } }
                    else
                    {
                        ms.WriteByte((byte)c);
                        if (prev == 0xFF && c == 0xD9) { inside = false; var f = ms.ToArray(); lock (this) { Frame = f; FrameNo++; FrameTime = DateTime.UtcNow; Monitor.PulseAll(this); } }
                    }
                    prev = c;
                }
        }

        void ReadAudio(Branch b)
        {
            var s = b.P.StandardOutput.BaseStream; var buf = new byte[3840]; int have = 0, n;   // 20 ms
            while ((n = s.Read(buf, have, buf.Length - have)) > 0)
            {
                have += n; if (have < buf.Length) continue; have = 0; Sound((byte[])buf.Clone());
            }
        }

        // 20 ms'lik 48 kHz stereo parca: hoparlore ve ses gostergesine
        public void Sound(byte[] d)
        {
            double e = 0, pk = 0; for (int i = 0; i < d.Length; i += 2) { double x = BitConverter.ToInt16(d, i) / 32768.0; e += x * x; if (Math.Abs(x) > pk) pk = Math.Abs(x); }
            double r = 10 * Math.Log10(e / (d.Length / 2) + 1e-9); VuRms = r > VuRms ? VuRms + (r - VuRms) * 0.35 : VuRms + (r - VuRms) * 0.12; VuPeak = 20 * Math.Log10(pk + 1e-5); vuTime = DateTime.UtcNow;
            var h = Pcm; if (h != null) h(d);
        }

        static void Close(Branch b) { if (b == null) return; b.Dead = true; try { b.Q.CompleteAdding(); } catch { } FF.Stop(b.P); }
        public void Restart() { lock (sync) { Close(vid); Close(aud); vid = aud = null; } }
        public void Dispose() { disposed = true; Restart(); lock (this) Monitor.PulseAll(this); }
    }

    class EncoderSettings
    {
        public string Source, Call, Cam, Mic, CamSize, File, Codec; public bool Hw, Demo; public double RateBps, MicGain; public int AudioK;
        public string Key() { return Json.Write(this); }
    }

    // Secilen kaynagi, DVB-S2 net hizina tam oturan sabit hizli TS'e cevirir.
    class TxEncoder : IDisposable
    {
        Process p; volatile bool stop; readonly Action<byte[]> sink; public readonly TsAnalyzer Ts = new TsAnalyzer();
        public string Error, Info = "", Key = ""; public bool Running { get { try { return p != null && !p.HasExited; } catch { return false; } } }
        static bool? nvenc; string lastErr = "";
        public TxEncoder(Action<byte[]> sink) { this.sink = sink; }

        static bool HasNvenc()
        {
            if (nvenc.HasValue) return nvenc.Value;
            try { var t = FF.Start("-loglevel error -f lavfi -i color=size=320x240:rate=25:duration=0.2 -c:v hevc_nvenc -f null -", false); t.StandardError.ReadToEnd(); nvenc = t.WaitForExit(8000) && t.ExitCode == 0; } catch { nvenc = false; }
            return nvenc.Value;
        }

        // Net hiza gore cozunurluk
        public static string[] Picture(double bps)
        {
            if (bps >= 1500e3) return new[] { "1280", "720", "25" };
            if (bps >= 700e3) return new[] { "960", "540", "25" };
            if (bps >= 330e3) return new[] { "640", "360", "25" };
            if (bps >= 150e3) return new[] { "480", "270", "15" };
            return new[] { "320", "180", "10" };
        }

        static string Txt(string s) { return Regex.Replace(s, @"[^A-Za-z0-9/\- ]", ""); }

        public void Start(EncoderSettings e)
        {
            Stop(); stop = false; Error = null; Ts.Reset(); Key = e.Key();
            string[] pic = Picture(e.RateBps); int w = int.Parse(pic[0]), h = int.Parse(pic[1]), fps = int.Parse(pic[2]);
            // %2 pay: kalan boslugu modulator bos paketle doldurur, tampon hic tasmaz
            int mux = (int)(e.RateBps * 0.98), ak = e.RateBps < 80e3 ? 12 : e.RateBps < 150e3 ? 16 : (int)Math.Min(e.AudioK, e.RateBps / 10000 + 8);
            int vb = (int)((mux - ak * 1000 * 1.12 - 14000) * 0.90); if (vb < 14000) throw new AppException("Bu sembol hızı görüntü için çok düşük.");
            string call = Txt(e.Call == "" ? "QO-100" : e.Call), font = "fontfile='C\\:/Windows/Fonts/bahnschrift.ttf'";
            string card = "-re -f lavfi -i \"smptehdbars=size=" + w + "x" + h + ":rate=" + fps + "\" -re -f lavfi -i \"" + (e.Demo ? "aevalsrc=0.3*sin(2*PI*660*t)*exp(-5*mod(t\\,2)):s=48000" : "sine=frequency=1000:sample_rate=48000,volume=3dB") + "\"";   // 1 kHz, -18 dBFS = 0 VU
            string input, vf = "", map = "-map 0:v:0 -map 1:a:0", af = "volume=" + e.MicGain.ToString("0.0", CultureInfo.InvariantCulture) + "dB,aresample=async=1000";
            string tone = "aresample=async=1000";
            string label = "drawtext=" + font + ":text='" + (e.Demo ? "DENEME - CANLI DEGIL" : call) + "':fontsize=h/8:fontcolor=white:box=1:boxcolor=black@0.75:boxborderw=h/60:x=(w-tw)/2:y=h*0.30,drawtext=" + font + ":text='QO-100  %{gmtime\\:%H\\\\\\:%M\\\\\\:%S} UTC':fontsize=h/14:fontcolor=white:box=1:boxcolor=black@0.75:boxborderw=h/80:x=(w-tw)/2:y=h*0.47";
            string mic = e.Mic == "" ? "-f lavfi -i anullsrc=r=48000:cl=stereo" : "-f dshow -audio_buffer_size 50 -rtbufsize 20M -i audio=\"" + e.Mic + "\"";
            switch (e.Source)
            {
                case "cam":
                    if (e.Cam == "") throw new AppException("Kamera seçilmedi (servis kapağı).");
                    input = "-f dshow -rtbufsize 200M " + (e.CamSize == "auto" ? "" : "-video_size " + e.CamSize + " ") + "-i video=\"" + e.Cam + "\" " + mic; break;
                case "screen": input = "-f gdigrab -framerate " + fps + " -i desktop " + mic; break;
                case "file":
                    if (!File.Exists(e.File)) throw new AppException("Yayınlanacak dosya bulunamadı.");
                    input = "-re -stream_loop -1 -i \"" + e.File + "\" -f lavfi -i anullsrc=r=48000:cl=stereo"; map = "-map 0:v:0 " + (HasAudio(e.File) ? "-map 0:a:0" : "-map 1:a:0"); tone = af; break;
                case "obs": input = "-listen 1 -f flv -i rtmp://127.0.0.1:1935/live/qo100"; map = "-map 0:v:0 -map 0:a:0"; tone = af; break;
                default: input = card; vf = "," + label; break;
            }
            if (e.Source == "cam" || e.Source == "screen") tone = af;
            string scale = "scale=" + w + ":" + h + ":force_original_aspect_ratio=decrease,pad=" + w + ":" + h + ":(ow-iw)/2:(oh-ih)/2,setsar=1,fps=" + fps + vf + ",format=yuv420p";
            bool nv = e.Hw && HasNvenc(); int gop = fps * 2;
            string br = "-b:v " + vb + " -maxrate " + vb + " -bufsize " + vb / 2 + " -g " + gop;
            string enc = e.Codec == "h264"
                ? (nv ? "-c:v h264_nvenc -preset p5 -tune ll -rc cbr -forced-idr 1 " : "-c:v libx264 -preset veryfast -tune zerolatency ") + br
                : (nv ? "-c:v hevc_nvenc -preset p5 -tune ll -rc cbr -forced-idr 1 " : "-c:v libx265 -preset superfast -tune zerolatency -x265-params log-level=error ") + br;
            // PID'ler AMSAT-DL/BATC tavsiyesi: PMT 32, video 256, ses 257; servis adi = cagri isareti
            string mxo = "-f mpegts -muxrate " + mux + " -mpegts_pmt_start_pid 32 -streamid 0:256 -streamid 1:257 -pcr_period 40 -pat_period 0.4 -sdt_period 1 -metadata service_name=\"" + call + "\" -metadata service_provider=\"QO-100\" -flush_packets 1 -max_delay 400000 pipe:1";
            Info = w + "x" + h + "@" + fps + "  " + (e.Codec == "h264" ? "H.264" : "H.265") + "  " + vb / 1000 + "k + AAC " + ak + "k";
            var q = FF.Start("-loglevel warning " + input + " " + map + " -vf \"" + scale + "\" -af \"" + tone + "\" " + enc + " -c:a aac -b:a " + ak + "k -ac " + (ak < 48 ? 1 : 2) + " -ar 48000 " + mxo, false);
            p = q;
            new Thread(() => Pump(q)) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
            new Thread(() => { try { string l; while ((l = q.StandardError.ReadLine()) != null) lastErr = l; } catch { } }) { IsBackground = true }.Start();
        }

        static bool HasAudio(string f)
        {
            var t = FF.Start("-i \"" + f + "\"", false); string s = t.StandardError.ReadToEnd(); t.WaitForExit(5000); return s.Contains("Audio:");
        }

        void Pump(Process q)
        {
            const int N = 1316; var buf = new byte[N]; int have = 0, n;
            try
            {
                var s = q.StandardOutput.BaseStream;
                while ((n = s.Read(buf, have, N - have)) > 0) { have += n; if (have < N) continue; have = 0; var d = (byte[])buf.Clone(); Ts.Feed(d, 0, N); sink(d); }
            }
            catch { }
            if (!stop && q == p) { Thread.Sleep(200); Error = "Kodlayıcı durdu" + (lastErr != "" ? ": " + lastErr : ""); Log.Say(2, Error); }
        }

        public void Stop() { stop = true; var q = p; p = null; Key = ""; FF.Stop(q); }
        public void Dispose() { Stop(); }
    }
}
