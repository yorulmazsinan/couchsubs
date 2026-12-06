// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using CouchSubs.Core;
using CouchSubs.Core.LgTv;
using CouchSubs.RemotePlay;
using CouchSubs.Shell;

namespace CouchSubs.Linux;

/// <summary>
/// CouchSubs'ın Linux sunucusu. Ekranı yoktur; kurulum sihirbazı ve çeviriyi başlatıp durdurma, aynı ağdaki bir
/// tarayıcıdan (telefon, bilgisayar) açılan panelle yapılır: <c>http://sunucu:8788</c>. Akışı Windows ve Mac
/// uygulamalarıyla aynı <see cref="AppController"/> yürütür.
/// </summary>
public static class Program
{
    public const int DefaultPanelPort = 8788;

    public static Localizer Text { get; private set; } = Localizer.Current;

    public static async Task<int> Main(string[] args)
    {
        Text = Localizer.ForLanguage(Environment.GetEnvironmentVariable("COUCHSUBS_LANG") is { Length: > 0 } language
            ? language
            : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
        Directory.CreateDirectory(AppPaths.Data);

        // Tanı: kaydedilmiş bir kareyi oku (ve çevir). couchsubs --read-raw kare.bgra 1920 1080 [--translate]
        if (args is ["--read-raw", var file, var width, var height, ..])
            return await Diagnostics.ReadRawAsync(file, int.Parse(width), int.Parse(height), args.Contains("--translate"));

        RemotePlayDiagnostics.Start();
        var ui = new UiThread();
        var services = new LinuxServices();
        var controller = await ui.Run(() => new AppController(services, FileAppStore.Default, new FileSettingsStore(), new NoSleepGuard(),
            Text, action => ui.Post(action)));

        var port = int.TryParse(Environment.GetEnvironmentVariable("COUCHSUBS_PANEL_PORT"), out var custom) ? custom : DefaultPanelPort;
        var host = Environment.GetEnvironmentVariable("COUCHSUBS_PANEL_HOST") is { Length: > 0 } customHost ? customHost.Trim() : "0.0.0.0";
        var listenHost = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        var panelToken = Panel.ResolveToken(FileAppStore.Default, Environment.GetEnvironmentVariable("COUCHSUBS_PANEL_TOKEN"));
        var builder = WebApplication.CreateSlimBuilder(args);
        builder.WebHost.UseUrls($"http://{listenHost}:{port}");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        var app = builder.Build();
        Panel.Map(app, controller, services, ui, panelToken);
        app.Lifetime.ApplicationStopping.Register(() => ui.Run(controller.Dispose).Wait(TimeSpan.FromSeconds(5)));

        var shownHost = host is "0.0.0.0" or "::" or "[::]"
            ? AppController.LocalAddress("192.168.1.1") ?? "localhost"
            : host;
        Log.Write("panel", $"CouchSubs {Version} hazır. Panel: http://{shownHost}:{port}");
        // Giriş belirteci yalnızca standart çıktıya (docker logs) yazılır; /api/log uçundan dönen günlüğe konmaz.
        if (panelToken is not null)
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] [panel] Giriş bağlantısı / Sign-in URL: http://{shownHost}:{port}/?k={Uri.EscapeDataString(panelToken)}");
        Log.Write("panel", $"Veri klasörü: {AppPaths.Data} · PS5 kütüphanesi: {(Diagnostics.NativeAvailable ? "var" : "YOK")} · " +
                           $"yazı tanıma: {(TesseractReader.HasLanguage("en") ? "var" : "YOK")} · LG paketi: {services.BundledTvAppVersion ?? "YOK"} · " +
                           $"Android TV paketi: {services.BundledApp(TvBrand.AndroidTv)?.Version ?? "YOK"}");

        // Sunucu yeniden başladığında çeviri kendiliğinden sürsün istenirse. Varsayılan kapalı: açıkken dinlenme
        // modundaki PS5'i de uyandırır.
        if (Environment.GetEnvironmentVariable("COUCHSUBS_AUTOSTART") == "1")
            _ = ui.Run(async () => { if (controller.Step == OnboardingStep.Done) await controller.StartAsync(); });

        await app.RunAsync();
        return 0;
    }

    public static string Version { get; } =
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";
}

/// <summary>Panelin HTTP uçları. Her istek denetleyiciye <see cref="UiThread"/> üzerinden ulaşır.</summary>
internal static class Panel
{
    internal const string PanelTokenStoreKey = "panelToken";
    internal const string CookieName = "couchsubs_panel";
    internal const string PanelHeader = "X-CouchSubs-Panel";

    private sealed record AuthRequest(string? Key);
    private sealed record PsnRequest(string Redirect);
    private sealed record ManualAccountRequest(string AccountId);
    /// <summary><c>Kind</c>: elle eklemede konsol türü ("PS5", "PS4"; boş ya da yoksa Otomatik, #1672).</summary>
    private sealed record RegisterRequest(string Host, string Pin, string? Kind = null);
    private sealed record PairRequest(string Name, string Host, TvBrand Brand);
    private sealed record PassphraseRequest(string Passphrase);
    private sealed record HostRequest(string Host);
    private sealed record KeyRequest(string Key);
    private sealed record TextRequest(string Text);
    private sealed record SettingsRequest(CropRegion? Region, SubtitleStyle? Style, bool? OnlineTranslation);
    private sealed record TvPairingRequest(string Code, bool Accept);

    /// <summary>
    /// Panel erişim anahtarı: ortam değişkeni "none"/"off" ise kimlik doğrulama kapalı (null), başka değer verilmişse o,
    /// yoksa ilk açılışta üretilip <see cref="FileAppStore"/>'a kaydedilen kalıcı rastgele anahtar.
    /// </summary>
    internal static string? ResolveToken(IAppStore store, string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var trimmed = configured.Trim();
            if (string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "off", StringComparison.OrdinalIgnoreCase))
                return null;
            return trimmed;
        }
        if (store.Load<string>(PanelTokenStoreKey) is { Length: > 0 } existing && !string.IsNullOrWhiteSpace(existing))
            return existing;
        var created = SubtitleAccess.CreateKey();
        store.Save(PanelTokenStoreKey, created);
        return created;
    }

    internal static bool TokenMatches(string? candidate, string expected) =>
        !string.IsNullOrEmpty(candidate)
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(candidate), Encoding.UTF8.GetBytes(expected));

    /// <summary>Kullanıcı düz anahtarı ya da sunucu çıktısındaki tam <c>http://.../?k=…</c> adresini yapıştırabilir.</summary>
    internal static string ExtractKey(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var trimmed = input.Trim();
        string? query = null;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            query = uri.Query;
        else if (trimmed.StartsWith("/?", StringComparison.Ordinal))
            query = trimmed[1..];
        else if (trimmed.StartsWith('?') || trimmed.StartsWith("k=", StringComparison.Ordinal))
            query = trimmed;
        if (query is null) return trimmed;
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0] == "k") return Uri.UnescapeDataString(parts[1]).Trim();
        }
        return trimmed;
    }

    internal static bool OriginMatchesHost(string origin, string hostHeader)
    {
        if (string.IsNullOrWhiteSpace(hostHeader)
            || !Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var originUri)
            || (originUri.Scheme != Uri.UriSchemeHttp && originUri.Scheme != Uri.UriSchemeHttps)
            || originUri.UserInfo.Length != 0 || originUri.AbsolutePath != "/"
            || originUri.Query.Length != 0 || originUri.Fragment.Length != 0)
            return false;
        return Uri.TryCreate($"{originUri.Scheme}://{hostHeader.Trim()}", UriKind.Absolute, out var local)
            && local.UserInfo.Length == 0 && local.AbsolutePath == "/"
            && local.Query.Length == 0 && local.Fragment.Length == 0
            && originUri.Host.Equals(local.Host, StringComparison.OrdinalIgnoreCase)
            && originUri.Port == local.Port;
    }

    internal static int CheckApiAccess(string method, string path, string? secFetchSite, string? origin, string? host,
                                      string? authorization, string? cookieToken, string? panelHeader, string? expectedToken)
    {
        if (string.Equals(secFetchSite?.Trim(), "cross-site", StringComparison.OrdinalIgnoreCase)) return 403;
        if (origin is not null && !OriginMatchesHost(origin, host ?? "")) return 403;
        var hasValidBearer = expectedToken is not null && authorization is { Length: > 7 }
            && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            && TokenMatches(authorization[7..].Trim(), expectedToken);
        // Tarayıcı üzerinden durum değiştiren istekler aynı kök + özel başlık taşımalı (CSRF koruması).
        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !hasValidBearer && panelHeader?.Trim() != "1")
            return 403;
        if (path == "/api/auth" || expectedToken is null) return 200;
        if (hasValidBearer || TokenMatches(cookieToken, expectedToken)) return 200;
        return 401;
    }

    public static void Map(WebApplication app, AppController controller, LinuxServices services, UiThread ui, string? accessToken = null)
    {
        var pairing = new TvPairingPrompt(controller);
        app.Use(async (context, next) =>
        {
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";

            if (accessToken is not null && HttpMethods.IsGet(context.Request.Method) && context.Request.Path == "/"
                && context.Request.Query.TryGetValue("k", out var queryKey)
                && TokenMatches(queryKey.ToString(), accessToken))
            {
                AppendAuthCookie(context.Response, accessToken);
                context.Response.Redirect("/", permanent: false);
                return;
            }

            if (context.Request.Path.StartsWithSegments("/api"))
            {
                var status = CheckApiAccess(
                    context.Request.Method,
                    context.Request.Path.Value ?? "",
                    context.Request.Headers["Sec-Fetch-Site"].FirstOrDefault(),
                    context.Request.Headers.Origin.FirstOrDefault(),
                    context.Request.Headers.Host.FirstOrDefault(),
                    context.Request.Headers.Authorization.FirstOrDefault(),
                    context.Request.Cookies[CookieName],
                    context.Request.Headers[PanelHeader].FirstOrDefault(),
                    accessToken);
                if (status != 200)
                {
                    context.Response.StatusCode = status;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = status == 403
                            ? (Program.Text.Language == "tr" ? "Kaynak doğrulanamadı." : "Origin check failed.")
                            : (Program.Text.Language == "tr" ? "Erişim anahtarı gerekli." : "Access key required."),
                    });
                    return;
                }
            }

            await next();
        });

        app.MapGet("/", () => Results.Content(Resource("panel.html"), "text/html; charset=utf-8"));
        app.MapGet("/logo.svg", () => Results.Content(Resource("logo.svg"), "image/svg+xml"));
        app.MapPost("/api/auth", (AuthRequest body, HttpResponse response) =>
        {
            if (accessToken is null) return Results.Ok(new { ok = true });
            if (!TokenMatches(ExtractKey(body.Key), accessToken))
                return Results.Json(new { error = Program.Text.Language == "tr" ? "Erişim anahtarı geçersiz." : "Invalid access key." }, statusCode: 401);
            AppendAuthCookie(response, accessToken);
            return Results.Ok(new { ok = true });
        });

        static void AppendAuthCookie(HttpResponse response, string token) =>
            response.Cookies.Append(CookieName, token, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                MaxAge = TimeSpan.FromDays(365),
            });

        app.MapGet("/api/state", () => ui.Run(() => State(controller, services, pairing)));
        app.MapGet("/api/log", () => new { lines = Log.Tail() });

        // --- Kurulum sihirbazı ---
        app.MapPost("/api/advance", () => Act(ui, controller.Advance));
        app.MapPost("/api/back", () => Act(ui, controller.Back));
        app.MapPost("/api/psn", (PsnRequest body) => Act(ui, () => controller.CompletePsnLoginAsync(ParseRedirect(body.Redirect))));
        app.MapPost("/api/psn/manual", (ManualAccountRequest body) => Act(ui, () => SaveManualAccountId(controller, body.AccountId)));
        app.MapGet("/api/consoles", () => Query(ui, async () => (object)await controller.DiscoverConsolesAsync()));
        app.MapPost("/api/register", (RegisterRequest body) => Act(ui, () => controller.RegisterAsync(body.Host.Trim(), body.Pin, body.Kind switch
        {
            "PS5" => ConsoleTarget.Ps5V1,
            "PS4" => ConsoleTarget.From(ConsoleKind.PS4, null),
            _ => null,
        })));
        app.MapGet("/api/tvs", () => Query(ui, async () => (object)await controller.DiscoverTvsAsync()));
        // Aramada çıkmayan TV'nin adresi: LG mi Samsung mu olduğu TV'ye sorulur (Windows'taki elle ekleme gibi, #617).
        app.MapGet("/api/tv-at", (string host) => Query(ui, async () => (object)await LgDiscovery.TvAtAsync(
            LgDiscovery.NormalizeHost(host) ?? throw new InvalidOperationException(Program.Text["This is not a valid IP address. Type it like 192.168.1.20, without http:// or a port number."]))));
        app.MapPost("/api/pair", (PairRequest body) => Act(ui, () => controller.PairAsync(new LgTv(body.Name, body.Host.Trim(), body.Brand))));
        app.MapPost("/api/tv-app/install", (PassphraseRequest body) => Act(ui, () => controller.InstallTvAppAsync(body.Passphrase)));
        app.MapPost("/api/tv-app/refresh", () => Act(ui, controller.RefreshTvAppAsync));
        // Birden çok Android TV bulununca seçilen TV'ye kurulur (#425).
        app.MapPost("/api/tv-app/android-tv", (HostRequest body) => Act(ui, () => controller.ChooseAndroidTvAsync(body.Host.Trim())));
        app.MapPost("/api/model/download", () => Act(ui, controller.StartModelDownload));
        app.MapPost("/api/test-subtitle", () => Act(ui, controller.SendTestSubtitle));
        app.MapPost("/api/reset", () => Act(ui, controller.ResetSetup));

        // --- TV eşleştirme onayı (güncel TV uygulamaları anahtarı yalnız kullanıcı onayıyla alır) ---
        app.MapPost("/api/tv-pairing/open", () => Act(ui, controller.OpenTvPairingAsync));
        app.MapPost("/api/tv-pairing", (TvPairingRequest body) => Act(ui, () => pairing.Resolve(body.Code, body.Accept)));

        // --- Çeviri ---
        app.MapPost("/api/start", () => Act(ui, controller.StartAsync));
        app.MapPost("/api/stop", () => Act(ui, controller.Stop));
        app.MapPost("/api/pause", () => Act(ui, controller.ToggleSubtitles));
        app.MapPost("/api/settings", (SettingsRequest body) => Act(ui, () =>
        {
            var settings = controller.Settings;
            if (body.Region is { } region && Valid(region)) settings = settings with { Region = region };
            if (body.Style is { } style) settings = settings with { Style = style };
            if (body.OnlineTranslation is { } online) settings = settings with { OnlineTranslation = online };
            controller.Settings = settings;
        }));
        app.MapPost("/api/deepl", (KeyRequest body) => Query(ui, async () => (object)new { state = (await controller.SetDeepLKeyAsync(body.Key)).State }));
        app.MapDelete("/api/deepl", () => Act(ui, controller.RemoveDeepLKey));

        // --- Tanı ---
        app.MapGet("/api/frame.png", async (int? width) =>
        {
            var frame = await ui.Run(() => controller.LastFrame);
            return frame is null ? Results.NotFound() : Results.Bytes(Png.Encode(frame, Math.Clamp(width ?? 960, 160, 1920)), "image/png");
        });
        app.MapPost("/api/read-test", () => Query(ui, async () =>
        {
            var frame = controller.LastFrame;
            var settings = controller.Settings;
            if (frame is null) throw new InvalidOperationException(Program.Text.Language == "tr" ? "Henüz oyun görüntüsü gelmedi." : "No game picture yet.");
            return (object)await Task.Run(() => Diagnostics.ReadRegion(services, frame, settings));
        }));
        app.MapPost("/api/translate-test", (TextRequest body) => Query(ui, async () =>
        {
            var settings = controller.Settings;
            if (!services.Translation.IsInstalled(settings.SourceLanguage, settings.TargetLanguage))
                throw new InvalidOperationException(Program.Text["The translation model is not downloaded yet."]);
            // Çevrimiçi çeviri açıksa deneme de onunla yapılır; çeviri hattının kullandığıyla aynı.
            var local = services.Translation.Create(settings.SourceLanguage, settings.TargetLanguage);
            var key = settings.OnlineTranslation ? OnlineKey() : null;
            var online = key is null ? null : services.MakeOnlineTranslator(key, local);
            try
            {
                var watch = Stopwatch.StartNew();
                var translated = await Task.Run(() => (online ?? local).TranslateAsync(body.Text));
                return (object)new { text = translated, ms = watch.ElapsedMilliseconds, engine = OnlineEngine(key) ?? (Program.Text.Language == "tr" ? "yerel model" : "local model") };
            }
            finally { (online as IDisposable)?.Dispose(); }
        }));
    }

    private static object State(AppController c, LinuxServices services, TvPairingPrompt pairing) => new
    {
        tvPairingCode = pairing.Code,
        version = Program.Version,
        language = Program.Text.Language,
        step = c.Step,
        stepNumber = c.StepNumber,
        stepCount = c.StepCount,
        canAdvance = c.CanAdvance,
        hasAccount = c.HasAccount,
        psnLoginUrl = PsnAccount.AuthorizeUrl.AbsoluteUri,
        redirectPrefix = PsnAccount.RedirectPrefix,
        console = c.Console is { } console ? new { console.Name, console.Host } : null,
        tv = c.Tv,
        tvApp = new { kind = c.TvApp.Kind, c.TvApp.Version, error = c.TvApp.Error?.ToString(), url = c.TvApp.Url?.AbsoluteUri, c.TvApp.Reason, c.TvApp.Hosts },
        canInstallTvApp = c.CanInstallTvApp,
        bundledTvApp = services.BundledTvAppVersion,
        bundledAndroidTvApp = services.BundledApp(TvBrand.AndroidTv)?.Version,
        devModeHoursLeft = c.DevModeHoursLeft,
        computerAddress = c.ComputerAddress,
        serverPort = c.ServerPort,
        model = new { installed = c.ModelInstalled, downloading = c.ModelDownloading, progress = c.ModelProgress, error = c.ModelError },
        running = c.IsRunning,
        starting = c.IsStarting,
        paused = c.SubtitlesPaused,
        ps5 = new { text = c.Ps5StatusText, tone = c.Ps5Tone, phase = c.SessionState.Phase, reason = c.SessionState.Reason?.Kind.ToString(), detail = c.SessionState.Reason?.Detail },
        tvStatus = new { text = c.TvStatusText, tone = c.TvTone, clients = c.TvClients },
        lastSource = c.LastSource,
        lastTranslation = c.LastTranslation,
        translator = c.TranslatorStatus,
        ocrMissing = c.OcrMissing,
        nativeAvailable = Diagnostics.NativeAvailable,
        hasFrame = c.LastFrame is not null,
        hasDeepLKey = c.HasDeepLKey,
        onlineEngine = OnlineEngine(OnlineKey()),
        settings =new { c.Settings.Region, c.Settings.Style, c.Settings.SourceLanguage, c.Settings.TargetLanguage, c.Settings.OnlineTranslation },
    };

    /// <summary>Kayıtlı çevrimiçi çeviri anahtarı (anahtarın kendisi panele hiç dönmez).</summary>
    private static string? OnlineKey() => FileAppStore.Default.Load<string>(StoreKeys.DeepLKey) is { Length: > 0 } key ? key : null;

    private static string? OnlineEngine(string? key) => key is null ? null : ClaudeTranslator.IsClaudeKey(key) ? "Claude" : "DeepL";

    private static bool Valid(CropRegion region) =>
        region is { Top: >= 0, Left: >= 0, Bottom: <= 1, Right: <= 1 } && region.Bottom - region.Top >= 0.05 && region.Right - region.Left >= 0.1;

    /// <summary>Kullanıcı adresi boşluklarla ya da yalnız "code=..." kısmıyla yapıştırabilir.</summary>
    internal static Uri ParseRedirect(string pasted)
    {
        pasted = pasted.Trim();
        if (!pasted.Contains("://", StringComparison.Ordinal))
            pasted = $"{PsnAccount.RedirectPrefix}?{(pasted.Contains('=') ? pasted.TrimStart('?') : "code=" + pasted)}";
        return Uri.TryCreate(pasted, UriKind.Absolute, out var uri) ? uri
            : throw new AppException(AppError.InvalidLogin, AppException.Describe(AppError.InvalidLogin, Program.Text));
    }

    /// <summary>Sony girişi yerine 12 karakterli base64 PSN hesap kimliğini elle kaydeder.</summary>
    internal static void SaveManualAccountId(AppController controller, string? accountId)
    {
        if (!controller.UseManualAccountId(accountId ?? ""))
            throw new InvalidOperationException(Program.Text["This is not a valid account ID. It is 12 characters in base64, e.g. AbCdEfGhIjk=."]);
    }

    private static Task<IResult> Act(UiThread ui, Action work) => Act(ui, () => { work(); return Task.CompletedTask; });

    private static async Task<IResult> Act(UiThread ui, Func<Task> work)
    {
        try
        {
            await ui.Run(work);
            return Results.Ok(new { ok = true });
        }
        catch (Exception error)
        {
            return Failure(error);
        }
    }

    private static async Task<IResult> Query(UiThread ui, Func<Task<object>> work)
    {
        try
        {
            return Results.Ok(await ui.Run(work));
        }
        catch (Exception error)
        {
            return Failure(error);
        }
    }

    private static IResult Failure(Exception error)
    {
        Log.Write("panel", $"{error.GetType().Name}: {error.Message}");
        return Results.Json(new { error = error.Message }, statusCode: error is AppException or InvalidOperationException ? 400 : 500);
    }

    private static string Resource(string name)
    {
        using var stream = typeof(Panel).Assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>
/// Linux'un eşleştirme onayı. Windows ve Mac'te açılan onay penceresinin yerine panel bekleyen isteği gösterir.
/// TV'yi yalnız istek sırrı (<see cref="SubtitlePairing.Ticket.Id"/>) eşleştirir; bu sır panele hiç gönderilmez,
/// panel yalnız TV'de görünen kodu karşılaştırma için gösterir ve onayı o kodla verir. Yalnız UI iş parçacığında kullanılır.
/// </summary>
internal sealed class TvPairingPrompt
{
    private readonly AppController controller;
    private SubtitlePairing.Ticket? ticket;

    public TvPairingPrompt(AppController controller)
    {
        this.controller = controller;
        controller.TvPairingRequested += request => ticket = request;
    }

    /// <summary>Bekleyen isteğin kodu; süresi dolmuş ya da yanıtlanmış istek gösterilmez.</summary>
    public string? Code
    {
        get
        {
            // Gösterilen istek yerini yenisine bıraktıysa (TV'de yeniden denendi) bekleyen yeni istek gösterilir.
            if (ticket is not { } current || !controller.IsTvPairingPending(current.Id)) ticket = controller.PendingTvPairing;
            return ticket?.Code;
        }
    }

    /// <summary>Panelde görünen kodla yanıtlar; sayfa eski bir kodu gösteriyorsa onay yeni bir isteğe geçmez.</summary>
    public void Resolve(string code, bool accept)
    {
        if (ticket is not { } current || current.Code != code.Trim())
        {
            if (accept) throw Expired();
            return;
        }
        ticket = null;
        if (!controller.ResolveTvPairing(current.Id, accept) && accept) throw Expired();
    }

    private static InvalidOperationException Expired() => new(Program.Text.Language == "tr"
        ? "Eşleştirme isteğinin süresi doldu. TV'de yeniden deneyin."
        : "The pairing request expired. Try again on the TV.");
}
