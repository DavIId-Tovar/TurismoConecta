using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.JSInterop;

namespace TurismoConecta.web.Client.Services
{
    /// <summary>
    /// Conexión en vivo con UN itinerario (hub /hubs/itinerarios). Cada página crea la suya
    /// (registro Transient) y la cierra al salir con DisposeAsync.
    ///
    ///   ConectarAsync(id)            dueño o colaborador: recibe cambios y aparece como "viendo"
    ///   ConectarPublicoAsync(codigo) vista del enlace público: solo recibe cambios
    /// </summary>
    public sealed class ItinerarioEnVivoService : IAsyncDisposable
    {
        private readonly ApiConfig _config;
        private readonly IJSRuntime _js;
        private HubConnection? _conexion;
        private int? _idItinerario;
        private Guid? _codigoPublico;

        /// <summary>Alguien guardó cambios (también llega a quien guardó: la página decide si lo ignora).</summary>
        public event Func<ItinerarioActualizadoDto, Task>? Actualizado;

        /// <summary>Lista de quienes lo tienen abierto ahora.</summary>
        public event Func<List<ViajeroPresenteDto>, Task>? PresenciaCambiada;

        /// <summary>A un usuario le cambiaron el permiso (null = ya no participa).</summary>
        public event Func<int, string?, Task>? AccesoCambiado;

        public event Func<Task>? Eliminado;

        public bool Conectado => _conexion?.State == HubConnectionState.Connected;

        public ItinerarioEnVivoService(ApiConfig config, IJSRuntime js)
        {
            _config = config;
            _js = js;
        }

        public Task<bool> ConectarAsync(int idItinerario)
        {
            _idItinerario = idItinerario;
            _codigoPublico = null;
            return IniciarAsync();
        }

        public Task<bool> ConectarPublicoAsync(Guid codigo)
        {
            _codigoPublico = codigo;
            _idItinerario = null;
            return IniciarAsync();
        }

        private async Task<bool> IniciarAsync()
        {
            try
            {
                if (_conexion is null)
                {
                    _conexion = new HubConnectionBuilder()
                        .WithUrl($"{_config.BaseUrl}/hubs/itinerarios", opciones =>
                        {
                            opciones.AccessTokenProvider = ObtenerTokenAsync;
                        })
                        .WithAutomaticReconnect()
                        .Build();

                    _conexion.On<ItinerarioActualizadoDto>("ItinerarioActualizado", async dto =>
                    {
                        if (Actualizado is not null) await Actualizado.Invoke(dto);
                    });

                    _conexion.On<int, List<ViajeroPresenteDto>>("PresenciaCambiada", async (_, lista) =>
                    {
                        if (PresenciaCambiada is not null) await PresenciaCambiada.Invoke(lista);
                    });

                    _conexion.On<int, int, string?>("AccesoCambiado", async (_, idUsuario, permiso) =>
                    {
                        if (AccesoCambiado is not null) await AccesoCambiado.Invoke(idUsuario, permiso);
                    });

                    _conexion.On<int>("ItinerarioEliminado", async _ =>
                    {
                        if (Eliminado is not null) await Eliminado.Invoke();
                    });

                    // Tras un corte de red el servidor olvidó los grupos: hay que volver a entrar
                    _conexion.Reconnected += async _ => await UnirseAsync();
                }

                if (_conexion.State == HubConnectionState.Disconnected)
                    await _conexion.StartAsync();

                return await UnirseAsync();
            }
            catch (Exception ex)
            {
                // Sin conexión en vivo la página funciona igual (solo no se actualiza sola)
                Console.WriteLine($"[Itinerario en vivo] No se pudo conectar: {ex.Message}");
                return false;
            }
        }

        private async Task<bool> UnirseAsync()
        {
            if (_conexion is null) return false;
            if (_idItinerario is int id) return await _conexion.InvokeAsync<bool>("Unirse", id);
            if (_codigoPublico is Guid codigo) return await _conexion.InvokeAsync<int?>("UnirsePublico", codigo) is not null;
            return false;
        }

        private async Task<string?> ObtenerTokenAsync()
        {
            try
            {
                return await _js.InvokeAsync<string?>("localStorage.getItem", "authToken");
            }
            catch
            {
                return null;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_conexion is null) return;
            try
            {
                if (_idItinerario is int id && _conexion.State == HubConnectionState.Connected)
                    await _conexion.InvokeAsync("Salir", id);
            }
            catch { /* la página se está cerrando: no importa si falla */ }

            await _conexion.DisposeAsync();
            _conexion = null;
        }
    }

    public class ItinerarioActualizadoDto
    {
        public int IdItinerario { get; set; }
        public int Version { get; set; }
        public int IdUsuarioEditor { get; set; }
        public string NombreEditor { get; set; } = "";
        public string Resumen { get; set; } = "";
    }

    public class ViajeroPresenteDto
    {
        public int IdUsuario { get; set; }
        public string Nombre { get; set; } = "";
        public string? FotoUrl { get; set; }
    }
}
