namespace ServiceLib.Handler.Fmt;

public class AnytlsFmt : BaseFmt
{
    public static ProfileItem? Resolve(string str, out string msg)
    {
        msg = ResUI.ConfigurationFormatIncorrect;

        var parsedUrl = Utils.TryUri(str);
        if (parsedUrl == null)
        {
            return null;
        }

        ProfileItem item = new()
        {
            ConfigType = EConfigType.Anytls,
            Remarks = parsedUrl.GetComponents(UriComponents.Fragment, UriFormat.Unescaped),
            Address = parsedUrl.IdnHost,
            // The URI scheme makes the port optional and defaults it to 443
            // (https://github.com/anytls/anytls-go/blob/main/docs/uri_scheme.md). Uri.Port answers
            // -1 for an unregistered scheme carrying no port; an explicit ":0" stays 0.
            Port = parsedUrl.Port == -1 ? 443 : parsedUrl.Port,
        };
        var rawUserInfo = Utils.UrlDecode(parsedUrl.UserInfo);
        item.Password = rawUserInfo;

        var query = Utils.ParseQueryString(parsedUrl.Query);
        ResolveUriQuery(query, ref item);

        // SaeidN S10: insecure=1/true and the allow_insecure spelling; AnyTLS is always TLS
        var insecure = GetQueryValue(query, "insecure") ?? GetQueryValue(query, "allow_insecure");
        if (insecure is "1" || string.Equals(insecure, "true", StringComparison.OrdinalIgnoreCase))
        {
            item.AllowInsecure = Global.StringTrue;
        }
        if (item.StreamSecurity.IsNullOrEmpty())
        {
            item.StreamSecurity = Global.StreamSecurity;
        }

        return item;
    }

    public static string? ToUri(ProfileItem? item)
    {
        if (item == null)
        {
            return null;
        }
        var remark = string.Empty;
        if (item.Remarks.IsNotEmpty())
        {
            remark = "#" + Utils.UrlEncode(item.Remarks);
        }
        var pw = item.Password;
        var dicQuery = new Dictionary<string, string>();
        if (item.GetAllowInsecure())
        {
            dicQuery.Add("insecure", "1");
        }
        ToUriQuery(item, Global.None, ref dicQuery);

        return ToUri(EConfigType.Anytls, item.Address, item.Port, pw, dicQuery, remark);
    }
}
