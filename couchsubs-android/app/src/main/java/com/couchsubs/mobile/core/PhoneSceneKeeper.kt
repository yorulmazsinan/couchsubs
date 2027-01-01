// SPDX-License-Identifier: AGPL-3.0-only

package com.couchsubs.mobile.core

/**
 * Altyazı hattının kendi telefon takibinde sahneyle tutma ([PhoneScene]; izleyiciyle aynı eşikler ve süreler). Hat telefonu
 * üç aramada bulamayınca bırakıyordu: izleyici sahne aynı diye telefonu açık tutarken telefonun satırları altyazıya
 * sızabiliyordu (#1862). Yanlış ölçülen telefon ([GamePhoneGeometry.within]) da burada ayıklanır. Mac/iPhone
 * (PhoneScene.swift) ve Windows (PhoneSceneKeeper.cs) aynı.
 */
class PhoneSceneKeeper {
    /** [holds]: telefon bulunamadı, sahnesiyle tutuluyor; [misread]: bulunan yer tutulan telefonun yanlış ölçüsü, tutulan yer geçerli. */
    class Result(val holds: Boolean, val misread: Boolean)

    private var recorded: DoubleArray? = null
    private var recordedAt = 0L
    private var seenAt = 0L
    private var sightings = 0

    /**
     * Bu aramanın sonucu: [found] bulunan telefon (yoksa null), [shown] süzgecin tuttuğu telefon; [measure] karede verilen
     * yerin sahnesi.
     */
    fun observe(found: GamePhoneGeometry.Pose?, shown: GamePhoneGeometry.Pose?, now: Long,
                measure: (GamePhoneGeometry.Pose) -> DoubleArray?): Result {
        if (shown == null) {
            reset()
            if (found != null) record(found, now, measure)
            return NONE
        }
        val steady = sightings >= GamePhoneTracker.STEADY_SIGHTINGS
        if (found != null) {
            if (steady && GamePhoneGeometry.within(found, shown) && likeness(shown, measure) != PhoneScene.Likeness.DIFFERENT) {
                seenAt = now
                return Result(holds = false, misread = true)
            }
            if (GamePhoneGeometry.within(shown, found)) recorded = null
            record(found, now, measure)
            return NONE
        }
        if (!steady || now < seenAt) return NONE
        val grace = when (likeness(shown, measure)) {
            PhoneScene.Likeness.DIFFERENT -> return NONE
            PhoneScene.Likeness.SAME -> GamePhoneTracker.STEADY_GRACE_MS
            PhoneScene.Likeness.CERTAIN -> GamePhoneTracker.CERTAIN_GRACE_MS
        }
        return Result(holds = now - seenAt < grace, misread = false)
    }

    private fun likeness(pose: GamePhoneGeometry.Pose, measure: (GamePhoneGeometry.Pose) -> DoubleArray?): PhoneScene.Likeness {
        val kept = recorded ?: return PhoneScene.Likeness.DIFFERENT
        return measure(pose)?.let { PhoneScene.likeness(kept, it) } ?: PhoneScene.Likeness.DIFFERENT
    }

    private fun record(pose: GamePhoneGeometry.Pose, now: Long, measure: (GamePhoneGeometry.Pose) -> DoubleArray?) {
        seenAt = now
        sightings++
        if (recorded != null && now >= recordedAt && now - recordedAt < GamePhoneTracker.PRINT_REFRESH_MS) return
        recorded = measure(pose) ?: return
        recordedAt = now
    }

    fun reset() {
        recorded = null
        recordedAt = 0L
        seenAt = 0L
        sightings = 0
    }

    private companion object {
        val NONE = Result(holds = false, misread = false)
    }
}
