using System.ComponentModel.DataAnnotations;

namespace TurismoConecta.api.DTOs.Itinerarios
{
    public class ItinerarioUpdateDto
    {
        [Required]
        [MaxLength(150)]
        public string Nombre { get; set; } = string.Empty;

        public DateOnly? FechaInicio { get; set; }
        public DateOnly? FechaFin { get; set; }

        // La columna "observaciones" es NVARCHAR(150): con 500 el guardado fallaba en SQL
        [MaxLength(150, ErrorMessage = "Las notas no pueden superar los 150 caracteres.")]
        public string? Observaciones { get; set; }

        /// <summary>
        /// Versión que el usuario tenía en pantalla. Si alguien guardó después, la API responde 409
        /// en vez de pisar esos cambios. null = sin control (clientes viejos).
        /// </summary>
        public int? Version { get; set; }

        [MinLength(1, ErrorMessage = "Debe tener al menos una parada.")]
        public List<ItinerarioParadaDto> Paradas { get; set; } = new();
    }
}