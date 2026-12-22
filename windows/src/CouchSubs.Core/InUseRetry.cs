// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// PS5 "Remote Play already in use" dediğinde ekranda ne yazılacağı (#1920; Mac/iPhone <c>InUseRetry</c>, Android ile aynı kural).
/// Uygulama inUse kopmasında kendiliğinden yeniden dener (8, 16, 32 sn); reddin nedeni çoğu zaman kendi eski oturumumuzdur.
/// Eskiden ilk denemeden itibaren "Uzaktan Oynatma başka bir cihazda kullanılıyor" yazıyordu, kullanıcı çeviriyi durduruyordu
/// (CS-K9DAPN). İlk <see cref="ReleasingTries"/> inUse kopmasında "PS5 önceki bağlantıyı kapatıyor" denir; ardı ardına daha
/// çok gelirse eski açıklayıcı metin görünür. Akış kurulunca ya da başka nedenli kopmada sayım baştan başlar.
/// </summary>
public sealed class InUseRetry
{
    /// <summary>Bu kadar inUse kopmasına dek "önceki bağlantı kapanıyor" denir (bekleme 8 + 16 + 32 sn ≈ 1 dk).</summary>
    public const int ReleasingTries = 3;

    public enum Event { Connecting, Streaming, InUse, OtherDisconnect }

    /// <summary>Akıştan ya da başka nedenli kopmadan beri ardı ardına gelen inUse kopması sayısı.</summary>
    public int Count { get; private set; }

    public void Reset() => Count = 0;

    public void Note(Event value)
    {
        switch (value)
        {
            case Event.Connecting: break;
            case Event.InUse: Count++; break;
            default: Count = 0; break;
        }
    }

    /// <summary>inUse yeniden denemesi sürüyor ve büyük olasılıkla PS5 kendi eski oturumumuzu kapatıyor.</summary>
    public bool Releasing => Count is >= 1 and <= ReleasingTries;
}
