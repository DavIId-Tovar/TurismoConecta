// Services/Interfaces/IItinerarioService.cs
using TurismoConecta.api.DTOs.Itinerarios;

namespace TurismoConecta.api.Services.Interfaces
{
    public interface IItinerarioService
    {
        Task<List<ItinerarioListadoDto>> ListarPorUsuarioAsync(int idUsuario);

        /// <summary>Itinerarios de otros donde el usuario es Editor o Lector.</summary>
        Task<List<ItinerarioListadoDto>> ListarCompartidosConmigoAsync(int idUsuario);

        /// <summary>Dueño, Editor o Lector (null si no existe o no participa).</summary>
        Task<ItinerarioResponseDto?> ObtenerDetalleAsync(int idItinerario, int idUsuario);
        Task<(bool exito, string? error, ItinerarioResponseDto? itinerario)> CrearAsync(int idUsuario, ItinerarioCreateDto dto);
        Task<(bool exito, string? error)> EliminarAsync(int idItinerario, int idUsuario);
        Task<ItinerarioResponseDto?> ObtenerPorCodigoCompartirAsync(Guid codigo);

        /// <summary>Dueño o Editor. Conflicto si otra persona guardó después (versión vieja).</summary>
        Task<ResultadoActualizacion> ActualizarAsync(int idItinerario, int idUsuario, ItinerarioUpdateDto dto);
        Task<(bool exito, string? error, bool compartido, Guid codigoCompartir)> ToggleCompartirAsync(int idItinerario, int idUsuario);
    }

    /// <summary>Resultado de guardar un itinerario (el controlador lo traduce a 200/400/403/404/409).</summary>
    public record ResultadoActualizacion(bool Ok, string? Error, ItinerarioResponseDto? Itinerario, bool Conflicto, bool SinPermiso, bool NoEncontrado = false)
    {
        public static ResultadoActualizacion Exito(ItinerarioResponseDto itinerario) => new(true, null, itinerario, false, false);

        public static ResultadoActualizacion Fallo(string error, bool sinPermiso = false, bool noEncontrado = false) =>
            new(false, error, null, false, sinPermiso, noEncontrado);

        public static ResultadoActualizacion ConflictoDeVersion() => new(false,
            "Alguien más guardó cambios en este itinerario mientras lo editabas. Carga la versión nueva y vuelve a aplicar tus cambios.",
            null, true, false);
    }
}
