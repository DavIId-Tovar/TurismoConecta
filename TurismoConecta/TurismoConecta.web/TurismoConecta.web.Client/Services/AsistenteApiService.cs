using System.Net.Http.Json;

namespace TurismoConecta.web.Client.Services
{
    public class AsistenteApiService
    {
        private readonly HttpClient _http;
        public AsistenteApiService(HttpClient http) => _http = http;

        public async Task<ChatRespuestaDto> EnviarMensajeDetalladoAsync(
            string mensaje,
            List<TurnoChat> historial,
            ContextoRutaChatClient? contexto = null,
            CancellationToken ct = default)
        {
            try
            {
                var respuesta = await _http.PostAsJsonAsync(
                    "api/asistente/mensaje",
                    new { Mensaje = mensaje, Historial = historial, Contexto = contexto },
                    ct);

                if (!respuesta.IsSuccessStatusCode)
                {
                    var detalle = await ErrorApi.LeerMensajeAsync(respuesta, $"El servidor respondió {(int)respuesta.StatusCode}.");
                    return new ChatRespuestaDto { Respuesta = detalle };
                }

                return await respuesta.Content.ReadFromJsonAsync<ChatRespuestaDto>(cancellationToken: ct)
                       ?? new ChatRespuestaDto { Respuesta = "No recibí contenido en la respuesta." };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CondorChat] Error llamando al asistente: {ex.Message}");
                return new ChatRespuestaDto { Respuesta = "El Cóndor Guía no pudo conectarse en este momento. Verifica que la API esté encendida e intenta de nuevo." };
            }
        }

        public async Task<string> EnviarMensajeAsync(string mensaje, List<TurnoChat> historial, CancellationToken ct = default) =>
            (await EnviarMensajeDetalladoAsync(mensaje, historial, null, ct)).Respuesta;

        public async Task<GuiaEnRutaResponseClient?> ConsultarGuiaRutaAsync(
            GuiaEnRutaRequestClient solicitud, CancellationToken ct = default)
        {
            try
            {
                var resp = await _http.PostAsJsonAsync("api/asistente/guia-ruta", solicitud, ct);
                if (!resp.IsSuccessStatusCode) return null;
                return await resp.Content.ReadFromJsonAsync<GuiaEnRutaResponseClient>(cancellationToken: ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return null;
            }
        }

        public async Task<NotificarProximidadResponseClient?> NotificarProximidadAsync(
            int idMunicipio, int distanciaMetros, int? idItinerario = null, bool enviarCorreoSiAplica = true, CancellationToken ct = default)
        {
            try
            {
                var resp = await _http.PostAsJsonAsync("api/asistente/notificar-proximidad", new
                {
                    IdMunicipio = idMunicipio,
                    DistanciaMetros = distanciaMetros,
                    IdItinerario = idItinerario,
                    EnviarCorreoSiAplica = enviarCorreoSiAplica
                }, ct);

                if (!resp.IsSuccessStatusCode) return null;
                return await resp.Content.ReadFromJsonAsync<NotificarProximidadResponseClient>(cancellationToken: ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return null;
            }
        }

        public async Task<RecomendacionIaResponseClient?> ObtenerRecomendacionesIaAsync(
            List<string>? busquedasRecientes = null, List<int>? idsEtiquetas = null, int cantidad = 4, CancellationToken ct = default)
        {
            try
            {
                var resp = await _http.PostAsJsonAsync("api/asistente/recomendaciones-ia", new
                {
                    BusquedasRecientes = busquedasRecientes,
                    IdsEtiquetas = idsEtiquetas,
                    Cantidad = cantidad
                }, ct);

                if (!resp.IsSuccessStatusCode) return null;
                return await resp.Content.ReadFromJsonAsync<RecomendacionIaResponseClient>(cancellationToken: ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return null;
            }
        }
    }

    public class TurnoChat
    {
        public string Rol { get; set; } = "user";
        public string Contenido { get; set; } = "";
        public List<DestinoSugeridoChatClient>? Sugerencias { get; set; }
    }

    public class ContextoRutaChatClient
    {
        public int? IdItinerario { get; set; }
        public double? Latitud { get; set; }
        public double? Longitud { get; set; }
        public double? RumboGrados { get; set; }
        public string? NombreMunicipioActual { get; set; }
        public string? PaginaActual { get; set; }
        public List<string>? BusquedasRecientes { get; set; }
    }

    public class DestinoSugeridoChatClient
    {
        public int IdMunicipio { get; set; }
        public string Nombre { get; set; } = "";
        public string UrlDestino { get; set; } = "";
    }

    public class ChatRespuestaDto
    {
        public string Respuesta { get; set; } = "";
        public bool UsandoIa { get; set; }
        public string Proveedor { get; set; } = "";
        public string RolDetectado { get; set; } = "Visitante";
        public List<DestinoSugeridoChatClient> Sugerencias { get; set; } = new();
    }

    public class GuiaEnRutaRequestClient
    {
        public double Latitud { get; set; }
        public double Longitud { get; set; }
        public double? RumboGrados { get; set; }
        public int? IdItinerario { get; set; }
        public List<int>? IdsMunicipiosRuta { get; set; }
        public double RadioKm { get; set; } = 15.0;
    }

    public class MunicipioCercanoGuiaClient
    {
        public int IdMunicipio { get; set; }
        public string Nombre { get; set; } = "";
        public int DistanciaMetros { get; set; }
        public string LadoRelativo { get; set; } = "";
        public string? Clima { get; set; }
        public List<string> Etiquetas { get; set; } = new();
        public List<string> SitiosDestacados { get; set; } = new();
        public List<string> NegociosDestacados { get; set; } = new();
        public string? AlertaVigente { get; set; }
        public bool EsProximoEnRuta { get; set; }
        public string MensajeVoz { get; set; } = "";
        public string UrlLugares { get; set; } = "";
    }

    public class GuiaEnRutaResponseClient
    {
        public MunicipioCercanoGuiaClient? MunicipioPrincipal { get; set; }
        public List<MunicipioCercanoGuiaClient> Cercanos { get; set; } = new();
        public string MensajeGuia { get; set; } = "";
        public bool AlertaProximidad500m { get; set; }
    }

    public class NotificarProximidadResponseClient
    {
        public bool NotificacionCreada { get; set; }
        public bool CorreoEnviado { get; set; }
        public string Mensaje { get; set; } = "";
        public string UrlRedireccion { get; set; } = "";
    }

    public class RecomendacionIaItemClient
    {
        public int IdMunicipio { get; set; }
        public string Nombre { get; set; } = "";
        public string? ImagenUrl { get; set; }
        public string RazonIa { get; set; } = "";
        public List<string> Etiquetas { get; set; } = new();
        public List<string> SitiosTop { get; set; } = new();
        public double Puntaje { get; set; }
    }

    public class RecomendacionIaResponseClient
    {
        public string ConsejoGeneralIa { get; set; } = "";
        public bool UsandoIa { get; set; }
        public string Proveedor { get; set; } = "";
        public List<RecomendacionIaItemClient> Recomendaciones { get; set; } = new();
    }
}
