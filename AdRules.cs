namespace L1Browser;

// Small, local network filter. No remote subscriptions or page script injection.
internal static class AdRules
{
    internal static readonly string[] Domains =
    [
        "doubleclick.net", "googlesyndication.com", "googleadservices.com",
        "googletagservices.com", "adservice.google.com", "ads.youtube.com",
        "an.yandex.ru", "yandexadexchange.net", "adfox.ru", "ads.adfox.ru",
        "ad.mail.ru", "target.my.com", "relap.io", "adriver.ru", "admitad.com",
        "adform.net", "adnxs.com", "advertising.com", "adsrvr.org", "ads-twitter.com",
        "ads.linkedin.com", "ads.yahoo.com", "ads.reddit.com", "amazon-adsystem.com",
        "bidswitch.net", "casalemedia.com", "contextweb.com", "criteo.com",
        "criteo.net", "demdex.net", "exoclick.com", "indexexchange.com",
        "lijit.com", "media.net", "mgid.com", "moatads.com", "openx.net",
        "outbrain.com", "popads.net", "pubmatic.com", "quantserve.com",
        "rubiconproject.com", "sharethrough.com", "smartadserver.com", "spotxchange.com",
        "taboola.com", "teads.tv", "tradedoubler.com", "yieldmo.com", "zedo.com"
    ];

    private static readonly HashSet<string> Hosts = new(Domains, StringComparer.OrdinalIgnoreCase);

    internal static bool Matches(BrowserSession session, string page, string resource)
    {
        if (!session.BlockAds || Address.WebUri(page) is not { } site ||
            session.AllowedSites.Contains(site.IdnHost) || Address.WebUri(resource) is not { } target)
            return false;
        var host = target.IdnHost.TrimEnd('.');
        if (host.Equals(site.IdnHost, StringComparison.OrdinalIgnoreCase)) return false;
        while (!Hosts.Contains(host))
        {
            int dot = host.IndexOf('.');
            if (dot < 0) return false;
            host = host[(dot + 1)..];
        }
        return true;
    }
}
