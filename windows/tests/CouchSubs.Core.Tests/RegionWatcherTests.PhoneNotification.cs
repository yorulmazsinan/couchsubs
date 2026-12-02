// SPDX-License-Identifier: AGPL-3.0-only

using CouchSubs.Core;

namespace CouchSubs.Core.Tests;

/// <summary>
/// GTA 6 telefonu: gelen bildirim ilk seferde bütün olarak çıkar, gösterilen sohbet bir an silinmez.
/// Mac (PhoneRegionSession) ve Android aynı davranışı sınar; metinler uydurmadır.
/// </summary>
public partial class RegionWatcherTests
{
    private static TextLine NotifBubble(string text, double top, double height = .025)
    {
        var box = new TextBox(.30, top, .92, top + height);
        return new TextLine(text, box) { PhoneBox = box };
    }

    /// <summary>Gönderilen metnin satırları: iletişim adı (çevrilmez) ya da çevrilmiş satır.</summary>
    private static string[] NotifLines(Server server, int index) =>
        server.Sent[index].Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// X (GTA 6, telefon): bildirim gelirken önce yarım çıkıyor (bir balonu Türkçe, öteki İngilizce), sonraki turda
    /// ekrandan kalkıyor, üçüncü turda bütünüyle geri geliyordu. Ekranda sohbet dururken ilk balon tek başına
    /// gösterilmemeli: bildirim ilk seferde bütün ve yalnız Türkçe çıkmalı (_showFirstBubble_ yalnız ekran boşken).
    /// </summary>
    [Fact]
    public async Task ArrivingNotificationIsShownWholeAndNeverHalfTranslated()
    {
        const string shown = "Wait here, I will be right back.";
        const string first = "Meet me at the docks tonight.";
        const string second = "Bring the package with you.";
        const string contact = "Rose, Jason";

        var header = NotifBubble(contact, .07);
        var chat = NotifBubble(shown, .53);
        var reader = new Reader { Lines = [header, chat] };
        var server = new Server();
        var translator = new Translator { Map = text => "TR[" + text + "]" };
        var watcher = new RegionWatcher(reader, translator, server);
        using var lifetime = new CancellationTokenSource();
        var phone = Phone with { PanelLifetime = lifetime.Token, Region = new CropRegion(0, 1, 0, 1) };

        await watcher.PassAsync(Shade(20), [phone]);
        await watcher.PassAsync(Shade(90), [phone]);
        var shownSends = server.Sent.Count;
        Assert.True(shownSends > 0);

        // İki AYRI balon (aralarında boşluk): kısmi gösterim yolunu tetikleyen durum.
        reader.Lines = [header, chat, NotifBubble(first, .61), NotifBubble(second, .72)];
        foreach (byte shade in new byte[] { 160, 90, 170, 100, 180, 110 })
            await watcher.PassAsync(Shade(shade), [phone]);

        var after = Enumerable.Range(shownSends, server.Sent.Count - shownSends).ToList();
        Assert.NotEmpty(after);
        foreach (var index in after)
        {
            var lines = NotifLines(server, index);
            // Gösterilen sohbet bir an silinmez.
            Assert.NotEmpty(lines);
            // Hiçbir gönderim yarım çeviri taşımaz: iletişim adı dışındaki her satır çevrilmiştir.
            Assert.All(lines.Where(line => line != contact), line => Assert.StartsWith("TR[", line));
        }
        // Bildirimin ilk göründüğü gönderimde iki balon da hazırdır.
        var arrival = after.First(index => server.Sent[index].Text.Contains("TR[" + first + "]"));
        Assert.Contains("TR[" + second + "]", server.Sent[arrival].Text);
    }
}
