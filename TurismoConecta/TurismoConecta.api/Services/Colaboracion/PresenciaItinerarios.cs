using System.Collections.Concurrent;
using TurismoConecta.api.DTOs.Itinerarios;

namespace TurismoConecta.api.Services.Colaboracion;

/// <summary>
/// Quién tiene abierto cada itinerario, en memoria (singleton).
/// Una persona puede tener varias pestañas: se guarda por conexión y se muestra una sola vez.
/// Si el API se reinicia, la lista se vuelve a llenar sola cuando los clientes se reconectan.
/// </summary>
public class PresenciaItinerarios
{
    private readonly ConcurrentDictionary<int, ConcurrentDictionary<string, ViajeroPresenteDto>> _porItinerario = new();

    public void Entrar(int idItinerario, string idConexion, ViajeroPresenteDto viajero) =>
        _porItinerario.GetOrAdd(idItinerario, _ => new())[idConexion] = viajero;

    /// <summary>Saca la conexión de un itinerario. Devuelve true si estaba.</summary>
    public bool Salir(int idItinerario, string idConexion)
    {
        if (!_porItinerario.TryGetValue(idItinerario, out var conexiones)) return false;
        var estaba = conexiones.TryRemove(idConexion, out _);
        if (conexiones.IsEmpty) _porItinerario.TryRemove(idItinerario, out _);
        return estaba;
    }

    /// <summary>Al desconectarse: la saca de todos los itinerarios y devuelve en cuáles estaba.</summary>
    public List<int> SalirDeTodos(string idConexion) =>
        _porItinerario.Keys.Where(id => Salir(id, idConexion)).ToList();

    public List<ViajeroPresenteDto> Lista(int idItinerario) =>
        _porItinerario.TryGetValue(idItinerario, out var conexiones)
            ? conexiones.Values.GroupBy(v => v.IdUsuario).Select(g => g.First()).OrderBy(v => v.Nombre).ToList()
            : new();

    public bool EstaPresente(int idItinerario, int idUsuario) =>
        _porItinerario.TryGetValue(idItinerario, out var conexiones)
        && conexiones.Values.Any(v => v.IdUsuario == idUsuario);

    /// <summary>Conexiones de un usuario en un itinerario (para sacarlo del grupo si pierde el acceso).</summary>
    public List<string> ConexionesDe(int idItinerario, int idUsuario) =>
        _porItinerario.TryGetValue(idItinerario, out var conexiones)
            ? conexiones.Where(c => c.Value.IdUsuario == idUsuario).Select(c => c.Key).ToList()
            : new();
}
