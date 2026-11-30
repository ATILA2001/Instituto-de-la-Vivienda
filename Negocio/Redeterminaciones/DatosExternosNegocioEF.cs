using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using Dominio;
using Negocio.Infraestructura;

namespace Negocio.Redeterminaciones
{
    /// <summary>
    /// Acceso a los datos externos que alimentan las grillas de redeterminaciones: último pase SADE
    /// (PASES_SADE), devengado SIGAF (DEVENGADOS) y número especial ACDIR (GEDO). Único lugar que
    /// consulta esas tablas y que maneja su caché en sesión.
    ///
    /// Caché: se guarda en sesión el resultado de cada expediente consultado, también cuando no tiene
    /// datos, para no volver a la base en el mismo request ni en los siguientes. Se limpia al modificar
    /// expedientes (LimpiarCacheSade). El devengado no se cachea porque cambia con cada carga de SIGAF.
    /// </summary>
    public class DatosExternosNegocioEF
    {
        private const string ClaveCacheSade = "CacheSade";
        private const string ClaveCacheAcdir = "CacheAcdir";

        /// <summary>Tamaño de lote para las consultas IN (...) de ACDIR, por el límite de parámetros de SQL Server.</summary>
        private const int TamanioLoteAcdir = 800;

        /// <summary>
        /// Cantidad de expedientes a partir de la cual se lee la tabla completa y se filtra en memoria en vez
        /// de mandar la lista en un IN (...). PASES_SADE y DEVENGADOS no tienen índice por expediente: el
        /// servidor compara cada fila contra toda la lista y el costo crece más que linealmente con su largo
        /// (medido el 29/11/2026 en producción, con unos 6.500 expedientes: 17,5 s SADE y 1,8 s SIGAF por
        /// carga de la grilla de certificados). Con listas cortas (edición de un expediente, una página de
        /// legítimos) la consulta filtrada sigue siendo la más barata: en test, leer PASES_SADE completa
        /// cuesta 1,8 s y la consulta filtrada 1,0 s con 2.000 expedientes y 0,04 s con 2.
        /// </summary>
        public const int UmbralLecturaCompletaSade = 2000;

        /// <summary>
        /// Ídem para DEVENGADOS. Es mucho más bajo porque la suma agrupada de toda la tabla devuelve pocas
        /// filas: en test cuesta 0,09 s, contra 0,07 s de la consulta filtrada con 50 expedientes y 0,9 s con 1.000.
        /// </summary>
        public const int UmbralLecturaCompletaSigaf = 50;

        // ---------- SADE ----------

        /// <summary>Último pase SADE de un expediente; SinDatos si no hay.</summary>
        public UltimoPaseSade ObtenerUltimoPaseSade(string expediente)
        {
            if (string.IsNullOrWhiteSpace(expediente))
                return UltimoPaseSade.SinDatos;

            using (var context = new IVCdbContext())
            {
                var pase = context.PasesSade
                    .AsNoTracking()
                    .Where(p => p.Expediente == expediente)
                    .OrderByDescending(p => p.FechaUltimoPase)
                    .FirstOrDefault();

                return pase == null ? UltimoPaseSade.SinDatos : new UltimoPaseSade(pase.BuzonDestino, pase.FechaUltimoPase);
            }
        }

        /// <summary>
        /// Último pase SADE de varios expedientes. Devuelve sólo los que tienen datos.
        /// Usa la caché de sesión si contiene todos los expedientes pedidos; si no, consulta la base y la actualiza.
        /// </summary>
        public Dictionary<string, UltimoPaseSade> ObtenerUltimosPasesSade(List<string> expedientes)
        {
            // Claves recortadas y sin distinguir mayúsculas: la grafía de PASES_SADE puede diferir de la del pago.
            var pedidos = (expedientes ?? new List<string>())
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Select(e => e.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (pedidos.Count == 0)
                return NuevoDiccionarioSade();

            var cache = ObtenerCacheSade();
            if (cache != null && pedidos.All(cache.ContainsKey))
            {
                var desdeCache = NuevoDiccionarioSade();
                foreach (var expediente in pedidos)
                {
                    if (cache[expediente].TieneDatos)
                        desdeCache[expediente] = cache[expediente];
                }
                return desdeCache;
            }

            try
            {
                var reloj = Stopwatch.StartNew();
                bool lecturaCompleta = pedidos.Count > UmbralLecturaCompletaSade;
                Dictionary<string, UltimoPaseSade> resultado;
                using (var context = new IVCdbContext())
                {
                    if (lecturaCompleta)
                    {
                        // Lista larga: una sola pasada por la tabla y filtro en memoria (ver UmbralLecturaCompletaSade).
                        var todos = context.PasesSade
                            .AsNoTracking()
                            .Select(p => new { p.Expediente, p.BuzonDestino, p.FechaUltimoPase })
                            .ToList();

                        resultado = FiltrarPasesSade(
                            todos.Select(p => new KeyValuePair<string, UltimoPaseSade>(p.Expediente, new UltimoPaseSade(p.BuzonDestino, p.FechaUltimoPase))),
                            pedidos);
                    }
                    else
                    {
                        // "TOP 1 ... ORDER BY fecha DESC" por expediente.
                        var ultimosPases = context.PasesSade
                            .AsNoTracking()
                            .Where(p => pedidos.Contains(p.Expediente))
                            .GroupBy(p => p.Expediente)
                            .Select(g => g.OrderByDescending(p => p.FechaUltimoPase).FirstOrDefault())
                            .ToList();

                        resultado = NormalizarPasesSade(ultimosPases
                            .Where(p => p != null)
                            .Select(p => new KeyValuePair<string, UltimoPaseSade>(p.Expediente, new UltimoPaseSade(p.BuzonDestino, p.FechaUltimoPase))));
                    }
                }
                RegistrarTiempo("SADE", pedidos.Count, resultado.Count, lecturaCompleta, reloj.ElapsedMilliseconds);

                // Actualizar la caché con los que tienen datos y marcar los que no como consultados.
                var cacheActual = cache ?? NuevoDiccionarioSade();
                foreach (var kvp in resultado)
                    cacheActual[kvp.Key] = kvp.Value;
                foreach (var expediente in pedidos)
                {
                    if (!resultado.ContainsKey(expediente))
                        cacheActual[expediente] = UltimoPaseSade.SinDatos;
                }
                ContextoWeb.Actual?.GuardarEnSesion(ClaveCacheSade, cacheActual);

                return resultado;
            }
            catch (Exception ex)
            {
                Trace.TraceError("[SADE] Error en carga masiva: {0}", ex);
                throw;
            }
        }

        /// <summary>
        /// Reindexa los pases por expediente recortado y sin distinguir mayúsculas (la grafía de PASES_SADE puede
        /// diferir de la del pago). Si varias claves coinciden al normalizar, queda el pase de fecha más reciente.
        /// </summary>
        public static Dictionary<string, UltimoPaseSade> NormalizarPasesSade(IEnumerable<KeyValuePair<string, UltimoPaseSade>> pases)
        {
            var resultado = NuevoDiccionarioSade();
            if (pases == null) return resultado;

            foreach (var par in pases)
            {
                if (string.IsNullOrWhiteSpace(par.Key) || par.Value == null) continue;
                var clave = par.Key.Trim();
                if (!resultado.TryGetValue(clave, out var existente) || Nullable.Compare(par.Value.Fecha, existente.Fecha) > 0)
                    resultado[clave] = par.Value;
            }
            return resultado;
        }

        /// <summary>
        /// De todos los pases leídos, los de los expedientes pedidos, con las mismas claves que NormalizarPasesSade
        /// (recortadas, sin distinguir mayúsculas, el más reciente si hay varios). Los pedidos sin pase no aparecen.
        /// Coincide lo mismo que coincidía el IN (...) de la consulta filtrada (ver ConjuntoDeExpedientes).
        /// </summary>
        public static Dictionary<string, UltimoPaseSade> FiltrarPasesSade(
            IEnumerable<KeyValuePair<string, UltimoPaseSade>> pases, IEnumerable<string> expedientesPedidos)
        {
            var pedidos = ConjuntoDeExpedientes(expedientesPedidos);
            return NormalizarPasesSade((pases ?? Enumerable.Empty<KeyValuePair<string, UltimoPaseSade>>())
                .Where(par => par.Key != null && pedidos.Contains(par.Key.TrimEnd(' '))));
        }

        /// <summary>
        /// Conjunto para decidir en memoria qué filas corresponden a los expedientes pedidos, con el mismo
        /// criterio que el IN (...) de SQL Server sobre estas columnas: sin distinguir mayúsculas e ignorando
        /// los espacios finales, pero no los iniciales. Se mantiene a propósito: un valor de la tabla con un
        /// espacio adelante no coincidía con la consulta filtrada y tampoco debe coincidir con la lectura
        /// completa, para que el resultado no dependa del largo de la lista.
        /// </summary>
        private static HashSet<string> ConjuntoDeExpedientes(IEnumerable<string> expedientes) =>
            new HashSet<string>(
                (expedientes ?? Enumerable.Empty<string>()).Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.TrimEnd(' ')),
                StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Deja en el log cuánto tardó cada consulta masiva y por qué camino fue, para poder seguir el tiempo
        /// de carga de las grillas en el servidor sin tener que medirlo desde afuera.
        /// </summary>
        private static void RegistrarTiempo(string origen, int pedidos, int encontrados, bool lecturaCompleta, long milisegundos)
        {
            Trace.TraceInformation("[{0}] {1} expedientes pedidos, {2} con datos, {3}: {4} ms",
                origen, pedidos, encontrados, lecturaCompleta ? "lectura completa" : "consulta filtrada", milisegundos);
        }

        private static Dictionary<string, UltimoPaseSade> NuevoDiccionarioSade() =>
            new Dictionary<string, UltimoPaseSade>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Descarta la caché SADE de la sesión para forzar la recarga desde la base.</summary>
        public static void LimpiarCacheSade()
        {
            ContextoWeb.Actual?.QuitarDeSesion(ClaveCacheSade);
        }

        private static Dictionary<string, UltimoPaseSade> ObtenerCacheSade()
        {
            return ContextoWeb.Actual?.ObtenerDeSesion(ClaveCacheSade) as Dictionary<string, UltimoPaseSade>;
        }

        // ---------- SIGAF (DEVENGADOS) ----------

        /// <summary>Suma de IMPORTE_PP devengado por expediente, en una sola consulta.</summary>
        public Dictionary<string, decimal> ObtenerDevengados(List<string> expedientes)
        {
            if (expedientes == null || !expedientes.Any())
                return new Dictionary<string, decimal>();

            try
            {
                var reloj = Stopwatch.StartNew();
                bool lecturaCompleta = expedientes.Count > UmbralLecturaCompletaSigaf;
                Dictionary<string, decimal> resultado;
                using (var context = new IVCdbContext())
                {
                    if (lecturaCompleta)
                    {
                        // Lista larga: suma agrupada de toda la tabla y filtro en memoria (ver UmbralLecturaCompletaSade).
                        var todos = context.Devengados
                            .AsNoTracking()
                            .Where(d => d.EeFinanciera != null)
                            .GroupBy(d => d.EeFinanciera)
                            .Select(g => new { Expediente = g.Key, Total = g.Sum(d => (decimal?)d.ImportePp) ?? 0 })
                            .ToDictionary(r => r.Expediente, r => r.Total);

                        resultado = FiltrarDevengados(todos, expedientes);
                    }
                    else
                    {
                        var porExpediente = context.Devengados
                            .AsNoTracking()
                            .Where(d => expedientes.Contains(d.EeFinanciera))
                            .GroupBy(d => d.EeFinanciera)
                            .Select(g => new { Expediente = g.Key, Total = g.Sum(d => (decimal?)d.ImportePp) ?? 0 })
                            .ToDictionary(r => r.Expediente, r => r.Total);

                        resultado = NormalizarDevengados(porExpediente);
                    }
                }
                RegistrarTiempo("SIGAF", expedientes.Count, resultado.Count, lecturaCompleta, reloj.ElapsedMilliseconds);
                return resultado;
            }
            catch (Exception ex)
            {
                Trace.TraceError("[SIGAF] Error en carga masiva: {0}", ex);
                throw;
            }
        }

        /// <summary>
        /// Las claves del devengado vienen agrupadas por SQL con la grafía de la tabla DEVENGADOS, que puede
        /// diferir del expediente cargado en el pago en mayúsculas o espacios. Se reindexan recortadas y sin
        /// distinguir mayúsculas; si dos claves coinciden al normalizar, el devengado del expediente es la suma.
        /// </summary>
        public static Dictionary<string, decimal> NormalizarDevengados(IReadOnlyDictionary<string, decimal> devengados)
        {
            var resultado = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            if (devengados == null) return resultado;

            foreach (var par in devengados)
            {
                if (string.IsNullOrWhiteSpace(par.Key)) continue;
                var clave = par.Key.Trim();
                resultado[clave] = resultado.TryGetValue(clave, out var acumulado) ? acumulado + par.Value : par.Value;
            }
            return resultado;
        }

        /// <summary>
        /// Del devengado de todos los expedientes, el de los pedidos, con las mismas claves que NormalizarDevengados
        /// (recortadas, sin distinguir mayúsculas, sumando las que coinciden). Los pedidos sin devengado no aparecen.
        /// Coincide lo mismo que coincidía el IN (...) de la consulta filtrada (ver ConjuntoDeExpedientes).
        /// </summary>
        public static Dictionary<string, decimal> FiltrarDevengados(
            IReadOnlyDictionary<string, decimal> devengados, IEnumerable<string> expedientesPedidos)
        {
            var pedidos = ConjuntoDeExpedientes(expedientesPedidos);
            var delPedido = (devengados ?? new Dictionary<string, decimal>())
                .Where(par => par.Key != null && pedidos.Contains(par.Key.TrimEnd(' ')))
                .ToDictionary(par => par.Key, par => par.Value);
            return NormalizarDevengados(delPedido);
        }

        // ---------- ACDIR (GEDO) ----------

        private class AcdirRowDto
        {
            public string Expediente { get; set; }
            public string Acdir { get; set; }
            public DateTime? Fecha { get; set; }
        }

        /// <summary>
        /// Número especial ACDIR (GEDO) más reciente por expediente. Devuelve sólo los expedientes que tienen uno.
        /// Consulta en lotes, con caché de sesión (también de los no encontrados).
        /// </summary>
        public Dictionary<string, string> ObtenerAcdirs(List<string> expedientes)
        {
            var resultado = new Dictionary<string, string>();
            var expedientesValidos = (expedientes ?? new List<string>())
                .Where(e => !string.IsNullOrEmpty(e))
                .Distinct()
                .ToList();
            if (expedientesValidos.Count == 0)
                return resultado;

            try
            {
                var cacheActual = ContextoWeb.Actual?.ObtenerDeSesion(ClaveCacheAcdir) as Dictionary<string, string>
                                  ?? new Dictionary<string, string>();

                var faltantes = expedientesValidos.Where(e => !cacheActual.ContainsKey(e)).ToList();
                if (faltantes.Any())
                {
                    for (int i = 0; i < faltantes.Count; i += TamanioLoteAcdir)
                    {
                        var lote = faltantes.Skip(i).Take(TamanioLoteAcdir).ToList();

                        foreach (var fila in ConsultarAcdir(lote))
                            cacheActual[fila.Expediente] = fila.Acdir;

                        foreach (var expediente in lote)
                        {
                            if (!cacheActual.ContainsKey(expediente))
                                cacheActual[expediente] = null;
                        }
                    }

                    ContextoWeb.Actual?.GuardarEnSesion(ClaveCacheAcdir, cacheActual);
                }

                foreach (var expediente in expedientesValidos)
                {
                    if (cacheActual.TryGetValue(expediente, out var valor) && !string.IsNullOrEmpty(valor))
                        resultado[expediente] = valor;
                }

                return resultado;
            }
            catch (Exception ex)
            {
                Trace.TraceError("[ACDIR] Error en consulta bulk: {0}", ex);
                throw;
            }
        }

        /// <summary>
        /// Fila de GEDO con la mayor FECHA_FIRMA por expediente. SQL parametrizado: la entidad AcdirEF declara
        /// NRO_EXPEDIENTE como clave pero GEDO tiene varias filas por expediente y no mapea FECHA_FIRMA; hasta
        /// corregir ese mapeo, la consulta se hace a mano.
        /// </summary>
        private static List<AcdirRowDto> ConsultarAcdir(List<string> lote)
        {
            var parametros = new List<SqlParameter>();
            var marcadores = new List<string>();
            for (int p = 0; p < lote.Count; p++)
            {
                var nombre = "@p" + p;
                marcadores.Add(nombre);
                parametros.Add(new SqlParameter(nombre, lote[p]));
            }

            var sql = $@"
SELECT g.NRO_EXPEDIENTE AS Expediente, g.NRO_ESPECIAL AS Acdir, g.FECHA_FIRMA AS Fecha
FROM GEDO g
INNER JOIN (
    SELECT NRO_EXPEDIENTE, MAX(FECHA_FIRMA) AS MaxFecha
    FROM GEDO
    WHERE NRO_EXPEDIENTE IN ({string.Join(",", marcadores)})
    GROUP BY NRO_EXPEDIENTE
) m ON g.NRO_EXPEDIENTE = m.NRO_EXPEDIENTE AND g.FECHA_FIRMA = m.MaxFecha";

            using (var context = new IVCdbContext())
            {
                return context.Database.SqlQuery<AcdirRowDto>(sql, parametros.ToArray()).ToList();
            }
        }
    }
}
