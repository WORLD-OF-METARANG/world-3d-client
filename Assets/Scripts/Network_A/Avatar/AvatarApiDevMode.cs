using Network_A.Auth;

namespace Network_A.Avatar
{
    /// <summary>
    /// Dev-only switch for the avatar API. While the GlobalAuthManager Dev bypass /
    /// Dev Login session is active, avatar catalog requests and model downloads are
    /// skipped: catalog load failures are treated as soft (empty catalog) so the
    /// flow can continue into the world without models.
    /// </summary>
    public static class AvatarApiDevMode
    {
        public const string SkipLogMessage = "[AvatarApi] DEV_SKIP catalog/download — proceeding without models";

        public static bool IsEnabled => GlobalAuthManager.IsMasterDevBypassEnabled;
    }
}
