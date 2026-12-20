using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Speech.Recognition;
using System.Speech.Recognition.SrgsGrammar;
using System.Xml;

namespace MacVoice
{
    /// Windows' built-in offline recogniser. Commands come from a fixed grammar; everything else is dictation.
    sealed class Speech : IEngine
    {
        public event Action<string, string, float> Heard;   // text, grammar name, confidence
        public event Action<bool> Speaking; public event Action<int> Level; public event Action<bool> MicChanged;
        readonly Commands cmds; SpeechRecognitionEngine rec; readonly Dictionary<string, Grammar> g = new Dictionary<string, Grammar>();
        readonly System.Windows.Forms.Timer retry = new System.Windows.Forms.Timer { Interval = 3000 };
        string namesKey = ""; bool running;

        public Speech(Commands c)
        {
            cmds = c;
            retry.Tick += delegate { retry.Stop(); Listen(); };
        }

        /// Must be called on the UI thread so that events arrive there.
        public void Load()
        {
            var info = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.Name == "en-US")
                ?? SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en");
            if (info == null) throw new InvalidOperationException("English speech recognition is not installed. Add it in Settings > Time & language > Speech.");
            rec = new SpeechRecognitionEngine(info);
            rec.EndSilenceTimeout = TimeSpan.FromMilliseconds(220); rec.EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(450);
            rec.MaxAlternates = 1;
            try { rec.UpdateRecognizerSetting("CFGConfidenceRejectionThreshold", 20); } catch { } // hand us the doubtful ones; App.Heard decides
            rec.SpeechDetected += delegate { if (Speaking != null) Speaking(true); };
            rec.SpeechRecognized += (s, e) => { if (Speaking != null) Speaking(false); if (Heard != null) Heard(e.Result.Text, e.Result.Grammar.Name, e.Result.Confidence); };
            rec.SpeechRecognitionRejected += delegate { if (Speaking != null) Speaking(false); };
            rec.AudioLevelUpdated += (s, e) => { if (Level != null) Level(e.AudioLevel); };
            rec.RecognizeCompleted += delegate { running = false; if (MicChanged != null) MicChanged(false); retry.Start(); };
            rec.RecognizerUpdateReached += (s, e) => { var a = e.UserToken as Action; if (a != null) a(); };
            Put("dictation", new DictationGrammar { Weight = 0.4f }, 0);
            LoadStatic(); Modes();
        }

        public void LoadStatic()
        {
            Change(delegate
            {
                Put("command", Make(cmds.All.Where(c => c.Slot == "" && c.Phrase != "<num>" && !c.Phrase.Contains("wake up")).Select(c => c.Srgs), Srgs.Numbers, KeyNames.Rule()), 20);
                Put("text", Make(cmds.All.Where(c => c.Slot == "text").Select(c => c.Srgs)), 5); g["text"].Weight = 0.5f;
                Put("number", Make(new[] { "<ruleref uri='#num'/>" }, Srgs.Numbers), 20);
                Put("wake", Make(new[] { "start listening", "wake up" }), 20);
                var letters = KeyNames.Nato.Concat(new[] { "space" }).Concat(Enumerable.Range('a', 26).Select(i => ((char)i).ToString()));
                Put("spell", Make(new[] { "<item repeat='1-20'><item repeat='0-1'><one-of><item>cap</item><item>capital</item></one-of></item><ruleref uri='#letter'/></item>" }, Srgs.List("letter", letters)), 20);
                if (cmds.Apps.Count > 0) Put("apps", Make(cmds.All.Where(c => c.Slot == "app").Select(c => c.Srgs), Srgs.List("app", Words(cmds.AppNames))), 18);
                Modes();
            });
        }

        /// What "click ..." can refer to right now.
        public void SetNames(IEnumerable<Target> t)
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var x in t.Where(x => x.Norm.Length > 1))
            {
                names.Add(x.Norm); var w = x.Norm.Split(' '); if (w.Length > 2) names.Add(w[0] + " " + w[1]);
                if (names.Count > 400) break;
            }
            string key = string.Join("|", names); if (key == namesKey || names.Count == 0) return; namesKey = key;
            var body = cmds.All.Where(c => c.Slot == "name").Select(c => c.Srgs).ToList(); var list = Words(names).ToList();
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                Grammar gr; try { gr = Make(body, Srgs.List("name", list)); } catch { return; }
                Change(delegate { if (namesKey == key) { Put("names", gr, 18); Modes(); } });
            });
        }
        static IEnumerable<string> Words(IEnumerable<string> s) { return s.Where(x => x.Any(char.IsLetterOrDigit)); }

        static Grammar Make(IEnumerable<string> bodies, params string[] rules)
        {
            using (var x = XmlReader.Create(new StringReader(Srgs.Doc(bodies, rules)))) return new Grammar(new SrgsDocument(x));
        }
        void Put(string name, Grammar n, int priority)
        {
            Grammar old; if (g.TryGetValue(name, out old)) { rec.UnloadGrammar(old); g.Remove(name); }
            n.Name = name; n.Priority = priority; n.Enabled = false; rec.LoadGrammar(n); g[name] = n;
        }
        /// Grammar changes have to happen at a pause in recognition.
        void Change(Action a) { if (running) rec.RequestRecognizerUpdate(a); else a(); }

        /// Switch grammars on and off to suit the state: fewer choices means fewer mistakes.
        public void Modes()
        {
            foreach (var p in g)
            {
                bool on = cmds.Awake;
                if (p.Key == "wake") on = !cmds.Awake;
                else if (p.Key == "number") on = cmds.Awake && cmds.Over.Mode != View.None;
                else if (p.Key == "spell") on = cmds.Awake && cmds.Mode == Mode.Spelling;
                else if (p.Key == "dictation") on = true;      // always on: it soaks up speech that isn't a command
                if (p.Value.Enabled != on) p.Value.Enabled = on;
            }
        }

        public void Listen()
        {
            try { rec.SetInputToDefaultAudioDevice(); rec.RecognizeAsync(RecognizeMode.Multiple); running = true; if (MicChanged != null) MicChanged(true); }
            catch (Exception) { running = false; if (MicChanged != null) MicChanged(false); retry.Start(); }
        }
        public void SetNamesNow(string[] names) { Put("names", Make(cmds.All.Where(c => c.Slot == "name").Select(c => c.Srgs), Srgs.List("name", names)), 18); }
        /// How sure to be before acting. The grammar is closed, so a low score is usually still right; be stricter where a mistake costs something.
        public static float Need(string grammar, string norm)
        {
            if (grammar == "text") return 0.6f;
            if (grammar == "number") return 0.42f;
            return norm.StartsWith("quit") || norm.StartsWith("close") || norm.StartsWith("delete") || norm.StartsWith("lock") ? 0.3f : 0.22f;
        }
        /// For tests: recognise one utterance from a WAV stream instead of the microphone.
        public RecognitionResult FromWav(Stream s) { rec.SetInputToWaveStream(s); return rec.Recognize(); }
        public void Dispose() { retry.Dispose(); if (rec != null) rec.Dispose(); }
    }
}
