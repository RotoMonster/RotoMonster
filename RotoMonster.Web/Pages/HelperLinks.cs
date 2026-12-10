using System;
using Microsoft.AspNetCore.Mvc;
using RotoMonster.Core;

namespace RotoMonster.Pages
{
    public static class HelperLinks
    {
        public static string Href(IUrlHelper url, Helper helper, PlayerType playerType, string sport)
        {
            string href = helper.GetPlayerTypeUrl(helper.Url, playerType) ?? "";
            if (href.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return href;

            string prefix = "/" + (sport ?? "").Trim().ToLower() + "/";
            if (prefix.Length > 2 && href.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                href = href.Substring(prefix.Length - 1);

            return href.StartsWith("/") ? url.Content("~" + href) : href;
        }
    }
}
