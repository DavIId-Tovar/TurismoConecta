namespace TurismoConecta.api.Models;

/// <summary>
/// Persona invitada a un itinerario (Database/Scripts/2026-11-11_001_itinerario_colaborativo.sql).
/// IdUsuario null = invitación pendiente: el correo aún no tiene una cuenta confirmada.
/// </summary>
public partial class ItinerarioColaborador
{
    public int IdItinerarioColaborador { get; set; }

    public int IdItinerario { get; set; }

    public int? IdUsuario { get; set; }

    public string EmailInvitado { get; set; } = null!;

    public string Permiso { get; set; } = null!;

    public int IdUsuarioInvito { get; set; }

    public DateTime FechaInvitacion { get; set; }

    public DateTime? FechaAceptacion { get; set; }

    public virtual Itinerario IdItinerarioNavigation { get; set; } = null!;

    public virtual Usuario? IdUsuarioNavigation { get; set; }

    public virtual Usuario IdUsuarioInvitoNavigation { get; set; } = null!;
}
