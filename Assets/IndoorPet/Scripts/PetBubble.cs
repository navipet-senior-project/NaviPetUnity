using System;
using IndoorAr;
using UnityEngine;
using UnityEngine.UI;

namespace IndoorPet
{
    public sealed class PetBubble : MonoBehaviour
    {
        static readonly Color Ink = new Color32(38, 38, 38, 255);
        static readonly Color Navy = new Color32(0, 43, 91, 255);
        static readonly Color Cream = new Color32(255, 246, 227, 255);
        static readonly Color Badge = new Color32(154, 90, 0, 255);
        static readonly Color Amber = new Color32(245, 166, 35, 255);
        static readonly Color AmberInk = new Color32(42, 26, 0, 255);
        const float PickHeight = 92f;
        const float Padding = 26f;
        const float TitleHeight = 52f;
        const float LineHeight = 40f;
        const float Gap = 6f;
        const float Height = Padding * 2f + TitleHeight + Gap + LineHeight;
        // Fits "999 ft" / "0.6 mi" at the chip font, so the distance never wraps or shifts the title.
        const float DistanceWidth = 150f;

        Canvas _canvas;
        RectTransform _safe;
        RectTransform _card;
        RectTransform _pick;
        Image _fill;
        Image _tail;
        Image _tailFill;
        Text _title;
        Text _detail;
        Text _distance;
        Image _chip;
        Text _elevator;
        Text _stairs;
        Text _elevatorBadge;
        Text _stairsBadge;
        Image _elevatorFill;
        Image _stairsFill;
        Font _font;
        Texture2D _texture;
        Sprite _rounded;
        Rect _screenSafe;
        float _width;
        float _pop = 1f;
        string _instruction;
        bool _quip;

        public float PixelsPerUnit => _canvas.scaleFactor;

        public void Build(Action<string> choose)
        {
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _rounded = RoundedSprite();
            var overlay = RectChild(transform, "Pet overlay");
            _canvas = overlay.gameObject.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 20;
            var scaler = overlay.gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080, 1920);
            scaler.matchWidthOrHeight = .5f;
            overlay.gameObject.AddComponent<GraphicRaycaster>();
            _safe = RectChild(overlay, "Safe area");

            _card = RectChild(_safe, "Speech bubble");
            _card.anchorMin = _card.anchorMax = Vector2.zero;
            _card.pivot = new Vector2(.5f, 0f);
            _tail = Box(_card, "Bubble tail", Ink, false);
            _tail.rectTransform.anchorMin = _tail.rectTransform.anchorMax = new Vector2(.5f, 1f);
            _tail.rectTransform.sizeDelta = new Vector2(27f, 27f);
            _tail.rectTransform.localRotation = Quaternion.Euler(0, 0, 45f);
            _tailFill = Box(_tail.rectTransform, "Tail fill", Cream, false);
            Stretch(_tailFill.rectTransform, 4f);
            _fill = Panel(_card, Cream);
            _title = OneLine(Label(_card, "Title", 38, FontStyle.Bold, Navy), 24);
            _detail = OneLine(Label(_card, "Detail", 29, FontStyle.Normal, Navy), 18);
            _chip = Box(_card, "Distance chip", Amber, true);
            var chip = _chip.rectTransform;
            chip.anchorMin = chip.anchorMax = chip.pivot = Vector2.one;
            chip.anchoredPosition = new Vector2(-Padding, -Padding);
            chip.sizeDelta = new Vector2(DistanceWidth, TitleHeight);
            _distance = Label(chip, "Distance", 30, FontStyle.Bold, AmberInk);
            _distance.alignment = TextAnchor.MiddleCenter;
            _distance.horizontalOverflow = HorizontalWrapMode.Overflow;
            Stretch(_distance.rectTransform, 10f);

            _pick = RectChild(_safe, "Connector choices");
            _pick.anchorMin = _pick.anchorMax = new Vector2(.5f, 0f);
            _pick.pivot = new Vector2(.5f, 0f);
            (_elevator, _elevatorBadge, _elevatorFill) = PickButton("Elevator", 0f, .5f, () => choose(IndoorRoutePlan.Elevator));
            (_stairs, _stairsBadge, _stairsFill) = PickButton("Stairs", .5f, 1f, () => choose(IndoorRoutePlan.Stairs));
            _pick.gameObject.SetActive(false);
        }

        public void Bind(PetOutput output, string distance = null)
        {
            var title = output.BubbleTitle ?? string.Empty;
            _title.text = title;
            _detail.text = output.BubbleLine ?? string.Empty;
            _distance.text = distance ?? string.Empty;
            _chip.gameObject.SetActive(!string.IsNullOrEmpty(distance));
            if (_quip != output.IsQuip)
            {
                _quip = output.IsQuip;
                _fill.color = _tailFill.color = _quip ? new Color32(255, 237, 195, 255) : Cream;
            }
            // Only a new instruction pops; quips, distance ticks and detail swaps update in place.
            if (!output.IsQuip && _instruction != title)
            {
                _instruction = title;
                _pop = 0f;
            }

            _pick.gameObject.SetActive(output.ShowPick);
            if (output.ShowPick)
            {
                UpdatePick(_elevator, _elevatorBadge, _elevatorFill, output.PickElevatorLabel, output.Closer == IndoorRoutePlan.Elevator);
                UpdatePick(_stairs, _stairsBadge, _stairsFill, output.PickStairsLabel, output.Closer == IndoorRoutePlan.Stairs);
            }
        }

        public void Place(Vector2? screenHead, float bottomClearance, float dt) =>
            Place(Screen.safeArea, new Vector2(Screen.width, Screen.height), screenHead, bottomClearance, dt);

        // The editor capture renders into a texture that is not the editor's screen size.
        public void Place(Rect safe, Vector2 screen, Vector2? screenHead, float bottomClearance, float dt)
        {
            if (safe.width <= 0f || safe.height <= 0f) return;
            if (safe != _screenSafe)
            {
                _screenSafe = safe;
                _safe.anchorMin = new Vector2(safe.xMin / screen.x, safe.yMin / screen.y);
                _safe.anchorMax = new Vector2(safe.xMax / screen.x, safe.yMax / screen.y);
                _safe.offsetMin = _safe.offsetMax = Vector2.zero;
            }
            var scale = PixelsPerUnit;
            var available = safe.size / scale;
            var width = Mathf.Clamp(available.x - 36f, 1f, 548f);
            if (!Mathf.Approximately(width, _width)) Layout(width);

            var pickVisible = _pick.gameObject.activeSelf;
            var pickBottom = Mathf.Min(bottomClearance, Mathf.Max(16f, available.y - PickHeight - Height - 48f));
            _pick.sizeDelta = new Vector2(width, PickHeight);
            _pick.anchoredPosition = new Vector2(0f, pickBottom);

            // A fixed spot above the bottom HUD: the box never chases the shark.
            var y = pickVisible ? pickBottom + PickHeight + 22f : bottomClearance;
            var x = available.x * .5f;
            _card.anchoredPosition = new Vector2(x, Mathf.Min(y, Mathf.Max(0f, available.y - Height - 20f)));
            _tail.gameObject.SetActive(screenHead.HasValue);
            if (screenHead is { } head)
                _tail.rectTransform.anchoredPosition = new Vector2(
                    Mathf.Clamp((head.x - safe.xMin) / scale - x, -width * .35f, width * .35f), -1f);
            _pop = Mathf.Clamp01(_pop + dt / .28f);
            _card.localScale = Vector3.one * Mathf.Lerp(.83f, 1f, Mathf.Sin(_pop * Mathf.PI * .5f));
        }

        void Layout(float width)
        {
            _width = width;
            SetLine(_title, Padding, TitleHeight, Padding + DistanceWidth + 12f);
            SetLine(_detail, Padding + TitleHeight + Gap, LineHeight);
            _card.sizeDelta = new Vector2(width, Height);
        }

        // Shrinks to fit one line instead of wrapping, so the box keeps its height.
        static Text OneLine(Text text, int minSize)
        {
            text.alignment = TextAnchor.MiddleLeft;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = minSize;
            text.resizeTextMaxSize = text.fontSize;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            return text;
        }

        static void SetLine(Text text, float top, float height, float right = Padding)
        {
            var rect = text.rectTransform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(Padding, -top - height);
            rect.offsetMax = new Vector2(-right, -top);
        }

        (Text Label, Text Badge, Image Fill) PickButton(string name, float from, float to, Action action)
        {
            var button = RectChild(_pick, name);
            button.anchorMin = new Vector2(from, 0f);
            button.anchorMax = new Vector2(to, 1f);
            button.offsetMin = new Vector2(from == 0f ? 0f : 8f, 0f);
            button.offsetMax = new Vector2(to == 1f ? 0f : -8f, 0f);
            var fill = Panel(button, Color.white, true);
            var component = button.gameObject.AddComponent<Button>();
            component.targetGraphic = fill;
            component.onClick.AddListener(() => action());

            var label = Label(button, name + " label", 29, FontStyle.Bold, Navy);
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 18;
            label.resizeTextMaxSize = 29;
            label.alignment = TextAnchor.MiddleLeft;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            SetLine(label, 9f, 46f);
            var badge = Label(button, name + " badge", 24, FontStyle.Bold, Badge);
            SetLine(badge, 55f, 29f);
            return (label, badge, fill);
        }

        static void UpdatePick(Text label, Text badge, Image fill, string copy, bool closer)
        {
            label.text = copy;
            badge.text = closer ? "closer" : string.Empty;
            fill.color = closer ? Cream : Color.white;
            SetLine(label, closer ? 9f : 23f, 46f);
        }

        Image Panel(RectTransform parent, Color color, bool raycast = false)
        {
            var outline = Box(parent, "Ink outline", Ink, true);
            Stretch(outline.rectTransform, 0f);
            var fill = Box(parent, "Fill", color, true);
            Stretch(fill.rectTransform, 4f);
            fill.raycastTarget = raycast;
            return fill;
        }

        Image Box(Transform parent, string name, Color color, bool rounded)
        {
            var image = RectChild(parent, name).gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            if (rounded)
            {
                image.sprite = _rounded;
                image.type = Image.Type.Sliced;
            }
            return image;
        }

        Text Label(Transform parent, string name, int size, FontStyle style, Color color)
        {
            var text = RectChild(parent, name).gameObject.AddComponent<Text>();
            text.font = _font;
            text.fontSize = size;
            text.fontStyle = style;
            text.color = color;
            text.supportRichText = false;
            text.raycastTarget = false;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            return text;
        }

        Sprite RoundedSprite()
        {
            const int size = 96;
            const int radius = 34;
            _texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var dx = Mathf.Max(0, radius - x, x - (size - 1 - radius));
                var dy = Mathf.Max(0, radius - y, y - (size - 1 - radius));
                _texture.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp01(radius + .5f - Mathf.Sqrt(dx * dx + dy * dy))));
            }
            _texture.Apply();
            return Sprite.Create(_texture, new Rect(0, 0, size, size), new Vector2(.5f, .5f), 100f, 0,
                SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius));
        }

        static RectTransform RectChild(Transform parent, string name)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        static void Stretch(RectTransform rect, float inset)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.one * inset;
            rect.offsetMax = -Vector2.one * inset;
        }

        void OnDestroy()
        {
            if (Application.isPlaying)
            {
                Destroy(_rounded);
                Destroy(_texture);
            }
            else
            {
                DestroyImmediate(_rounded);
                DestroyImmediate(_texture);
            }
        }
    }
}
