using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CombolandsCoop.Game
{
    // Tells someone who joined a co-op run that their own runs won't save until they restart.
    // Covers the screen, so a click on it can't also press something behind it.
    sealed class RestartWarning
    {
        const string Title = "Restart before playing solo";
        const string Always = "Your own runs won't save until you restart the game.";
        const string Coop = "\n\nIf you're staying for more co-op, you don't need to restart.";

        // The places it was already closed in, since it was last needed.
        readonly HashSet<string> _closed = new HashSet<string>();
        GameObject _panel;
        string _place;

        public bool IsShown { get { return _panel; } }

        // Pass null when there is nothing to warn about. It opens once for each place.
        public void Show(string place)
        {
            if (place == null) _closed.Clear();
            if (place == null || _closed.Contains(place)) { Remove(); return; }
            if (_panel && _place == place) return;
            Remove();
            // Any of the game's own text, for its font.
            var sample = Object.FindObjectsByType<TextMeshProUGUI>(FindObjectsSortMode.None).FirstOrDefault(t => t.font);
            if (!sample) return;
            _place = place;
            Build(sample, Always + Coop);
        }

        public void Close()
        {
            _closed.Add(_place);
            Remove();
        }

        void Remove()
        {
            if (_panel) Object.Destroy(_panel);
            _panel = null;
        }

        void Build(TextMeshProUGUI sample, string text)
        {
            _panel = new GameObject("CoopRestartWarning", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            Object.DontDestroyOnLoad(_panel);
            var canvas = _panel.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 30000;
            var scaler = _panel.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;

            var shade = Box(_panel.transform, new Color(0f, 0f, 0f, 0.65f), Vector2.zero, Vector2.zero);
            shade.anchorMin = Vector2.zero;
            shade.anchorMax = Vector2.one;
            var frame = Box(_panel.transform, new Color32(92, 54, 38, 255), Vector2.zero, new Vector2(1000, 500));
            var paper = Box(frame, new Color32(236, 220, 184, 255), Vector2.zero, new Vector2(976, 476));
            var ink = new Color32(62, 40, 32, 255);
            Text(paper, sample, Title, 52, ink, new Vector2(0, 165), new Vector2(920, 80));
            Text(paper, sample, text, 34, ink, new Vector2(0, 25), new Vector2(880, 210));
            Button(paper, sample, "Close the game", new Color32(74, 140, 56, 255), -215, Application.Quit);
            Button(paper, sample, "OK", new Color32(125, 84, 60, 255), 215, Close);
        }

        static RectTransform Box(Transform parent, Color color, Vector2 at, Vector2 size)
        {
            var image = new GameObject("Box", typeof(RectTransform)).AddComponent<Image>();
            image.color = color;
            var rect = image.rectTransform;
            rect.SetParent(parent, false);
            rect.anchoredPosition = at;
            rect.sizeDelta = size;
            return rect;
        }

        static void Text(Transform parent, TextMeshProUGUI sample, string text, float size, Color color, Vector2 at, Vector2 area)
        {
            var label = new GameObject("Text", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
            label.rectTransform.SetParent(parent, false);
            label.rectTransform.anchoredPosition = at;
            label.rectTransform.sizeDelta = area;
            // Not the sample's material, which may have an outline or fade of its own.
            label.font = sample.font;
            label.fontSize = size;
            label.color = color;
            label.alignment = TextAlignmentOptions.Center;
            label.raycastTarget = false;
            label.text = text;
        }

        static void Button(Transform parent, TextMeshProUGUI sample, string text, Color color, float x, UnityEngine.Events.UnityAction press)
        {
            var box = Box(parent, color, new Vector2(x, -165), new Vector2(390, 86));
            box.gameObject.AddComponent<Button>().onClick.AddListener(press);
            Text(box, sample, text, 36, Color.white, Vector2.zero, box.sizeDelta);
        }

#if SELFTEST
        public GameObject Panel { get { return _panel; } }
#endif
    }
}
