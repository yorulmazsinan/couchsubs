// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// Art arda hata veren yazı tanıma motorunu bırakıp yenisini kuran sarmalayıcı (#1999). Mac'te okuma takılmıyor, her karede
/// hemen hata veriyordu; hata takılma sayılmadığından altyazı oturum sonuna dek kesiliyordu. Gelişmiş okuyucunun hatası zaten
/// Windows'un yazı tanımasına düşüyor (<see cref="FallbackTextReader"/>); hata veren Windows motoru ise oturum boyunca
/// kalıyordu (ör. iptal edilen isteği bitmeyen motor her okumada "Another RecognizeAsync operation is already running" verir).
/// <para>
/// Tek tük hata sayılmaz: <see cref="ErrorLimit"/> okuma art arda hata vermeli. Yeni motor da hata verirse
/// <see cref="RetryMs"/> geçmeden yeniden kurulmaz. İptal edilen okuma hata değildir. Mac/iPhone: ReadQueue (errorLimit,
/// primaryRetryMs); Android: RenewingReader.
/// </para>
/// Çağıran okumaları sıraya koyar; sınıf kilitlemez.
/// </summary>
/// <param name="first">İlk motor.</param>
/// <param name="create">Yeni motoru kurar; kurulamazsa null (eski motor kalır).</param>
/// <param name="renewed">Motor yenilendi: art arda hata sayısı ve son hata (günlük için).</param>
public sealed class RenewingReader<T>(T first, Func<T?> create, Action<int, Exception>? renewed = null, Func<long>? clock = null)
    where T : class
{
    public const int ErrorLimit = 3;
    public const int RetryMs = 30_000;

    private readonly Func<long> now = clock ?? AwakeClock.Now;
    private int errors;
    private long? triedAt;

    public T Current { get; private set; } = first;

    /// <summary>Geçerli motorla okur; hata çağırana olduğu gibi gider.</summary>
    public TResult Read<TResult>(Func<T, TResult> read)
    {
        try
        {
            var result = read(Current);
            errors = 0;
            return result;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Failed(error);
            throw;
        }
    }

    private void Failed(Exception error)
    {
        errors++;
        if (errors < ErrorLimit || (triedAt is { } at && now() - at < RetryMs)) return;
        triedAt = now();
        if (create() is not { } next) return;
        Current = next;
        var count = errors;
        errors = 0;
        renewed?.Invoke(count, error);
    }
}
