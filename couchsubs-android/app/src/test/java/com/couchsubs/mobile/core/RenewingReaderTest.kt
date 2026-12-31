// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CancellationException

/** #1999: art arda hata veren tanıyıcı yenilenir; tek tük hata ve iptal sayılmaz. */
class RenewingReaderTest {
    private class Recognizer(val works: () -> Boolean) : java.io.Closeable {
        var closed = false
        fun read(): String = if (works()) "Hello" else throw IllegalStateException("model yok")
        override fun close() { closed = true }
    }

    private var now = 1_000L
    private val made = mutableListOf<Recognizer>()
    private val renewals = mutableListOf<Int>()

    /** [works]: kaçıncı tanıyıcı (1'den) okuyabiliyor. */
    private fun reader(works: (Int) -> Boolean) = RenewingReader(
        create = { val number = made.size + 1; Recognizer { works(number) }.also { made += it } },
        clock = { now }, onRenewed = { errors, _ -> renewals += errors })

    private fun RenewingReader<Recognizer>.tryRead() = runCatching { read { it.read() } }

    @Test fun repeatedErrorsRenewTheRecognizerAndReadingContinues() {
        val reader = reader { it > 1 }
        repeat(3) { assertTrue(reader.tryRead().isFailure) }
        assertEquals(2, made.size)
        assertTrue(made[0].closed)
        assertEquals(listOf(3), renewals)
        repeat(5) { assertEquals("Hello", reader.tryRead().getOrNull()) }
        assertEquals(2, made.size)
        assertFalse(made[1].closed)
    }

    @Test fun scatteredErrorsAndCancelledReadsKeepTheRecognizer() {
        var works = true
        val reader = reader { works }
        repeat(5) {
            works = false
            repeat(2) { assertTrue(reader.tryRead().isFailure) }
            works = true
            assertEquals("Hello", reader.tryRead().getOrNull())
        }
        repeat(5) {
            runCatching { reader.read<String> { throw InterruptedException() } }
            runCatching { reader.read<String> { throw CancellationException() } }
        }
        assertEquals(1, made.size)
    }

    @Test fun recognizerThatKeepsFailingIsRenewedAtMostEveryHalfMinute() {
        val reader = reader { false }
        repeat(50) { reader.tryRead() }
        assertEquals(2, made.size)
        now += RenewingReader.RETRY_MS - 1
        repeat(50) { reader.tryRead() }
        assertEquals(2, made.size)
        now += 1
        repeat(50) { reader.tryRead() }
        assertEquals(3, made.size)
        assertEquals(made.size - 1, made.count { it.closed })
    }

    @Test fun closedReaderIsNotRenewed() {
        val reader = reader { false }
        reader.close()
        repeat(10) { reader.tryRead() }
        assertEquals(1, made.size)
        assertTrue(made[0].closed)
    }
}
