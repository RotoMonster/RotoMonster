using System;
using System.ComponentModel.DataAnnotations;

namespace RotoMonster.Core
{
    public class SharedSport
    {
        public int Id { get; set; }
        [StringLength(3)] public string Code { get; set; }
        [StringLength(20)] public string SportType { get; set; }
        [StringLength(20)] public string DivisionTitle { get; set; }
        public bool UsesCategories { get; set; }
        public bool UsesPointsPerStat { get; set; }
        public string DefaultScoringSystem { get; set; }
        public DayOfWeek StartDayOfWeek { get; set; }
        [StringLength(10)] public string MenuColor { get; set; }
        [StringLength(10)] public string LogoColor { get; set; }
        public double LowPoints { get; set; }
        public double HighPoints { get; set; }
        public int PeriodsPerGame { get; set; }
        public int MinutesPerPeriod { get; set; }
        [StringLength(5)] public string ESPNCode { get; set; }
        public bool UseTotalMonsterBar { get; set; }
    }
}
