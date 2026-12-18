using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RotoMonster.Core;
using RotoMonster.Data;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace RotoMonster.Pages
{
    public class InjuryRow
    {
        public DisplayPlayer DisplayPlayer { get; set; }
        public PlayerStatus PlayerStatus { get; set; }
        public string Name { get; set; }
        public string TeamCode { get; set; }
        public string PositionCodes { get; set; }
        public string Group { get; set; }
        public string Injury { get; set; }
        public double MinutesAgo { get; set; }
        public double? Own { get; set; }
        public double? Start { get; set; }
        public int Mine { get; set; }
    }

    public class InjuriesModel : RMPageModel
    {
        public Sport Sport { get; set; }
        public List<InjuryRow> Rows { get; set; } = new List<InjuryRow>();
        public bool HasMine { get; set; }
        public PlayerNewsColumnModel News { get; set; } = new PlayerNewsColumnModel();

        public InjuriesModel(IConfiguration config, IRMData db, IRMSharedData sharedDb, UserManager<ApplicationUser> userManager, IHttpContextAccessor contextAccessor, ILogger<PageModel> logger)
            : base(config, db, sharedDb, userManager, contextAccessor, logger)
        {
        }

        public async Task OnGetAsync(int? l)
        {
            InitGet("Injuries");
            ViewData["sport"] = db.Sport.Title;
            Sport = db.Sport;
            var season = db.GetDefaultSeason();

            var leagues = UserId != null ? await db.GetTrackedUserLeaguesAsync(UserId) : new List<UserLeague>();
            var pickedLeague = UserId != null && l.HasValue ? await db.GetUserLeagueAsync(UserId, l.Value) : null;
            var selectedLeague = UserId != null ? await db.SelectUserLeagueAsync(UserId, pickedLeague) : null;
            if (selectedLeague != null)
                SelectedUserLeagueId = selectedLeague.Id;
            HasMine = selectedLeague != null;

            var userLeague = selectedLeague ?? leagues.FirstOrDefault();
            var positions = userLeague != null
                ? db.GetUserLeagueSeasonPlayerPositions(userLeague, season)
                : db.GetPlayerSeasonPositions(db.GetDefaultFantasyProvider(), season);
            var positionsByPlayer = positions.GroupBy(p => p.PlayerId).ToDictionary(g => g.Key, g => g.Select(p => p.Position).Where(p => p != null).ToList());

            var ownership = db.GetAllDefaultOwnershipPlayers(DateTime.UtcNow)
                .GroupBy(o => o.PlayerId).ToDictionary(g => g.Key, g => g.First());

            var statuses = await db.GetActivePlayerStatusesAsync();
            foreach (var ps in statuses.Where(s => s.PlayerStatusType == null || (s.PlayerStatusType.Title ?? "").IndexOf("Goalie", StringComparison.OrdinalIgnoreCase) < 0).GroupBy(s => s.PlayerId).Select(g => g.OrderByDescending(s => s.DateAdded).First()))
            {
                if (ps.PlayerStatusType == null)
                    continue;
                var sp = db.GetSeasonPlayer(ps.PlayerId);
                if (sp == null || sp.Player == null || sp.Team == null)
                    continue;

                var dp = new DisplayPlayer();
                dp.SeasonPlayer = sp;
                dp.Positions = positionsByPlayer.TryGetValue(ps.PlayerId, out var pl) ? pl : new List<Position>();

                string statusTitle = (ps.PlayerStatusType.Title ?? "").Trim().ToLowerInvariant();
                string group = statusTitle == "out" || statusTitle == "inactive" ? "out"
                    : statusTitle == "injured" ? "injured"
                    : statusTitle == "out for season" ? "season"
                    : statusTitle == "doubtful" ? "doubtful"
                    : statusTitle == "questionable" ? "questionable"
                    : statusTitle == "probable" ? "probable"
                    : "other";

                ownership.TryGetValue(ps.PlayerId, out var op);

                Rows.Add(new InjuryRow
                {
                    DisplayPlayer = dp,
                    PlayerStatus = ps,
                    Name = (sp.Player.FirstName + " " + sp.Player.LastName).Trim(),
                    TeamCode = sp.Team.Code,
                    PositionCodes = string.Join(" ", dp.Positions.Select(p => (p.Abbreviation ?? "").Trim().ToLowerInvariant())),
                    Group = group,
                    Injury = CleanInjury(ps.Subject, ps.Comment, ps.PlayerStatusType.Title),
                    MinutesAgo = ps.TimeSince.TotalMinutes,
                    Own = op != null ? op.OwnershipPercent : (double?)null,
                    Start = op != null ? op.ActivePercent : (double?)null,
                    Mine = 0
                });
            }

            if (selectedLeague != null && Rows.Count > 0)
            {
                await db.FillDisplayPlayerUserLeagueTeamsAsync(selectedLeague, Rows.Select(r => r.DisplayPlayer).ToList());
                foreach (var r in Rows)
                    r.Mine = r.DisplayPlayer.IsMyPlayer ? (r.DisplayPlayer.IsActive ? 2 : 1) : 0;
            }

            var leagueOwn = await PlayerNewsCards.LeagueOwnershipAsync(db, UserId, Rows.Select(r => r.PlayerStatus.PlayerId));
            foreach (var r in Rows)
                if (r.Mine == 0 && PlayerNewsCards.OwnsAny(leagueOwn, r.PlayerStatus.PlayerId))
                    r.Mine = 1;
            HasMine = HasMine || leagues.Count > 0;

            Rows = Rows.OrderBy(r => r.MinutesAgo).ThenByDescending(r => r.Own ?? -1).ToList();

            var dark = ((RotoMonster.Data.UserSettingsService)HttpContext.RequestServices.GetService(typeof(RotoMonster.Data.UserSettingsService))).Get("monster-theme") == "dark";
            News.Strip = true;
            News.SeeAllUrl = Url.Content("~/News");
            foreach (var r in Rows.OrderBy(r => r.MinutesAgo).Take(40))
            {
                var card = PlayerNewsCards.WithLeagues(PlayerNewsCards.FromStatus(r.PlayerStatus, r.DisplayPlayer, db.Sport, r.Own, r.Mine > 0, dark), leagueOwn, r.PlayerStatus.PlayerId);
                News.Cards.Add(card);
                News.Own[card.NewsId] = r.Own ?? -1;
            }
        }

        private static string CleanInjury(string subject, string comment, string typeTitle)
        {
            var s = (subject ?? "").Trim();
            if (s.Length == 0 || s.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            {
                var c = (comment ?? "").Trim();
                var tt = (typeTitle ?? "").Trim();
                if (tt.Length > 0 && c.StartsWith(tt + " - ", StringComparison.OrdinalIgnoreCase))
                    c = c.Substring(tt.Length + 3).Trim();
                if (c.Length == 0 || c.Equals("unknown", StringComparison.OrdinalIgnoreCase))
                    return "\u2014";
                if (c.Equals("b2b", StringComparison.OrdinalIgnoreCase))
                    return "Back-to-back";
                return char.ToUpperInvariant(c[0]) + c.Substring(1);
            }
            return string.Join("/", s.Split('/').Select(p => p.Trim()).Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p.Substring(1)));
        }
    }
}
