// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core.Tests;

/// <summary>#1999: art arda hata veren yazı tanıma motoru yenilenir; tek tük hata ve iptal sayılmaz.</summary>
public class RenewingReaderTests
{
    private sealed record Engine(Func<bool> Works)
    {
        public string Read() => Works() ? "Hello" : throw new InvalidOperationException("model yok");
    }

    private long now = 1_000;
    private int made;
    private readonly List<int> renewals = [];

    /// <param name="works">Kaçıncı motor (1'den) okuyabiliyor.</param>
    private RenewingReader<Engine> Reader(Func<int, bool> works)
    {
        Engine Make()
        {
            var number = ++made;
            return new Engine(() => works(number));
        }
        return new RenewingReader<Engine>(Make(), Make, (errors, _) => renewals.Add(errors), () => now);
    }

    private static string? Try(RenewingReader<Engine> reader)
    {
        try { return reader.Read(engine => engine.Read()); }
        catch (InvalidOperationException) { return null; }
    }

    [Fact]
    public void RepeatedErrorsRenewTheEngineAndReadingContinues()
    {
        var reader = Reader(number => number > 1);
        for (var n = 0; n < 3; n++) Assert.Null(Try(reader));
        Assert.Equal(2, made);
        Assert.Equal([3], renewals);
        for (var n = 0; n < 5; n++) Assert.Equal("Hello", Try(reader));
        Assert.Equal(2, made);
    }

    [Fact]
    public void ScatteredErrorsAndCancelledReadsKeepTheEngine()
    {
        var works = true;
        var reader = Reader(_ => works);
        for (var round = 0; round < 5; round++)
        {
            works = false;
            Assert.Null(Try(reader));
            Assert.Null(Try(reader));
            works = true;
            Assert.Equal("Hello", Try(reader));
        }
        for (var n = 0; n < 5; n++) Assert.Throws<OperationCanceledException>(() => reader.Read<string>(_ => throw new OperationCanceledException()));
        Assert.Equal(1, made);
    }

    [Fact]
    public void EngineThatKeepsFailingIsRenewedAtMostEveryHalfMinute()
    {
        var reader = Reader(_ => false);
        for (var n = 0; n < 50; n++) Try(reader);
        Assert.Equal(2, made);
        now += RenewingReader<Engine>.RetryMs - 1;
        for (var n = 0; n < 50; n++) Try(reader);
        Assert.Equal(2, made);
        now += 1;
        for (var n = 0; n < 50; n++) Try(reader);
        Assert.Equal(3, made);
    }

    [Fact]
    public void EngineStaysWhenANewOneCannotBeCreated()
    {
        var works = false;
        var first = new Engine(() => works);
        var reader = new RenewingReader<Engine>(first, () => null, (errors, _) => renewals.Add(errors), () => now);
        for (var n = 0; n < 10; n++) Assert.Null(Try(reader));
        Assert.Same(first, reader.Current);
        Assert.Empty(renewals);
        works = true;
        Assert.Equal("Hello", Try(reader));
    }
}
