using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RotoMonster.Core;
using RotoMonster.Data;

namespace RotoMonster.Api
{
    [Route("api/injuries")]
    [ApiController]
    public class InjuriesController : ControllerBase
    {
        public const string EspnProviderName = "ESPN";

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static readonly Regex AthleteIdRegex = new Regex(@"/id/(\d+)", RegexOptions.Compiled);

        private readonly IRMData _data;
        private readonly IConfiguration _config;
        private readonly ILogger<InjuriesController> _logger;
        private readonly AdminTaskService _tasks;

        public InjuriesController(IRMData data, AdminTaskService tasks, IConfiguration config, ILogger<InjuriesController> logger)
        {
            _data = data;
            _config = config;
            _logger = logger;
            _tasks = tasks;
        }

        [HttpPost("espn")]
        public async Task<IActionResult> Espn([FromQuery] bool reset = false)
        {
            if (!IsAuthorized()) return Unauthorized();
            if (!await Gate.WaitAsync(0)) return Ok(new { skipped = "already running" });

            try
            {
                var path = EspnPath(_data.Sport);
                if (path == null) return BadRequest(new { error = "no ESPN injuries feed for this sport" });

                var json = await Http.GetStringAsync("https://site.api.espn.com/apis/site/v2/sports/" + path + "/injuries");

                var provider = _data.GetFantasyProvider(EspnProviderName);
                if (provider == null) return StatusCode(500, new { error = "no ESPN row in FantasyProviders" });
                var playerMap = _data.GetFantasyProviderPlayers(provider)
                    .Where(p => !string.IsNullOrWhiteSpace(p.ProviderId))
                    .GroupBy(p => p.ProviderId.Trim())
                    .ToDictionary(g => g.Key, g => g.First().PlayerId);

                var incoming = new List<PlayerInjury>();
                var longComments = new Dictionary<string, string>();
                var unmatched = new List<string>();
                var positions = new HashSet<string>(_data.GetActualPositionAbbreviations(), StringComparer.OrdinalIgnoreCase);
                var unmatchedTasks = new List<AdminTask>();
                int otherPositions = 0;
                int feedCount = 0, healthyCount = 0, matchedByName = 0;

                using (var doc = JsonDocument.Parse(json))
                {
                    if (!doc.RootElement.TryGetProperty("injuries", out var teams) || teams.ValueKind != JsonValueKind.Array)
                        return StatusCode(502, new { error = "unexpected ESPN response" });

                    foreach (var team in teams.EnumerateArray())
                    {
                        if (!team.TryGetProperty("injuries", out var list) || list.ValueKind != JsonValueKind.Array)
                            continue;

                        foreach (var e in list.EnumerateArray())
                        {
                            feedCount++;
                            var status = Str(e, "status");
                            if (string.IsNullOrWhiteSpace(status) || status.Equals("Active", StringComparison.OrdinalIgnoreCase))
                            {
                                healthyCount++;
                                continue;
                            }

                            if (!e.TryGetProperty("athlete", out var athlete))
                                continue;

                            string espnPosition = null;
                            if (athlete.TryGetProperty("position", out var athletePosition) && athletePosition.ValueKind == JsonValueKind.Object)
                                espnPosition = Str(athletePosition, "abbreviation");
                            var ourPosition = OurPosition(espnPosition);
                            if (ourPosition != null && positions.Count > 0 && !positions.Contains(ourPosition))
                            {
                                otherPositions++;
                                continue;
                            }

                            var m = AthleteIdRegex.Match(athlete.GetRawText());
                            int playerId;
                            if (m.Success && playerMap.TryGetValue(m.Groups[1].Value, out var mapped))
                            {
                                playerId = mapped;
                            }
                            else
                            {
                                string teamCode = null;
                                if (athlete.TryGetProperty("team", out var athleteTeam) && athleteTeam.ValueKind == JsonValueKind.Object)
                                    teamCode = Str(athleteTeam, "abbreviation");
                                var byName = _data.FindPlayerIdByNameAndTeam(Str(athlete, "displayName"), teamCode)
                                    ?? _data.FindPlayerIdByNameAndTeam((Str(athlete, "firstName") ?? "") + " " + (Str(athlete, "lastName") ?? ""), teamCode);
                                if (byName == null)
                                {
                                    var unmatchedName = Str(athlete, "displayName") ?? "?";
                                    unmatched.Add(unmatchedName + (teamCode != null ? " " + teamCode : ""));
                                    if (ourPosition != null && positions.Contains(ourPosition))
                                    unmatchedTasks.Add(new AdminTask
                                    {
                                        Text = "ESPN injury didn't match a player: " + unmatchedName + " (" + (ourPosition ?? "?") + (teamCode != null ? ", " + teamCode : "") + (m.Success ? ", ESPN ID " + m.Groups[1].Value : "") + ") - " + status,
                                        IsAdminOnly = true,
                                        Source = "ESPN injuries",
                                        DedupeKey = "espn-injury-unmatched-" + (m.Success ? m.Groups[1].Value : unmatchedName.ToLowerInvariant())
                                    });
                                    continue;
                                }
                                playerId = byName.Value;
                                matchedByName++;
                            }

                            DateTime? date = null;
                            if (DateTime.TryParse(Str(e, "date"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d))
                                date = DateTime.SpecifyKind(new DateTime(d.Ticks - d.Ticks % TimeSpan.TicksPerMinute), DateTimeKind.Unspecified);

                            string bodyPart = null, side = null;
                            DateTime? returnDate = null;
                            if (e.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
                            {
                                bodyPart = Str(details, "type");
                                side = Str(details, "side");
                                if (DateTime.TryParse(Str(details, "returnDate"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var r))
                                    returnDate = r.Date;
                            }

                            var description = string.IsNullOrWhiteSpace(bodyPart) || bodyPart == "Not Specified" ? null : bodyPart;
                            if (description != null && !string.IsNullOrWhiteSpace(side) && side != "Not Specified")
                                description = side + " " + description;

                            string injuryStatus = null;
                            if (e.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.Object)
                                injuryStatus = Str(type, "description");

                            longComments[Str(e, "id") ?? ""] = Str(e, "longComment");
                            incoming.Add(new PlayerInjury
                            {
                                PlayerId = playerId,
                                ProviderInjuryId = Str(e, "id"),
                                PlayerStatus = status,
                                InjuryStatus = injuryStatus,
                                Comment = Str(e, "shortComment"),
                                Description = description?.ToLowerInvariant(),
                                StartDate = date,
                                UpdateDate = date,
                                EstimatedReturnDate = returnDate
                            });
                        }
                    }
                }

                foreach (var task in unmatchedTasks)
                    _tasks.Add(task);

                var own = _data.GetAllDefaultOwnershipPlayers(DateTime.UtcNow)
                    .GroupBy(o => o.PlayerId)
                    .ToDictionary(g => g.Key, g => g.First().OwnershipPercent);
                foreach (var inj in incoming)
                {
                    var o = own.TryGetValue(inj.PlayerId, out var v) ? v : 0;
                    inj.NewsLevel = (byte)(o <= 0 ? 1 : o < 50 ? 2 : 3);
                }

                var ai = await ClassifyStatusesAsync(provider, incoming, longComments);
                var imported = _data.ImportProviderInjuries(provider, incoming);
                var resolved = _data.ResolvePlayerStatuses(null, reset);

                return Ok(new
                {
                    sport = path,
                    feed = feedCount,
                    healthy = healthyCount,
                    matched = incoming.Count,
                    matchedByName,
                    otherPositions,
                    unmatched = unmatched.Count,
                    unmatchedSample = unmatched.Take(25),
                    ai,
                    imported,
                    resolved
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ESPN injury import failed");
                return StatusCode(500, new { error = ex.Message });
            }
            finally
            {
                Gate.Release();
            }
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, List<GameDayInactive>> GameDayInactives = new System.Collections.Concurrent.ConcurrentDictionary<int, List<GameDayInactive>>();

        private const string GameDayPrompt =
            "Search the web for the official NFL game-day inactives list for the {away} at {home} game (kickoff {kickoff} ET). " +
            "Teams announce inactives about 90 minutes before kickoff. List every inactive player for both teams. " +
            "Return JSON only: {\"published\": true or false, \"inactives\": [{\"name\": \"\", \"team\": \"\", \"position\": \"\"}], \"source\": \"\"}. " +
            "If the inactives have not been announced yet, return published false and an empty list. Do not guess.";

        private class GameDayInactive
        {
            public string Name { get; set; }
            public string Team { get; set; }
        }

        private class GameDayLookup
        {
            public int GameId { get; set; }
            public bool Published { get; set; }
            public List<GameDayInactive> Inactives { get; set; } = new List<GameDayInactive>();
            public double? Cost { get; set; }
            public string Error { get; set; }
        }

        [HttpPost("gameday")]
        public async Task<IActionResult> GameDay([FromQuery] int windowMinutes = 95)
        {
            if (!IsAuthorized()) return Unauthorized();
            if (_data.Sport == null || !_data.Sport.IsNFL) return BadRequest(new { error = "game day statuses are NFL only" });
            if (!await Gate.WaitAsync(0)) return Ok(new { skipped = "already running" });

            try
            {
                var now = DateTime.UtcNow;
                var season = _data.GetDefaultSeason();
                var games = season == null ? new List<Game>() : _data.GetGames(season)
                    .Where(g => !g.IsFinished && g.GameTime > now.AddMinutes(-15) && g.GameTime <= now.AddMinutes(windowMinutes))
                    .ToList();

                var minutesBefore = int.TryParse(_config["GameDayAi:MinutesBefore"], out var mb) ? mb : 85;
                var due = games.Where(g => !GameDayInactives.ContainsKey(g.Id) && (g.GameTime - now).TotalMinutes <= minutesBefore).ToList();
                var lookups = (await Task.WhenAll(due.Select(GetGameDayInactivesAsync))).ToList();
                foreach (var l in lookups.Where(x => x.Published))
                    GameDayInactives[l.GameId] = l.Inactives;

                var undetermined = games.Any(g => GameDayInactives.ContainsKey(g.Id))
                    ? _data.GetUndeterminedPlayerTeams()
                    : new List<KeyValuePair<int, string>>();

                var candidates = new List<GameDayCandidate>();
                var report = new List<object>();

                foreach (var g in games)
                {
                    var lookup = lookups.FirstOrDefault(l => l.GameId == g.Id);
                    var matched = new List<string>();
                    var unmatched = new List<string>();
                    string state;

                    if (GameDayInactives.TryGetValue(g.Id, out var list))
                    {
                        state = "published";
                        var outIds = new HashSet<int>();

                        foreach (var p in list)
                        {
                            var hinted = GameDayTeam(g, p.Team);
                            var other = hinted == null ? null : (hinted == g.HomeTeam ? g.AwayTeam : g.HomeTeam);
                            Team used = null;
                            int? id = null;

                            foreach (var t in new[] { hinted, other, g.HomeTeam, g.AwayTeam }.Where(t => t != null).Distinct())
                            {
                                id = _data.FindPlayerIdByNameAndTeam(p.Name, t.Code);
                                if (id != null)
                                {
                                    used = t;
                                    break;
                                }
                            }

                            if (id == null)
                            {
                                unmatched.Add(p.Name + " (" + p.Team + ")");
                                continue;
                            }

                            outIds.Add(id.Value);
                            matched.Add(p.Name + " (" + used.Code + ")");
                            candidates.Add(new GameDayCandidate { PlayerId = id.Value, TeamId = used.Id, GameId = g.Id, Status = "Out", Opponent = GameDayOpponent(g, used) });
                        }

                        foreach (var u in undetermined.Where(u => !outIds.Contains(u.Key)))
                        {
                            var team = SameTeamCode(g.HomeTeam, u.Value) ? g.HomeTeam : SameTeamCode(g.AwayTeam, u.Value) ? g.AwayTeam : null;
                            if (team == null) continue;
                            candidates.Add(new GameDayCandidate { PlayerId = u.Key, TeamId = team.Id, GameId = g.Id, Status = "Questionable", Opponent = GameDayOpponent(g, team) });
                        }
                    }
                    else
                    {
                        state = lookup == null ? "waiting until " + minutesBefore + " min before kickoff" : (lookup.Error ?? "not published yet");
                    }

                    report.Add(new
                    {
                        id = g.Id,
                        name = g.AwayTeam?.Code + " @ " + g.HomeTeam?.Code,
                        away = g.AwayTeam?.Name,
                        home = g.HomeTeam?.Name,
                        kickoffUtc = DateTime.SpecifyKind(g.GameTime, DateTimeKind.Utc),
                        kickoffEastern = EasternText(g.GameTime),
                        inactives = state,
                        matched,
                        unmatched,
                        aiCost = lookup?.Cost
                    });
                }

                var result = _data.ApplyGameDayStatuses(candidates);
                return Ok(new { games = report, result });
            }
            finally
            {
                Gate.Release();
            }
        }

        private async Task<GameDayLookup> GetGameDayInactivesAsync(Game g)
        {
            var lookup = new GameDayLookup { GameId = g.Id };
            var apiKey = _config["InjuryAi:ApiKey"];
            if (string.IsNullOrEmpty(apiKey))
            {
                lookup.Error = "InjuryAi:ApiKey is not set";
                return lookup;
            }

            var setup = int.TryParse(_config["GameDayAi:ApiSourceSetupId"], out var s) ? s : 3;
            var baseUrl = (_config["InjuryAi:BaseUrl"] ?? "https://server.rotomonster.com").TrimEnd('/');

            try
            {
                var url = baseUrl + "/api/AIResponse/GenerateAIResponseByQueryTextValue?apiSourceSetupId=" + setup
                          + "&queryText=" + Uri.EscapeDataString(GameDayPrompt);
                var body = new Dictionary<string, string>
                {
                    ["away"] = g.AwayTeam?.Name ?? "",
                    ["home"] = g.HomeTeam?.Name ?? "",
                    ["kickoff"] = EasternText(g.GameTime)
                };

                using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    request.Headers.Add("X-API-Key", apiKey);
                    request.Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
                    using (var response = await AiHttp.SendAsync(request))
                    {
                        var text = await response.Content.ReadAsStringAsync();
                        if (!response.IsSuccessStatusCode)
                        {
                            lookup.Error = "AI returned " + (int)response.StatusCode;
                            return lookup;
                        }

                        var answer = text;
                        using (var doc = JsonDocument.Parse(text))
                        {
                            var root = doc.RootElement;
                            if (root.TryGetProperty("cost", out var c) && c.ValueKind == JsonValueKind.Number) lookup.Cost = c.GetDouble();
                            if (root.TryGetProperty("response", out var r) && r.ValueKind == JsonValueKind.String) answer = r.GetString() ?? "";
                        }

                        var start = answer.IndexOf('{');
                        var end = answer.LastIndexOf('}');
                        if (start < 0 || end <= start)
                        {
                            lookup.Error = "AI answer had no JSON";
                            return lookup;
                        }

                        using (var doc = JsonDocument.Parse(answer.Substring(start, end - start + 1)))
                        {
                            var root = doc.RootElement;
                            var published = root.TryGetProperty("published", out var p) && p.ValueKind == JsonValueKind.True;
                            if (published && root.TryGetProperty("inactives", out var items) && items.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in items.EnumerateArray())
                                {
                                    var name = item.ValueKind == JsonValueKind.Object ? Str(item, "name") : null;
                                    if (!string.IsNullOrWhiteSpace(name))
                                        lookup.Inactives.Add(new GameDayInactive { Name = name.Trim(), Team = (Str(item, "team") ?? "").Trim() });
                                }
                            }

                            if (!published) lookup.Error = "not published yet";
                            else if (lookup.Inactives.Count == 0) lookup.Error = "AI said published but listed nobody";
                            else if (lookup.Inactives.Count > 30) lookup.Error = "AI listed " + lookup.Inactives.Count + " players, too many to trust";
                            else lookup.Published = true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                lookup.Error = "AI error: " + ex.Message;
                _logger.LogWarning(ex, "Game day inactives lookup failed for game {GameId}", g.Id);
            }

            return lookup;
        }

        private static Team GameDayTeam(Game g, string hint)
        {
            var h = (hint ?? "").Trim();
            if (h.Length == 0) return null;
            foreach (var t in new[] { g.HomeTeam, g.AwayTeam })
            {
                if (t == null) continue;
                if (SameTeamCode(t, h)) return t;
                var name = t.Name ?? "";
                if (name.Length > 0 && (name.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0 || h.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)) return t;
            }
            return null;
        }

        private static bool SameTeamCode(Team t, string code)
        {
            return t != null && string.Equals(NormalizeGameDayCode(t.Code), NormalizeGameDayCode(code), StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeGameDayCode(string code)
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            if (c == "JAX") return "JAC";
            if (c == "WSH") return "WAS";
            return c;
        }

        private static string GameDayOpponent(Game g, Team team)
        {
            return (g.HomeTeamId == team.Id ? "vs " : "@ ") + (g.HomeTeamId == team.Id ? g.AwayTeam?.Code : g.HomeTeam?.Code);
        }

        private static string EasternText(DateTime utc)
        {
            TimeZoneInfo zone;
            try { zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York"); }
            catch { zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone).ToString("ddd MMM d h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static readonly string[] AiStatusTitles = { "Probable", "Questionable", "Doubtful", "Out", "Injured", "Out for season", "Suspended" };

        private const string AiStatusPrompt =
            "You check NFL injury designations. ESPN status: {espnStatus}. Injury: {injury}. Short note: {shortComment}. Full note: {longComment}. " +
            "Pick exactly one from this list: {options}. Keep the ESPN status unless the notes explicitly state a different official designation, or ESPN says Questionable and the notes say he is expected to play. " +
            "Explicit means words like ruled out, will not play, placed on injured reserve, season-ending, out for the season, suspended. " +
            "If ESPN says Questionable and the notes say he is expected to play, will play, plans to play, will suit up, or is good to go, pick Probable. " +
            "Otherwise do not change the status based on practice participation, coach speculation, or words like could, may, too early to tell. " +
            "Injured Reserve maps to Injured. A player on injured reserve stays Injured unless the notes say season-ending or out for the season. " +
            "Return JSON only: {\"status\": \"one value from the list\"}";

        private static readonly System.Text.RegularExpressions.Regex AiStatusField =
            new System.Text.RegularExpressions.Regex(@"\\?""status\\?""\s*:\s*\\?""([^""\\]+)\\?""", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private async Task<object> ClassifyStatusesAsync(FantasyProvider provider, List<PlayerInjury> incoming, Dictionary<string, string> longComments)
        {
            var enabled = string.Equals(_config["InjuryAi:Enabled"], "true", StringComparison.OrdinalIgnoreCase);
            var apiKey = _config["InjuryAi:ApiKey"];
            var existing = _data.GetProviderInjuries(provider.Id);
            int carried = 0, called = 0, changed = 0, failed = 0, skipped = 0;
            double cost = 0;
            var changes = new List<string>();

            var types = _data.GetPlayerStatusTypesByTitle(AiStatusTitles);
            var options = string.Join(", ", AiStatusTitles.Where(t => types.Any(x => x.Title == t)));
            var max = int.TryParse(_config["InjuryAi:MaxPerRun"], out var m) ? m : 60;
            var setup = int.TryParse(_config["InjuryAi:ApiSourceSetupId"], out var s) ? s : 3;
            var baseUrl = (_config["InjuryAi:BaseUrl"] ?? "https://server.rotomonster.com").TrimEnd('/');

            foreach (var inj in incoming)
            {
                existing.TryGetValue(inj.ProviderInjuryId ?? "", out var old);
                if (old != null && old.PlayerStatus == inj.PlayerStatus && old.Comment == inj.Comment
                    && old.Description == inj.Description && old.UpdateDate == inj.UpdateDate && old.AiCost != null)
                {
                    inj.AiPlayerStatusTypeId = old.AiPlayerStatusTypeId;
                    inj.AiCost = old.AiCost;
                    carried++;
                    continue;
                }

                if (!enabled || string.IsNullOrEmpty(apiKey) || called >= max)
                {
                    skipped++;
                    continue;
                }

                called++;
                try
                {
                    var url = baseUrl + "/api/AIResponse/GenerateAIResponseByQueryTextValue?apiSourceSetupId=" + setup
                              + "&queryText=" + Uri.EscapeDataString(AiStatusPrompt);
                    longComments.TryGetValue(inj.ProviderInjuryId ?? "", out var longComment);
                    var body = new Dictionary<string, string>
                    {
                        ["espnStatus"] = inj.PlayerStatus ?? "",
                        ["injury"] = inj.Description ?? "",
                        ["shortComment"] = inj.Comment ?? "",
                        ["longComment"] = longComment ?? "",
                        ["options"] = options
                    };
                    using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        request.Headers.Add("X-API-Key", apiKey);
                        request.Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
                        using (var response = await AiHttp.SendAsync(request))
                        {
                            var text = await response.Content.ReadAsStringAsync();
                            if (!response.IsSuccessStatusCode)
                            {
                                failed++;
                                continue;
                            }

                            using (var doc = JsonDocument.Parse(text))
                            {
                                var root = doc.RootElement;
                                if (root.TryGetProperty("cost", out var c) && c.ValueKind == JsonValueKind.Number)
                                {
                                    inj.AiCost = c.GetDouble();
                                    cost += inj.AiCost.Value;
                                }
                                var answer = root.TryGetProperty("response", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : text;
                                var match = AiStatusField.Match(answer ?? "");
                                var picked = match.Success ? types.FirstOrDefault(t => string.Equals(t.Title, match.Groups[1].Value.Trim(), StringComparison.OrdinalIgnoreCase)) : null;
                                if (picked == null)
                                {
                                    failed++;
                                    continue;
                                }

                                var espnTitle = inj.PlayerStatus ?? "";
                                if (espnTitle.IndexOf("Reserve", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    var notes = ((inj.Comment ?? "") + " " + (longComment ?? "")).ToLowerInvariant();
                                    var seasonOver = new[] { "season-ending", "season ending", "out for the season", "rest of the season", "remainder of the season" }.Any(w => notes.Contains(w));
                                    if (picked.Title != "Out for season" || !seasonOver)
                                        continue;
                                }

                                if (picked.Title == "Probable" && !string.Equals(espnTitle, "Questionable", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                inj.AiPlayerStatusTypeId = picked.Id;
                                if (!string.Equals(espnTitle, picked.Title, StringComparison.OrdinalIgnoreCase)
                                    && !(picked.Title == "Injured" && espnTitle.IndexOf("Reserve", StringComparison.OrdinalIgnoreCase) >= 0))
                                {
                                    changed++;
                                    if (changes.Count < 25)
                                        changes.Add("player " + inj.PlayerId + ": ESPN " + espnTitle + " -> " + picked.Title + " (" + inj.Comment + ")");
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    _logger.LogWarning(ex, "Injury AI status failed for {Id}", inj.ProviderInjuryId);
                }
            }

            return new { enabled, called, carried, skipped, failed, changed, cost = Math.Round(cost, 6), changes };
        }

        private static readonly HttpClient AiHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };

        private static string EspnPath(Sport sport)
        {
            if (sport == null) return null;
            switch ((sport.ESPNCode ?? "").Trim().ToLowerInvariant())
            {
                case "ffl": return "football/nfl";
                case "fba": return "basketball/nba";
                case "fhl": return "hockey/nhl";
                case "flb": return "baseball/mlb";
            }
            var title = (sport.Title ?? "").ToUpperInvariant();
            if (title.Contains("NFL")) return "football/nfl";
            if (title.Contains("NBA")) return "basketball/nba";
            if (title.Contains("NHL")) return "hockey/nhl";
            if (title.Contains("MLB")) return "baseball/mlb";
            return null;
        }

        private static string OurPosition(string espn)
        {
            if (string.IsNullOrWhiteSpace(espn)) return null;
            var p = espn.Trim().ToUpperInvariant();
            if (p == "K") return "PK";
            if (p == "FB") return "RB";
            return p;
        }

        private static string Str(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }

        private bool IsAuthorized()
        {
            var apiKey = _config["AdvancedOwnership:ApiKey"];
            if (string.IsNullOrEmpty(apiKey)) apiKey = _config["MonitorApiKey"];
            return !string.IsNullOrEmpty(apiKey) && Request.Headers["X-API-Key"] == apiKey;
        }
    }
}
