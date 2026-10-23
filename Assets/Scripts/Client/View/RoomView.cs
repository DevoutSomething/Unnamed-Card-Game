using System.Linq;
using Game.Core.Heroes;
using Game.Net;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The online room — where two players meet before (and between) matches:
    ///
    ///     GAME ROOM · hosted by Sam
    ///     [ (S) Sam        Rename ]  [ (A) Alex                ]
    ///     [     HOST · YOU        ]  [     GUEST               ]
    ///     [ ‹    Berserker     ›  ]  [       Blood Mage        ]
    ///     [  Drafts Warrior+Beast ]  [  Drafts Healer + Mage   ]
    ///     [ ● In the room         ]  [ ● In the room    READY  ]
    ///     INVITE A FRIEND — on your network / invite code [Copy] / router status
    ///     CHAT ...
    ///     [ Close Room ]          Alex is ready!         [ START MATCH ]
    ///
    /// Your own seat is blue and the other coral (the same "you / them" colours
    /// as the board); only your own seat has the hero arrows and Rename. The
    /// guest picks a hero and presses Ready; the host's Start waits for that.
    /// After a match both come back here for a rematch.
    ///
    /// No text can overlap: names are shortened with "…" to their slot
    /// (UiKit.SetFitted), status lines are short, the router line shrinks to fit,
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
            public string Code;            // null = no public address known (yet)
            public string LanAddress;      // "192.168.1.5:7777"
            public string RouterText;
            public PortMapper.Stage RouterStage;
            public bool CanLookUp;         // offer "Find my public address"
            public bool LookupRunning;
        }

        // Layout (easily changeable)
        const float SeatW = 440f, SeatH = 250f;
        const float WideW = 920f;
        const float NameX = 94f;                       // where the name starts, right of the avatar
        const float RenameW = 96f;
        const float NameWidthFull = SeatW - NameX - 24f;
        const float NameWidthMine = NameWidthFull - RenameW - 10f;

        class SeatRefs
        {
            public RectTransform Card;
            public Image Accent, Avatar, StatusDot;
            public GameObject Filled, Empty;
            public Text Initial, Name, Role, Hero, Classes, Status;
            public Image ChipImage;
            public Text ChipLabel;
            public Button Prev, Next, Rename;
            public InputField NameEdit;
        }

        GameController _controller;
        GameObject _root;
        Text _subtitle;
        readonly SeatRefs[] _seats = new SeatRefs[2];
        bool _renaming;

        GameObject _invitePanel;
        Text _codeText, _lanText, _routerText;
        Image _routerDot;
        Button _copyButton, _lookupButton;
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

            var bg = UiKit.Fill(_root.transform, "Background");
            var bgImage = bg.gameObject.AddComponent<Image>();
            bgImage.sprite = UiSprites.Load("fx/board_bg");
            bgImage.color = bgImage.sprite != null ? new Color(0.62f, 0.64f, 0.70f) : new Color(0.06f, 0.07f, 0.09f);
            bgImage.raycastTarget = true;   // the room is a whole screen: nothing behind it takes clicks

            UiKit.Label(_root.transform, "Title", "GAME ROOM", 40, UiKit.Ink, new Vector2(0.5f, 1f),
                        new Vector2(0f, -40f), new Vector2(1000f, 56f), TextAnchor.MiddleCenter, FontStyle.Bold);
            _subtitle = UiKit.Label(_root.transform, "Subtitle", "", 17, UiKit.InkDim, new Vector2(0.5f, 1f),
                                    new Vector2(0f, -96f), new Vector2(1000f, 26f), TextAnchor.MiddleCenter);

            _seats[0] = BuildSeat(new Vector2(-(SeatW * 0.5f + 20f), 260f));
            _seats[1] = BuildSeat(new Vector2(SeatW * 0.5f + 20f, 260f));

            BuildInvitePanel();
            BuildInfoPanel();
            BuildChat();

            _hint = UiKit.Label(_root.transform, "Hint", "", 17, UiKit.InkDim, new Vector2(0.5f, 0.5f),
                                new Vector2(0f, -404f), new Vector2(WideW, 28f), TextAnchor.MiddleCenter);
            _secondary = UiKit.Button(_root.transform, "Leave", "Leave Room", UiKit.Quiet, new Vector2(0.5f, 0.5f),
                                      new Vector2(-WideW * 0.5f + 130f, -466f), new Vector2(260f, 58f),
                                      () => _controller.OnRoomLeaveClicked());
            _primary = UiKit.Button(_root.transform, "Primary", "Start Match", UiKit.Go, new Vector2(0.5f, 0.5f),
                                    new Vector2(WideW * 0.5f - 170f, -466f), new Vector2(340f, 64f),
                                    () => _controller.OnRoomPrimaryClicked(), 24);

            _root.SetActive(false);
        }

        SeatRefs BuildSeat(Vector2 center)
        {
            var s = new SeatRefs();
            s.Card = UiKit.Rect(_root.transform, "Seat", new Vector2(0.5f, 0.5f), center, new Vector2(SeatW, SeatH));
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

            s.Rename = UiKit.Button(filled, "Rename", "Rename", UiKit.Quiet, new Vector2(1f, 1f), new Vector2(-24f, -27f),
                                    new Vector2(RenameW, 30f), BeginRename, 14, 10f);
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

            s.Prev = UiKit.Button(filled, "PrevHero", "‹", UiKit.Quiet, new Vector2(0f, 1f), new Vector2(24f, -110f),
                                  new Vector2(44f, 44f), () => _controller.OnRoomHeroCycle(-1), 30, 10f);
            s.Next = UiKit.Button(filled, "NextHero", "›", UiKit.Quiet, new Vector2(1f, 1f), new Vector2(-24f, -110f),
                                  new Vector2(44f, 44f), () => _controller.OnRoomHeroCycle(1), 30, 10f);
            s.Hero = UiKit.Label(filled, "Hero", "", 24, UiKit.Ink, new Vector2(0.5f, 1f), new Vector2(0f, -110f),
                                 new Vector2(SeatW - 150f, 44f), TextAnchor.MiddleCenter, FontStyle.Bold);
            s.Classes = UiKit.Label(filled, "Classes", "", 15, UiKit.InkDim, new Vector2(0.5f, 1f), new Vector2(0f, -156f),
                                    new Vector2(SeatW - 48f, 22f), TextAnchor.MiddleCenter);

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
            var panel = UiKit.Rect(_root.transform, "Invite", new Vector2(0.5f, 0.5f), new Vector2(0f, 10f), new Vector2(WideW, 160f));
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
            _lookupButton = UiKit.Button(panel, "Lookup", "Find my public address", UiKit.Quiet, new Vector2(0f, 1f),
                                         new Vector2(566f, -78f), new Vector2(240f, 36f),
                                         () => _controller.OnFindPublicAddressClicked(), 15, 10f);

            var dot = UiKit.Rect(panel, "RouterDot", new Vector2(0f, 1f), new Vector2(29f, -137f), new Vector2(9f, 9f),
                                 new Vector2(0.5f, 0.5f));
            _routerDot = UiKit.Rounded(dot, UiKit.Warn, 4.5f);
            _routerText = UiKit.Label(panel, "Router", "", 14, UiKit.InkDim, new Vector2(0f, 1f), new Vector2(42f, -124f),
                                      new Vector2(WideW - 66f, 26f), TextAnchor.MiddleLeft);
            // One line normally; a longer message shrinks to fit rather than spill out of the panel.
            _routerText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _routerText.verticalOverflow = VerticalWrapMode.Truncate;
            _routerText.resizeTextForBestFit = true;
            _routerText.resizeTextMinSize = 11;
            _routerText.resizeTextMaxSize = 14;
        }

        void BuildInfoPanel()
        {
            var panel = UiKit.Rect(_root.transform, "Info", new Vector2(0.5f, 0.5f), new Vector2(0f, 10f), new Vector2(WideW, 160f));
            UiKit.Rounded(panel, UiKit.Panel, 18f);
            _infoPanel = panel.gameObject;
            _infoText = UiKit.Label(panel, "Text", "", 19, UiKit.Ink, new Vector2(0.5f, 0.5f), Vector2.zero,
                                    new Vector2(WideW - 60f, 120f), TextAnchor.MiddleCenter);
            _infoText.horizontalOverflow = HorizontalWrapMode.Wrap;
        }

        void BuildChat()
        {
            var panel = UiKit.Rect(_root.transform, "Chat", new Vector2(0.5f, 0.5f), new Vector2(0f, -230f), new Vector2(WideW, 280f));
            UiKit.Rounded(panel, UiKit.Panel, 18f);
            UiKit.Label(panel, "Header", "CHAT", 13, UiKit.InkDim, new Vector2(0f, 1f), new Vector2(24f, -16f),
                        new Vector2(200f, 22f), TextAnchor.MiddleLeft, FontStyle.Bold);

            // Scroll area (RectMask2D clips; same approach as the augment box).
            var view = UiKit.Rect(panel, "Lines", new Vector2(0f, 1f), new Vector2(20f, -40f), new Vector2(WideW - 40f, 172f));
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
            var seat = _seats[_mySeat];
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

            for (int seat = 0; seat < 2; seat++)
                RedrawSeat(_seats[seat], room, seat, mySeat);

            _invitePanel.SetActive(_isHost);
            _infoPanel.SetActive(!_isHost);
            if (!_isHost)
                _infoText.text = $"You're in {UiKit.Plain(Short(host.Name))}'s room.\n" +
                                 "Pick your hero with the arrows, then press Ready — the host starts the match.";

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
            if (!editing) UiKit.SetFitted(s.Name, data.Name, mine ? NameWidthMine : NameWidthFull);

            s.Role.text = (seat == 0 ? "HOST" : "GUEST") + (mine ? "  ·  YOU" : "");
            s.Role.color = mine ? UiKit.You : UiKit.InkDim;

            string heroName = data.HeroId;
            string classes = "";
            if (!string.IsNullOrEmpty(data.HeroId) && HeroRuntime.Database.TryGet(data.HeroId, out var hero))
            {
                heroName = hero.DisplayName;
                var types = hero.Archetypes.Where(a => a != Game.Cards.Archetype.Colorless).Distinct();
                classes = $"Drafts {string.Join(" + ", types)}";
            }
            UiKit.SetFitted(s.Hero, string.IsNullOrEmpty(heroName) ? "No hero" : heroName, SeatW - 150f);
            UiKit.SetFitted(s.Classes, classes, SeatW - 48f);

            // Only your own hero is yours to change — and not once you're Ready.
            bool canPick = mine && !room.MatchRunning && !(seat == 1 && data.Ready) && HeroRuntime.Database.All.Count > 1;
            s.Prev.gameObject.SetActive(canPick);
            s.Next.gameObject.SetActive(canPick);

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

            for (int i = _chatContent.childCount - 1; i >= 0; i--)
            {
                var child = _chatContent.GetChild(i).gameObject;
                child.SetActive(false);
                Object.Destroy(child);
            }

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

        /// <summary>The host's invite panel: code, LAN address, router status.</summary>
        public void SetInvite(Invite invite)
        {
            _inviteCode = invite.Code;
            bool copied = Time.unscaledTime < _copiedUntil;
            _codeText.text = invite.Code ?? (invite.LookupRunning ? "looking..." : "—");
            _codeText.color = invite.Code != null ? UiKit.Ink : UiKit.InkDim;
            UiKit.SetButton(_copyButton, invite.Code != null, null, copied ? "Copied!" : "Copy");
            _lookupButton.gameObject.SetActive(invite.CanLookUp || invite.LookupRunning);
            UiKit.SetButton(_lookupButton, invite.CanLookUp && !invite.LookupRunning, null,
                            invite.LookupRunning ? "Looking it up..." : "Find my public address");
            _lanText.text = string.IsNullOrEmpty(invite.LanAddress) ? "" : $"LAN ADDRESS   {invite.LanAddress}";
            _routerText.text = invite.RouterText ?? "";
            _routerDot.color = invite.RouterStage == PortMapper.Stage.Open ? UiKit.Good
                             : invite.RouterStage == PortMapper.Stage.Failed ? UiKit.Warn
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
