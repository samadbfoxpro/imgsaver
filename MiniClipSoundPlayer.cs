using System;
using System.IO;
using System.Media;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace imgsaver
{
    public class MiniClipSoundSettings
    {
        public bool Enabled { get; set; } = true;
        public int SoundIndex { get; set; } = 0; // 0..4
        public int Volume { get; set; } = 70;    // 0..100
    }

    public static class MiniClipSoundPlayer
    {
        private const string SettingsFileName = "miniclip_sound_settings.json";
        private static MiniClipSoundSettings? _cachedSettings;
        private static readonly object _cacheLock = new();

        // Single serialized SoundPlayer state so rapid triggers never overlap or mix
        private static readonly object _playLock = new();
        private static SoundPlayer? _activePlayer;
        private static MemoryStream? _activeStream;
        private static long _playSequence = 0;

        public static MiniClipSoundSettings LoadSettings()
        {
            lock (_cacheLock)
            {
                if (_cachedSettings != null)
                    return _cachedSettings;

                try
                {
                    string path = DataPathManager.GetSettingsFilePath(SettingsFileName);
                    if (File.Exists(path))
                    {
                        string json = File.ReadAllText(path);
                        var loaded = JsonSerializer.Deserialize<MiniClipSoundSettings>(json);
                        if (loaded != null)
                        {
                            loaded.SoundIndex = Math.Clamp(loaded.SoundIndex, 0, 4);
                            loaded.Volume = Math.Clamp(loaded.Volume, 0, 100);
                            _cachedSettings = loaded;
                            return _cachedSettings;
                        }
                    }
                }
                catch { }

                _cachedSettings = new MiniClipSoundSettings();
                return _cachedSettings;
            }
        }

        public static void SaveSettings(MiniClipSoundSettings settings)
        {
            settings.SoundIndex = Math.Clamp(settings.SoundIndex, 0, 4);
            settings.Volume = Math.Clamp(settings.Volume, 0, 100);

            lock (_cacheLock)
            {
                _cachedSettings = settings;
            }

            try
            {
                string path = DataPathManager.GetSettingsFilePath(SettingsFileName);
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(path, json);
            }
            catch { }
        }

        public static void PlayIfEnabled()
        {
            var settings = LoadSettings();
            if (!settings.Enabled || settings.Volume <= 0)
                return;

            PlaySerialized(settings.SoundIndex, settings.Volume);
        }

        public static void PlayPreview(int soundIndex, int volume)
        {
            if (volume <= 0)
            {
                StopCurrent();
                return;
            }
            PlaySerialized(Math.Clamp(soundIndex, 0, 4), Math.Clamp(volume, 0, 100));
        }

        public static void StopCurrent()
        {
            Interlocked.Increment(ref _playSequence);
            lock (_playLock)
            {
                try { _activePlayer?.Stop(); } catch { }
                try { _activePlayer?.Dispose(); } catch { }
                try { _activeStream?.Dispose(); } catch { }
                _activePlayer = null;
                _activeStream = null;
            }
        }

        private static void PlaySerialized(int soundIndex, int volume)
        {
            long seq = Interlocked.Increment(ref _playSequence);

            _ = Task.Run(async () =>
            {
                // Tiny 25ms coalesce window prevents audio glitches on ultra-fast spam clicks
                await Task.Delay(25);
                if (Volatile.Read(ref _playSequence) != seq)
                    return;

                try
                {
                    // Perceptual logarithmic-like curve (human hearing is logarithmic)
                    double normalized = Math.Clamp(volume / 100.0, 0.0, 1.0);
                    double perceptualGain = Math.Pow(normalized, 2.2);

                    byte[] wavBytes = GenerateSoundWav(soundIndex, perceptualGain);

                    lock (_playLock)
                    {
                        if (Volatile.Read(ref _playSequence) != seq)
                            return;

                        try { _activePlayer?.Stop(); } catch { }
                        try { _activePlayer?.Dispose(); } catch { }
                        try { _activeStream?.Dispose(); } catch { }

                        _activeStream = new MemoryStream(wavBytes, writable: false);
                        _activePlayer = new SoundPlayer(_activeStream);
                        _activePlayer.Play();
                    }
                }
                catch { }
            });
        }

        private static byte[] GenerateSoundWav(int soundIndex, double gain)
        {
            const int sampleRate = 44100;
            double durationSec = soundIndex switch
            {
                0 => 0.26, // Soft Ding
                1 => 0.11, // Bubble Pop
                2 => 0.34, // Dual Chime
                3 => 0.04, // Crisp Click
                4 => 0.40, // Success Triad
                _ => 0.26
            };

            int sampleCount = (int)(sampleRate * durationSec);
            short[] samples = new short[sampleCount];
            double amp = Math.Clamp(gain, 0.0, 1.0) * 0.55 * short.MaxValue;

            for (int i = 0; i < sampleCount; i++)
            {
                double t = (double)i / sampleRate;
                double val = 0;

                switch (soundIndex)
                {
                    case 0: // Soft Ding (warm harmonic bell)
                    {
                        double f1 = Math.Sin(2 * Math.PI * 880.0 * t) * Math.Exp(-11.0 * t);
                        double f2 = Math.Sin(2 * Math.PI * 1760.0 * t) * Math.Exp(-18.0 * t) * 0.22;
                        double f3 = Math.Sin(2 * Math.PI * 2640.0 * t) * Math.Exp(-26.0 * t) * 0.07;
                        val = (f1 + f2 + f3) / 1.29;
                        break;
                    }

                    case 1: // Bubble Pop (smooth exponential pitch glide with Hann window)
                    {
                        double progress = t / durationSec;
                        double freq = 320.0 * Math.Pow(2.6, progress);
                        double env = 0.5 * (1.0 - Math.Cos(2 * Math.PI * progress));
                        val = Math.Sin(2 * Math.PI * freq * t) * env;
                        break;
                    }

                    case 2: // Dual Chime (overlapping C5 -> G5)
                    {
                        double n1 = Math.Sin(2 * Math.PI * 523.25 * t) * Math.Exp(-12.0 * t) * 0.75;
                        double n2 = 0;
                        if (t >= 0.095)
                        {
                            double t2 = t - 0.095;
                            n2 = (Math.Sin(2 * Math.PI * 783.99 * t2) + 0.18 * Math.Sin(2 * Math.PI * 1567.98 * t2))
                                 * Math.Exp(-11.0 * t2) * 0.85;
                        }
                        val = Math.Tanh((n1 + n2) * 0.9);
                        break;
                    }

                    case 3: // Crisp Click (tactile micro-sweep)
                    {
                        double progress = t / durationSec;
                        double freq = 1500.0 - (900.0 * progress);
                        val = Math.Sin(2 * Math.PI * freq * t) * Math.Exp(-95.0 * t);
                        break;
                    }

                    case 4: // Success Triad (overlapping C5 -> E5 -> G5 chord)
                    {
                        double n1 = Math.Sin(2 * Math.PI * 523.25 * t) * Math.Exp(-10.0 * t) * 0.6;
                        double n2 = t >= 0.075
                            ? Math.Sin(2 * Math.PI * 659.25 * (t - 0.075)) * Math.Exp(-10.0 * (t - 0.075)) * 0.6
                            : 0;
                        double n3 = t >= 0.150
                            ? Math.Sin(2 * Math.PI * 783.99 * (t - 0.150)) * Math.Exp(-8.5 * (t - 0.150)) * 0.75
                            : 0;
                        val = Math.Tanh((n1 + n2 + n3) * 0.85);
                        break;
                    }
                }

                // 4ms fade-in and 8ms fade-out to avoid any pop/click artifacts
                if (t < 0.004)
                    val *= (t / 0.004);
                else if (t > durationSec - 0.008)
                    val *= Math.Max(0.0, (durationSec - t) / 0.008);

                samples[i] = (short)Math.Clamp(val * amp, short.MinValue, short.MaxValue);
            }

            using var ms = new MemoryStream(44 + samples.Length * 2);
            using var bw = new BinaryWriter(ms);

            int byteRate = sampleRate * 2;
            int dataSize = samples.Length * 2;

            // RIFF WAV header (16-bit mono PCM)
            bw.Write(new[] { 'R', 'I', 'F', 'F' });
            bw.Write(36 + dataSize);
            bw.Write(new[] { 'W', 'A', 'V', 'E' });
            bw.Write(new[] { 'f', 'm', 't', ' ' });
            bw.Write(16);
            bw.Write((short)1);
            bw.Write((short)1);
            bw.Write(sampleRate);
            bw.Write(byteRate);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write(new[] { 'd', 'a', 't', 'a' });
            bw.Write(dataSize);

            foreach (short s in samples)
                bw.Write(s);

            return ms.ToArray();
        }
    }
}
