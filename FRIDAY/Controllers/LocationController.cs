using Friday.Core.Configuration;
using FRIDAY.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FRIDAY.Controllers;

/// <summary>
/// Serves the interactive FRIDAY Location &amp; Live Map view powered by Leaflet and OpenStreetMap.
/// Browser coordinates stay strictly client-side unless explicitly requested by future user-approved workflows.
/// </summary>
public class LocationController : Controller
{
    private readonly MapOptions _mapOptions;

    public LocationController(IOptions<MapOptions> mapOptions)
    {
        _mapOptions = mapOptions.Value;
    }

    [HttpGet("/Location")]
    public IActionResult Index([FromQuery] string? action = null)
    {
        var vm = new LocationViewModel
        {
            TileUrl = string.IsNullOrWhiteSpace(_mapOptions.TileUrl)
                ? "https://tile.openstreetmap.org/{z}/{x}/{y}.png"
                : _mapOptions.TileUrl,
            Attribution = string.IsNullOrWhiteSpace(_mapOptions.Attribution)
                ? "© OpenStreetMap contributors"
                : _mapOptions.Attribution,
            DefaultZoom = _mapOptions.DefaultZoom > 0 ? Math.Clamp(_mapOptions.DefaultZoom, 1, 19) : 16,
            MaxZoom = _mapOptions.MaxZoom > 0 ? Math.Clamp(_mapOptions.MaxZoom, 1, 20) : 19,
            InitialAction = (action ?? string.Empty).Trim().ToLowerInvariant()
        };

        return View(vm);
    }
}

