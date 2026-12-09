namespace TurismoConecta.api.Constants;

/// <summary>Valores de ItinerarioColaborador.permiso (mismo CHECK que en SQL).</summary>
public static class PermisosItinerario
{
    public const string Editor = "Editor";
    public const string Lector = "Lector";

    /// <summary>No se guarda en la BD: es como se muestra al dueño del itinerario.</summary>
    public const string Dueno = "Dueño";

    public static readonly string[] Asignables = { Editor, Lector };

    /// <summary>Máximo de personas (aceptadas + pendientes) por itinerario.</summary>
    public const int MaxColaboradores = 10;
}
