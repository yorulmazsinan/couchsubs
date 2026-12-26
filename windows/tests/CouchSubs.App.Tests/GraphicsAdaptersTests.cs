// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.RegularExpressions;
using CouchSubs.App.Services;
using Xunit.Abstractions;

namespace CouchSubs.App.Tests;

/// <summary>
/// Gelişmiş yazı tanımanın ekran kartı bilgisi (#1966) DXGI'nin işlev tablosundan okunur; yanlış sıra süreci çökertirdi. CI'daki
/// sanal makinede yalnız Windows'un yazılım adaptörü var: çağrıların çalıştığını gösterir, gerçek kartın sürücüsünü değil.
/// </summary>
public sealed class GraphicsAdaptersTests(ITestOutputHelper output)
{
    [Fact]
    public void AdaptersAreListedWithTheirDriver()
    {
        var adapters = PaddleOcrReader.GraphicsAdapters.All();
        foreach (var adapter in adapters) output.WriteLine($"{adapter.Index}: {adapter.Card} ({adapter.Card.Id}), {adapter.Memory >> 20} MB, yazılım: {adapter.Software}");
        Assert.NotEmpty(adapters);
        Assert.All(adapters, adapter =>
        {
            Assert.NotEmpty(adapter.Card.Name);
            Assert.Matches(new Regex(@"^(\d+\.\d+\.\d+\.\d+|bilinmiyor)$"), adapter.Card.Driver);
        });
        Assert.NotEqual(true, PaddleOcrReader.GraphicsAdapters.Best()?.Software);
    }
}
