using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>Every sound the game makes.</summary>
public enum Cue
{
    Click, Confirm, Beat, Horn, Clash, Thud, Arrow, Blast, Charge, Raise, Heal, Crows, Victory, Defeat, Seal, Won, Lost,
}

/// <summary>
/// The game's sound effects. Nothing is loaded from disk: each sound is worked out from a few
/// sine waves and some noise when the game starts, the same way the models and icons are drawn
/// in code. That keeps the project free of asset files and of anyone else's licence.
///
/// Sounds only ever follow what the battle has already done, so they are outside the
/// simulation and may use floats and their own random numbers freely.
/// </summary>
public partial class Sound : Node
{
    private const int Rate = 22050;
    private const int Voices = 14;

    private static Sound? _instance;

    private readonly Dictionary<Cue, AudioStreamWav[]> _streams = new();
    private readonly Dictionary<Cue, ulong> _lastPlayed = new();
    private readonly AudioStreamPlayer[] _players = new AudioStreamPlayer[Voices];
    private readonly Random _random = new(7);
    private int _next;

    private static bool _muted;
    private AudioStreamPlayer _wind = null!;

    /// <summary>Switches every sound off or on.</summary>
    public static bool Muted
    {
        get => _muted;
        set
        {
            _muted = value;
            if (_instance is not null) _instance._wind.StreamPaused = value;
        }
    }

    /// <summary>Scales battle sounds, so the battle behind the menu can murmur instead of roar.</summary>
    public static float BattleLevel { get; set; } = 1;

    public override void _Ready()
    {
        _instance = this;
        for (int i = 0; i < Voices; i++)
        {
            _players[i] = new AudioStreamPlayer();
            AddChild(_players[i]);
        }

        // Wind over the field, under everything else, for as long as the game runs.
        _wind = new AudioStreamPlayer { Stream = Wind(), VolumeDb = -24 };
        AddChild(_wind);
        _wind.Play();
        _wind.StreamPaused = _muted;

        Add(Cue.Click, Click());
        Add(Cue.Confirm, Notes(new[] { 587.3, 880.0 }, 0.08, 0.16, 0.35, brass: false));
        Add(Cue.Beat, Drum(96, 0.30, 0.9));
        Add(Cue.Horn, Horn());
        Add(Cue.Clash, Clash(1), Clash(2), Clash(3), Clash(4));
        Add(Cue.Thud, Drum(140, 0.12, 0.5), Drum(120, 0.14, 0.5));
        Add(Cue.Arrow, Arrow(1), Arrow(2), Arrow(3));
        Add(Cue.Blast, Blast());
        Add(Cue.Charge, Charge());
        Add(Cue.Raise, Raise());
        Add(Cue.Heal, Notes(new[] { 880.0, 1318.5 }, 0.07, 0.3, 0.2, brass: false));
        Add(Cue.Crows, Crows(1), Crows(2));
        Add(Cue.Victory, Notes(new[] { 293.7, 370.0, 440.0, 587.3, 587.3 }, 0.17, 0.9, 0.5, brass: true));
        Add(Cue.Defeat, Notes(new[] { 220.0, 207.7, 174.6, 146.8 }, 0.34, 1.2, 0.5, brass: true));
        Add(Cue.Seal, Seal());
        Add(Cue.Won, Notes(new[] { 440.0, 587.3 }, 0.12, 0.5, 0.4, brass: true));
        Add(Cue.Lost, Notes(new[] { 196.0, 146.8 }, 0.2, 0.6, 0.4, brass: true));

        // CROWS_SOUNDS=<folder> writes every sound out as a .wav, to listen to or to edit.
        string? folder = System.Environment.GetEnvironmentVariable("CROWS_SOUNDS");
        if (!string.IsNullOrEmpty(folder))
        {
            System.IO.Directory.CreateDirectory(folder);
            foreach (var (cue, takes) in _streams)
                for (int n = 0; n < takes.Length; n++)
                    takes[n].SaveToWav(System.IO.Path.Combine(folder, $"{cue.ToString().ToLower()}{(takes.Length > 1 ? (n + 1).ToString() : "")}.wav"));
            ((AudioStreamWav)_wind.Stream).SaveToWav(System.IO.Path.Combine(folder, "wind.wav"));
        }
    }

    public override void _ExitTree()
    {
        if (_instance == this) _instance = null;
    }

    /// <summary>
    /// Plays a sound. <paramref name="level"/> is 0 to 1. A sound asked for again within
    /// <paramref name="gapMs"/> is dropped, so a volley is one whoosh and not two hundred.
    /// </summary>
    public static void Play(Cue cue, float level = 1, int gapMs = 0)
    {
        Sound? sound = _instance;
        if (sound is null || Muted || level <= 0.01f) return;
        ulong now = Time.GetTicksMsec();
        if (gapMs > 0 && sound._lastPlayed.TryGetValue(cue, out ulong last) && now - last < (ulong)gapMs) return;
        sound._lastPlayed[cue] = now;

        AudioStreamWav[] takes = sound._streams[cue];
        AudioStreamPlayer player = sound._players[sound._next];
        sound._next = (sound._next + 1) % Voices;
        player.Stream = takes[sound._random.Next(takes.Length)];
        player.VolumeDb = Mathf.LinearToDb(Math.Clamp(level, 0, 1));
        player.PitchScale = 0.94f + (float)sound._random.NextDouble() * 0.12f;
        player.Play();
    }

    /// <summary>A battle sound: as <see cref="Play"/>, scaled by <see cref="BattleLevel"/>.</summary>
    public static void Battle(Cue cue, float level = 1, int gapMs = 0) => Play(cue, level * BattleLevel, gapMs);

    // ---- Making the sounds -------------------------------------------------------------------

    private void Add(Cue cue, params float[][] takes) => _streams[cue] = takes.Select(Stream).ToArray();

    private static AudioStreamWav Stream(float[] samples)
    {
        float peak = 0.001f;
        foreach (float s in samples) peak = Math.Max(peak, Math.Abs(s));
        var data = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            short value = (short)(samples[i] / peak * 0.9f * short.MaxValue);
            data[i * 2] = (byte)(value & 0xff);
            data[i * 2 + 1] = (byte)((value >> 8) & 0xff);
        }
        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = Rate, Stereo = false, Data = data };
    }

    private static float[] Make(double seconds, Func<double, int, double> wave)
    {
        var samples = new float[(int)(seconds * Rate)];
        for (int i = 0; i < samples.Length; i++) samples[i] = (float)wave(i / (double)Rate, i);
        // A few milliseconds of fade at each end, so nothing clicks.
        int fade = Math.Min(samples.Length / 2, Rate / 400);
        for (int i = 0; i < fade; i++)
        {
            samples[i] *= i / (float)fade;
            samples[^(i + 1)] *= i / (float)fade;
        }
        return samples;
    }

    /// <summary>White noise run through a one-pole low-pass whose cutoff can move with time.</summary>
    private static double[] Noise(int count, int seed, Func<double, double> cutoffHz)
    {
        var random = new Random(seed);
        var noise = new double[count];
        double held = 0;
        for (int i = 0; i < count; i++)
        {
            double a = 1 - Math.Exp(-2 * Math.PI * cutoffHz(i / (double)Rate) / Rate);
            held += a * (random.NextDouble() * 2 - 1 - held);
            noise[i] = held;
        }
        return noise;
    }

    private static double Sine(double hz, double t) => Math.Sin(2 * Math.PI * hz * t);

    /// <summary>A reedy tone: a stack of harmonics that thin out as they rise.</summary>
    private static double Brass(double hz, double t)
    {
        double sum = 0;
        for (int n = 1; n <= 7; n++) sum += Sine(hz * n, t) / Math.Pow(n, 1.25);
        return sum * 0.5;
    }

    /// <summary>Eight seconds of wind that joins up with itself, so it can go round for ever.</summary>
    private static AudioStreamWav Wind()
    {
        const double length = 8, overlap = 1;
        int count = (int)(length * Rate), extra = (int)(overlap * Rate);
        double[] air = Noise(count + extra, 5, t => 260 + 140 * Math.Sin(2 * Math.PI * t / length) + 60 * Math.Sin(2 * Math.PI * 3 * t / length));
        // A second pass of smoothing takes the hiss off the top.
        double soft = 0, pole = 1 - Math.Exp(-2 * Math.PI * 420 / Rate);
        for (int i = 0; i < air.Length; i++) air[i] = soft += pole * (air[i] - soft);
        var samples = new float[count];
        for (int i = 0; i < count; i++)
        {
            double t = i / (double)Rate;
            double gust = 0.65 + 0.25 * Math.Sin(2 * Math.PI * t / length) + 0.1 * Math.Sin(2 * Math.PI * 5 * t / length);
            double value = air[i];
            // The tail that runs past the end is folded into the start, so the loop has no seam.
            if (i < extra) value = value * (i / (double)extra) + air[count + i] * (1 - i / (double)extra);
            samples[i] = (float)(value * gust);
        }
        AudioStreamWav stream = Stream(samples);
        stream.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
        stream.LoopBegin = 0;
        stream.LoopEnd = count;
        return stream;
    }

    private static float[] Click() =>
        Make(0.05, (t, _) => Sine(1500 - 9000 * t, t) * Math.Exp(-t * 90) * 0.6);

    /// <summary>A short run of notes, each <paramref name="step"/> seconds after the last; the final one rings.</summary>
    private static float[] Notes(double[] hz, double step, double ring, double level, bool brass)
    {
        double length = step * (hz.Length - 1) + ring;
        return Make(length, (t, _) =>
        {
            double sum = 0;
            for (int n = 0; n < hz.Length; n++)
            {
                double since = t - n * step;
                if (since < 0) continue;
                double hold = n == hz.Length - 1 ? ring : step * 1.6;
                double envelope = Math.Min(1, since * 60) * Math.Exp(-since * 3.2 / hold);
                sum += (brass ? Brass(hz[n], since) : Sine(hz[n], since) + 0.3 * Sine(hz[n] * 2, since)) * envelope;
            }
            return sum * level;
        });
    }

    /// <summary>A drum: a tone that drops in pitch as it dies, with a tap at the front.</summary>
    private static float[] Drum(double hz, double seconds, double level)
    {
        double[] tap = Noise((int)(seconds * Rate), 11, _ => 1800);
        return Make(seconds, (t, i) =>
            (Sine(hz * (0.55 + 0.45 * Math.Exp(-t * 18)), t) * Math.Exp(-t * 5.5 / seconds * 1.4) + tap[i] * Math.Exp(-t * 120) * 0.8) * level);
    }

    private static float[] Horn() =>
        Make(1.7, (t, _) =>
        {
            // A long low note, then up a fifth.
            double hz = t < 0.75 ? 146.8 : 220.0;
            double since = t < 0.75 ? t : t - 0.75;
            double envelope = Math.Min(1, since * 12) * (t < 0.75 ? 1 : Math.Exp(-(t - 0.75) * 1.6));
            double wobble = 1 + 0.004 * Sine(5.5, t);
            return Brass(hz * wobble, t) * envelope * 0.7;
        });

    /// <summary>Steel on steel: a handful of tones that are not in tune with each other, and a scrape.</summary>
    private static float[] Clash(int seed)
    {
        var random = new Random(seed * 31);
        double root = 900 + random.NextDouble() * 700;
        double[] parts = { 1, 2.76, 5.4, 8.93 };
        double[] scrape = Noise((int)(0.22 * Rate), seed, _ => 6000);
        return Make(0.22, (t, i) =>
        {
            double sum = scrape[i] * Math.Exp(-t * 70) * 1.2;
            for (int n = 0; n < parts.Length; n++) sum += Sine(root * parts[n], t) * Math.Exp(-t * (18 + 9 * n)) / (n + 1);
            return sum * 0.5;
        });
    }

    /// <summary>An arrow: air that rises in pitch as it passes.</summary>
    private static float[] Arrow(int seed)
    {
        const double length = 0.2;
        double[] air = Noise((int)(length * Rate), seed * 5, t => 900 + 9000 * t);
        return Make(length, (t, i) => air[i] * Math.Sin(Math.PI * t / length) * 0.9);
    }

    private static float[] Blast()
    {
        const double length = 0.8;
        double[] rumble = Noise((int)(length * Rate), 3, t => 1400 * Math.Exp(-t * 4) + 120);
        return Make(length, (t, i) => (rumble[i] * 2.2 + Sine(70 * (0.6 + 0.4 * Math.Exp(-t * 9)), t)) * Math.Exp(-t * 4.5));
    }

    /// <summary>A charge: hoofbeats that quicken.</summary>
    private static float[] Charge()
    {
        const double length = 0.9;
        double[] dirt = Noise((int)(length * Rate), 9, _ => 700);
        var beats = new List<double>();
        for (double at = 0, gap = 0.13; at < length - 0.1; at += gap, gap *= 0.9) beats.Add(at);
        return Make(length, (t, i) =>
        {
            double sum = 0;
            foreach (double at in beats)
            {
                double since = t - at;
                if (since < 0 || since > 0.12) continue;
                sum += (Sine(85, since) + dirt[i] * 1.5) * Math.Exp(-since * 45);
            }
            return sum * 0.6;
        });
    }

    /// <summary>The dead getting up: two tones a little apart, climbing and shivering.</summary>
    private static float[] Raise() =>
        Make(0.8, (t, _) =>
        {
            double hz = 170 + 150 * t;
            double shiver = 0.6 + 0.4 * Sine(11, t);
            return (Sine(hz, t) + Sine(hz * 1.498, t) * 0.6) * shiver * Math.Sin(Math.PI * t / 0.8) * 0.4;
        });

    /// <summary>Crows: a few hoarse falling calls.</summary>
    private static float[] Crows(int seed)
    {
        var random = new Random(seed * 13);
        var calls = new List<(double At, double Hz)>();
        for (double at = 0; at < 1.0; at += 0.3 + random.NextDouble() * 0.12) calls.Add((at, 520 + random.NextDouble() * 140));
        double[] rasp = Noise((int)(1.4 * Rate), seed, _ => 2600);
        return Make(1.4, (t, i) =>
        {
            double sum = 0;
            foreach (var (at, hz) in calls)
            {
                double since = t - at;
                if (since < 0 || since > 0.24) continue;
                double pitch = hz * (1 - 0.9 * since);
                double voice = Brass(pitch, since) * (0.55 + 0.45 * Sine(62, since)) + rasp[i] * 0.9;
                sum += voice * Math.Sin(Math.PI * since / 0.24);
            }
            return sum * 0.5;
        });
    }

    /// <summary>A seal pressed into wax: a soft thump and a small bright ring.</summary>
    private static float[] Seal()
    {
        double[] press = Noise((int)(0.4 * Rate), 21, _ => 500);
        return Make(0.4, (t, i) =>
            (Sine(110, t) + press[i] * 2) * Math.Exp(-t * 30) * 0.8 + (Sine(1174.7, t) + 0.5 * Sine(1760, t)) * Math.Exp(-t * 9) * 0.25);
    }
}
