// M5: what the round puts on the overlay. A view only: MonsterGameController tells it what to show.
//   HUD line   "Monsters left: 2 / 3   0:42" while a round runs. ShowRound may be called every
//              frame; the Text is written only when the count or the whole second changes, so there
//              is no per-frame string or canvas rebuild.
//   Win panel  "City saved!", the time, the best time of the session and a "Play again" button
//              (its onClick is wired to MonsterGameController.PlayAgain by the scene builder).
//              `winBlocker` is a full-screen raycast target shown with the panel. TouchGestureInput
//              drops every touch that starts on UI, so while it is up no tap or pinch reaches the
//              game. It sits BEHIND the map buttons in the canvas order: Reset, Area and Zoom stay
//              usable, and Reset takes the panel away.
// Phase 2 note: like the rest of the overlay this is screen-space UI; on glasses it moves to a
// world-space or head-locked canvas and PlayAgain() is called by whatever selects the button.
using UnityEngine;
using UnityEngine.UI;

namespace ArMap.Game
{
    public sealed class RoundHudView : MonoBehaviour
    {
        [SerializeField] GameObject hudPanel;
        [SerializeField] Text hudText;
        [SerializeField] GameObject winPanel;
        [SerializeField] GameObject winBlocker;
        [SerializeField] Text winTitle;
        [SerializeField] Text winBody;

        int _shownLeft = -1, _shownTotal = -1, _shownSeconds = -1;

        public bool IsHudVisible => hudPanel != null && hudPanel.activeSelf;
        public bool IsWinVisible => winPanel != null && winPanel.activeSelf;
        public string HudText => hudText != null ? hudText.text : null;
        public string WinBodyText => winBody != null ? winBody.text : null;

        /// <summary>Wires the view from code (scene builder, tests).</summary>
        public void Configure(GameObject hud, Text hudLabel, GameObject win, GameObject blocker, Text title, Text body)
        {
            hudPanel = hud;
            hudText = hudLabel;
            winPanel = win;
            winBlocker = blocker;
            winTitle = title;
            winBody = body;
        }

        /// <summary>Shows the HUD line. Cheap to call every frame.</summary>
        public void ShowRound(int left, int total, int wholeSeconds)
        {
            if (hudPanel != null && !hudPanel.activeSelf) hudPanel.SetActive(true);
            if (left == _shownLeft && total == _shownTotal && wholeSeconds == _shownSeconds) return;
            _shownLeft = left;
            _shownTotal = total;
            _shownSeconds = wholeSeconds;
            if (hudText != null) hudText.text = MonsterRound.HudText(left, total, wholeSeconds);
        }

        public void HideRound()
        {
            if (hudPanel != null && hudPanel.activeSelf) hudPanel.SetActive(false);
            _shownLeft = _shownTotal = _shownSeconds = -1;
        }

        public void ShowWin(float seconds, float bestSeconds, bool isNewBest)
        {
            if (winTitle != null) winTitle.text = MonsterRound.WinTitle;
            if (winBody != null) winBody.text = MonsterRound.WinBody(seconds, bestSeconds, isNewBest);
            if (winBlocker != null) winBlocker.SetActive(true);
            if (winPanel != null) winPanel.SetActive(true);
        }

        public void HideWin()
        {
            if (winPanel != null && winPanel.activeSelf) winPanel.SetActive(false);
            if (winBlocker != null && winBlocker.activeSelf) winBlocker.SetActive(false);
        }

        /// <summary>Reset: nothing of the round stays on the overlay.</summary>
        public void HideAll()
        {
            HideRound();
            HideWin();
        }
    }
}
