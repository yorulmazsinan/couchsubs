// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using System.Text.RegularExpressions;

namespace CouchSubs.Core;

/// <summary>Gelişmiş yazı tanımanın çalıştığı ekran kartı.</summary>
/// <param name="Id">Kartın kimliği (PCI üretici ve aygıt numarası); aynı adlı iki farklı kart karışmasın.</param>
/// <param name="Driver">Sürücü sürümü (ör. "32.0.15.9186"); okunamadıysa "bilinmiyor".</param>
public sealed record GraphicsCard(string Id, string Name, string Driver)
{
    /// <summary>Günlükteki yazılışı.</summary>
    public override string ToString() => $"{Name}, sürücü {Driver}";
}

/// <summary>Ekran kartı aygıtının kaybolma nedeni (DXGI_ERROR_*).</summary>
public enum DeviceLoss
{
    /// <summary>Hata metninde kod yok ama ekran kartı en az <see cref="AdvancedReaderGuard.EndlessReadMs"/> yanıt vermemişti.</summary>
    Unknown,
    /// <summary>DXGI_ERROR_DEVICE_REMOVED: kart çıkarıldı, sürücüsü güncellendi ya da başka bir nedenle kapandı.</summary>
    Removed,
    /// <summary>DXGI_ERROR_DEVICE_HUNG: bu uygulamanın gönderdiği iş kartı kilitledi.</summary>
    Hung,
    /// <summary>DXGI_ERROR_DEVICE_RESET: kart sıfırlandı.</summary>
    Reset,
    /// <summary>DXGI_ERROR_DRIVER_INTERNAL_ERROR: sürücünün kendi hatası.</summary>
    DriverError,
}

public static partial class DeviceLosses
{
    /// <summary>
    /// ONNX Runtime'ın DirectML hatasındaki aygıt kaybı kodu. Hatalar WIL'in biçimiyle gelir: dosya ve satır, modül adresi,
    /// "Exception(n) tid(x)", ardından öneksiz sekiz haneli HRESULT ("887A0005 The GPU device instance has been suspended…").
    /// Açıklama metni Windows'un dilindedir, bu yüzden yalnız sayıya bakılır; uzun modül adreslerinin içindeki haneler sayılmaz.
    /// </summary>
    public static DeviceLoss? Find(string? message) => message is null ? null : Code().Match(message) switch
    {
        { Success: false } => null,
        var match => match.Groups[1].Value switch
        {
            "05" => DeviceLoss.Removed,
            "06" => DeviceLoss.Hung,
            "07" => DeviceLoss.Reset,
            _ => DeviceLoss.DriverError,
        },
    };

    /// <summary>Hatanın kendisinde ya da iç hatalarında kod varsa o. Kodsuz hata ancak çok uzun bir okumanın sonunda kayıp sayılır.</summary>
    public static DeviceLoss? Find(Exception error, long ms)
    {
        for (var inner = error; inner is not null; inner = inner.InnerException)
            if (Find(inner.Message) is { } loss) return loss;
        return ms >= AdvancedReaderGuard.EndlessReadMs ? DeviceLoss.Unknown : null;
    }

    public static string Name(this DeviceLoss loss) => loss switch
    {
        DeviceLoss.Removed => "DEVICE_REMOVED",
        DeviceLoss.Hung => "DEVICE_HUNG",
        DeviceLoss.Reset => "DEVICE_RESET",
        DeviceLoss.DriverError => "DRIVER_INTERNAL_ERROR",
        _ => "kod yok",
    };

    [GeneratedRegex("(?<![0-9A-F])887A00(05|06|07|20)(?![0-9A-F])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Code();
}

/// <summary>
/// Gelişmiş yazı tanıma bu ekran kartında (DirectML) çalıştırılsın mı. #1966: NVIDIA sürücüsü bir okumada 15–20 sn kilitlendi,
/// Windows kartı sıfırladı, hat yeniden kurulup DirectML aynı süreçte yeniden açılınca ilk okuma sürücünün içinde erişim
/// ihlaliyle süreci kapattı. Her açılışta yinelendi.
///
/// <list type="bullet">
/// <item><b>Bu çalışmada:</b> kart bir kez bırakıldıysa neden ne olursa olsun uygulama kapanana kadar yeniden açılmaz; günlükteki
/// iki çökme de tam o anda, sıfırlanan kartta yeni oturumun ilk okumasında oldu. Okuma işlemcide sürer.</item>
/// <item><b>Kalıcı</b> (kart + sürücü sürümü için diske yazılır): kartı bizim işimiz kilitlediyse (DEVICE_HUNG), sürücü kendi
/// hatasını bildirdiyse (DRIVER_INTERNAL_ERROR) ya da okuma <see cref="AdvancedReaderGuard.EndlessReadMs"/>'yi bulduysa ilk
/// seferde. Süre ölçütü gerekli: ONNX Runtime kilitlenmede de genel DEVICE_REMOVED kodunu iletebilir. Karar okuma daha
/// sürerken yazılır; kullanıcı donan uygulamayı kapatırsa ya da süreç çökerse sonraki açılış kartı yeniden kilitlemez.</item>
/// <item><b>Tek seferlik kayıp</b> (kısa okumada DEVICE_REMOVED ya da DEVICE_RESET): neden dışarıda olabilir (sürücü
/// güncellemesi, başka bir programın sıfırlattığı kart). Not edilir; <see cref="RepeatWindow"/> içinde yinelenirse kalıcı olur.</item>
/// <item><b>Uykudan uyanış</b>: uyanıştan sonraki <see cref="WakeGraceMs"/> içinde başlayan ya da uykuyu kapsayan okumadaki kayıp
/// kartın bozukluğunu göstermez, uyanışta aygıtın yenilenmesi olağandır. Hiç yazılmaz.</item>
/// </list>
///
/// Sürücü ya da kart değişince kayıt eşleşmez, yeniden denenir. Kullanıcı ayarda okuyucuyu yeniden seçince kayıt silinir
/// (<see cref="Forget"/>); kart bu çalışmada bırakıldıysa deneme sonraki açılışta yapılır.
/// </summary>
/// <param name="file">Durum dosyası; null ise yalnız bellekte. Ayar değildir: silinirse ya da bozulursa kart baştan denenir.</param>
/// <param name="awake">Uyanık geçen süre (ms), bkz. <see cref="AwakeClock.Now"/>.</param>
/// <param name="slept">Bilgisayarın açılışından beri uykuda geçen süre (ms), bkz. <see cref="AwakeClock.Slept"/>.</param>
public sealed class GraphicsCardGuard(string? file = null, Func<long>? awake = null, Func<long>? slept = null, Func<DateTime>? utcNow = null)
{
    /// <summary>
    /// Uyanıştan sonra bu kadar süre içinde başlayan okumadaki kayıp uykuya yorulur: sürücü aygıtı uyanışın ilk saniyelerinde
    /// yeniler; okuma sürekli olduğu için kayıp varsa uyanıştan sonraki ilk okumalarda görülür. Bir dakika geniş bir paydır.
    /// </summary>
    public const int WakeGraceMs = 60_000;
    /// <summary>Tek seferlik kayıp bu süre içinde yinelenirse kalıcı karar verilir.</summary>
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromDays(30);
    /// <summary>Uyku süresi bundan az artmışsa iki saatin okunma farkıdır, uyku değil.</summary>
    private const int SleepStepMs = 2_000;

    /// <summary>Dosyadaki kayıt; kart başına bir tane (yeni sürücününki eskisinin yerine geçer).</summary>
    private sealed record Entry(string Card, string Driver, bool Avoid, DateTime At, string Reason);

    /// <summary><see cref="Trouble"/>'ın sonucu.</summary>
    /// <param name="Line">Günlüğe yazılan satır.</param>
    /// <param name="First">Kart şimdi bırakıldı; false ise bu çalışmada zaten bırakılmıştı.</param>
    public sealed record Verdict(string Line, bool First);

    private readonly Func<long> awake = awake ?? AwakeClock.Now;
    private readonly Func<long> slept = slept ?? AwakeClock.Slept;
    private readonly Func<DateTime> utcNow = utcNow ?? (() => DateTime.UtcNow);
    private readonly object gate = new();
    private List<Entry>? entries;
    private bool left, lost;
    private long sleptSeen = (slept ?? AwakeClock.Slept)();
    private long? wokeAt;

    /// <summary>
    /// Kart gerçekten sıfırlandı (aygıt kayboldu); uygulama başına bir kez, okuyan iş parçacığında gelir. Pencere de aynı kartla
    /// çizildiği için uygulama çizimi buna göre toparlar.
    /// </summary>
    public event Action? Lost;

    /// <summary>Kart bu çalışmada bırakıldı.</summary>
    public bool Left { get { lock (gate) return left; } }

    /// <summary>Kartta DirectML oturumu açılabilir mi.</summary>
    /// <param name="why">Açılamıyorsa nedeni (günlük için).</param>
    public bool Allows(GraphicsCard card, out string? why)
    {
        lock (gate)
        {
            why = left ? "ekran kartı bu çalışmada bırakıldı"
                : Known(card) is { Avoid: true } entry ? $"ekran kartı {entry.At.ToLocalTime():yyyy-MM-dd HH:mm}'de bırakıldı: {entry.Reason}"
                : null;
            return why is null;
        }
    }

    /// <summary>Okuma başlarken çağrılır: arada uyunduysa uyanış anı not edilir.</summary>
    public void Reading()
    {
        lock (gate) NoteSleep();
    }

    /// <summary>Windows uyanışı bildirdi.</summary>
    public void Resumed()
    {
        lock (gate)
        {
            sleptSeen = slept();
            wokeAt = awake();
        }
    }

    /// <summary>Kullanıcı ayarda okuyucuyu yeniden seçti: kayıtlar silinir.</summary>
    public void Forget()
    {
        lock (gate)
        {
            if (Load().Count == 0) return;
            entries = [];
            Save();
        }
    }

    /// <summary>Kartta bir okuma çok uzun sürdü ya da kart sıfırlandı: kart bırakılır, karar günlüğe yazılır.</summary>
    /// <param name="loss">Aygıt kaybolduysa nedeni; yalnız uzun süren okumada null.</param>
    /// <param name="ms">Okumanın süresi.</param>
    /// <param name="running">Okuma hâlâ sürüyor.</param>
    public Verdict Trouble(GraphicsCard card, DeviceLoss? loss, long ms, bool running = false)
    {
        Verdict verdict;
        bool raise;
        lock (gate)
        {
            NoteSleep();
            var what = loss is { } known ? $"ekran kartı sıfırlandı ({known.Name()}, okuma {ms} ms)"
                : running ? $"ekran kartında süren okuma {ms} ms'dir bitmedi (sınır {AdvancedReaderGuard.EndlessReadMs} ms)"
                : $"ekran kartında tek okuma {ms} ms sürdü (sınır {AdvancedReaderGuard.EndlessReadMs} ms)";
            var first = !left;
            left = true;
            verdict = new($"gelişmiş yazı tanıma: {what}, {card}; {(first ? Decide(card, loss, ms) : "kart zaten bırakılmıştı")}", first);
            raise = loss is not null && !lost;
            lost |= loss is not null;
        }
        SubtitleLog.Write(verdict.Line);
        if (raise) Lost?.Invoke();
        return verdict;
    }

    // gate altında.
    private string Decide(GraphicsCard card, DeviceLoss? loss, long ms)
    {
        if (wokeAt is { } woke && awake() - ms - woke <= WakeGraceMs)
            return "bilgisayar uykudan yeni uyanmıştı, kalıcı sayılmadı; uygulama kapanana kadar işlemcide";
        var now = utcNow();
        var ours = loss is DeviceLoss.Hung or DeviceLoss.DriverError || ms >= AdvancedReaderGuard.EndlessReadMs;
        var repeated = Known(card) is { } before && now - before.At <= RepeatWindow;
        var reason = loss?.Name() ?? $"{ms} ms süren okuma";
        entries = [.. Load().Where(entry => entry.Card != card.Id), new Entry(card.Id, card.Driver, ours || repeated, now, reason)];
        var saved = Save();
        return ours || repeated
            ? $"bundan sonra işlemcide (sürücü ya da kart değişene, ayarda yeniden seçilene kadar{(saved ? "" : "; dosyaya yazılamadı, yalnız bu çalışmada")})"
            : $"ilk kez, uygulama kapanana kadar işlemcide; {RepeatWindow.TotalDays:0} gün içinde yinelenirse kart bir daha kullanılmaz";
    }

    // gate altında.
    private void NoteSleep()
    {
        var total = slept();
        if (total - sleptSeen >= SleepStepMs) wokeAt = awake();
        sleptSeen = total;
    }

    // gate altında.
    private Entry? Known(GraphicsCard card) => Load().FirstOrDefault(entry => entry.Card == card.Id && entry.Driver == card.Driver);

    // gate altında. Dosya bir kez okunur; yoksa, okunamıyorsa ya da bozuksa kayıt yok sayılır.
    private List<Entry> Load()
    {
        if (entries is not null) return entries;
        entries = [];
        if (file is null) return entries;
        try
        {
            if (JsonSerializer.Deserialize<List<Entry?>>(File.ReadAllText(file)) is { } stored)
                entries = [.. stored.OfType<Entry>().Where(entry => entry is { Card: not null, Driver: not null })];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        return entries;
    }

    // gate altında. Önce geçici dosyaya yazılıp diske indirilir, sonra yerine geçer: ekran kartı kilitliyken yazıldığı için
    // hemen ardından süreç çökebilir ya da bilgisayar kapatılabilir.
    private bool Save()
    {
        if (file is null) return true;
        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(file)) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            var temporary = file + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, entries);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, file, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
