using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using TurismoConecta.api.DTOs.Visibilidad;

namespace TurismoConecta.api.Services.Exportacion;

/// <summary>
/// Generación unificada de archivos Excel (.xlsx) con ClosedXML y Word (.docx) con OpenXML
/// para itinerarios y reportes de visibilidad municipal/departamental.
/// </summary>
public static class DocumentosOfficeHelper
{
    private const string VerdeSelvaHex = "213B31";
    private const string DoradoHex = "E0A94D";
    private const string FondoSuaveHex = "FBF9F5";

    // ═══════════════════════════════════════════════════════════════════════
    // ITINERARIOS -> EXCEL (.xlsx) Y WORD (.docx)
    // ═══════════════════════════════════════════════════════════════════════
    public static byte[] ItinerarioAExcel(ItinerarioExportable iti)
    {
        using var wb = new XLWorkbook();

        var wsResumen = wb.Worksheets.Add("Resumen");
        wsResumen.Cell(1, 1).Value = "TurismoConecta · Itinerario de Viaje";
        EstilarTituloExcel(wsResumen.Range(1, 1, 1, 2));
        wsResumen.Cell(2, 1).Value = "Nombre";
        wsResumen.Cell(2, 2).Value = iti.Nombre;
        wsResumen.Cell(3, 1).Value = "Fecha inicio";
        wsResumen.Cell(3, 2).Value = iti.FechaInicio?.ToString("yyyy-MM-dd") ?? "Sin definir";
        wsResumen.Cell(4, 1).Value = "Fecha fin";
        wsResumen.Cell(4, 2).Value = iti.FechaFin?.ToString("yyyy-MM-dd") ?? "Sin definir";
        wsResumen.Cell(5, 1).Value = "Días totales";
        wsResumen.Cell(5, 2).Value = iti.Dias.Count;
        wsResumen.Cell(6, 1).Value = "Paradas totales";
        wsResumen.Cell(6, 2).Value = iti.CantidadParadas;
        wsResumen.Cell(7, 1).Value = "Observaciones";
        wsResumen.Cell(7, 2).Value = iti.Observaciones ?? "—";
        wsResumen.Cell(8, 1).Value = "Enlace";
        wsResumen.Cell(8, 2).Value = iti.EnlaceWeb;
        wsResumen.Column(1).Style.Font.Bold = true;
        wsResumen.Columns().AdjustToContents();

        var wsParadas = wb.Worksheets.Add("Paradas");
        var headers = new[] { "Día", "Fecha", "Municipio", "Clima", "Km desde anterior", "Minutos estimados", "Sitios destacados", "Avisos vigentes" };
        for (int i = 0; i < headers.Length; i++)
            wsParadas.Cell(1, i + 1).Value = headers[i];
        EstilarEncabezadoExcel(wsParadas.Range(1, 1, 1, headers.Length));

        int row = 2;
        foreach (var dia in iti.Dias)
        {
            foreach (var p in dia.Paradas)
            {
                wsParadas.Cell(row, 1).Value = dia.Numero;
                wsParadas.Cell(row, 2).Value = dia.Fecha?.ToString("yyyy-MM-dd") ?? "—";
                wsParadas.Cell(row, 3).Value = p.Municipio;
                wsParadas.Cell(row, 4).Value = p.Clima ?? "—";
                wsParadas.Cell(row, 5).Value = p.KmDesdeAnterior.HasValue ? (double)p.KmDesdeAnterior.Value : 0;
                wsParadas.Cell(row, 6).Value = p.MinutosDesdeAnterior ?? 0;
                wsParadas.Cell(row, 7).Value = p.SitiosDestacados.Count > 0 ? string.Join(", ", p.SitiosDestacados) : "—";
                wsParadas.Cell(row, 8).Value = p.Avisos.Count > 0 ? string.Join(" | ", p.Avisos.Select(a => a.Titulo)) : "Sin avisos";
                row++;
            }
        }
        wsParadas.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] ItinerarioAWord(ItinerarioExportable iti)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document, true))
        {
            var body = InicializarDocumentoWord(doc);

            AgregarTituloWord(body, iti.Nombre, $"TurismoConecta · Itinerario por Boyacá ({iti.CantidadParadas} paradas)");
            AgregarParrafoWord(body, $"Fechas: {(iti.FechaInicio?.ToString("dd/MM/yyyy") ?? "Por definir")} → {(iti.FechaFin?.ToString("dd/MM/yyyy") ?? "Por definir")}");
            if (!string.IsNullOrWhiteSpace(iti.Observaciones))
                AgregarParrafoWord(body, $"Notas del viaje: {iti.Observaciones}");
            AgregarParrafoWord(body, $"Enlace web: {iti.EnlaceWeb}");

            foreach (var dia in iti.Dias)
            {
                AgregarSubtituloWord(body, $"Día {dia.Numero}" + (dia.Fecha.HasValue ? $" · {dia.Fecha:dd/MM/yyyy}" : ""));

                var filas = dia.Paradas.Select(p => new[]
                {
                    p.Municipio,
                    p.Clima ?? "—",
                    p.KmDesdeAnterior is decimal km ? $"~{km:0.#} km / {p.MinutosDesdeAnterior ?? 0} min" : "Punto de partida",
                    p.SitiosDestacados.Count > 0 ? string.Join(", ", p.SitiosDestacados) : "Ver ficha en la plataforma",
                    p.Avisos.Count > 0 ? string.Join("; ", p.Avisos.Select(a => a.Titulo)) : "Sin alertas"
                }).ToList();

                AgregarTablaWord(body, new[] { "Municipio", "Clima", "Tramo", "Sitios destacados", "Alertas" }, filas);
            }
        }
        return ms.ToArray();
    }

    // ═══════════════════════════════════════════════════════════════════════
    // REPORTES DE VISIBILIDAD -> EXCEL (.xlsx) Y WORD (.docx)
    // ═══════════════════════════════════════════════════════════════════════
    public static byte[] ReporteMunicipalAExcel(ReporteMunicipalDto r)
    {
        using var wb = new XLWorkbook();

        var wsInd = wb.Worksheets.Add("Indicadores");
        wsInd.Cell(1, 1).Value = $"Reporte Municipal: {r.NombreMunicipio}";
        EstilarTituloExcel(wsInd.Range(1, 1, 1, 3));
        wsInd.Cell(2, 1).Value = "Periodo";
        wsInd.Cell(2, 2).Value = $"{r.Periodo.Desde:yyyy-MM-dd} a {r.Periodo.Hasta:yyyy-MM-dd} ({r.Periodo.Dias} días)";

        wsInd.Cell(4, 1).Value = "Indicador";
        wsInd.Cell(4, 2).Value = "Periodo actual";
        wsInd.Cell(4, 3).Value = "Periodo anterior";
        EstilarEncabezadoExcel(wsInd.Range(4, 1, 4, 3));

        var indicadores = new (string Nombre, int Actual, int Anterior)[]
        {
            ("Vistas de la ficha del municipio", r.VistasFicha.Actual, r.VistasFicha.Anterior),
            ("Vistas de establecimientos", r.VistasNegocios.Actual, r.VistasNegocios.Anterior),
            ("Contactos (WhatsApp, teléfono, cómo llegar)", r.Contactos.Actual, r.Contactos.Anterior),
            ("Favoritos nuevos", r.FavoritosNuevos.Actual, r.FavoritosNuevos.Anterior),
            ("Reseñas nuevas", r.ResenasNuevas.Actual, r.ResenasNuevas.Anterior),
            ("Itinerarios nuevos con este municipio", r.ItinerariosNuevos.Actual, r.ItinerariosNuevos.Anterior)
        };
        for (int i = 0; i < indicadores.Length; i++)
        {
            wsInd.Cell(5 + i, 1).Value = indicadores[i].Nombre;
            wsInd.Cell(5 + i, 2).Value = indicadores[i].Actual;
            wsInd.Cell(5 + i, 3).Value = indicadores[i].Anterior;
        }

        wsInd.Cell(12, 1).Value = "Situación actual";
        wsInd.Cell(12, 2).Value = "Valor";
        EstilarEncabezadoExcel(wsInd.Range(12, 1, 12, 2));
        var situacion = new (string Label, object Valor)[]
        {
            ("Viajeros próximos 30 días", r.ViajerosProximos),
            ("Calificación promedio", r.PromedioMunicipio?.ToString("0.0") ?? "Sin reseñas"),
            ("Reseñas totales", r.ResenasMunicipioTotal),
            ("Reseñas retenidas", r.ResenasRetenidas),
            ("Establecimientos aprobados", r.NegociosAprobados),
            ("Establecimientos pendientes", r.NegociosPendientes),
            ("Establecimientos rechazados", r.NegociosRechazados),
            ("Aprobados sin vistas", r.NegociosSinVistas),
            ("Alertas vigentes", r.AlertasVigentes)
        };
        for (int i = 0; i < situacion.Length; i++)
        {
            wsInd.Cell(13 + i, 1).Value = situacion[i].Label;
            wsInd.Cell(13 + i, 2).Value = XLCellValue.FromObject(situacion[i].Valor);
        }
        wsInd.Columns().AdjustToContents();

        var wsNeg = wb.Worksheets.Add("Establecimientos");
        var hNeg = new[] { "Establecimiento", "Categoría", "Vistas", "Contactos", "Favoritos", "Reseñas", "Calificación" };
        for (int i = 0; i < hNeg.Length; i++) wsNeg.Cell(1, i + 1).Value = hNeg[i];
        EstilarEncabezadoExcel(wsNeg.Range(1, 1, 1, hNeg.Length));

        for (int i = 0; i < r.Negocios.Count; i++)
        {
            var n = r.Negocios[i];
            wsNeg.Cell(i + 2, 1).Value = n.Nombre;
            wsNeg.Cell(i + 2, 2).Value = n.Categoria;
            wsNeg.Cell(i + 2, 3).Value = n.Vistas;
            wsNeg.Cell(i + 2, 4).Value = n.Contactos;
            wsNeg.Cell(i + 2, 5).Value = n.FavoritosTotal;
            wsNeg.Cell(i + 2, 6).Value = n.ResenasTotal;
            wsNeg.Cell(i + 2, 7).Value = n.Promedio?.ToString("0.0") ?? "—";
        }
        wsNeg.Columns().AdjustToContents();

        var wsSerie = wb.Worksheets.Add("Serie diaria");
        wsSerie.Cell(1, 1).Value = "Fecha";
        wsSerie.Cell(1, 2).Value = "Vistas";
        wsSerie.Cell(1, 3).Value = "Contactos";
        EstilarEncabezadoExcel(wsSerie.Range(1, 1, 1, 3));
        for (int i = 0; i < r.Serie.Count; i++)
        {
            wsSerie.Cell(i + 2, 1).Value = r.Serie[i].Fecha.ToString("yyyy-MM-dd");
            wsSerie.Cell(i + 2, 2).Value = r.Serie[i].Vistas;
            wsSerie.Cell(i + 2, 3).Value = r.Serie[i].Contactos;
        }
        wsSerie.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] ReporteMunicipalAWord(ReporteMunicipalDto r)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document, true))
        {
            var body = InicializarDocumentoWord(doc);

            AgregarTituloWord(body, $"Reporte Turístico: {r.NombreMunicipio}",
                $"Periodo del {r.Periodo.Desde:dd/MM/yyyy} al {r.Periodo.Hasta:dd/MM/yyyy} ({r.Periodo.Dias} días)");

            AgregarSubtituloWord(body, "Indicadores principales");
            AgregarTablaWord(body,
                new[] { "Indicador", "Periodo actual", "Periodo anterior" },
                new List<string[]>
                {
                    new[] { "Vistas de la ficha", r.VistasFicha.Actual.ToString(), r.VistasFicha.Anterior.ToString() },
                    new[] { "Vistas de establecimientos", r.VistasNegocios.Actual.ToString(), r.VistasNegocios.Anterior.ToString() },
                    new[] { "Contactos a comercios", r.Contactos.Actual.ToString(), r.Contactos.Anterior.ToString() },
                    new[] { "Favoritos nuevos", r.FavoritosNuevos.Actual.ToString(), r.FavoritosNuevos.Anterior.ToString() },
                    new[] { "Reseñas nuevas", r.ResenasNuevas.Actual.ToString(), r.ResenasNuevas.Anterior.ToString() },
                    new[] { "Itinerarios nuevos", r.ItinerariosNuevos.Actual.ToString(), r.ItinerariosNuevos.Anterior.ToString() }
                });

            AgregarSubtituloWord(body, "Situación actual del municipio");
            AgregarParrafoWord(body,
                $"Viajeros próximos 30 días: {r.ViajerosProximos} | Calificación: {(r.PromedioMunicipio is double pm ? $"{pm:0.0} ★ ({r.ResenasMunicipioTotal})" : "Sin reseñas")} | " +
                $"Comercios aprobados: {r.NegociosAprobados}, pendientes: {r.NegociosPendientes}, rechazados: {r.NegociosRechazados}.");

            if (r.Negocios.Count > 0)
            {
                AgregarSubtituloWord(body, "Desempeño por establecimiento");
                AgregarTablaWord(body,
                    new[] { "Establecimiento", "Categoría", "Vistas", "Contactos", "Favoritos", "Calificación" },
                    r.Negocios.Select(n => new[]
                    {
                        n.Nombre,
                        n.Categoria,
                        n.Vistas.ToString(),
                        n.Contactos.ToString(),
                        n.FavoritosTotal.ToString(),
                        n.Promedio is double pr ? $"{pr:0.0} ★ ({n.ResenasTotal})" : "—"
                    }).ToList());
            }
        }
        return ms.ToArray();
    }

    public static byte[] ReporteGeneralAExcel(ResumenGeneralDto g)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Consolidado Boyacá");
        ws.Cell(1, 1).Value = "TurismoConecta · Reporte Departamental Consolidado";
        EstilarTituloExcel(ws.Range(1, 1, 1, 8));
        ws.Cell(2, 1).Value = $"Periodo: {g.Periodo.Desde:yyyy-MM-dd} a {g.Periodo.Hasta:yyyy-MM-dd} ({g.Periodo.Dias} días)";

        var headers = new[] { "Municipio", "Vistas ficha", "Vistas comercios", "Contactos", "Itinerarios", "Aprobados", "Pendientes", "Calificación" };
        for (int i = 0; i < headers.Length; i++) ws.Cell(4, i + 1).Value = headers[i];
        EstilarEncabezadoExcel(ws.Range(4, 1, 4, headers.Length));

        for (int i = 0; i < g.Municipios.Count; i++)
        {
            var m = g.Municipios[i];
            ws.Cell(5 + i, 1).Value = m.Nombre;
            ws.Cell(5 + i, 2).Value = m.VistasFicha;
            ws.Cell(5 + i, 3).Value = m.VistasNegocios;
            ws.Cell(5 + i, 4).Value = m.Contactos;
            ws.Cell(5 + i, 5).Value = m.ItinerariosNuevos;
            ws.Cell(5 + i, 6).Value = m.NegociosAprobados;
            ws.Cell(5 + i, 7).Value = m.NegociosPendientes;
            ws.Cell(5 + i, 8).Value = m.Promedio?.ToString("0.0") ?? "—";
        }
        ws.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] ReporteGeneralAWord(ResumenGeneralDto g)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document, true))
        {
            var body = InicializarDocumentoWord(doc);
            AgregarTituloWord(body, "Reporte Consolidado de Boyacá",
                $"Periodo del {g.Periodo.Desde:dd/MM/yyyy} al {g.Periodo.Hasta:dd/MM/yyyy} ({g.Periodo.Dias} días)");

            AgregarParrafoWord(body,
                $"Vistas totales: {g.Vistas.Actual} | Contactos a comercios: {g.Contactos.Actual} | Itinerarios nuevos: {g.ItinerariosNuevos.Actual} | Reseñas nuevas: {g.ResenasNuevas.Actual}");

            AgregarSubtituloWord(body, "Comparativo por municipio");
            AgregarTablaWord(body,
                new[] { "Municipio", "Vistas ficha", "Vistas comercios", "Contactos", "Itinerarios", "Aprobados", "Calificación" },
                g.Municipios.Select(m => new[]
                {
                    m.Nombre,
                    m.VistasFicha.ToString(),
                    m.VistasNegocios.ToString(),
                    m.Contactos.ToString(),
                    m.ItinerariosNuevos.ToString(),
                    m.NegociosAprobados.ToString(),
                    m.Promedio is double pr ? $"{pr:0.0} ★" : "—"
                }).ToList());
        }
        return ms.ToArray();
    }

    // ═══════════════════════════════════════════════════════════════════════
    // HELPERS INTERNOS (ESTILOS EXCEL Y WORD)
    // ═══════════════════════════════════════════════════════════════════════
    private static void EstilarTituloExcel(IXLRange range)
    {
        range.Merge();
        range.Style.Font.Bold = true;
        range.Style.Font.FontSize = 13;
        range.Style.Font.FontColor = XLColor.FromHtml("#" + DoradoHex);
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#" + VerdeSelvaHex);
    }

    private static void EstilarEncabezadoExcel(IXLRange range)
    {
        range.Style.Font.Bold = true;
        range.Style.Font.FontColor = XLColor.White;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#" + VerdeSelvaHex);
    }

    private static Body InicializarDocumentoWord(WordprocessingDocument doc)
    {
        var main = doc.AddMainDocumentPart();
        main.Document = new Document(new Body());
        return main.Document.Body!;
    }

    private static void AgregarTituloWord(Body body, string titulo, string subtitulo)
    {
        body.AppendChild(new Paragraph(
            new Run(
                new RunProperties(new Bold(), new FontSize { Val = "32" }, new Color { Val = VerdeSelvaHex }),
                new Text(titulo))));

        body.AppendChild(new Paragraph(
            new Run(
                new RunProperties(new Italic(), new FontSize { Val = "20" }, new Color { Val = "5A6961" }),
                new Text(subtitulo))));
    }

    private static void AgregarSubtituloWord(Body body, string texto)
    {
        body.AppendChild(new Paragraph(
            new ParagraphProperties(new SpacingBetweenLines { Before = "240", After = "80" }),
            new Run(
                new RunProperties(new Bold(), new FontSize { Val = "24" }, new Color { Val = VerdeSelvaHex }),
                new Text(texto))));
    }

    private static void AgregarParrafoWord(Body body, string texto)
    {
        body.AppendChild(new Paragraph(
            new ParagraphProperties(new SpacingBetweenLines { After = "100" }),
            new Run(new RunProperties(new FontSize { Val = "20" }), new Text(texto))));
    }

    private static void AgregarTablaWord(Body body, string[] encabezados, List<string[]> filas)
    {
        var tabla = new Table(new TableProperties(
            new TableBorders(
                new TopBorder { Val = BorderValues.Single, Size = 6, Color = "D8D2BE" },
                new BottomBorder { Val = BorderValues.Single, Size = 6, Color = "D8D2BE" },
                new LeftBorder { Val = BorderValues.Single, Size = 4, Color = "D8D2BE" },
                new RightBorder { Val = BorderValues.Single, Size = 4, Color = "D8D2BE" },
                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "E4DEC8" },
                new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "E4DEC8" }),
            new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct }));

        var trHeader = new TableRow();
        foreach (var h in encabezados)
        {
            trHeader.AppendChild(new TableCell(
                new TableCellProperties(new Shading { Val = ShadingPatternValues.Clear, Fill = VerdeSelvaHex }),
                new Paragraph(new Run(
                    new RunProperties(new Bold(), new Color { Val = "FFFFFF" }, new FontSize { Val = "18" }),
                    new Text(h)))));
        }
        tabla.AppendChild(trHeader);

        for (int i = 0; i < filas.Count; i++)
        {
            var tr = new TableRow();
            var fill = i % 2 == 1 ? FondoSuaveHex : "FFFFFF";
            foreach (var celda in filas[i])
            {
                tr.AppendChild(new TableCell(
                    new TableCellProperties(new Shading { Val = ShadingPatternValues.Clear, Fill = fill }),
                    new Paragraph(new Run(new RunProperties(new FontSize { Val = "18" }), new Text(celda ?? "—")))));
            }
            tabla.AppendChild(tr);
        }

        body.AppendChild(tabla);
    }
}
