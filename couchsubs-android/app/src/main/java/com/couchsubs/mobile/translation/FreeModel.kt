// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.translation

import android.content.Context
import android.content.SharedPreferences
import android.util.Log
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

/**
 * Ücretsiz çeviri modelinin (ML Kit) durumu. Model her oturumun başında kendiliğinden iner; inemezse ve ücretsiz çeviri
 * gerekiyorsa ([needed]) "İndir" kartı çıkar ve model inene dek kalır. Çevrimiçi motor seçiliyken yedeğe hiç düşmeyen
 * kullanıcıya uyarı çıkmaz. Eskiden inmeme nedeni sıradaki satırın genel hatasıyla siliniyordu: Gemini'nin sınırı dolu, model
 * inmemişken hiçbir satır çevrilmiyor, nedeni ve çaresi yazmıyordu (GitHub #1977). Mac/iPhone: `FallbackDownload`.
 */
internal data class FreeModelState(
    val needed: Boolean = false,
    val downloading: Boolean = false,
    /** Son indirmenin neden olmadığı; denenmediyse ya da sürüyorsa null. */
    val problem: ModelDownloadProblem? = null,
) {
    fun started(): FreeModelState = copy(downloading = true, problem = null)

    /** İndirme bitti; [problem] null ise model hazır. [required]: ücretsiz çeviri seçili motor (yedek değil). */
    fun finished(problem: ModelDownloadProblem?, required: Boolean): FreeModelState =
        if (problem == null) FreeModelState() else FreeModelState(needed = needed || required, problem = problem)

    /** Çeviri durdu, indirme beklenmedi: hata sayılmaz. */
    fun cancelled(): FreeModelState = copy(downloading = false)

    /** Bir satırı ne çevrimiçi motor ne ücretsiz çeviri çevirebildi. */
    fun lineFailed(): FreeModelState = if (downloading || problem != null) copy(needed = true) else this
}

/** Ücretsiz modeli indirir, durumunu arayüze verir; "gerekti" bilgisi uygulama kapanınca da kalır (ayar değildir). */
internal object FreeModel {
    private const val NEEDED = "needed"
    private val mutable = MutableStateFlow(FreeModelState())
    val state: StateFlow<FreeModelState> get() = mutable
    private var prefs: SharedPreferences? = null

    fun init(context: Context) {
        val store = context.getSharedPreferences("free-model", Context.MODE_PRIVATE)
        prefs = store
        if (store.getBoolean(NEEDED, false)) mutable.value = FreeModelState(needed = true)
    }

    /** Model yoksa indirir (bloklar). [required]: ücretsiz çeviri seçili motor, inmezse hemen söylenir. */
    fun prepare(translator: MlKitTranslator, required: Boolean) {
        update { it.started() }
        val problem = try {
            translator.prepare()
            null
        } catch (_: InterruptedException) {
            Thread.currentThread().interrupt()
            return update { it.cancelled() }
        } catch (error: Exception) {
            Log.w("CouchSubs", "ML Kit model", error)
            ModelDownloadRecovery.classify(error).also { TranslationLog.write("ücretsiz çeviri modeli indirilemedi: $it") }
        }
        update { it.finished(problem, required) }
    }

    fun lineFailed() = update { it.lineFailed() }

    @Synchronized private fun update(change: (FreeModelState) -> FreeModelState) {
        val old = mutable.value
        val new = change(old)
        mutable.value = new
        if (new.needed == old.needed) return
        prefs?.edit()?.putBoolean(NEEDED, new.needed)?.apply()
        TranslationLog.write(if (new.needed) "ücretsiz yedek gerekti ama modeli indirilmemiş: İndir kartı gösteriliyor"
            else "ücretsiz çeviri modeli artık eksik değil")
    }
}
