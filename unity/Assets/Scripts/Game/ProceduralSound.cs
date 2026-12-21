// M5 feedback: the game's four sounds, generated in code (no imported audio). Each method returns
// mono samples in -1..1 at SampleRate; GameFeedback wraps them in AudioClips once, when it starts.
// Pure functions with no Unity objects, so they are unit-tested (length, range, clean start/end).
// The sounds are short and toy-like on purpose: a bonk, a poof, a sonar bloop, a little fanfare.
using System;

namespace ArMap.Game
{
    public static class ProceduralSound
    {
        public const int SampleRate = 22050;
        const double TwoPi = Math.PI * 2.0;

        /// <summary>Hit: a short falling "bonk" with a click of noise at the front.</summary>
        public static float[] Hit()
        {
            float[] s = New(0.11f);
            uint noise = 12345u;
            double phase = 0.0;
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SampleRate, k = i / (double)s.Length;
                phase += TwoPi * Lerp(760.0, 300.0, k) / SampleRate;
                double tone = Math.Sin(phase) * Math.Exp(-t * 28.0);
                double click = Noise(ref noise) * Math.Exp(-t * 220.0) * 0.5;
                s[i] = (float)((tone + click) * 0.8);
            }
            return Finish(s);
        }

        /// <summary>Kill: a deeper falling "poof" with a puff of noise.</summary>
        public static float[] Kill()
        {
            float[] s = New(0.5f);
            uint noise = 6789u;
            double phase = 0.0;
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SampleRate, k = i / (double)s.Length;
                phase += TwoPi * Lerp(520.0, 90.0, Math.Sqrt(k)) / SampleRate;
                double tone = (Math.Sin(phase) + 0.3 * Math.Sin(phase * 2.0)) * Math.Exp(-t * 7.0);
                double puff = Noise(ref noise) * Math.Exp(-t * 14.0) * 0.45;
                s[i] = (float)((tone + puff) * 0.6);
            }
            return Finish(s);
        }

        /// <summary>Reveal: a rising sonar "bloop" with a slow wobble.</summary>
        public static float[] Reveal()
        {
            float[] s = New(0.55f);
            double phase = 0.0;
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SampleRate, k = i / (double)s.Length;
                phase += TwoPi * Lerp(380.0, 1250.0, k * k) / SampleRate;
                double wobble = 0.75 + 0.25 * Math.Sin(TwoPi * 14.0 * t);
                double envelope = Math.Sin(Math.PI * k);
                s[i] = (float)(Math.Sin(phase) * wobble * envelope * 0.55);
            }
            return Finish(s);
        }

        /// <summary>Win: four rising notes (C E G C), the last one held.</summary>
        public static float[] Win()
        {
            double[] notes = { 523.25, 659.25, 783.99, 1046.5 };
            const double step = 0.13, last = 0.55;
            float[] s = New((float)(step * 3 + last));
            for (int n = 0; n < notes.Length; n++)
            {
                int start = (int)(n * step * SampleRate);
                double decay = n == notes.Length - 1 ? 5.0 : 9.0;
                for (int i = start; i < s.Length; i++)
                {
                    double t = (i - start) / (double)SampleRate;
                    double attack = Math.Min(1.0, t / 0.004);
                    double wave = Math.Sin(TwoPi * notes[n] * t) + 0.35 * Math.Sin(TwoPi * notes[n] * 2.0 * t);
                    s[i] += (float)(wave * attack * Math.Exp(-t * decay) * 0.3);
                }
            }
            return Finish(s);
        }

        static float[] New(float seconds) => new float[(int)(seconds * SampleRate)];

        static double Lerp(double a, double b, double k) => a + (b - a) * k;

        // A small fixed-seed generator: the same sound every time, no System.Random object.
        static double Noise(ref uint state)
        {
            state = state * 1664525u + 1013904223u;
            return (state >> 8) / 8388608.0 - 1.0;
        }

        // Clamps to -1..1 and fades the first and last 3 ms so the clip never clicks.
        static float[] Finish(float[] s)
        {
            int fade = Math.Min(s.Length / 2, SampleRate * 3 / 1000);
            for (int i = 0; i < s.Length; i++)
            {
                float v = s[i];
                if (i < fade) v *= i / (float)fade;
                int fromEnd = s.Length - 1 - i;
                if (fromEnd < fade) v *= fromEnd / (float)fade;
                s[i] = v > 1f ? 1f : v < -1f ? -1f : v;
            }
            return s;
        }
    }
}
