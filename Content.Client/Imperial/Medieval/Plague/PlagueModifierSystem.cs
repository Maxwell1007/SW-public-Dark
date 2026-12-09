using System.Linq;
using Content.Client.UserInterface.Systems.Chat;
using Content.Client.UserInterface.Systems.Chat.Widgets;
using Content.Shared.Chat;
using Content.Shared.Imperial.Medieval.Plague;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;

namespace Content.Client.Imperial.Medieval.Plague;

public sealed class PlagueModifierSystem : EntitySystem
{
    [Dependency] private readonly IOverlayManager _overlays = default!;
    [Dependency] private readonly IUserInterfaceManager _ui = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    private PlagueVisionOverlay _overlay = default!;
    private readonly Dictionary<ChatBox, Action<LineEdit.LineEditEventArgs>> _handlers = new();
    private ChatBox? _lastChat;
    private string _lastDraft = string.Empty;
    private TimeSpan _submittedAt;

    public override void Initialize()
    {
        base.Initialize();
        _overlay = new PlagueVisionOverlay();
        _overlays.AddOverlay(_overlay);
        SubscribeNetworkEvent<PlagueSpeechBlockedMessage>(OnSpeechBlocked);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var controller = _ui.GetUIController<ChatUIController>();
        foreach (var (chat, handler) in _handlers.ToArray())
        {
            if (controller.Chats.Contains(chat)) continue;
            chat.ChatInput.Input.OnTextEntered -= handler;
            _handlers.Remove(chat);
        }
        foreach (var chat in controller.Chats)
        {
            if (_handlers.ContainsKey(chat)) continue;
            Action<LineEdit.LineEditEventArgs> handler = args =>
            {
                var (prefix, _, _) = controller.SplitInputContents(args.Text);
                var channel = prefix == ChatSelectChannel.None ? chat.SelectedChannel : prefix;
                if ((channel & (ChatSelectChannel.Local | ChatSelectChannel.Whisper | ChatSelectChannel.Radio)) == 0) return;
                _lastChat = chat;
                _lastDraft = args.Text;
                _submittedAt = _timing.CurTime;
            };
            chat.ChatInput.Input.OnTextEntered += handler;
            _handlers.Add(chat, handler);
        }
    }

    private void OnSpeechBlocked(PlagueSpeechBlockedMessage args)
    {
        if (_lastChat == null || string.IsNullOrEmpty(_lastDraft) || _timing.CurTime - _submittedAt > args.RestoreWindow ||
            !_ui.GetUIController<ChatUIController>().Chats.Contains(_lastChat) || !string.IsNullOrEmpty(_lastChat.ChatInput.Input.Text)) return;
        _lastChat.ChatInput.Input.SetText(_lastDraft);
        _lastDraft = string.Empty;
    }

    public override void Shutdown()
    {
        foreach (var (chat, handler) in _handlers) chat.ChatInput.Input.OnTextEntered -= handler;
        _handlers.Clear();
        _overlays.RemoveOverlay(_overlay);
        base.Shutdown();
    }
}
