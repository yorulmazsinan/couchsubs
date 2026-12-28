// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.ui

import com.couchsubs.mobile.R
import com.couchsubs.mobile.service.LiveStatus
import com.couchsubs.mobile.settings.EngineChoice
import com.couchsubs.mobile.translation.FreeModelState
import com.couchsubs.mobile.translation.ModelDownloadProblem
import com.couchsubs.mobile.translation.OnlineKeyState
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/**
 * Çevrimiçi motor (DeepL, yapay zekâ) çeviremeyince ana ekranda gerçek nedeni söylenir (GitHub #1322): anahtar, kota, ağ
 * ayrı metinler; Mac/iPhone OnlineIssueText ve Windows Contracts.Describe ile aynı eşleme.
 */
class OnlineIssueTextTest {
    @Test fun eachFailureHasItsOwnReason() {
        assertEquals(R.string.online_issue_invalid, onlineIssueReason(OnlineKeyState.INVALID, "DeepL"))
        assertEquals(R.string.online_issue_quota, onlineIssueReason(OnlineKeyState.QUOTA_EXCEEDED, "DeepL"))
        assertEquals(R.string.online_issue_model, onlineIssueReason(OnlineKeyState.MODEL_REJECTED, "DeepL"))
        assertEquals(R.string.online_issue_unreachable, onlineIssueReason(OnlineKeyState.UNREACHABLE, "DeepL"))
        assertEquals(R.string.online_issue_busy, onlineIssueReason(OnlineKeyState.BUSY, "DeepL"))
        assertNull(onlineIssueReason(OnlineKeyState.VALID, "DeepL"))
    }

    /** Gemini kotasında bakiye değil sınır ve yenilenme saati yazılır (Mac, iPhone, Windows ile aynı). */
    @Test fun geminiQuotaTellsWhenTheLimitRenews() {
        assertEquals(R.string.online_issue_quota_gemini, onlineIssueReason(OnlineKeyState.QUOTA_EXCEEDED, "Gemini"))
        assertEquals(R.string.online_issue_quota, onlineIssueReason(OnlineKeyState.QUOTA_EXCEEDED, "OpenAI"))
        val zone = java.util.TimeZone.getDefault()
        try {
            java.util.TimeZone.setDefault(java.util.TimeZone.getTimeZone("Europe/Istanbul"))
            assertEquals("11:00", geminiRenewalClock(java.time.Instant.parse("2026-12-26T03:55:00Z").toEpochMilli()))
            assertEquals("10:00", geminiRenewalClock(java.time.Instant.parse("2026-07-01T20:00:00Z").toEpochMilli()))
        } finally {
            java.util.TimeZone.setDefault(zone)
        }
    }

    /** Kota hatası alan anahtar kaydedilir ama altında hizmete göre not çıkar (X @rithimfall; Mac, iPhone, Windows ile aynı). */
    @Test fun savedKeyGetsANoteForQuotaModelAndBusy() {
        assertEquals(R.string.settings_key_note_quota_gemini, keySavedNote(OnlineKeyState.QUOTA_EXCEEDED, EngineChoice.GEMINI))
        assertEquals(R.string.settings_key_note_quota, keySavedNote(OnlineKeyState.QUOTA_EXCEEDED, EngineChoice.DEEPSEEK))
        assertEquals(R.string.settings_key_note_quota, keySavedNote(OnlineKeyState.QUOTA_EXCEEDED, EngineChoice.OPENAI))
        assertEquals(R.string.settings_key_note_model, keySavedNote(OnlineKeyState.MODEL_REJECTED, EngineChoice.CLAUDE))
        assertEquals(R.string.settings_key_note_busy, keySavedNote(OnlineKeyState.BUSY, EngineChoice.GEMINI))
        assertNull(keySavedNote(OnlineKeyState.VALID, EngineChoice.GEMINI))
        assertNull(keySavedNote(OnlineKeyState.QUOTA_EXCEEDED, EngineChoice.DEEPL))
        assertNull(keySavedNote(OnlineKeyState.QUOTA_EXCEEDED, EngineChoice.LOCAL))
    }

    /** Yedeğin modeli inmemişse "ücretsiz çeviri kullanılıyor" denmez: satırlar çevrilmiyor (#1977). */
    @Test fun missingFreeModelIsNotCalledInUse() {
        assertEquals(R.string.online_issue_meanwhile, onlineIssueMeanwhile(FreeModelState()))
        assertEquals(R.string.free_model_missing, onlineIssueMeanwhile(FreeModelState(needed = true)))
    }

    /** Her indirme hatasının kendi nedeni yazılır. */
    @Test fun eachDownloadProblemHasItsOwnReason() {
        assertEquals(ModelDownloadProblem.entries.size, ModelDownloadProblem.entries.map { freeModelReason(it) }.toSet().size)
    }

    @Test fun newSessionStartsWithoutAnIssue() {
        assertNull(LiveStatus(running = true).onlineIssue)
    }
}
