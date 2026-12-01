// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Text;

public static class UrlCleaner
{
    private static readonly HashSet<string> Exact = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "gclsrc", "dclid", "gbraid", "wbraid", "msclkid", "mc_cid", "mc_eid", "igshid",
        "igsh", "si", "ref_src", "ref_url", "_hsenc", "_hsmi", "yclid", "twclid", "ttclid", "spm",
        "mkt_tok", "vero_id", "oly_enc_id", "oly_anon_id", "rb_clickid", "s_cid", "_ga", "_gl",
    };

    private static readonly string[] Prefixes = ["utm_", "pk_", "hsa_"];

    public static bool IsTracking(string name) =>
        Exact.Contains(name) || Prefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>Cleans text only when the whole (trimmed) text is one http(s) URL with tracking params.</summary>
    public static bool TryClean(string text, out string cleaned)
    {
        cleaned = text;
        var trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed.Any(char.IsWhiteSpace)) return false;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;

        int q = trimmed.IndexOf('?');
        if (q < 0) return false;
        int hash = trimmed.IndexOf('#', q);
        string head = trimmed[..q];
        string query = hash < 0 ? trimmed[(q + 1)..] : trimmed[(q + 1)..hash];
        string fragment = hash < 0 ? "" : trimmed[hash..];

        var parts = query.Split('&', StringSplitOptions.RemoveEmptyEntries);
        var kept = parts.Where(p => !IsTracking(Uri.UnescapeDataString(p.Split('=', 2)[0]))).ToArray();
        if (kept.Length == parts.Length) return false;

        cleaned = head + (kept.Length > 0 ? "?" + string.Join('&', kept) : "") + fragment;
        return true;
    }
}
