namespace Network_A.Avatar
{
    /// <summary>
    /// Implemented by the component that owns the authoritative dedicated-server
    /// player_state transport for the local player. MetaAvatarNetSync publishes
    /// committed local selections through this interface so the selected avatar is
    /// included in the next player_state snapshot without relying on a second,
    /// non-authoritative sender.
    /// </summary>
    public interface ILocalAvatarPublisher
    {
        void PublishLocalAvatar(string avatarId, string avatarRevision);
    }
}
