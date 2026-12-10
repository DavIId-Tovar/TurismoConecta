using TurismoConecta.api.DTOs.Admin;

namespace TurismoConecta.api.Services.Interfaces;

public interface ICargaMasivaService
{
    byte[] GenerarPlantillaExcel(string tipo);
    Task<ResultadoCargaMasivaDto> ImportarAsync(string tipo, Stream flujo, string nombreArchivo, int idUsuarioAdmin, CancellationToken ct = default);
}
