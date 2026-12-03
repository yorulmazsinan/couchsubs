// SPDX-License-Identifier: AGPL-3.0-only

using CouchSubs.Core;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Telefon düzeni ve liste kartı bölünmesi tanı satırları (#1654, CS-X8XTQS): TV'ye giden düzenin rolleri, liste kartı sayısı
/// ve avatarın gönderilip atlandığı; kişi adının ardından önizleme gelmeyince araya giren satırın rolü ve ilk 20 karakteri;
/// otomatik ekran yazısının alan sayısı. Mac/iPhone (PhoneCardLogTests.swift) ve Android (PhoneCardLogTest.kt) aynı metin.
/// </summary>
public class PhoneCardLogTests
{
    private const string Png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAIAAAAmkwkpAAAAEElEQVR4nGM4YaMBRwzEcQDxwxLBXOwG1wAAAABJRU5ErkJggg==";

    private static ScreenTranslation.Item Item(string source, ScreenPhoneCard.Role role, double top, bool unchanged = false,
                                               string? translation = null, ScreenPhoneCard.ListRow? row = null) =>
        new(source, translation ?? source, new TextBox(0.8, 0.2 + top * 0.6, 0.9, 0.22 + top * 0.6), 0.018)
        {
            Unchanged = unchanged,
            Phone = new ScreenPhoneCard.Placement(role, new TextBox(0.3, top, 0.9, top + 0.03)),
            ListRow = row,
        };

    [Fact]
    public void ContactFollowedByAnotherRowIsASplit()
    {
        var items = new[]
        {
            Item("Joey", ScreenPhoneCard.Role.Contact, 0.20, unchanged: true),
            Item("Hey this is Joey", ScreenPhoneCard.Role.Preview, 0.24, translation: "Selam, ben Joey"),
            Item("Shirley", ScreenPhoneCard.Role.Contact, 0.40, unchanged: true),
            Item("Where are you right now honey?", ScreenPhoneCard.Role.Incoming, 0.44, translation: "Neredesin tatlım?"),
            Item("Cal", ScreenPhoneCard.Role.Contact, 0.70, unchanged: true),
        };
        var splits = ScreenPhoneCard.ContactSplits(items);
        Assert.Equal(2, splits.Count);
        Assert.Equal("telefon liste kartı bölündü: \"Shirley\" adının ardından önizleme gelmedi (araya giren: incoming "
                     + "\"Where are you right…\"), ayrı kart", PhoneCardLog.SplitLine(splits[0]));
        Assert.Equal("telefon liste kartı bölündü: \"Cal\" adının ardından önizleme gelmedi (araya giren yok: liste sonu), ayrı kart",
                     PhoneCardLog.SplitLine(splits[1]));
        // Aynı bölünme 60 sn içinde yinelenmez.
        var log = new PhoneCardLog();
        Assert.Equal(2, log.Splits(splits, 1_000).Count);
        Assert.Empty(log.Splits(splits, 30_000));
        Assert.Equal(2, log.Splits(splits, 61_000).Count);
    }

    [Fact]
    public void NoSplitWhenEveryContactHasItsPreviewOrNothingIsTranslated()
    {
        Assert.Empty(ScreenPhoneCard.ContactSplits([
            Item("Joey", ScreenPhoneCard.Role.Contact, 0.20, unchanged: true),
            Item("Hey", ScreenPhoneCard.Role.Preview, 0.24, translation: "Selam"),
        ]));
        Assert.Empty(ScreenPhoneCard.ContactSplits([Item("Joey", ScreenPhoneCard.Role.Contact, 0.2, unchanged: true)]));
    }

    [Fact]
    public void LayoutLineCountsRolesListCardsAndAvatars()
    {
        var good = new ScreenPhoneCard.ListRow("Joey", "Selam") { Avatar = Png };
        var broken = new ScreenPhoneCard.ListRow("Shirley", "Neredesin") { Avatar = "data:image/png;base64,AA" };
        var none = new ScreenPhoneCard.ListRow("Cal", "Tamam");
        ScreenTranslation.Item[] shown =
        [
            new("", "", new TextBox(0.5, 0.1, 0.7, 0.9), 0.02) { Panel = ScreenPhoneCard.PanelPart.Card },
            Item("Joey", ScreenPhoneCard.Role.Contact, 0.2, translation: "Joey\nSelam", row: good),
            Item("Shirley", ScreenPhoneCard.Role.Contact, 0.4, translation: "Shirley\nNeredesin", row: broken),
            Item("Cal", ScreenPhoneCard.Role.Contact, 0.6, translation: "Cal\nTamam", row: none),
            Item("Messages", ScreenPhoneCard.Role.Heading, 0.05, translation: "Mesajlar"),
        ];
        Assert.Equal("telefon düzeni (Yanda Panel): 4 öğe [contact 3, heading 1]; liste kartı 3: avatar 1 gönderildi, "
                     + "1 atlandı (eksik PNG), 1 yok", PhoneCardLog.LayoutLine(shown, true));
        Assert.Equal("telefon düzeni (Balonların Üstünde): 1 öğe [incoming 1]; liste kartı yok",
                     PhoneCardLog.LayoutLine([Item("Hi", ScreenPhoneCard.Role.Incoming, 0.3, translation: "Selam")], false));
        Assert.Equal("telefon düzeni (Yanda Panel): boş, telefonun kutusu kaldırıldı", PhoneCardLog.LayoutLine([], true));

        // Özet değişince, en çok 5 sn'de bir; aynı özet yinelenmez.
        var log = new PhoneCardLog();
        Assert.Equal(PhoneCardLog.LayoutLine(shown, true), log.Layout(shown, true, 0));
        Assert.Null(log.Layout(shown, true, 10_000));
        Assert.Null(log.Layout([], true, 2_000));
        Assert.Equal("telefon düzeni (Yanda Panel): boş, telefonun kutusu kaldırıldı", log.Layout([], true, 6_000));
    }

    [Fact]
    public void AutoAreaCountIsWrittenWhenItChangesAtMostEveryFiveSeconds()
    {
        var log = new AutoAreaLog();
        Assert.Null(log.Line(0, false, false, 0));
        Assert.Equal("otomatik ekran yazısı: 2 alan", log.Line(2, false, false, 100));
        Assert.Null(log.Line(2, false, false, 200));
        Assert.Null(log.Line(3, true, false, 1_000));
        Assert.Equal("otomatik ekran yazısı: 3 alan, menü, harita düzeni", log.Line(3, true, true, 5_200));
        Assert.Equal("otomatik ekran yazısı: 0 alan", log.Line(0, false, false, 11_000));
    }
}
