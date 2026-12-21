// M5: everything the player feels when something happens: a burst of bits, a buzz, a sound.
// MonsterGameController calls Hit / Kill / Win / Clear; the Reveal sound comes from
// RevealAbility.Activated. Nothing here decides anything about the game, so a networked round can
// call the same four methods from its own events.
//
//   Bursts   BurstEffect children of the MAP ROOT, positioned in local metres, so they sit on the
//            miniature and scale with Zoom. A handful are kept and reused; a finished burst switches
//            itself off, and Clear() (Reset) destroys them all.
//   Haptics  Android only (see Haptics below); nothing happens in the editor or without a vibrator.
//   Sound    four generated clips (ProceduralSound) through ONE 2D AudioSource. `soundOn` and
//            `soundVolume` are serialized; SetSound() changes them at run time.
// All of it is optional: with a field switched off, or a reference missing, that part is skipped.
using System.Collections.Generic;
using UnityEngine;

namespace ArMap.Game
{
    public sealed class GameFeedback : MonoBehaviour
    {
        [Header("Wiring")]
        [Tooltip("ArMap/Confetti material for the bursts. Set by the scene builder.")]
        [SerializeField] Material burstMaterial;
        [Tooltip("The one AudioSource the game plays through (2D).")]
        [SerializeField] AudioSource audioSource;
        [Tooltip("Optional: plays the reveal sound when the ability is used.")]
        [SerializeField] RevealAbility reveal;

        [Header("Sound")]
        [SerializeField] bool soundOn = true;
        [SerializeField, Range(0f, 1f)] float soundVolume = 0.7f;

        [Header("Haptics (Android)")]
        [SerializeField] bool hapticsOn = true;
        [SerializeField, Range(0, 500)] int hitBuzzMilliseconds = 25;
        [SerializeField, Range(0, 1000)] int killBuzzMilliseconds = 140;

        [Header("Hit burst (sizes and speeds are fractions of the monster's height)")]
        [SerializeField, Range(0, BurstSim.MaxBits)] int hitBits = 10;
        [SerializeField, Min(0f)] float hitSpeed = 1.5f;
        [SerializeField, Min(0f)] float hitBitSize = 0.05f;
        [SerializeField, Min(0.05f)] float hitSeconds = 0.5f;

        [Header("Kill burst")]
        [SerializeField, Range(0, BurstSim.MaxBits)] int killBits = 30;
        [SerializeField, Min(0f)] float killSpeed = 2.3f;
        [SerializeField, Min(0f)] float killBitSize = 0.075f;
        [SerializeField, Min(0.05f)] float killSeconds = 1.1f;
        [Tooltip("Downward pull on the bits, in monster heights per second squared.")]
        [SerializeField, Min(0f)] float gravity = 4.5f;

        // Enough for three monsters hit in quick succession; more than this at once reuses the oldest.
        const int MaxBursts = 6;

        readonly List<BurstEffect> _bursts = new List<BurstEffect>(MaxBursts);
        readonly System.Random _random = new System.Random();
        AudioClip _hitClip, _killClip, _revealClip, _winClip;
        int _nextReuse;

        public bool SoundOn => soundOn;
        public float SoundVolume => soundVolume;

        /// <summary>Wires the component from code (scene builder, tests).</summary>
        public void Configure(Material burst, AudioSource source, RevealAbility revealAbility)
        {
            burstMaterial = burst;
            audioSource = source;
            reveal = revealAbility;
        }

        /// <summary>The sound switch and volume (0..1), for a settings control later.</summary>
        public void SetSound(bool on, float volume)
        {
            soundOn = on;
            soundVolume = Mathf.Clamp01(volume);
        }

        void OnEnable()
        {
            if (reveal != null) reveal.Activated += OnRevealUsed;
            if (_hitClip == null)
            {
                _hitClip = Clip("ArMap hit", ProceduralSound.Hit());
                _killClip = Clip("ArMap kill", ProceduralSound.Kill());
                _revealClip = Clip("ArMap reveal", ProceduralSound.Reveal());
                _winClip = Clip("ArMap win", ProceduralSound.Win());
            }
        }

        void OnDisable()
        {
            if (reveal != null) reveal.Activated -= OnRevealUsed;
            Clear();
        }

        void OnDestroy()
        {
            Destroy(_hitClip);
            Destroy(_killClip);
            Destroy(_revealClip);
            Destroy(_winClip);
        }

        // ---- Events --------------------------------------------------------------------------

        /// <summary>A select took health from a monster that is still alive.
        /// <paramref name="localFeet"/> is its ground point in the map-root local frame.</summary>
        public void Hit(Transform mapRoot, Vector3 localFeet, float heightMetres, Color colour)
        {
            Burst(mapRoot, localFeet + new Vector3(0f, heightMetres * 0.6f, 0f), hitBits, hitSpeed * heightMetres,
                hitSeconds, hitBitSize * heightMetres, heightMetres, colour, false);
            Buzz(hitBuzzMilliseconds);
            Play(_hitClip);
        }

        /// <summary>A monster died.</summary>
        public void Kill(Transform mapRoot, Vector3 localFeet, float heightMetres, Color colour)
        {
            Burst(mapRoot, localFeet + new Vector3(0f, heightMetres * 0.5f, 0f), killBits, killSpeed * heightMetres,
                killSeconds, killBitSize * heightMetres, heightMetres, colour, true);
            Buzz(killBuzzMilliseconds);
            Play(_killClip);
        }

        /// <summary>The last monster of the round died.</summary>
        public void Win() => Play(_winClip);

        /// <summary>Removes every burst (Reset, or the game switched off).</summary>
        public void Clear()
        {
            for (int i = 0; i < _bursts.Count; i++)
            {
                if (_bursts[i] == null) continue;
                if (Application.isPlaying) Destroy(_bursts[i].gameObject);
                else DestroyImmediate(_bursts[i].gameObject);
            }
            _bursts.Clear();
            _nextReuse = 0;
        }

        void OnRevealUsed() => Play(_revealClip);

        // ---- Parts ---------------------------------------------------------------------------

        void Burst(Transform mapRoot, Vector3 localCentre, int bits, float speed, float seconds, float size,
            float heightMetres, Color colour, bool confetti)
        {
            if (mapRoot == null || bits <= 0) return;
            BurstEffect burst = TakeBurst(mapRoot);
            if (burst == null) return;
            burst.Play(localCentre, bits, speed, gravity * heightMetres, seconds, size, colour, confetti, _random);
        }

        // An idle burst, a new one while there is room, else the oldest one.
        BurstEffect TakeBurst(Transform mapRoot)
        {
            BurstEffect free = null;
            for (int i = _bursts.Count - 1; i >= 0; i--)
            {
                if (_bursts[i] == null) _bursts.RemoveAt(i);        // went with its parent
                else if (!_bursts[i].IsPlaying) free = _bursts[i];
            }
            if (free == null && _bursts.Count < MaxBursts)
            {
                var go = new GameObject("Burst");
                go.transform.SetParent(mapRoot, false);
                free = go.AddComponent<BurstEffect>();
                free.Initialize(burstMaterial);
                _bursts.Add(free);
            }
            if (free == null && _bursts.Count > 0)
            {
                _nextReuse %= _bursts.Count;
                free = _bursts[_nextReuse++];
            }
            if (free != null && free.transform.parent != mapRoot) free.transform.SetParent(mapRoot, false);
            return free;
        }

        void Buzz(int milliseconds)
        {
            if (hapticsOn && milliseconds > 0) Haptics.Buzz(milliseconds);
        }

        void Play(AudioClip clip)
        {
            if (!soundOn || clip == null || audioSource == null || soundVolume <= 0f) return;
            audioSource.PlayOneShot(clip, soundVolume);
        }

        static AudioClip Clip(string clipName, float[] samples)
        {
            AudioClip clip = AudioClip.Create(clipName, samples.Length, 1, ProceduralSound.SampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }
    }

    /// <summary>
    /// A buzz of a given length on Android, through the system Vibrator service (Handheld.Vibrate
    /// has one fixed length, too long for a hit). Does nothing in the editor, on other platforms and
    /// on devices without a vibrator. Needs the VIBRATE permission: Unity adds it to the manifest by
    /// itself because this file references Handheld.Vibrate (the fallback below). If the permission
    /// were missing, the first call fails, is caught, and haptics stay off for the session.
    /// The platform is checked at run time, not with #if, so this code is compiled (and so checked)
    /// in the editor too.
    /// </summary>
    public static class Haptics
    {
        static AndroidJavaObject _vibrator;
        static bool _looked;
        static bool _usable;
        static bool _fallback;

        public static void Buzz(int milliseconds)
        {
            if (milliseconds <= 0 || Application.platform != RuntimePlatform.Android) return;
            if (!_looked)
            {
                _looked = true;
                try
                {
                    using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                    {
                        _vibrator = activity.Call<AndroidJavaObject>("getSystemService", "vibrator");
                    }
                    _usable = _vibrator != null && _vibrator.Call<bool>("hasVibrator");
                }
                catch (System.Exception e)
                {
                    // The service could not be reached this way: the engine's own buzz still can.
                    Debug.LogWarning("[ArMap] haptics: vibrator service not available (" + e.GetType().Name + ")");
                    _usable = false;
                    _fallback = true;
                }
            }
            if (_usable)
            {
                try
                {
                    _vibrator.Call("vibrate", (long)milliseconds);
                }
                catch (System.Exception e)
                {
                    Debug.LogWarning("[ArMap] haptics switched off (" + e.GetType().Name + ")");
                    _usable = false;
                }
            }
            else if (_fallback && milliseconds >= 100)
            {
                Handheld.Vibrate(); // fixed length: only for the long (kill) buzz
            }
        }
    }
}
