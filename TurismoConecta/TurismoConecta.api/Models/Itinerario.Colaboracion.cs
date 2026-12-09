namespace TurismoConecta.api.Models;

/// <summary>
/// Lo que agregó el script 2026-11-11_001_itinerario_colaborativo, fuera del archivo generado
/// por EF Core Power Tools (así no se pierde al volver a generar el modelo).
/// </summary>
public partial class Itinerario
{
    /// <summary>Sube en cada guardado; evita que un editor pise a otro sin darse cuenta.</summary>
    public int Version { get; set; } = 1;

    public virtual ICollection<ItinerarioColaborador> ItinerarioColaboradores { get; set; } = new List<ItinerarioColaborador>();
}
