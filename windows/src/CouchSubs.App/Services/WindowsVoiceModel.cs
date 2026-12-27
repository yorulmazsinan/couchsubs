// SPDX-License-Identifier: AGPL-3.0-only

using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using CouchSubs.Core.Dubbing;
using CouchSubs.Shell;
using Windows.Media.SpeechSynthesis;

namespace CouchSubs.App.Services;

/// <summary>
/// Hızlı dublaj: Windows'un kendi Türkçe sesi (Microsoft Tolga). İndirme gerektirmez ve bir cümleyi işlemciyi
/// yormadan anında seslendirir; doğal sesler kadar canlı değildir. Windows'ta çoğunlukla tek Türkçe ses olduğu için
/// karakterler ses tonu ve hızıyla ayrılır; başka Türkçe ses varsa cinsiyetine göre o kullanılır (SystemVoices).
/// </summary>
internal sealed class WindowsVoiceModel : IDubbingModel
{
    private static readonly Lock Gate = new();
    private static IReadOnlyList<VoiceInformation> turkish = [];
    private static long readAt = long.MinValue;

    /// <summary>Sistemdeki Türkçe sesler; kullanıcı çalışırken ses ekleyebildiğinden dakikada en çok bir kez okunur.</summary>
    private static IReadOnlyList<VoiceInformation> Turkish
    {
        get
        {
            lock (Gate)
            {
                if (readAt != long.MinValue && Environment.TickCount64 - readAt < 60_000) return turkish;
                turkish = [.. SpeechSynthesizer.AllVoices.Where(voice => voice.Language.StartsWith("tr", StringComparison.OrdinalIgnoreCase))];
                readAt = Environment.TickCount64;
                return turkish;
            }
        }
    }

    private static SystemVoice[] Voices => [.. Turkish.Select(voice => new SystemVoice(voice.Id,
        voice.Gender == Windows.Media.SpeechSynthesis.VoiceGender.Female ? Core.Dubbing.VoiceGender.Female : Core.Dubbing.VoiceGender.Male))];

    public static bool Available
    {
        get
        {
            try { return Turkish.Count > 0; }
            catch (Exception) { return false; }
        }
    }

    public Core.Dubbing.VoiceGender? MissingGender
    {
        get
        {
            try { return SystemVoices.MissingGender(Voices); }
            catch (Exception) { return null; }
        }
    }

    public bool IsInstalled => true;
    public long DownloadBytes => 0;
    public Task DownloadAsync(IProgress<double> progress, CancellationToken cancellationToken) => Task.CompletedTask;
    public byte[] VoiceFile(DubbingVoice voice) => [];
    public ISpeechSynthesizer CreateSynthesizer() => new Synthesizer();

    private sealed class Synthesizer : ISpeechSynthesizer
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private readonly SpeechSynthesizer engine = new();

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            if (Turkish.FirstOrDefault() is { } voice) engine.Voice = voice;
            return Task.CompletedTask;
        }

        public async Task<SpeechAudio> SynthesizeAsync(string text, Uri voice, CancellationToken cancellationToken = default)
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                // Ses türü adresin adından ("…/voices/female_2.wav") anlaşılır.
                var choice = SystemVoices.Choose(DubbingVoices.Named(Path.GetFileNameWithoutExtension(voice.AbsolutePath)), Voices);
                if (Turkish.FirstOrDefault(known => known.Id == choice.Id) is { } chosen && engine.Voice.Id != chosen.Id) engine.Voice = chosen;
                engine.Options.AudioPitch = choice.Pitch;
                engine.Options.SpeakingRate = choice.Rate;
                // Duygu etiketi ("[kızgın] ") Pocket TTS içindir; Windows sesi onu yüksek sesle okurdu.
                using var stream = await engine.SynthesizeTextToStreamAsync(SpeechText.WithoutEmotion(text)).AsTask(cancellationToken);
                using var memory = new MemoryStream();
                await stream.AsStreamForRead().CopyToAsync(memory, cancellationToken);
                return SpeechAudio.FromWav(memory.ToArray());
            }
            finally
            {
                gate.Release();
            }
        }

        public ValueTask DisposeAsync()
        {
            engine.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
