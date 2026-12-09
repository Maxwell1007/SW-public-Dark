using Robust.Shared.Serialization;

namespace Content.Shared.Imperial.Medieval.Plague;

[Serializable, NetSerializable]
public sealed class PlagueSpeechBlockedMessage : EntityEventArgs
{
    public TimeSpan RestoreWindow;

    public PlagueSpeechBlockedMessage(TimeSpan restoreWindow)
    {
        RestoreWindow = restoreWindow;
    }
}
