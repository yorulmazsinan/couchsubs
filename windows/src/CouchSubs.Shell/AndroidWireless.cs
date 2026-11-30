// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Shell;

/// <summary>
/// Android 11 ve sonrasının "Kablosuz hata ayıklama"sıyla kurulum isteği (#1433): TV'nin ekranda yazan bağlantı adresi
/// (IP ve port) ve ilk kurulumda eşleme penceresinin portu ile 6 haneli kod. Daha önce eşlenmiş TV'de kod boş bırakılır.
/// </summary>
/// <param name="Host">TV'nin adresi.</param>
/// <param name="Port">Kablosuz hata ayıklamanın bağlantı portu (TV her açılışta değiştirebilir).</param>
/// <param name="PairPort">Eşleme penceresinin portu; kod yoksa null.</param>
/// <param name="Code">Eşleme kodu (yalnız rakamlar); daha önce eşlendiyse null.</param>
public sealed record AndroidWireless(string Host, int Port, int? PairPort = null, string? Code = null)
{
    /// <summary>Eşleme kodu ile mi (ilk kurulum)?</summary>
    public bool Pairs => PairPort is not null && Code is { Length: > 0 };

    /// <summary>Formun bağlantı adresinde port yok: kablosuz hata ayıklamada port TV'den yazılır.</summary>
    public const string NeedPortMessage =
        "With wireless debugging, type the TV's port too: the “IP address & Port” at the top of the TV's Wireless debugging screen (e.g. 192.168.1.20:41235).";

    /// <summary>Kod yazılmış ama eşleme penceresinin adresi (portu) yok.</summary>
    public const string NeedPairPortMessage =
        "Next to the pairing code, type the IP address and port from the pairing window too (e.g. 192.168.1.20:37099).";

    /// <summary>Kod 6 haneli değil.</summary>
    public const string NeedCodeMessage = "The pairing code has 6 digits. Type the code shown in the TV's pairing window.";

    /// <summary>
    /// Formdaki üç alan → istek; olmazsa kullanıcıya gösterilecek metnin anahtarı (çeviri kataloğunda). Mac'teki
    /// AndroidWireless.parse ve telefonlardaki kurulum ekranıyla aynı kural.
    /// </summary>
    public static (AndroidWireless? Request, string? Problem) Parse(string address, string pairAddress, string code)
    {
        if (Address(address) is not { } target || target.Port <= 0) return (null, NeedPortMessage);
        var digits = new string([.. code.Where(char.IsAsciiDigit)]);
        if (digits.Length == 0) return (new AndroidWireless(target.Host, target.Port), null);
        if (digits.Length != 6) return (null, NeedCodeMessage);
        // Eşleme penceresinin adresinde yalnız port yazıldıysa TV'nin adresi kullanılır.
        var pair = int.TryParse(pairAddress.Trim(), out var onlyPort) && onlyPort is > 0 and <= 65535
            ? (target.Host, onlyPort) : Address(pairAddress);
        if (pair is not { } window || window.Port <= 0) return (null, NeedPairPortMessage);
        // Eşleme penceresi ve bağlantı aynı TV'dedir (TV'nin iki adresi olsa da bağlantı adresi kullanılır).
        return (new AndroidWireless(target.Host, target.Port, window.Port, digits), null);
    }

    /// <summary>"192.168.1.20:41235" → (host, port); port yoksa 0. Geçersizse null (TvInstall'daki AdbWireless.ParseAddress ile aynı).</summary>
    public static (string Host, int Port)? Address(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return null;
        var colon = trimmed.LastIndexOf(':');
        if (colon < 0 || trimmed.Count(c => c == ':') != 1) return IsHost(trimmed) ? (trimmed, 0) : null;
        var host = trimmed[..colon];
        if (!int.TryParse(trimmed[(colon + 1)..], out var port) || port is <= 0 or > 65535 || !IsHost(host)) return null;
        return (host, port);
    }

    private static bool IsHost(string host) => host.Length > 0 && host.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');
}
