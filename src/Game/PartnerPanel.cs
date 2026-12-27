using System.Linq;
using System.Reflection;
using Entities;
using Library;
using TMPro;
using UI;
using UnityEngine;
using UnityEngine.UI;

namespace CombolandsCoop.Game
{
    // A see-through copy of the other player's choices, drawn with the game's own cards.
    // It is for looking at only: clicks pass straight through.
    sealed class PartnerPanel
    {
        const float Opacity = 0.55f;
        const float Size = 0.6f;
        // In the game's own interface units: the screen is 480 by 270.
        const float Left = 84f;
        const float Bottom = 4f;
        const float CardSpacing = 34f;
        const float CardHeight = 32f;

        // Buttons of the game that share this corner. "Skip to end" only appears once the target is reached.
        static FieldInfo[] _buttons;
        static readonly Vector3[] Corners = new Vector3[4];

        public static void Install()
        {
            _buttons = new[]
            {
                GameHooks.Field(typeof(ScorePanel), "_completeMilestoneEarlyParent"), GameHooks.Field(typeof(ScorePanel), "_completeMilestoneEarlyButton"),
                GameHooks.Field(typeof(BuildingChoiceBar), "_skipPanel"), GameHooks.Field(typeof(BuildingChoiceBar), "_skipRemainderButton")
            };
        }

        GameObject _panel;
        Hand _shown;

        // Pass null to hide it.
        public void Show(Hand hand)
        {
            if (hand != null && (hand.Buildings.Length == 0 || !MonoSingleton<BuildingChoiceBar>.HasInstance)) hand = null;
            // The panel goes away with the scene, so check that it still exists too.
            if (hand == null ? !_panel : _panel && hand.SameAs(_shown)) { if (_panel) StayClear(); return; }
            if (_panel) Object.Destroy(_panel);
            _panel = null;
            _shown = hand;
            if (hand == null) return;

            var bar = (RectTransform)MonoSingleton<BuildingChoiceBar>.Instance.transform;
            _panel = new GameObject("CoopPartnerChoices", typeof(RectTransform), typeof(CanvasGroup));
            var rect = (RectTransform)_panel.transform;
            rect.SetParent(bar.parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            rect.anchoredPosition = new Vector2(Left, Bottom);
            // More than three cards shrink, so they stay clear of this player's own.
            rect.localScale = Vector3.one * Size * Mathf.Min(1f, 3.3f / hand.Buildings.Length);
            rect.sizeDelta = new Vector2(hand.Buildings.Length * CardSpacing, CardHeight);
            // Behind the game's own panels, so it never covers them.
            rect.SetAsFirstSibling();
            var group = _panel.GetComponent<CanvasGroup>();
            group.alpha = Opacity;
            group.blocksRaycasts = group.interactable = false;
            for (int i = 0; i < hand.Buildings.Length; i++)
            {
                var card = GameHooks.CreateCard(rect, hand.Buildings[i], hand.Extras[i]);
                var place = (RectTransform)card.transform;
                place.anchorMin = place.anchorMax = Vector2.zero;
                place.pivot = Vector2.zero;
                place.anchoredPosition = new Vector2(i * CardSpacing, 0f);
            }

            // Borrow the card's font so the label matches the game.
            var sample = _panel.GetComponentInChildren<TextMeshProUGUI>(true);
            var label = new GameObject("Label", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
            var labelRect = label.rectTransform;
            labelRect.SetParent(rect, false);
            labelRect.anchorMin = labelRect.anchorMax = labelRect.pivot = Vector2.zero;
            labelRect.anchoredPosition = new Vector2(0f, CardHeight + 2f);
            labelRect.sizeDelta = new Vector2(3 * CardSpacing, 12f);
            label.font = sample.font;
            label.fontSharedMaterial = sample.fontSharedMaterial;
            label.fontSize = 10f;
            label.alignment = TextAlignmentOptions.BottomLeft;
            label.text = "Your friend has:";
            StayClear();
        }

        Rect Box(float bottom)
        {
            var rect = (RectTransform)_panel.transform;
            return new Rect(new Vector2(Left, bottom), new Vector2(Mathf.Max(rect.sizeDelta.x, 3 * CardSpacing), CardHeight + 14f) * rect.localScale.x);
        }

        // Sits above any of the game's buttons that would cover it.
        void StayClear()
        {
            if (!MonoSingleton<ScorePanel>.HasInstance || !MonoSingleton<BuildingChoiceBar>.HasInstance) return;
            var rect = (RectTransform)_panel.transform;
            float bottom = Bottom;
            foreach (var part in Parts().Concat(Parts()))
            {
                var box = BoxOf(part, (RectTransform)rect.parent);
                if (box.Overlaps(Box(bottom))) bottom = box.yMax + 2f;
            }
            rect.anchoredPosition = new Vector2(Left, bottom);
        }

        static RectTransform[] Parts()
        {
            return _buttons.SelectMany(field =>
            {
                var owner = field.DeclaringType == typeof(ScorePanel) ? (object)MonoSingleton<ScorePanel>.Instance : MonoSingleton<BuildingChoiceBar>.Instance;
                var part = field.GetValue(owner);
                return (part as GameObject ?? ((Component)part).gameObject).GetComponentsInChildren<Graphic>();
            }).Where(g => g.isActiveAndEnabled).Select(g => g.rectTransform).ToArray();
        }

        // Measured from the bottom left of the screen, like this panel.
        static Rect BoxOf(RectTransform part, RectTransform screen)
        {
            part.GetWorldCorners(Corners);
            Vector2 a = screen.InverseTransformPoint(Corners[0]), b = screen.InverseTransformPoint(Corners[2]);
            return new Rect(a - screen.rect.min, b - a);
        }

#if SELFTEST
        // Where everything in this corner is, and whether anything covers the panel.
        public string Corner
        {
            get
            {
                if (!_panel) return "no panel";
                var rect = (RectTransform)_panel.transform;
                var mine = Box(rect.anchoredPosition.y);
                var parts = Parts().Select(p => new { p.name, Box = BoxOf(p, (RectTransform)rect.parent) }).ToArray();
                return (parts.Any(p => p.Box.Overlaps(mine)) ? "COVERED " : "clear ") + mine + " | " + string.Join(" ", parts.Select(p => p.name + p.Box));
            }
        }
#endif
    }
}