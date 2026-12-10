using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace TurismoConecta.api.Services.Rutas
{
    /// <summary>Ruta real por carretera: el dibujo (lat, lng) y cada tramo en metros y segundos.</summary>
    public sealed record TrazadoCarretera(List<double[]> Geometria, List<(double Metros, double Segundos)> Tramos);

    /// <summary>
    /// Calcula rutas reales por carretera:
    /// 1) Si existe clave de OpenRouteService (OpenRouteService:ApiKey), consulta OpenRouteService.
    /// 2) Si no hay clave o falla, consulta OSRM (OpenStreetMap / Project OSRM) para dibujar la carretera verídica.
    /// Las respuestas se guardan en memoria para acelerar consultas repetidas.
    /// </summary>
    public class RutaCarreteraService
    {
        private const int MaximoPuntos = 50;            // límite de paradas por consulta
        private const int RadioBusquedaMetros = 5000;   // distancia máxima del punto a la vía más cercana

        private readonly HttpClient _http;
        private readonly IMemoryCache _cache;
        private readonly ILogger<RutaCarreteraService> _logger;
        private readonly string? _apiKey;
        private readonly string _perfil;
        private readonly TimeSpan _duracionCache;

        public RutaCarreteraService(HttpClient http, IMemoryCache cache, IConfiguration configuracion, ILogger<RutaCarreteraService> logger)
        {
            _http = http;
            _cache = cache;
            _logger = logger;
            _apiKey = configuracion["OpenRouteService:ApiKey"];
            _perfil = configuracion["OpenRouteService:Perfil"] ?? "driving-car";
            _duracionCache = TimeSpan.FromHours(configuracion.GetValue("OpenRouteService:HorasCache", 24.0));
        }

        public bool Configurado => true;

        /// <param name="puntos">Las paradas en orden (lat, lng). Hacen falta al menos 2.</param>
        public async Task<TrazadoCarretera?> CalcularAsync(IReadOnlyList<(double Lat, double Lng)> puntos, CancellationToken ct = default)
        {
            if (puntos.Count < 2 || puntos.Count > MaximoPuntos) return null;

            // Misma ruta = misma respuesta: la clave de caché son las coordenadas en orden
            var clave = "ruta:" + _perfil + ":" + string.Join("|", puntos.Select(p =>
                string.Create(CultureInfo.InvariantCulture, $"{p.Lat:0.#####},{p.Lng:0.#####}")));

            if (_cache.TryGetValue(clave, out TrazadoCarretera? guardado)) return guardado;

            TrazadoCarretera? trazado = null;

            if (!string.IsNullOrWhiteSpace(_apiKey))
                trazado = await ConsultarOpenRouteServiceAsync(puntos, ct);

            trazado ??= await ConsultarOsrmAsync(puntos, ct);

            if (trazado is not null)
                _cache.Set(clave, trazado, _duracionCache);

            return trazado;
        }

        private async Task<TrazadoCarretera?> ConsultarOpenRouteServiceAsync(
            IReadOnlyList<(double Lat, double Lng)> puntos, CancellationToken ct)
        {
            try
            {
                var cuerpo = new
                {
                    coordinates = puntos.Select(p => new[] { p.Lng, p.Lat }).ToArray(),
                    radiuses = puntos.Select(_ => RadioBusquedaMetros).ToArray(),
                    instructions = true,
                    geometry_simplify = true
                };

                using var solicitud = new HttpRequestMessage(HttpMethod.Post, $"v2/directions/{_perfil}/geojson")
                {
                    Content = JsonContent.Create(cuerpo)
                };
                solicitud.Headers.TryAddWithoutValidation("Authorization", _apiKey);
                solicitud.Headers.TryAddWithoutValidation("Accept", "application/geo+json, application/json");

                using var respuesta = await _http.SendAsync(solicitud, ct);
                if (!respuesta.IsSuccessStatusCode)
                {
                    _logger.LogWarning("[Rutas] OpenRouteService respondió {Codigo}; intentando OSRM",
                        (int)respuesta.StatusCode);
                    return null;
                }

                await using var flujo = await respuesta.Content.ReadAsStreamAsync(ct);
                using var json = await JsonDocument.ParseAsync(flujo, cancellationToken: ct);
                return LeerOpenRouteService(json.RootElement, puntos.Count);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                if (!ct.IsCancellationRequested)
                    _logger.LogWarning(ex, "[Rutas] Falló OpenRouteService; intentando OSRM");
                return null;
            }
        }

        private async Task<TrazadoCarretera?> ConsultarOsrmAsync(
            IReadOnlyList<(double Lat, double Lng)> puntos, CancellationToken ct)
        {
            var coords = string.Join(";", puntos.Select(p =>
                string.Create(CultureInfo.InvariantCulture, $"{p.Lng:0.######},{p.Lat:0.######}")));

            // Solo HTTPS: las coordenadas del viaje no deben viajar en texto plano.
            // OSRM público es un servidor de demostración: se usa solo como respaldo y con caché.
            var urls = new[]
            {
                $"https://router.project-osrm.org/route/v1/driving/{coords}?overview=full&geometries=geojson"
            };

            foreach (var url in urls)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("User-Agent", "TurismoConecta/1.0");
                    req.Headers.TryAddWithoutValidation("Accept", "application/json");

                    using var resp = await _http.SendAsync(req, ct);
                    if (!resp.IsSuccessStatusCode) continue;

                    await using var flujo = await resp.Content.ReadAsStreamAsync(ct);
                    using var json = await JsonDocument.ParseAsync(flujo, cancellationToken: ct);
                    var trazado = LeerOsrm(json.RootElement, puntos.Count);
                    if (trazado is not null) return trazado;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
                {
                    if (ct.IsCancellationRequested) return null;
                    _logger.LogWarning(ex, "[Rutas] Error consultando OSRM ({Url})", url);
                }
            }

            return null;
        }

        /// <summary>GeoJSON de OpenRouteService: features[0].geometry.coordinates = [[lng, lat], …]; properties.segments.</summary>
        private static TrazadoCarretera? LeerOpenRouteService(JsonElement raiz, int cantidadPuntos)
        {
            var ruta = raiz.GetProperty("features")[0];

            var geometria = ruta.GetProperty("geometry").GetProperty("coordinates")
                .EnumerateArray()
                .Select(c => new[] { c[1].GetDouble(), c[0].GetDouble() })
                .ToList();

            var tramos = ruta.GetProperty("properties").GetProperty("segments")
                .EnumerateArray()
                .Select(s => (
                    Metros: s.TryGetProperty("distance", out var d) ? d.GetDouble() : 0,
                    Segundos: s.TryGetProperty("duration", out var t) ? t.GetDouble() : 0))
                .ToList();

            return tramos.Count == cantidadPuntos - 1 && geometria.Count > 1
                ? new TrazadoCarretera(geometria, tramos)
                : null;
        }

        /// <summary>JSON de OSRM: routes[0].geometry.coordinates = [[lng, lat], …]; routes[0].legs.</summary>
        private static TrazadoCarretera? LeerOsrm(JsonElement raiz, int cantidadPuntos)
        {
            if (!raiz.TryGetProperty("code", out var code) || code.GetString() != "Ok")
                return null;

            var ruta = raiz.GetProperty("routes")[0];

            var geometria = ruta.GetProperty("geometry").GetProperty("coordinates")
                .EnumerateArray()
                .Select(c => new[] { c[1].GetDouble(), c[0].GetDouble() })   // → [lat, lng] para Leaflet
                .ToList();

            var tramos = ruta.GetProperty("legs")
                .EnumerateArray()
                .Select(l => (
                    Metros: l.TryGetProperty("distance", out var d) ? d.GetDouble() : 0,
                    Segundos: l.TryGetProperty("duration", out var t) ? t.GetDouble() : 0))
                .ToList();

            return tramos.Count == cantidadPuntos - 1 && geometria.Count > 1
                ? new TrazadoCarretera(geometria, tramos)
                : null;
        }
    }
}
