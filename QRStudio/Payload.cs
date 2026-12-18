using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace QRStudio;

public static partial class Payload
{
    public static string NormalizeUrl(string value)
    {
        value = value.Trim();
        if (value.Length == 0) throw new ArgumentException("请输入网址。");
        if (value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new ArgumentException("网址不能包含空格，请用 %20 表示空格。");
        if (!value.Contains("://"))
        {
            if (Regex.IsMatch(value, @"^[A-Za-z][A-Za-z0-9+.-]*:") &&
                !Regex.IsMatch(value, @"^[^/?#:]+:\d+(?:[/?#]|$)"))
                throw new ArgumentException("请使用 http:// 或 https:// 网址。");
            value = "https://" + value;
        }
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && uri.Scheme != "http") || string.IsNullOrEmpty(uri.Host) ||
            Uri.CheckHostName(uri.IdnHost) == UriHostNameType.Unknown)
            throw new ArgumentException("请输入有效网址，例如 https://example.com。");
        return value;
    }

    private static string Phone(string value)
    {
        value = Regex.Replace(value, @"[\s().-]", "");
        if (!Regex.IsMatch(value, @"^\+?[0-9]{3,20}$")) throw new ArgumentException("请输入有效电话号码，可包含国家区号。");
        return value;
    }
    private static string Email(string value)
    {
        value = value.Trim();
        if (!Regex.IsMatch(value, @"^[^@\s<>]+@[^@\s<>]+\.[^@\s<>]+$")) throw new ArgumentException("请输入有效邮箱地址。");
        return value;
    }
    private static string WifiEscape(string value) => Regex.Replace(value, "([\\\\;,:\"])", @"\$1");
    private static string VCardEscape(string value) => value.Replace("\\", "\\\\")
        .ReplaceLineEndings("\n").Replace("\n", @"\n").Replace(";", @"\;").Replace(",", @"\,");
    private static string Fold(string value)
    {
        var b = new StringBuilder();
        var length = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (length + rune.Utf8SequenceLength > 75) { b.Append("\r\n "); length = 1; }
            b.Append(rune); length += rune.Utf8SequenceLength;
        }
        return b.ToString();
    }
    public static string Build(Options o)
    {
        switch (o.ContentType)
        {
            case "URL": return NormalizeUrl(o.Url);
            case "Text":
                if (string.IsNullOrWhiteSpace(o.Text)) throw new ArgumentException("请输入二维码文本。");
                return o.Text;
            case "Wi-Fi":
                if (o.WifiSsid.Length == 0) throw new ArgumentException("请输入 Wi-Fi 名称（SSID）。");
                if (o.WifiSecurity is not ("WPA" or "WEP" or "nopass")) throw new ArgumentException("请选择有效的 Wi-Fi 加密类型。");
                if (o.WifiSecurity != "nopass" && o.WifiPassword.Length == 0) throw new ArgumentException("请输入 Wi-Fi 密码，或选择开放网络。");
                return $"WIFI:T:{o.WifiSecurity};S:{WifiEscape(o.WifiSsid)};P:{(o.WifiSecurity == "nopass" ? "" : WifiEscape(o.WifiPassword))};H:{o.WifiHidden.ToString().ToLowerInvariant()};;";
            case "Phone": return "tel:" + Phone(o.Phone);
            case "Email":
                var address = Email(o.EmailTo);
                if (o.EmailSubject.IndexOfAny(['\r', '\n']) >= 0) throw new ArgumentException("邮件主题只能占一行。");
                var query = new List<string>();
                if (o.EmailSubject.Length > 0) query.Add("subject=" + Uri.EscapeDataString(o.EmailSubject));
                if (o.EmailBody.Length > 0) query.Add("body=" + Uri.EscapeDataString(o.EmailBody.ReplaceLineEndings("\r\n")));
                return "mailto:" + Uri.EscapeDataString(address).Replace("%40", "@").Replace("%2B", "+") +
                    (query.Count > 0 ? "?" + string.Join("&", query) : "");
            case "Contact":
                if (string.IsNullOrWhiteSpace(o.ContactName)) throw new ArgumentException("请输入联系人姓名。");
                var name = VCardEscape(o.ContactName.Trim());
                var lines = new List<string> { "BEGIN:VCARD", "VERSION:3.0", "FN:" + name, "N:;" + name + ";;;" };
                if (!string.IsNullOrWhiteSpace(o.ContactPhone)) lines.Add("TEL;TYPE=CELL:" + Phone(o.ContactPhone));
                if (!string.IsNullOrWhiteSpace(o.ContactEmail)) lines.Add("EMAIL:" + VCardEscape(Email(o.ContactEmail)));
                if (o.ContactOrganization.Length > 0) lines.Add("ORG:" + VCardEscape(o.ContactOrganization));
                if (o.ContactAddress.Length > 0) lines.Add("ADR:;;" + VCardEscape(o.ContactAddress) + ";;;;");
                if (!string.IsNullOrWhiteSpace(o.ContactUrl)) lines.Add("URL:" + VCardEscape(NormalizeUrl(o.ContactUrl)));
                lines.Add("END:VCARD");
                return string.Join("\r\n", lines.Select(Fold)) + "\r\n";
            default: throw new ArgumentException("请选择有效的二维码内容类型。");
        }
    }
}
