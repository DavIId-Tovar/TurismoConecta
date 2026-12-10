using TurismoConecta.api.DTOs.Asistente;

namespace TurismoConecta.api.Services.Interfaces;

public interface IAsistenteService
{
    Task<RespuestaAsistenteDto> ResponderAsync(MensajeAsistenteRequestDto solicitud, int? idUsuario, CancellationToken ct = default);
    Task<GuiaEnRutaResponseDto> AnalizarRutaEnVivoAsync(GuiaEnRutaRequestDto solicitud, int? idUsuario, CancellationToken ct = default);
    Task<NotificarProximidadResponseDto> NotificarProximidadAsync(NotificarProximidadRequestDto solicitud, int idUsuario, CancellationToken ct = default);
    Task<RecomendacionIaResponseDto> RecomendarConIaAsync(RecomendacionIaRequestDto solicitud, int? idUsuario, CancellationToken ct = default);
}
