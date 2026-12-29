namespace Network_A.Avatar
{
    /// <summary>
    /// Resolves the effective Meta3D avatar API base URL for the current runtime.
    ///
    /// IMPORTANT: Dev bypass / Dev Login bypasses *application* authentication only.
    /// It does NOT install any same-origin /model3d gateway on the game origin:
    /// the base URL is always the configured direct URL (https://dev-world-3d.metarang.com/model3d-api/ or the
    /// configured override). The Dev avatar flow additionally skips avatar
    /// catalog/download requests entirely (see AvatarApiDevMode).
    /// </summary>
    public static class AvatarApiEndpointResolver
    {
        /// <summary>Resolves the base URL. The URL is never rewritten to a same-origin /model3d proxy.</summary>
        public static string ResolveBaseUrl(string configuredBaseUrl)
        {
            return NormalizeBaseUrl(configuredBaseUrl);
        }

        static string NormalizeBaseUrl(string configuredBaseUrl)
        {
            return string.IsNullOrWhiteSpace(configuredBaseUrl)
                ? Model3dAvatarConfig.DefaultBaseUrl
                : configuredBaseUrl.Trim().TrimEnd('/');
        }
    }
}
