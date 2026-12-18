using Microsoft.AspNetCore.Mvc;
using RotoMonster.Data;

namespace RotoMonster.Api
{
    [Route("api/settings")]
    [ApiController]
    public class SettingsController : ControllerBase
    {
        private readonly UserSettingsService _settings;

        public SettingsController(UserSettingsService settings)
        {
            _settings = settings;
        }

        public class SettingRequest
        {
            public string Key { get; set; }
            public string Value { get; set; }
            public bool AllSports { get; set; }
        }

        [HttpPost]
        public IActionResult Post([FromBody] SettingRequest request)
        {
            if (request == null || string.IsNullOrEmpty(request.Key)) return BadRequest();
            var saved = _settings.Save(request.Key, request.Value, request.AllSports);
            return Ok(new { saved });
        }
    }
}
