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
        const float PickHeight = 92f;

        Canvas _canvas;
        RectTransform _safe;
        RectTransform _card;
        RectTransform _pick;
        Image _fill;
        Image _tail;
        Image _tailFill;
        Text _title;
        Text _detail;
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
        float _height;
        float _pop = 1f;
        bool _dirty = true;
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
            _tail.rectTransform.anchorMin = _tail.rectTransform.anchorMax = new Vector2(.5f, 0f);
            _tail.rectTransform.sizeDelta = new Vector2(27f, 27f);
            _tail.rectTransform.localRotation = Quaternion.Euler(0, 0, 45f);
            _tailFill = Box(_tail.rectTransform, "Tail fill", Cream, false);
            Stretch(_tailFill.rectTransform, 4f);
            _fill = Panel(_card, Cream);
            _title = Label(_card, "Title", 38, FontStyle.Bold, Navy);
            _detail = Label(_card, "Detail", 29, FontStyle.Normal, Navy);

            _pick = RectChild(_safe, "Connector choices");
            _pick.anchorMin = _pick.anchorMax = new Vector2(.5f, 0f);
            _pick.pivot = new Vector2(.5f, 0f);
            (_elevator, _elevatorBadge, _elevatorFill) = PickButton("Elevator", 0f, .5f, () => choose(IndoorRoutePlan.Elevator));
            (_stairs, _stairsBadge, _stairsFill) = PickButton("Stairs", .5f, 1f, () => choose(IndoorRoutePlan.Stairs));
            _pick.gameObject.SetActive(false);
        }

        public void Bind(PetOutput output)
        {
            var title = output.BubbleTitle ?? string.Empty;
            var detail = output.BubbleLine ?? string.Empty;
            if (_title.text != title || _detail.text != detail || _quip != output.IsQuip)
            {
                _title.text = title;
                _detail.text = detail;
                _quip = output.IsQuip;
                _fill.color = _tailFill.color = _quip ? new Color32(255, 237, 195, 255) : Cream;
                _dirty = true;
                _pop = 0f;
            }

            _pick.gameObject.SetActive(output.ShowPick);
            if (output.ShowPick)
            {
                UpdatePick(_elevator, _elevatorBadge, _elevatorFill, output.PickElevatorLabel, output.Closer == IndoorRoutePlan.Elevator);
                UpdatePick(_stairs, _stairsBadge, _stairsFill, output.PickStairsLabel, output.Closer == IndoorRoutePlan.Stairs);
            }
        }

        public void Place(Vector2 screenHead, bool docked, float bottomClearance, float dt)
        {
            var safe = Screen.safeArea;
            if (safe.width <= 0f || safe.height <= 0f) return;
            if (safe != _screenSafe)
            {
                _screenSafe = safe;
                _safe.anchorMin = new Vector2(safe.xMin / Screen.width, safe.yMin / Screen.height);
                _safe.anchorMax = new Vector2(safe.xMax / Screen.width, safe.yMax / Screen.height);
                _safe.offsetMin = _safe.offsetMax = Vector2.zero;
            }
            var scale = PixelsPerUnit;
            var available = safe.size / scale;
            var width = Mathf.Clamp(available.x - 36f, 1f, 548f);
            if (_dirty || !Mathf.Approximately(width, _width)) FitText(width);

            var head = (screenHead - safe.min) / scale;
            var pickVisible = _pick.gameObject.activeSelf;
            var pickBottom = Mathf.Min(bottomClearance, Mathf.Max(16f, available.y - PickHeight - _height - 48f));
            _pick.sizeDelta = new Vector2(width, PickHeight);
            _pick.anchoredPosition = new Vector2(0f, pickBottom);

            var minY = pickVisible ? pickBottom + PickHeight + 22f : bottomClearance;
            var maxY = Mathf.Max(0f, available.y - _height - 20f);
            var y = docked ? Mathf.Max(minY, head.y + 12f) : Mathf.Max(minY, head.y + 18f);
            var minX = width * .5f + 12f;
            var x = Mathf.Clamp(docked ? available.x * .5f : head.x, minX, Mathf.Max(minX, available.x - minX));
            _card.anchoredPosition = new Vector2(x, Mathf.Min(y, maxY));
            _tail.gameObject.SetActive(!docked);
            _tail.rectTransform.anchoredPosition = new Vector2(Mathf.Clamp(head.x - x, -width * .35f, width * .35f), 1f);
            _pop = Mathf.Clamp01(_pop + dt / .28f);
            _card.localScale = Vector3.one * Mathf.Lerp(.83f, 1f, Mathf.Sin(_pop * Mathf.PI * .5f));
        }

        void FitText(float width)
        {
            _dirty = false;
            _width = width;
            const float padding = 26f;
            var textWidth = Mathf.Max(1f, width - padding * 2f);
            var titleHeight = Height(_title, textWidth);
            var lineHeight = Height(_detail, textWidth);
            var gap = lineHeight > 0f ? 6f : 0f;
            SetLine(_title, padding, titleHeight);
            SetLine(_detail, padding + titleHeight + gap, lineHeight);
            _height = padding * 2f + titleHeight + gap + lineHeight;
            _card.sizeDelta = new Vector2(width, _height);
        }

        static float Height(Text text, float width)
        {
            if (string.IsNullOrEmpty(text.text)) return 0f;
            var settings = text.GetGenerationSettings(new Vector2(width, 0f));
            return Mathf.Ceil(text.cachedTextGeneratorForLayout.GetPreferredHeight(text.text, settings) / text.pixelsPerUnit);
        }

        static void SetLine(Text text, float top, float height)
        {
            var rect = text.rectTransform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(26f, -top - height);
            rect.offsetMax = new Vector2(-26f, -top);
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
