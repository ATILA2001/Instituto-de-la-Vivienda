using System;
using System.Collections.Generic;
using System.Linq;

namespace Negocio.Infraestructura
{
    /// <summary>
    /// Reglas puras (sin System.Web) de rutas relativas a la aplicación, para hospedarla en la raíz del
    /// sitio o como sub-aplicación de IIS. <c>appRoot</c> es HttpRequest.ApplicationPath ("/" o "/alias").
    /// </summary>
    public static class ApplicationPaths
    {
        /// <summary>Raíz de la aplicación con barra final: "/" o "/alias/".</summary>
        public static string Root(string appRoot)
        {
            return Prefix(appRoot) + "/";
        }

        /// <summary>Indica si el destino es la raíz de la aplicación, con o sin query o fragmento.</summary>
        public static bool IsRoot(string destination, string appRoot)
        {
            return string.Equals(destination.Split('?', '#')[0], Root(appRoot), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Indica si la ruta pedida (con alias, como HttpRequest.Path) figura entre las permitidas, que son
        /// relativas a la aplicación. La comparación es exacta, incluido el path-info, e ignora la query.
        /// </summary>
        public static bool IsAllowed(string requestedPath, IEnumerable<string> allowedUrls, string appRoot)
        {
            if (string.IsNullOrWhiteSpace(requestedPath))
            {
                return false;
            }

            var prefix = Prefix(appRoot);
            var requested = RelativePath(requestedPath, prefix);

            return allowedUrls
                .Where(url => !string.IsNullOrWhiteSpace(url))
                .Any(url => string.Equals(RelativePath(url, prefix), requested, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Convierte un returnUrl o una URL de página en un destino local de esta aplicación.
        /// Se aceptan rutas relativas ("/x", "~/x" o "x") y URLs absolutas http/https del mismo host
        /// que la request actual (Global.RedirectToLogin envía a Auth.Web el AbsoluteUri de IVC), que se
        /// reducen a su path y query. Cualquier otra URL absoluta, protocol-relative ("//host") o que salga
        /// de la sub-aplicación se descarta y se devuelve la raíz de la aplicación. El salto entre
        /// aplicaciones lo resuelve Auth.Web (allowlist por cliente y /connect/switch-app), no esta página.
        /// </summary>
        public static string LocalDestination(string url, Uri requestUrl, string appRoot)
        {
            var prefix = Prefix(appRoot);
            var destination = ResolveDestination(url?.Trim(), requestUrl, prefix);

            // Ninguna forma de entrada ("~//host", "https://mismo-host//host") puede salir como "//host".
            if (destination == null || IsProtocolRelative(destination))
            {
                return Root(appRoot);
            }

            // En la raíz del sitio no hay sub-aplicación de la que salir.
            if (prefix.Length == 0)
            {
                return destination;
            }

            return HasDotSegments(destination) ? Root(appRoot) : prefix + RemovePrefix(destination, prefix);
        }

        /// <summary>Destino que empieza con el prefijo de la aplicación, o null si la URL se rechaza.</summary>
        private static string ResolveDestination(string url, Uri requestUrl, string prefix)
        {
            // TAB, LF, CR, NUL o espacios internos: el navegador los descarta al parsear el Location y
            // "/<TAB>/evil.com" termina siendo "//evil.com". Auth.Web rechaza lo mismo.
            if (string.IsNullOrEmpty(url) || SeguridadHttp.TieneCaracteresInvalidosParaUrl(url))
            {
                return null;
            }

            if (Uri.TryCreate(url, UriKind.Absolute, out var absolute))
            {
                bool esHttp = absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps;
                bool mismoHost = requestUrl != null
                    && string.Equals(absolute.Host, requestUrl.Host, StringComparison.OrdinalIgnoreCase);
                return esHttp && mismoHost && IsUnder(absolute.PathAndQuery, prefix) ? absolute.PathAndQuery : null;
            }

            if (url.StartsWith("//", StringComparison.Ordinal)
                || url.StartsWith("/\\", StringComparison.Ordinal)
                || url.StartsWith("\\", StringComparison.Ordinal))
            {
                return null;
            }

            // "~/" es explícitamente relativa a la aplicación: siempre lleva el prefijo.
            if (url.StartsWith("~/", StringComparison.Ordinal))
            {
                return prefix + url.Substring(1);
            }

            var path = url.StartsWith("/", StringComparison.Ordinal) ? url : "/" + url;
            return IsUnder(path, prefix) ? path : prefix + path;
        }

        /// <summary>Path sin query, relativo a la aplicación, de una ruta pedida o de una URL de permisos.</summary>
        private static string RelativePath(string url, string prefix)
        {
            url = url.Trim();
            if (Uri.TryCreate(url, UriKind.Absolute, out var absolute))
            {
                url = absolute.PathAndQuery;
            }

            var queryIndex = url.IndexOf('?');
            if (queryIndex >= 0) url = url.Substring(0, queryIndex);

            if (url.StartsWith("~/", StringComparison.Ordinal)) return url.Substring(1);
            if (!url.StartsWith("/", StringComparison.Ordinal)) url = "/" + url;
            return RemovePrefix(url, prefix);
        }

        /// <summary>"" en la raíz del sitio, "/alias" en una sub-aplicación.</summary>
        private static string Prefix(string appRoot)
        {
            return (appRoot ?? string.Empty).TrimEnd('/');
        }

        private static bool IsUnder(string path, string prefix)
        {
            return PrefixLength(path, prefix) >= 0;
        }

        private static string RemovePrefix(string path, string prefix)
        {
            var length = PrefixLength(path, prefix);
            if (length < 0)
            {
                return path;
            }

            var rest = path.Substring(length);
            return rest.StartsWith("/", StringComparison.Ordinal) ? rest : "/" + rest;
        }

        /// <summary>
        /// Largo del tramo inicial de la ruta que es el alias, o -1 si la ruta no está bajo él. El alias se
        /// reconoce sin distinguir mayúsculas, sólo como segmento completo y también codificado ("/mi%20app"),
        /// porque Uri devuelve el path codificado y ApplicationPath no lo está.
        /// </summary>
        private static int PrefixLength(string path, string prefix)
        {
            var end = 0;
            for (var segmentCount = prefix.Count(c => c == '/'); segmentCount > 0; segmentCount--)
            {
                if (end >= path.Length || path[end] != '/')
                {
                    return -1;
                }

                var cut = path.IndexOfAny(new[] { '/', '?', '#' }, end + 1);
                end = cut < 0 ? path.Length : cut;
            }

            var leadingPart = Uri.UnescapeDataString(path.Substring(0, end));
            return string.Equals(leadingPart, prefix, StringComparison.OrdinalIgnoreCase) ? end : -1;
        }

        /// <summary>"//host", o "/\host", que el navegador interpreta igual.</summary>
        private static bool IsProtocolRelative(string destination)
        {
            return destination.Length > 1 && "/\\".IndexOf(destination[0]) >= 0 && "/\\".IndexOf(destination[1]) >= 0;
        }

        /// <summary>
        /// "." o ".." en el path, literales o codificados. El navegador e IIS los resuelven (también con
        /// "\", "%2f" o "%5c" como separador) y el destino podría terminar fuera de la sub-aplicación.
        /// </summary>
        private static bool HasDotSegments(string destination)
        {
            var path = destination.Split('?', '#')[0];
            return Uri.UnescapeDataString(path)
                .Split('/', '\\')
                .Any(segment => segment == "." || segment == "..");
        }
    }
}
