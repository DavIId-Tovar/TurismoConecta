using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace TurismoConecta.web.Client.Services;

public class CargaMasivaApiService
{
    private readonly HttpClient _http;
    private readonly IJSRuntime _js;

    public CargaMasivaApiService(HttpClient http, IJSRuntime js)
    {
        _http = http;
        _js = js;
    }

    public async Task<string?> DescargarPlantillaAsync(string tipo)
    {
        try
        {
            var resp = await _http.GetAsync($"api/carga-masiva/plantilla/{tipo}");
            if (!resp.IsSuccessStatusCode)
                return await ErrorApi.LeerMensajeAsync(resp, "No se pudo descargar la plantilla.");

            var bytes = await resp.Content.ReadAsByteArrayAsync();
            using var flujo = new DotNetStreamReference(new MemoryStream(bytes));
            await _js.InvokeVoidAsync(
                "archivos.descargar",
                $"plantilla-{tipo}.xlsx",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                flujo);
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return "No se pudo conectar con el servidor.";
        }
    }

    public async Task<(ResultadoCargaMasivaClientDto? Resultado, string? Error)> ImportarAsync(
        string tipo, IBrowserFile archivo, CancellationToken ct = default)
    {
        try
        {
            using var contenido = new MultipartFormDataContent();
            await using var stream = archivo.OpenReadStream(maxAllowedSize: 10 * 1024 * 1024, ct);
            using var fileContent = new StreamContent(stream);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(archivo.ContentType) ? "application/octet-stream" : archivo.ContentType);
            contenido.Add(fileContent, "archivo", archivo.Name);

            var resp = await _http.PostAsync($"api/carga-masiva/importar/{tipo}", contenido, ct);
            if (!resp.IsSuccessStatusCode)
                return (null, await ErrorApi.LeerMensajeAsync(resp, "Error al procesar el archivo."));

            var dto = await resp.Content.ReadFromJsonAsync<ResultadoCargaMasivaClientDto>(cancellationToken: ct);
            return (dto, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return (null, $"No se pudo subir el archivo: {ex.Message}");
        }
    }
}

public class ErrorFilaCargaClientDto
{
    public int Fila { get; set; }
    public string Motivo { get; set; } = "";
}

public class ResultadoCargaMasivaClientDto
{
    public string Tipo { get; set; } = "";
    public int TotalFilas { get; set; }
    public int Insertados { get; set; }
    public int Actualizados { get; set; }
    public List<ErrorFilaCargaClientDto> Errores { get; set; } = new();
}
