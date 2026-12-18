using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using RotoMonster.Core;

namespace RotoMonster.Data
{
    public class UserSettingsService
    {
        private static readonly Regex KeyRx = new Regex(@"^[A-Za-z0-9_.\-]{1,50}$");
        private const int MaxValueLength = 1000;

        private readonly RMSharedDbContext _db;
        private readonly IHttpContextAccessor _http;
        private readonly string _sportCode;
        private int? _sportId;
        private bool _sportLoaded;
        private Dictionary<string, string> _loaded;

        public UserSettingsService(RMSharedDbContext db, IHttpContextAccessor http, IConfiguration config)
        {
            _db = db;
            _http = http;
            _sportCode = (config["Sport"] ?? "").ToUpperInvariant();
        }

        public string UserId
        {
            get
            {
                var user = _http.HttpContext?.User;
                return user?.Identity?.IsAuthenticated == true ? user.FindFirstValue(ClaimTypes.NameIdentifier) : null;
            }
        }

        public int? SportId
        {
            get
            {
                if (!_sportLoaded)
                {
                    _sportId = _db.SharedSports.AsNoTracking().Where(s => s.Code == _sportCode).Select(s => (int?)s.Id).FirstOrDefault();
                    _sportLoaded = true;
                }
                return _sportId;
            }
        }

        public string Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            var uid = UserId;
            if (uid != null && Load(uid).TryGetValue(key, out var value)) return value;
            var cookie = _http.HttpContext?.Request.Cookies[key];
            return string.IsNullOrEmpty(cookie) ? null : cookie;
        }

        public bool Save(string key, string value, bool allSports = false)
        {
            var uid = UserId;
            if (uid == null || key == null || !KeyRx.IsMatch(key)) return false;
            if (value != null && value.Length > MaxValueLength) return false;

            var sid = allSports ? null : SportId;
            var row = _db.UserSettings.FirstOrDefault(x => x.UserId == uid && x.SportId == sid);
            var now = DateTime.UtcNow;
            if (row == null)
            {
                row = new UserSetting { UserId = uid, SportId = sid, Settings = "{}", DateAdded = now };
                _db.UserSettings.Add(row);
            }

            var dict = Parse(row.Settings);
            if (value == null) dict.Remove(key); else dict[key] = value;
            row.Settings = JsonSerializer.Serialize(dict);
            row.UpdatedDate = now;
            _db.SaveChanges();
            _loaded = null;
            return true;
        }

        private Dictionary<string, string> Load(string uid)
        {
            if (_loaded != null) return _loaded;
            var sid = SportId;
            var rows = _db.UserSettings.AsNoTracking()
                .Where(x => x.UserId == uid && (x.SportId == null || x.SportId == sid))
                .ToList();
            var merged = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var r in rows.OrderBy(r => r.SportId.HasValue ? 1 : 0))
                foreach (var kv in Parse(r.Settings)) merged[kv.Key] = kv.Value;
            _loaded = merged;
            return merged;
        }

        private static Dictionary<string, string> Parse(string json)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(json)) return result;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;
                foreach (var p in doc.RootElement.EnumerateObject())
                    result[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText();
            }
            catch (JsonException) { }
            return result;
        }
    }
}
