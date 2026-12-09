using System.ComponentModel.DataAnnotations;

namespace TurismoConecta.api.DTOs.Itinerarios;

/// <summary>Resultado de las operaciones de colaboración (el controlador lo traduce a HTTP).</summary>
public enum ResultadoColaboracion
{
    Ok,
    NoEncontrado,   // 404: el itinerario no existe o no participas en él
    SinPermiso,     // 403: solo el dueño invita, quita o cambia permisos
    Invalido,       // 400
    Conflicto       // 409: ya estaba invitado / la versión es vieja
}

public class InvitarColaboradorDto
{
    [Required(ErrorMessage = "Escribe el correo de la persona.")]
    [EmailAddress(ErrorMessage = "El correo no es válido.")]
    [MaxLength(200)]
    public string Email { get; set; } = string.Empty;

    [Required]
    public string Permiso { get; set; } = Constants.PermisosItinerario.Editor;
}

public class CambiarPermisoDto
{
    [Required]
    public string Permiso { get; set; } = string.Empty;
}

/// <summary>Una persona del itinerario: el dueño, un colaborador o una invitación pendiente.</summary>
public class ViajeroDto
{
    /// <summary>Id de la fila en ItinerarioColaborador (null para el dueño).</summary>
    public int? IdColaborador { get; set; }
    public int? IdUsuario { get; set; }
    public string Nombre { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? FotoUrl { get; set; }

    /// <summary>"Dueño", "Editor" o "Lector".</summary>
    public string Permiso { get; set; } = string.Empty;

    /// <summary>Invitado que todavía no tiene cuenta confirmada.</summary>
    public bool Pendiente { get; set; }
    public DateTime? FechaInvitacion { get; set; }
}

public class ViajerosDto
{
    public List<ViajeroDto> Viajeros { get; set; } = new();

    /// <summary>Solo el dueño invita, quita o cambia permisos.</summary>
    public bool PuedeGestionar { get; set; }
    public int Maximo { get; set; } = Constants.PermisosItinerario.MaxColaboradores;
}

public class InvitacionResultadoDto
{
    public ViajeroDto Viajero { get; set; } = new();

    /// <summary>true: el correo no tenía cuenta; se le envió un correo para registrarse.</summary>
    public bool Pendiente { get; set; }
    public bool CorreoEnviado { get; set; }
    public string Mensaje { get; set; } = string.Empty;
}

/// <summary>Quién tiene el itinerario abierto en este momento (lo envía el hub).</summary>
public class ViajeroPresenteDto
{
    public int IdUsuario { get; set; }
    public string Nombre { get; set; } = string.Empty;
    public string? FotoUrl { get; set; }
}

/// <summary>Aviso del hub cuando alguien guarda el itinerario.</summary>
public class ItinerarioActualizadoDto
{
    public int IdItinerario { get; set; }
    public int Version { get; set; }
    public int IdUsuarioEditor { get; set; }
    public string NombreEditor { get; set; } = string.Empty;

    /// <summary>Qué cambió, en palabras: "agregó Paipa · cambió las fechas".</summary>
    public string Resumen { get; set; } = string.Empty;
}
