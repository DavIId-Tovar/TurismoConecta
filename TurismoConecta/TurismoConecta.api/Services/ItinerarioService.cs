// Services/ItinerarioService.cs
using Microsoft.EntityFrameworkCore;
using TurismoConecta.api.Data;
using TurismoConecta.api.DTOs.Itinerarios;
using TurismoConecta.api.Models;
using TurismoConecta.api.Services.Interfaces;
using TurismoConecta.api.Services.Colaboracion;
using TurismoConecta.api.Constants;

namespace TurismoConecta.api.Services
{
    public class ItinerarioService : IItinerarioService
    {
        private readonly AppDbContext _db;
        private readonly ILogger<ItinerarioService> _logger;
        private readonly IRecomendacionService _recomendaciones;
        private readonly IColaboracionItinerarioService _colaboracion;

        public ItinerarioService(AppDbContext db, ILogger<ItinerarioService> logger, IRecomendacionService recomendaciones,
            IColaboracionItinerarioService colaboracion)
        {
            _db = db;
            _logger = logger;
            _recomendaciones = recomendaciones;
            _colaboracion = colaboracion;
        }

        /// <summary>
        /// Km y minutos estimados desde la parada anterior (mismo cálculo que el resumen de Crear itinerario).
        /// Si la estimación falla, el itinerario se guarda igual, solo sin tramos.
        /// </summary>
        private async Task AsignarTramosAsync(ICollection<ItinerarioDetalle> paradas)
        {
            var enOrden = paradas.OrderBy(p => p.DiaNumero).ThenBy(p => p.Orden).ToList();

            try
            {
                var ruta = await _recomendaciones.EstimarRutaAsync(enOrden.Select(p => p.IdMunicipio).ToList(), optimizar: false);

                // Un tramo por parada y en el mismo orden (los municipios ya se validaron como activos)
                foreach (var (parada, tramo) in enOrden.Zip(ruta.Tramos))
                {
                    if (parada.IdMunicipio != tramo.IdMunicipio) continue;
                    parada.DistanciaKm = tramo.KmDesdeAnterior;
                    parada.TiempoEstimadoMin = tramo.MinutosDesdeAnterior;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudieron estimar los tramos del itinerario");
            }
        }

        /// <summary>Itinerarios guardados antes de calcular tramos: se completan al leerlos (sin tocar la BD).</summary>
        private async Task<ItinerarioResponseDto> CompletarTramosAsync(ItinerarioResponseDto dto)
        {
            if (dto.Paradas.Count < 2 || dto.Paradas.Skip(1).All(p => p.DistanciaKm is not null)) return dto;

            try
            {
                var ruta = await _recomendaciones.EstimarRutaAsync(dto.Paradas.Select(p => p.IdMunicipio).ToList(), optimizar: false);
                foreach (var (parada, tramo) in dto.Paradas.Zip(ruta.Tramos))
                {
                    if (parada.IdMunicipio != tramo.IdMunicipio || parada.DistanciaKm is not null) continue;
                    parada.DistanciaKm = tramo.KmDesdeAnterior;
                    parada.TiempoEstimadoMin = tramo.MinutosDesdeAnterior;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudieron completar los tramos del itinerario {IdItinerario}", dto.IdItinerario);
            }

            return dto;
        }

        public async Task<List<ItinerarioListadoDto>> ListarPorUsuarioAsync(int idUsuario)
        {
            return await _db.Itinerarios
                .Where(i => i.IdUsuario == idUsuario)
                .OrderByDescending(i => i.FechaCreacion)
                .Select(i => new ItinerarioListadoDto
                {
                    IdItinerario = i.IdItinerario,
                    Nombre = i.Nombre,
                    FechaInicio = i.FechaInicio,
                    FechaFin = i.FechaFin,
                    CantidadParadas = i.ItinerarioDetalles.Count
                })
                .ToListAsync();
        }

        // "Compartidos conmigo": itinerarios de otros donde el usuario es Editor o Lector
        public async Task<List<ItinerarioListadoDto>> ListarCompartidosConmigoAsync(int idUsuario)
        {
            return await _db.ItinerarioColaboradores
                .Where(c => c.IdUsuario == idUsuario)
                .OrderByDescending(c => c.FechaAceptacion)
                .Select(c => new ItinerarioListadoDto
                {
                    IdItinerario = c.IdItinerario,
                    Nombre = c.IdItinerarioNavigation.Nombre,
                    FechaInicio = c.IdItinerarioNavigation.FechaInicio,
                    FechaFin = c.IdItinerarioNavigation.FechaFin,
                    CantidadParadas = c.IdItinerarioNavigation.ItinerarioDetalles.Count,
                    NombreDueno = c.IdItinerarioNavigation.IdUsuarioNavigation.Nombre + " " + c.IdItinerarioNavigation.IdUsuarioNavigation.Apellido,
                    MiPermiso = c.Permiso
                })
                .ToListAsync();
        }

        // Dueño, Editor o Lector: los tres lo ven (también para exportarlo)
        public async Task<ItinerarioResponseDto?> ObtenerDetalleAsync(int idItinerario, int idUsuario)
        {
            var acceso = await _colaboracion.ObtenerAccesoAsync(idItinerario, idUsuario);
            if (acceso == AccesoItinerario.Ninguno) return null;

            var itinerario = await _db.Itinerarios
                .AsNoTracking()
                .Include(i => i.IdUsuarioNavigation)
                .Include(i => i.ItinerarioDetalles)
                    .ThenInclude(d => d.IdMunicipioNavigation)
                .FirstOrDefaultAsync(i => i.IdItinerario == idItinerario);

            if (itinerario is null) return null;

            var dto = MapearAResponse(itinerario);
            dto.MiPermiso = acceso switch
            {
                AccesoItinerario.Dueno => PermisosItinerario.Dueno,
                AccesoItinerario.Editor => PermisosItinerario.Editor,
                _ => PermisosItinerario.Lector
            };
            return await CompletarTramosAsync(dto);
        }

        public async Task<ItinerarioResponseDto?> ObtenerPorCodigoCompartirAsync(Guid codigo)
        {
            var itinerario = await _db.Itinerarios
                .AsNoTracking()
                .Include(i => i.IdUsuarioNavigation)
                .Include(i => i.ItinerarioDetalles)
                    .ThenInclude(d => d.IdMunicipioNavigation)
                .FirstOrDefaultAsync(i => i.CodigoCompartir == codigo && i.Compartido);

            return itinerario is null ? null : await CompletarTramosAsync(MapearAResponse(itinerario));
        }

        public async Task<(bool exito, string? error, ItinerarioResponseDto? itinerario)> CrearAsync(int idUsuario, ItinerarioCreateDto dto)
        {
            try
            {
                var idsMunicipios = dto.Paradas.Select(p => p.IdMunicipio).Distinct().ToList();
                var municipiosExistentes = await _db.Municipios
                    .Where(m => idsMunicipios.Contains(m.IdMunicipio) && m.Activo)
                    .Select(m => m.IdMunicipio)
                    .ToListAsync();

                if (municipiosExistentes.Count != idsMunicipios.Count)
                    return (false, "Uno o más municipios seleccionados no existen o no están activos.", null);

                var nuevoItinerario = new Itinerario
                {
                    IdUsuario = idUsuario,
                    Nombre = dto.Nombre,
                    FechaInicio = dto.FechaInicio,
                    FechaFin = dto.FechaFin,
                    Observaciones = dto.Observaciones,
                    Compartido = false,
                    CodigoCompartir = Guid.NewGuid(),
                    FechaCreacion = DateTime.UtcNow,
                    Version = 1
                };

                foreach (var parada in dto.Paradas)
                {
                    nuevoItinerario.ItinerarioDetalles.Add(new ItinerarioDetalle
                    {
                        IdMunicipio = parada.IdMunicipio,
                        DiaNumero = parada.DiaNumero,
                        Orden = parada.Orden,
                        FechaVisita = parada.FechaVisita
                    });
                }

                await AsignarTramosAsync(nuevoItinerario.ItinerarioDetalles);

                _db.Itinerarios.Add(nuevoItinerario);
                await _db.SaveChangesAsync();

                _logger.LogInformation("Itinerario {IdItinerario} creado por usuario {IdUsuario} con {Cantidad} paradas",
                    nuevoItinerario.IdItinerario, idUsuario, dto.Paradas.Count);

                return (true, null, await ObtenerDetalleAsync(nuevoItinerario.IdItinerario, idUsuario));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al crear itinerario para usuario {IdUsuario}", idUsuario);
                return (false, $"Error al guardar el itinerario: {ex.Message}", null);
            }
        }

        public async Task<(bool exito, string? error)> EliminarAsync(int idItinerario, int idUsuario)
        {
            var itinerario = await _db.Itinerarios
                .FirstOrDefaultAsync(i => i.IdItinerario == idItinerario);

            if (itinerario is null)
                return (false, "El itinerario no existe.");

            if (itinerario.IdUsuario != idUsuario)
                return (false, "No tienes permiso para eliminar este itinerario.");

            // Los colaboradores se borran en cascada: antes se guarda a quién avisar
            var colaboradores = await _db.ItinerarioColaboradores
                .Where(c => c.IdItinerario == idItinerario && c.IdUsuario != null)
                .Select(c => c.IdUsuario!.Value)
                .ToListAsync();

            _db.Itinerarios.Remove(itinerario);
            await _db.SaveChangesAsync();

            await _colaboracion.AvisarEliminadoAsync(idItinerario, itinerario.Nombre, colaboradores);
            return (true, null);
        }

        /// <summary>
        /// Guardar cambios: el dueño o un Editor. Si dto.Version no es la actual, alguien guardó
        /// después de que el usuario abrió la pantalla → conflicto (409) en vez de pisar sus cambios.
        /// </summary>
        public async Task<ResultadoActualizacion> ActualizarAsync(int idItinerario, int idUsuario, ItinerarioUpdateDto dto)
        {
            // 1. Buscamos el itinerario y verificamos el permiso (dueño o editor)
            var itinerario = await _db.Itinerarios
                .Include(i => i.ItinerarioDetalles)
                    .ThenInclude(d => d.IdMunicipioNavigation)
                .FirstOrDefaultAsync(i => i.IdItinerario == idItinerario);

            var acceso = await _colaboracion.ObtenerAccesoAsync(idItinerario, idUsuario);
            if (itinerario is null || acceso == AccesoItinerario.Ninguno)
                return ResultadoActualizacion.Fallo("El itinerario no existe.", noEncontrado: true);

            if (acceso == AccesoItinerario.Lector)
                return ResultadoActualizacion.Fallo("No tienes permiso para editar este itinerario.", sinPermiso: true);

            if (dto.Version is int version && version != itinerario.Version)
                return ResultadoActualizacion.ConflictoDeVersion();

            // 2. Validamos que todos los municipios de las nuevas paradas existan y estén activos
            var idsMunicipios = dto.Paradas.Select(p => p.IdMunicipio).Distinct().ToList();
            var municipiosExistentes = await _db.Municipios
                .Where(m => idsMunicipios.Contains(m.IdMunicipio) && m.Activo)
                .Select(m => new { m.IdMunicipio, m.Nombre })
                .ToListAsync();

            if (municipiosExistentes.Count != idsMunicipios.Count)
                return ResultadoActualizacion.Fallo("Uno o más municipios no existen o no están activos.");

            // Para el aviso en vivo: cómo estaba antes del cambio
            var nombreAntes = itinerario.Nombre;
            var inicioAntes = itinerario.FechaInicio;
            var finAntes = itinerario.FechaFin;
            var notasAntes = itinerario.Observaciones;
            var paradasAntes = itinerario.ItinerarioDetalles
                .OrderBy(d => d.DiaNumero).ThenBy(d => d.Orden)
                .Select(d => (d.IdMunicipio, Nombre: d.IdMunicipioNavigation?.Nombre ?? "un municipio"))
                .ToList();

            // 3. Actualizamos los campos del itinerario
            itinerario.Nombre = dto.Nombre;
            itinerario.FechaInicio = dto.FechaInicio;
            itinerario.FechaFin = dto.FechaFin;
            itinerario.Observaciones = dto.Observaciones;
            itinerario.Version++;

            // 4. Borramos las paradas antiguas y las reemplazamos con las nuevas
            //    Esta estrategia se llama "delete-and-reinsert" — es la más simple
            //    cuando el usuario puede reordenar libremente las paradas
            _db.ItinerarioDetalles.RemoveRange(itinerario.ItinerarioDetalles);

            foreach (var parada in dto.Paradas)
            {
                itinerario.ItinerarioDetalles.Add(new ItinerarioDetalle
                {
                    IdMunicipio = parada.IdMunicipio,
                    DiaNumero = parada.DiaNumero,
                    Orden = parada.Orden,
                    FechaVisita = parada.FechaVisita
                });
            }

            await AsignarTramosAsync(itinerario.ItinerarioDetalles.Where(d => d.IdItinerarioDetalle == 0).ToList());

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                // Otro guardado entró entre la lectura y este (Version es token de concurrencia)
                return ResultadoActualizacion.ConflictoDeVersion();
            }

            // 5. Aviso en vivo a quienes lo tienen abierto + notificación a los demás
            var nombres = municipiosExistentes.ToDictionary(m => m.IdMunicipio, m => m.Nombre);
            var resumen = ResumirCambios(nombreAntes, inicioAntes, finAntes, notasAntes, paradasAntes, dto, nombres);
            var editor = await _db.Usuarios.Where(u => u.IdUsuario == idUsuario)
                .Select(u => u.Nombre + " " + u.Apellido).FirstAsync();

            try
            {
                await _colaboracion.AvisarCambioAsync(idItinerario, itinerario.Nombre, itinerario.Version, idUsuario, editor, resumen);
            }
            catch (Exception ex)
            {
                // El guardado ya quedó: si el aviso en vivo falla, solo se registra
                _logger.LogWarning(ex, "No se pudo avisar el cambio del itinerario {IdItinerario}", idItinerario);
            }

            // 6. Se devuelve como lo ve quien guardó (con sus permisos y la versión nueva)
            return ResultadoActualizacion.Exito((await ObtenerDetalleAsync(idItinerario, idUsuario))!);
        }

        /// <summary>"agregó Paipa · quitó Ráquira · cambió las fechas"</summary>
        private static string ResumirCambios(string nombreAntes, DateOnly? inicioAntes, DateOnly? finAntes, string? notasAntes,
            List<(int IdMunicipio, string Nombre)> paradasAntes, ItinerarioUpdateDto dto, Dictionary<int, string> nombres)
        {
            var cambios = new List<string>();
            var idsAntes = paradasAntes.Select(p => p.IdMunicipio).ToList();
            var idsDespues = dto.Paradas.OrderBy(p => p.DiaNumero).ThenBy(p => p.Orden).Select(p => p.IdMunicipio).ToList();

            var agregados = idsDespues.Except(idsAntes).Select(id => nombres.GetValueOrDefault(id, "un municipio")).ToList();
            var quitados = paradasAntes.Where(p => !idsDespues.Contains(p.IdMunicipio)).Select(p => p.Nombre).ToList();

            if (agregados.Count > 0) cambios.Add($"agregó {UnirNombres(agregados)}");
            if (quitados.Count > 0) cambios.Add($"quitó {UnirNombres(quitados)}");
            if (agregados.Count == 0 && quitados.Count == 0 && !idsAntes.SequenceEqual(idsDespues))
                cambios.Add("cambió el orden de las paradas");
            if (inicioAntes != dto.FechaInicio || finAntes != dto.FechaFin) cambios.Add("cambió las fechas");
            if (nombreAntes != dto.Nombre) cambios.Add($"le cambió el nombre a «{dto.Nombre}»");
            if ((notasAntes ?? "") != (dto.Observaciones ?? "")) cambios.Add("editó las notas");

            return cambios.Count == 0 ? "guardó sin cambios" : string.Join(" · ", cambios);
        }

        private static string UnirNombres(List<string> nombres) => nombres.Count switch
        {
            1 => nombres[0],
            2 => $"{nombres[0]} y {nombres[1]}",
            _ => $"{string.Join(", ", nombres.Take(nombres.Count - 1))} y {nombres[^1]}"
        };

        public async Task<(bool exito, string? error, bool compartido, Guid codigoCompartir)> ToggleCompartirAsync(int idItinerario, int idUsuario)
        {
            var itinerario = await _db.Itinerarios
                .FirstOrDefaultAsync(i => i.IdItinerario == idItinerario);

            if (itinerario is null)
                return (false, "El itinerario no existe.", false, Guid.Empty);

            if (itinerario.IdUsuario != idUsuario)
                return (false, "No tienes permiso para compartir este itinerario.", false, Guid.Empty);

            // Invierte el estado: si estaba compartido lo priva, si estaba privado lo comparte
            itinerario.Compartido = !itinerario.Compartido;
            await _db.SaveChangesAsync();

            return (true, null, itinerario.Compartido, itinerario.CodigoCompartir);
        }




        private static ItinerarioResponseDto MapearAResponse(Itinerario i)
        {
            return new ItinerarioResponseDto
            {
                IdItinerario = i.IdItinerario,
                Nombre = i.Nombre,
                FechaInicio = i.FechaInicio,
                FechaFin = i.FechaFin,
                Compartido = i.Compartido,
                CodigoCompartir = i.CodigoCompartir,
                Observaciones = i.Observaciones,
                FechaCreacion = i.FechaCreacion,
                Version = i.Version,
                NombreDueno = i.IdUsuarioNavigation is null ? "" : $"{i.IdUsuarioNavigation.Nombre} {i.IdUsuarioNavigation.Apellido}",
                Paradas =i.ItinerarioDetalles
                    .OrderBy(d => d.DiaNumero).ThenBy(d => d.Orden)
                    .Select(d => new ParadaResponseDto
                    {
                        IdItinerarioDetalle = d.IdItinerarioDetalle,
                        IdMunicipio = d.IdMunicipio,
                        NombreMunicipio = d.IdMunicipioNavigation?.Nombre ?? "Municipio",
                        ImagenUrl = d.IdMunicipioNavigation?.ImagenUrl,
                        DiaNumero = d.DiaNumero,
                        Orden = d.Orden,
                        FechaVisita = d.FechaVisita,
                        DistanciaKm = d.DistanciaKm,
                        TiempoEstimadoMin = d.TiempoEstimadoMin,
                        Latitud = (double?)d.IdMunicipioNavigation?.Latitud,
                        Longitud = (double?)d.IdMunicipioNavigation?.Longitud
                    }).ToList()
            };
        }
    }
}