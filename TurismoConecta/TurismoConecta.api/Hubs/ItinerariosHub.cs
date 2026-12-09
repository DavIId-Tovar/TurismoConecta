using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TurismoConecta.api.Data;
using TurismoConecta.api.DTOs.Itinerarios;
using TurismoConecta.api.Services.Colaboracion;

namespace TurismoConecta.api.Hubs
{
    /// <summary>
    /// Itinerarios en vivo (Módulo 8). Cada itinerario abierto es un grupo "itinerario-{id}".
    ///
    /// Eventos que envía el servidor:
    ///   ItinerarioActualizado(ItinerarioActualizadoDto)   alguien guardó cambios
    ///   PresenciaCambiada(idItinerario, List<ViajeroPresenteDto>)   quién lo tiene abierto
    ///   AccesoCambiado(idItinerario, idUsuario, permiso|null)   null = ya no participa
    ///   ItinerarioEliminado(idItinerario)
    ///
    /// Sin [Authorize] en la clase: la vista pública (sin sesión) también recibe los cambios
    /// con UnirsePublico. Unirse exige sesión y permiso sobre el itinerario.
    /// </summary>
    public class ItinerariosHub : Hub
    {
        public static string Grupo(int idItinerario) => $"itinerario-{idItinerario}";

        private readonly IColaboracionItinerarioService _colaboracion;
        private readonly PresenciaItinerarios _presencia;
        private readonly AppDbContext _db;

        public ItinerariosHub(IColaboracionItinerarioService colaboracion, PresenciaItinerarios presencia, AppDbContext db)
        {
            _colaboracion = colaboracion;
            _presencia = presencia;
            _db = db;
        }

        private int? IdUsuarioActual =>
            int.TryParse(Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

        /// <summary>Dueño o colaborador: entra al grupo y aparece como "viendo". Devuelve false si no tiene acceso.</summary>
        public async Task<bool> Unirse(int idItinerario)
        {
            if (IdUsuarioActual is not int idUsuario) return false;

            var acceso = await _colaboracion.ObtenerAccesoAsync(idItinerario, idUsuario);
            if (acceso == AccesoItinerario.Ninguno) return false;

            var foto = await _db.Usuarios.AsNoTracking()
                .Where(u => u.IdUsuario == idUsuario).Select(u => u.FotoUrl).FirstOrDefaultAsync();

            await Groups.AddToGroupAsync(Context.ConnectionId, Grupo(idItinerario));
            _presencia.Entrar(idItinerario, Context.ConnectionId, new ViajeroPresenteDto
            {
                IdUsuario = idUsuario,
                Nombre = Context.User?.FindFirst(ClaimTypes.Name)?.Value ?? "Viajero",
                FotoUrl = foto
            });

            await AvisarPresenciaAsync(idItinerario);
            return true;
        }

        /// <summary>Vista pública (enlace compartido): recibe los cambios, pero no aparece como "viendo".</summary>
        public async Task<int?> UnirsePublico(Guid codigo)
        {
            var idItinerario = await _colaboracion.IdPublicoAsync(codigo);
            if (idItinerario is null) return null;

            await Groups.AddToGroupAsync(Context.ConnectionId, Grupo(idItinerario.Value));
            return idItinerario;
        }

        public async Task Salir(int idItinerario)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, Grupo(idItinerario));
            if (_presencia.Salir(idItinerario, Context.ConnectionId))
                await AvisarPresenciaAsync(idItinerario);
        }

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            foreach (var idItinerario in _presencia.SalirDeTodos(Context.ConnectionId))
                await AvisarPresenciaAsync(idItinerario);

            await base.OnDisconnectedAsync(exception);
        }

        private Task AvisarPresenciaAsync(int idItinerario) =>
            Clients.Group(Grupo(idItinerario)).SendAsync("PresenciaCambiada", idItinerario, _presencia.Lista(idItinerario));
    }
}
