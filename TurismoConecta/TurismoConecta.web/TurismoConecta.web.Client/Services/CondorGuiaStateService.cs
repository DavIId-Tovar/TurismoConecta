namespace TurismoConecta.web.Client.Services;

public class AvisoGuiaEventArgs
{
    public string Texto { get; set; } = "";
    public int? IdMunicipio { get; set; }
    public string? NombreMunicipio { get; set; }
    public string? UrlDestino { get; set; }
}

/// <summary>
/// Estado compartido en la sesión del navegador entre MapaViaje, CondorChat y PanelTurista:
/// canaliza avisos GPS en vivo ("A mano derecha está Paipa..."), voz activa y contexto de ruta.
/// </summary>
public class CondorGuiaStateService
{
    public int? IdItinerarioActivo { get; set; }
    public string? MunicipioActual { get; set; }
    public double? UltimaLatitud { get; set; }
    public double? UltimaLongitud { get; set; }
    public double? UltimoRumbo { get; set; }
    public bool VozActiva { get; set; } = true;

    public event Action<AvisoGuiaEventArgs>? AvisoRecibido;
    public event Action? EstadoCambiado;

    public void ActualizarUbicacion(double lat, double lng, double? rumbo, int? idItinerario = null, string? municipio = null)
    {
        UltimaLatitud = lat;
        UltimaLongitud = lng;
        UltimoRumbo = rumbo;
        if (idItinerario.HasValue) IdItinerarioActivo = idItinerario;
        if (!string.IsNullOrWhiteSpace(municipio)) MunicipioActual = municipio;
        EstadoCambiado?.Invoke();
    }

    public void PublicarAvisoGuia(string texto, int? idMunicipio = null, string? nombreMunicipio = null, string? urlDestino = null)
    {
        if (string.IsNullOrWhiteSpace(texto)) return;
        AvisoRecibido?.Invoke(new AvisoGuiaEventArgs
        {
            Texto = texto,
            IdMunicipio = idMunicipio,
            NombreMunicipio = nombreMunicipio,
            UrlDestino = urlDestino
        });
    }
}
