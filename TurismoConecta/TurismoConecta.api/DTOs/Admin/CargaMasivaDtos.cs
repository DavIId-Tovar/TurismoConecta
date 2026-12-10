namespace TurismoConecta.api.DTOs.Admin;

public class ErrorFilaCargaMasivaDto
{
    public int Fila { get; set; }
    public string Motivo { get; set; } = "";
}

public class ResultadoCargaMasivaDto
{
    public string Tipo { get; set; } = "";
    public int TotalFilas { get; set; }
    public int Insertados { get; set; }
    public int Actualizados { get; set; }
    public List<ErrorFilaCargaMasivaDto> Errores { get; set; } = new();
}
