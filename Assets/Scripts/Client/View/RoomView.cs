using Game.Net;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The online room — where two players meet before (and between) matches:
    ///
    ///                    GAME ROOM · hosted by Sam
    ///     [ (A) Alex  Rename ]  [ INVITE A FRIEND   ]  [ (S) Sam          ]
    ///     [     GUEST · YOU  ]  [ code [Copy] ...   ]  [     HOST         ]
    ///     [    portrait      ]  [ CHAT              ]  [    portrait      ]
    ///     [    Berserker     ]  [ ...               ]  [    Blood Mage    ]
    ///     [ hero list      ▾ ]  [                   ]  [                  ]
    ///     [ ● In the room    ]  [ Leave     [READY] ]  [ ● In the room    ]
    ///
    /// Your own seat is always on the left, even as the guest: blue for you and
    /// coral for them, the same as the board. Only your own seat has the hero list
    /// and Rename. The guest picks a hero and presses Ready; the host's Start waits
    /// for that. After a match both come back here for a rematch.
    ///
    /// No text can overlap: names are shortened with "…" to their slot
    /// (UiKit.SetFitted), status lines are short, the internet line shrinks to fit,
    /// and chat breaks over-long words.
    ///
    /// Pure view: Redraw renders a RoomState (the host's own, or the copy the
    /// guest was sent); every click goes to GameController.
    /// </summary>
    public class RoomView
    {
        /// <summary>What the host's invite panel shows.</summary>
        public struct Invite
        {
            public string Code;            // the internet code; null = none (yet)
            public string LanAddress;      // "192.168.1.5:7777"
            public InternetStage Stage;
            public string Status;          // one line about the internet side
        }

        public enum InternetStage { None, Working, Open, Failed }

        // Layout (easily changeable)
        // 440 + 24 + 792 + 24 + 440 = 1720 wide, which still fits a 16:10 screen.
        const float SeatW = 440f, SeatH = 680f;
        const float WideW = 792f;                      // the middle column: invite, chat, buttons
        const float ColumnGap = 24f;
        const float ColumnsTop = 400f;                 // the columns' top edge, up from screen centre
        const float InviteH = 160f;
        const float ChatH = SeatH - InviteH - 16f;     // so the chat ends level with the seats
        const float HeroTop = 110f;                    // where the portrait starts, down from a seat's top
        const float HintY = -330f, ButtonsY = -410f;
        const float NameX = 94f;                       // where the name starts, right of the avatar
        const float RenameW = 96f;
        const float NameWidthFull = SeatW - NameX - 24f;

        class SeatRefs
        {
            public RectTransform Card;
            public Image Accent, Avatar, StatusDot;
            public GameObject Filled, Empty;
            public Text Initial, Name, Role, Status;
            public Image ChipImage;
            public Text ChipLabel;
            public Button Rename;
            public InputField NameEdit;
            public HeroSeatView Hero;
        }

        GameController _controller;
        GameObject _root;
        Text _subtitle;
        /// <summary>By where they are on screen, not by room seat: [0] = left = you.</summary>
        readonly SeatRefs[] _seats = new SeatRefs[2];
        bool _renaming;

        GameObject _invitePanel;
        Text _codeText, _lanText, _internetText;
        Image _internetDot;
        Button _copyButton, _retryButton;
        GameObject _infoPanel;
        Text _infoText;

        RectTransform _chatContent;
        ScrollRect _chatScroll;
        InputField _chatInput;
        string _chatKey;

        Button _primary, _secondary;
        Text _hint;

        string _inviteCode;
        float _copiedUntil = -1f;
        bool _isHost;
        RoomState _room;
        int _mySeat;

        public bool Visible => _root != null && _root.activeSelf;

        // ------------------------------------------------------------------
        // Build (once)
        // ------------------------------------------------------------------

        public void Build(GameController controller)
        {
            _controller = controller;
            _root = UiKit.NewCanvas("RoomCanvas", 30);

            UiKit.MenuBackground(_root.transform);
            UiKit.ScreenTitle(_root.transform, "GAME ROOM");
            _subtitle = UiKit.Label(_root.transform, "Subtitle", "", 17, UiKit.InkDim, new Vector2(0.5f, 1f),
                                    new Vector2(0f, -96f), new Vector2(1000f, 26f), TextAnchor.MiddleCenter);

            float seatX = (WideW + SeatW) * 0.5f + ColumnGap;
            _seats[0] = BuildSeat(-seatX);
            _seats[1] = BuildSeat(seatX);

            BuildInvitePanel();
            BuildInfoPanel();
            BuildChat();

            _hint = UiKit.Label(_root.transform, "Hint", "", 17, UiKit.InkDim, new Vector2(0.5f, 0.5f),
                                new Vector2(0f, HintY), new Vector2(WideW, 28f), TextAnchor.MiddleCenter);
            _secondary = UiKit.Button(_root.transform, "Leave", "Leave Room", UiKit.Quiet, new Vector2(0.5f, 0.5f),
                                      new Vector2(-WideW * 0.5f + 130f, ButtonsY), new Vector2(260f, 58f),
                                      () => _controller.OnRoomLeaveClicked());
            _primary = UiKit.Button(_root.transform, "Primary", "Start Match", UiKit.Go, new Vector2(0.5f, 0.5f),
                                    new Vector2(WideW * 0.5f - 170f, ButtonsY), new Vector2(340f, 64f),
                                    () => _controller.OnRoomPrimaryClicked(), 24);

            _root.SetActive(false);
        }

        SeatRefs BuildSeat(float x)
        {
            var s = new SeatRefs();
            s.Card = UiKit.Rect(_root.transform, "Seat", new Vector2(0.5f, 0.5f), new Vector2(x, ColumnsTop),
                                new Vector2(SeatW, SeatH), new Vector2(0.5f, 1f));
            UiKit.Rounded(s.Card, UiKit.Panel, 18f);

            var accent = UiKit.Rect(s.Card, "Accent", new Vector2(0.5f, 1f), new Vector2(0f, -1f), new Vector2(SeatW - 36f, 4f));
            s.Accent = UiKit.Rounded(accent, UiKit.You, 2f);

            // ---- someone in the seat ----
            var filled = UiKit.Fill(s.Card, "Filled");
            s.Filled = filled.gameObject;

            s.Initial = UiKit.Avatar(filled, "Avatar", new Vector2(0f, 1f), new Vector2(24f, -26f), 56f, UiKit.You, out s.Avatar);
            s.Name = UiKit.Label(filled, "Name", "", 26, UiKit.Ink, new Vector2(0f, 1f), new Vector2(NameX, -24f),
                                 new Vector2(NameWidthFull, 36f), TextAnchor.MiddleLeft, FontStyle.Bold);
            s.Name.supportRichText = false;   // a name is just text
            s.Role = UiKit.Label(filled, "Role", "", 13, UiKit.InkDim, new Vector2(0f, 1f), new Vector2(NameX, -62f),
                                 new Vector2(NameWidthFull, 20f), TextAnchor.MiddleLeft, FontStyle.Bold);

            s.Rename = UiKit.Button(filled, "Rename", "Rename", UiKit.Quiet, new Vector2(1f, 1f), new Vector2(-24f, -61f),   // under the name, so the name keeps the whole row
                                    new Vector2(RenameW, 28f), BeginRename, 14, 10f);
            var editRect = UiKit.Rect(filled, "NameEdit", new Vector2(0f, 1f), new Vector2(NameX - 6f, -22f),
                                      new Vector2(NameWidthFull + 6f, 40f));
            s.NameEdit = UiKit.Input(editRect, "Field", "Your name", new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, 22);
            UiKit.Stretch((RectTransform)s.NameEdit.transform);
            ((RectTransform)s.NameEdit.transform).offsetMin = Vector2.zero;
            ((RectTransform)s.NameEdit.transform).offsetMax = Vector2.zero;
            s.NameEdit.characterLimit = RoomState.MaxNameLength;
            var edit = s.NameEdit;
            edit.onEndEdit.AddListener(text => EndRename(edit, text));
            editRect.gameObject.SetActive(false);

            var divider = UiKit.Rect(filled, "Divider", new Vector2(0.5f, 1f), new Vector2(0f, -98f), new Vector2(SeatW - 48f, 1f));
            divider.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.07f);

            s.Hero = new HeroSeatView(filled, -HeroTop, SeatW - 48f, heroId => _controller.OnRoomHeroPicked(heroId));

            var dot = UiKit.Rect(filled, "StatusDot", new Vector2(0f, 0f), new Vector2(29f, 31f), new Vector2(9f, 9f),
                                 new Vector2(0.5f, 0.5f));
            s.StatusDot = UiKit.Rounded(dot, UiKit.Good, 4.5f);
            s.Status = UiKit.Label(filled, "Status", "", 15, UiKit.InkDim, new Vector2(0f, 0f), new Vector2(42f, 20f),
                                   new Vector2(250f, 22f), TextAnchor.MiddleLeft);
            var chip = UiKit.Rect(filled, "Chip", new Vector2(1f, 0f), new Vector2(-24f, 17f), new Vector2(116f, 28f));
            s.ChipImage = UiKit.Rounded(chip, UiKit.Quiet, 14f);
            s.ChipLabel = UiKit.Label(chip, "", 13, UiKit.Ink, TextAnchor.MiddleCenter, FontStyle.Bold);

            // ---- nobody yet ----
            var empty = UiKit.Fill(s.Card, "Empty");
            s.Empty = empty.gameObject;
            UiKit.Avatar(empty, "Avatar", new Vector2(0.5f, 0.5f), new Vector2(0f, 46f), 56f, UiKit.Quiet, out _).text = "?";
            UiKit.Label(empty, "Waiting", "Waiting for a player...", 24, UiKit.InkDim, new Vector2(0.5f, 0.5f),
                        new Vector2(0f, -16f), new Vector2(SeatW - 40f, 34f), TextAnchor.MiddleCenter, FontStyle.Bold);
            UiKit.Label(empty, "HowTo", "Friends on your network see this room in their list.", 15, UiKit.InkDim,
                        new Vector2(0.5f, 0.5f), new Vector2(0f, -52f), new Vector2(SeatW - 40f, 22f), TextAnchor.MiddleCenter);
            return s;
        }

        void BuildInvitePanel()
        {
            var panel = UiKit.Rect(_root.transform, "Invite", new Vector2(0.5f, 0.5f), new Vector2(0f, ColumnsTop),
                                   new Vector2(WideW, InviteH), new Vector2(0.5f, 1f));
            UiKit.Rounded(panel, UiKit.Panel, 18f);
            _invitePanel = panel.gameObject;

            UiKit.Label(panel, "Header", "INVITE A FRIEND", 13, UiKit.InkDim, new Vector2(0f, 1f), new Vector2(24f, -16f),
                        new Vector2(300f, 22f), TextAnchor.MiddleLeft, FontStyle.Bold);
            _lanText = UiKit.Label(panel, "LanAddress", "", 13, UiKit.InkDim, new Vector2(1f, 1f), new Vector2(-24f, -16f),
                                   new Vector2(320f, 22f), TextAnchor.MiddleRight);
            UiKit.Label(panel, "Lan", "On your network: your friend sees this room in their list automatically.", 15, UiKit.Ink,
                        new Vector2(0f, 1f), new Vector2(24f, -44f), new Vector2(WideW - 48f, 24f));

            UiKit.Label(panel, "Internet", "Over the internet:", 15, UiKit.Ink, new Vector2(0f, 1f), new Vector2(24f, -78f),
                        new Vector2(160f, 36f));
            var codeBox = UiKit.Rect(panel, "Code", new Vector2(0f, 1f), new Vector2(186f, -78f), new Vector2(250f, 36f));
            UiKit.Rounded(codeBox, UiKit.Field, 10f);
            _codeText = UiKit.Label(codeBox, "", 20, UiKit.Ink, TextAnchor.MiddleCenter, FontStyle.Bold);
            _copyButton = UiKit.Button(panel, "Copy", "Copy", UiKit.Primary, new Vector2(0f, 1f), new Vector2(446f, -78f),
                                       new Vector2(110f, 36f), () => _controller.OnCopyInviteClicked(_inviteCode), 16, 10f);
            _retryButton = UiKit.Button(panel, "Retry", "Try Again", UiKit.Quiet, new Vector2(0f, 1f),
                                        new Vector2(566f, -78f), new Vector2(140f, 36f),
                                        () => _controller.OpenToInternet(), 15, 10f);

            var dot = UiKit.Rect(panel, "InternetDot", new Vector2(0f, 1f), new Vector2(29f, -137f), new Vector2(9f, 9f),
                                 new Vector2(0.5f, 0.5f));
            _internetDot = UiKit.Rounded(dot, UiKit.Warn, 4.5f);
            _internetText = UiKit.Label(panel, "InternetStatus", "", 14, UiKit.InkDim, new Vector2(0f, 1f), new Vector2(42f, -124f),
                                      new Vector2(WideW - 66f, 26f), TextAnchor.MiddleLeft);
            // One line normally; a longer message shrinks to fit rather than spill out of the panel.
            _internetText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _internetText.verticalOverflow = VerticalWrapMode.Truncate;
            _internetText.resizeTextForBestFit = true;
            _internetText.resizeTextMinSize = 11;
            _internetText.resizeTextMaxSize = 14;
        }

        void BuildInfoPanel()
        {
            var panel = UiKit.Rect(_root.transform, "Info", new Vector2(0.5f, 0.5f), new Vector2(0f, ColumnsTop),
                                   new Vector2(WideW, InviteH), new Vector2(0.5f, 1f));
            UiKit.Rounded(panel, UiKit.Panel, 18f);
            _infoPanel = panel.gameObject;
            _infoText = UiKit.Label(panel, "Text", "", 19, UiKit.Ink, new Vector2(0.5f, 0.5f), Vector2.zero,
                                    new Vector2(WideW - 60f, 120f), TextAnchor.MiddleCenter);
            _infoText.horizontalOverflow = HorizontalWrapMode.Wrap;
        }

        void BuildChat()
        {
            var panel = UiKit.Rect(_root.transform, "Chat", new Vector2(0.5f, 0.5f), new Vector2(0f, ColumnsTop - SeatH),
                                   new Vector2(WideW, ChatH), new Vector2(0.5f, 0f));
            UiKit.Rounded(panel, UiKit.Panel, 18f);
            UiKit.Label(panel, "Header", "CHAT", 13, UiKit.InkDim, new Vector2(0f, 1f), new Vector2(24f, -16f),
                        new Vector2(200f, 22f), TextAnchor.MiddleLeft, FontStyle.Bold);

            // Scroll area (RectMask2D clips; same approach as the augment box).
            var view = UiKit.Rect(panel, "Lines", new Vector2(0f, 1f), new Vector2(20f, -40f), new Vector2(WideW - 40f, ChatH - 108f));
            var viewImage = view.gameObject.AddComponent<Image>();
            viewImage.color = Color.clear;   // invisible, but catches the scroll wheel
            view.gameObject.AddComponent<RectMask2D>();
            _chatScroll = view.gameObject.AddComponent<ScrollRect>();

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            _chatContent = (RectTransform)content.transform;
            _chatContent.SetParent(view, false);
            _chatContent.anchorMin = new Vector2(0f, 1f);
            _chatContent.anchorMax = new Vector2(1f, 1f);
            _chatContent.pivot = new Vector2(0.5f, 1f);
            _chatContent.offsetMin = _chatContent.offsetMax = Vector2.zero;
            var column = content.GetComponent<VerticalLayoutGroup>();
            column.spacing = 5f;
            column.padding = new RectOffset(4, 4, 2, 2);
            column.childControlWidth = true;
            column.childControlHeight = true;
            column.childForceExpandWidth = true;
            column.childForceExpandHeight = false;
            content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _chatScroll.content = _chatContent;
            _chatScroll.viewport = view;
            _chatScroll.horizontal = false;
            _chatScroll.movementType = ScrollRect.MovementType.Clamped;
            _chatScroll.scrollSensitivity = 30f;

            _chatInput = UiKit.Input(panel, "Say", "Say something...", new Vector2(0f, 0f), new Vector2(20f, 18f),
                                     new Vector2(WideW - 40f - 130f, 42f), 17);
            _chatInput.characterLimit = RoomState.MaxChatLength;
            _chatInput.onEndEdit.AddListener(_ => { if (UiKit.EnterPressed()) SendChat(); });
            UiKit.Button(panel, "Send", "Send", UiKit.Primary, new Vector2(1f, 0f), new Vector2(-20f, 18f),
                         new Vector2(120f, 42f), SendChat, 18, 10f);
        }

        void SendChat()
        {
            string text = _chatInput.text;
            _chatInput.text = "";
            if (!string.IsNullOrWhiteSpace(text)) _controller.OnRoomChatSend(text);
            _chatInput.ActivateInputField();   // keep typing
        }

        // ------------------------------------------------------------------
        // Renaming (your own seat)
        // ------------------------------------------------------------------

        void BeginRename()
        {
            var seat = _seats[0];   // yours is always the left one
            _renaming = true;
            seat.Name.gameObject.SetActive(false);
            seat.Rename.gameObject.SetActive(false);
            seat.NameEdit.transform.parent.gameObject.SetActive(true);
            seat.NameEdit.text = _room?.Seats[_mySeat].Name ?? _controller.PlayerName;
            seat.NameEdit.ActivateInputField();
            seat.NameEdit.Select();
        }

        void EndRename(InputField field, string text)
        {
            if (!_renaming) return;
            _renaming = false;
            field.transform.parent.gameObject.SetActive(false);
            if (!field.wasCanceled) _controller.SetPlayerName(text);   // Esc = keep the old name
            if (_room != null) Redraw(_room, _mySeat, _controller.CanStartHosted);
        }

        // ------------------------------------------------------------------
        // Show / redraw
        // ------------------------------------------------------------------

        public void Show() => _root.SetActive(true);

        public void Hide()
        {
            _root.SetActive(false);
            _chatKey = null;   // rebuild the chat lines next time
            _renaming = false;
            foreach (var seat in _seats) seat?.NameEdit.transform.parent.gameObject.SetActive(false);
        }

        /// <summary>Renders the room from <paramref name="mySeat"/>'s side (0 = host, 1 = guest).</summary>
        public void Redraw(RoomState room, int mySeat, bool canStart)
        {
            if (room == null) return;
            _room = room;
            _mySeat = mySeat;
            _isHost = mySeat == 0;
            var host = room.Host;
            var guest = room.Guest;

            UiKit.SetFitted(_subtitle, _isHost ? "You're hosting — invite a friend below." : $"Hosted by {host.Name}", 1000f);

            RedrawSeat(_seats[0], room, mySeat, mySeat);
            RedrawSeat(_seats[1], room, 1 - mySeat, mySeat);

            _invitePanel.SetActive(_isHost);
            _infoPanel.SetActive(!_isHost);
            if (!_isHost)
                _infoText.text = $"You're in {UiKit.Plain(Short(host.Name))}'s room.\n" +
                                 "Pick your hero on the left, then press Ready. The host starts the match.";

            RedrawChat(room, mySeat);

            string guestName = Short(guest.Name);
            string hostName = Short(host.Name);
            if (_isHost)
            {
                UiKit.SetButton(_primary, canStart, canStart ? UiKit.Go : UiKit.Quiet, "Start Match");
                UiKit.SetButton(_secondary, true, UiKit.Quiet, "Close Room");
                _hint.text = !guest.Taken ? "Waiting for a player to join..."
                           : !guest.Connected ? $"{guestName} lost connection..."
                           : !guest.InRoom ? $"Waiting for {guestName} to come back to the room..."
                           : !guest.Ready ? $"Waiting for {guestName} to press Ready..."
                           : $"{guestName} is ready — start when you are!";
                _hint.color = canStart ? UiKit.Good : UiKit.InkDim;
            }
            else
            {
                bool ready = guest.Ready;
                UiKit.SetButton(_primary, true, ready ? UiKit.Quiet : UiKit.Go, ready ? "Not Ready" : "Ready");
                UiKit.SetButton(_secondary, true, UiKit.Quiet, "Leave Room");
                _hint.text = !host.InRoom ? $"Waiting for {hostName} to come back to the room..."
                           : ready ? $"Waiting for {hostName} to start the match..."
                           : "Press Ready once you've picked your hero.";
                _hint.color = ready ? UiKit.Good : UiKit.InkDim;
            }
        }

        /// <summary>Names in sentences: at most ~16 characters, so a line can't grow out of its slot.</summary>
        static string Short(string name)
        {
            name = name ?? "";
            return name.Length <= 16 ? name : name.Substring(0, 15).TrimEnd() + "…";
        }

        void RedrawSeat(SeatRefs s, RoomState room, int seat, int mySeat)
        {
            var data = room.Seats[seat];
            bool mine = seat == mySeat;
            var color = mine ? UiKit.You : UiKit.Them;
            s.Accent.color = color;

            bool filled = data.Taken;
            s.Filled.SetActive(filled);
            s.Empty.SetActive(!filled);
            if (!filled) return;

            s.Avatar.color = data.Connected ? color : UiKit.Quiet;
            s.Initial.text = UiKit.Initial(data.Name);

            bool editing = mine && _renaming;
            s.Name.gameObject.SetActive(!editing);
            s.Rename.gameObject.SetActive(mine && !editing);
            if (!editing) UiKit.SetFitted(s.Name, data.Name, NameWidthFull);

            s.Role.text = (seat == 0 ? "HOST" : "GUEST") + (mine ? "  ·  YOU" : "");
            s.Role.color = mine ? UiKit.You : UiKit.InkDim;

            // Only your own hero is yours to change — and not once you're Ready.
            bool canPick = !room.MatchRunning && !(seat == 1 && data.Ready);
            s.Hero.Show(data.HeroId, data.Look?.HeroSkinId, mayChange: mine, interactable: canPick);

            // The chip: the guest's readiness (the host has no Ready of its own).
            bool chip = seat == 1;
            s.ChipImage.gameObject.SetActive(chip);
            if (chip)
            {
                s.ChipImage.color = data.Ready ? UiKit.Go : UiKit.Quiet;
                s.ChipLabel.text = data.Ready ? "READY" : "NOT READY";
            }

            string status;
            Color tone;
            if (!data.Connected) { status = "Lost connection — can rejoin"; tone = UiKit.Warn; }
            else if (!data.InRoom) { status = room.MatchRunning ? "Playing" : "On the results screen"; tone = UiKit.InkDim; }
            else { status = "In the room"; tone = UiKit.Good; }
            s.Status.text = status;
            s.Status.color = tone == UiKit.Good ? UiKit.Ink : tone;
            s.StatusDot.color = tone;
        }

        void RedrawChat(RoomState room, int mySeat)
        {
            var last = room.Chat.Count > 0 ? room.Chat[room.Chat.Count - 1] : null;
            string key = $"{room.Chat.Count}|{last?.Seat}|{last?.Name}|{last?.Text}|{mySeat}";
            if (key == _chatKey) return;
            _chatKey = key;

            UiKit.Clear(_chatContent);

            if (room.Chat.Count == 0)
                AddChatLine($"<i><color=#{UiKit.Hex(UiKit.InkDim)}>Say hi — messages here are seen by both players.</color></i>");
            foreach (var line in room.Chat)
            {
                string text = UiKit.Plain(UiKit.BreakLongWords(line.Text));
                if (line.Seat < 0)
                {
                    AddChatLine($"<i><color=#{UiKit.Hex(UiKit.InkDim)}>{text}</color></i>");
                    continue;
                }
                var color = line.Seat == mySeat ? UiKit.You : UiKit.Them;
                AddChatLine($"<b><color=#{UiKit.Hex(color)}>{UiKit.Plain(Short(line.Name))}</color></b>   {text}");
            }

            // Newest at the bottom, in view.
            Canvas.ForceUpdateCanvases();
            _chatScroll.verticalNormalizedPosition = 0f;
        }

        void AddChatLine(string richText)
        {
            var label = UiKit.FlowLabel(_chatContent, "Line", richText, 16, UiKit.Ink);
            label.supportRichText = true;
        }

        /// <summary>The host's invite panel: code, LAN address, internet status.</summary>
        public void SetInvite(Invite invite)
        {
            _inviteCode = invite.Code;
            bool copied = Time.unscaledTime < _copiedUntil;
            _codeText.text = invite.Code ?? (invite.Stage == InternetStage.Working ? "one moment..." : "—");
            _codeText.color = invite.Code != null ? UiKit.Ink : UiKit.InkDim;
            UiKit.SetButton(_copyButton, invite.Code != null, null, copied ? "Copied!" : "Copy");
            _retryButton.gameObject.SetActive(invite.Stage == InternetStage.Failed);
            _lanText.text = string.IsNullOrEmpty(invite.LanAddress) ? "" : $"LAN ADDRESS   {invite.LanAddress}";
            _internetText.text = invite.Status ?? "";
            _internetDot.color = invite.Stage == InternetStage.Open ? UiKit.Good
                             : invite.Stage == InternetStage.Failed ? UiKit.Warn
                             : UiKit.InkDim;
        }

        /// <summary>The Copy button says "Copied!" for a moment.</summary>
        public void FlashCopied()
        {
            _copiedUntil = Time.unscaledTime + 1.5f;
            UiKit.LabelOf(_copyButton).text = "Copied!";
        }

        /// <summary>Per frame: puts the Copy label back after its flash.</summary>
        public void Tick()
        {
            if (_copiedUntil > 0f && Time.unscaledTime >= _copiedUntil)
            {
                _copiedUntil = -1f;
                if (_copyButton != null) UiKit.LabelOf(_copyButton).text = "Copy";
            }
        }
    }
}
