// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// Altyazı hattının kendi telefon takibinde sahneyle tutma (<see cref="PhoneScene"/>; izleyiciyle aynı eşikler ve süreler).
/// Hat telefonu üç aramada bulamayınca bırakıyordu: izleyici sahne aynı diye telefonu açık tutarken telefonun satırları
/// altyazıya sızabiliyordu (#1862). Yanlış ölçülen telefon (<see cref="GamePhoneGeometry.Within"/>) da burada ayıklanır.
/// Mac/iPhone (PhoneScene.swift) ve Android (PhoneSceneKeeper.kt) aynı.
/// </summary>
internal sealed class PhoneSceneKeeper
{
    private double[]? recorded;
    private long recordedAt, seenAt;
    private int sightings;

    /// <summary>
    /// Bu aramanın sonucu: <paramref name="found"/> bulunan telefon (yoksa null), <paramref name="shown"/> süzgecin tuttuğu
    /// telefon; <paramref name="measure"/> karede verilen yerin sahnesi. Holds: telefon bulunamadı, sahnesiyle tutuluyor;
    /// Misread: bulunan yer tutulan telefonun yanlış ölçüsü, tutulan yer geçerli.
    /// </summary>
    internal (bool Holds, bool Misread) Observe(GamePhoneGeometry.Pose? found, GamePhoneGeometry.Pose? shown, long now,
                                                Func<GamePhoneGeometry.Pose, double[]?> measure)
    {
        if (shown is not { } last)
        {
            Reset();
            if (found is { } first) Record(first, now, measure);
            return (false, false);
        }
        var steady = sightings >= GamePhoneTracker.SteadySightings;
        if (found is { } seen)
        {
            if (steady && GamePhoneGeometry.Within(seen, last) && Likeness(last, measure) != PhoneScene.Likeness.Different)
            {
                seenAt = now;
                return (false, true);
            }
            if (GamePhoneGeometry.Within(last, seen)) recorded = null;
            Record(seen, now, measure);
            return (false, false);
        }
        if (!steady || now < seenAt) return (false, false);
        return Likeness(last, measure) switch
        {
            PhoneScene.Likeness.Same => (now - seenAt < GamePhoneTracker.SteadyGraceMs, false),
            PhoneScene.Likeness.Certain => (now - seenAt < GamePhoneTracker.CertainGraceMs, false),
            _ => (false, false),
        };
    }

    private PhoneScene.Likeness Likeness(GamePhoneGeometry.Pose pose, Func<GamePhoneGeometry.Pose, double[]?> measure) =>
        recorded is { } kept && measure(pose) is { } current ? PhoneScene.Compare(kept, current) : PhoneScene.Likeness.Different;

    private void Record(GamePhoneGeometry.Pose pose, long now, Func<GamePhoneGeometry.Pose, double[]?> measure)
    {
        seenAt = now;
        sightings++;
        if (recorded is not null && now >= recordedAt && now - recordedAt < GamePhoneTracker.PrintRefreshMs) return;
        if (measure(pose) is not { } fresh) return;
        recorded = fresh;
        recordedAt = now;
    }

    internal void Reset()
    {
        recorded = null;
        recordedAt = 0;
        seenAt = 0;
        sightings = 0;
    }
}
