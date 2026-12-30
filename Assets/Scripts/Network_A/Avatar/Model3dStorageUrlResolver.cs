using System;

namespace Network_A.Avatar
{
    /// <summary>
    /// Rewrites Model3D public storage URLs (https://model3d.ir/storage/...) to the
    /// Metarang Nginx reverse proxy (https://dev-world-3d.metarang.com/model3d-storage/...).
    ///
    /// WebGL runs on https://dev-world-3d.metarang.com, so the proxied URL is same-origin
    /// and avoids browser CORS failures from the upstream storage host. The conversion is
    /// centralized, preserves the complete path/query/fragment/percent-encoding verbatim,
    /// and is idempotent. Model3D API endpoints (/api/..., /model3d-api/...) and unrelated
    /// domains are never modified.
    /// </summary>
    public static class Model3dStorageUrlResolver
    {
        /// <summary>Upstream Model3D storage root served by model3d.ir.</summary>
        public const string UpstreamStorageBaseUrl = "https://model3d.ir/storage/";

        /// <summary>Metarang Nginx reverse proxy root for Model3D storage.</summary>
        public const string ProxyStorageBaseUrl = "https://dev-world-3d.metarang.com/model3d-storage/";

        const string UpstreamHost = "model3d.ir";
        const string UpstreamStoragePath = "/storage";

        /// <summary>
        /// Returns true when <paramref name="url"/> points to the upstream Model3D storage
        /// root (http/https, model3d.ir host, /storage path). Proxied or unrelated URLs
        /// return false.
        /// </summary>
        public static bool IsModel3dStorageUrl(string url)
        {
            return !string.IsNullOrWhiteSpace(url) && TryGetStorageSuffix(url.Trim(), out _);
        }

        /// <summary>
        /// Converts an upstream Model3D storage URL to its Metarang proxy URL. Any other
        /// input (including an already-proxied URL) is returned unchanged.
        /// </summary>
        public static string Resolve(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return url;

            string trimmed = url.Trim();
            if (!TryGetStorageSuffix(trimmed, out string suffix))
                return url;

            return ProxyStorageBaseUrl + suffix;
        }

        /// <summary>
        /// Splits the upstream storage prefix without reconstructing the remainder, so
        /// percent-encoding, duplicate slashes, query strings and fragments stay untouched.
        /// </summary>
        static bool TryGetStorageSuffix(string url, out string suffix)
        {
            suffix = null;
            if (string.IsNullOrEmpty(url)) return false;

            int schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd <= 0) return false;

            string scheme = url.Substring(0, schemeEnd);
            bool isHttp = string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
            bool isHttps = string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
            if (!isHttp && !isHttps) return false;

            int authorityStart = schemeEnd + 3;
            int pathStart = url.IndexOf('/', authorityStart);
            if (pathStart < 0) return false;

            string authority = url.Substring(authorityStart, pathStart - authorityStart);
            if (!IsUpstreamAuthority(authority, isHttps)) return false;

            // Match "/storage/" or the exact "/storage" root (optionally followed by ?/#).
            if (MatchesStoragePrefix(url, pathStart))
            {
                suffix = url.Substring(pathStart + UpstreamStoragePath.Length + 1);
                return true;
            }

            if (MatchesStorageRoot(url, pathStart))
            {
                suffix = url.Substring(pathStart + UpstreamStoragePath.Length);
                return true;
            }

            return false;
        }

        static bool IsUpstreamAuthority(string authority, bool isHttps)
        {
            if (string.Equals(authority, UpstreamHost, StringComparison.OrdinalIgnoreCase))
                return true;

            // Tolerate explicit default ports while rejecting any other authority/userinfo.
            string defaultPort = isHttps ? ":443" : ":80";
            return authority.Length == UpstreamHost.Length + defaultPort.Length &&
                   authority.StartsWith(UpstreamHost, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(authority.Substring(UpstreamHost.Length), defaultPort, StringComparison.Ordinal);
        }

        static bool MatchesStoragePrefix(string url, int pathStart)
        {
            int prefixLength = UpstreamStoragePath.Length + 1; // "/storage/"
            if (url.Length < pathStart + prefixLength) return false;
            if (string.CompareOrdinal(url, pathStart, UpstreamStoragePath, 0, UpstreamStoragePath.Length) != 0)
                return false;
            return url[pathStart + UpstreamStoragePath.Length] == '/';
        }

        static bool MatchesStorageRoot(string url, int pathStart)
        {
            int rootEnd = pathStart + UpstreamStoragePath.Length;
            if (url.Length < rootEnd) return false;
            if (string.CompareOrdinal(url, pathStart, UpstreamStoragePath, 0, UpstreamStoragePath.Length) != 0)
                return false;
            if (url.Length == rootEnd) return true;
            char next = url[rootEnd];
            return next == '?' || next == '#';
        }
    }
}
