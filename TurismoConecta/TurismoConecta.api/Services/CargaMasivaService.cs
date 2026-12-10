using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using TurismoConecta.api.Constants;
using TurismoConecta.api.Data;
using TurismoConecta.api.DTOs.Admin;
using TurismoConecta.api.Models;
using TurismoConecta.api.Services.Interfaces;

namespace TurismoConecta.api.Services;

/// <summary>
/// Carga masiva de datos (Excel .xlsx o CSV) para el Administrador General:
/// municipios, sitios turísticos y negocios/establecimientos.
/// </summary>
public class CargaMasivaService : ICargaMasivaService
{
    private readonly AppDbContext _db;

    public CargaMasivaService(AppDbContext db) => _db = db;

    public byte[] GenerarPlantillaExcel(string tipo)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Plantilla");

        var (headers, ejemplo) = tipo.Trim().ToLowerInvariant() switch
        {
            "municipios" => (
                new[] { "Nombre", "Descripcion", "Historia", "Clima", "Latitud", "Longitud", "ImagenUrl", "Etiquetas", "IdDepartamento" },
                new[] { "Paipa", "Capital turística con aguas termales y lago.", "Fundada en 1602, clave en la campaña libertadora.", "14°C · Templado de montaña", "5.7803", "-73.1172", "", "Ecoturismo, Gastronómico", "1" }
            ),
            "sitios" => (
                new[] { "Nombre", "Municipio", "Descripcion", "Categoria", "Altitud", "Destacado", "ImagenUrl" },
                new[] { "Lago Sochagota", "Paipa", "Espejo de agua ideal para deportes náuticos y caminatas.", "Naturaleza", "2525", "SI", "" }
            ),
            "negocios" => (
                new[] { "Nombre", "Municipio", "Categoria", "Descripcion", "Direccion", "Telefono", "Email", "Horario", "Latitud", "Longitud", "Estado" },
                new[] { "Hotel Termales El Lago", "Paipa", "Alojamiento", "Hospedaje campestre frente al lago.", "Km 2 vía al lago", "3105551234", "contacto@ejemplo.com", "24 horas", "5.7685", "-73.1241", "Aprobado" }
            ),
            _ => throw new ArgumentException("Tipo de plantilla no válido. Usa: municipios, sitios o negocios.")
        };

        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(1, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#213B31");
            ws.Cell(2, i + 1).Value = ejemplo[i];
        }
        ws.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public async Task<ResultadoCargaMasivaDto> ImportarAsync(
        string tipo, Stream flujo, string nombreArchivo, int idUsuarioAdmin, CancellationToken ct = default)
    {
        var tipoNorm = tipo.Trim().ToLowerInvariant();
        if (tipoNorm is not ("municipios" or "sitios" or "negocios"))
            throw new ArgumentException("Tipo de carga no válido. Usa: municipios, sitios o negocios.");

        var filas = LeerFilas(flujo, nombreArchivo);
        var resultado = new ResultadoCargaMasivaDto { Tipo = tipoNorm, TotalFilas = filas.Count };
        if (filas.Count == 0) return resultado;

        // Todo o nada: las filas con datos inválidos se saltan y se reportan, pero si la base de datos
        // falla a mitad de la carga se deshace lo ya guardado (no queda una carga a medias).
        // Con EnableRetryOnFailure la transacción debe ir dentro de la estrategia de ejecución.
        var estrategia = _db.Database.CreateExecutionStrategy();
        try
        {
            await estrategia.ExecuteAsync(async () =>
            {
                // Si la estrategia reintenta, se empieza de cero
                _db.ChangeTracker.Clear();
                resultado.Insertados = 0;
                resultado.Actualizados = 0;
                resultado.Errores.Clear();

                await using var transaccion = await _db.Database.BeginTransactionAsync(ct);
                switch (tipoNorm)
                {
                    case "municipios":
                        await ImportarMunicipiosAsync(filas, resultado, ct);
                        break;
                    case "sitios":
                        await ImportarSitiosAsync(filas, resultado, ct);
                        break;
                    case "negocios":
                        await ImportarNegociosAsync(filas, resultado, idUsuarioAdmin, ct);
                        break;
                }
                await transaccion.CommitAsync(ct);
            });
        }
        catch (DbUpdateException ex)
        {
            _db.ChangeTracker.Clear();
            resultado.Insertados = 0;
            resultado.Actualizados = 0;
            resultado.Errores.Add(new ErrorFilaCargaMasivaDto
            {
                Fila = 0,
                Motivo = "No se guardó nada: la base de datos rechazó la carga (" +
                         (ex.InnerException?.Message ?? ex.Message) + "). Revisa el archivo e inténtalo de nuevo."
            });
        }

        return resultado;
    }

    // ═══════════════════════════════════════════════════════════════════════
    // IMPORTADORES POR ENTIDAD
    // ═══════════════════════════════════════════════════════════════════════
    private async Task ImportarMunicipiosAsync(
        List<Dictionary<string, string>> filas, ResultadoCargaMasivaDto res, CancellationToken ct)
    {
        var existentes = await _db.Municipios
            .Include(m => m.MunicipioEtiqueta)
            .ToListAsync(ct);

        var etiquetas = await _db.Etiqueta.Where(e => e.Activo).ToListAsync(ct);
        var deptDefault = await _db.Departamentos.Select(d => d.IdDepartamento).FirstOrDefaultAsync(ct);
        if (deptDefault == 0) deptDefault = 1;

        for (int i = 0; i < filas.Count; i++)
        {
            var f = filas[i];
            var numFila = i + 2;
            var nombre = Obtener(f, "Nombre");
            if (string.IsNullOrWhiteSpace(nombre))
            {
                res.Errores.Add(new() { Fila = numFila, Motivo = "El campo 'Nombre' es obligatorio." });
                continue;
            }

            var idDept = ParseInt(Obtener(f, "IdDepartamento")) ?? deptDefault;
            var existente = existentes.FirstOrDefault(m =>
                m.Nombre.Equals(nombre, StringComparison.OrdinalIgnoreCase) && m.IdDepartamento == idDept);

            var lat = ParseDecimal(Obtener(f, "Latitud"));
            var lng = ParseDecimal(Obtener(f, "Longitud"));

            if (existente is null)
            {
                var nuevo = new Municipio
                {
                    IdDepartamento = idDept,
                    Nombre = nombre,
                    Descripcion = ObtenerNull(f, "Descripcion"),
                    Historia = ObtenerNull(f, "Historia"),
                    Clima = ObtenerNull(f, "Clima"),
                    ImagenUrl = ObtenerNull(f, "ImagenUrl"),
                    Latitud = lat,
                    Longitud = lng,
                    FechaCreacion = DateTime.UtcNow,
                    Activo = true
                };
                _db.Municipios.Add(nuevo);
                await _db.SaveChangesAsync(ct);
                existentes.Add(nuevo);
                AsociarEtiquetas(nuevo.IdMunicipio, Obtener(f, "Etiquetas"), etiquetas);
                res.Insertados++;
            }
            else
            {
                if (ObtenerNull(f, "Descripcion") is string desc) existente.Descripcion = desc;
                if (ObtenerNull(f, "Historia") is string hist) existente.Historia = hist;
                if (ObtenerNull(f, "Clima") is string clima) existente.Clima = clima;
                if (ObtenerNull(f, "ImagenUrl") is string img) existente.ImagenUrl = img;
                if (lat.HasValue) existente.Latitud = lat;
                if (lng.HasValue) existente.Longitud = lng;
                existente.Activo = true;
                AsociarEtiquetas(existente.IdMunicipio, Obtener(f, "Etiquetas"), etiquetas, existente.MunicipioEtiqueta);
                res.Actualizados++;
            }
        }

        await _db.SaveChangesAsync(ct);
    }

    private async Task ImportarSitiosAsync(
        List<Dictionary<string, string>> filas, ResultadoCargaMasivaDto res, CancellationToken ct)
    {
        var municipios = await _db.Municipios.Where(m => m.Activo).ToListAsync(ct);
        var categorias = await _db.Categoria.ToListAsync(ct);
        var sitios = await _db.SitiosTuristicos.ToListAsync(ct);

        for (int i = 0; i < filas.Count; i++)
        {
            var f = filas[i];
            var numFila = i + 2;
            var nombre = Obtener(f, "Nombre");
            var munNombre = Obtener(f, "Municipio");

            if (string.IsNullOrWhiteSpace(nombre) || string.IsNullOrWhiteSpace(munNombre))
            {
                res.Errores.Add(new() { Fila = numFila, Motivo = "'Nombre' y 'Municipio' son obligatorios." });
                continue;
            }

            var mun = municipios.FirstOrDefault(m => m.Nombre.Equals(munNombre, StringComparison.OrdinalIgnoreCase));
            if (mun is null)
            {
                res.Errores.Add(new() { Fila = numFila, Motivo = $"Municipio '{munNombre}' no encontrado." });
                continue;
            }

            var catNombre = Obtener(f, "Categoria");
            var cat = string.IsNullOrWhiteSpace(catNombre)
                ? null
                : categorias.FirstOrDefault(c => c.Nombre.Equals(catNombre, StringComparison.OrdinalIgnoreCase));

            var destacadoTxt = Obtener(f, "Destacado").ToUpperInvariant();
            var destacado = destacadoTxt is "SI" or "SÍ" or "TRUE" or "1";
            var altitud = ParseInt(Obtener(f, "Altitud"));

            var existente = sitios.FirstOrDefault(s =>
                s.IdMunicipio == mun.IdMunicipio && s.Nombre.Equals(nombre, StringComparison.OrdinalIgnoreCase));

            if (existente is null)
            {
                var sitio = new SitioTuristico
                {
                    Nombre = nombre,
                    IdMunicipio = mun.IdMunicipio,
                    Descripcion = ObtenerNull(f, "Descripcion"),
                    IdCategoria = cat?.IdCategoria,
                    Altitud = altitud,
                    Destacado = destacado,
                    ImagenUrl = ObtenerNull(f, "ImagenUrl"),
                    Activo = true
                };
                _db.SitiosTuristicos.Add(sitio);
                sitios.Add(sitio);
                res.Insertados++;
            }
            else
            {
                if (ObtenerNull(f, "Descripcion") is string desc) existente.Descripcion = desc;
                if (cat is not null) existente.IdCategoria = cat.IdCategoria;
                if (altitud.HasValue) existente.Altitud = altitud;
                if (!string.IsNullOrWhiteSpace(destacadoTxt)) existente.Destacado = destacado;
                if (ObtenerNull(f, "ImagenUrl") is string img) existente.ImagenUrl = img;
                existente.Activo = true;
                res.Actualizados++;
            }
        }

        await _db.SaveChangesAsync(ct);
    }

    private async Task ImportarNegociosAsync(
        List<Dictionary<string, string>> filas, ResultadoCargaMasivaDto res, int idUsuarioAdmin, CancellationToken ct)
    {
        var municipios = await _db.Municipios.Where(m => m.Activo).ToListAsync(ct);
        var categorias = await _db.Categoria.ToListAsync(ct);
        var negocios = await _db.Negocios.ToListAsync(ct);

        for (int i = 0; i < filas.Count; i++)
        {
            var f = filas[i];
            var numFila = i + 2;
            var nombre = Obtener(f, "Nombre");
            var munNombre = Obtener(f, "Municipio");
            var catNombre = Obtener(f, "Categoria");

            if (string.IsNullOrWhiteSpace(nombre) || string.IsNullOrWhiteSpace(munNombre) || string.IsNullOrWhiteSpace(catNombre))
            {
                res.Errores.Add(new() { Fila = numFila, Motivo = "'Nombre', 'Municipio' y 'Categoria' son obligatorios." });
                continue;
            }

            var mun = municipios.FirstOrDefault(m => m.Nombre.Equals(munNombre, StringComparison.OrdinalIgnoreCase));
            if (mun is null)
            {
                res.Errores.Add(new() { Fila = numFila, Motivo = $"Municipio '{munNombre}' no encontrado." });
                continue;
            }

            var cat = categorias.FirstOrDefault(c => c.Nombre.Equals(catNombre, StringComparison.OrdinalIgnoreCase));
            if (cat is null)
            {
                res.Errores.Add(new() { Fila = numFila, Motivo = $"Categoría '{catNombre}' no encontrada." });
                continue;
            }

            var estadoRaw = Obtener(f, "Estado");
            var estado = estadoRaw.Equals(EstadosNegocio.Pendiente, StringComparison.OrdinalIgnoreCase)
                ? EstadosNegocio.Pendiente
                : EstadosNegocio.Aprobado;

            var lat = ParseDecimal(Obtener(f, "Latitud"));
            var lng = ParseDecimal(Obtener(f, "Longitud"));

            var existente = negocios.FirstOrDefault(n =>
                n.IdMunicipio == mun.IdMunicipio && n.Nombre.Equals(nombre, StringComparison.OrdinalIgnoreCase));

            if (existente is null)
            {
                var neg = new Negocio
                {
                    Nombre = nombre,
                    IdMunicipio = mun.IdMunicipio,
                    IdCategoria = cat.IdCategoria,
                    IdUsuario = idUsuarioAdmin,
                    Descripcion = ObtenerNull(f, "Descripcion"),
                    Direccion = ObtenerNull(f, "Direccion"),
                    Telefono = ObtenerNull(f, "Telefono"),
                    Email = ObtenerNull(f, "Email"),
                    Horario = ObtenerNull(f, "Horario"),
                    Latitud = lat,
                    Longitud = lng,
                    Estado = estado,
                    FechaRegistro = DateTime.UtcNow,
                    FechaAprobacion = estado == EstadosNegocio.Aprobado ? DateTime.UtcNow : null
                };
                _db.Negocios.Add(neg);
                negocios.Add(neg);
                res.Insertados++;
            }
            else
            {
                existente.IdCategoria = cat.IdCategoria;
                if (ObtenerNull(f, "Descripcion") is string d) existente.Descripcion = d;
                if (ObtenerNull(f, "Direccion") is string dir) existente.Direccion = dir;
                if (ObtenerNull(f, "Telefono") is string tel) existente.Telefono = tel;
                if (ObtenerNull(f, "Email") is string em) existente.Email = em;
                if (ObtenerNull(f, "Horario") is string hor) existente.Horario = hor;
                if (lat.HasValue) existente.Latitud = lat;
                if (lng.HasValue) existente.Longitud = lng;
                existente.Estado = estado;
                res.Actualizados++;
            }
        }

        await _db.SaveChangesAsync(ct);
    }

    private void AsociarEtiquetas(
        int idMunicipio, string rawEtiquetas, List<Etiqueta> catalogo, ICollection<MunicipioEtiqueta>? actuales = null)
    {
        if (string.IsNullOrWhiteSpace(rawEtiquetas)) return;

        var nombres = rawEtiquetas.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var nom in nombres)
        {
            var tag = catalogo.FirstOrDefault(e => e.Nombre.Equals(nom, StringComparison.OrdinalIgnoreCase));
            if (tag is null) continue;
            if (actuales is not null && actuales.Any(a => a.IdEtiqueta == tag.IdEtiqueta)) continue;

            _db.MunicipioEtiqueta.Add(new MunicipioEtiqueta { IdMunicipio = idMunicipio, IdEtiqueta = tag.IdEtiqueta });
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // LECTURA DE EXCEL (.xlsx) O CSV (.csv)
    // ═══════════════════════════════════════════════════════════════════════
    private static List<Dictionary<string, string>> LeerFilas(Stream flujo, string nombreArchivo)
    {
        var ext = Path.GetExtension(nombreArchivo).ToLowerInvariant();
        return ext == ".csv" ? LeerCsv(flujo) : LeerExcel(flujo);
    }

    private static List<Dictionary<string, string>> LeerExcel(Stream flujo)
    {
        using var wb = new XLWorkbook(flujo);
        var ws = wb.Worksheets.First();
        var rango = ws.RangeUsed();
        if (rango is null) return new();

        var primeraFila = rango.FirstRow().RowNumber();
        var ultimaFila = rango.LastRow().RowNumber();
        var colInicio = rango.FirstColumn().ColumnNumber();
        var colFin = rango.LastColumn().ColumnNumber();

        var encabezados = new List<string>();
        for (int c = colInicio; c <= colFin; c++)
            encabezados.Add(ws.Cell(primeraFila, c).GetString().Trim());

        var filas = new List<Dictionary<string, string>>();
        for (int r = primeraFila + 1; r <= ultimaFila; r++)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool tieneAlgo = false;
            for (int c = colInicio; c <= colFin; c++)
            {
                var h = encabezados[c - colInicio];
                if (string.IsNullOrWhiteSpace(h)) continue;
                var val = ws.Cell(r, c).GetFormattedString().Trim();
                if (!string.IsNullOrEmpty(val)) tieneAlgo = true;
                dict[h] = val;
            }
            if (tieneAlgo) filas.Add(dict);
        }

        return filas;
    }

    private static List<Dictionary<string, string>> LeerCsv(Stream flujo)
    {
        using var reader = new StreamReader(flujo, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var headerLine = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(headerLine)) return new();

        var sep = headerLine.Contains(';') ? ';' : ',';
        var headers = headerLine.Split(sep).Select(h => h.Trim().Trim('"')).ToArray();

        var filas = new List<Dictionary<string, string>>();
        while (!reader.EndOfStream)
        {
            var line = reader.ReadLine();
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cols = line.Split(sep);
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < headers.Length && i < cols.Length; i++)
                dict[headers[i]] = cols[i].Trim().Trim('"');
            filas.Add(dict);
        }
        return filas;
    }

    private static string Obtener(Dictionary<string, string> f, string clave) =>
        f.TryGetValue(clave, out var v) ? v.Trim() : "";

    private static string? ObtenerNull(Dictionary<string, string> f, string clave) =>
        f.TryGetValue(clave, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    private static int? ParseInt(string val) =>
        int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static decimal? ParseDecimal(string val)
    {
        if (string.IsNullOrWhiteSpace(val)) return null;
        var norm = val.Replace(',', '.');
        return decimal.TryParse(norm, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
