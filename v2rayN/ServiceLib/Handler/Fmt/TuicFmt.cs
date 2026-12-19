namespace ServiceLib.Handler.Fmt;

public class TuicFmt : BaseFmt
{
    public static ProfileItem? Resolve(string str, out string msg)
    {
        msg = ResUI.ConfigurationFormatIncorrect;

        ProfileItem item = new()
        {
            ConfigType = EConfigType.TUIC
        };

        var url = Utils.TryUri(str);
        if (url == null)
        {
            return null;
        }

        item.Address = url.IdnHost;
        // SaeidN S10: a tuic:// link may omit the port (443, as AnyTLS/Naive);
        // Uri.Port answers -1 then, an explicit ":0" stays 0.
        item.Port = url.Port == -1 ? 443 : url.Port;
        item.Remarks = url.GetComponents(UriComponents.Fragment, UriFormat.Unescaped);
        var rawUserInfo = Utils.UrlDecode(url.UserInfo);
        var userInfoParts = rawUserInfo.Split(new[] { ':' }, 2);
        if (userInfoParts.Length == 2)
        {
            item.Username = userInfoParts.First();
            item.Password = userInfoParts.Last();
        }

        var query = Utils.ParseQueryString(url.Query);
        ResolveUriQuery(query, ref item);
        // SaeidN S10: Hiddify-panel links spell it allow_insecure=0/1, some
        // generators use insecure=true; TUIC is always TLS, and its ALPN is h3.
        if (IsTrue(GetQueryValue(query, "allow_insecure")) || IsTrue(GetQueryValue(query, "insecure")))
        {
            item.AllowInsecure = Global.StringTrue;
        }
        if (item.StreamSecurity.IsNullOrEmpty())
        {
            item.StreamSecurity = Global.StreamSecurity;
        }
        if (item.Alpn.IsNullOrEmpty())
        {
            item.Alpn = "h3";
        }
        var udpRelayMode = GetQueryValue(query, "udp_relay_mode");
        item.SetProtocolExtra(item.GetProtocolExtra() with
        {
            CongestionControl = GetQueryValue(query, "congestion_control"),
            TuicUdpRelayMode = udpRelayMode is "native" or "quic" ? udpRelayMode : null,
            TuicZeroRtt = IsTrue(GetQueryValue(query, "zero_rtt_handshake"))
                || IsTrue(GetQueryValue(query, "reduce_rtt")) ? true : null,
        });

        return item;
    }

    private static bool IsTrue(string? value)
    {
        return value is "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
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

        var dicQuery = new Dictionary<string, string>();
        ToUriQueryLite(item, ref dicQuery);
        if (item.GetAllowInsecure())
        {
            dicQuery.Add("allow_insecure", "1");
        }
        var extra = item.GetProtocolExtra();
        if (!extra.CongestionControl.IsNullOrEmpty())
        {
            dicQuery.Add("congestion_control", extra.CongestionControl);
        }
        if (!extra.TuicUdpRelayMode.IsNullOrEmpty())
        {
            dicQuery.Add("udp_relay_mode", extra.TuicUdpRelayMode);
        }
        if (extra.TuicZeroRtt == true)
        {
            dicQuery.Add("zero_rtt_handshake", "1");
        }

        return ToUri(EConfigType.TUIC, item.Address, item.Port, $"{item.Username ?? ""}:{item.Password}", dicQuery, remark);
    }
}
