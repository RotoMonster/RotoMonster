using Microsoft.EntityFrameworkCore;
using RotoMonster.Core;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RotoMonster.Data
{
    public class GameDayCandidate
    {
        public int PlayerId { get; set; }
        public int? TeamId { get; set; }
        public int GameId { get; set; }
        public string Status { get; set; }
        public string Opponent { get; set; }
    }

    public class GameDayResult
    {
        public int Candidates { get; set; }
        public int Active { get; set; }
        public int Inactive { get; set; }
        public int Unchanged { get; set; }
        public int Cleared { get; set; }
        public InjuryResolveResult Resolved { get; set; }
    }

    public partial interface IRMData
    {
        GameDayResult ApplyGameDayStatuses(List<GameDayCandidate> candidates);
        List<KeyValuePair<int, string>> GetUndeterminedPlayerTeams();
    }

    public partial class RMSqlData
    {
        public const string GameDayProviderName = "Gameday";

        private static readonly HashSet<string> GameDayUndetermined = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Questionable", "Doubtful", "Probable" };
        private static readonly HashSet<string> GameDayAlreadyOut = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Out", "Out for season", "Injured", "Suspended", "Inactive" };

        public List<KeyValuePair<int, string>> GetUndeterminedPlayerTeams()
        {
            var latest = db.PlayerStatuses.AsNoTracking()
                .Include(s => s.PlayerStatusType)
                .Where(s => s.IsActive)
                .ToList()
                .GroupBy(s => s.PlayerId)
                .Select(g => g.OrderByDescending(s => s.DateAdded).First())
                .Where(s => GameDayUndetermined.Contains(s.PlayerStatusType?.Title ?? ""))
                .ToList();

            var result = new List<KeyValuePair<int, string>>();
            foreach (var s in latest)
            {
                var sp = GetSeasonPlayer(s.PlayerId);
                if (sp?.Team?.Code != null)
                    result.Add(new KeyValuePair<int, string>(s.PlayerId, NormalizeTeamCode(sp.Team.Code)));
            }
            return result;
        }

        public GameDayResult ApplyGameDayStatuses(List<GameDayCandidate> candidates)
        {
            var result = new GameDayResult { Candidates = candidates.Count };
            var now = DateTime.UtcNow;
            now = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);

            var provider = db.FantasyProviders.FirstOrDefault(p => p.Name == GameDayProviderName);
            if (provider == null)
            {
                provider = new FantasyProvider { Name = GameDayProviderName, Url = "https://www.nfl.com", DisplayOrder = 101, UseForStatuses = true };
                db.FantasyProviders.Add(provider);
                db.SaveChanges();
            }

            var activeType = db.PlayerStatusTypes.AsNoTracking().FirstOrDefault(t => t.Title == "Active");
            var inactiveType = db.PlayerStatusTypes.AsNoTracking().FirstOrDefault(t => t.Title == "Inactive");
            if (activeType == null || inactiveType == null)
                throw new InvalidOperationException("PlayerStatusTypes needs Active and Inactive rows.");

            var touched = new HashSet<int>();

            var stale = db.PlayerInjuries.Where(i => i.FantasyProviderId == provider.Id && i.UpdateDate < now.AddHours(-30)).ToList();
            foreach (var s in stale)
            {
                touched.Add(s.PlayerId);
                db.PlayerInjuries.Remove(s);
                result.Cleared++;
            }

            var ids = candidates.Select(c => c.PlayerId).Distinct().ToList();
            var current = db.PlayerStatuses.AsNoTracking()
                .Include(s => s.PlayerStatusType)
                .Where(s => s.IsActive && ids.Contains(s.PlayerId))
                .ToList()
                .GroupBy(s => s.PlayerId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.DateAdded).First());

            var gameInjuries = new Dictionary<int, PlayerInjury>();

            foreach (var c in candidates.GroupBy(c => c.PlayerId).Select(g => g.First()))
            {
                current.TryGetValue(c.PlayerId, out var cur);
                var curTitle = cur?.PlayerStatusType?.Title ?? "";
                var status = (c.Status ?? "").Trim();

                PlayerStatusType type = null;
                if (status.Equals("Out", StringComparison.OrdinalIgnoreCase))
                {
                    if (!GameDayAlreadyOut.Contains(curTitle)) type = inactiveType;
                }
                else if (GameDayUndetermined.Contains(status))
                {
                    if (GameDayUndetermined.Contains(curTitle)) type = activeType;
                }

                var pid = "gd-" + c.GameId + "-" + c.PlayerId;
                var existing = db.PlayerInjuries.FirstOrDefault(i => i.FantasyProviderId == provider.Id && i.ProviderInjuryId == pid);

                if (type == null || (existing != null && existing.PlayerStatusTypeId == type.Id))
                {
                    result.Unchanged++;
                    continue;
                }

                var injury = existing ?? new PlayerInjury { FantasyProviderId = provider.Id, ProviderInjuryId = pid, PlayerId = c.PlayerId, StartDate = now };
                injury.TeamId = c.TeamId;
                injury.DownloadDate = now;
                injury.UpdateDate = now;
                injury.PlayerStatusTypeId = type.Id;
                injury.PlayerStatus = type.Title;
                injury.InjuryStatus = type.Title;
                injury.Description = type.Title;
                injury.Comment = type.Title + " for today's game " + c.Opponent;
                injury.Source = "Game day inactives";
                injury.SourceUrl = null;
                injury.EstimatedReturnDate = null;
                injury.NewsLevel = cur?.NewsLevel;
                if (existing == null) db.PlayerInjuries.Add(injury);

                gameInjuries[c.PlayerId] = injury;
                touched.Add(c.PlayerId);
                if (type.Id == activeType.Id) result.Active++; else result.Inactive++;
            }

            db.SaveChanges();

            if (touched.Count > 0)
                result.Resolved = ResolvePlayerStatuses(touched.ToList(), false);

            var gameByPlayer = candidates.GroupBy(c => c.PlayerId).ToDictionary(g => g.Key, g => g.First().GameId);
            foreach (var inj in gameInjuries.Values)
            {
                var status = db.PlayerStatuses.FirstOrDefault(s => s.PlayerInjuryId == inj.Id && s.IsActive);
                if (status != null && gameByPlayer.TryGetValue(inj.PlayerId, out var gid))
                    status.GameId = gid;
            }
            db.SaveChanges();

            return result;
        }
    }
}
