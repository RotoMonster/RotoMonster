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
