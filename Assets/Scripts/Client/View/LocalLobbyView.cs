using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// Before a local match: both players' heroes side by side, Player 1 on the
    /// left and Player 2 on the right, then Start Match. Both seats are always on
    /// screen because one screen plays both, and a hero nobody meant to pick is
    /// otherwise only noticed once the cards look wrong.
    ///
    /// Pure view: the picks live in GameController (SetSelectedHero), and the
    /// skins come from what's equipped on the Heroes screen.
    /// </summary>
    public class LocalLobbyView
    {
        // Layout (easily changeable)
        const float SeatW = 480f, SeatH = 580f;
        const float SeatX = 330f;      // each seat's centre, out from the middle
        const float SeatTop = 404f;    // the seats' top edge, up from screen centre
        const float HeroTop = 72f;     // where the portrait starts, down from the seat's top
        const float SeatInset = 40f;
        const float StartY = -330f;

        GameController _controller;
        GameObject _root;
        readonly HeroSeatView[] _seats = new HeroSeatView[2];
        Text _devLabel;

        public void Build(GameController controller)
        {
            _controller = controller;
            _root = UiKit.NewCanvas("LocalLobbyCanvas", 60);   // same layer as the other menus
            var screen = _root.transform;
            var centre = new Vector2(0.5f, 0.5f);

            UiKit.MenuBackground(screen);
            UiKit.ScreenTitle(screen, "LOCAL MATCH", "Pick a hero each, then take turns on this screen.");
            UiKit.BackButton(screen, () => _controller.OnPlayClicked());

            BuildSeat(0, -SeatX, UiKit.You);
            BuildSeat(1, SeatX, UiKit.Them);
            UiKit.Label(screen, "Versus", "VS", 64, UiKit.Ink, centre, new Vector2(0f, SeatTop - SeatH * 0.5f),
                        new Vector2(2f * SeatX - SeatW, 90f), TextAnchor.MiddleCenter, FontStyle.Bold);

            UiKit.Button(screen, "Start", "Start Match", UiKit.Go, centre, new Vector2(0f, StartY),
                         new Vector2(380f, 84f), () => _controller.OnStartLocalMatchClicked(), 30, 16f);

            // Dev builds only: what the match starts on (cycles on click).
            // In the match, F1 opens the full dev tools panel.
            if (_controller.DevToolsAvailable)
            {
                var dev = UiKit.Button(screen, "DevStart", "", new Color(0.50f, 0.37f, 0.12f), new Vector2(0.5f, 0f),
                                       new Vector2(0f, 28f), new Vector2(520f, 36f), () =>
                                       {
                                           _controller.CycleDevStart();
                                           RefreshDevStart();
                                       }, 15);
                _devLabel = UiKit.LabelOf(dev);
            }
            _root.SetActive(false);
        }

        void BuildSeat(int player, float x, Color color)
        {
            var card = UiKit.Rect(_root.transform, $"Player{player + 1}", new Vector2(0.5f, 0.5f), new Vector2(x, SeatTop),
                                  new Vector2(SeatW, SeatH), new Vector2(0.5f, 1f));
            UiKit.Rounded(card, UiKit.Panel, 18f);
            var accent = UiKit.Rect(card, "Accent", new Vector2(0.5f, 1f), new Vector2(0f, -1f), new Vector2(SeatW - 36f, 4f));
            UiKit.Rounded(accent, color, 2f);
            UiKit.Label(card, "Header", $"PLAYER {player + 1}", 22, color, new Vector2(0.5f, 1f), new Vector2(0f, -18f),
                        new Vector2(SeatW - 2f * SeatInset, 36f), TextAnchor.MiddleCenter, FontStyle.Bold);

            _seats[player] = new HeroSeatView(card, -HeroTop, SeatW - 2f * SeatInset, heroId =>
            {
                _controller.SetSelectedHero(player, heroId);
                Refresh();
            });
        }

        public void Show()
        {
            _root.SetActive(true);
            Refresh();
        }

        public void Hide() => _root.SetActive(false);

        void Refresh()
        {
            for (int p = 0; p < _seats.Length; p++)
            {
                string heroId = _controller.GetSelectedHero(p);
                _seats[p].Show(heroId, _controller.Loadout.SkinOf(heroId), mayChange: true);
            }
            RefreshDevStart();
        }

        void RefreshDevStart()
        {
            if (_devLabel != null)
                UiKit.SetFitted(_devLabel, $"Dev start: {_controller.DevStartLabel}    (F1 in a match = dev tools)", 500f);
        }
    }
}
