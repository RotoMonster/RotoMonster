using Microsoft.EntityFrameworkCore;
using RotoMonster.Core;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RotoMonster.Data
{
    public partial interface IRMData
    {
        Dictionary<string, PlayerInjury> GetProviderInjuries(int providerId);
        List<PlayerStatusType> GetPlayerStatusTypesByTitle(IEnumerable<string> titles);
    }

    public partial class RMSqlData
    {
        public Dictionary<string, PlayerInjury> GetProviderInjuries(int providerId)
        {
            return db.PlayerInjuries.AsNoTracking()
                .Where(i => i.FantasyProviderId == providerId && i.ProviderInjuryId != null)
                .ToList()
                .GroupBy(i => i.ProviderInjuryId)
                .ToDictionary(g => g.Key, g => g.First());
        }

        public List<PlayerStatusType> GetPlayerStatusTypesByTitle(IEnumerable<string> titles)
        {
            var list = titles.ToList();
            return db.PlayerStatusTypes.AsNoTracking().Where(t => list.Contains(t.Title)).ToList();
        }
    }
}
