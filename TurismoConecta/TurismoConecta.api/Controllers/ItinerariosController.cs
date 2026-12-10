
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using TurismoConecta.api.DTOs.Itinerarios;
using TurismoConecta.api.Services.Interfaces;
using TurismoConecta.api.Services.Exportacion;
using TurismoConecta.api.Services.Colaboracion;


namespace TurismoConecta.api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ItinerariosController : ControllerBase
    {
        private readonly IItinerarioService _service;
        private readonly IExportarItinerarioService _exportar;
        private readonly IColaboracionItinerarioService _colaboracion;

        public ItinerariosController(IItinerarioService service, IExportarItinerarioService exportar,
            IColaboracionItinerarioService colaboracion)
        {
            _service = service;
            _exportar = exportar;
            _colaboracion = colaboracion;
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Listar()
        {
            var idUsuario = ObtenerIdUsuarioActual();
            return Ok(await _service.ListarPorUsuarioAsync(idUsuario));
        }

        [HttpGet("{id:int}")]
        [Authorize]
        public async Task<IActionResult> ObtenerDetalle(int id)
        {
            var idUsuario = ObtenerIdUsuarioActual();
            var itinerario = await _service.ObtenerDetalleAsync(id, idUsuario);
            return itinerario is null ? NotFound() : Ok(itinerario);
        }

        [HttpGet("compartido/{codigo:guid}")]
        [AllowAnonymous]
        public async Task<IActionResult> ObtenerCompartido(Guid codigo)
        {
            var itinerario = await _service.ObtenerPorCodigoCompartirAsync(codigo);
            return itinerario is null ? NotFound("El enlace no es válido o el itinerario ya no está disponible.") : Ok(itinerario);
        }

        [HttpPost]
        [Authorize]
        public async Task<IActionResult> Crear([FromBody] ItinerarioCreateDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);

            var idUsuario = ObtenerIdUsuarioActual();
            var (exito, error, itinerario) = await _service.CrearAsync(idUsuario, dto);

            if (!exito) return BadRequest(new { mensaje = error });

            return CreatedAtAction(nameof(ObtenerDetalle), new { id = itinerario!.IdItinerario }, itinerario);
        }

        [HttpDelete("{id:int}")]
        [Authorize]
        public async Task<IActionResult> Eliminar(int id)
        {
            var idUsuario = ObtenerIdUsuarioActual();
            var (exito, error) = await _service.EliminarAsync(id, idUsuario);

            if (!exito)
                return error!.Contains("permiso") ? Forbid() : NotFound(error);

            return NoContent();
        }

        [HttpPut("{id:int}")]
        [Authorize]
        public async Task<IActionResult> Actualizar(int id, [FromBody] ItinerarioUpdateDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);

            var r = await _service.ActualizarAsync(id, ObtenerIdUsuarioActual(), dto);

            if (r.Ok) return Ok(r.Itinerario);
            if (r.Conflicto) return Conflict(new { mensaje = r.Error, codigo = "version" });
            if (r.SinPermiso) return StatusCode(StatusCodes.Status403Forbidden, new { mensaje = r.Error });
            if (r.NoEncontrado) return NotFound(new { mensaje = r.Error });
            return BadRequest(new { mensaje = r.Error });
        }

        // ═════════════ COLABORACIÓN (Módulo 8: itinerarios compartidos en vivo) ═════════════

        // GET api/itinerarios/compartidos-conmigo
        [HttpGet("compartidos-conmigo")]
        [Authorize]
        public async Task<IActionResult> CompartidosConmigo() =>
            Ok(await _service.ListarCompartidosConmigoAsync(ObtenerIdUsuarioActual()));

        // GET api/itinerarios/7/colaboradores  → dueño + invitados (el dueño también ve los pendientes)
        [HttpGet("{id:int}/colaboradores")]
        [Authorize]
        public async Task<IActionResult> Colaboradores(int id, CancellationToken ct)
        {
            var (resultado, error, viajeros) = await _colaboracion.ListarAsync(id, ObtenerIdUsuarioActual(), ct);
            return resultado == ResultadoColaboracion.Ok ? Ok(viajeros) : ARespuesta(resultado, error);
        }

        // POST api/itinerarios/7/colaboradores  { email, permiso }
        [HttpPost("{id:int}/colaboradores")]
        [Authorize]
        public async Task<IActionResult> Invitar(int id, [FromBody] InvitarColaboradorDto dto, CancellationToken ct)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var (resultado, error, invitacion) = await _colaboracion.InvitarAsync(id, ObtenerIdUsuarioActual(), dto, ct);
            return resultado == ResultadoColaboracion.Ok ? Ok(invitacion) : ARespuesta(resultado, error);
        }

        // PUT api/itinerarios/7/colaboradores/3  { permiso }
        [HttpPut("{id:int}/colaboradores/{idColaborador:int}")]
        [Authorize]
        public async Task<IActionResult> CambiarPermiso(int id, int idColaborador, [FromBody] CambiarPermisoDto dto, CancellationToken ct)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var (resultado, error) = await _colaboracion.CambiarPermisoAsync(id, idColaborador, ObtenerIdUsuarioActual(), dto.Permiso, ct);
            return ARespuesta(resultado, error);
        }

        // DELETE api/itinerarios/7/colaboradores/3  → el dueño quita a alguien o cancela una invitación
        [HttpDelete("{id:int}/colaboradores/{idColaborador:int}")]
        [Authorize]
        public async Task<IActionResult> Quitar(int id, int idColaborador, CancellationToken ct)
        {
            var (resultado, error) = await _colaboracion.QuitarAsync(id, idColaborador, ObtenerIdUsuarioActual(), ct);
            return ARespuesta(resultado, error);
        }

        // DELETE api/itinerarios/7/colaboradores/yo  → un invitado sale del itinerario
        [HttpDelete("{id:int}/colaboradores/yo")]
        [Authorize]
        public async Task<IActionResult> Salir(int id, CancellationToken ct)
        {
            var (resultado, error) = await _colaboracion.SalirAsync(id, ObtenerIdUsuarioActual(), ct);
            return ARespuesta(resultado, error);
        }

        private IActionResult ARespuesta(ResultadoColaboracion resultado, string? error) => resultado switch
        {
            ResultadoColaboracion.Ok => NoContent(),
            ResultadoColaboracion.NoEncontrado => NotFound(new { mensaje = error }),
            ResultadoColaboracion.SinPermiso => StatusCode(StatusCodes.Status403Forbidden, new { mensaje = error }),
            ResultadoColaboracion.Conflicto => Conflict(new { mensaje = error }),
            _ => BadRequest(new { mensaje = error })
        };


        [HttpPost("{id:int}/compartir")]
        [Authorize]
        public async Task<IActionResult> ToggleCompartir(int id)
        {
            var idUsuario = ObtenerIdUsuarioActual();
            var (exito, error, compartido, codigoCompartir) = await _service.ToggleCompartirAsync(id, idUsuario);

            if (!exito)
                return error!.Contains("permiso") ? Forbid() : NotFound(new { mensaje = error });

            return Ok(new { compartido, codigoCompartir });
        }


        // ═════════════ EXPORTAR (Módulo 5) ═════════════

        // GET api/itinerarios/7/exportar/pdf  |  .../exportar/ics
        [HttpGet("{id:int}/exportar/{formato}")]
        [Authorize]
        public async Task<IActionResult> Exportar(int id, string formato, CancellationToken ct)
        {
            var itinerario = await _exportar.ObtenerAsync(id, ObtenerIdUsuarioActual(), ct);
            return itinerario is null
                ? NotFound(new { mensaje = "El itinerario no existe." })
                : ArchivoExportado(itinerario, formato);
        }

        // GET api/itinerarios/compartido/{codigo}/exportar/pdf  → para quien recibe el enlace público
        [HttpGet("compartido/{codigo:guid}/exportar/{formato}")]
        [AllowAnonymous]
        public async Task<IActionResult> ExportarCompartido(Guid codigo, string formato, CancellationToken ct)
        {
            var itinerario = await _exportar.ObtenerCompartidoAsync(codigo, ct);
            return itinerario is null
                ? NotFound(new { mensaje = "El enlace no es válido o el itinerario ya no es público." })
                : ArchivoExportado(itinerario, formato);
        }

        private IActionResult ArchivoExportado(ItinerarioExportable itinerario, string formato)
        {
            switch (formato.ToLowerInvariant())
            {
                case "pdf":
                    return File(_exportar.GenerarPdf(itinerario), "application/pdf",
                        _exportar.NombreArchivo(itinerario, "pdf"));

                case "xlsx":
                case "excel":
                    return File(_exportar.GenerarExcel(itinerario),
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        _exportar.NombreArchivo(itinerario, "xlsx"));

                case "docx":
                case "word":
                    return File(_exportar.GenerarWord(itinerario),
                        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                        _exportar.NombreArchivo(itinerario, "docx"));

                case "ics":
                    var ics = _exportar.GenerarIcs(itinerario);
                    if (ics is null)
                        return BadRequest(new { mensaje = "Agrega las fechas del viaje para pasarlo a tu calendario." });
                    return File(System.Text.Encoding.UTF8.GetBytes(ics), "text/calendar; charset=utf-8",
                        _exportar.NombreArchivo(itinerario, "ics"));

                default:
                    return BadRequest(new { mensaje = "Formato no soportado. Usa pdf, xlsx, docx o ics." });
            }
        }

        private int ObtenerIdUsuarioActual()
        {
            var idClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            return int.Parse(idClaim!);
        }


    }
}