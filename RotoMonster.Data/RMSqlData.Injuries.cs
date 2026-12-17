using Microsoft.EntityFrameworkCore;
using RotoMonster.Core;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RotoMonster.Data
{
    public class InjuryImportResult
    {
        public string Provider { get; set; }
        public int Incoming { get; set; }
        public int Added { get; set; }
        public int Updated { get; set; }
        public int Removed { get; set; }
    }

    public class InjuryResolveResult
    {
        public int ManualRemoved { get; set; }
        public int StatusesAdded { get; set; }
        public int StatusesDeactivated { get; set; }
        public int OlderStatusesKept { get; set; }
        public int DuplicatesDeleted { get; set; }
    }

    public partial interface IRMData
    {
        InjuryImportResult ImportProviderInjuries(FantasyProvider provider, List<PlayerInjury> incoming);
        InjuryResolveResult ResolvePlayerStatuses(List<int> playerIds, bool resetStatuses);
        PlayerInjury AddManualInjury(PlayerInjury injury, int? gameId);
        int? FindPlayerIdByNameAndTeam(string fullName, string teamCode);
        List<string> GetActualPositionAbbreviations();
    }

    public partial class RMSqlData
    {
        public const string ManualInjuryProviderName = "RotoMonster";

        private static readonly HashSet<string> NameSuffixes = new HashSet<string> { "jr", "sr", "ii", "iii", "iv", "v" };

        private static string NormalizePlayerName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            var chars = name.ToLowerInvariant().Select(c => char.IsLetter(c) || c == ' ' ? c : (c == '-' ? ' ' : '\0')).Where(c => c != '\0').ToArray();
            var parts = new string(chars).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(w => !NameSuffixes.Contains(w));
            return string.Join(" ", parts);
        }

        private static string NormalizeTeamCode(string code)
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            if (c == "WSH") return "WAS";
            if (c == "JAX") return "JAC";
            return c;
        }

        public List<string> GetActualPositionAbbreviations()
        {
            return db.Positions.AsNoTracking()
                .Where(p => p.IsActualPosition && p.Abbreviation != null)
                .Select(p => p.Abbreviation.Trim())
                .ToList();
        }

        public int? FindPlayerIdByNameAndTeam(string fullName, string teamCode)
        {
            var key = NormalizePlayerName(fullName);
            if (key.Length == 0) return null;

            const string cacheId = "PlayerNameIndex";
            Dictionary<string, List<int>> index;
            if (CacheItemExists(cacheId))
            {
                index = (Dictionary<string, List<int>>)GetCacheItem(cacheId);
            }
            else
            {
                index = db.Players.AsNoTracking()
                    .Select(p => new { p.Id, p.FirstName, p.LastName })
                    .ToList()
                    .GroupBy(p => NormalizePlayerName((p.FirstName ?? "") + " " + (p.LastName ?? "")))
                    .Where(g => g.Key.Length > 0)
                    .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToList());
                AddCacheItem(cacheId, index);
            }

            if (!index.TryGetValue(key, out var ids)) return null;

            var team = NormalizeTeamCode(teamCode);
            var current = ids.Select(id => GetSeasonPlayer(id)).Where(sp => sp != null).ToList();
            var onTeam = current.Where(sp => sp.Team != null && NormalizeTeamCode(sp.Team.Code) == team).ToList();
            if (onTeam.Count == 1) return onTeam[0].PlayerId;
            if (onTeam.Count == 0 && current.Count == 1) return current[0].PlayerId;
            return null;
        }

        private PlayerStatusType StatusTypeFor(string name, Dictionary<string, PlayerStatusType> cache)
        {
            var key = name ?? "";
            if (!cache.TryGetValue(key, out var type))
            {
                type = GetPlayerStatusTypeByName(key);
                cache[key] = type;
            }
            return type;
        }

        public InjuryImportResult ImportProviderInjuries(FantasyProvider provider, List<PlayerInjury> incoming)
        {
            var result = new InjuryImportResult { Provider = provider.Name };
            var now = DateTime.UtcNow;
            var types = new Dictionary<string, PlayerStatusType>(StringComparer.OrdinalIgnoreCase);

            incoming = incoming
                .Where(i => !string.IsNullOrEmpty(i.ProviderInjuryId))
                .GroupBy(i => i.ProviderInjuryId)
                .Select(g => g.First())
                .ToList();
            result.Incoming = incoming.Count;

            foreach (var inj in incoming)
            {
                var type = StatusTypeFor(inj.PlayerStatus, types);
                inj.ProviderPlayerStatusTypeId = type?.Id;
                if (inj.AiPlayerStatusTypeId.HasValue)
                {
                    var aiId = inj.AiPlayerStatusTypeId.Value;
                    var aiType = types.Values.FirstOrDefault(t => t != null && t.Id == aiId) ?? db.PlayerStatusTypes.AsNoTracking().FirstOrDefault(t => t.Id == aiId);
                    if (aiType != null)
                    {
                        types["#" + aiId] = aiType;
                        type = aiType;
                    }
                }
                inj.PlayerStatusTypeId = type?.Id;
                inj.InjuryStatus = type?.Title;
                if (type?.UsesDate != true)
                    inj.EstimatedReturnDate = null;
            }

            var existing = db.PlayerInjuries.Where(i => i.FantasyProviderId == provider.Id).ToList();
            var byId = existing
                .Where(i => !string.IsNullOrEmpty(i.ProviderInjuryId))
                .GroupBy(i => i.ProviderInjuryId)
                .ToDictionary(g => g.Key, g => g.First());
            var keep = new HashSet<int>();

            foreach (var inj in incoming)
            {
                if (byId.TryGetValue(inj.ProviderInjuryId, out var old))
                {
                    keep.Add(old.Id);
                    if (old.PlayerId != inj.PlayerId
                        || old.TeamId != inj.TeamId
                        || old.PlayerStatus != inj.PlayerStatus
                        || old.InjuryStatus != inj.InjuryStatus
                        || old.PlayerStatusTypeId != inj.PlayerStatusTypeId
                        || old.Comment != inj.Comment
                        || old.Description != inj.Description
                        || old.EstimatedReturnDate != inj.EstimatedReturnDate
                        || old.UpdateDate != inj.UpdateDate)
                    {
                        old.PlayerId = inj.PlayerId;
                        old.TeamId = inj.TeamId;
                        old.PlayerStatus = inj.PlayerStatus;
                        old.InjuryStatus = inj.InjuryStatus;
                        old.PlayerStatusTypeId = inj.PlayerStatusTypeId;
                        old.Comment = inj.Comment;
                        old.Description = inj.Description;
                        old.EstimatedReturnDate = inj.EstimatedReturnDate;
                        old.UpdateDate = inj.UpdateDate;
                        old.NewsLevel = inj.NewsLevel;
                        old.ProviderPlayerStatusTypeId = inj.ProviderPlayerStatusTypeId;
                        old.AiPlayerStatusTypeId = inj.AiPlayerStatusTypeId;
                        old.AiCost = inj.AiCost;
                        old.DownloadDate = now;
                        result.Updated++;
                    }
                }
                else
                {
                    inj.FantasyProviderId = provider.Id;
                    inj.Source = provider.Name;
                    inj.DownloadDate = now;
                    if (inj.StartDate == null)
                        inj.StartDate = inj.UpdateDate;
                    db.PlayerInjuries.Add(inj);
                    result.Added++;
                }
            }

            foreach (var old in existing.Where(i => !keep.Contains(i.Id)))
            {
                db.PlayerInjuries.Remove(old);
                result.Removed++;
            }

            db.SaveChanges();
            return result;
        }

        public PlayerInjury AddManualInjury(PlayerInjury injury, int? gameId)
        {
            var provider = db.FantasyProviders.AsNoTracking().FirstOrDefault(p => p.Name == ManualInjuryProviderName);
            if (provider == null)
                throw new InvalidOperationException("FantasyProviders has no " + ManualInjuryProviderName + " row.");

            var now = DateTime.UtcNow;
            now = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);

            injury.FantasyProviderId = provider.Id;
            injury.ProviderInjuryId = null;
            injury.DownloadDate = now;
            injury.StartDate = now;
            injury.UpdateDate = now;
            if (injury.PlayerStatusTypeId == null)
            {
                var type = GetPlayerStatusTypeByName(injury.PlayerStatus ?? "");
                injury.PlayerStatusTypeId = type?.Id;
                injury.InjuryStatus = type?.Title;
            }
            var statusType = db.PlayerStatusTypes.AsNoTracking().FirstOrDefault(t => t.Id == injury.PlayerStatusTypeId);
            if (statusType?.UsesDate != true)
                injury.EstimatedReturnDate = null;

            db.PlayerInjuries.Add(injury);
            db.SaveChanges();

            ResolvePlayerStatuses(new List<int> { injury.PlayerId }, false);

            if (gameId.HasValue)
            {
                var status = db.PlayerStatuses.FirstOrDefault(s => s.PlayerInjuryId == injury.Id && s.IsActive);
                if (status != null)
                {
                    status.GameId = gameId;
                    db.SaveChanges();
                }
            }

            return injury;
        }

        public InjuryResolveResult ResolvePlayerStatuses(List<int> playerIds, bool resetStatuses)
        {
            var result = new InjuryResolveResult();
            var now = DateTime.UtcNow;
            var only = playerIds == null ? null : new HashSet<int>(playerIds);
            var types = new Dictionary<string, PlayerStatusType>(StringComparer.OrdinalIgnoreCase);

            var providers = db.FantasyProviders.AsNoTracking().ToList();
            var enabled = new HashSet<int>(providers.Where(p => p.UseForStatuses).Select(p => p.Id));
            var manualId = providers.Where(p => p.Name == ManualInjuryProviderName).Select(p => (int?)p.Id).FirstOrDefault();
            var providerNames = new HashSet<string>(providers.Select(p => p.Name ?? ""), StringComparer.OrdinalIgnoreCase);

            var injuries = db.PlayerInjuries
                .Where(i => i.FantasyProviderId != null)
                .ToList()
                .Where(i => enabled.Contains(i.FantasyProviderId.Value) && (only == null || only.Contains(i.PlayerId)))
                .ToList();

            if (manualId != null)
            {
                var newestProvider = injuries
                    .Where(i => i.FantasyProviderId != manualId)
                    .GroupBy(i => i.PlayerId)
                    .ToDictionary(g => g.Key, g => g.Max(i => i.UpdateDate ?? DateTime.MinValue));
                foreach (var manual in injuries.Where(i => i.FantasyProviderId == manualId).ToList())
                {
                    if (newestProvider.TryGetValue(manual.PlayerId, out var d) && (manual.UpdateDate ?? DateTime.MinValue) < d)
                    {
                        db.PlayerInjuries.Remove(manual);
                        injuries.Remove(manual);
                        result.ManualRemoved++;
                    }
                }
            }

            var latest = injuries
                .GroupBy(i => i.PlayerId)
                .ToDictionary(g => g.Key, g => g
                    .OrderByDescending(i => i.UpdateDate ?? DateTime.MinValue)
                    .ThenByDescending(i => i.FantasyProviderId == manualId)
                    .ThenByDescending(i => i.Id)
                    .First());

            var active = db.PlayerStatuses.Where(ps => ps.IsActive).ToList()
                .Where(ps => only == null || only.Contains(ps.PlayerId))
                .ToList();

            if (resetStatuses)
            {
                foreach (var s in active)
                {
                    s.IsActive = false;
                    s.DateDeactivated = now;
                    result.StatusesDeactivated++;
                }
                active = new List<PlayerStatus>();
            }

            var activeByPlayer = active.GroupBy(s => s.PlayerId).ToDictionary(g => g.Key, g => g.ToList());
            var players = new HashSet<int>(latest.Keys.Concat(activeByPlayer.Keys));

            foreach (var playerId in players)
            {
                latest.TryGetValue(playerId, out var inj);
                if (!activeByPlayer.TryGetValue(playerId, out var statuses))
                    statuses = new List<PlayerStatus>();

                var fromInjuries = statuses.Where(s => s.PlayerInjuryId != null || providerNames.Contains(s.Source ?? "")).ToList();
                var older = statuses.Except(fromInjuries).OrderByDescending(s => s.DateAdded).FirstOrDefault();
                var injDate = inj?.UpdateDate ?? DateTime.MinValue;

                if (older != null && (inj == null || older.DateAdded > injDate))
                {
                    foreach (var s in statuses.Where(s => s != older))
                    {
                        s.IsActive = false;
                        s.DateDeactivated = now;
                        result.StatusesDeactivated++;
                    }
                    result.OlderStatusesKept++;
                    continue;
                }

                if (inj == null)
                {
                    foreach (var s in statuses)
                    {
                        s.IsActive = false;
                        s.DateDeactivated = now;
                        result.StatusesDeactivated++;
                    }
                    continue;
                }

                var typeId = inj.PlayerStatusTypeId ?? StatusTypeFor(inj.PlayerStatus, types)?.Id ?? 0;

                var match = statuses.FirstOrDefault(s =>
                    s.PlayerInjuryId == inj.Id
                    && s.DateAdded == injDate
                    && s.PlayerStatusTypeId == typeId
                    && s.Comment == inj.Comment
                    && s.Subject == inj.Description
                    && s.EstimatedReturnDate == inj.EstimatedReturnDate
                    && s.NewsLevel == inj.NewsLevel
                    && s.PlayerStatusTagTypeId == inj.PlayerStatusTagTypeId);

                foreach (var s in statuses.Where(s => s != match))
                {
                    s.IsActive = false;
                    s.DateDeactivated = now;
                    result.StatusesDeactivated++;

                    var nothingChanged = s.PlayerStatusTypeId == typeId
                        && s.Comment == inj.Comment
                        && s.Subject == inj.Description
                        && s.EstimatedReturnDate == inj.EstimatedReturnDate
                        && s.PlayerStatusTagTypeId == inj.PlayerStatusTagTypeId;
                    if (match == null && fromInjuries.Contains(s) && nothingChanged)
                    {
                        s.DateDeleted = now;
                        result.DuplicatesDeleted++;
                    }
                }

                if (match == null)
                {
                    db.PlayerStatuses.Add(new PlayerStatus
                    {
                        PlayerId = playerId,
                        PlayerInjuryId = inj.Id,
                        PlayerStatusTypeId = typeId,
                        PlayerStatusTagTypeId = inj.PlayerStatusTagTypeId,
                        Subject = inj.Description,
                        Comment = inj.Comment,
                        EstimatedReturnDate = inj.EstimatedReturnDate,
                        NewsLevel = inj.NewsLevel,
                        DateAdded = injDate,
                        IsActive = true,
                        Source = inj.Source,
                        SourceUrl = inj.SourceUrl,
                        OwningUserId = inj.OwningUserId
                    });
                    result.StatusesAdded++;
                }
            }

            db.SaveChanges();
            return result;
        }
    }
}
