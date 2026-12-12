// SPDX-License-Identifier: AGPL-3.0-only

using CouchSubs.Core;
using Xunit;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Bellek dökümü satırı (CS-ESXRNP): biçim ve bilinmeyen parçaların atlanması. iPhone MemoryBreakdownTests.swift ve Android
/// ExitReportTest aynı "yazı tanıma … okuma (… MP); hafızalar: …" biçimini sınar.
/// </summary>
public sealed class MemoryBreakdownTests
{
    [Fact]
    public void FullLine()
    {
        Assert.Equal("bellek dökümü: çalışma kümesi 900 MB; özel 700 MB; yönetilen 120 MB; yazı tanıma 18250 okuma (21400 MP); "
                     + "hafızalar: ek alan durumu 12, satır kipi 340",
                     MemoryBreakdown.Line(900, 700, 120, (18_250, 21_400), [("ek alan durumu", 12), ("satır kipi", 340)]));
    }

    [Fact]
    public void UnknownPartsAreLeftOut()
    {
        Assert.Equal("bellek dökümü: çalışma kümesi 300 MB", MemoryBreakdown.Line(300, null, null, null, []));
    }

    [Fact]
    public void ReadsAreCounted()
    {
        var before = MemoryBreakdown.TextReads;
        MemoryBreakdown.NoteRead(1920, 1080);
        MemoryBreakdown.NoteRead(1920, 1080);
        var after = MemoryBreakdown.TextReads;
        Assert.True(after.Count >= before.Count + 2);
    }
}
