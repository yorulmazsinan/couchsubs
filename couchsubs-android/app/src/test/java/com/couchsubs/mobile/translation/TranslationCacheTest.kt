// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.translation

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File

/** Kalıcı çeviri önbelleği: okunamayan dosya sonrası yeniden deneme ve bellek birleştirme (Windows ve Mac ile aynı). */
class TranslationCacheTest {
    @get:Rule
    val temp = TemporaryFolder()

    private fun cacheFile(): File = TranslationCache.file(temp.root, "deepl", "en", "tr")

    @Test
    fun unreadableFileIsRetriedAfterTheLockIsGone() {
        val file = cacheFile()
        // Aynı yolda geçici klasör varken file.exists() true döner ama readLines() IOException atar.
        file.mkdirs()
        val cache = TranslationCache(file)
        assertNull(cache.get("Run!"))

        file.delete()
        file.writeText("[\"Run!\",\"Koş!\"]\n", Charsets.UTF_8)
        assertEquals("Koş!", cache.get("Run!"))
    }

    @Test
    fun entriesStoredWhileUnreadableSurviveReloadAndPersist() {
        val file = cacheFile()
        file.mkdirs()
        val cache = TranslationCache(file)
        cache.store("Run!", "Yeni")
        cache.store("Jump!", "Zıpla!")

        file.delete()
        file.writeText("[\"Run!\",\"Eski\"]\n[\"Stay!\",\"Kal!\"]\n", Charsets.UTF_8)

        assertEquals("Kal!", cache.get("Stay!"))
        assertEquals("Yeni", cache.get("Run!"))
        assertEquals("Zıpla!", cache.get("Jump!"))

        val reloaded = TranslationCache(file)
        assertEquals("Kal!", reloaded.get("Stay!"))
        assertEquals("Yeni", reloaded.get("Run!"))
        assertEquals("Zıpla!", reloaded.get("Jump!"))
    }
}
