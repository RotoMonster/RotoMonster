using System;
using System.ComponentModel.DataAnnotations;

namespace RotoMonster.Core
{
    public class UserSetting
    {
        public int Id { get; set; }
        [StringLength(450)] public string UserId { get; set; }
        public int? SportId { get; set; }
        public string Settings { get; set; } = "{}";
        public DateTime DateAdded { get; set; }
        public DateTime? UpdatedDate { get; set; }
    }
}
