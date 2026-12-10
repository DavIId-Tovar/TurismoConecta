using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TurismoConecta.api.Constants;
using TurismoConecta.api.Data;
using TurismoConecta.api.DTOs.Asistente;
using TurismoConecta.api.DTOs.Recomendaciones;
using TurismoConecta.api.Services.Interfaces;

namespace TurismoConecta.api.Services;

/// <summary>
/// Asistente turístico "Cóndor Guía" conectado 100% a la base de datos SQL Server de TurismoConecta
/// e integrado con proveedores de IA (Grok / xAI, Gemini o compatible OpenAI), más guía GPS en ruta.
/// </summary>
public class AsistenteService : IAsistenteService
{
    private const double RadioTierraKm = 6371.0;

    private readonly AppDbContext _db;
    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly IMemoryCache _cache;
    private readonly IRecomendacionService _recomendaciones;
    private readonly INotificacionService _notificaciones;
    private readonly IEmailService _email;
    private readonly ILogger<AsistenteService> _logger;

    public AsistenteService(
        AppDbContext db,
        HttpClient http,
        IConfiguration config,
        IMemoryCache cache,
        IRecomendacionService recomendaciones,
        INotificacionService notificaciones,
        IEmailService email,
        ILogger<AsistenteService> logger)
    {
        _db = db;
        _http = http;
        _config = config;
        _cache = cache;
        _recomendaciones = recomendaciones;
        _notificaciones = notificaciones;
        _email = email;
        _logger = logger;
    }

    // ═══════════════════════════════════════════════════════════════════════
    // 1. CHATBOT CÓNDOR GUÍA CONECTADO A BD + IA (Grok / Gemini / Fallback)
    // ═══════════════════════════════════════════════════════════════════════
    public async Task<RespuestaAsistenteDto> ResponderAsync(
        MensajeAsistenteRequestDto solicitud, int? idUsuario, CancellationToken ct = default)
    {
        var mensajeLimpio = solicitud.Mensaje.Trim();
        var catalogo = await CargarCatalogoTuristicoAsync(ct);
        var perfilUsuario = idUsuario is int uid
            ? await CargarContextoUsuarioAsync(uid, solicitud.Contexto?.IdItinerario, ct)
            : null;

        var relevantes = SeleccionarMunicipiosRelevantes(catalogo, mensajeLimpio, solicitud.Historial, solicitud.Contexto, perfilUsuario);
        var sugerencias = relevantes
            .Take(4)
            .Select(m => new DestinoSugeridoChatDto
            {
                IdMunicipio = m.IdMunicipio,
                Nombre = m.Nombre,
                UrlDestino = $"/municipios/{m.IdMunicipio}#que-ver"
            })
            .ToList();

        var rolDetectado = perfilUsuario?.Rol ?? "Visitante";
        var contextoBd = ConstruirContextoPrompt(catalogo, relevantes, solicitud.Contexto, perfilUsuario);
        var (textoIa, proveedor) = await ConsultarProveedorIaAsync(
            mensajeLimpio,
            solicitud.Historial,
            contextoBd,
            ct);

        if (!string.IsNullOrWhiteSpace(textoIa))
        {
            return new RespuestaAsistenteDto
            {
                Respuesta = textoIa.Trim(),
                UsandoIa = true,
                Proveedor = proveedor,
                RolDetectado = rolDetectado,
                Sugerencias = sugerencias
            };
        }

        // Respaldo conversacional 100% conectado a la BD si aún no hay API key de Grok/Gemini o falló la red
        var respuestaLocal = ConstruirRespuestaLocalDesdeBd(
            mensajeLimpio, solicitud.Historial, relevantes, catalogo, solicitud.Contexto, perfilUsuario);
        return new RespuestaAsistenteDto
        {
            Respuesta = respuestaLocal,
            UsandoIa = false,
            Proveedor = "Base de datos TurismoConecta",
            RolDetectado = rolDetectado,
            Sugerencias = sugerencias
        };
    }

    // ═══════════════════════════════════════════════════════════════════════
    // 2. GUÍA GPS EN RUTA (A MANO DERECHA / IZQUIERDA + PROXIMIDAD 500M)
    // ═══════════════════════════════════════════════════════════════════════
    public async Task<GuiaEnRutaResponseDto> AnalizarRutaEnVivoAsync(
        GuiaEnRutaRequestDto solicitud, int? idUsuario, CancellationToken ct = default)
    {
        var catalogo = await CargarCatalogoTuristicoAsync(ct);

        HashSet<int> idsRuta = solicitud.IdsMunicipiosRuta?.ToHashSet() ?? new HashSet<int>();
        if (idsRuta.Count == 0 && solicitud.IdItinerario is int idIti && idUsuario is int uid)
        {
            var stops = await _db.ItinerarioDetalles.AsNoTracking()
                .Where(d => d.IdItinerario == idIti && d.IdItinerarioNavigation.IdUsuario == uid)
                .Select(d => d.IdMunicipio)
                .ToListAsync(ct);
            idsRuta = stops.ToHashSet();
        }

        var radioMetros = Math.Clamp(solicitud.RadioKm, 1.0, 50.0) * 1000.0;

        var cercanos = catalogo
            .Where(m => m.Latitud.HasValue && m.Longitud.HasValue)
            .Select(m =>
            {
                var distMetros = (int)Math.Round(DistanciaKm(
                    solicitud.Latitud, solicitud.Longitud,
                    m.Latitud!.Value, m.Longitud!.Value) * 1000.0);

                var rumboDestino = CalcularRumboGrados(
                    solicitud.Latitud, solicitud.Longitud,
                    m.Latitud!.Value, m.Longitud!.Value);

                var lado = CalcularLadoRelativo(solicitud.RumboGrados, rumboDestino);
                var enRuta = idsRuta.Contains(m.IdMunicipio);

                return (Municipio: m, DistMetros: distMetros, Lado: lado, EnRuta: enRuta);
            })
            .Where(x => x.DistMetros <= radioMetros || x.EnRuta)
            .OrderBy(x => x.DistMetros)
            .Take(5)
            .Select(x =>
            {
                var m = x.Municipio;
                var msgVoz = ConstruirFraseGuiaVoz(m, x.DistMetros, x.Lado);
                return new MunicipioCercanoGuiaDto
                {
                    IdMunicipio = m.IdMunicipio,
                    Nombre = m.Nombre,
                    DistanciaMetros = x.DistMetros,
                    LadoRelativo = x.Lado,
                    Clima = m.Clima,
                    Etiquetas = m.Etiquetas.Take(4).ToList(),
                    SitiosDestacados = m.Sitios.Take(4).ToList(),
                    NegociosDestacados = m.Negocios.Take(3).ToList(),
                    AlertaVigente = m.AlertaVigente,
                    EsProximoEnRuta = x.EnRuta,
                    MensajeVoz = msgVoz,
                    UrlLugares = $"/municipios/{m.IdMunicipio}#que-ver"
                };
            })
            .ToList();

        var principal = cercanos.FirstOrDefault();
        var alerta500 = principal is not null && principal.DistanciaMetros <= 600;
        var mensajeGuia = principal is not null
            ? principal.MensajeVoz
            : "Seguimos tu ruta por Boyacá. Te avisaré en cuanto te acerques a un municipio.";

        return new GuiaEnRutaResponseDto
        {
            MunicipioPrincipal = principal,
            Cercanos = cercanos,
            MensajeGuia = mensajeGuia,
            AlertaProximidad500m = alerta500
        };
    }

    // ═══════════════════════════════════════════════════════════════════════
    // 3. NOTIFICACIÓN DE PROXIMIDAD (SIGNALR/BD + CORREO SI APLICA)
    // ═══════════════════════════════════════════════════════════════════════
    public async Task<NotificarProximidadResponseDto> NotificarProximidadAsync(
        NotificarProximidadRequestDto solicitud, int idUsuario, CancellationToken ct = default)
    {
        var municipio = await _db.Municipios.AsNoTracking()
            .Where(m => m.IdMunicipio == solicitud.IdMunicipio && m.Activo)
            .Select(m => new { m.IdMunicipio, m.Nombre, m.Clima })
            .FirstOrDefaultAsync(ct);

        if (municipio is null)
        {
            return new NotificarProximidadResponseDto
            {
                NotificacionCreada = false,
                CorreoEnviado = false,
                Mensaje = "Municipio no encontrado."
            };
        }

        var urlDestino = $"/municipios/{municipio.IdMunicipio}#que-ver";
        var distTexto = solicitud.DistanciaMetros >= 1000
            ? $"{solicitud.DistanciaMetros / 1000.0:0.1} km"
            : $"{Math.Max(10, solicitud.DistanciaMetros)} m";

        var cacheKey = $"prox_notif:{idUsuario}:{municipio.IdMunicipio}";
        if (_cache.TryGetValue(cacheKey, out _))
        {
            return new NotificarProximidadResponseDto
            {
                NotificacionCreada = false,
                CorreoEnviado = false,
                Mensaje = $"Ya se envió aviso reciente para {municipio.Nombre}.",
                UrlRedireccion = urlDestino
            };
        }

        _cache.Set(cacheKey, true, TimeSpan.FromMinutes(30));

        var mensajeNotif = $"A {distTexto} se encuentra {municipio.Nombre}. Toca para ver sus lugares turísticos ({urlDestino})";
        await _notificaciones.EnviarAsync(idUsuario, CodigosNotificacion.ProximidadRuta, mensajeNotif, ct);

        bool correoEnviado = false;
        if (solicitud.EnviarCorreoSiAplica && EstaSmtpConfigurado())
        {
            var usuario = await _db.Usuarios.AsNoTracking()
                .Where(u => u.IdUsuario == idUsuario && u.Activo)
                .Select(u => new { u.Email, u.Nombre })
                .FirstOrDefaultAsync(ct);

            if (usuario is not null && !string.IsNullOrWhiteSpace(usuario.Email))
            {
                var frontendUrl = (_config["App:FrontendUrl"] ?? "https://localhost:7248").TrimEnd('/');
                var enlace = $"{frontendUrl}{urlDestino}";
                var html = $@"
                    <div style='font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:auto;border:1px solid #e6dec8;border-radius:12px;overflow:hidden'>
                        <div style='background:#213B31;color:#F7F1E3;padding:18px 22px'>
                            <h2 style='margin:0;font-size:20px'>Cóndor Guía · Próxima parada en tu ruta</h2>
                        </div>
                        <div style='padding:22px;background:#FBF9F5;color:#1E2B25'>
                            <p>Hola <strong>{System.Net.WebUtility.HtmlEncode(usuario.Nombre)}</strong>,</p>
                            <p style='font-size:16px'><strong>A {distTexto} se encuentra {System.Net.WebUtility.HtmlEncode(municipio.Nombre)}</strong>.</p>
                            <p>Haz clic en el siguiente botón para ver directamente sus lugares turísticos, comercios verificados y qué hacer allí:</p>
                            <p style='margin:22px 0'>
                                <a href='{enlace}' style='background:#213B31;color:#E0A94D;padding:12px 20px;border-radius:8px;text-decoration:none;font-weight:700'>
                                    Ver lugares turísticos de {System.Net.WebUtility.HtmlEncode(municipio.Nombre)} →
                                </a>
                            </p>
                        </div>
                    </div>";

                try
                {
                    await _email.EnviarCorreoAsync(
                        usuario.Email,
                        $"Cóndor Guía: A {distTexto} se encuentra {municipio.Nombre}",
                        html);
                    correoEnviado = true;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "No se pudo enviar correo de proximidad a {Email}", usuario.Email);
                }
            }
        }

        return new NotificarProximidadResponseDto
        {
            NotificacionCreada = true,
            CorreoEnviado = correoEnviado,
            Mensaje = mensajeNotif,
            UrlRedireccion = urlDestino
        };
    }

    // ═══════════════════════════════════════════════════════════════════════
    // 4. RECOMENDACIONES CON IA + BÚSQUEDAS ANTERIORES + ML.NET
    // ═══════════════════════════════════════════════════════════════════════
    public async Task<RecomendacionIaResponseDto> RecomendarConIaAsync(
        RecomendacionIaRequestDto solicitud, int? idUsuario, CancellationToken ct = default)
    {
        var cantidad = Math.Clamp(solicitud.Cantidad, 1, 8);
        var baseRecos = idUsuario is int uid
            ? await _recomendaciones.ParaUsuarioAsync(uid, Math.Max(cantidad + 2, 6), ct)
            : await _recomendaciones.PorGustosAsync(solicitud.IdsEtiquetas ?? new(), Math.Max(cantidad + 2, 6), ct);

        var catalogo = await CargarCatalogoTuristicoAsync(ct);
        var busquedas = (solicitud.BusquedasRecientes ?? new())
            .Where(b => !string.IsNullOrWhiteSpace(b))
            .Select(Normalizar)
            .Distinct()
            .Take(8)
            .ToList();

        var mapaReco = baseRecos.ToDictionary(r => r.IdMunicipio, r => r);

        var combinados = catalogo
            .Select(m =>
            {
                mapaReco.TryGetValue(m.IdMunicipio, out var reco);
                double puntaje = reco is not null ? reco.Coincidencia / 100.0 : 0.35;
                string? coincidenciaBusqueda = null;

                foreach (var term in busquedas)
                {
                    var match = Normalizar(m.Nombre).Contains(term)
                                || Normalizar(m.Descripcion ?? "").Contains(term)
                                || m.Etiquetas.Any(e => Normalizar(e).Contains(term))
                                || m.Sitios.Any(s => Normalizar(s).Contains(term))
                                || m.Negocios.Any(n => Normalizar(n).Contains(term));

                    if (match)
                    {
                        puntaje += 0.45;
                        coincidenciaBusqueda ??= term;
                    }
                }

                var razon = coincidenciaBusqueda is not null
                    ? $"Relacionado con tu búsqueda reciente «{coincidenciaBusqueda}» y tus gustos."
                    : (reco?.Razon ?? "Destino destacado por su oferta turística en Boyacá.");

                return new RecomendacionIaItemDto
                {
                    IdMunicipio = m.IdMunicipio,
                    Nombre = m.Nombre,
                    ImagenUrl = m.ImagenUrl,
                    RazonIa = razon,
                    Etiquetas = m.Etiquetas.Take(4).ToList(),
                    SitiosTop = m.Sitios.Take(3).ToList(),
                    Puntaje = Math.Round(puntaje, 2)
                };
            })
            .OrderByDescending(x => x.Puntaje)
            .Take(cantidad)
            .ToList();

        var resumenParaIa = string.Join("\n", combinados.Select(c =>
            $"- {c.Nombre}: etiquetas [{string.Join(", ", c.Etiquetas)}], sitios [{string.Join(", ", c.SitiosTop)}], motivo: {c.RazonIa}"));

        var promptConsejo = busquedas.Count > 0
            ? $"Búsquedas recientes del turista: {string.Join(", ", busquedas)}.\nDestinos sugeridos:\n{resumenParaIa}\nDa un consejo de viaje MUY conciso (máximo 2-3 frases) conectando sus búsquedas anteriores con estos pueblos de Boyacá."
            : $"Destinos sugeridos para el turista:\n{resumenParaIa}\nDa un consejo de viaje MUY conciso (máximo 2-3 frases) invitándolo a combinar estos pueblos.";

        var (consejoIa, proveedor) = await ConsultarProveedorIaAsync(
            promptConsejo,
            new(),
            resumenParaIa,
            ct);

        var usandoIa = !string.IsNullOrWhiteSpace(consejoIa);
        var consejoFinal = usandoIa
            ? consejoIa!.Trim()
            : (busquedas.Count > 0
                ? $"Basado en lo que buscaste ({string.Join(", ", busquedas.Take(3))}), te sugerimos combinar {string.Join(" y ", combinados.Take(2).Select(c => c.Nombre))}. Lleva abrigo ligero para cambios de clima en Boyacá."
                : $"Te recomendamos iniciar por {string.Join(" y ", combinados.Take(2).Select(c => c.Nombre))} para aprovechar su oferta cultural, natural y gastronómica.");

        return new RecomendacionIaResponseDto
        {
            ConsejoGeneralIa = consejoFinal,
            UsandoIa = usandoIa,
            Proveedor = usandoIa ? proveedor : "ML.NET + Base de datos TurismoConecta",
            Recomendaciones = combinados
        };
    }

    // ═══════════════════════════════════════════════════════════════════════
    // CARGA DE DATOS REALES DESDE AZURE SQL SERVER
    // ═══════════════════════════════════════════════════════════════════════
    private sealed record NegocioResumenBd(string Nombre, string Categoria, string? Direccion);

    private sealed record MunicipioContextoBd(
        int IdMunicipio,
        string Nombre,
        string? Descripcion,
        string? Historia,
        string? Clima,
        string? ImagenUrl,
        double? Latitud,
        double? Longitud,
        List<string> Etiquetas,
        List<string> Sitios,
        List<string> Negocios,
        List<NegocioResumenBd> NegociosDetalle,
        List<string> Festividades,
        string? AlertaVigente,
        double? CalificacionPromedio);

    private sealed record UsuarioContextoBd(
        string Nombre,
        string Rol,
        string? MunicipioAsignado,
        List<string> NegociosPropios,
        int PendientesEnSistema,
        List<string> Gustos,
        List<string> Favoritos,
        List<(int IdItinerario, string Nombre, List<string> Paradas)> Itinerarios);

    private async Task<List<MunicipioContextoBd>> CargarCatalogoTuristicoAsync(CancellationToken ct)
    {
        var hoy = DateTime.Today;

        var municipios = await _db.Municipios.AsNoTracking()
            .Where(m => m.Activo)
            .Select(m => new
            {
                m.IdMunicipio,
                m.Nombre,
                m.Descripcion,
                m.Historia,
                m.Clima,
                m.ImagenUrl,
                m.Latitud,
                m.Longitud,
                Etiquetas = m.MunicipioEtiqueta
                    .Where(me => me.IdEtiquetaNavigation.Activo)
                    .Select(me => me.IdEtiquetaNavigation.Nombre)
                    .ToList(),
                Sitios = _db.SitiosTuristicos
                    .Where(s => s.IdMunicipio == m.IdMunicipio && s.Activo)
                    .OrderByDescending(s => s.Destacado)
                    .ThenBy(s => s.Nombre)
                    .Select(s => s.Nombre)
                    .Take(6)
                    .ToList(),
                Negocios = m.Negocios
                    .Where(n => n.Estado == EstadosNegocio.Aprobado)
                    .Select(n => n.Nombre + " (" + n.IdCategoriaNavigation.Nombre + ")")
                    .Take(6)
                    .ToList(),
                NegociosDetalle = m.Negocios
                    .Where(n => n.Estado == EstadosNegocio.Aprobado)
                    .Select(n => new { n.Nombre, Categoria = n.IdCategoriaNavigation.Nombre, n.Direccion })
                    .Take(10)
                    .ToList(),
                Festividades = m.MunicipioFechaRelevantes
                    .Where(f => f.IdFechaRelevanteNavigation.Activo)
                    .OrderBy(f => f.Orden)
                    .Select(f => f.IdFechaRelevanteNavigation.NombreFestividad)
                    .Take(4)
                    .ToList(),
                Promedio = m.Reseñas
                    .Where(r => !r.Moderada)
                    .Select(r => (double?)r.Calificacion)
                    .Average()
            })
            .ToListAsync(ct);

        Dictionary<int, string> alertaPorMun = new();
        try
        {
            var alertas = await _db.AlertasMunicipales.AsNoTracking()
                .Where(a => a.Activa && a.FechaFin >= hoy)
                .OrderByDescending(a => a.Severidad == SeveridadesAlerta.Importante)
                .Select(a => new { a.IdMunicipio, a.Titulo })
                .ToListAsync(ct);

            alertaPorMun = alertas
                .GroupBy(a => a.IdMunicipio)
                .ToDictionary(g => g.Key, g => g.First().Titulo);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Asistente] No se pudieron consultar alertas municipales (tabla opcional)");
        }

        return municipios.Select(m => new MunicipioContextoBd(
            m.IdMunicipio,
            m.Nombre,
            m.Descripcion,
            m.Historia,
            m.Clima,
            m.ImagenUrl,
            m.Latitud is decimal lat ? (double)lat : null,
            m.Longitud is decimal lng ? (double)lng : null,
            m.Etiquetas,
            m.Sitios,
            m.Negocios,
            m.NegociosDetalle.Select(n => new NegocioResumenBd(n.Nombre, n.Categoria, n.Direccion)).ToList(),
            m.Festividades,
            alertaPorMun.GetValueOrDefault(m.IdMunicipio),
            m.Promedio.HasValue ? Math.Round(m.Promedio.Value, 1) : null
        )).ToList();
    }

    private async Task<UsuarioContextoBd?> CargarContextoUsuarioAsync(
        int idUsuario, int? idItinerarioActivo, CancellationToken ct)
    {
        var usuario = await _db.Usuarios.AsNoTracking()
            .Where(u => u.IdUsuario == idUsuario)
            .Select(u => new
            {
                u.Nombre,
                Rol = u.IdRolNavigation.Nombre,
                MunicipioAsignado = u.MunicipioAsignado != null ? u.MunicipioAsignado.Nombre : null,
                u.MunicipioAsignadoId
            })
            .FirstOrDefaultAsync(ct);

        if (usuario is null) return null;

        var gustos = await _db.PreferenciasUsuario.AsNoTracking()
            .Where(p => p.IdUsuario == idUsuario)
            .Select(p => p.IdEtiquetaNavigation.Nombre)
            .ToListAsync(ct);

        var favoritos = await _db.Favoritos.AsNoTracking()
            .Where(f => f.IdUsuario == idUsuario && f.IdMunicipioNavigation != null)
            .Select(f => f.IdMunicipioNavigation!.Nombre)
            .Take(8)
            .ToListAsync(ct);

        var itinerarios = await _db.Itinerarios.AsNoTracking()
            .Where(i => i.IdUsuario == idUsuario && (!idItinerarioActivo.HasValue || i.IdItinerario == idItinerarioActivo.Value))
            .OrderByDescending(i => i.FechaCreacion)
            .Take(3)
            .Select(i => new
            {
                i.IdItinerario,
                i.Nombre,
                Paradas = i.ItinerarioDetalles
                    .OrderBy(d => d.DiaNumero).ThenBy(d => d.Orden)
                    .Select(d => d.IdMunicipioNavigation.Nombre)
                    .ToList()
            })
            .ToListAsync(ct);

        var negociosPropios = await _db.Negocios.AsNoTracking()
            .Where(n => n.IdUsuario == idUsuario)
            .Select(n => $"{n.Nombre} ({n.Estado})")
            .Take(6)
            .ToListAsync(ct);

        int pendientes = 0;
        if (usuario.Rol == Roles.AdminGeneral)
            pendientes = await _db.Negocios.CountAsync(n => n.Estado == EstadosNegocio.Pendiente, ct);
        else if (usuario.Rol == Roles.AdminMunicipio && usuario.MunicipioAsignadoId.HasValue)
            pendientes = await _db.Negocios.CountAsync(n => n.IdMunicipio == usuario.MunicipioAsignadoId && n.Estado == EstadosNegocio.Pendiente, ct);

        return new UsuarioContextoBd(
            usuario.Nombre,
            usuario.Rol,
            usuario.MunicipioAsignado,
            negociosPropios,
            pendientes,
            gustos,
            favoritos,
            itinerarios.Select(i => (i.IdItinerario, i.Nombre, i.Paradas)).ToList());
    }

    private static List<MunicipioContextoBd> SeleccionarMunicipiosRelevantes(
        List<MunicipioContextoBd> catalogo,
        string mensaje,
        List<TurnoChatDto> historial,
        ContextoRutaChatDto? contexto,
        UsuarioContextoBd? usuario)
    {
        var textoReciente = string.Join(" ", historial.TakeLast(2).Select(h => h.Contenido));
        var q = Normalizar(mensaje);
        var qHist = Normalizar(textoReciente);
        var palabras = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p.Length >= 3)
            .ToList();

        var puntuados = catalogo.Select(m =>
        {
            int score = 0;
            var nomNorm = Normalizar(m.Nombre);

            if (q.Contains(nomNorm)) score += 120;
            else if (qHist.Contains(nomNorm)) score += 45;

            if (!string.IsNullOrWhiteSpace(contexto?.NombreMunicipioActual) &&
                nomNorm == Normalizar(contexto.NombreMunicipioActual)) score += 60;

            if (!string.IsNullOrWhiteSpace(usuario?.MunicipioAsignado) &&
                nomNorm == Normalizar(usuario.MunicipioAsignado)) score += 50;

            foreach (var p in palabras)
            {
                if (nomNorm.Contains(p)) score += 40;
                if (m.Etiquetas.Any(e => Normalizar(e).Contains(p))) score += 20;
                if (m.Sitios.Any(s => Normalizar(s).Contains(p))) score += 25;
                if (m.Negocios.Any(n => Normalizar(n).Contains(p))) score += 15;
                if (Normalizar(m.Descripcion ?? "").Contains(p)) score += 10;
            }

            if (contexto?.Latitud is double lat && contexto.Longitud is double lng && m.Latitud.HasValue && m.Longitud.HasValue)
            {
                var km = DistanciaKm(lat, lng, m.Latitud.Value, m.Longitud.Value);
                if (km <= 15) score += 35;
                else if (km <= 40) score += 15;
            }

            if (usuario is not null && usuario.Itinerarios.Any(i => i.Paradas.Contains(m.Nombre)))
                score += 15;

            return (Municipio: m, Score: score);
        })
        .OrderByDescending(x => x.Score)
        .ThenByDescending(x => x.Municipio.CalificacionPromedio ?? 0)
        .Select(x => x.Municipio)
        .Take(8)
        .ToList();

        return puntuados;
    }

    private static string ConstruirContextoPrompt(
        List<MunicipioContextoBd> catalogo,
        List<MunicipioContextoBd> relevantes,
        ContextoRutaChatDto? contexto,
        UsuarioContextoBd? usuario)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Municipios activos en TurismoConecta ({catalogo.Count} en total): {string.Join(", ", catalogo.Select(c => c.Nombre))}");

        if (usuario is not null)
        {
            sb.AppendLine($"Usuario autenticado: {usuario.Nombre} | Rol: {usuario.Rol}.");
            if (!string.IsNullOrWhiteSpace(usuario.MunicipioAsignado))
                sb.AppendLine($"Municipio asignado a este administrador: {usuario.MunicipioAsignado}.");
            if (usuario.NegociosPropios.Count > 0)
                sb.AppendLine($"Negocios del usuario: {string.Join(", ", usuario.NegociosPropios)}.");
            if (usuario.PendientesEnSistema > 0)
                sb.AppendLine($"Establecimientos pendientes de revisión: {usuario.PendientesEnSistema}.");
            if (usuario.Gustos.Count > 0) sb.AppendLine($"Gustos guardados: {string.Join(", ", usuario.Gustos)}.");
            if (usuario.Favoritos.Count > 0) sb.AppendLine($"Favoritos: {string.Join(", ", usuario.Favoritos)}.");
            foreach (var it in usuario.Itinerarios)
                sb.AppendLine($"Itinerario '{it.Nombre}': {string.Join(" -> ", it.Paradas)}.");
        }
        else
        {
            sb.AppendLine("Usuario actual: Visitante sin sesión iniciada.");
        }

        if (contexto is not null)
        {
            if (!string.IsNullOrWhiteSpace(contexto.PaginaActual))
                sb.AppendLine($"Pantalla actual en la web: {contexto.PaginaActual}.");
            if (!string.IsNullOrWhiteSpace(contexto.NombreMunicipioActual))
                sb.AppendLine($"Ubicación/parada actual en mapa: {contexto.NombreMunicipioActual}.");
            if (contexto.Latitud.HasValue && contexto.Longitud.HasValue)
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Coordenadas GPS actuales: {contexto.Latitud:0.####}, {contexto.Longitud:0.####}."));
            if (contexto.BusquedasRecientes is { Count: > 0 })
                sb.AppendLine($"Búsquedas recientes del usuario: {string.Join(", ", contexto.BusquedasRecientes.Take(5))}.");
        }

        sb.AppendLine("\nDETALLE DE MUNICIPIOS RELEVANTES (fuente oficial de la base de datos):");
        foreach (var m in relevantes)
        {
            sb.Append($"- {m.Nombre} (ID {m.IdMunicipio})");
            if (!string.IsNullOrWhiteSpace(m.Clima)) sb.Append($" | Clima: {m.Clima}");
            if (m.CalificacionPromedio.HasValue) sb.Append($" | Calificación: {m.CalificacionPromedio}★");
            if (m.Etiquetas.Count > 0) sb.Append($" | Etiquetas: {string.Join(", ", m.Etiquetas)}");
            if (m.Sitios.Count > 0) sb.Append($" | Sitios turísticos: {string.Join(", ", m.Sitios)}");
            if (m.Negocios.Count > 0) sb.Append($" | Comercios aprobados: {string.Join(", ", m.Negocios)}");
            if (m.Festividades.Count > 0) sb.Append($" | Festividades: {string.Join(", ", m.Festividades)}");
            if (!string.IsNullOrWhiteSpace(m.AlertaVigente)) sb.Append($" | Alerta vigente: {m.AlertaVigente}");
            if (!string.IsNullOrWhiteSpace(m.Descripcion))
            {
                var desc = m.Descripcion.Length > 240 ? m.Descripcion[..240] + "…" : m.Descripcion;
                sb.Append($" | Descripción: {desc}");
            }
            if (!string.IsNullOrWhiteSpace(m.Historia))
            {
                var hist = m.Historia.Length > 200 ? m.Historia[..200] + "…" : m.Historia;
                sb.Append($" | Historia: {hist}");
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    // ═══════════════════════════════════════════════════════════════════════
    // INTEGRACIÓN CON IA EXTERNA (GROK xAI / GEMINI / OPENAI-COMPATIBLE)
    // ═══════════════════════════════════════════════════════════════════════
    private async Task<(string? Texto, string Proveedor)> ConsultarProveedorIaAsync(
        string mensajeUsuario,
        List<TurnoChatDto> historial,
        string contextoBd,
        CancellationToken ct)
    {
        var proveedorConfig = _config["AsistenteIA:Proveedor"];
        var grokKey = _config["AsistenteIA:GrokApiKey"] ?? _config["Grok:ApiKey"];
        var geminiKey = _config["AsistenteIA:GeminiApiKey"] ?? _config["Gemini:ApiKey"];
        var generalKey = _config["AsistenteIA:ApiKey"];

        var apiKey = !string.IsNullOrWhiteSpace(generalKey) ? generalKey
                   : !string.IsNullOrWhiteSpace(grokKey) ? grokKey
                   : geminiKey;

        if (string.IsNullOrWhiteSpace(apiKey))
            return (null, "Base de datos TurismoConecta");

        var proveedor = !string.IsNullOrWhiteSpace(proveedorConfig) ? proveedorConfig.Trim()
                      : !string.IsNullOrWhiteSpace(grokKey) ? "Grok"
                      : "Gemini";

        var instruccionSistema =
            "Eres 'Cóndor Guía', el asistente conversacional de TurismoConecta (Boyacá, Colombia).\n" +
            "Reglas:\n" +
            "1. Mantén una charla fluida, natural, cálida y coherente con el historial de la conversación y con el ROL del usuario (Turista, Administrador Municipal, Administrador de Comercio, Administrador Principal o Visitante).\n" +
            "2. Cuando hables de municipios, sitios turísticos, negocios, festividades o estadísticas de la plataforma, usa ÚNICAMENTE los datos reales entregados abajo (no inventes nombres ni cifras).\n" +
            "3. Puedes conversar libremente sobre viajes por Boyacá, clima, ropa, gastronomía típica, presupuesto, transporte, ayuda sobre cómo usar la plataforma según el rol del usuario y dar consejos prácticos.\n" +
            "4. Sé conciso y claro (3-5 líneas por defecto), ampliando solo si el usuario pide más detalles.\n\n" +
            contextoBd;

        try
        {
            if (proveedor.Equals("Gemini", StringComparison.OrdinalIgnoreCase))
            {
                var modelo = _config["AsistenteIA:Modelo"] ?? "gemini-3.5-flash-lite"; // gemini-2.5-flash ya no se da a claves nuevas (404)
                // La clave va en cabecera, no en la URL: la URL sale en los logs de HttpClient
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{modelo}:generateContent";

                var contents = new List<object>();
                foreach (var h in historial.TakeLast(6))
                {
                    contents.Add(new
                    {
                        role = h.Rol == "assistant" ? "model" : "user",
                        parts = new[] { new { text = h.Contenido } }
                    });
                }
                contents.Add(new { role = "user", parts = new[] { new { text = mensajeUsuario } } });

                var payload = new
                {
                    systemInstruction = new { parts = new[] { new { text = instruccionSistema } } },
                    contents,
                    generationConfig = new { temperature = 0.4, maxOutputTokens = 450 }
                };

                using var reqGemini = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
                reqGemini.Headers.Add("x-goog-api-key", apiKey);

                using var resp = await _http.SendAsync(reqGemini, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    _logger.LogWarning("[AsistenteIA] Gemini respondió {Status}", (int)resp.StatusCode);
                    return (null, "Gemini");
                }

                using var json = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                var texto = json.RootElement
                    .GetProperty("candidates")[0]
                    .GetProperty("content")
                    .GetProperty("parts")[0]
                    .GetProperty("text")
                    .GetString();

                return (texto, $"Gemini ({modelo})");
            }
            else
            {
                // Grok (xAI) u OpenAI-compatible
                var esGrok = proveedor.Equals("Grok", StringComparison.OrdinalIgnoreCase);
                var baseUrl = _config["AsistenteIA:BaseUrl"] ?? (esGrok ? "https://api.x.ai/v1/chat/completions" : "https://api.openai.com/v1/chat/completions");
                var modelo = _config["AsistenteIA:Modelo"] ?? (esGrok ? "grok-3-mini" : "gpt-4o-mini");

                var messages = new List<object>
                {
                    new { role = "system", content = instruccionSistema }
                };
                foreach (var h in historial.TakeLast(6))
                {
                    messages.Add(new
                    {
                        role = h.Rol == "assistant" ? "assistant" : "user",
                        content = h.Contenido
                    });
                }
                messages.Add(new { role = "user", content = mensajeUsuario });

                using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl)
                {
                    Content = JsonContent.Create(new
                    {
                        model = modelo,
                        messages,
                        temperature = 0.4,
                        max_tokens = 450
                    })
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

                using var resp = await _http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    _logger.LogWarning("[AsistenteIA] {Proveedor} respondió {Status}", proveedor, (int)resp.StatusCode);
                    return (null, proveedor);
                }

                using var json = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                var texto = json.RootElement
                    .GetProperty("choices")[0]
                    .GetProperty("message")
                    .GetProperty("content")
                    .GetString();

                return (texto, $"{proveedor} ({modelo})");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AsistenteIA] Error consultando proveedor externo; usando respaldo BD");
            return (null, "Base de datos TurismoConecta");
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // MOTOR CONVERSACIONAL CONECTADO A BASE DE DATOS (RESPALDO FLUIDO)
    // ═══════════════════════════════════════════════════════════════════════
    private static string ConstruirRespuestaLocalDesdeBd(
        string mensaje,
        List<TurnoChatDto> historial,
        List<MunicipioContextoBd> relevantes,
        List<MunicipioContextoBd> catalogo,
        ContextoRutaChatDto? contexto,
        UsuarioContextoBd? usuario)
    {
        var q = Normalizar(mensaje);
        var nombre = usuario?.Nombre;
        var rol = usuario?.Rol ?? "Visitante";
        var saludoNombre = !string.IsNullOrWhiteSpace(nombre) ? $" {nombre}" : "";

        // 1. Saludos y charla cotidiana fluida
        var esSaludo = q is "hola" or "buenas" or "buenos dias" or "buenas tardes" or "buenas noches" or "hey" or "ola"
                       || q.StartsWith("hola ") || q.Contains("como estas") || q.Contains("que tal") || q.Contains("como te va");
        if (esSaludo && q.Length < 45)
        {
            return rol switch
            {
                Roles.AdminGeneral => $"¡Hola{saludoNombre}! Qué gusto saludarte. Te reconozco como Administrador Principal: actualmente hay {catalogo.Count} municipios activos y {usuario?.PendientesEnSistema ?? 0} comercios pendientes de revisión. ¿Conversamos sobre los reportes, la carga masiva o algún municipio?",
                Roles.AdminMunicipio => $"¡Hola{saludoNombre}! Bienvenido, Administrador Municipal{(usuario?.MunicipioAsignado is not null ? $" de {usuario.MunicipioAsignado}" : "")}. Tienes {usuario?.PendientesEnSistema ?? 0} solicitudes pendientes por revisar. ¿En qué te ayudo hoy?",
                Roles.AdminEstablecimiento => $"¡Hola{saludoNombre}! Qué gusto tenerte por aquí como Administrador de Comercio. {(usuario?.NegociosPropios.Count > 0 ? $"Tus negocios registrados: {string.Join(", ", usuario.NegociosPropios)}." : "Puedes registrar y gestionar tu establecimiento.")} ¿Quieres revisar visibilidad, reseñas o consejos para atraer turistas?",
                Roles.Usuario => $"¡Hola{saludoNombre}! Soy el Cóndor Guía, todo muy bien por estas tierras boyacenses. Cuéntame qué tienes en mente hoy: podemos charlar sobre rutas, clima, gastronomía, tu itinerario o cualquier pueblo de Boyacá.",
                _ => "¡Hola! Qué gusto conversar contigo. Soy el Cóndor Guía de TurismoConecta. Podemos charlar sobre Boyacá, recomendarte pueblos según tu plan o ayudarte a armar una ruta. ¿Qué te provoca hacer hoy?"
            };
        }

        // 2. Agradecimientos o despedidas
        if (q.Contains("gracias") || q.Contains("muchas gracias") || q.Contains("chao") || q.Contains("adios") || q.Contains("hasta luego"))
        {
            return $"¡Con muchísimo gusto{saludoNombre}! Aquí sigo volando pendiente de tu recorrido por Boyacá. Cuando necesites conversar o consultar otra ruta, solo escríbeme.";
        }

        // 3. Preguntas sobre identidad, capacidades o qué puede hacer según su rol
        if (q.Contains("quien eres") || q.Contains("que haces") || q.Contains("mi rol") || q.Contains("que puedo hacer") || q.Contains("ayuda"))
        {
            return rol switch
            {
                Roles.AdminGeneral => $"Soy tu asistente como Administrador Principal{saludoNombre}. Puedes supervisar el Panel Maestro, gestionar usuarios/roles, aprobar comercios, exportar reportes en Word/Excel y hacer carga masiva en /admin/carga-masiva.",
                Roles.AdminMunicipio => $"Como Administrador Municipal{(usuario?.MunicipioAsignado is not null ? $" de {usuario.MunicipioAsignado}" : "")}, puedo ayudarte con el estado de tu municipio, sitios turísticos, alertas municipales, aprobación de comercios y reportes exportables en Word/Excel.",
                Roles.AdminEstablecimiento => "Como Administrador de Comercio, te ayudo a optimizar la ficha de tu negocio, entender tus estadísticas de visitas/contactos y responder mejor a las reseñas de los turistas.",
                _ => "Soy el Cóndor Guía: converso contigo sobre Boyacá, te recomiendo pueblos y comercios reales de nuestra base de datos, te ayudo a diseñar itinerarios por carretera y, si activas el GPS en ruta, te voy avisando qué hay a mano derecha o izquierda."
            };
        }

        // 3.5 Aclaraciones / confusión del usuario (evitar repetir la ficha de un pueblo)
        if (q is "osea" or "o sea" or "que" or "como" || q.StartsWith("osea") || q.StartsWith("o sea") || q.Contains("no entendi") || q.Contains("no te entiendo"))
        {
            return $"Disculpa si te di demasiada información de golpe{saludoNombre}. Dime directo qué necesitas ahora mismo (por ejemplo: dónde dormir si tienes sueño, dónde comer, qué ver cerca de tu ubicación o cómo organizar tu ruta) y te respondo al grano.";
        }

        // 3.6 Necesidades y estados del viajero ("tengo sueño", "estoy cansado", "tengo hambre", "qué hay cerca")
        if (q.Contains("sueno") || q.Contains("dormir") || q.Contains("cansado") || q.Contains("cansada")
            || q.Contains("descansar") || q.Contains("hosped") || q.Contains("hotel") || q.Contains("alojamiento") || q.Contains("quedarme"))
        {
            return RecomendarComerciosPorNecesidad(
                catalogo, contexto, usuario,
                esParaDormir: true,
                saludoNombre);
        }

        if (q.Contains("hambre") || q.Contains("almorzar") || q.Contains("cenar") || q.Contains("desayun")
            || q.Contains("cafe") || q.Contains("restaurante") || q.Contains("comer") || q.Contains("comida") || q.Contains("gastronomia") || q.Contains("plato") || q.Contains("tipic"))
        {
            if (q.Contains("tipic") || q.Contains("plato") || q.Contains("gastronomia"))
            {
                var gastro = catalogo.Where(m => m.Etiquetas.Any(e => Normalizar(e).Contains("gastr"))).Select(m => m.Nombre).Take(4).ToList();
                var sug = gastro.Count > 0 ? $" En la plataforma destacan por gastronomía: {string.Join(", ", gastro)}." : "";
                return $"Si hablamos de sabores boyacenses, no te pierdas el cocido boyacense, la trucha, las almojábanas, el queso Paipa y una buena aguapanela con queso.{sug} ¿Quieres que te recomiende restaurantes aprobados cerca de ti?";
            }
            return RecomendarComerciosPorNecesidad(
                catalogo, contexto, usuario,
                esParaDormir: false,
                saludoNombre);
        }

        // 4. Charla práctica de viaje: clima/ropa, itinerarios, presupuesto, cerca de mí
        if (q.Contains("ropa") || q.Contains("clima") || q.Contains("frio") || q.Contains("lluvia") || q.Contains("llevar"))
        {
            return "En Boyacá el clima cambia rápido según la altitud: lleva capas (camiseta, saco o ruana, chaqueta cortavientos impermeable), bloqueador solar para los páramos y calzado cómodo para caminar por calles empedradas. ¿Para qué pueblo o fechas estás empacando?";
        }
        if (q.Contains("itinerario") || q.Contains("como creo") || q.Contains("como armo") || q.Contains("ruta"))
        {
            return "Para armar tu ruta entra a 'Diseña tu Itinerario' (/itinerarios/crear): elige 2 o más municipios, marca las fechas y usa 'Ordenar por cercanía' o 'Sorpréndeme'. Si activas 'Estoy aquí' o 'Activar guía GPS', el mapa acopla el recorrido por carretera desde donde estés.";
        }
        if (q.Contains("cerca") || q.Contains("donde estoy") || q.Contains("alrededor"))
        {
            if (contexto?.Latitud is double lat && contexto.Longitud is double lng)
            {
                var cercanos = catalogo
                    .Where(m => m.Latitud.HasValue && m.Longitud.HasValue)
                    .Select(m => (Mun: m, Km: Math.Round(DistanciaKm(lat, lng, m.Latitud!.Value, m.Longitud!.Value), 1)))
                    .OrderBy(x => x.Km)
                    .Take(3)
                    .ToList();
                if (cercanos.Count > 0)
                {
                    var resumen = string.Join(", ", cercanos.Select(x => $"{x.Mun.Nombre} (~{x.Km} km)"));
                    return $"Desde tu ubicación actual, los municipios más cercanos en nuestra base de datos son: {resumen}. ¿Quieres que revisemos sitios turísticos, hoteles o restaurantes de alguno de ellos?";
                }
            }
        }

        // 5. Detectar municipio mencionado explícitamente en el mensaje o en una pregunta de seguimiento
        var textoReciente = string.Join(" ", historial.TakeLast(2).Select(h => h.Contenido));
        var esSeguimiento = q.Contains("ahi") || q.Contains("alla") || q.Contains("ese") || q.Contains("esa")
                            || q.Contains("sitio") || q.Contains("lugar") || q.Contains("historia")
                            || q.Contains("detalle") || q.Contains("especificacion") || q.Contains("mas info")
                            || q.Contains("visitar") || q.Contains("hacer") || q.Contains("llegar");

        var mencionado = relevantes.FirstOrDefault(m => q.Contains(Normalizar(m.Nombre)))
                         ?? (esSeguimiento
                             ? (relevantes.FirstOrDefault(m => Normalizar(textoReciente).Contains(Normalizar(m.Nombre)))
                                ?? (contexto?.NombreMunicipioActual is not null
                                    ? relevantes.FirstOrDefault(m => Normalizar(m.Nombre) == Normalizar(contexto.NombreMunicipioActual))
                                    : null))
                             : null);

        var pideHoteles = q.Contains("negocio") || q.Contains("comercio");
        var pideSitios = q.Contains("sitio") || q.Contains("lugar") || q.Contains("visitar") || q.Contains("hacer") || q.Contains("turistic");
        var pideHistoria = q.Contains("historia") || q.Contains("origen") || q.Contains("detalle") || q.Contains("especificacion") || q.Contains("mas info");

        if (mencionado is not null)
        {
            if (pideHoteles && !pideHistoria && !pideSitios)
            {
                return mencionado.Negocios.Count > 0
                    ? $"En **{mencionado.Nombre}** tenemos registrados estos comercios verificados: {string.Join(", ", mencionado.Negocios)}. ¿Quieres que revisemos alguno más o sus sitios turísticos?"
                    : $"En **{mencionado.Nombre}** aún no hay comercios aprobados visibles en el directorio, pero sí puedes explorar sus lugares turísticos{(mencionado.Sitios.Count > 0 ? $" como {string.Join(", ", mencionado.Sitios.Take(3))}" : "")}.";
            }

            if (pideSitios && !pideHistoria)
            {
                return mencionado.Sitios.Count > 0
                    ? $"En **{mencionado.Nombre}** te sugiero visitar: {string.Join(", ", mencionado.Sitios)}.{(mencionado.Clima is not null ? $" Su clima es {mencionado.Clima.TrimEnd('.', ' ')}." : "")} ¿Te cuento su historia o prefieres combinarlo con un pueblo cercano?"
                    : $"Sobre **{mencionado.Nombre}**: {(mencionado.Descripcion ?? "es un gran destino boyacense")}. Puedes ver su ficha completa con el botón de abajo.";
            }

            var sb = new StringBuilder();
            sb.Append($"**{mencionado.Nombre}**");
            if (!string.IsNullOrWhiteSpace(mencionado.Clima)) sb.Append($" (clima: {mencionado.Clima})");
            if (mencionado.CalificacionPromedio.HasValue) sb.Append($" · {mencionado.CalificacionPromedio}★");
            sb.AppendLine(":");

            if (mencionado.Etiquetas.Count > 0)
                sb.AppendLine($"• Ofrece: {string.Join(", ", mencionado.Etiquetas.Take(5))}.");
            if (mencionado.Sitios.Count > 0)
                sb.AppendLine($"• Sitios imperdibles: {string.Join(", ", mencionado.Sitios.Take(4))}.");
            if (mencionado.Negocios.Count > 0)
                sb.AppendLine($"• Comercios verificados: {string.Join(", ", mencionado.Negocios.Take(3))}.");
            if (pideHistoria && !string.IsNullOrWhiteSpace(mencionado.Historia))
                sb.AppendLine($"• Historia: {(mencionado.Historia.Length > 200 ? mencionado.Historia[..200] + "…" : mencionado.Historia)}");
            if (mencionado.Festividades.Count > 0)
                sb.AppendLine($"• Festividades: {string.Join(", ", mencionado.Festividades.Take(3))}.");
            if (!string.IsNullOrWhiteSpace(mencionado.AlertaVigente))
                sb.AppendLine($"• Aviso vigente: {mencionado.AlertaVigente}.");

            sb.Append("¿Te gustaría saber sobre su historia, dónde hospedarte o cómo llegar?");
            return sb.ToString();
        }

        // 6. Respuesta conversacional abierta apoyada en la BD
        if (relevantes.Count > 0)
        {
            var top = relevantes.Take(3).ToList();
            var lista = string.Join(" · ", top.Select(m =>
                $"{m.Nombre} ({(m.Sitios.Count > 0 ? m.Sitios[0] : string.Join(", ", m.Etiquetas.Take(2)))})"));

            return $"¡Claro{saludoNombre}! En nuestra base de datos de Boyacá tenemos {catalogo.Count} municipios activos, por ejemplo: {lista}. " +
                   "Cuéntame un poco más de qué buscas (aventura, descanso, historia, gastronomía o gestión de tu cuenta) y seguimos charlando.";
        }

        return $"Aquí estoy{saludoNombre}. Cuéntame qué quieres saber sobre Boyacá o sobre tu cuenta en TurismoConecta y con gusto conversamos.";
    }

    private static string RecomendarComerciosPorNecesidad(
        List<MunicipioContextoBd> catalogo,
        ContextoRutaChatDto? contexto,
        UsuarioContextoBd? usuario,
        bool esParaDormir,
        string saludoNombre)
    {
        var ordenados = catalogo.AsEnumerable();
        if (contexto?.Latitud is double lat && contexto.Longitud is double lng)
        {
            ordenados = ordenados.OrderBy(m =>
                m.Latitud.HasValue && m.Longitud.HasValue
                    ? DistanciaKm(lat, lng, m.Latitud.Value, m.Longitud.Value)
                    : double.MaxValue);
        }

        static bool EsCategoria(string cat, bool dormir)
        {
            var c = Normalizar(cat);
            return dormir
                ? (c.Contains("hosped") || c.Contains("aloj") || c.Contains("hotel") || c.Contains("caba"))
                : (c.Contains("gastr") || c.Contains("restaur") || c.Contains("comid") || c.Contains("cafe"));
        }

        var opciones = new List<string>();
        foreach (var m in ordenados)
        {
            var filtrados = m.NegociosDetalle.Where(n => EsCategoria(n.Categoria, esParaDormir)).Take(3).ToList();
            if (filtrados.Count == 0) continue;

            var distTxt = contexto?.Latitud is double uLat && contexto.Longitud is double uLng && m.Latitud.HasValue && m.Longitud.HasValue
                ? $" (~{Math.Round(DistanciaKm(uLat, uLng, m.Latitud.Value, m.Longitud.Value))} km)"
                : "";

            var nombres = string.Join(", ", filtrados.Select(n =>
                string.IsNullOrWhiteSpace(n.Direccion) ? n.Nombre : $"{n.Nombre} ({n.Direccion})"));
            opciones.Add($"en **{m.Nombre}**{distTxt}: {nombres}");
            if (opciones.Count >= 3) break;
        }

        if (opciones.Count > 0)
        {
            var intro = esParaDormir
                ? $"¡Claro{saludoNombre}! Si tienes sueño y necesitas descansar, aquí tienes opciones reales de hospedaje registradas en la plataforma"
                : $"¡Claro{saludoNombre}! Si buscas dónde comer o tomar algo rico, aquí tienes opciones reales de gastronomía registradas";

            var notaUbicacion = !string.IsNullOrWhiteSpace(contexto?.NombreMunicipioActual)
                ? $" (priorizando cercanía a {contexto.NombreMunicipioActual})"
                : "";

            return $"{intro}{notaUbicacion}: {string.Join("; ", opciones)}. Toca cualquiera de los municipios sugeridos abajo para ver teléfonos y ubicación en el mapa.";
        }

        var paradasTxt = usuario?.Itinerarios.FirstOrDefault().Paradas is { Count: > 0 } p
            ? $" en tu ruta ({string.Join(", ", p)})"
            : "";
        return esParaDormir
            ? $"¡Entendido{saludoNombre}! Por ahora no hay hoteles aprobados cargados cerca{paradasTxt}, pero te recomiendo descansar en el centro del municipio más cercano (como {contexto?.NombreMunicipioActual ?? "Sogamoso, Paipa o Tunja"}) o consultar el mapa de tu ruta."
            : $"¡Entendido{saludoNombre}! Aún no hay restaurantes aprobados registrados cerca{paradasTxt}, pero en la plaza principal de cada municipio encontrarás platos típicos boyacenses.";
    }

    // ═══════════════════════════════════════════════════════════════════════
    // UTILIDADES GEOGRÁFICAS (HAVERSINE, RUMBO Y LADO RELATIVO)
    // ═══════════════════════════════════════════════════════════════════════
    private static string ConstruirFraseGuiaVoz(MunicipioContextoBd m, int distMetros, string lado)
    {
        var distTexto = distMetros >= 1000
            ? $"a {distMetros / 1000.0:0.1} kilómetros"
            : $"a {Math.Max(50, distMetros)} metros";

        var oferta = m.Etiquetas.Count > 0
            ? string.Join(", ", m.Etiquetas.Take(3))
            : "turismo boyacense";

        var sitio = m.Sitios.Count > 0
            ? $" Destaca {m.Sitios[0]}."
            : "";

        var alerta = !string.IsNullOrWhiteSpace(m.AlertaVigente)
            ? $" Ten presente el aviso: {m.AlertaVigente}."
            : "";

        return $"{char.ToUpper(lado[0])}{lado[1..]}, {distTexto}, encontrarás {m.Nombre}, que te brinda {oferta}.{sitio}{alerta}";
    }

    private static string CalcularLadoRelativo(double? rumboUsuario, double rumboDestino)
    {
        if (rumboUsuario is not double rumbo || double.IsNaN(rumbo))
            return "cerca de tu ruta";

        var delta = ((rumboDestino - rumbo + 540.0) % 360.0) - 180.0;
        return delta switch
        {
            >= 25 and <= 155 => "a mano derecha",
            <= -25 and >= -155 => "a mano izquierda",
            > -25 and < 25 => "al frente en tu camino",
            _ => "detrás de tu ruta"
        };
    }

    private static double CalcularRumboGrados(double lat1, double lng1, double lat2, double lng2)
    {
        var rLat1 = lat1 * Math.PI / 180.0;
        var rLat2 = lat2 * Math.PI / 180.0;
        var dLng = (lng2 - lng1) * Math.PI / 180.0;

        var y = Math.Sin(dLng) * Math.Cos(rLat2);
        var x = Math.Cos(rLat1) * Math.Sin(rLat2) - Math.Sin(rLat1) * Math.Cos(rLat2) * Math.Cos(dLng);
        var brng = Math.Atan2(y, x) * 180.0 / Math.PI;
        return (brng + 360.0) % 360.0;
    }

    private static double DistanciaKm(double lat1, double lng1, double lat2, double lng2)
    {
        var dLat = (lat2 - lat1) * Math.PI / 180.0;
        var dLng = (lng2 - lng1) * Math.PI / 180.0;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                + Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0)
                * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return RadioTierraKm * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    private bool EstaSmtpConfigurado() =>
        !string.IsNullOrWhiteSpace(_config["EmailSettings:SmtpServer"]) &&
        !string.IsNullOrWhiteSpace(_config["EmailSettings:SenderEmail"]) &&
        !string.IsNullOrWhiteSpace(_config["EmailSettings:Password"]);

    private static string Normalizar(string texto)
    {
        var formD = texto.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var c in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
