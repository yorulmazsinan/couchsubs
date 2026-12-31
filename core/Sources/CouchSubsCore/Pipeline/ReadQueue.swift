// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation

public enum ReadQueueError: Error, Equatable {
    /// Okuma `ms` milisaniyede bitmedi (ya da o kadar sıra bekledi); kare atlandı.
    case timedOut(ms: Int)
    /// Asıl okuyucu takılı ve bağımsız yedek okuyucu yok (ya da o da takıldı); yeni okuma verilmedi (#507, #679).
    case stuck
}

/// Okumanın önceliği: altyazı her zaman öndedir; ek alanlar, ekran yazısı, telefon ve "Ekranı çevir" arkadan gelir.
public enum ReadPriority: Int, Sendable {
    case subtitle = 0
    case background = 1
}

/// Asıl okuyucu (bu süreçteki Vision) takılınca okumayı **bağımsız bir bağlamda** sürdüren yedek (#679).
///
/// Vision'ın metin tanıması süreç genelinde tek kilitle çalışır: bir istek dönmezken (macOS 27'de modelin ANE için
/// derlenmesi 30–90 sn sürer) başka iş parçacığında, yeni `VNRecognizeTextRequest`/`VNImageRequestHandler` ile,
/// hatta "hızlı" düzeyde verilen istek de o bitene kadar bekler. Bu yüzden süreç içinde yeni kuyruk kurmak kurtarmaz;
/// gerçek yedek ayrı bir süreçtir (Mac: `OcrHelperRescuer`).
public protocol ReadRescuer: AnyObject, Sendable {
    /// Yedek bağlamda okur; yedek kuyruğun iş parçacığında, senkron çağrılır.
    func recognize(_ image: CGImage, language: String) throws -> Reading
    /// Yedekteki okuma da süresinde dönmedi: bağlam bırakılır (süreç öldürülür), sonraki okumada yenisi kurulur.
    func abandon()
    /// Asıl okuyucu düzeldi; yedek kapatılabilir.
    func standDown()
    /// Yedek, asıl okuyucunun düzeyinde (isabetli) okuyor mu. Asıl okuyucu süreç genelinde kilitli kaldığında yedek
    /// kalıcı okuyucu olur; isabetli okuyorsa kullanıcıya uyarı gösterilmez (#1307).
    var isFullQuality: Bool { get }
    /// Yedek satırların yerini veriyor mu (Canlı Metin vermez); asıl okuyucu hata verip okumalar yedeğe geçince
    /// (`ReadQueue.isPrimaryFailing`) `readsWithoutPlaces` buna bakar.
    var givesPlaces: Bool { get }
    /// Asıl okuyucu süreç genelinde kilitli kaldı (`isPrimaryParked`): yedek artık geçici değil, kalıcı okuyucudur;
    /// isabetli düzeye hemen geçmeli (#1333). Eskiden yedek iki dakika hızlı düzeyde okuyordu, altyazılar bozuk geliyordu.
    func preferFullQuality()
}

public extension ReadRescuer {
    var isFullQuality: Bool { true }
    var givesPlaces: Bool { true }
    func preferFullQuality() {}
}

/// Süren bir okumanın iptali (#1333). Okuma kuyruğunun iş parçacığında `ReadQueue.currentCancellation` ile alınır;
/// okuyucu (Vision) süren isteğini `run(onCancel:)` ile kaydeder. Takılan okuma bırakılınca (`ReadQueue.abandonStall`)
/// istek iptal edilir: Vision isteği ancak böyle süreç genelindeki kilidi bırakır. Eskiden bırakılan istek hiç dönmüyor,
/// kilidi oturum boyunca tutuyordu; yeniden kurulan okuyucu da hemen takılıyor, asıl okuyucuya bir daha dönülmüyordu.
public final class ReadCancellation: @unchecked Sendable {
    private let lock = NSLock()
    private var cancelled = false
    private var onCancel: (() -> Void)?

    public init() {}

    public var isCancelled: Bool { lock.withLock { cancelled } }

    /// `body` sürerken iptal gelirse `onCancel` çağrılır (başka iş parçacığından). Önceden iptal edildiyse `body`
    /// çalıştırılmaz, `CancellationError` atılır.
    public func run<T>(onCancel: @escaping () -> Void, _ body: () throws -> T) throws -> T {
        try lock.withLock { () throws -> Void in
            if cancelled { throw CancellationError() }
            self.onCancel = onCancel
        }
        defer { lock.withLock { self.onCancel = nil } }
        return try body()
    }

    /// Süren isteği iptal eder; sonraki `run` hemen `CancellationError` atar.
    public func cancel() {
        let handler: (() -> Void)? = lock.withLock {
            guard !cancelled else { return nil }
            cancelled = true
            return onCancel
        }
        handler?()
    }
}

/// Yazı tanıma (Vision) çağrılarının tek sırası (#385, #507, #679).
///
/// - **Tek okuma**: süreç genelinde aynı anda tek Vision isteği verilir. Aynı anda verilen istekler Vision'ı
///   kilitleyebiliyordu (#385); takılan isteğin yanına yenisini vermek de işe yaramaz, o da aynı kilidi bekler.
/// - **Swift havuzu tutulmaz**: okuma kendi `DispatchQueue`'sunda çalışır, çağıran `await` ile bekler.
/// - **Öncelik**: sırada altyazı okuması varsa önce o verilir; arka plan okumaları (ek alan, ekran yazısı) altyazıyı
///   geciktiriyorsa kendilerini kısar (`backgroundSlowdown`).
/// - **Takılma**: `timeoutMs` içinde dönmeyen okuma `timedOut` ile bırakılır ve asıl okuyucu "takılı" sayılır. Takılıyken
///   yeni Vision isteği verilmez. Yedek (`rescuer`) varsa okumalar ona gider, altyazı sürer; yoksa okuma hemen
///   `stuck` ile döner. Takılan okuma bitince asıl okuyucuya kendiliğinden dönülür, yedek kapatılır. Yedek varken
///   altyazı okuması için sınır `subtitleTimeoutMs`'tir (#822); cihazın son altyazı okumalarının ortanca süresine göre
///   uzar (ortanca × 3, en çok `subtitleTimeoutCapMs`), ısınıp yavaşlayan Mac'te yanlış alarm çıkmasın (#1210).
/// - **Altyazıyı bekleten arka plan okuması takılma değildir** (#1210): altyazı, asıl okuyucuda süren bir arka plan
///   okumasının (telefon, ek alan, ekran yazısı, "Ekranı çevir") arkasında sınır kadar beklerse sıradaki arka plan
///   okumaları düşürülür, altyazı yalnız o tur için yedekten okunur (yedek yoksa sırada öne geçer). Asıl okuyucu takılı
///   sayılmaz, uyarı çıkmaz; arka plan okuması kendi süresinde (`timeoutMs`) bitmezse o zaman takılmadır.
/// - **Hızlı düzey süreli** (#1210): takılma yinelenince (`degradeAfterStalls`) okumalar `fastLevelHoldMs` boyunca hızlı
///   düzeyde verilir, sonra isabetli düzey yeniden denenir. Eskiden oturum boyunca kalıcıydı; çeviriler bozuk geliyor,
///   ancak uygulamayı yeniden açmak düzeltiyordu.
/// - **İsabetli düzeye sınanarak dönülür** (#1999): süre dolunca tek okuma isabetli düzeyde denenir; okuyabilirse dönülür,
///   hata verirse aynı kare hızlı düzeyde okunup teslim edilir ve sonraki sınama uzar (2, 5, 10 dk). Eskiden süre dolunca
///   körlemesine dönülüyordu: macOS 27.3.1'de isabetli model yüklenemiyor (`e5rtError … 13`), her okuma ~10 ms'de hata
///   veriyor (60 sn'de 610 okuma, 610 hata), hata takılma sayılmadığından altyazı oturum sonuna dek kesiliyordu.
/// - **Hata da takılma gibi ele alınır** (#1999): isabetli okuma hata verirse aynı kare hemen hızlı düzeyde okunur; art arda
///   `errorLimit` karede yalnız isabetli düzey hata verdiyse hızlı düzeye geçilir. Altyazı okuması hızlı düzeyde de art arda
///   hata verirse okumalar yedeğe geçer (`isPrimaryFailing`), asıl okuyucu `primaryRetryMs`'de bir sınanır. Tek tük hata
///   (bozuk kare) hiçbir şeyi değiştirmez; iptal edilen okuma hata sayılmaz.
/// - **Yedek de takılırsa** takılan isteği iptal edilir, bağlamı bırakılıp yenisi kurulur; art arda `maxRescueFailures`
///   kez olursa yedek `rescueRetryMs` boyunca kullanılmaz, sonra tek okumayla yeniden denenir (#1667). Eskiden yedek asıl
///   okuyucu düzelene dek bir daha denenmiyordu; iPhone'da asıl okuyucu düzelmeyince okuma uygulama kapatılana dek
///   (20 dk) duruyordu.
/// - **Hiç dönmeyen okuma bırakılır** (#1247, #1210): takılma `abandonStallAfterMs`'i aşarsa takılan okuma bırakılır,
///   asıl okuyucuya yeni kuyruk kurulur (`abandonStall`). Yedek varsa okumalar yedekte sürer; yeni okuyucu yanında
///   sınanır (aynı okuma ona da verilir, önce biten teslim edilir). Yeni okuyucu art arda `recoverAfterReads` okumayı
///   sınırında bitirince yedek kapatılır, uyarı kalkar. Eskiden takılan Vision isteği hiç dönmezse Mac'te okumalar
///   oturum boyunca yedekte kalıyor, "yazı okuması yanıt vermiyor" uyarısı kalkmıyordu; uygulamayı yeniden açmak da
///   kısa süre sonra yeniden takılınca düzeltmiyordu.
/// - **Kilit süreç genelindeyse yeniden kurmak boşunadır** (#1307): yeniden kurulan okuyucu tek okuma bitiremeden
///   takılırsa takılma bırakılan okumanın tuttuğu Vision kilidindendir; yeni okuyucu kurmak her seferinde bir takılı
///   iş parçacığı daha bırakır ve yine takılır. Asıl okuyucu "kilitli" sayılır (`isPrimaryParked`): bırakma durur,
///   okumalar yedekte sürer (Mac'te yedek ayrı süreçtir, takılırsa öldürülüp yenisi açılır). Kilit serbest kalınca
///   takılı okuma kendiliğinden biter ve asıl okuyucuya dönülür; bırakılan okumalar bitince bırakma yeniden denenebilir.
///   Eskiden 3 kez yeniden kurulup her biri 3 sn içinde takılıyor, sınır dolunca 5 sn'de bir boşuna deneniyor, ana
///   okuyucuya bir saatten uzun dönülmüyor, uyarı ekranda kalıyordu. Kilitli kalınca yedekten hemen isabetli düzey
///   istenir (`preferFullQuality`, #1333).
/// - **Bırakılan okuma iptal edilir** (#1333): kilidi tutan, takılan Vision isteğidir; bırakılırken iptal edilir
///   (`ReadCancellation`, `VNRequest.cancel`), kilit serbest kalır, bırakılan okuma biter ve yeniden kurulan okuyucu
///   okuyabilir. Eskiden bırakılan istek kendi hâline bırakılıyordu: kullanıcı günlüklerinde (beta.99–101) hiçbiri bir
///   saat içinde bile dönmedi, ana okuyucu oturum boyunca kilitli kaldı. İptal yalnız bu süreçte isabetli düzeyde en
///   az bir okuma bittiyse istenir (`cancelsAbandonedRead`): ilk açılışta isabetli model derlenirken (30–90 sn) iptal,
///   derlemeyi her seferinde baştan başlatırdı.
/// - **Bırakma sınırı ardışıktır**: sınır (`maxAbandons`) sağlıklı okumayla (yeniden kurulan okuyucu art arda
///   `recoverAfterReads` okumayı süresinde bitirdi) ya da bırakılan okumalar bitince sıfırlanır; bitmeyen bırakılmış okuma
///   sayısı ayrıca `maxAbandons × 3` ile sınırlıdır (her biri bir iş parçacığı tutar).
public final class ReadQueue: @unchecked Sendable {
    public static let shared = ReadQueue(degradeAfterStalls: 2, subtitleTimeoutMs: ReadQueue.defaultSubtitleTimeoutMs,
                                         abandonStallAfterMs: ReadQueue.defaultAbandonStallAfterMs)
    /// Bütün karenin derin okuması (üç Vision isteği) yavaş Mac'te birkaç saniye sürer; `FrameGate`'in 15 saniyesinden
    /// önce dönmeli ki hat yeniden kurulmadan sonraki kare okunsun.
    public static let defaultTimeoutMs = 10_000
    /// Altyazı okuması (ya da önünde beklediği okuma) bundan uzun sürerse asıl okuyucu takılı sayılır, altyazı yedekten
    /// okunur (GitHub #822). Eskiden altyazı da `defaultTimeoutMs` bekliyordu: asıl okuyucu yavaşladığında her takılmada
    /// 10 sn hiç satır okunmuyordu. Mac'te Sony Remote Play penceresinden okuyan kullanıcının altyazı geçmişinde
    /// çeviriler beta.52'deki 1–4 sn yerine 8–11 sn (ve 19–20 sn) arayla geliyordu: "5-6 cümlede bir çeviri" ve ekranda
    /// uzun kalan çeviri. Altyazı okuması normalde 0,1–0,5 sn sürer (derin okuma 1 sn'yi bulmaz).
    public static let defaultSubtitleTimeoutMs = 3_000
    public static let defaultMaxRescueFailures = 3
    /// Art arda takılıp bırakılan yedeğin yeniden denenmesinden önce beklenen süre (#1667).
    public static let defaultRescueRetryMs = 30_000
    /// Takılma yinelenince okumaların hızlı düzeyde verildiği süre; sonra isabetli düzeye dönülür (#1210).
    public static let defaultFastLevelHoldMs = 120_000
    /// Tutmayan her sınamadan sonra hızlı düzeyin süresi (`fastLevelHoldMs`) bununla çarpılır: 2, 5, 10 dk (#1999).
    static let holdFactors: [Double] = [1, 2.5, 5]
    /// İsabetli düzey art arda bu kadar okuyunca sağlıklı sayılır, sınama aralığı başa döner.
    static let healthyAccurateReads = 30
    /// Bir düzeyde (ya da yedekte) art arda bu kadar okuma hata verirse o yol bırakılır (#1999; Windows
    /// `AdvancedReaderGuard.FailureLimit` ile aynı).
    public static let defaultErrorLimit = 3
    /// Hızlı düzeyde de hata veren asıl okuyucunun, okumalar yedekteyken yeniden sınanma aralığı (#1999).
    public static let defaultPrimaryRetryMs = 30_000
    /// Asıl okuyucudaki okuma bundan uzun süredir dönmüyorsa bırakılır, okuyucu yeniden kurulur (`abandonStall`).
    /// Takılan okuma çoğu zaman yarım dakikada biter (model hazırlanıyor); hemen bırakılmaz.
    public static let defaultAbandonStallAfterMs = 20_000
    /// Yeniden kurulan okuyucu art arda bu kadar okumayı sınırında bitirince yedekten çıkılır.
    public static let defaultRecoverAfterReads = 3
    /// Uyarlanan altyazı sınırı için tutulan son altyazı okuması sayısı ve gereken en az okuma.
    static let subtitleSampleCount = 15
    static let subtitleMinSamples = 5
    /// Uyarlanan altyazı sınırı: son altyazı okumalarının ortanca süresinin bu katı.
    static let subtitleLimitFactor = 3
    /// Altyazı okuması sırada bundan uzun beklediyse arka plan okumaları seyrekleşir.
    public static let subtitleWaitLimitMs = 150

    /// Günlüğe yazılacak olaylar (tanı).
    public enum Event: Sendable, Equatable {
        /// Asıl okuyucudaki okuma dönmedi. `rescued`: okumalar yedeğe geçti.
        case stalled(Stall, rescued: Bool)
        /// Takılan okuma `ms` sonra bitti; asıl okuyucuya dönüldü.
        case recovered(ms: Int)
        /// Yedekteki okuma da dönmedi; yedek bağlam yeniden kurulacak (`failures`: art arda kaçıncı).
        case rescueFailed(Stall, failures: Int)
        /// Okuyucu `stalls` kez takıldı: bir süre (`fastLevelHoldMs`) hızlı düzeyde okunur (Neural Engine yolu bırakıldı).
        case degraded(stalls: Int)
        /// Hızlı düzeyin süresi doldu (`afterMs` sonra) ve isabetli düzey sınanan okumayı okudu: okumalar yeniden isabetli
        /// düzeyde verilir.
        case restored(afterMs: Int)
        /// İsabetli düzey art arda `errors` okumada hata verdi: okuma hızlı düzeyde sürüyor, isabetli düzey `retryInMs`
        /// sonra tek okumayla sınanacak (#1999).
        case accurateFailing(errors: Int, error: String, retryInMs: Int)
        /// Sınanan isabetli düzey okuyamadı (`error`; nil: `ms` sürdü, geç kaldı): hızlı düzeyde kalındı, sonraki sınama
        /// `nextInMs` sonra.
        case accurateProbeFailed(error: String?, ms: Int, nextInMs: Int)
        /// Asıl okuyucu hızlı düzeyde de art arda `errors` okumada hata verdi. `rescued`: okumalar yedeğe geçti.
        case primaryFailing(errors: Int, error: String, rescued: Bool)
        /// Hata veren asıl okuyucu yeniden okuyor (art arda `reads` okuma): yedek kapatıldı.
        case recoveredFromErrors(reads: Int)
        /// Asıl okuyucu hata verirken yedek de art arda `errors` okumada hata verdi; bırakıldı (`failures`: kaçıncı kez).
        case rescueFailing(errors: Int, error: String, failures: Int)
        /// Altyazı, asıl okuyucuda süren arka plan okumasının arkasında sınır kadar bekledi. Takılma sayılmadı:
        /// sıradaki `dropped` arka plan okuması düşürüldü; `rescued`: altyazı bu tur yedekten okundu.
        case backgroundYielded(Stall, dropped: Int, rescued: Bool)
        /// Bırakılan takılı okuma sonunda bitti; `stillStuck`: hâlâ bitmemiş bırakılan okuma sayısı. `error`: okuyamadı,
        /// hata verdi (ilk açılışta: isabetli model yüklenemedi, #1999).
        case abandonedFinished(stillStuck: Int, error: String? = nil)
        /// `ms`'dir dönmeyen okuma bırakıldı, asıl okuyucu yeniden kuruldu (`abandonStall`). `rescued`: yeni okuyucu
        /// sınanırken okumalar yedekte sürüyor. `cancelled`: bırakılan istek iptal edildi (kilidi bırakması beklenir).
        case abandoned(ms: Int, rescued: Bool, cancelled: Bool)
        /// Yeniden kurulan okuyucu art arda `reads` okumayı sınırında bitirdi: asıl okuyucuya dönüldü, yedek kapatıldı.
        case recoveredAfterRebuild(reads: Int)
        /// Yeniden kurulan okuyucu tek okuma bitiremeden takıldı: Vision kilidi bırakılan okumada (`stillStuck` bitmemiş
        /// bırakılmış okuma). Yeniden kurma durur; `rescued`: okumalar yedekte sürer. Kilit serbest kalınca dönülür (#1307).
        case parked(stillStuck: Int, rescued: Bool)
        /// Asıl okuyucu kilitli ve okumalar satır yeri vermeyen yedekte: asıl okuyucu yeni kuyrukta yeniden sınanıyor
        /// (`attempt`: kaçıncı deneme, `nextInMs`: tutmazsa sonraki deneme). Kilit bırakılan istek dönmeden de çözülmüş
        /// olabilir (#1731, #1737).
        case probing(attempt: Int, nextInMs: Int)
    }

    /// Dönmeyen okumanın ayrıntısı.
    public struct Stall: Sendable, Equatable {
        /// Okumanın ne olduğu ve karenin boyutu ("altyazı 1728x324 derin").
        public var detail: String
        public var ms: Int
        /// `ProcessInfo.thermalState` ("nominal", "fair", "serious", "critical").
        public var thermal: String
        /// Sürecin bellek ayak izi (MB); ölçülemezse nil.
        public var memoryMB: Int?
        /// Sırada bekleyen okuma sayısı.
        public var pending: Int
        /// O anda süren okuma sayısı (asıl ve yedek).
        public var running: Int
    }

    /// Bir okuma: sonucu ya da süre aşımı, hangisi önce gelirse bir kez teslim edilir.
    private final class Item: @unchecked Sendable {
        let priority: ReadPriority
        let detail: String
        /// Altyazıyı bekletince düşürülebilir (dönemsel arka plan okuması); kullanıcının istediği okuma düşürülmez.
        let droppable: Bool
        /// Altyazıyı bekletti, altyazı yanından geçirildi (takılma sayılmadı).
        var yielded = false
        /// Aynı okuma yedekte de sürüyor (asıl okuyucu sınanıyor): buradaki hata çağırana verilmez, yedeğin sonucu beklenir.
        let isCopy: Bool
        /// Hızlı düzeyin süresi doldu; isabetli düzey bu okumayla sınanıyor (#1999).
        var probesLevel = false
        /// Asıl okuyucuda bu okumanın düzeyi (başlarken belirlenir; sınanan okuma isabetli).
        var fast = false
        let submitted: Int
        var started: Int?
        /// Başladığında verilen süre sınırı (ms).
        var limitMs: Int?
        /// Süresi doldu, çağırana haber verildi; iş hâlâ sürüyor olabilir.
        var expired = false
        /// Bırakılırken süren isteği iptal etmeye yarar.
        let cancellation = ReadCancellation()
        /// Okur; sonuç `Attempt.deliver` çağrılınca teslim edilir (hata verirse önce hızlı düzey denenebilsin).
        let work: @Sendable () -> Attempt
        let fail: @Sendable (Error) -> Void
        init(priority: ReadPriority, detail: String, droppable: Bool, submitted: Int, isCopy: Bool = false,
             work: @escaping @Sendable () -> Attempt, fail: @escaping @Sendable (Error) -> Void) {
            self.priority = priority
            self.detail = detail
            self.droppable = droppable
            self.submitted = submitted
            self.isCopy = isCopy
            self.work = work
            self.fail = fail
        }
    }

    /// Okumanın tek denemesi: hatası (okuduysa nil) ve sonucu çağırana teslim eden kapanış.
    private struct Attempt {
        let error: Error?
        let deliver: @Sendable () -> Void
    }

    /// Okumanın sonucu: asıl okuyucuda denenen düzeyler ya da yedek. `finished` ve `settle` buna bakar.
    private struct Outcome {
        enum Result: Equatable { case notTried, read, failed(String) }
        var accurate = Result.notTried
        var fast = Result.notTried
        var rescue = Result.notTried
        var didRead: Bool { accurate == .read || fast == .read || rescue == .read }
        /// Okuyucunun hatası; okuduysa ya da okuma iptal edildiyse nil.
        var error: String? {
            guard !didRead else { return nil }
            for case .failed(let error) in [rescue, fast, accurate] { return error }
            return nil
        }
    }

    private final class Lane {
        let queue: DispatchQueue
        var pending: [Item] = []
        var running: Item?
        /// Süren okumanın süresi doldu; bitene kadar bu kuyruğa yeni okuma verilmez.
        var stalledSince: Int?
        /// Takılı okumasıyla bırakıldı (`abandonStall`); okuma bitince sayaçtan düşülür.
        var abandoned = false
        /// Takılı sayılan okumanın başladığı an (takılmanın süresi bundan ölçülür).
        var stallStarted: Int?
        /// Bu kuyrukta süresinde biten okuma sayısı (yeniden kurulan okuyucu hiç okuyabildi mi).
        var completed = 0
        init(label: String) { queue = DispatchQueue(label: label, qos: .userInitiated) }
    }

    private let lock = NSLock()
    private var primary: Lane
    private var primaryGeneration = 0
    /// Bırakılmış, henüz bitmemiş okuma sayısı (her biri bir iş parçacığı tutar).
    private var abandonedStalls = 0
    /// Son sağlıklı dönemden beri art arda bırakma sayısı; yeniden kurulan okuyucu sınamayı geçince ya da bırakılan
    /// okumalar bitince sıfırlanır.
    private var abandonStreak = 0
    /// Asıl okuyucunun takılması süreç geneli (Vision kilidi bırakılan okumada): yeniden kurmak boşuna (#1307).
    private var parked = false
    private var rescue: Lane
    private let label: String
    private var rescueGeneration = 0
    private var rescueFailures = 0
    /// Yedeğin son takıldığı an; sınır dolunca `rescueRetryMs` sonra yeniden denenir.
    private var lastRescueFailure: Int?
    private let rescueRetryMs: Int
    private let timeoutMs: Int
    /// Altyazı okumasının ve önünde beklediği okumanın takılı sayılma süresi (`defaultSubtitleTimeoutMs`); uyarlanan
    /// sınırın alt ucu.
    private let subtitleTimeoutMs: Int
    /// Uyarlanan altyazı sınırının üst ucu.
    private let subtitleTimeoutCapMs: Int
    /// Asıl okuyucudaki son altyazı okumalarının süreleri (ms).
    private var subtitleSamples: [Int] = []
    /// Okumaların hızlı düzeye geçirildiği an (bu sıra geçirdiyse).
    private var fastLevelSince: Int?
    /// Hızlı düzeyin ilk süresi (ms); isabetli düzey sınamada okuyamadıkça uzar (`accurateRetryMs`).
    public let fastLevelHoldMs: Int
    private let errorLimit: Int
    private let primaryRetryMs: Int
    /// Asıl okuyucuda isabetli ve hızlı düzeyin art arda hata sayısı.
    private var accurateErrors = 0
    private var fastErrors = 0
    /// İsabetli düzeyin art arda başarılı okuması ve son sağlıklı dönemden beri sınanma sayısı (`accurateRetryMs`).
    private var accurateReads = 0
    private var levelProbes = 0
    /// Asıl okuyucu hızlı düzeyde de hata veriyor (`isPrimaryFailing`); bu andan sonra yeniden sınanır. nil: hata vermiyor.
    private var primaryRetryAt: Int?
    /// Asıl okuyucu hata verirken yedeğin art arda hata sayısı.
    private var rescueErrors = 0
    /// Süre ölçümlerinin saati (testler elle ilerletir); zamanlayıcılar gerçek saatle çalışır.
    private let clock: @Sendable () -> Int
    /// Altyazı, arka plan okumasının yanından yedeğe geçirildi; arka plan okuması bitince yedek kapatılır.
    private var rescueBorrowed = false
    private let maxRescueFailures: Int
    /// Asıl okuyucu bu kadar kez takılırsa okuma yolu değiştirilir (`VisionReader.useFastLevel`); nil: değiştirilmez.
    private let degradeAfterStalls: Int?
    private var stalls = 0
    private var lastSubtitleWaitMs = 0
    private var _rescuer: ReadRescuer?
    private var _onEvent: (@Sendable (Event) -> Void)?
    /// Takılma bu kadar sürünce takılan okuma kendiliğinden bırakılır; nil: bırakılmaz (yalnız `abandonStall` çağrılınca).
    private let abandonStallAfterMs: Int?
    /// Yeniden kurulan okuyucunun yedekten çıkmak için art arda sınırında bitirmesi gereken okuma sayısı.
    private let recoverAfterReads: Int
    /// Okuyucu yeniden kuruldu ve sınanıyor: art arda sınırında biten okuma sayısı; nil: sınanmıyor.
    private var probation: Int?
    /// Bırakılan okuma iptal edilsin mi (o an sorulur). Varsayılan: bu süreçte isabetli düzeyde okuma bitti mi
    /// (`VisionReader.hasReadAccurately`); model daha derlenirken iptal edilmez.
    private let cancelsAbandonedRead: @Sendable () -> Bool
    /// Kilitliyken asıl okuyucunun yeniden sınanma aralığı (her başarısız denemede iki katı, en çok `maxParkedProbeMs`);
    /// nil: sınanmaz.
    private let parkedProbeMs: Int?
    /// Kilitliyken yapılan, tutmayan sınama sayısı (aralığı uzatır); asıl okuyucuya dönülünce sıfırlanır.
    private var probeAttempts = 0

    public init(label: String = "com.couchsubs.ocr", timeoutMs: Int = ReadQueue.defaultTimeoutMs,
                maxRescueFailures: Int = ReadQueue.defaultMaxRescueFailures, degradeAfterStalls: Int? = nil,
                subtitleTimeoutMs: Int? = nil, subtitleTimeoutCapMs: Int? = nil,
                fastLevelHoldMs: Int = ReadQueue.defaultFastLevelHoldMs, abandonStallAfterMs: Int? = nil,
                recoverAfterReads: Int = ReadQueue.defaultRecoverAfterReads,
                abandonRetryMs: Int = ReadQueue.defaultAbandonRetryMs,
                rescueRetryMs: Int = ReadQueue.defaultRescueRetryMs,
                parkedProbeMs: Int? = ReadQueue.defaultParkedProbeMs,
                errorLimit: Int = ReadQueue.defaultErrorLimit, primaryRetryMs: Int = ReadQueue.defaultPrimaryRetryMs,
                clock: (@Sendable () -> Int)? = nil,
                cancelsAbandonedRead: @escaping @Sendable () -> Bool = { VisionReader.hasReadAccurately }) {
        self.cancelsAbandonedRead = cancelsAbandonedRead
        self.errorLimit = max(1, errorLimit)
        self.primaryRetryMs = primaryRetryMs
        self.clock = clock ?? { ReadQueue.uptimeMs() }
        self.parkedProbeMs = parkedProbeMs
        self.abandonRetryMs = abandonRetryMs
        self.rescueRetryMs = rescueRetryMs
        self.abandonStallAfterMs = abandonStallAfterMs
        self.recoverAfterReads = max(1, recoverAfterReads)
        self.degradeAfterStalls = degradeAfterStalls
        self.label = label
        self.timeoutMs = timeoutMs
        self.subtitleTimeoutMs = min(subtitleTimeoutMs ?? timeoutMs, timeoutMs)
        self.subtitleTimeoutCapMs = max(self.subtitleTimeoutMs, min(subtitleTimeoutCapMs ?? timeoutMs, timeoutMs))
        self.fastLevelHoldMs = fastLevelHoldMs
        self.maxRescueFailures = maxRescueFailures
        primary = Lane(label: label)
        rescue = Lane(label: "\(label).yedek.0")
    }

    /// Bağımsız yedek okuyucu (yoksa takılınca okuma `stuck` ile döner).
    public var rescuer: ReadRescuer? {
        get { lock.withLock { _rescuer } }
        set { lock.withLock { _rescuer = newValue } }
    }

    /// Yedek yalnız asıl okuyucu kilitliyken (`isPrimaryParked`) ya da hızlı düzeyde de hata verirken (`isPrimaryFailing`)
    /// kullanılır (iPhone, #1503). Yedeği ayrı süreç olmayan
    /// cihazda olağan takılmada (yavaş okuma, arka plan okumasının arkasında bekleme) aynı süreçte ikinci Vision isteği
    /// verilmez (#385); kilitlenince asıl okuyucu zaten okuyamaz, yedek tek yoldur. Eskiden iPhone'da yedek yoktu:
    /// kilitlenince okumalar uygulama kapatılana dek `stuck` ile dönüyordu.
    public var rescuesOnlyWhenParked: Bool {
        get { lock.withLock { _rescuesOnlyWhenParked } }
        set { lock.withLock { _rescuesOnlyWhenParked = newValue } }
    }
    private var _rescuesOnlyWhenParked = false

    public var onEvent: (@Sendable (Event) -> Void)? {
        get { lock.withLock { _onEvent } }
        set { lock.withLock { _onEvent = newValue } }
    }

    /// Altyazı okumasının şu anki takılı sayılma süresi (ms): son okumaların ortanca süresi × 3, `subtitleTimeoutMs` ile
    /// `subtitleTimeoutCapMs` arasında. Yeterli okuma yoksa `subtitleTimeoutMs`.
    public var currentSubtitleTimeoutMs: Int { lock.withLock { subtitleLimit } }

    /// Kilit altında okunur.
    private var subtitleLimit: Int {
        guard subtitleSamples.count >= Self.subtitleMinSamples else { return subtitleTimeoutMs }
        let median = subtitleSamples.sorted()[subtitleSamples.count / 2]
        return min(max(median * Self.subtitleLimitFactor, subtitleTimeoutMs), subtitleTimeoutCapMs)
    }

    /// Hızlı düzeye geçildikten sonra isabetli düzeyin sınanacağı süre: 2, 5, 10 dk (#1999).
    public var accurateRetryMs: Int { lock.withLock { accurateRetry } }

    /// Kilit altında okunur.
    private var accurateRetry: Int {
        Int(Double(fastLevelHoldMs) * Self.holdFactors[min(levelProbes, Self.holdFactors.count - 1)])
    }

    /// Kilit altında çağrılır: okumalar `accurateRetryMs` boyunca hızlı düzeyde verilir.
    private func useFastLevelForAWhile(now: Int) {
        VisionReader.useFastLevel = true
        fastLevelSince = now
    }

    /// Sırada bekleyen ve süren okumalar (iki kuyruk) ile bırakılıp hâlâ bitmemiş okumalar; bellek dökümü için
    /// (`MemoryBreakdown`): "3 (süren 1, bırakılmış 0)".
    public var backlogText: String {
        lock.withLock {
            let pending = primary.pending.count + rescue.pending.count
            let running = (primary.running == nil ? 0 : 1) + (rescue.running == nil ? 0 : 1)
            return "\(pending) (süren \(running), bırakılmış \(abandonedStalls))"
        }
    }

    /// Asıl okuyucu takılı mı ve kaç milisaniyedir.
    public var stalledMs: Int? { lock.withLock { primary.stalledSince.map { clock() - $0 } } }

    /// Takılan okuma bırakılır: asıl okuyucuya yeni kuyruk kurulur ve okumalar bir süre hızlı düzeyde (Neural Engine'siz)
    /// verilir. `abandonStallAfterMs` verildiyse takılma o kadar sürünce kendiliğinden çağrılır (Mac ve iPhone). Yedek
    /// varsa (Mac) okumalar, yeni okuyucu `recoverAfterReads` okumayı sınırında bitirene dek yedekte sürer. Eskiden
    /// iPhone'da takılan tek okuma bitmezse altyazı bir daha gelmiyordu; "Durdur / Başlat" düzeltmiyor, yalnız uygulamayı
    /// kapatıp açmak düzeltiyordu (Android'de takılan tanıyıcı zaten bırakılıp yenisi kuruluyor). Bırakılan okuma arka
    /// planda kalır (iş parçacığı durdurulamaz); bu yüzden aynı anda en çok `maxAbandons` okuma bırakılmış olabilir.
    ///
    /// `olderThanMs`: takılma en az bu kadar sürmüş olmalı (takılan okuma çoğu zaman kendiliğinden biter). Bırakıldıysa
    /// takılmanın süresi (ms), bırakılmadıysa nil.
    @discardableResult
    public func abandonStall(olderThanMs: Int, maxAbandons: Int = ReadQueue.defaultMaxAbandons) -> Int? {
        var stuck: Item?
        let abandoned: Int? = lock.withLock {
            guard let since = primary.stalledSince, !parked, abandonStreak < maxAbandons,
                  abandonedStalls < maxAbandons * Self.outstandingAbandonFactor else { return nil }
            let ms = clock() - (primary.stallStarted ?? since - timeoutMs)
            guard ms >= olderThanMs else { return nil }
            abandonedStalls += 1
            abandonStreak += 1
            stuck = primary.running
            primary.abandoned = true
            primaryGeneration += 1
            // Eski kuyruğun bekleyenleri yoktur (takılınca yedeğe taşındı ya da hata aldı); takılan iş orada kalır.
            primary = Lane(label: "\(label).\(primaryGeneration)")
            probation = 0
            // Hızlı düzey süreli: bırakılan okumalar bitip süre dolunca isabetli düzeye dönülür.
            useFastLevelForAWhile(now: clock())
            return ms
        }
        guard let abandoned else { return nil }
        // Takılan istek iptal edilir: süreç genelindeki kilidi bırakır, bırakılan okuma biter (`finished`), yeniden kurulan
        // okuyucu okuyabilir (#1333). Yeni kuyruğa okuma verilmeden önce istenir.
        let cancelled = stuck != nil && cancelsAbandonedRead()
        if cancelled { stuck?.cancellation.cancel() }
        let (current, rescued) = lock.withLock { (primary, rescueUsable) }
        onEvent?(.abandoned(ms: abandoned, rescued: rescued, cancelled: cancelled))
        pump(current)
        return abandoned
    }

    /// Sağlıklı okuma olmadan art arda bırakılabilecek takılı okuma sayısı.
    public static let defaultMaxAbandons = 3
    /// Bitmemiş bırakılmış okuma en çok `maxAbandons` × bu kadar olabilir (her biri bir iş parçacığı tutar).
    static let outstandingAbandonFactor = 3

    /// Asıl okuyucu süreç genelinde kilitli (yeniden kurulan okuyucu da tek okuma bitiremeden takıldı); okumalar yedekte,
    /// kilit serbest kalınca dönülür (#1307).
    public var isPrimaryParked: Bool { lock.withLock { parked } }

    /// Asıl okuyucu hızlı düzeyde de art arda hata veriyor; okumalar yedekte (varsa) sürüyor (#1999).
    public var isPrimaryFailing: Bool { lock.withLock { primaryRetryAt != nil } }

    /// Asıl okuyucu kilitli (ya da hata veriyor) ve okumalar satır yeri vermeyen yedekte (iPhone'da Canlı Metin) sürüyor
    /// (#1704): satırların yeri bilinmez, telefonun ve HUD'un satırları altyazıdan yerine bakılarak ayıklanamaz, telefon
    /// çevrilemez.
    public var readsWithoutPlaces: Bool {
        lock.lock()
        let usable = rescueUsable
        let isParked = parked, failing = primaryRetryAt != nil
        let rescuer = _rescuer
        lock.unlock()
        guard usable, let rescuer else { return false }
        return isParked ? !rescuer.isFullQuality : failing && !rescuer.givesPlaces
    }

    /// Kullanıcıya "yazı okuması yanıt vermiyor, yedekten sürüyor" uyarısı gösterilmeli mi. Asıl okuyucu kilitli (ya da
    /// hata veriyor) ve yedek
    /// isabetli düzeyde okuyorsa (Mac: ayrı süreç) yedek kalıcı okuyucudur; altyazı tam kalitede gelir, uyarı gösterilmez.
    /// Uygulamayı yeniden açmak gerekmez: yedek takılırsa öldürülüp yenisi açılır (#1307).
    public var showsRescueNotice: Bool {
        lock.lock()
        let rescuing = isRescuingLocked
        let isPermanent = parked || primaryRetryAt != nil
        let rescuer = _rescuer
        lock.unlock()
        guard rescuing else { return false }
        guard isPermanent, let rescuer else { return true }
        return !rescuer.isFullQuality
    }

    /// Takılıyken (ya da yeniden kurulan okuyucu sınanırken) okumalar yedekten mi geliyor.
    public var isRescuing: Bool { lock.withLock { isRescuingLocked } }

    /// Kilit altında okunur.
    private var isRescuingLocked: Bool {
        (primary.stalledSince != nil || probation != nil || primaryRetryAt != nil) && rescueUsable
    }

    /// Arka plan okumalarının aralığı bununla çarpılır: altyazı okuması sırada beklediyse 2, çok beklediyse 4; asıl
    /// okuyucu takılıyken 4 (yedek yalnız altyazıya yetsin).
    public var backgroundSlowdown: Int {
        lock.withLock {
            if primary.stalledSince != nil || ((probation != nil || primaryRetryAt != nil) && rescueUsable) { return 4 }
            if lastSubtitleWaitMs > Self.subtitleWaitLimitMs * 4 { return 4 }
            return lastSubtitleWaitMs > Self.subtitleWaitLimitMs ? 2 : 1
        }
    }

    /// Yedek bağlamdaki okumada bu iş parçacığının yedeği (`VisionReader` bakar); asıl okumada nil.
    public static var activeRescuer: ReadRescuer? {
        (Thread.current.threadDictionary[rescuerKey] as? RescuerBox)?.rescuer
    }

    /// Okuma kuyruğunun iş parçacığında süren okumanın düzeyi (`VisionReader.readsFast` bakar); kuyruk dışında nil. Sınanan
    /// tek okuma isabetli verilirken süreç genelindeki düzey (`VisionReader.useFastLevel`) hızlı kalır.
    static var currentReadIsFast: Bool? { Thread.current.threadDictionary[levelKey] as? Bool }

    private static let levelKey = "com.couchsubs.ocr.level"
    private static let rescuerKey = "com.couchsubs.ocr.rescuer"
    private static let cancellationKey = "com.couchsubs.ocr.cancellation"

    /// Okuma kuyruğunun iş parçacığında süren okumanın iptali (`VisionReader` isteğini buna kaydeder); kuyruk dışında nil.
    public static var currentCancellation: ReadCancellation? {
        Thread.current.threadDictionary[cancellationKey] as? ReadCancellation
    }
    private final class RescuerBox { let rescuer: ReadRescuer; init(_ rescuer: ReadRescuer) { self.rescuer = rescuer } }

    private var rescueUsable: Bool {
        _rescuer != nil && (rescueFailures < maxRescueFailures || rescueRetryDue)
            && (!_rescuesOnlyWhenParked || parked || primaryRetryAt != nil)
    }

    /// Kilit altında okunur: sınırı dolan yedeğin yeniden deneme zamanı geldi.
    private var rescueRetryDue: Bool {
        guard let lastRescueFailure else { return true }
        return clock() - lastRescueFailure >= rescueRetryMs
    }

    /// `work`'ü okuma sırasında çalıştırır. Çağıranın thread'i (Swift havuzu) beklerken bloklanmaz.
    /// `detail`: takılırsa günlüğe yazılacak ad ve kare boyutu.
    /// `droppable`: arka plan okuması altyazıyı bekletince düşürülebilir (dönemsel okumalar); kullanıcının istediği
    /// okuma ("Ekranı çevir", "Alanı çevir") false verir.
    public func run<T: Sendable>(priority: ReadPriority = .subtitle, detail: @autoclosure () -> String = "",
                                 droppable: Bool = true,
                                 _ work: @escaping @Sendable () throws -> T) async throws -> T {
        let detail = detail()
        let result: Result<T, Error> = await withCheckedContinuation { continuation in
            let once = Once(continuation)
            let item = Item(priority: priority, detail: detail, droppable: droppable, submitted: clock(),
                            work: {
                                let result = Result { try work() }
                                var failure: Error?
                                if case .failure(let error) = result { failure = error }
                                return Attempt(error: failure) { once.resume(result) }
                            },
                            fail: { once.resume(.failure($0)) })
            submit(item)
        }
        return try result.get()
    }

    private func submit(_ item: Item) {
        var probe: Lane?
        let (lane, limitMs): (Lane?, Int) = lock.withLock {
            var lane: Lane?
            if primary.stalledSince == nil, probation != nil || primaryRetryAt != nil, rescueUsable, rescue.stalledSince == nil {
                // Yeniden kurulan okuyucu sınanıyor: okuma yedekte sürer; asıl okuyucu boştaysa aynı okuma ona da verilir
                // (önce biten teslim edilir). Hata veren asıl okuyucu yalnız `primaryRetryMs`'de bir sınanır.
                lane = rescue
                if probation == nil, let at = primaryRetryAt, clock() >= at { probation = 0 }
                if probation != nil, primary.running == nil, primary.pending.isEmpty {
                    let copy = Item(priority: item.priority, detail: item.detail, droppable: true, submitted: item.submitted,
                                    isCopy: true, work: item.work, fail: { _ in })
                    Self.enqueue(copy, in: primary)
                    probe = primary
                }
            } else if primary.stalledSince == nil {
                // Asıl okuyucu altyazıyı bekleten bir arka plan okumasıyla meşgulse yeni altyazı doğrudan yedeğe gider.
                if item.priority == .subtitle, primary.running?.yielded == true, rescueUsable, rescue.stalledSince == nil {
                    rescueBorrowed = true
                    lane = rescue
                } else {
                    lane = primary
                }
            } else if rescueUsable, rescue.stalledSince == nil {
                lane = rescue
            }
            guard let lane else { return (nil, 0) }
            Self.enqueue(item, in: lane)
            return (lane, subtitleLimit)
        }
        guard let lane else { return item.fail(ReadQueueError.stuck) }
        let timeoutMs = self.timeoutMs
        if item.priority == .subtitle, limitMs < timeoutMs {
            // Altyazı, asıl okuyucudaki uzun bir okumanın arkasında sınırdan fazla beklemez. Önündeki arka plan
            // okumasıysa takılma sayılmaz, yanından geçilir (`yieldToSubtitle`). Altyazı okumasıysa ve yedek varsa o okuma
            // takılı sayılır, altyazı (ve öbür bekleyenler) yedeğe geçer.
            DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + .milliseconds(limitMs)) { [self, weak item] in
                guard let item else { return }
                let blocker: (item: Item, lane: Lane)? = lock.withLock {
                    guard primary.pending.contains(where: { $0 === item }), let running = primary.running, !running.expired,
                          !running.yielded else { return nil }
                    if running.priority == .background { return (running, primary) }
                    guard rescueUsable, let started = running.started,
                          clock() - started >= (running.limitMs ?? limitMs) else { return nil }
                    return (running, primary)
                }
                guard let blocker else { return }
                if blocker.item.priority == .background { yieldToSubtitle(blocker.item) } else { overdue(blocker.item, on: blocker.lane) }
            }
        }
        // Sırada `timeoutMs` bekleyen okuma artık bayattır; kare atlanır.
        // Zamanlayıcılar okumayı zayıf tutar (`weak item`): biten okumanın karesi (ve kırpığın bağlı olduğu bütün kare)
        // hemen bırakılır. Eskiden her okuma karesini 10 sn tutuyordu; Mac'te pencere yakalamanın (ScreenCaptureKit) üç
        // karelik havuzu tutulan karelerle dolunca yeni kare gelmiyor, altyazı ~10,6 sn arayla okunuyordu (GitHub #822).
        DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + .milliseconds(timeoutMs)) { [self, weak item] in
            guard let item else { return }
            // Asıl okuyucu bu arada takıldıysa okuma yedeğin sırasına taşınmıştır.
            let waiting = lock.withLock {
                for lane in [primary, rescue] {
                    if let index = lane.pending.firstIndex(where: { $0 === item }) {
                        lane.pending.remove(at: index)
                        return true
                    }
                }
                return false
            }
            if waiting { item.fail(ReadQueueError.timedOut(ms: timeoutMs)) }
        }
        pump(lane)
        if let probe { pump(probe) }
    }

    /// Altyazı okuması bekleyen arka plan okumalarının önüne geçer; aynı öncelikte geliş sırası korunur.
    private static func enqueue(_ item: Item, in lane: Lane) {
        let index = lane.pending.firstIndex { $0.priority.rawValue > item.priority.rawValue } ?? lane.pending.count
        lane.pending.insert(item, at: index)
    }

    /// Altyazı, asıl okuyucuda süren arka plan okumasının arkasında sınır kadar bekledi (#1210). Bu takılma sayılmaz (asıl
    /// okuyucu çalışıyor, yalnız meşgul): uyarı çıkmaz, okumalar yedeğe taşınmaz, hızlı düzeye geçilmez. Sıradaki
    /// düşürülebilir arka plan okumaları düşürülür, arka plan turları kısılır; yedek varsa bekleyen altyazılar bu tur
    /// yedekten okunur. Süren arka plan okuması sürer (Vision isteği yarıda kesilemez) ve sonucunu teslim eder;
    /// `timeoutMs`'te bitmezse o zaman takılmadır.
    private func yieldToSubtitle(_ running: Item) {
        var dropped: [Item] = []
        var rescued = false
        let event: Event? = lock.withLock {
            guard primary.running === running, !running.expired, !running.yielded, primary.stalledSince == nil else { return nil }
            running.yielded = true
            let now = clock()
            let waited = primary.pending.first { $0.priority == .subtitle }.map { now - $0.submitted } ?? 0
            // Arka plan turları en çok kısılır (×4); beklemeden okunan sonraki altyazı kısmayı kaldırır.
            lastSubtitleWaitMs = max(waited, Self.subtitleWaitLimitMs * 4 + 1)
            dropped = primary.pending.filter { $0.priority == .background && $0.droppable }
            primary.pending.removeAll { $0.priority == .background && $0.droppable }
            if rescueUsable, rescue.stalledSince == nil {
                let subtitles = primary.pending.filter { $0.priority == .subtitle }
                primary.pending.removeAll { $0.priority == .subtitle }
                subtitles.forEach { Self.enqueue($0, in: rescue) }
                rescued = !subtitles.isEmpty
                if rescued { rescueBorrowed = true }
            }
            let stall = Stall(detail: running.detail, ms: now - (running.started ?? running.submitted),
                              thermal: Self.thermalName(), memoryMB: Self.memoryMB(),
                              pending: primary.pending.count + rescue.pending.count,
                              running: (primary.running == nil ? 0 : 1) + (rescue.running == nil ? 0 : 1))
            return .backgroundYielded(stall, dropped: dropped.count, rescued: rescued)
        }
        guard let event else { return }
        dropped.forEach { $0.fail(ReadQueueError.timedOut(ms: timeoutMs)) }
        onEvent?(event)
        if rescued { pump(lock.withLock { rescue }) }
    }

    /// Kilit altında çağrılır: yedek yalnız arka plan okumasının yanından geçirilen altyazılar için açıldıysa ve artık
    /// gerekmiyorsa kapatılacak yedeği döndürür.
    private func endBorrowedRescue() -> ReadRescuer? {
        guard rescueBorrowed, primary.stalledSince == nil, probation == nil, primaryRetryAt == nil,
              primary.running?.yielded != true,
              rescue.running == nil, rescue.pending.isEmpty else { return nil }
        rescueBorrowed = false
        return _rescuer
    }

    /// Kuyruk boşsa sıradaki okumayı başlatır.
    private func pump(_ lane: Lane) {
        let next: (item: Item, rescuer: ReadRescuer?, limitMs: Int)? = lock.withLock {
            guard lane.running == nil, lane.stalledSince == nil, !lane.pending.isEmpty else { return nil }
            let item = lane.pending.removeFirst()
            let now = clock()
            item.started = now
            lane.running = item
            if lane === primary {
                if item.priority == .subtitle { lastSubtitleWaitMs = now - item.submitted }
                // Hızlı düzeyin süresi dolduysa isabetli düzey bu okumayla sınanır (`settle`; #1999): bırakılmış, bitmemiş
                // okuma yoksa ya da yeniden kurulan okuyucu art arda `recoverAfterReads` okumayı süresinde bitirdiyse
                // (bırakılan okuma hiç bitmese de Vision artık serbest; eskiden bu durumda oturum boyunca hızlı düzeyde
                // kalınıyordu, #1307).
                if let since = fastLevelSince, now - since >= accurateRetry, abandonedStalls == 0 || abandonStreak == 0 {
                    item.probesLevel = true
                    levelProbes += 1
                }
                item.fast = VisionReader.useFastLevel && !item.probesLevel
            }
            // Asıl okuyucudaki altyazı okuması, yedek varsa (Mac) uyarlanan sınırda (`subtitleLimit`) takılı sayılır;
            // yedeksiz (iPhone) beklemenin bir yararı olmadığından eski süre geçerlidir.
            let limitMs = lane === primary && item.priority == .subtitle && rescueUsable ? subtitleLimit : timeoutMs
            item.limitMs = limitMs
            return (item, lane === primary ? nil : _rescuer, limitMs)
        }
        guard let next else { return }
        let item = next.item
        let limitMs = next.limitMs
        lane.queue.async { [self] in
            let thread = Thread.current.threadDictionary
            if let rescuer = next.rescuer { thread[Self.rescuerKey] = RescuerBox(rescuer) }
            thread[Self.cancellationKey] = item.cancellation
            // Her okuma kendi autorelease havuzunda (#1390): Vision'ın autorelease ettiği nesneler (istek, sonuçlar,
            // IOSurface tamponları) okuma bitince bırakılır. Kuyruğun iş parçacığı okumalarla hiç boşalmadan dönerse
            // GCD'nin havuzu boşaltmasına bırakılmaz (yardımcı süreçte bu yüzden okuma başına ~2,5 MB birikiyordu).
            let (outcome, attempt) = autoreleasepool { read(item, rescued: next.rescuer != nil) }
            thread.removeObject(forKey: Self.rescuerKey)
            thread.removeObject(forKey: Self.cancellationKey)
            // Düzey, sonuç teslim edilmeden değişir: çağıranın sonraki okuması yeni düzeyi görür.
            let settled = settle(item, outcome, on: lane)
            // Yanındaki yedek okuması sürerken buradaki hata çağırana verilmez. Süresi dolan okumanın hatası (çoğu zaman
            // iptali) da verilmez: `expire` yedeği bırakıp olayları yazdıktan sonra süre aşımını kendisi teslim eder.
            if attempt.error == nil || !(item.isCopy || lock.withLock({ item.expired })) { attempt.deliver() }
            finished(item, outcome, on: lane, settled: settled)
        }
        DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + .milliseconds(limitMs)) { [self, weak item, weak lane] in
            guard let item, let lane else { return }
            overdue(item, on: lane)
        }
    }

    /// Okuma kuyruğunun iş parçacığında: okur. İsabetli düzey hata verirse aynı kare hemen hızlı düzeyde okunur (#1999):
    /// düzey değişene kadar geçen karelerin (ve sınanan karenin) altyazısı da gelir. Çağıranı bekletip süresi dolan okuma
    /// yeniden denenmez.
    private func read(_ item: Item, rescued: Bool) -> (outcome: Outcome, attempt: Attempt) {
        let thread = Thread.current.threadDictionary
        defer { thread.removeObject(forKey: Self.levelKey) }
        var outcome = Outcome()
        if rescued {
            let attempt = item.work()
            outcome.rescue = Self.result(attempt.error, countsAll: true, item)
            return (outcome, attempt)
        }
        thread[Self.levelKey] = item.fast
        let attempt = item.work()
        let result = Self.result(attempt.error, item)
        if item.fast {
            outcome.fast = result
            return (outcome, attempt)
        }
        outcome.accurate = result
        guard case .failed = result, !lock.withLock({ item.expired }) else { return (outcome, attempt) }
        thread[Self.levelKey] = true
        let again = item.work()
        outcome.fast = Self.result(again.error, item)
        return (outcome, again)
    }

    /// Okumanın sonucu. İptal edilen okuma ve okuma sırasının kendi hataları okuyucunun hatası sayılmaz (`countsAll`:
    /// yedeğin `ReadQueueError`'ı sayılır, ör. açılamayan yardımcı süreç).
    private static func result(_ error: Error?, countsAll: Bool = false, _ item: Item) -> Outcome.Result {
        guard let error else { return .read }
        if item.cancellation.isCancelled || error is CancellationError { return .notTried }
        if !countsAll, error is ReadQueueError { return .notTried }
        return .failed(String("\(error)".prefix(160)))
    }

    /// Okumanın sonucundan düzey ve okuyucu kararı çıkarır (#1999): isabetli düzey art arda hata verince hızlı düzeye
    /// geçilir, sınanan okuma okuyabilirse isabetli düzeye dönülür, hızlı düzey de hata verirse okumalar yedeğe geçer.
    private func settle(_ item: Item, _ outcome: Outcome, on lane: Lane) -> [Event] {
        var events: [Event] = []
        var promote: ReadRescuer?
        var abandon: ReadRescuer?
        lock.withLock {
            guard lane.running === item else { return }
            let now = clock()
            if lane === rescue, primaryRetryAt != nil, case .failed(let error) = outcome.rescue {
                // Asıl okuyucu da yedek de hata veriyor: art arda `errorLimit` hata bir takılma sayılır, yedek yeniden
                // açılır ya da sıradakine geçilir (`ChainedRescuer`). Sınır dolunca okuma asıl okuyucuda denenir.
                rescueErrors += 1
                guard rescueErrors >= errorLimit else { return }
                rescueFailures += 1
                lastRescueFailure = now
                abandon = _rescuer
                if rescueFailures <= maxRescueFailures {
                    events.append(.rescueFailing(errors: rescueErrors, error: error, failures: rescueFailures))
                }
                rescueErrors = 0
            }
            guard lane === primary else { return }
            let ms = now - (item.started ?? item.submitted)
            if outcome.accurate == .read {
                accurateErrors = 0
                accurateReads += 1
                if accurateReads >= Self.healthyAccurateReads { levelProbes = 0 }
            }
            if item.probesLevel, let since = fastLevelSince {
                if outcome.accurate == .read, ms < timeoutMs {
                    fastLevelSince = nil
                    VisionReader.useFastLevel = false
                    // Yeniden takılırsa bir takılmada yine hızlı düzeye geçilir.
                    stalls = max(0, (degradeAfterStalls ?? 1) - 1)
                    events.append(.restored(afterMs: now - since))
                } else {
                    accurateReads = 0
                    fastLevelSince = now
                    var error: String?
                    if case .failed(let text) = outcome.accurate { error = text }
                    events.append(.accurateProbeFailed(error: error, ms: ms, nextInMs: accurateRetry))
                }
            } else if case .failed(let error) = outcome.accurate, outcome.fast == .read {
                // Aynı kare hızlı düzeyde okundu: hata karede değil, isabetli düzeyde.
                accurateReads = 0
                accurateErrors += 1
                if accurateErrors >= errorLimit, fastLevelSince == nil {
                    useFastLevelForAWhile(now: now)
                    events.append(.accurateFailing(errors: accurateErrors, error: error, retryInMs: accurateRetry))
                    accurateErrors = 0
                }
            }
            if outcome.didRead { fastErrors = 0 }
            // Yalnız altyazı okuması sayılır: arka planın okunamayan kırpığı (ek alan) okuyucuyu değiştirmez.
            if item.priority == .subtitle, case .failed(let error) = outcome.fast {
                fastErrors += 1
                if fastErrors >= errorLimit, primaryRetryAt == nil {
                    primaryRetryAt = now + primaryRetryMs
                    probation = nil
                    rescueErrors = 0
                    promote = rescueUsable ? _rescuer : nil
                    events.append(.primaryFailing(errors: fastErrors, error: error, rescued: rescueUsable))
                }
            }
        }
        promote?.preferFullQuality()
        abandon?.abandon()
        return events
    }

    private func finished(_ item: Item, _ outcome: Outcome, on lane: Lane, settled: [Event]) {
        var events = settled
        var standDown: ReadRescuer?
        var rearm: Lane?
        lock.withLock {
            guard lane.running === item else { return }
            lane.running = nil
            if !item.expired { lane.completed += 1 }
            let now = clock()
            // Asıl okuyucudaki altyazı okumasının süresi uyarlanan sınıra (`subtitleLimit`) katılır; takılı sayılıp sonra
            // biten okumanınki de (yavaşlayan cihazın gerçek süresi).
            if lane === primary, !lane.abandoned, item.priority == .subtitle, let started = item.started {
                subtitleSamples.append(now - started)
                if subtitleSamples.count > Self.subtitleSampleCount { subtitleSamples.removeFirst() }
            }
            if lane.abandoned {
                // Bırakılan okuma sonunda bitti: iş parçacığı serbest, sınırdan düşülür. Eskiden sayaç süreç boyunca
                // yalnız artıyordu; uzun oyunda (TestFlight, X: "2 saat sonra altyazı gitti, uygulamayı kapatıp açınca
                // düzeldi") dördüncü takılma bırakılamıyor, altyazı uygulama kapatılana dek bir daha gelmiyordu.
                lane.abandoned = false
                abandonedStalls = max(0, abandonedStalls - 1)
                events.append(.abandonedFinished(stillStuck: abandonedStalls, error: outcome.error))
                if abandonedStalls == 0 {
                    // Bırakılan okumaların hepsi bitti: kilit serbest, art arda bırakma sınırı sıfırlanır.
                    abandonStreak = 0
                    parked = false
                    probeAttempts = 0
                }
                // Sınır ya da kilit yüzünden durdurulan bırakma, takılma sürüyorsa yeniden kurulur (aralıklı boşuna
                // deneme yok; yalnız bırakılan okuma bitince).
                if primary.stalledSince != nil, !parked { rearm = primary }
            } else if lane === primary {
                if let since = lane.stalledSince {
                    // Takılan okuma sonunda bitti: asıl okuyucu yeniden kullanılır.
                    let ran = now - (lane.stallStarted ?? since - timeoutMs)
                    lane.stalledSince = nil
                    lane.stallStarted = nil
                    probation = nil
                    parked = false
                    probeAttempts = 0
                    rescueFailures = 0
                    rescueBorrowed = false
                    standDown = _rescuer
                    events.append(.recovered(ms: ran))
                    // Takılma yineleniyorsa isabetli düzey (Neural Engine) bir süre (`fastLevelHoldMs`) bırakılır: hızlı
                    // düzey o yolu hiç kullanmaz. Süre dolunca isabetli düzey yeniden denenir (#1210). Takılıyken
                    // değiştirmek işe yaramaz (istek aynı kilidi bekler); düzelince değişir.
                    // Yalnız `timeoutMs`'i aşan okuma sayılır: altyazıyı bekletmemek için erken takılı sayılan, birkaç
                    // saniyede biten okuma (ör. "Ekranı çevir"in bütün kare okuması) isabetli düzeyi bıraktırmaz.
                    if ran >= timeoutMs { stalls += 1 }
                    if ran >= timeoutMs, let degradeAfterStalls, stalls >= degradeAfterStalls, fastLevelSince == nil {
                        useFastLevelForAWhile(now: now)
                        events.append(.degraded(stalls: stalls))
                    }
                } else if outcome.error != nil {
                    // Sınanan asıl okuyucu hata verdi (#1999): sınama baştan başlar, hata sürüyorsa `primaryRetryMs` sonra.
                    if primaryRetryAt != nil {
                        probation = nil
                        primaryRetryAt = now + primaryRetryMs
                    } else if probation != nil {
                        probation = 0
                    }
                    standDown = endBorrowedRescue()
                } else if primaryRetryAt != nil {
                    // Asıl okuyucu yeniden okuyor. Yedek kullanılırken art arda `recoverAfterReads` okuma beklenir; yedeksiz
                    // okumalar zaten ondan geliyor.
                    let passed = probation.map { $0 + 1 }
                    if let passed, passed < recoverAfterReads {
                        probation = passed
                    } else {
                        probation = nil
                        primaryRetryAt = nil
                        rescueFailures = 0
                        rescueErrors = 0
                        rescueBorrowed = false
                        standDown = _rescuer
                        events.append(.recoveredFromErrors(reads: passed ?? 1))
                    }
                } else if let passed = probation {
                    // Yeniden kurulan okuyucu okumayı sınırında bitirdi (süresi dolan okuma takılma sayılırdı).
                    probation = passed + 1
                    if passed + 1 >= recoverAfterReads {
                        probation = nil
                        // Yeniden kurulan okuyucu sağlıklı: art arda bırakma sınırı sıfırlanır. Kilitliyken yapılan
                        // sınamadan dönüldüyse kilit de kalkar (bırakılan istekler hiç dönmese de Vision serbest).
                        abandonStreak = 0
                        parked = false
                        probeAttempts = 0
                        rescueFailures = 0
                        rescueBorrowed = false
                        standDown = _rescuer
                        events.append(.recoveredAfterRebuild(reads: passed + 1))
                    }
                } else {
                    standDown = endBorrowedRescue()
                }
            } else {
                // Asıl okuyucu hata verirken yedeğin hatası `settle`'da sayılır.
                if !item.expired, primaryRetryAt == nil || outcome.didRead {
                    rescueFailures = 0
                    rescueErrors = 0
                }
                standDown = endBorrowedRescue()
            }
        }
        standDown?.standDown()
        events.forEach { onEvent?($0) }
        // Bırakılan okuma bitince takılı okuma da bitebilir (kilit serbest kaldı); bırakmadan önce bir süre beklenir.
        if let rearm { scheduleAbandon(rearm, inMs: abandonRetryMs) }
        pump(lane)
    }

    /// Okuma `timeoutMs`'dir sürüyor: çağırana süre aşımı döner, kuyruk takılı sayılır.
    private func overdue(_ item: Item, on lane: Lane) {
        var event: Event?
        var abandon: ReadRescuer?
        var stranded: [Item] = []
        var abandonIn: Int?
        var parkedEvent: Event?
        var promote: ReadRescuer?
        var cancelRescue = false
        var probeIn: Int?
        let stuck: Bool = lock.withLock {
            guard lane.running === item, !item.expired else { return false }
            item.expired = true
            let stall = Stall(detail: item.detail, ms: clock() - (item.started ?? item.submitted),
                              thermal: Self.thermalName(), memoryMB: Self.memoryMB(),
                              pending: primary.pending.count + rescue.pending.count,
                              running: (primary.running == nil ? 0 : 1) + (rescue.running == nil ? 0 : 1))
            if lane === primary {
                lane.stalledSince = clock()
                lane.stallStarted = item.started ?? item.submitted
                // Yeniden kurulan okuyucu da takıldıysa sınama biter, okumalar yine yedekte.
                probation = nil
                if abandonedStalls > 0, lane.completed == 0 {
                    // Yeniden kurulan okuyucu tek okuma bitiremeden takıldı: kilit bırakılan okumada (süreç geneli).
                    // Yeni okuyucu kurmak boşuna; takılı okuma kilit serbest kalınca kendiliğinden biter (#1307).
                    parked = true
                    parkedEvent = .parked(stillStuck: abandonedStalls, rescued: rescueUsable)
                    probeIn = nextProbeDelay
                    promote = rescueUsable ? _rescuer : nil
                } else if parked {
                    // Kilitliyken sınanan okuyucu birkaç okumadan sonra takıldı: bırakma (yalnız kilitsizken) yerine
                    // sonraki sınama.
                    probeIn = nextProbeDelay
                } else if let abandonStallAfterMs {
                    abandonIn = abandonStallAfterMs - stall.ms
                }
                // Bekleyenler yedeğe taşınır; yedek yoksa beklemeden hata alırlar.
                let waiting = lane.pending
                lane.pending = []
                if rescueUsable, rescue.stalledSince == nil { rescue.pending.append(contentsOf: waiting) } else { stranded = waiting }
                event = .stalled(stall, rescued: rescueUsable)
            } else {
                // Yedek bağlam da takıldı: bırakılır, sonraki okuma yeni bağlamda (yeni kuyruk, yeni süreç) yapılır.
                rescueFailures += 1
                lastRescueFailure = clock()
                cancelRescue = true
                abandon = _rescuer
                stranded = lane.pending
                rescueGeneration += 1
                rescue = Lane(label: "\(label).yedek.\(rescueGeneration)")
                event = .rescueFailed(stall, failures: rescueFailures)
            }
            return true
        }
        guard stuck else { return }
        // Yedekteki takılan istek de iptal edilir (#1667): dönerse iş parçacığı serbest kalır, takılı istekler birikmez.
        if cancelRescue { item.cancellation.cancel() }
        abandon?.abandon()
        // Asıl okuyucu kilitli: yedek kalıcı okuyucudur, isabetli düzeye hemen geçer (#1333).
        promote?.preferFullQuality()
        if let event { onEvent?(event) }
        if let parkedEvent { onEvent?(parkedEvent) }
        if let abandonIn { scheduleAbandon(lane, inMs: abandonIn) }
        if let probeIn { scheduleParkedProbe(inMs: probeIn) }
        // `resume` bir kez teslim eder: iş sonradan bitse de çağıran süre aşımını almış olur.
        item.fail(ReadQueueError.timedOut(ms: item.limitMs ?? timeoutMs))
        stranded.forEach { $0.fail(ReadQueueError.stuck) }
        let next = lock.withLock { rescue }
        pump(next)
    }

    /// Kilitliyken asıl okuyucunun yeniden sınanma aralığı (#1731).
    public static let defaultParkedProbeMs = 60_000
    /// Sınama aralığının üst sınırı.
    public static let maxParkedProbeMs = 480_000
    /// Kilitliyken en çok bu kadar bitmemiş bırakılmış okuma varken sınanır (her tutmayan sınama bir iş parçacığı tutar).
    public static let maxParkedProbeThreads = 5

    /// Kilit altında okunur: sıradaki sınamaya kadar beklenecek süre; sınanmayacaksa nil.
    private var nextProbeDelay: Int? {
        guard let parkedProbeMs else { return nil }
        let doubled = parkedProbeMs << min(probeAttempts, 4)
        return min(doubled, max(parkedProbeMs, Self.maxParkedProbeMs))
    }

    private func scheduleParkedProbe(inMs: Int) {
        DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + .milliseconds(max(1, inMs))) { [weak self] in
            self?.probeParked()
        }
    }

    /// Asıl okuyucu kilitli ve okumalar satır yeri vermeyen yedekte (iPhone'da Canlı Metin; satırların yeri yok, telefon
    /// ve ekran yazısı çevrilemez): asıl okuyucu yeni kuyrukta yeniden sınanır. Okumalar yedekte sürer, aynı okuma yeni
    /// kuyruğa da verilir; art arda `recoverAfterReads` okuma süresinde biterse asıl okuyucuya dönülür, kilit kalkar.
    /// Tutmazsa aralık iki katına çıkar (en çok `maxParkedProbeMs`); bitmemiş bırakılmış okuma `maxParkedProbeThreads`'e
    /// varınca sınama durur.
    ///
    /// #1731 (CS-6KD36K, iPhone 1.0.21) ve #1737 (iPhone 1.0.22, 3 kez): kilitten çıkmanın tek yolu bırakılan takılı
    /// okumanın bitmesiydi (`finished` → `parked = false`); iptal edilen Vision isteği hiçbir günlükte dönmedi ("bırakılan
    /// takılı okuma sonunda bitti" satırı yok), asıl okuyucu bir daha hiç denenmedi, okumalar uygulama kapatılana dek
    /// Canlı Metin'de kaldı. Yedeğin 30 sn'de bir yeniden denenmesi (#1671) yedeğin kendisi içindi, asıl okuyucu için değil.
    /// Yedek isabetliyse (Mac: ayrı süreç) sınanmaz: altyazı zaten tam kalitede.
    @discardableResult
    func probeParked() -> Bool {
        var stuck: Item?
        let started: (attempt: Int, next: Int)? = lock.withLock {
            guard parked, primary.stalledSince != nil, probation == nil, let _rescuer, !_rescuer.isFullQuality,
                  abandonedStalls < Self.maxParkedProbeThreads else { return nil }
            probeAttempts += 1
            abandonedStalls += 1
            stuck = primary.running
            primary.abandoned = true
            primaryGeneration += 1
            primary = Lane(label: "\(label).\(primaryGeneration)")
            probation = 0
            useFastLevelForAWhile(now: clock())
            return (probeAttempts, nextProbeDelay ?? 0)
        }
        guard let started else { return false }
        if stuck != nil, cancelsAbandonedRead() { stuck?.cancellation.cancel() }
        onEvent?(.probing(attempt: started.attempt, nextInMs: started.next))
        return true
    }

    /// Takılan asıl okuyucu `abandonStallAfterMs` dolunca hâlâ takılıysa bırakılır. Bırakılamadıysa (sınır dolu ya da
    /// asıl okuyucu kilitli) aralıklı yeniden denenmez: eskiden 5 sn'de bir boşuna deneniyordu (#1307). Bırakılan okuma
    /// bitince (`finished`) yeniden kurulur.
    private func scheduleAbandon(_ lane: Lane, inMs: Int) {
        guard let abandonStallAfterMs else { return }
        DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + .milliseconds(max(1, inMs))) { [self, weak lane] in
            guard let lane else { return }
            let stalledFor: Int? = lock.withLock {
                abandonChecks += 1
                guard lane === primary, let since = lane.stalledSince else { return nil }
                return clock() - (lane.stallStarted ?? since - timeoutMs)
            }
            guard let stalledFor else { return }
            if stalledFor >= abandonStallAfterMs {
                abandonStall(olderThanMs: abandonStallAfterMs)
                return
            }
            scheduleAbandon(lane, inMs: abandonStallAfterMs - stalledFor)
        }
    }

    /// Bırakılan okuma bitince takılmanın yeniden bırakılmadan önce beklenen süre (ms): takılı okuma da o arada bitebilir.
    public static let defaultAbandonRetryMs = 5_000
    private let abandonRetryMs: Int
    /// Zamanlanmış bırakma denetimlerinin sayısı (testler: sınır doluyken boşuna denenmediğini görür).
    private var abandonChecks = 0
    var abandonCheckCount: Int { lock.withLock { abandonChecks } }

    /// Sonucu yalnız bir kez teslim eden sarmalayıcı.
    private final class Once<T: Sendable>: @unchecked Sendable {
        private let lock = NSLock()
        private var continuation: CheckedContinuation<Result<T, Error>, Never>?
        init(_ continuation: CheckedContinuation<Result<T, Error>, Never>) { self.continuation = continuation }
        func resume(_ result: Result<T, Error>) {
            let pending: CheckedContinuation<Result<T, Error>, Never>? = lock.withLock {
                defer { continuation = nil }
                return continuation
            }
            pending?.resume(returning: result)
        }
    }

    // MARK: - Tanı

    static func uptimeMs() -> Int { Int(DispatchTime.now().uptimeNanoseconds / 1_000_000) }

    public static func thermalName(_ state: ProcessInfo.ThermalState = ProcessInfo.processInfo.thermalState) -> String {
        switch state {
        case .nominal: return "nominal"
        case .fair: return "fair"
        case .serious: return "serious"
        case .critical: return "critical"
        @unknown default: return "bilinmiyor"
        }
    }

    /// Sürecin bellek ayak izi (MB).
    public static func memoryMB() -> Int? {
        #if canImport(Darwin)
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<integer_t>.size)
        let result = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        return result == KERN_SUCCESS ? Int(info.phys_footprint / 1_048_576) : nil
        #else
        return nil
        #endif
    }
}

extension ReadQueue.Stall {
    /// Günlük satırı: "altyazı 1728x324 derin, 10004 ms; ısı: nominal, bellek 412 MB, sırada 1, süren 1".
    public var logText: String {
        let memory = memoryMB.map { "\($0) MB" } ?? "?"
        return "\(detail.isEmpty ? "okuma" : detail), \(ms) ms; ısı: \(thermal), bellek \(memory), sırada \(pending), süren \(running)"
    }
}

extension ReadQueue.Event {
    /// Okuma hatasıyla ilgili olayların günlük satırı (Mac ve iPhone aynı, #1999); öbür olaylarda nil. Olaylar yalnız düzey
    /// ya da okuyucu değişince ve sınamada gelir, hata veren her okumada değil.
    public var errorLogText: String? {
        switch self {
        case .restored(let ms):
            return "hızlı düzeyin süresi doldu (\(ms / 1000) sn), isabetli düzey sınandı ve okudu; okuma yeniden isabetli düzeyde"
        case .accurateFailing(let errors, let error, let retry):
            return "isabetli düzey art arda \(errors) okumada hata verdi (\(error)); okuma hızlı düzeyde sürüyor, isabetli düzey "
                + "\(retry / 1000) sn sonra tek okumayla sınanacak"
        case .accurateProbeFailed(let error, let ms, let next):
            let why = error.map { "hata verdi (\($0))" } ?? "\(ms) ms sürdü"
            return "isabetli düzey sınandı, \(why); okuma hızlı düzeyde sürüyor, sonraki sınama \(next / 1000) sn sonra"
        case .primaryFailing(let errors, let error, let rescued):
            return "asıl okuyucu hızlı düzeyde de art arda \(errors) okumada hata verdi (\(error)); "
                + (rescued ? "okumalar yedek okuyucuya geçti, asıl okuyucu aralıklarla sınanacak" : "yedek okuyucu yok, okuma yeniden denenecek")
        case .recoveredFromErrors(let reads):
            return "asıl okuyucu yeniden okuyor (art arda \(reads) okuma); asıl okuyucuya dönüldü"
        case .rescueFailing(let errors, let error, let failures):
            return "yedek okuyucu da art arda \(errors) okumada hata verdi (\(failures). kez: \(error)); yeniden açılıyor"
        default:
            return nil
        }
    }
}

extension ReadQueue {
    /// Günlükte karenin boyutu: "altyazı 1728x324 derin".
    public static func detail(_ name: String, _ image: CGImage, deep: Bool = false) -> String {
        "\(name) \(image.width)x\(image.height)\(deep ? " derin" : "")"
    }
}
