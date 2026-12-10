namespace RotoMonster.Core
{
    public static class SiteBrand
    {
        public static string Sport { get; set; } = "";

        public static string Name(string sport = null)
        {
            string s = (sport ?? Sport ?? "").Trim().ToUpper();
            switch (s)
            {
                case "NFL": return "Football Monster";
                case "NHL": return "Hockey Monster";
                default: return ("RotoMonster " + s).Trim();
            }
        }
    }
}
