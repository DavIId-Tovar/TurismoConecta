using System.ComponentModel.DataAnnotations;

namespace TurismoConecta.api.DTOs.Asistente;

public class TurnoChatDto
{
    public string Rol { get; set; } = "user";
    [MaxLength(2000)]
    public string Contenido { get; set; } = "";
}

public class ContextoRutaChatDto
{
    public int? IdItinerario { get; set; }
    public double? Latitud { get; set; }
    public double? Longitud { get; set; }
    public double? RumboGrados { get; set; }
    public string? NombreMunicipioActual { get; set; }
    public string? PaginaActual { get; set; }
    public List<string>? BusquedasRecientes { get; set; }
}

public class MensajeAsistenteRequestDto
{
    [Required(ErrorMessage = "El mensaje no puede estar vacío.")]
    [MaxLength(1500)]
    public string Mensaje { get; set; } = "";

    // El servicio solo usa los últimos 6 turnos; el tope evita cuerpos enormes
    [MaxLength(20)]
    public List<TurnoChatDto> Historial { get; set; } = new();

    public ContextoRutaChatDto? Contexto { get; set; }
}

public class DestinoSugeridoChatDto
{
    public int IdMunicipio { get; set; }
    public string Nombre { get; set; } = "";
    public string UrlDestino { get; set; } = "";
}

public class RespuestaAsistenteDto
{
    public string Respuesta { get; set; } = "";
    public bool UsandoIa { get; set; }
    public string Proveedor { get; set; } = "Base de datos TurismoConecta";
    public string RolDetectado { get; set; } = "Visitante";
    public List<DestinoSugeridoChatDto> Sugerencias { get; set; } = new();
}

public class GuiaEnRutaRequestDto
{
    [Range(-90, 90)]
    public double Latitud { get; set; }

    [Range(-180, 180)]
    public double Longitud { get; set; }

    public double? RumboGrados { get; set; }
    public int? IdItinerario { get; set; }
    public List<int>? IdsMunicipiosRuta { get; set; }
    public double RadioKm { get; set; } = 15.0;
}

public class MunicipioCercanoGuiaDto
{
    public int IdMunicipio { get; set; }
    public string Nombre { get; set; } = "";
    public int DistanciaMetros { get; set; }
    public string LadoRelativo { get; set; } = "cerca de tu ubicación";
    public string? Clima { get; set; }
    public List<string> Etiquetas { get; set; } = new();
    public List<string> SitiosDestacados { get; set; } = new();
    public List<string> NegociosDestacados { get; set; } = new();
    public string? AlertaVigente { get; set; }
    public bool EsProximoEnRuta { get; set; }
    public string MensajeVoz { get; set; } = "";
    public string UrlLugares { get; set; } = "";
}

public class GuiaEnRutaResponseDto
{
    public MunicipioCercanoGuiaDto? MunicipioPrincipal { get; set; }
    public List<MunicipioCercanoGuiaDto> Cercanos { get; set; } = new();
    public string MensajeGuia { get; set; } = "";
    public bool AlertaProximidad500m { get; set; }
}

public class NotificarProximidadRequestDto
{
    public int IdMunicipio { get; set; }
    public int DistanciaMetros { get; set; }
    public int? IdItinerario { get; set; }
    public bool EnviarCorreoSiAplica { get; set; } = true;
}

public class NotificarProximidadResponseDto
{
    public bool NotificacionCreada { get; set; }
    public bool CorreoEnviado { get; set; }
    public string Mensaje { get; set; } = "";
    public string UrlRedireccion { get; set; } = "";
}

public class RecomendacionIaRequestDto
{
    public List<string>? BusquedasRecientes { get; set; }
    public List<int>? IdsEtiquetas { get; set; }
    public int Cantidad { get; set; } = 4;
}

public class RecomendacionIaItemDto
{
    public int IdMunicipio { get; set; }
    public string Nombre { get; set; } = "";
    public string? ImagenUrl { get; set; }
    public string RazonIa { get; set; } = "";
    public List<string> Etiquetas { get; set; } = new();
    public List<string> SitiosTop { get; set; } = new();
    public double Puntaje { get; set; }
}

public class RecomendacionIaResponseDto
{
    public string ConsejoGeneralIa { get; set; } = "";
    public bool UsandoIa { get; set; }
    public string Proveedor { get; set; } = "Base de datos + ML.NET";
    public List<RecomendacionIaItemDto> Recomendaciones { get; set; } = new();
}
