using System;
using System.Speech.Recognition;

namespace RadialLauncher
{
    /// <summary>
    /// Push-to-talk voice commands (hold V, say a game or franchise name).
    /// Uses the Windows built-in System.Speech recognizer with a fixed
    /// grammar of every known game / wheel label.
    /// </summary>
    public static class Voice
    {
        static SpeechRecognitionEngine _rec;
        static volatile string _lastPhrase;

        /// <summary>True after a successful Init() — speech service present.</summary>
        public static bool Available
        {
            get { return _rec != null; }
        }

        /// <summary>Prepare the recognizer with a grammar of game labels.
        /// Returns false when Windows speech services aren't installed.</summary>
        public static bool Init(string[] phrases)
        {
            if (phrases == null || phrases.Length == 0) return false;
            try
            {
                SpeechRecognitionEngine rec = new SpeechRecognitionEngine(
                    new System.Globalization.CultureInfo("en-US"));
                Choices choices = new Choices(phrases);
                GrammarBuilder gb = new GrammarBuilder(choices);
                Grammar grammar = new Grammar(gb);
                rec.LoadGrammar(grammar);
                rec.SetInputToDefaultAudioDevice();
                rec.BabbleTimeout = TimeSpan.Zero;
                rec.EndSilenceTimeout = TimeSpan.FromSeconds(0.35);
                rec.SpeechRecognized += delegate(object sender, SpeechRecognizedEventArgs e)
                {
                    if (e.Result != null && e.Result.Confidence > 0.5)
                        _lastPhrase = e.Result.Text;
                };
                _rec = rec;
                return true;
            }
            catch
            {
                _rec = null;
                return false;
            }
        }

        /// <summary>Begin listening while the PTT key is held.</summary>
        public static void StartPTT()
        {
            if (_rec == null) return;
            try
            {
                _lastPhrase = null;
                _rec.RecognizeAsync(RecognizeMode.Multiple);
            }
            catch { }
        }

        /// <summary>Stop listening and return the phrase heard (or null).</summary>
        public static string StopPTT()
        {
            if (_rec == null) return null;
            try { _rec.RecognizeAsyncCancel(); }
            catch { }
            string phrase = _lastPhrase;
            _lastPhrase = null;
            return phrase;
        }
    }
}
