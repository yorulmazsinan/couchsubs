// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core.Dubbing;

/// <summary>
/// Aynı oturumda tekrar duyulan replikler için, diske yazılmayan küçük bir önbellek (Mac: RecentSpeech.swift). Üretilen ses
/// saklanır; hata ve boş ses saklanmaz. Sınır aşılınca en uzun süredir kullanılmayan kayıt çıkar. İş parçacığı güvenlidir.
/// </summary>
/// <param name="sampleLimit">Toplam örnek sınırı; öntanımlı 16 MiB kayan nokta.</param>
public sealed class RecentSpeech(int sampleLimit = 4 * 1024 * 1024)
{
    /// <summary>Çok kısa replikler için ayrıca kayıt sınırı.</summary>
    public const int ClipLimit = 64;

    private sealed record Clip(DubbingVoice Voice, string Text, SpeechAudio Audio);

    private readonly object gate = new();
    /// <summary>En son kullanılan sonda.</summary>
    private readonly LinkedList<Clip> clips = new();
    private int samples;

    public async Task<SpeechAudio> AudioAsync(DubbingVoice voice, string text, Func<Task<SpeechAudio>> synthesize)
    {
        lock (gate)
        {
            if (Find(voice, text) is { } found)
            {
                clips.Remove(found);
                clips.AddLast(found);
                return found.Value.Audio;
            }
        }

        var audio = await synthesize();
        var count = audio.Samples.Length;
        if (count == 0 || count > sampleLimit || audio.SampleRate <= 0) return audio;
        lock (gate)
        {
            // Üretim sırasında aynı replik başka bir işte tamamlanmış olabilir.
            if (Find(voice, text) is not null) return audio;
            while (samples + count > sampleLimit || clips.Count >= ClipLimit)
            {
                samples -= clips.First!.Value.Audio.Samples.Length;
                clips.RemoveFirst();
            }
            clips.AddLast(new Clip(voice, text, audio));
            samples += count;
        }
        return audio;
    }

    private LinkedListNode<Clip>? Find(DubbingVoice voice, string text)
    {
        for (var node = clips.First; node is not null; node = node.Next)
            if (node.Value.Voice == voice && node.Value.Text == text) return node;
        return null;
    }
}
