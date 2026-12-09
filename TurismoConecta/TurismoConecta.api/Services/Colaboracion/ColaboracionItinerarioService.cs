using System.Net;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TurismoConecta.api.Constants;
using TurismoConecta.api.Data;
using TurismoConecta.api.DTOs.Itinerarios;
using TurismoConecta.api.Hubs;
using TurismoConecta.api.Models;
using TurismoConecta.api.Services.Interfaces;

namespace TurismoConecta.api.Services.Colaboracion;

public enum AccesoItinerario { Ninguno, Lector, Editor, Dueno }

public interface IColaboracionItinerarioService
{
    Task<AccesoItinerario> ObtenerAccesoAsync(int idItinerario, int idUsuario, CancellationToken ct = default);

    /// <summary>Id del itinerario si el código es de uno público; null si no.</summary>
    Task<int?> IdPublicoAsync(Guid codigo, CancellationToken ct = default);

    Task<(ResultadoColaboracion resultado, string? error, ViajerosDto? viajeros)> ListarAsync(int idItinerario, int idUsuario, CancellationToken ct = default);
    Task<(ResultadoColaboracion resultado, string? error, InvitacionResultadoDto? invitacion)> InvitarAsync(int idItinerario, int idUsuario, InvitarColaboradorDto dto, CancellationToken ct = default);
    Task<(ResultadoColaboracion resultado, string? error)> CambiarPermisoAsync(int idItinerario, int idColaborador, int idUsuario, string permiso, CancellationToken ct = default);
    Task<(ResultadoColaboracion resultado, string? error)> QuitarAsync(int idItinerario, int idColaborador, int idUsuario, CancellationToken ct = default);
    Task<(ResultadoColaboracion resultado, string? error)> SalirAsync(int idItinerario, int idUsuario, CancellationToken ct = default);

    /// <summary>Al confirmar el correo: las invitaciones pendientes de ese correo pasan a la cuenta. Devuelve cuántas.</summary>
    Task<int> ActivarInvitacionesPendientesAsync(Usuario usuario, CancellationToken ct = default);

    /// <summary>Alguien guardó: avisa en vivo al grupo y notifica (con freno) a quien no lo tiene abierto.</summary>
    Task AvisarCambioAsync(int idItinerario, string nombreItinerario, int version, int idEditor, string nombreEditor, string resumen, CancellationToken ct = default);

    Task AvisarEliminadoAsync(int idItinerario, string nombreItinerario, IReadOnlyCollection<int> idsColaboradores, CancellationToken ct = default);
}

/// <summary>
/// Itinerarios colaborativos (Módulo 8): invitaciones por correo, permisos Editor/Lector,
/// invitaciones pendientes para correos sin cuenta y avisos en vivo por SignalR.
/// </summary>
public class ColaboracionItinerarioService : IColaboracionItinerarioService
{
    private static readonly TimeSpan FrenoNotificacionEdicion = TimeSpan.FromMinutes(10);

    private readonly AppDbContext _db;
    private readonly INotificacionService _notificaciones;
    private readonly IEmailService _email;
    private readonly IHubContext<ItinerariosHub> _hub;
    private readonly PresenciaItinerarios _presencia;
    private readonly IMemoryCache _cache;
    private readonly IConfiguration _config;
    private readonly ILogger<ColaboracionItinerarioService> _logger;

    public ColaboracionItinerarioService(AppDbContext db, INotificacionService notificaciones, IEmailService email,
        IHubContext<ItinerariosHub> hub, PresenciaItinerarios presencia, IMemoryCache cache,
        IConfiguration config, ILogger<ColaboracionItinerarioService> logger)
    {
        _db = db;
        _notificaciones = notificaciones;
        _email = email;
        _hub = hub;
        _presencia = presencia;
        _cache = cache;
        _config = config;
        _logger = logger;
    }

    // ═════════════ ACCESO ═════════════

    public async Task<AccesoItinerario> ObtenerAccesoAsync(int idItinerario, int idUsuario, CancellationToken ct = default)
    {
        var datos = await _db.Itinerarios.AsNoTracking()
            .Where(i => i.IdItinerario == idItinerario)
            .Select(i => new
            {
                i.IdUsuario,
                Permiso = i.ItinerarioColaboradores
                    .Where(c => c.IdUsuario == idUsuario)
                    .Select(c => c.Permiso)
                    .FirstOrDefault()
            })
            .FirstOrDefaultAsync(ct);

        if (datos is null) return AccesoItinerario.Ninguno;
        if (datos.IdUsuario == idUsuario) return AccesoItinerario.Dueno;
        return datos.Permiso switch
        {
            PermisosItinerario.Editor => AccesoItinerario.Editor,
            PermisosItinerario.Lector => AccesoItinerario.Lector,
            _ => AccesoItinerario.Ninguno
        };
    }

    public async Task<int?> IdPublicoAsync(Guid codigo, CancellationToken ct = default) =>
        await _db.Itinerarios.AsNoTracking()
            .Where(i => i.CodigoCompartir == codigo && i.Compartido)
            .Select(i => (int?)i.IdItinerario)
            .FirstOrDefaultAsync(ct);

    // ═════════════ LISTAR ═════════════

    public async Task<(ResultadoColaboracion resultado, string? error, ViajerosDto? viajeros)> ListarAsync(int idItinerario, int idUsuario, CancellationToken ct = default)
    {
        var acceso = await ObtenerAccesoAsync(idItinerario, idUsuario, ct);
        if (acceso == AccesoItinerario.Ninguno)
            return (ResultadoColaboracion.NoEncontrado, "El itinerario no existe.", null);

        var itinerario = await _db.Itinerarios.AsNoTracking()
            .Where(i => i.IdItinerario == idItinerario)
            .Select(i => new
            {
                Dueno = new ViajeroDto
                {
                    IdUsuario = i.IdUsuario,
                    Nombre = i.IdUsuarioNavigation.Nombre + " " + i.IdUsuarioNavigation.Apellido,
                    Email = i.IdUsuarioNavigation.Email,
                    FotoUrl = i.IdUsuarioNavigation.FotoUrl,
                    Permiso = PermisosItinerario.Dueno
                },
                Colaboradores = i.ItinerarioColaboradores
                    .OrderBy(c => c.IdUsuario == null).ThenBy(c => c.FechaInvitacion)
                    .Select(c => new ViajeroDto
                    {
                        IdColaborador = c.IdItinerarioColaborador,
                        IdUsuario = c.IdUsuario,
                        Nombre = c.IdUsuarioNavigation != null
                            ? c.IdUsuarioNavigation.Nombre + " " + c.IdUsuarioNavigation.Apellido
                            : c.EmailInvitado,
                        Email = c.EmailInvitado,
                        FotoUrl = c.IdUsuarioNavigation != null ? c.IdUsuarioNavigation.FotoUrl : null,
                        Permiso = c.Permiso,
                        Pendiente = c.IdUsuario == null,
                        FechaInvitacion = c.FechaInvitacion
                    })
                    .ToList()
            })
            .FirstAsync(ct);

        var esDueno = acceso == AccesoItinerario.Dueno;
        var viajeros = new List<ViajeroDto> { itinerario.Dueno };
        // Los correos de los demás solo los ve el dueño (los colaboradores ven nombres)
        viajeros.AddRange(itinerario.Colaboradores.Select(c =>
        {
            if (!esDueno && !c.Pendiente) c.Email = string.Empty;
            return c;
        }).Where(c => esDueno || !c.Pendiente));
        if (!esDueno) itinerario.Dueno.Email = string.Empty;

        return (ResultadoColaboracion.Ok, null, new ViajerosDto { Viajeros = viajeros, PuedeGestionar = esDueno });
    }

    // ═════════════ INVITAR ═════════════

    public async Task<(ResultadoColaboracion resultado, string? error, InvitacionResultadoDto? invitacion)> InvitarAsync(
        int idItinerario, int idUsuario, InvitarColaboradorDto dto, CancellationToken ct = default)
    {
        if (!PermisosItinerario.Asignables.Contains(dto.Permiso))
            return (ResultadoColaboracion.Invalido, "El permiso debe ser Editor o Lector.", null);

        var itinerario = await _db.Itinerarios
            .Include(i => i.IdUsuarioNavigation)
            .FirstOrDefaultAsync(i => i.IdItinerario == idItinerario, ct);
        if (itinerario is null) return (ResultadoColaboracion.NoEncontrado, "El itinerario no existe.", null);
        if (itinerario.IdUsuario != idUsuario)
            return (await ObtenerAccesoAsync(idItinerario, idUsuario, ct)) == AccesoItinerario.Ninguno
                ? (ResultadoColaboracion.NoEncontrado, "El itinerario no existe.", null)
                : (ResultadoColaboracion.SinPermiso, "Solo el dueño del itinerario puede invitar.", null);

        var email = dto.Email.Trim().ToLowerInvariant();
        if (email == itinerario.IdUsuarioNavigation.Email.Trim().ToLowerInvariant())
            return (ResultadoColaboracion.Invalido, "Ese es tu propio correo: ya eres el dueño del itinerario.", null);

        var yaInvitados = await _db.ItinerarioColaboradores
            .Where(c => c.IdItinerario == idItinerario)
            .Select(c => c.EmailInvitado)
            .ToListAsync(ct);
        if (yaInvitados.Contains(email))
            return (ResultadoColaboracion.Conflicto, "Esa persona ya está invitada a este itinerario.", null);
        if (yaInvitados.Count >= PermisosItinerario.MaxColaboradores)
            return (ResultadoColaboracion.Invalido, $"Un itinerario admite hasta {PermisosItinerario.MaxColaboradores} invitados.", null);

        // Solo se une de inmediato una cuenta activa con el correo confirmado:
        // si no, cualquiera que registre ese correo sin confirmarlo vería el itinerario.
        var cuenta = await _db.Usuarios.FirstOrDefaultAsync(u => u.Email == email, ct);
        if (cuenta is not null && !cuenta.Activo)
            return (ResultadoColaboracion.Invalido, "La cuenta de ese correo está desactivada.", null);

        var confirmada = cuenta is { EmailConfirmado: true };
        var colaborador = new ItinerarioColaborador
        {
            IdItinerario = idItinerario,
            IdUsuario = confirmada ? cuenta!.IdUsuario : null,
            EmailInvitado = email,
            Permiso = dto.Permiso,
            IdUsuarioInvito = idUsuario,
            FechaInvitacion = DateTime.Now,
            FechaAceptacion = confirmada ? DateTime.Now : null
        };
        _db.ItinerarioColaboradores.Add(colaborador);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Dos invitaciones al mismo correo al mismo tiempo: la segunda choca con el índice único
            return (ResultadoColaboracion.Conflicto, "Esa persona ya está invitada a este itinerario.", null);
        }

        var dueno = $"{itinerario.IdUsuarioNavigation.Nombre} {itinerario.IdUsuarioNavigation.Apellido}";
        var permisoTexto = dto.Permiso == PermisosItinerario.Editor ? "puede editarlo" : "puede verlo";
        var resultado = new InvitacionResultadoDto
        {
            Viajero = new ViajeroDto
            {
                IdColaborador = colaborador.IdItinerarioColaborador,
                IdUsuario = colaborador.IdUsuario,
                Nombre = confirmada ? $"{cuenta!.Nombre} {cuenta.Apellido}" : email,
                Email = email,
                FotoUrl = confirmada ? cuenta!.FotoUrl : null,
                Permiso = dto.Permiso,
                Pendiente = !confirmada,
                FechaInvitacion = colaborador.FechaInvitacion
            },
            Pendiente = !confirmada
        };

        if (confirmada)
        {
            await _notificaciones.EnviarAsync(cuenta!.IdUsuario, CodigosNotificacion.ItinerarioInvitacion,
                $"{dueno} te invitó a su itinerario «{itinerario.Nombre}» ({permisoTexto}).", ct);
            resultado.Mensaje = $"Listo: {resultado.Viajero.Nombre} ya puede ver el itinerario y recibió una notificación.";
        }
        else if (cuenta is not null)
        {
            // Tiene cuenta pero no ha confirmado el correo: se le avisa en la app y queda pendiente
            await _notificaciones.EnviarAsync(cuenta.IdUsuario, CodigosNotificacion.ItinerarioInvitacion,
                $"{dueno} te invitó a «{itinerario.Nombre}». Confirma tu correo para verlo.", ct);
            resultado.Mensaje = "Esa persona tiene cuenta, pero aún no confirma su correo. Se unirá en cuanto lo confirme.";
        }
        else
        {
            resultado.CorreoEnviado = await EnviarInvitacionPorCorreoAsync(email, dueno, itinerario.Nombre, dto.Permiso);
            resultado.Mensaje = resultado.CorreoEnviado
                ? $"{email} aún no tiene cuenta: le enviamos un correo para registrarse. Al confirmar su correo verá el itinerario."
                : $"{email} aún no tiene cuenta y no pudimos enviarle el correo. Pídele que se registre con ese correo.";
        }

        return (ResultadoColaboracion.Ok, null, resultado);
    }

    private async Task<bool> EnviarInvitacionPorCorreoAsync(string email, string dueno, string nombreItinerario, string permiso)
    {
        try
        {
            var frontend = _config["App:FrontendUrl"]?.TrimEnd('/')
                ?? throw new InvalidOperationException("Falta 'App:FrontendUrl' en appsettings.json");
            var enlace = $"{frontend}/register?email={Uri.EscapeDataString(email)}&invitacion=1";
            var accion = permiso == PermisosItinerario.Editor ? "planearlo juntos" : "verlo";

            var duenoSeguro = WebUtility.HtmlEncode(dueno);
            var nombreSeguro = WebUtility.HtmlEncode(nombreItinerario);
            var enlaceSeguro = WebUtility.HtmlEncode(enlace);

            var cuerpo = $@"
<div style=""font-family:Segoe UI,Arial,sans-serif;max-width:520px;margin:0 auto;color:#1f2937"">
  <h2 style=""color:#213B31;margin-bottom:8px"">{duenoSeguro} te invitó a un viaje por Boyacá</h2>
  <p>Te compartió su itinerario <strong>«{nombreSeguro}»</strong> en <strong>TurismoConecta</strong> para {accion}.</p>
  <p>Crea tu cuenta <strong>con este mismo correo</strong> y confírmalo: el itinerario aparecerá en <em>Mis itinerarios → Compartidos conmigo</em>.</p>
  <p style=""text-align:center;margin:28px 0"">
    <a href=""{enlaceSeguro}"" style=""background:#213B31;color:#ffffff;padding:12px 24px;border-radius:8px;text-decoration:none;font-weight:600"">Crear mi cuenta</a>
  </p>
  <p style=""font-size:12px;color:#9ca3af;word-break:break-all"">Si el botón no funciona, copia este enlace en tu navegador:<br>{enlaceSeguro}</p>
</div>";

            await _email.EnviarCorreoAsync(email, $"{dueno} te invitó a «{nombreItinerario}» - TurismoConecta", cuerpo);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo enviar la invitación por correo del itinerario");
            return false;
        }
    }

    // ═════════════ CAMBIAR PERMISO / QUITAR / SALIR ═════════════

    public async Task<(ResultadoColaboracion resultado, string? error)> CambiarPermisoAsync(
        int idItinerario, int idColaborador, int idUsuario, string permiso, CancellationToken ct = default)
    {
        if (!PermisosItinerario.Asignables.Contains(permiso))
            return (ResultadoColaboracion.Invalido, "El permiso debe ser Editor o Lector.");

        var (resultado, error, colaborador) = await BuscarComoDuenoAsync(idItinerario, idColaborador, idUsuario, ct);
        if (resultado != ResultadoColaboracion.Ok) return (resultado, error);
        if (colaborador!.Permiso == permiso) return (ResultadoColaboracion.Ok, null);

        colaborador.Permiso = permiso;
        await _db.SaveChangesAsync(ct);

        if (colaborador.IdUsuario is int id)
            await _hub.Clients.Group(ItinerariosHub.Grupo(idItinerario))
                .SendAsync("AccesoCambiado", idItinerario, id, permiso, ct);

        return (ResultadoColaboracion.Ok, null);
    }

    public async Task<(ResultadoColaboracion resultado, string? error)> QuitarAsync(
        int idItinerario, int idColaborador, int idUsuario, CancellationToken ct = default)
    {
        var (resultado, error, colaborador) = await BuscarComoDuenoAsync(idItinerario, idColaborador, idUsuario, ct);
        if (resultado != ResultadoColaboracion.Ok) return (resultado, error);

        _db.ItinerarioColaboradores.Remove(colaborador!);
        await _db.SaveChangesAsync(ct);

        if (colaborador!.IdUsuario is int id)
        {
            var nombre = await _db.Itinerarios.Where(i => i.IdItinerario == idItinerario).Select(i => i.Nombre).FirstAsync(ct);
            await _notificaciones.EnviarAsync(id, CodigosNotificacion.ItinerarioInvitacion,
                $"Ya no participas en el itinerario «{nombre}».", ct);
            await SacarDelGrupoAsync(idItinerario, id, ct);
        }

        return (ResultadoColaboracion.Ok, null);
    }

    public async Task<(ResultadoColaboracion resultado, string? error)> SalirAsync(int idItinerario, int idUsuario, CancellationToken ct = default)
    {
        var colaborador = await _db.ItinerarioColaboradores
            .Include(c => c.IdItinerarioNavigation)
            .FirstOrDefaultAsync(c => c.IdItinerario == idItinerario && c.IdUsuario == idUsuario, ct);

        if (colaborador is null)
        {
            var esDueno = await _db.Itinerarios.AnyAsync(i => i.IdItinerario == idItinerario && i.IdUsuario == idUsuario, ct);
            return esDueno
                ? (ResultadoColaboracion.Invalido, "Eres el dueño: si ya no lo quieres, elimina el itinerario.")
                : (ResultadoColaboracion.NoEncontrado, "No participas en este itinerario.");
        }

        var itinerario = colaborador.IdItinerarioNavigation;
        _db.ItinerarioColaboradores.Remove(colaborador);
        await _db.SaveChangesAsync(ct);

        var quien = await _db.Usuarios.Where(u => u.IdUsuario == idUsuario)
            .Select(u => u.Nombre + " " + u.Apellido).FirstAsync(ct);
        await _notificaciones.EnviarAsync(itinerario.IdUsuario, CodigosNotificacion.ItinerarioInvitacion,
            $"{quien} salió de tu itinerario «{itinerario.Nombre}».", ct);
        await SacarDelGrupoAsync(idItinerario, idUsuario, ct);

        return (ResultadoColaboracion.Ok, null);
    }

    private async Task<(ResultadoColaboracion, string?, ItinerarioColaborador?)> BuscarComoDuenoAsync(
        int idItinerario, int idColaborador, int idUsuario, CancellationToken ct)
    {
        var acceso = await ObtenerAccesoAsync(idItinerario, idUsuario, ct);
        if (acceso == AccesoItinerario.Ninguno) return (ResultadoColaboracion.NoEncontrado, "El itinerario no existe.", null);
        if (acceso != AccesoItinerario.Dueno) return (ResultadoColaboracion.SinPermiso, "Solo el dueño del itinerario puede gestionar a los viajeros.", null);

        var colaborador = await _db.ItinerarioColaboradores
            .FirstOrDefaultAsync(c => c.IdItinerarioColaborador == idColaborador && c.IdItinerario == idItinerario, ct);
        return colaborador is null
            ? (ResultadoColaboracion.NoEncontrado, "Esa persona no está en el itinerario.", null)
            : (ResultadoColaboracion.Ok, null, colaborador);
    }

    // Quien pierde el acceso deja de recibir cambios en vivo y su pantalla se entera
    private async Task SacarDelGrupoAsync(int idItinerario, int idUsuario, CancellationToken ct)
    {
        await _hub.Clients.Group(ItinerariosHub.Grupo(idItinerario))
            .SendAsync("AccesoCambiado", idItinerario, idUsuario, null, ct);

        var cambioPresencia = false;
        foreach (var conexion in _presencia.ConexionesDe(idItinerario, idUsuario))
        {
            await _hub.Groups.RemoveFromGroupAsync(conexion, ItinerariosHub.Grupo(idItinerario), ct);
            cambioPresencia |= _presencia.Salir(idItinerario, conexion);
        }

        if (cambioPresencia)
            await _hub.Clients.Group(ItinerariosHub.Grupo(idItinerario))
                .SendAsync("PresenciaCambiada", idItinerario, _presencia.Lista(idItinerario), ct);
    }

    // ═════════════ INVITACIONES PENDIENTES ═════════════

    public async Task<int> ActivarInvitacionesPendientesAsync(Usuario usuario, CancellationToken ct = default)
    {
        try
        {
            var email = usuario.Email.Trim().ToLowerInvariant();
            var pendientes = await _db.ItinerarioColaboradores
                .Include(c => c.IdItinerarioNavigation)
                .Where(c => c.IdUsuario == null && c.EmailInvitado == email)
                .ToListAsync(ct);

            // No se une a un itinerario propio (si alguien invitó al correo de su propio dueño por error)
            pendientes = pendientes.Where(c => c.IdItinerarioNavigation.IdUsuario != usuario.IdUsuario).ToList();
            if (pendientes.Count == 0) return 0;

            foreach (var c in pendientes)
            {
                c.IdUsuario = usuario.IdUsuario;
                c.FechaAceptacion = DateTime.Now;
            }
            await _db.SaveChangesAsync(ct);

            var nombre = $"{usuario.Nombre} {usuario.Apellido}";
            foreach (var c in pendientes)
                await _notificaciones.EnviarAsync(c.IdItinerarioNavigation.IdUsuario, CodigosNotificacion.ItinerarioInvitacion,
                    $"{nombre} aceptó tu invitación y ya está en «{c.IdItinerarioNavigation.Nombre}».", ct);

            return pendientes.Count;
        }
        catch (Exception ex)
        {
            // La verificación del correo no debe fallar por esto: se registra y sigue
            _logger.LogError(ex, "No se pudieron activar las invitaciones del usuario {IdUsuario}", usuario.IdUsuario);
            return 0;
        }
    }

    // ═════════════ AVISOS ═════════════

    public async Task AvisarCambioAsync(int idItinerario, string nombreItinerario, int version, int idEditor,
        string nombreEditor, string resumen, CancellationToken ct = default)
    {
        await _hub.Clients.Group(ItinerariosHub.Grupo(idItinerario)).SendAsync("ItinerarioActualizado",
            new ItinerarioActualizadoDto
            {
                IdItinerario = idItinerario,
                Version = version,
                IdUsuarioEditor = idEditor,
                NombreEditor = nombreEditor,
                Resumen = resumen
            }, ct);

        // A la campana solo va para quien NO lo tiene abierto, y máximo una vez cada 10 min por itinerario
        var participantes = await ParticipantesAsync(idItinerario, ct);
        foreach (var idUsuario in participantes.Where(id => id != idEditor && !_presencia.EstaPresente(idItinerario, id)))
        {
            var clave = $"itinerario-editado:{idItinerario}:{idUsuario}";
            if (_cache.TryGetValue(clave, out _)) continue;
            _cache.Set(clave, true, FrenoNotificacionEdicion);

            await _notificaciones.EnviarAsync(idUsuario, CodigosNotificacion.ItinerarioEditado,
                $"{nombreEditor} editó «{nombreItinerario}»: {resumen}.", ct);
        }
    }

    public async Task AvisarEliminadoAsync(int idItinerario, string nombreItinerario, IReadOnlyCollection<int> idsColaboradores, CancellationToken ct = default)
    {
        await _hub.Clients.Group(ItinerariosHub.Grupo(idItinerario)).SendAsync("ItinerarioEliminado", idItinerario, ct);
        foreach (var id in idsColaboradores)
            await _notificaciones.EnviarAsync(id, CodigosNotificacion.ItinerarioEditado,
                $"El itinerario «{nombreItinerario}» fue eliminado por su dueño.", ct);
    }

    private async Task<List<int>> ParticipantesAsync(int idItinerario, CancellationToken ct)
    {
        var datos = await _db.Itinerarios.AsNoTracking()
            .Where(i => i.IdItinerario == idItinerario)
            .Select(i => new
            {
                i.IdUsuario,
                Colaboradores = i.ItinerarioColaboradores.Where(c => c.IdUsuario != null).Select(c => c.IdUsuario!.Value).ToList()
            })
            .FirstOrDefaultAsync(ct);

        return datos is null ? new() : datos.Colaboradores.Append(datos.IdUsuario).Distinct().ToList();
    }
}
