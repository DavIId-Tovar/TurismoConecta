using System.Net.Http.Json;

namespace TurismoConecta.web.Client.Services
{
    public class ItinerarioApiService
    {
        private readonly HttpClient _http;

        // El HttpClient se inyecta por DI — ya tiene el token JWT adjunto
        // gracias al AuthorizationMessageHandler registrado en Program.cs
        public ItinerarioApiService(HttpClient http) => _http = http;

        // ── LISTAR mis itinerarios ──────────────────────────────────────────
        // Llama a: GET api/itinerarios
        // Devuelve la lista o null si hubo error de red
        public async Task<List<ItinerarioListadoDto>?> ListarAsync(CancellationToken ct = default)
        {
            try
            {
                return await _http.GetFromJsonAsync<List<ItinerarioListadoDto>>("api/itinerarios", ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return null;
            }
        }

        // ── OBTENER detalle de UN itinerario (con sus paradas) ─────────────
        // Llama a: GET api/itinerarios/{id}
        public async Task<ItinerarioDetalleDto?> ObtenerDetalleAsync(int id, CancellationToken ct = default)
        {
            try
            {
                return await _http.GetFromJsonAsync<ItinerarioDetalleDto>($"api/itinerarios/{id}", ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return null;
            }
        }

        // ── OBTENER itinerario compartido (sin login) ──────────────────────
        // Llama a: GET api/itinerarios/compartido/{codigo}
        // Este endpoint es AllowAnonymous — cualquier persona con el link puede verlo
        public async Task<ItinerarioDetalleDto?> ObtenerCompartidoAsync(Guid codigo, CancellationToken ct = default)
        {
            try
            {
                return await _http.GetFromJsonAsync<ItinerarioDetalleDto>($"api/itinerarios/compartido/{codigo}", ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return null;
            }
        }

        // ── CREAR un itinerario nuevo ──────────────────────────────────────
        // Llama a: POST api/itinerarios
        public async Task<(bool Exito, string? Error, ItinerarioDetalleDto? Itinerario)> CrearAsync(
            ItinerarioCreateRequest dto, CancellationToken ct = default)
        {
            try
            {
                var respuesta = await _http.PostAsJsonAsync("api/itinerarios", dto, ct);
                if (respuesta.IsSuccessStatusCode)
                {
                    var data = await respuesta.Content.ReadFromJsonAsync<ItinerarioDetalleDto>(cancellationToken: ct);
                    return (true, null, data);
                }

                if (respuesta.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    return (false, "Debes iniciar sesión para guardar tu itinerario.", null);
                }

                var err = await respuesta.Content.ReadAsStringAsync(ct);
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(err);
                    if (doc.RootElement.TryGetProperty("mensaje", out var msgProp))
                    {
                        return (false, msgProp.GetString(), null);
                    }
                }
                catch { }

                return (false, !string.IsNullOrWhiteSpace(err) ? err : "No se pudo crear el itinerario.", null);
            }
            catch (Exception ex)
            {
                return (false, ex.Message, null);
            }
        }

        // ── GUARDAR CAMBIOS (dueño o editor) ───────────────────────────────
        // Llama a: PUT api/itinerarios/{id}
        // Conflicto = otra persona guardó después de que se abrió la pantalla (409)
        public async Task<(bool Exito, bool Conflicto, string? Error, ItinerarioDetalleDto? Itinerario)> ActualizarAsync(
            int id, ItinerarioUpdateRequest dto, CancellationToken ct = default)
        {
            try
            {
                var respuesta = await _http.PutAsJsonAsync($"api/itinerarios/{id}", dto, ct);
                if (respuesta.IsSuccessStatusCode)
                    return (true, false, null, await respuesta.Content.ReadFromJsonAsync<ItinerarioDetalleDto>(cancellationToken: ct));

                var conflicto = respuesta.StatusCode == System.Net.HttpStatusCode.Conflict;
                return (false, conflicto, await ErrorApi.LeerMensajeAsync(respuesta, "No se pudieron guardar los cambios."), null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return (false, false, "No se pudo conectar con el servidor.", null);
            }
        }

        // ── COMPARTIDOS CONMIGO ────────────────────────────────────────────
        // Llama a: GET api/itinerarios/compartidos-conmigo
        public async Task<List<ItinerarioListadoDto>?> ListarCompartidosConmigoAsync(CancellationToken ct = default)
        {
            try
            {
                return await _http.GetFromJsonAsync<List<ItinerarioListadoDto>>("api/itinerarios/compartidos-conmigo", ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return null;
            }
        }

        // ── VIAJEROS (colaboradores) ───────────────────────────────────────
        // Llama a: GET/POST/PUT/DELETE api/itinerarios/{id}/colaboradores
        public async Task<(ViajerosDto? Datos, string? Error)> ListarViajerosAsync(int id, CancellationToken ct = default)
        {
            try
            {
                var respuesta = await _http.GetAsync($"api/itinerarios/{id}/colaboradores", ct);
                return respuesta.IsSuccessStatusCode
                    ? (await respuesta.Content.ReadFromJsonAsync<ViajerosDto>(cancellationToken: ct), null)
                    : (null, await ErrorApi.LeerMensajeAsync(respuesta, "No se pudo cargar la lista de viajeros."));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return (null, "No se pudo conectar con el servidor.");
            }
        }

        public async Task<(InvitacionResultadoDto? Resultado, string? Error)> InvitarAsync(int id, string email, string permiso, CancellationToken ct = default)
        {
            try
            {
                var respuesta = await _http.PostAsJsonAsync($"api/itinerarios/{id}/colaboradores", new { Email = email, Permiso = permiso }, ct);
                return respuesta.IsSuccessStatusCode
                    ? (await respuesta.Content.ReadFromJsonAsync<InvitacionResultadoDto>(cancellationToken: ct), null)
                    : (null, await ErrorApi.LeerMensajeAsync(respuesta, "No se pudo enviar la invitación."));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return (null, "No se pudo conectar con el servidor.");
            }
        }

        public Task<string?> CambiarPermisoAsync(int id, int idColaborador, string permiso, CancellationToken ct = default) =>
            EnviarAsync(() => _http.PutAsJsonAsync($"api/itinerarios/{id}/colaboradores/{idColaborador}", new { Permiso = permiso }, ct),
                "No se pudo cambiar el permiso.");

        public Task<string?> QuitarViajeroAsync(int id, int idColaborador, CancellationToken ct = default) =>
            EnviarAsync(() => _http.DeleteAsync($"api/itinerarios/{id}/colaboradores/{idColaborador}", ct),
                "No se pudo quitar a esa persona.");

        public Task<string?> SalirAsync(int id, CancellationToken ct = default) =>
            EnviarAsync(() => _http.DeleteAsync($"api/itinerarios/{id}/colaboradores/yo", ct),
                "No se pudo salir del itinerario.");

        // null = salió bien; si no, el mensaje de error
        private static async Task<string?> EnviarAsync(Func<Task<HttpResponseMessage>> peticion, string porDefecto)
        {
            try
            {
                var respuesta = await peticion();
                return respuesta.IsSuccessStatusCode ? null : await ErrorApi.LeerMensajeAsync(respuesta, porDefecto);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return "No se pudo conectar con el servidor.";
            }
        }

        // ── ELIMINAR un itinerario ─────────────────────────────────────────
        // Llama a: DELETE api/itinerarios/{id}
        // Devuelve true si se eliminó, false si hubo error
        public async Task<bool> EliminarAsync(int id, CancellationToken ct = default)
        {
            var respuesta = await _http.DeleteAsync($"api/itinerarios/{id}", ct);
            return respuesta.IsSuccessStatusCode;
        }

        // ── TOGGLE COMPARTIR ───────────────────────────────────────────────
        // Llama a: POST api/itinerarios/{id}/compartir
        // Devuelve null si falló, o un objeto con el nuevo estado
        public async Task<CompartirResultado?> ToggleCompartirAsync(int id, CancellationToken ct = default)
        {
            var respuesta = await _http.PostAsync($"api/itinerarios/{id}/compartir", null, ct);
            if (!respuesta.IsSuccessStatusCode) return null;
            return await respuesta.Content.ReadFromJsonAsync<CompartirResultado>();
        }

        // ── EXPORTAR (PDF / calendario .ics) ───────────────────────────────
        // Llama a: GET api/itinerarios/{id}/exportar/{formato}
        //      o:  GET api/itinerarios/compartido/{codigo}/exportar/{formato}  (sin sesión)
        // Devuelve el archivo listo para entregar al navegador, o el mensaje de error
        public async Task<(ArchivoDescargado? Archivo, string? Error)> ExportarAsync(
            int? idItinerario, Guid? codigoCompartir, string formato, CancellationToken ct = default)
        {
            var url = codigoCompartir is Guid codigo
                ? $"api/itinerarios/compartido/{codigo}/exportar/{formato}"
                : $"api/itinerarios/{idItinerario}/exportar/{formato}";

            try
            {
                var respuesta = await _http.GetAsync(url, ct);
                if (!respuesta.IsSuccessStatusCode)
                    return (null, await ErrorApi.LeerMensajeAsync(respuesta, "No se pudo generar el archivo."));

                var nombre = respuesta.Content.Headers.ContentDisposition?.FileNameStar
                             ?? respuesta.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                             ?? $"itinerario.{formato}";
                var tipo = respuesta.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";

                return (new ArchivoDescargado(nombre, tipo, await respuesta.Content.ReadAsByteArrayAsync(ct)), null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return (null, "No se pudo conectar con el servidor.");
            }
        }
    }

    public record ArchivoDescargado(string Nombre, string Tipo, byte[] Contenido);

    // ── DTOs del cliente ───────────────────────────────────────────────────

    public class ItinerarioListadoDto
    {
        public int IdItinerario { get; set; }
        public string Nombre { get; set; } = "";
        public DateOnly? FechaInicio { get; set; }
        public DateOnly? FechaFin { get; set; }
        public int CantidadParadas { get; set; }

        // Solo en "Compartidos conmigo"
        public string? NombreDueno { get; set; }
        public string? MiPermiso { get; set; }
    }

    public class ParadaDto
    {
        public int IdItinerarioDetalle { get; set; }
        public int IdMunicipio { get; set; }
        public string NombreMunicipio { get; set; } = "";
        public string? ImagenUrl { get; set; }
        public int DiaNumero { get; set; }
        public int Orden { get; set; }
        public DateOnly? FechaVisita { get; set; }
        public decimal? DistanciaKm { get; set; }
        public int? TiempoEstimadoMin { get; set; }

        // Pin de la parada en el mapa de viaje (null si el municipio no tiene ubicación)
        public double? Latitud { get; set; }
        public double? Longitud { get; set; }
    }

    public class ItinerarioDetalleDto
    {
        public int IdItinerario { get; set; }
        public string Nombre { get; set; } = "";
        public DateOnly? FechaInicio { get; set; }
        public DateOnly? FechaFin { get; set; }
        public bool Compartido { get; set; }
        public Guid CodigoCompartir { get; set; }
        public string? Observaciones { get; set; }
        public List<ParadaDto> Paradas { get; set; } = new();

        // ── Colaboración ──
        public int Version { get; set; }
        public string NombreDueno { get; set; } = "";

        /// <summary>"Dueño", "Editor" o "Lector" (vacío en la vista pública).</summary>
        public string MiPermiso { get; set; } = "";
        public bool EsDueno { get; set; }
        public bool PuedeEditar { get; set; }
    }

    /// <summary>Mismo cuerpo que crear, más la versión que el usuario tenía en pantalla.</summary>
    public class ItinerarioUpdateRequest : ItinerarioCreateRequest
    {
        public int? Version { get; set; }
    }

    // ── Viajeros (colaboradores) ──

    public static class PermisosItinerario
    {
        public const string Dueno = "Dueño";
        public const string Editor = "Editor";
        public const string Lector = "Lector";

        public static string Texto(string permiso) => permiso switch
        {
            Dueno => "Organiza",
            Editor => "Puede editar",
            _ => "Solo ver"
        };
    }

    public class ViajeroDto
    {
        public int? IdColaborador { get; set; }
        public int? IdUsuario { get; set; }
        public string Nombre { get; set; } = "";
        public string Email { get; set; } = "";
        public string? FotoUrl { get; set; }
        public string Permiso { get; set; } = "";
        public bool Pendiente { get; set; }
        public DateTime? FechaInvitacion { get; set; }
    }

    public class ViajerosDto
    {
        public List<ViajeroDto> Viajeros { get; set; } = new();
        public bool PuedeGestionar { get; set; }
        public int Maximo { get; set; }
    }

    public class InvitacionResultadoDto
    {
        public ViajeroDto Viajero { get; set; } = new();
        public bool Pendiente { get; set; }
        public bool CorreoEnviado { get; set; }
        public string Mensaje { get; set; } = "";
    }

    public class ItinerarioCreateRequest
    {
        public string Nombre { get; set; } = "";
        public DateOnly? FechaInicio { get; set; }
        public DateOnly? FechaFin { get; set; }
        public string? Observaciones { get; set; }
        public List<ParadaCreateRequest> Paradas { get; set; } = new();
    }

    public class ParadaCreateRequest
    {
        public int IdMunicipio { get; set; }
        public int DiaNumero { get; set; }
        public int Orden { get; set; }
        public DateOnly? FechaVisita { get; set; }
    }

    public class CompartirResultado
    {
        public bool Compartido { get; set; }
        public Guid CodigoCompartir { get; set; }
    }
}