using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TurismoConecta.api.DTOs.Asistente;
using TurismoConecta.api.Services.Interfaces;

namespace TurismoConecta.api.Controllers;

[ApiController]
[Route("api/[controller]")]
[EnableRateLimiting("asistente")]
public class AsistenteController : ControllerBase
{
    private readonly IAsistenteService _asistente;

    public AsistenteController(IAsistenteService asistente) => _asistente = asistente;

    private int? UsuarioOpcional =>
        int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

    private int UsuarioActual => UsuarioOpcional!.Value;

    /// <summary>Chat con Cóndor Guía (conectado a la BD de Azure SQL y proveedor de IA).</summary>
    [HttpPost("mensaje")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(RespuestaAsistenteDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Mensaje([FromBody] MensajeAsistenteRequestDto dto, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);
        return Ok(await _asistente.ResponderAsync(dto, UsuarioOpcional, ct));
    }

    /// <summary>Guía GPS en vivo durante el recorrido: distancia, lado (mano derecha/izquierda) y oferta del pueblo.</summary>
    [HttpPost("guia-ruta")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(GuiaEnRutaResponseDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GuiaRuta([FromBody] GuiaEnRutaRequestDto dto, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);
        return Ok(await _asistente.AnalizarRutaEnVivoAsync(dto, UsuarioOpcional, ct));
    }

    /// <summary>Registra notificación en tiempo real (SignalR) y envía correo si el turista está a <=500m.</summary>
    [HttpPost("notificar-proximidad")]
    [Authorize]
    [ProducesResponseType(typeof(NotificarProximidadResponseDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> NotificarProximidad([FromBody] NotificarProximidadRequestDto dto, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);
        return Ok(await _asistente.NotificarProximidadAsync(dto, UsuarioActual, ct));
    }

    /// <summary>Recomendaciones potenciadas con IA + ML.NET + búsquedas recientes del turista.</summary>
    [HttpPost("recomendaciones-ia")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(RecomendacionIaResponseDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RecomendacionesIa([FromBody] RecomendacionIaRequestDto dto, CancellationToken ct)
    {
        return Ok(await _asistente.RecomendarConIaAsync(dto, UsuarioOpcional, ct));
    }
}
