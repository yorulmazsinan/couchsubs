// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import java.util.concurrent.CancellationException

/**
 * Art arda hata veren yazı tanıyıcıyı bırakıp yenisini kuran sarmalayıcı (#1999). Mac'te okuma takılmıyor, her karede hemen
 * hata veriyordu; hata takılma sayılmadığından altyazı oturum sonuna dek kesiliyordu. Burada da yalnız takılan (süresinde
 * bitmeyen) altyazı okuması tanıyıcıyı yeniletiyordu, hata veren tanıyıcı oturum boyunca kalıyordu.
 *
 * Tek tük hata sayılmaz: [ERROR_LIMIT] okuma art arda hata vermeli. Yeni tanıyıcı da hata verirse [RETRY_MS] geçmeden
 * yeniden kurulmaz. İptal edilen okuma hata değildir. Mac/iPhone: ReadQueue (`errorLimit`, `primaryRetryMs`); Windows:
 * RenewingReader.
 */
class RenewingReader<R : java.io.Closeable>(
    private val create: () -> R,
    private val clock: () -> Long = monotonicClock,
    private val onRenewed: (errors: Int, error: Exception) -> Unit = { _, _ -> },
) : AutoCloseable {
    companion object {
        const val ERROR_LIMIT = 3
        const val RETRY_MS = 30_000L
    }

    private var current = create()
    private var errors = 0
    private var renewedAt: Long? = null
    private var closed = false

    /** [body]'yi geçerli tanıyıcıyla çalıştırır; hatası çağırana olduğu gibi gider. */
    fun <T> read(body: (R) -> T): T {
        val used = synchronized(this) { current }
        val result = try {
            body(used)
        } catch (error: Exception) {
            if (error !is InterruptedException && error !is CancellationException) failed(used, error)
            throw error
        }
        synchronized(this) { if (used === current) errors = 0 }
        return result
    }

    private fun failed(used: R, error: Exception) {
        val count = synchronized(this) {
            if (closed || used !== current) return
            errors++
            val now = clock()
            if (errors < ERROR_LIMIT || renewedAt?.let { now - it < RETRY_MS } == true) return
            current = create()
            renewedAt = now
            errors.also { errors = 0 }
        }
        runCatching { used.close() }
        onRenewed(count, error)
    }

    override fun close() {
        val last = synchronized(this) {
            closed = true
            current
        }
        last.close()
    }
}
