using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TurismoConecta.api.Constants;
using TurismoConecta.api.DTOs.Admin;
using TurismoConecta.api.Services.Interfaces;

namespace TurismoConecta.api.Controllers;

[ApiController]
[Route("api/carga-masiva")]
[Authorize(Roles = Roles.AdminGeneral)]
public class CargaMasivaController : ControllerBase
{
    private readonly ICargaMasivaService _servicio;

    public CargaMasivaController(ICargaMasivaService servicio) => _servicio = servicio;

    [HttpGet("plantilla/{tipo}")]
    public IActionResult Plantilla(string tipo)
    {
        try
        {
            var bytes = _servicio.GenerarPlantillaExcel(tipo);
            return File(bytes,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"plantilla-{tipo.ToLowerInvariant()}.xlsx");
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [HttpPost("importar/{tipo}")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> Importar(string tipo, IFormFile? archivo, CancellationToken ct)
    {
        if (archivo is null || archivo.Length == 0)
            return BadRequest(new { mensaje = "Selecciona un archivo Excel (.xlsx) o CSV (.csv)." });

        var idUsuario = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);

        try
        {
            await using var flujo = archivo.OpenReadStream();
            var resultado = await _servicio.ImportarAsync(tipo, flujo, archivo.FileName, idUsuario, ct);
            return Ok(resultado);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }
}
