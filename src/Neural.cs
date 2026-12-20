using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MacVoice
{
    interface IEngine : IDisposable
    {
        event Action<string, string, float> Heard; event Action<bool> Speaking; event Action<int> Level; event Action<bool> MicChanged;
        void Load(); void Listen(); void LoadStatic(); void Modes(); void SetNames(IEnumerable<Target> t);
    }

    /// Offline neural speech-to-text (a Parakeet model run by sherpa-onnx). Used when the "engine" folder sits beside the exe.
    sealed class Neural : IEngine
    {
        public event Action<string, string, float> Heard; public event Action<bool> Speaking; public event Action<int> Level; public event Action<bool> MicChanged;
        const string Dll = "sherpa-onnx-c-api"; const int Rate = 16000, Window = 512, Buffers = 64;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string f, IntPtr z, uint flags);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SherpaOnnxCreateOfflineRecognizer(IntPtr cfg);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SherpaOnnxCreateOfflineStream(IntPtr rec);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void SherpaOnnxDestroyOfflineStream(IntPtr s);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void SherpaOnnxAcceptWaveformOffline(IntPtr s, int rate, float[] d, int n);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void SherpaOnnxDecodeOfflineStream(IntPtr rec, IntPtr s);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SherpaOnnxGetOfflineStreamResult(IntPtr s);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void SherpaOnnxDestroyOfflineRecognizerResult(IntPtr r);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SherpaOnnxCreateVoiceActivityDetector(IntPtr cfg, float seconds);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void SherpaOnnxVoiceActivityDetectorAcceptWaveform(IntPtr v, float[] d, int n);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int SherpaOnnxVoiceActivityDetectorEmpty(IntPtr v);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int SherpaOnnxVoiceActivityDetectorDetected(IntPtr v);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void SherpaOnnxVoiceActivityDetectorPop(IntPtr v);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SherpaOnnxVoiceActivityDetectorFront(IntPtr v);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void SherpaOnnxDestroySpeechSegment(IntPtr s);

        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct WAVEFORMAT { public ushort tag, channels; public int rate, bytes; public ushort align, bits, extra; }
        [StructLayout(LayoutKind.Sequential)] struct WAVEHDR { public IntPtr data; public int len, recorded; public IntPtr user; public int flags, loops; public IntPtr next, reserved; }
        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, int dev, ref WAVEFORMAT f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int n);
        [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int n);
        [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int n);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);

        public static string Dir { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine"); } }
        static readonly string[] files = { "sherpa-onnx-c-api.dll", "onnxruntime.dll", "encoder.int8.onnx", "decoder.int8.onnx", "joiner.int8.onnx", "tokens.txt", "silero_vad.onnx" };
        public static bool Present(string dir) { return files.All(f => File.Exists(Path.Combine(dir, f))); }

        readonly Control ui; volatile bool stop; IntPtr rec; Thread thread;
        public Neural(Control ui_) { ui = ui_; }

        /// Lays out a C struct: p = string, i = int, f = float, with nested structs already flattened and padded.
        sealed class Layout
        {
            readonly MemoryStream m = new MemoryStream();
            void Pad(int n) { while (m.Length % n != 0) m.WriteByte(0); }
            public Layout P(string s)
            {
                Pad(8); IntPtr p = IntPtr.Zero;
                if (s != null) { var b = Encoding.UTF8.GetBytes(s + "\0"); p = Marshal.AllocHGlobal(b.Length); Marshal.Copy(b, 0, p, b.Length); }
                m.Write(BitConverter.GetBytes(p.ToInt64()), 0, 8); return this;
            }
            public Layout Null(int n) { for (int i = 0; i < n; i++) P(null); return this; }
            public Layout I(params int[] v) { foreach (var x in v) { Pad(4); m.Write(BitConverter.GetBytes(x), 0, 4); } return this; }
            public Layout F(params float[] v) { foreach (var x in v) { Pad(4); m.Write(BitConverter.GetBytes(x), 0, 4); } return this; }
            public Layout End() { Pad(8); return this; }
            public IntPtr Done() { Pad(8); var b = m.ToArray(); var p = Marshal.AllocHGlobal(b.Length); Marshal.Copy(b, 0, p, b.Length); return p; }
        }

        /// Field order follows sherpa-onnx v2.0.4's c-api.h; the two must be updated together.
        static IntPtr Recognizer(string d, string type)
        {
            Func<string, string> f = n => Path.Combine(d, n); var l = new Layout();
            l.I(Rate, 80);                                                                        // features
            l.P(f("encoder.int8.onnx")).P(f("decoder.int8.onnx")).P(f("joiner.int8.onnx"));       // transducer
            l.Null(2);                                                                            // paraformer, nemo ctc
            l.Null(4).I(0, 0, 0).End();                                                           // whisper
            l.Null(1);                                                                            // tdnn
            l.P(f("tokens.txt")).I(Math.Min(4, Math.Max(1, Environment.ProcessorCount / 2)), 0).P("cpu").P(type).Null(3); // tokens, threads, debug, provider, type, unit, vocab, telespeech
            l.Null(2).I(0).End();                                                                 // sense voice
            l.Null(5).Null(2).Null(1).Null(1);                                                    // moonshine, fire red, dolphin, zipformer ctc
            l.Null(4).I(0).End();                                                                 // canary
            l.Null(3);                                                                            // wenet, omnilingual, medasr
            l.Null(6).I(0).F(0, 0).I(0).Null(1).I(0).Null(1);                                     // funasr nano
            l.Null(1);                                                                            // fire red ctc
            l.Null(4).I(0, 0).F(0, 0).I(0).Null(1);                                               // qwen3
            l.Null(3).I(0, 0).End();                                                              // cohere
            l.Null(2);                                                                            // w2v bert, kaldi
            l.Null(1).F(0).End();                                                                 // language model
            l.P("greedy_search").I(4).Null(1).F(1.5f).Null(2).F(0).Null(3);                       // decoding, paths, hotwords, rules, blank penalty, homophones
            l.Null(1).I(0).End();                                                                 // ctc fst
            return SherpaOnnxCreateOfflineRecognizer(l.Done());
        }
        static IntPtr Vad(string d)
        {
            var l = new Layout();
            l.P(Path.Combine(d, "silero_vad.onnx")).F(0.45f, 0.3f, 0.1f).I(Window).F(20).End();  // threshold, silence that ends a phrase, shortest speech, window, longest phrase
            l.I(Rate, 1).P("cpu").I(0);
            l.Null(1).F(0, 0, 0).I(0).F(0).End();                                                 // ten-vad, unused
            return SherpaOnnxCreateVoiceActivityDetector(l.Done(), 60);
        }
        static void LoadNative(string d)
        {
            foreach (var n in new[] { "onnxruntime.dll", "sherpa-onnx-c-api.dll" }) // by full path: Windows ships an older onnxruntime of its own
                if (LoadLibraryEx(Path.Combine(d, n), IntPtr.Zero, 8) == IntPtr.Zero) throw new InvalidOperationException("Could not load " + n + " (" + Marshal.GetLastWin32Error() + ")");
        }
        static string Decode(IntPtr rec, float[] x)
        {
            IntPtr s = SherpaOnnxCreateOfflineStream(rec); SherpaOnnxAcceptWaveformOffline(s, Rate, x, x.Length); SherpaOnnxDecodeOfflineStream(rec, s);
            IntPtr r = SherpaOnnxGetOfflineStreamResult(s); string t = "";
            if (r != IntPtr.Zero)
            {
                IntPtr p = Marshal.ReadIntPtr(r); int n = 0; if (p != IntPtr.Zero) { while (Marshal.ReadByte(p, n) != 0) n++; var b = new byte[n]; Marshal.Copy(p, b, 0, n); t = Encoding.UTF8.GetString(b).Trim(); }
                SherpaOnnxDestroyOfflineRecognizerResult(r);
            }
            SherpaOnnxDestroyOfflineStream(s); return t;
        }
        /// Silence either side, and optionally an even volume. Very short words need room around them.
        static float[] Padded(float[] x, double before, double after, bool level)
        {
            int b = (int)(Rate * before); var y = new float[x.Length + b + (int)(Rate * after)]; float gain = 1;
            if (level) { float peak = x.Max(v => Math.Abs(v)); if (peak > 0.005f) gain = Math.Min(20, 0.6f / peak); }
            for (int i = 0; i < x.Length; i++) y[b + i] = x[i] * gain; return y;
        }
        /// The model sometimes returns nothing for a one-word clip; another framing of the same sound usually brings it back.
        static string Transcribe(IntPtr rec, float[] x)
        {
            string t = Decode(rec, Padded(x, 0.1, 0.2, false)); if (t != "" || x.Length > Rate * 2) return t;
            foreach (var p in new[] { new[] { 0.5, 0.5 }, new[] { 0.25, 1.0 }, new[] { 0.03, 0.4 }, new[] { 1.0, 0.3 } }) { t = Decode(rec, Padded(x, p[0], p[1], true)); if (t != "") return t; }
            return "";
        }

        public void Load() { }
        public void LoadStatic() { } public void Modes() { } public void SetNames(IEnumerable<Target> t) { }
        public void Listen() { thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal }; thread.Start(); }
        public void Dispose() { stop = true; if (thread != null) thread.Join(1500); }
        void Post(Action a) { if (ui == null) { a(); return; } try { ui.BeginInvoke(a); } catch { } }

        IntPtr vad; readonly float[] ring = new float[Rate * 40]; long total; bool speaking; public long LastDecodeMs; public bool Stuck;

        void Open(string dir)
        {
            LoadNative(dir); rec = Recognizer(dir, "nemo_transducer"); vad = Vad(dir);
            if (rec == IntPtr.Zero || vad == IntPtr.Zero) throw new InvalidOperationException("The speech model could not be loaded");
            Decode(rec, new float[Rate]); // warm up, so the first words are as quick as the rest
        }
        void Run()
        {
            try { Open(Dir); } catch (Exception e) { string m = e.Message; Post(delegate { Heard(m, "error", 0); }); return; }
            while (!stop) { Capture(Step); if (!stop) Thread.Sleep(1500); }
        }

        /// One 32 ms window: find where phrases start and end, and turn each finished phrase into text.
        void Step(float[] w)
        {
            foreach (var v in w) ring[total++ % ring.Length] = v;
            float peak = w.Max(v => Math.Abs(v)); int lev = (int)Math.Min(100, 100 * Math.Sqrt(peak)); if (Level != null) Post(delegate { Level(lev); });
            SherpaOnnxVoiceActivityDetectorAcceptWaveform(vad, w, w.Length);
            bool now = SherpaOnnxVoiceActivityDetectorDetected(vad) != 0; if (now != speaking) { speaking = now; if (now && Speaking != null) Post(delegate { Speaking(true); }); }
            while (SherpaOnnxVoiceActivityDetectorEmpty(vad) == 0)
            {
                IntPtr s = SherpaOnnxVoiceActivityDetectorFront(vad); long start = Marshal.ReadInt64(s); int n = Marshal.ReadInt32(s, 16);
                SherpaOnnxDestroySpeechSegment(s); SherpaOnnxVoiceActivityDetectorPop(vad);
                long from = Math.Max(start - Rate / 4, emitted), to = Math.Min(total, start + n + Rate / 5);  // keep the quarter second before, where soft first sounds live
                if (phrase >= 0 && to - phrase > Rate * 25) Emit();                                          // a very long sentence goes out in parts
                if (phrase < 0) phrase = from;
                from = Math.Max(Math.Max(0, phrase), total - ring.Length); if (to <= from) continue;
                var x = new float[to - from]; for (int i = 0; i < x.Length; i++) x[i] = ring[(from + i) % ring.Length];
                var sw = Stopwatch.StartNew(); string t = Transcribe(rec, x); LastDecodeMs = sw.ElapsedMilliseconds;
                held = t; heldEnd = to; if (t == "") { phrase = -1; emitted = to; if (Speaking != null) Post(delegate { Speaking(false); }); continue; }
                if (IsCommand != null && IsCommand(t)) Emit();   // commands act at once; a sentence may just be pausing for breath
            }
            if (phrase >= 0 && !now && total - heldEnd > Rate * 4 / 10) Emit();
        }

        /// Says whether some words are a complete command. Called off the UI thread.
        public Func<string, bool> IsCommand; long phrase = -1, heldEnd, emitted; string held = "";
        void Emit()
        {
            string t = held; phrase = -1; emitted = heldEnd; held = "";
            Post(delegate { if (Speaking != null) Speaking(false); if (t != "") Heard(t, "neural", 1); });
        }
        /// For tests: play 16 kHz audio through the same path the microphone uses, and return what was heard.
        public static Neural ForTest(string dir) { var n = new Neural(null); n.Open(dir); return n; }
        public List<string> Hear(short[] pcm)
        {
            var got = new List<string>(); Action<string, string, float> h = (t, g, c) => got.Add(t); Heard += h;
            var all = new float[Rate / 2 + pcm.Length + Rate * 2]; var rnd = new Random(1);
            for (int i = 0; i < all.Length; i++) all[i] = (float)(rnd.NextDouble() - 0.5) * 0.002f;      // the faint hiss of a real microphone
            for (int i = 0; i < pcm.Length; i++) all[Rate / 2 + i] += pcm[i] / 32768f;
            for (int i = 0; i + Window <= all.Length; i += Window) { var w = new float[Window]; Array.Copy(all, i, w, 0, Window); Step(w); }
            Stuck = phrase >= 0 || speaking; Heard -= h; return got;
        }
        /// Feeds 32 ms windows from the default microphone until it goes away.
        void Capture(Action<float[]> window)
        {
            var f = new WAVEFORMAT { tag = 1, channels = 1, rate = Rate, bytes = Rate * 2, align = 2, bits = 16 }; IntPtr h;
            using (var ready = new AutoResetEvent(false))
            {
                if (waveInOpen(out h, -1, ref f, ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000) != 0) { Post(delegate { MicChanged(false); }); return; }
                int hs = Marshal.SizeOf(typeof(WAVEHDR)); var hdr = new IntPtr[Buffers];
                for (int i = 0; i < Buffers; i++)
                {
                    hdr[i] = Marshal.AllocHGlobal(hs); Marshal.StructureToPtr(new WAVEHDR { data = Marshal.AllocHGlobal(Window * 2), len = Window * 2 }, hdr[i], false);
                    waveInPrepareHeader(h, hdr[i], hs); waveInAddBuffer(h, hdr[i], hs);
                }
                waveInStart(h); Post(delegate { MicChanged(true); }); int at = 0; var pcm = new short[Window]; var last = Stopwatch.StartNew();
                while (!stop && last.ElapsedMilliseconds < 3000)
                {
                    ready.WaitOne(500);
                    while (!stop)
                    {
                        var b = (WAVEHDR)Marshal.PtrToStructure(hdr[at], typeof(WAVEHDR)); if ((b.flags & 1) == 0) break;
                        if (b.recorded == Window * 2) { Marshal.Copy(b.data, pcm, 0, Window); var w = new float[Window]; for (int i = 0; i < Window; i++) w[i] = pcm[i] / 32768f; last.Restart(); window(w); }
                        b.recorded = 0; b.flags &= ~1; Marshal.StructureToPtr(b, hdr[at], false); if (waveInAddBuffer(h, hdr[at], hs) != 0) { last = Stopwatch.StartNew(); goto gone; }
                        at = (at + 1) % Buffers;
                    }
                }
            gone:
                waveInReset(h); foreach (var p in hdr) { var b = (WAVEHDR)Marshal.PtrToStructure(p, typeof(WAVEHDR)); waveInUnprepareHeader(h, p, hs); Marshal.FreeHGlobal(b.data); Marshal.FreeHGlobal(p); }
                waveInClose(h); if (!stop) Post(delegate { MicChanged(false); });
            }
        }
    }
}
