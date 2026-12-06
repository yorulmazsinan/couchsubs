// SPDX-License-Identifier: AGPL-3.0-only

using System.Buffers.Binary;
using System.IO.Compression;
using CouchSubs.Core;
using CouchSubs.RemotePlay;
using CouchSubs.Shell;

namespace CouchSubs.Linux.Tests;

public sealed class ClaudeTranslatorTests
{
    [Fact]
    public void OnlyAnthropicKeysGoToClaude()
    {
        Assert.True(ClaudeTranslator.IsClaudeKey(" sk-ant-api03-abc "));
        Assert.False(ClaudeTranslator.IsClaudeKey("0f1e2d3c-aaaa-bbbb-cccc-123456789abc:fx"));
    }

    [Fact]
    public void RequestIsShortAndCarriesContext()
    {
        var request = ClaudeTranslator.Request("Peter: I did it.", "Mina: Look at this.");
        Assert.Equal("claude-haiku-5-5", request.Model.Raw());
        Assert.InRange(request.MaxTokens, 100, 1000);
        // Varsayılan JSON kodlayıcı "<" işaretini < yazar; metni okunur karşılaştırmak için gevşek kodlama.
        var options = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var json = System.Text.Json.JsonSerializer.Serialize(request, options);
        Assert.Contains("<earlier>", json);
        Assert.Contains("<line>Peter: I did it.</line>", json);
        Assert.Contains("disabled", json);

        var first = System.Text.Json.JsonSerializer.Serialize(ClaudeTranslator.Request("Hello.", ""), options);
        Assert.DoesNotContain("<earlier>", first);
    }
}

public sealed class FileAppStoreTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "couchsubs-test-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(folder, "secure.json");

    public void Dispose()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void KaydedilenDegerYenidenAcilincaOkunur()
    {
        new FileAppStore(FilePath).Save("accountId", new byte[] { 1, 2, 3 });
        new FileAppStore(FilePath).Save("tvKey", "anahtar");

        var reopened = new FileAppStore(FilePath);
        Assert.Equal(new byte[] { 1, 2, 3 }, reopened.Load<byte[]>("accountId"));
        Assert.Equal("anahtar", reopened.Load<string>("tvKey"));
        Assert.Null(reopened.Load<string>("yok"));
    }

    [Fact]
    public void SilinenAnahtarOkunmaz()
    {
        var store = new FileAppStore(FilePath);
        store.Save("tvKey", "anahtar");
        store.Remove("tvKey");
        Assert.Null(new FileAppStore(FilePath).Load<string>("tvKey"));
    }

    [Fact]
    public void BozukDosyaKurulumuBastanBaslatir()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath, "{bozuk");
        var store = new FileAppStore(FilePath);
        Assert.Null(store.Load<string>("tvKey"));
        store.Save("tvKey", "yeni");
        Assert.Equal("yeni", store.Load<string>("tvKey"));
    }

    [Fact]
    public void DosyayiYalnizSahibiOkuyabilir()
    {
        if (OperatingSystem.IsWindows()) return;
        new FileAppStore(FilePath).Save("tvKey", "anahtar");
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
    }
}

public sealed class PngTests
{
    [Fact]
    public void KareKucultulupGecerliPngOlur()
    {
        // 4x2 kare: sol yarı kırmızı, sağ yarı mavi (BGRA).
        var frame = Frame.Blank(4, 2);
        for (var y = 0; y < 2; y++)
            for (var x = 0; x < 4; x++)
            {
                var i = (y * frame.Stride) + (x * 4);
                frame.Pixels[i + (x < 2 ? 2 : 0)] = 255;
                frame.Pixels[i + 3] = 255;
            }

        var png = Png.Encode(frame, maxWidth: 2);

        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        Assert.Equal("IHDR", System.Text.Encoding.ASCII.GetString(png, 12, 4));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));

        // IDAT: süzgeç baytı + iki RGB piksel (kırmızı, mavi).
        var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        Assert.Equal("IDAT", System.Text.Encoding.ASCII.GetString(png, 37, 4));
        using var zlib = new ZLibStream(new MemoryStream(png, 41, length), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        Assert.Equal(new byte[] { 0, 255, 0, 0, 0, 0, 255 }, raw.ToArray());
    }
}

public sealed class UiThreadTests
{
    [Fact]
    public async Task IsVeDevamiAyniIsParcacigindaCalisir()
    {
        var ui = new UiThread();
        var (before, after) = await ui.Run(async () =>
        {
            var first = Environment.CurrentManagedThreadId;
            await Task.Delay(20);
            return (first, Environment.CurrentManagedThreadId);
        });
        Assert.Equal(before, after);
        Assert.NotEqual(Environment.CurrentManagedThreadId, before);
    }

    [Fact]
    public async Task HataCagiranaUlasir()
    {
        var ui = new UiThread();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ui.Run(() => throw new InvalidOperationException("olmadı")));
        // Hatadan sonra sıra çalışmaya devam eder.
        Assert.Equal(7, await ui.Run(() => 7));
    }
}

public sealed class TesseractReaderTests
{
    [Theory]
    [InlineData("en", "eng")]
    [InlineData("ja", "jpn")]
    [InlineData("de", "deu")]
    [InlineData("tur", "tur")]
    public void OyunDiliTesseractAdinaCevrilir(string language, string expected) =>
        Assert.Equal(expected, TesseractReader.TesseractName(language));

    private static TesseractReader.Word W(string text, float confidence) => new(text, confidence, 0, 0, 10, 10);

    [Theory]
    [InlineData("|", "I")]
    [InlineData("|'m", "I'm")]
    [InlineData("|t.", "It.")]
    [InlineData("a|b$", "a|b$")]
    [InlineData("word", "word")]
    public void DikCizgiOkunanBuyukIDuzeltilir(string read, string expected) =>
        Assert.Equal(expected, TesseractReader.FixCapitalI(read));

    [Fact]
    public void GoruntudenUydurulanSatirAtilir()
    {
        Assert.Empty(TesseractReader.Confident([W("ma", 51), W("dt", 69), W("io", 55), W("r", 34)]));
        // Tek harf ya da tek simge satır değildir.
        Assert.Empty(TesseractReader.Confident([W("~", 81)]));
    }

    [Fact]
    public void SatirinKenarinaYapisanCopKirpilirOrtadakiSozcukKalir()
    {
        // Tesseract doğru okuduğu sözcüğe de bazen 0 güven verir ("down", "and"); ortadaysa kalır.
        var line = TesseractReader.Confident([W("|", 54), W("Ss", 28), W("Keep", 96), W("your", 96), W("head", 96), W("down", 0),
            W("and", 0), W("follow", 96), W("me.", 97), W("eC,", 57)]);
        Assert.Equal("Keep your head down and follow me.", string.Join(' ', line.Select(word => word.Text)));
    }

    [Fact]
    public void HamKareTersCevrilirBeyazYaziKoyuOlur()
    {
        var frame = Frame.Blank(2, 1);
        frame.Pixels[0] = frame.Pixels[1] = frame.Pixels[2] = 255;   // beyaz piksel, yanındaki siyah
        Assert.Equal(new byte[] { 0, 255 }, TesseractReader.Gray(frame, invert: true));
        Assert.Equal(new byte[] { 255, 0 }, TesseractReader.Gray(frame, invert: false));
    }
}

public sealed class PanelTests
{
    [Fact]
    public void YapistirilanAdresOlduguGibiKullanilir()
    {
        var uri = Panel.ParseRedirect($"  {PsnAccount.RedirectPrefix}?code=abc123&cid=1  ");
        Assert.Equal("abc123", PsnAccount.CodeFromRedirect(uri));
    }

    [Theory]
    [InlineData("abc123")]
    [InlineData("code=abc123")]
    [InlineData("?code=abc123&cid=1")]
    public void YalnizKodYapistirilincaAdresTamamlanir(string pasted) =>
        Assert.Equal("abc123", PsnAccount.CodeFromRedirect(Panel.ParseRedirect(pasted)));

    private sealed class MemorySettingsStore : ISettingsStore
    {
        private UserSettings current = new();
        public UserSettings Load() => current;
        public void Save(UserSettings settings) => current = settings;
    }

    [Fact]
    public void ElleHesapKimligiKaydedilirVeIlerlemeyiAcar()
    {
        var folder = Path.Combine(Path.GetTempPath(), "couchsubs-panel-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileAppStore(Path.Combine(folder, "secure.json"));
            using var controller = new AppController(new LinuxServices(), store, new MemorySettingsStore(), new NoSleepGuard(),
                Localizer.ForLanguage("tr"), action => action());
            controller.Step = OnboardingStep.PsnLogin;
            var id = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };

            Panel.SaveManualAccountId(controller, $"  {Convert.ToBase64String(id)} \n");

            Assert.True(controller.HasAccount);
            Assert.True(controller.CanAdvance);
            Assert.Equal(id, store.Load<byte[]>(StoreKeys.AccountId));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("AQIDBAUGBw==")] // 7 bayt
    [InlineData("AQIDBAUGBwgJ")] // 9 bayt
    [InlineData("AQIDBAUGBw!=")]
    [InlineData("1234567890")]
    [InlineData("AQIDBAUGBwg")]  // 11 karakter
    public void GecersizElleHesapKimligiReddedilir(string value)
    {
        var folder = Path.Combine(Path.GetTempPath(), "couchsubs-panel-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileAppStore(Path.Combine(folder, "secure.json"));
            using var controller = new AppController(new LinuxServices(), store, new MemorySettingsStore(), new NoSleepGuard(),
                Localizer.ForLanguage("tr"), action => action());

            var error = Assert.Throws<InvalidOperationException>(() => Panel.SaveManualAccountId(controller, value));

            Assert.False(string.IsNullOrWhiteSpace(error.Message));
            Assert.False(controller.HasAccount);
            Assert.Null(store.Load<byte[]>(StoreKeys.AccountId));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ErisimAnahtariIlkAcilistaUretilipSaklanirVeIstegeBagliKapatilir()
    {
        var folder = Path.Combine(Path.GetTempPath(), "couchsubs-panel-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileAppStore(Path.Combine(folder, "secure.json"));
            var first = Panel.ResolveToken(store, null);
            Assert.False(string.IsNullOrWhiteSpace(first));
            Assert.Equal(first, Panel.ResolveToken(store, null));
            Assert.Equal("ozel-anahtar", Panel.ResolveToken(store, " ozel-anahtar "));
            Assert.Null(Panel.ResolveToken(store, "none"));
            Assert.Null(Panel.ResolveToken(store, "OFF"));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("abc123", "abc123")]
    [InlineData("  http://192.168.1.10:8788/?k=abc123  ", "abc123")]
    [InlineData("/?k=abc123&other=1", "abc123")]
    [InlineData("?k=abc%2B123", "abc+123")]
    [InlineData("k=xyz", "xyz")]
    [InlineData("   ", "")]
    public void GirisAnahtariMetindenVeBaglantidanCikarilir(string input, string expected) =>
        Assert.Equal(expected, Panel.ExtractKey(input));

    [Theory]
    [InlineData("http://localhost:8788", "localhost:8788", true)]
    [InlineData("https://panel.example.com", "panel.example.com", true)]
    [InlineData("http://evil.example", "localhost:8788", false)]
    [InlineData("http://localhost:9999", "localhost:8788", false)]
    [InlineData("http://localhost:8788/path", "localhost:8788", false)]
    public void KokenYalnizKendiSunucusuylaEslesir(string origin, string host, bool expected) =>
        Assert.Equal(expected, Panel.OriginMatchesHost(origin, host));

    [Fact]
    public void ApiYetkiVeCsrfKurallariDogrulanir()
    {
        const string token = "gizli-belirtec";
        // Anahtarsız ve çerezsiz istek 401 döner.
        Assert.Equal(401, Panel.CheckApiAccess("GET", "/api/state", "same-origin", null, "localhost:8788", null, null, "1", token));
        // Geçerli çerezle GET geçer, POST için özel başlık gerekir (CSRF koruması).
        Assert.Equal(200, Panel.CheckApiAccess("GET", "/api/state", "same-origin", null, "localhost:8788", null, token, null, token));
        Assert.Equal(403, Panel.CheckApiAccess("POST", "/api/advance", "same-origin", "http://localhost:8788", "localhost:8788", null, token, null, token));
        Assert.Equal(200, Panel.CheckApiAccess("POST", "/api/advance", "same-origin", "http://localhost:8788", "localhost:8788", null, token, "1", token));
        // Çapraz site / farklı Origin reddedilir.
        Assert.Equal(403, Panel.CheckApiAccess("GET", "/api/state", "cross-site", null, "localhost:8788", $"Bearer {token}", null, "1", token));
        Assert.Equal(403, Panel.CheckApiAccess("POST", "/api/auth", "same-site", "https://saldirgan.example", "localhost:8788", null, null, "1", token));
        // Bearer ile betik çağrısı geçer; yanlış belirteç 401.
        Assert.Equal(200, Panel.CheckApiAccess("POST", "/api/advance", null, null, "localhost:8788", $"Bearer {token}", null, null, token));
        Assert.Equal(401, Panel.CheckApiAccess("GET", "/api/state", null, null, "localhost:8788", "Bearer yanlis", null, null, token));
        // Anahtar kapatıldığında bile çapraz kök ve başlığı eksik POST reddedilir.
        Assert.Equal(200, Panel.CheckApiAccess("GET", "/api/state", null, null, "localhost:8788", null, null, null, null));
        Assert.Equal(403, Panel.CheckApiAccess("POST", "/api/advance", null, null, "localhost:8788", null, null, null, null));
        Assert.Equal(200, Panel.CheckApiAccess("POST", "/api/advance", null, "http://localhost:8788", "localhost:8788", null, null, "1", null));
    }

    [Fact]
    public async Task PanelHttpUcuCerezVeBasliklariUygular()
    {
        var folder = Path.Combine(Path.GetTempPath(), "couchsubs-panel-http-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileAppStore(Path.Combine(folder, "secure.json"));
            var ui = new UiThread();
            var services = new LinuxServices();
            using var controller = await ui.Run(() => new AppController(services, store, new MemorySettingsStore(), new NoSleepGuard(),
                Localizer.ForLanguage("tr"), action => ui.Post(action)));
            const string token = "test-erisim-anahtari";
            var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
            Microsoft.AspNetCore.Hosting.HostingAbstractionsWebHostBuilderExtensions.UseUrls(builder.WebHost, "http://127.0.0.1:0");
            await using var app = builder.Build();
            Panel.Map(app, controller, services, ui, token);
            await app.StartAsync();
            try
            {
                var baseAddress = new Uri(app.Urls.Single());
                using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                using var client = new HttpClient(handler) { BaseAddress = baseAddress };

                // Anahtarsız /api/state -> 401 ve güvenlik başlıkları
                var unauth = await client.GetAsync("/api/state");
                Assert.Equal(System.Net.HttpStatusCode.Unauthorized, unauth.StatusCode);
                Assert.Equal("nosniff", unauth.Headers.GetValues("X-Content-Type-Options").Single());
                Assert.Equal("DENY", unauth.Headers.GetValues("X-Frame-Options").Single());

                // Yanlış anahtar /api/auth -> 401
                using var badAuth = new HttpRequestMessage(HttpMethod.Post, "/api/auth")
                {
                    Content = new StringContent("{\"key\":\"yanlis\"}", System.Text.Encoding.UTF8, "application/json"),
                };
                badAuth.Headers.Add(Panel.PanelHeader, "1");
                var badReply = await client.SendAsync(badAuth);
                Assert.Equal(System.Net.HttpStatusCode.Unauthorized, badReply.StatusCode);

                // /?k= bağlantısı HttpOnly + SameSite=Strict çerez verir ve / adresine yönlendirir
                var login = await client.GetAsync($"/?k={token}");
                Assert.Equal(System.Net.HttpStatusCode.Redirect, login.StatusCode);
                Assert.Equal("/", login.Headers.Location?.OriginalString);
                var setCookie = login.Headers.GetValues("Set-Cookie").Single();
                Assert.Contains($"{Panel.CookieName}={token}", setCookie);
                Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);

                // CookieContainer ile sonraki /api/state -> 200
                var ok = await client.GetAsync("/api/state");
                Assert.Equal(System.Net.HttpStatusCode.OK, ok.StatusCode);

                // Özel başlık olmadan POST /api/advance -> 403
                var noCsrf = await client.PostAsync("/api/advance", null);
                Assert.Equal(System.Net.HttpStatusCode.Forbidden, noCsrf.StatusCode);

                // Özel başlıkla POST /api/advance -> 200
                using var withCsrf = new HttpRequestMessage(HttpMethod.Post, "/api/advance");
                withCsrf.Headers.Add(Panel.PanelHeader, "1");
                var advanced = await client.SendAsync(withCsrf);
                Assert.Equal(System.Net.HttpStatusCode.OK, advanced.StatusCode);
            }
            finally
            {
                await ui.Run(controller.Dispose);
                await app.StopAsync();
            }
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
