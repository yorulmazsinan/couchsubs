// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.remoteplay

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ReconnectTest {
    /** PS5 oturumu birkaç saniyede düşürüyorsa aralık sıfırlanmaz; uzun süren oturumdan sonra baştan başlar (Mac ve Windows ile aynı). */
    @Test
    fun shortSessionsKeepBackingOff() {
        val policy = ReconnectPolicy()
        assertEquals(2, policy.nextDelaySeconds())
        policy.connected(10_000)
        policy.ended(14_000)
        // Bağlı oturum kopunca PS5 eski oturumu bıraksın diye en az 8 sn.
        assertEquals(8, policy.nextDelaySeconds())
        policy.connected(20_000)
        policy.ended(20_000 + ReconnectPolicy.STABLE_AFTER_MS)
        assertEquals(8, policy.nextDelaySeconds())
        // Bağlanamayan denemeler büyümeye devam eder.
        assertEquals(16, policy.nextDelaySeconds())
    }

    /** Redmi Pad, iPad: birer dakika süren oturumlar aralığı sıfırlıyor, her dakika bağlanıp kopuyordu. */
    @Test
    fun minuteLongSessionsKeepBackingOff() {
        val policy = ReconnectPolicy()
        val delays = List(4) { round ->
            val connected = round * 1_000_000L
            policy.connected(connected)
            policy.ended(connected + 90_000)
            policy.nextDelaySeconds()
        }
        assertEquals(listOf(8, 16, 32, 60), delays)
    }

    /** Üç dört dakikada bir kopan ağda bekleme büyümez (5 dk kuralında 8, 16, 32, 60 sn diye büyüyüp 60 sn'de kalıyordu). */
    @Test
    fun sessionsOfAFewMinutesRetryAfterEightSeconds() {
        val policy = ReconnectPolicy()
        val delays = List(4) { round ->
            val connected = round * 1_000_000L
            policy.connected(connected)
            policy.ended(connected + 180_000)
            policy.nextDelaySeconds()
        }
        assertEquals(listOf(8, 8, 8, 8), delays)
    }

    @Test
    fun backoffDoublesUpToSixtySeconds() {
        val policy = ReconnectPolicy()
        assertEquals(listOf(2, 4, 8, 16, 32, 60, 60), List(7) { policy.nextDelaySeconds() })
    }

    /**
     * CS-8NTKPU (#1862): 720p'ye geçiş ve 1080p'ye dönüş için oturumu biz kapatıyoruz; kopma değildir, sonraki beklemeyi
     * büyütmez (ikinci geçişte "already in use" 8 yerine 16 sn bekletiyordu). Uzun süren oturum aralığı yine sıfırlar.
     */
    @Test
    fun ourOwnRestartDoesNotGrowTheBackoff() {
        val policy = ReconnectPolicy()
        policy.connected(0)
        policy.restarted(680_000)
        policy.connected(690_000)
        policy.restarted(702_000)
        // PS5 yine de "already in use" derse bugünkü bekleme baştan başlar.
        policy.ended(705_000)
        assertEquals(listOf(8, 16, 32), List(3) { policy.nextDelaySeconds(inUse = true) })
        // Büyümüş aralık kısa oturumun ardından kendi kapatmamızla sıfırlanmaz, uzun oturumdan sonra sıfırlanır.
        policy.connected(800_000)
        policy.restarted(810_000)
        assertEquals(60, policy.nextDelaySeconds())
        policy.connected(900_000)
        policy.restarted(900_000 + ReconnectPolicy.STABLE_AFTER_MS)
        assertEquals(2, policy.nextDelaySeconds())
    }

    /** Kendi kapatmamızdan sonra PS5 eski oturumu ~8 sn'de bırakıyor: önce beklenir, "already in use" gelirse en çok iki kısa deneme. */
    @Test
    fun ourOwnRestartWaitsForThePs5ThenRetriesQuicklyTwice() {
        val restart = OwnRestart()
        // Kendi kapatmamız yoksa hemen bağlanılır, "already in use" bugünkü beklemeye kalır.
        assertEquals(0L, restart.began(0))
        assertEquals(null, restart.inUseDelaySeconds())
        restart.closed(100_000, silentMs = 200)
        assertEquals(6_000L, restart.began(100_000))
        assertEquals(listOf(3, 3, null, null), List(4) { restart.inUseDelaySeconds() })
        // Başka nedenle kopunca kısa deneme hakkı kalmaz.
        restart.closed(200_000, silentMs = 0)
        restart.began(200_000)
        assertEquals(3, restart.inUseDelaySeconds())
        restart.droppedOtherwise()
        assertEquals(null, restart.inUseDelaySeconds())
        assertEquals(
            "PS5 oturumu: kendi kapattığımız oturumu PS5 bıraksın diye 6 sn sonra yeniden bağlanılıyor", OwnRestart.waitingLine(6_000))
        assertEquals(
            "PS5 oturumu: PS5 kendi kapattığımız oturumu henüz bırakmadı; 3 sn sonra yeniden denenecek", OwnRestart.retryLine())
    }

    /**
     * Uyku, ağ değişimi, öne dönüş (reconnectNow): 17 olayın 17'sinde 2-3 sn sonraki istek reddedildi. Kapatmanın üstünden
     * geçen süre beklemeden düşülür; bağlanınca hak ve bekleme kalmaz.
     */
    @Test
    fun timeSinceOurOwnCloseIsSubtractedFromTheWait() {
        val restart = OwnRestart()
        restart.closed(0, silentMs = 0)
        // Beklerken yeniden çağrıldı (iPhone bir daha öne geldi): süre baştan başlamaz.
        assertEquals(4_500L, restart.began(1_500))
        assertEquals("PS5 oturumu: kendi kapattığımız oturumu PS5 bıraksın diye 5 sn sonra yeniden bağlanılıyor", OwnRestart.waitingLine(4_500))
        // 9 sn önce kapatıldı (CS-DR7EY9): hemen bağlanılır, reddedilirse yine kısa deneme.
        assertEquals(0L, restart.began(9_000))
        assertEquals(3, restart.inUseDelaySeconds())
        // Görüntü bekçisinin kapattığı oturum için de geçerli; ardından gelen kopma süreyi silmez.
        restart.closed(100_000, silentMs = 22_000)
        restart.droppedOtherwise()
        assertEquals(6_000L, restart.began(100_000))
        restart.reset()
        assertEquals(0L, restart.began(100_100))
        assertEquals(null, restart.inUseDelaySeconds())
    }

    /**
     * PS5, sesi çıkmayan oturumu ~25 sn'de kendisi bırakıyor (telefon askıdaydı, bilgisayar uyudu): günlüklerde 27 sn ve
     * üstü sessizlikten sonra 16 isteğin 16'sı hemen kabul edildi, 24 sn'ye kadar 50 istekten 48'i reddedildi.
     */
    @Test
    fun sessionThatWentSilentLongAgoIsReopenedAtOnce() {
        val restart = OwnRestart()
        restart.closed(0, silentMs = OwnRestart.SELF_RELEASE_MS - 1)
        assertEquals(6_000L, restart.began(0))
        restart.closed(50_000, silentMs = OwnRestart.SELF_RELEASE_MS)
        assertEquals(0L, restart.began(50_000))
        assertEquals(null, restart.inUseDelaySeconds())
        // Çoktan kapanmış oturum: ne bekleme ne kısa deneme; "already in use" başka bir cihazdandır.
        restart.closed(100_000, silentMs = 0)
        assertEquals(0L, restart.began(100_000 + OwnRestart.SELF_RELEASE_MS))
        assertEquals(null, restart.inUseDelaySeconds())
    }

    @Test
    fun silenceIsMeasuredFromTheLastPicture() {
        val watchdog = PictureWatchdog()
        assertEquals(null, watchdog.silentMs(1_000))
        watchdog.connected(1_000)
        assertEquals(500L, watchdog.silentMs(1_500))
        watchdog.picture(2_000)
        assertEquals(26_000L, watchdog.silentMs(28_000))
        watchdog.ended()
        assertEquals(null, watchdog.silentMs(28_000))
    }

    @Test
    fun inUseWaitsAtLeastEightSeconds() {
        val policy = ReconnectPolicy()
        assertEquals(listOf(8, 16, 32), List(3) { policy.nextDelaySeconds(inUse = true) })
    }

    /** Kablosuz ağda akış sık kopuyordu (GitHub #388, #401): on dakikada iki kopmadan sonra 720p istenir. */
    @Test
    fun twoDropsWithinWindowLowerTo720p() {
        val quality = QualityFallback()
        assertFalse(quality.dropped(0))
        assertFalse(quality.lowered)
        assertTrue(quality.dropped(120_000))
        assertTrue(quality.lowered)
        assertFalse(quality.dropped(130_000))
        assertTrue(quality.lowered)
    }

    @Test
    fun dropsFarApartKeep1080p() {
        val quality = QualityFallback()
        assertFalse(quality.dropped(0))
        assertFalse(quality.dropped(QualityFallback.WINDOW_MS + 1))
        assertFalse(quality.dropped(2 * QualityFallback.WINDOW_MS + 2))
        assertFalse(quality.lowered)
    }

    /** CS-55WBMD (Galaxy S7 Edge, yazılım çözücü): 150 karenin ~50'si çözücüce reddediliyor, FEC kaybı yok. */
    private fun statsLine(elapsed: Int, frames: Int, refused: Int, fec: Int = 0) =
        "Video in the last $elapsed ms: $frames frames, ${frames - refused - 45} delivered, $fec FEC failed, " +
            "0 skipped waiting for IDR, 45 missing reference, $refused refused by decoder, 99 corrupt reports, 0 IDR requests, 0 IDR received"

    @Test
    fun statsLineIsParsed() {
        val stats = DecoderFallback.parse("12-09 22:46:46.975 I CouchSubsChiaki: " + statsLine(5005, 150, 54))
        assertEquals(DecoderFallback.VideoStats(5005, 150, 51, 0, 54, 45), stats)
        assertEquals(null, DecoderFallback.parse("Missing reference frame 5890 for decoding frame 5891"))
    }

    /** Kare özeti satırları art arda gelir: süre, kare, ulaşan, ret, eksik referans. İlk satır [fromMs]'den sayılır. */
    private fun DecoderFallback.play(fromMs: Long, rows: List<LongArray>, canSwitch: Boolean = true): List<DecoderFallback.Verdict?> {
        var at = fromMs
        return rows.map {
            at += it[0]
            report(DecoderFallback.VideoStats(it[0], it[1].toInt(), it[2].toInt(), 0, it[3].toInt(), it[4].toInt()), at, canSwitch)
        }
    }

    /** CS-55WBMD (Galaxy S7 Edge, yazılım çözücü): akış dakikalarca böyle sürüyor. Mac/iPhone ve Windows'ta aynı sayılar. */
    private val steadyRefusal = listOf(
        longArrayOf(5005, 150, 51, 54, 45), longArrayOf(5033, 151, 64, 38, 49), longArrayOf(5004, 150, 57, 45, 48),
        longArrayOf(5005, 150, 47, 52, 51), longArrayOf(5005, 150, 48, 49, 53), longArrayOf(5005, 150, 52, 50, 48),
    )
    /** CS-8NTKPU (#1862, Redmi Note 8 Pro): geçişi başlatan tek 10 sn'lik sıkışma. */
    private val shortStrain = listOf(longArrayOf(5014, 150, 81, 38, 31), longArrayOf(5032, 151, 96, 35, 20))

    /** Sürekli reddeden cihaz 30 sn'de 720p'ye iner; ekran yazısı bulucusu o ana kadar (10. sn'de) seyrekleşmiştir. */
    @Test
    fun decoderThatKeepsRefusingFramesSwitchesTo720pOnce() {
        val fallback = DecoderFallback()
        fallback.connected(0)
        fallback.play(0, steadyRefusal.take(2))
        assertTrue(fallback.strained(10_038))
        val verdicts = fallback.apply { connected(0) }.play(0, steadyRefusal)
        assertTrue(verdicts.dropLast(1).all { it == null })
        assertEquals(DecoderFallback.Verdict(288, 901), verdicts.last())
        assertEquals("PS5: çözücü yetişemiyor (288/901 kare reddedildi), 720p'ye geçiliyor", DecoderFallback.line(verdicts.last()!!))
        assertTrue(fallback.switched)
        // Çeviri başına bir kez: sonraki kötü pencereler yeniden geçiş istemez.
        fallback.connected(40_000)
        assertTrue(fallback.play(40_000, steadyRefusal + steadyRefusal).all { it == null })
    }

    /**
     * CS-8NTKPU (#1862): tek 10 sn'lik sıkışma (73/301 kare) 720p'ye geçiriyor, iki kesintide ~36 sn görüntü kayboluyordu;
     * aynı oturum sonra 33 dk 1080p'de sorunsuz sürdü. Artık yalnız bulucu seyrekleşir.
     */
    @Test
    fun shortStrainKeeps1080p() {
        val fallback = DecoderFallback()
        fallback.connected(-600_000)
        assertEquals(listOf(null, null), fallback.play(0, shortStrain))
        assertTrue(fallback.strained(10_046))
        // Sağlıklı süre yazılmaz; sonraki kısa sıkışmalar öncekine eklenmez.
        assertEquals(listOf(null, null), fallback.play(30_000, shortStrain))
        assertEquals(listOf(null, null), fallback.play(60_000, shortStrain))
        assertFalse(fallback.switched)
    }

    /** CS-9JU874: 10-15 sn'lik sıkışmaların arasında çözücü toparlanıyor; kesintisiz 30 sn olmadıkça geçilmez. */
    @Test
    fun strainThatEasesInBetweenKeeps1080p() {
        val fallback = DecoderFallback()
        fallback.connected(0)
        val cycle = listOf(longArrayOf(5005, 142, 80, 30, 32), longArrayOf(5010, 140, 49, 46, 45), longArrayOf(5007, 146, 127, 10, 9))
        assertTrue(fallback.play(0, cycle + cycle + cycle + cycle).all { it == null })
        assertFalse(fallback.switched)
    }

    @Test
    fun networkLossOrFewRefusalsKeep1080p() {
        // FEC kaybı yüksek: sorun ağ, kopma kuralına kalır.
        val lossy = DecoderFallback()
        // %20 ve altı ret geçiş yapmaz.
        val mild = DecoderFallback()
        for (at in 5_000L..60_000L step 5_000L) {
            assertEquals(null, lossy.report(DecoderFallback.VideoStats(5000, 150, 60, 10, 50), at))
            assertEquals(null, mild.report(DecoderFallback.VideoStats(5000, 150, 120, 0, 30), at))
        }
        assertFalse(lossy.switched)
        assertFalse(mild.switched)
    }

    @Test
    fun shortOrSeparatedBadSpellsKeep1080p() {
        val fallback = DecoderFallback()
        // Tek 5 sn'lik kötü pencere yetmez.
        assertEquals(null, fallback.report(DecoderFallback.VideoStats(5000, 150, 50, 0, 60), 5_000))
        // Arada sağlıklı (yazılmamış) süre: pencere baştan başlar.
        assertEquals(null, fallback.report(DecoderFallback.VideoStats(5000, 150, 50, 0, 60), 30_000))
        // Yeni oturum: önceki oturumun sayıları sayılmaz.
        fallback.connected(32_000)
        assertEquals(null, fallback.report(DecoderFallback.VideoStats(5000, 150, 50, 0, 60), 35_000))
        assertFalse(fallback.switched)
        // Neredeyse hiç kare yok: görüntü bekçisinin işi.
        val starved = DecoderFallback()
        for (at in 5_000L..60_000L step 5_000L) {
            assertEquals(null, starved.report(DecoderFallback.VideoStats(5000, 20, 5, 0, 15), at))
        }
    }

    @Test
    fun decoderFallbackLowersQualityOnlyOnce() {
        val quality = QualityFallback()
        assertTrue(quality.lower())
        assertTrue(quality.lowered)
        assertFalse(quality.lower())
        assertFalse(quality.dropped(0))
    }

    /**
     * CS-NYQ2CP (#1803, Galaxy S7 Edge, ekran yazısı bulucu açık): 21:11:25.667'den (0 ms) beri 1080p satırları; sonunda
     * 10 sn'lik sıkışma var. Sıra: satırın alındığı an, süre, kare, ulaşan, ret, eksik referans. Mac/iPhone ve Windows
     * testlerinde aynı sayılar.
     */
    private val nyq1080 = listOf(
        longArrayOf(0, 5006, 150, 129, 7, 14), longArrayOf(5_007, 5007, 149, 137, 4, 8),
        longArrayOf(10_009, 5002, 149, 146, 1, 2), longArrayOf(15_014, 5005, 148, 140, 3, 5),
        longArrayOf(20_021, 5007, 149, 139, 4, 6), longArrayOf(25_026, 5005, 149, 146, 1, 2),
        longArrayOf(30_033, 5007, 149, 135, 5, 9), longArrayOf(35_034, 5001, 147, 146, 0, 1),
        longArrayOf(50_049, 5005, 150, 139, 4, 7), longArrayOf(55_054, 5005, 149, 74, 34, 41),
        longArrayOf(60_060, 5006, 150, 73, 33, 44),
    )
    /** CS-NYQ2CP'nin iki sıkışma satırı (ulaşan kare %49). */
    private val nyqStrain = listOf(longArrayOf(5005, 149, 74, 34, 41), longArrayOf(5006, 150, 73, 33, 44))
    /** Aynı cihazın 720p satırları: 21:12:46-21:13:16 ve 21:13:06-21:13:36. */
    private val nyq720Similar = listOf(
        longArrayOf(5038, 145, 87, 27, 31), longArrayOf(5007, 139, 64, 33, 42), longArrayOf(5006, 139, 71, 35, 33),
        longArrayOf(5003, 142, 77, 31, 34), longArrayOf(5004, 137, 55, 43, 39), longArrayOf(5006, 136, 50, 44, 42),
    )
    private val nyq720Worse = listOf(
        longArrayOf(5004, 137, 55, 43, 39), longArrayOf(5006, 136, 50, 44, 42), longArrayOf(5038, 135, 41, 50, 44),
        longArrayOf(5005, 134, 48, 40, 46), longArrayOf(5038, 138, 48, 43, 47), longArrayOf(5006, 137, 56, 43, 38),
    )

    /** Sıkışma 30 sn sürmüş (CS-NYQ2CP'nin satırları), 720p'ye geçilmiş ve 720p oturumu [connectedAt]'te bağlanmış. */
    private fun switchedTo720p(connectedAt: Long): DecoderFallback {
        val fallback = DecoderFallback()
        fallback.connected(0)
        val verdicts = fallback.play(20_000, nyqStrain + nyqStrain + nyqStrain)
        assertEquals(DecoderFallback.Verdict(201, 897), verdicts.last())
        fallback.connected(connectedAt)
        assertFalse(fallback.strained(connectedAt))
        return fallback
    }

    /** CS-NYQ2CP'de geçişi başlatan 10 sn'lik sıkışma tek başına yetmez; bulucu yine seyrekleşir. */
    @Test
    fun mostlyHealthyStreamKeeps1080p() {
        val fallback = DecoderFallback()
        fallback.connected(-200_000)
        for (row in nyq1080) {
            assertEquals(null, fallback.report(
                DecoderFallback.VideoStats(row[1], row[2].toInt(), row[3].toInt(), 0, row[4].toInt(), row[5].toInt()), row[0]))
        }
        assertTrue(fallback.strained(60_060))
        assertTrue(fallback.strained(60_060 + DecoderFallback.STRAIN_HOLD_MS))
        assertFalse(fallback.strained(60_061 + DecoderFallback.STRAIN_HOLD_MS))
        assertFalse(fallback.switched)
    }

    /** 720p, zorlanan 1080p'den belirgin kötüyse (#1803) dönüş kesintisine değer; yalnız bir kez dönülür. */
    @Test
    fun clearlyWorse720pReturnsTo1080pOnce() {
        val fallback = switchedTo720p(60_000)
        fallback.play(60_000, nyq720Worse.dropLast(1), canSwitch = false)
        // Deneme süresi dolmadan karar yok.
        assertEquals(null, fallback.judge(60_000 + DecoderFallback.PROBATION_MS - 1))
        fallback.play(85_091, nyq720Worse.takeLast(1), canSwitch = false)
        val judgement = fallback.judge(91_000)!!
        assertFalse(judgement.keep)
        assertEquals(
            "PS5: 720p çözücüyü rahatlatmadı (ulaşan kare %49 → %38), 1080p'ye dönülüyor; bu çeviride yeniden denenmeyecek",
            DecoderFallback.line(judgement))
        // Bir kez: yeniden kurulan 1080p oturumunda ne yeni değerlendirme ne yeni geçiş; çözücü zorlanıyorsa bulucu seyrekleşir.
        assertEquals(null, fallback.judge(200_000))
        fallback.connected(100_000)
        assertTrue(fallback.play(100_000, steadyRefusal).all { it == null })
        assertTrue(fallback.strained(130_057))
        assertEquals(null, fallback.judge(300_000))
    }

    /** 720p ile 1080p arasında belirgin fark yoksa ikinci bir kesinti yapılmaz (CS-8NTKPU'da %93 → %91 için dönülmüştü). */
    @Test
    fun similar720pIsKeptWithoutASecondInterruption() {
        val fallback = switchedTo720p(60_000)
        fallback.play(60_000, nyq720Similar, canSwitch = false)
        val judgement = fallback.judge(91_000)!!
        assertTrue(judgement.keep)
        assertEquals(
            "PS5: 720p belirgin fark yapmadı (ulaşan kare %49 → %50), yeni kesinti olmasın diye 720p'de kalınıyor",
            DecoderFallback.line(judgement))
        assertTrue(DecoderFallback.Judgement(0.93, 0.91).keep)
        assertNull(fallback.judge(200_000))
    }

    @Test
    fun switchTo720pThatHelpsIsKept() {
        val fallback = switchedTo720p(60_000)
        // 720p'de satır yok (akış sağlıklı).
        val judgement = fallback.judge(60_000 + DecoderFallback.PROBATION_MS)!!
        assertTrue(judgement.keep)
        assertEquals("PS5: 720p çözücüyü rahatlattı (ulaşan kare %49 → %100), 720p'de kalınıyor", DecoderFallback.line(judgement))
    }

    @Test
    fun qualityRaisedAfterFailed720pGoesBackTo1080p() {
        val quality = QualityFallback()
        assertTrue(quality.lower())
        quality.raise()
        assertFalse(quality.lowered)
    }

    @Test
    fun videoStatsSummaryGoesToTheLogEveryMinute() {
        val summary = VideoStatsSummary()
        assertEquals(null, summary.due(0, 100, 1080))
        nyq1080.takeLast(2).forEach {
            summary.add(DecoderFallback.VideoStats(it[1], it[2].toInt(), it[3].toInt(), 0, it[4].toInt(), it[5].toInt()))
        }
        assertEquals(null, summary.due(VideoStatsSummary.PERIOD_MS - 1, 1_000, 1080))
        assertEquals(
            "PS5 görüntü (60 sn, 1080p): çözülen 1700 kare (28/sn); sorunlu 10 sn: 299 kare, ulaşan 147, çözücü reddi 67, " +
                "eksik referans 85, FEC hatası 0",
            summary.due(VideoStatsSummary.PERIOD_MS, 1_800, 1080))
        assertEquals(
            "PS5 görüntü (60 sn, 720p): çözülen 1800 kare (30/sn); sorunlu süre yok",
            summary.due(2 * VideoStatsSummary.PERIOD_MS, 3_600, 720))
    }

    @Test
    fun onlyNetworkLikeDropsCount() {
        assertTrue(QualityFallback.countsAsDrop(DisconnectKind.NETWORK))
        assertTrue(QualityFallback.countsAsDrop(DisconnectKind.OTHER))
        for (kind in listOf(DisconnectKind.IN_USE, DisconnectKind.REJECTED, DisconnectKind.REGISTRATION_INVALID, DisconnectKind.STOPPED))
            assertFalse(QualityFallback.countsAsDrop(kind))
    }

    /** 0x80108b26: PS5 bu cihazın eşlemesini bulamadı (yeniden eşlenmeli); 0x80108b12: PS5'te Uzaktan Oynatma kapalı (GitHub #9). */
    @Test
    fun knownApplicationReasonsAreClassified() {
        assertEquals(DisconnectKind.REGISTRATION_INVALID,
            DisconnectKind.sessionRequestHint("Reported Application Reason: 0x80108b26 (unknown)")?.kind)
        assertEquals(SessionState.Disconnected(DisconnectKind.REJECTED, DisconnectKind.REMOTE_PLAY_DISABLED),
            DisconnectKind.sessionRequestHint("Reported Application Reason: 0x80108b12 (unknown)"))
    }

    /**
     * GitHub #1752 (CS-A246EU): PS5 UDP kapısını kapatınca Takion'un okuma iş parçacığı biter; yama oturumu hemen ağ
     * kopmasıyla kapatır ve nedeni yazar. Ağ kopması sayılır, günlüğe tek Türkçe satır yazılır (Mac/iPhone, Windows ile aynı).
     */
    @Test
    fun takionClosedIsANetworkDropWithItsOwnLogLine() {
        val kind = DisconnectKind.fromNative(NativeBridge.QUIT_NETWORK)
        assertEquals(DisconnectKind.NETWORK, kind)
        assertTrue(QualityFallback.countsAsDrop(kind))
        assertEquals("PS5 akışı kapattı (Connection refused), hemen yeniden bağlanılıyor",
            DisconnectKind.takionClosedLine(kind, "Takion closed: Connection refused"))
        assertEquals("PS5 akışı kapattı (Connection refused), hemen yeniden bağlanılıyor",
            DisconnectKind.takionClosedLine(kind, "Takion closed: 10054"))
        assertEquals("PS5 akışı kesildi (Network is unreachable), hemen yeniden bağlanılıyor",
            DisconnectKind.takionClosedLine(kind, "Takion closed: Network is unreachable"))
        assertNull(DisconnectKind.takionClosedLine(kind, null))
        assertNull(DisconnectKind.takionClosedLine(kind, "Takion closed: "))
        assertNull(DisconnectKind.takionClosedLine(DisconnectKind.CONSOLE_CLOSED, "Takion closed: Connection refused"))
    }

    /**
     * X, 21 Kas: oyun sırasında PS5'te ana hesaba geçince PS5 akışı kendisi kapatıyor. Ağ kopması değildir: ayrı neden,
     * 720p'ye düşürme sayılmaz, PS5 aramaya yanıt vermese de "bulunamadı"ya çevrilmez.
     */
    @Test
    fun consoleClosedStreamIsNotANetworkDrop() {
        assertEquals(DisconnectKind.CONSOLE_CLOSED, DisconnectKind.fromNative(NativeBridge.QUIT_CONSOLE_CLOSED))
        assertFalse(QualityFallback.countsAsDrop(DisconnectKind.CONSOLE_CLOSED))
        val closed = SessionState.Disconnected(DisconnectKind.CONSOLE_CLOSED, "Client disconnected")
        assertEquals(closed, ConsoleSearchState().classify(closed, "192.168.1.70"))
    }

    /** GitHub #519: PS5'teki Uzaktan Oynatma çöktüyse İngilizce libchiaki metni (OTHER) değil, ayrı bir neden. */
    @Test
    fun consoleRemotePlayCrashIsItsOwnKind() {
        assertEquals(DisconnectKind.CONSOLE_RP_CRASHED, DisconnectKind.fromNative(NativeBridge.QUIT_RP_CRASHED))
        assertEquals(DisconnectKind.STOPPED, DisconnectKind.fromNative(NativeBridge.QUIT_STOPPED))
        assertEquals(DisconnectKind.IN_USE, DisconnectKind.fromNative(NativeBridge.QUIT_IN_USE))
        assertEquals(DisconnectKind.REFUSED, DisconnectKind.fromNative(NativeBridge.QUIT_REFUSED))
        assertEquals(DisconnectKind.NETWORK, DisconnectKind.fromNative(NativeBridge.QUIT_NETWORK))
        assertEquals(DisconnectKind.OTHER, DisconnectKind.fromNative(NativeBridge.QUIT_OTHER))
        // TCP reddi eşleme sorunu değildir; yalnız PSN eşlemesinin reddi yeniden eşleme ister.
        assertEquals(DisconnectKind.REGISTRATION_INVALID, DisconnectKind.fromNative(NativeBridge.QUIT_PSN_REGIST_FAILED))
        // 720p'ye düşürme nedeni değildir.
        assertFalse(QualityFallback.countsAsDrop(DisconnectKind.CONSOLE_RP_CRASHED))
    }

    /** GitHub #519: PS5 çöktü dedikçe sonsuza kadar yeniden bağlanmak yerine iki denemeden sonra durulur. */
    @Test
    fun consoleRemotePlayCrashStopsAfterTwoRetries() {
        val limit = CrashRetryLimit()
        assertEquals(2, CrashRetryLimit.MAX_RETRIES)
        assertTrue(limit.crashed())
        assertTrue(limit.crashed())
        assertFalse(limit.crashed())
        assertFalse(limit.crashed())
        assertEquals(4, limit.crashes)
        // Çeviri yeniden başlatılınca, ağ değişince ya da bağlanınca sayaç baştan.
        limit.reset()
        assertEquals(0, limit.crashes)
        assertTrue(limit.crashed())
    }

    /** GitHub #353: PS5 akışı kendisi kapattı (ikinci hesap PS5'te seçildi) → en çok bir yeniden deneme, sonra dur. */
    @Test
    fun consoleClosedRetriesOnceThenStops() {
        val limit = ReconnectLimit()
        assertEquals(1, ReconnectLimit.MAX_CONSOLE_CLOSED_RETRIES)
        val closed = DisconnectKind.fromNative(NativeBridge.QUIT_CONSOLE_CLOSED)
        limit.connected(1_000)
        assertNull(limit.ended(closed, 21_000))          // 1. kapatma: bir kez yeniden dene
        limit.connected(41_000)                           // yeniden bağlandı, kısa sürdü
        assertEquals(DisconnectKind.CONSOLE_CLOSED_REPEATEDLY, limit.ended(DisconnectKind.CONSOLE_CLOSED, 61_000))
    }

    /**
     * Ağ kopmasında beş hızlı denemeden sonra durulmaz (GitHub #1590, #1592: PS5 Wi-Fi'dan düşünce 3-10 dk sonra dönüyor);
     * ilk ağ hatasından [ReconnectLimit.NETWORK_GIVE_UP_AFTER_MS] geçene kadar denenir, sonra "Yeniden bağlan".
     */
    @Test
    fun networkDropsKeepRetryingUntilGiveUpTime() {
        val limit = ReconnectLimit()
        val giveUp = ReconnectLimit.NETWORK_GIVE_UP_AFTER_MS
        assertEquals(5, ReconnectLimit.MAX_NETWORK_RETRIES)
        assertTrue(giveUp >= 10 * 60_000L)
        for (kind in listOf(DisconnectKind.NETWORK, DisconnectKind.NOT_FOUND, DisconnectKind.REFUSED, DisconnectKind.OTHER,
                DisconnectKind.fromNative(NativeBridge.QUIT_NETWORK))) assertNull(limit.ended(kind, 0))
        assertFalse(limit.isWaiting)
        // Altıncı hata: eskiden durulurdu; şimdi uzun bekleme başlar.
        assertNull(limit.ended(DisconnectKind.NOT_FOUND, 60_000))
        assertTrue(limit.isWaiting)
        var at = 90_000L
        while (at < giveUp) {
            assertNull(limit.ended(DisconnectKind.NOT_FOUND, at))
            at += 30_000
        }
        assertEquals(DisconnectKind.RECONNECT_GAVE_UP, limit.ended(DisconnectKind.NETWORK, giveUp))
    }

    /** Uzun beklemede ana ekran "PS5'e ulaşılamıyor" (UNREACHABLE) der, bekleme en çok 30 sn'dir. */
    @Test
    fun waitingStepShowsUnreachableAndCapsDelay() {
        val limit = ReconnectLimit()
        val policy = ReconnectPolicy()
        val steps = (0 until 12).map { i ->
            limit.next(SessionState.Disconnected(DisconnectKind.NOT_FOUND, "192.168.1.188"), true, policy.nextDelaySeconds(), i * 30_000L)
                as ReconnectLimit.Step.Retry
        }
        assertEquals(listOf(2, 4, 8, 16, 30, 30, 30, 30, 30, 30, 30, 30), steps.map { it.delay })
        assertEquals(steps.indices.map { it >= ReconnectLimit.MAX_NETWORK_RETRIES }, steps.map { it.waiting })
        assertEquals(SessionState.Disconnected(DisconnectKind.NOT_FOUND, "192.168.1.188"), steps[0].shown)
        assertEquals(DisconnectKind.UNREACHABLE, steps[5].shown.kind)
        assertEquals(DisconnectKind.UNREACHABLE, steps[11].shown.kind)
    }

    /** IN_USE ağ hatası değildir: sayılmaz, "PS5'e ulaşılamıyor" denmez, bekleme 30 sn ile sınırlanmaz (eski davranış). */
    @Test
    fun inUseIsNotTreatedAsNetwork() {
        val limit = ReconnectLimit()
        repeat(6) { limit.next(SessionState.Disconnected(DisconnectKind.NETWORK), true, 2, 0) }
        assertTrue(limit.isWaiting)
        assertEquals(ReconnectLimit.Step.Retry(60, SessionState.Disconnected(DisconnectKind.IN_USE), false),
            limit.next(SessionState.Disconnected(DisconnectKind.IN_USE), true, 60, 0))
        assertEquals(ReconnectLimit.Step.Retry(8, SessionState.Disconnected(DisconnectKind.CONSOLE_CLOSED), false),
            limit.next(SessionState.Disconnected(DisconnectKind.CONSOLE_CLOSED), true, 8, 0))
        assertEquals(ReconnectLimit.Step.Stop(DisconnectKind.CONSOLE_CLOSED_REPEATEDLY),
            limit.next(SessionState.Disconnected(DisconnectKind.CONSOLE_CLOSED), true, 8, 0))
        assertEquals(6, limit.networkFailures)
        assertFalse(ReconnectLimit.isNetwork(DisconnectKind.IN_USE))
        assertFalse(ReconnectLimit.isNetwork(DisconnectKind.REGISTRATION_INVALID))
        assertTrue(ReconnectLimit.isNetwork(DisconnectKind.NOT_FOUND))
    }

    /** Kullanıcı durdurunca (ya da yeni oturum açılınca) deneme kurulmaz ve hiçbir şey sayılmaz. */
    @Test
    fun stoppedCancelsRetries() {
        val limit = ReconnectLimit()
        repeat(7) { limit.next(SessionState.Disconnected(DisconnectKind.NOT_FOUND, "x"), true, 30, 0) }
        assertEquals(ReconnectLimit.Step.Cancelled, limit.next(SessionState.Disconnected(DisconnectKind.NOT_FOUND, "x"), false, 30, 0))
        assertEquals(7, limit.networkFailures)
        limit.reset()
        assertFalse(limit.isWaiting)
        assertEquals(0, limit.waitedSeconds(0))
    }

    /** PS5 geri gelince satır yazılır ve bekleme süresi baştan sayılır; bağlan-kop döngüsü sınırsız sürmez. */
    @Test
    fun cameBackRestartsWindowButUnstableSessionsStop() {
        val limit = ReconnectLimit()
        assertNull(limit.cameBackLine(0))
        for (i in 0 until 8) assertNull(limit.ended(DisconnectKind.NOT_FOUND, i * 30_000L))
        assertEquals("PS5 geri geldi, oturum yeniden kuruldu (8 denemeden sonra, 240 sn)", limit.cameBackLine(240_000))
        // PS5 14. dakikada döndü, oturum kısa sürdü: hemen durulmaz (bekleme yeniden sayılır).
        var at = 14 * 60_000L
        repeat(ReconnectLimit.MAX_UNSTABLE_SESSIONS) {
            limit.connected(at)
            at += 30_000
            assertNull(limit.ended(DisconnectKind.NETWORK, at))
        }
        limit.connected(at)
        assertEquals(DisconnectKind.RECONNECT_GAVE_UP, limit.ended(DisconnectKind.NETWORK, at + 30_000))
    }

    @Test
    fun waitingLineFormat() {
        assertEquals("PS5 oturumu: PS5'e ulaşılamıyor (kopma nedeni notFound), yeniden deneme 7, bekleme 30 sn; 95 sn'dir deneniyor, en çok 15 dk",
            ReconnectLimit.waitingLine("notFound", 7, 30, 95))
    }

    /** PS5 kapalıyken açılması, başka cihazda kullanılırken bırakılması beklenir: bunlar sayılmaz. */
    @Test
    fun waitingReasonsAreNotCounted() {
        val limit = ReconnectLimit()
        repeat(20) {
            assertNull(limit.ended(DisconnectKind.CONSOLE_ASLEEP, 0))
            assertNull(limit.ended(DisconnectKind.IN_USE, 0))
        }
        assertEquals(0, limit.networkFailures)
        assertEquals(0, limit.consoleClosed)
    }

    /** Uzun (kararlı) oturumdan sonraki kapatma yeni sayılır; saatler sonra yine hesap değişirse bir deneme var. */
    @Test
    fun stableSessionResetsLimitCounters() {
        val limit = ReconnectLimit()
        assertNull(limit.ended(DisconnectKind.CONSOLE_CLOSED, 0))
        repeat(5) { assertNull(limit.ended(DisconnectKind.NETWORK, 0)) }
        limit.connected(0)
        assertNull(limit.ended(DisconnectKind.CONSOLE_CLOSED, ReconnectPolicy.STABLE_AFTER_MS))
        assertEquals(0, limit.networkFailures)
        assertEquals(1, limit.consoleClosed)
        // Çeviri yeniden başlayınca, ağ değişince ya da "Yeniden bağlan"a basınca sayaçlar baştan.
        assertEquals(DisconnectKind.CONSOLE_CLOSED_REPEATEDLY, limit.ended(DisconnectKind.CONSOLE_CLOSED, 0))
        limit.reset()
        assertNull(limit.ended(DisconnectKind.CONSOLE_CLOSED, 0))
    }

    /** CouchSubs kendi PS5 oturumunu kapatınca günlükte nedeniyle görünür (Windows ve Mac/iPhone ile aynı metin). */
    @Test
    fun closingLineNamesOurOwnConnectionAndTheReason() {
        assertEquals(
            "PS5 oturumu: CouchSubs kendi PS5 bağlantısını kapatıyor (çeviri durdu)",
            StreamSession.closingLine("çeviri durdu"),
        )
    }
}
