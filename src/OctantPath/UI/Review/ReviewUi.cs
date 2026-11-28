using System;
using System.Collections.Generic;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace OctantPath.UI.Review
{
    // 振り返りの画面の部品。BSML の部品を並べるのではなく、四角と文字と絵を置いた位置に直接置く（行の背景の升や線のグラフを重ねるため）。
    // 位置は親の左上から下向きに測る UI の単位
    internal static class ReviewUi
    {
        public static readonly Color Fg = Hex(0xE8E9EC);
        public static readonly Color Muted = Hex(0x9A9EA8);
        public static readonly Color Faint = Hex(0x6B707A);
        // カードは景色に溶けないよう暗い地にする（見た目で合わせた値）
        public static readonly Color Card = new Color(0.07f, 0.08f, 0.1f, 0.75f);
        public static readonly Color Row = new Color(1f, 1f, 1f, 0.07f);
        public static readonly Color Cover = new Color(1f, 1f, 1f, 0.16f);
        public static readonly Color HoverFill = new Color(1f, 1f, 1f, 0.06f);
        public static readonly Color HoverLine = new Color(1f, 1f, 1f, 0.45f);

        public const string MutedHex = "#9A9EA8";
        public const string FaintHex = "#6B707A";

        private static Color Hex(int rgb) => new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);

        public static RectTransform Rect(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.localScale = Vector3.one;
            return rect;
        }

        // 親の左上から (x, y) に幅 w・高さ h で置く
        public static RectTransform Place(RectTransform rect, float x, float y, float w, float h)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(w, h);
            return rect;
        }

        // 文字を (x, y, w, h) の枠の縦の真ん中に置く。枠が 1 行より低くても消えないよう、高さは文字の大きさの 2 倍までは広げる
        public static RectTransform PlaceText(TextMeshProUGUI label, float x, float y, float w, float h)
        {
            var height = Math.Max(h, label.fontSize * 2f);
            return Place(label.rectTransform, x, y - (height - h) / 2f, w, height);
        }

        // 親いっぱいに広げる（内側に inset だけ空ける）
        public static RectTransform Fill(RectTransform rect, float inset = 0f)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(inset, inset);
            rect.offsetMax = new Vector2(-inset, -inset);
            return rect;
        }

        public static ImageView Plate(RectTransform parent, string name, Color color, float radius = 0f)
        {
            var rect = Rect(parent, name);
            var image = rect.gameObject.AddComponent<ImageView>();
            image.material = BeatSaberMarkupLanguage.Utilities.ImageResources.NoGlowMat;
            image.sprite = BeatSaberMarkupLanguage.Utilities.ImageResources.WhitePixel;
            image.color = color;
            image.raycastTarget = false;
            if (radius > 0f)
            {
                PanelLook.ShapeCorners(image, radius, true, true, true, true);
            }
            return image;
        }

        public static ImageView Picture(RectTransform parent, string name, Sprite sprite, Color color)
        {
            var image = Plate(parent, name, color);
            image.sprite = sprite;
            image.type = Image.Type.Simple;
            image.preserveAspect = false;
            return image;
        }

        public static TextMeshProUGUI Label(RectTransform parent, string text, float size, Color color, TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft)
        {
            var label = BeatSaberMarkupLanguage.BeatSaberUI.CreateText(parent, text, Vector2.zero, Vector2.zero);
            label.fontSize = size;
            label.color = color;
            label.alignment = alignment;
            label.richText = true;
            label.enableWordWrapping = false;
            // 枠の高さが 1 行に足りないと Ellipsis は何も出さないので、高さは PlaceText で行の高さ以上にする
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            return label;
        }

        public static string Small(string text, float percent, string color) =>
            $"<size={percent.ToString("0", System.Globalization.CultureInfo.InvariantCulture)}%><color={color}>{text}</color></size>";

        // 押せる範囲。枠いっぱいの透明な板が押下を受け、指している間だけ薄い地と枠を出す
        public static Clickable Click(RectTransform rect, Action click, float radius = 1.5f, bool outline = true)
        {
            var hit = rect.gameObject.GetComponent<Graphic>();
            if (hit == null)
            {
                var image = rect.gameObject.AddComponent<ImageView>();
                image.material = BeatSaberMarkupLanguage.Utilities.ImageResources.NoGlowMat;
                image.sprite = BeatSaberMarkupLanguage.Utilities.ImageResources.WhitePixel;
                image.color = Color.clear;
                hit = image;
            }
            hit.raycastTarget = true;
            var hover = Plate(rect, "Hover", HoverFill, radius);
            Fill((RectTransform)hover.transform);
            ImageView line = null;
            if (outline)
            {
                line = Plate(rect, "HoverLine", HoverLine);
                Fill((RectTransform)line.transform);
                PanelLook.ShapeOutline(line, radius, 0.25f);
            }
            var clickable = rect.gameObject.AddComponent<Clickable>();
            clickable.Setup(click, hover.gameObject, line != null ? line.gameObject : null);
            return clickable;
        }

        // 1 ピクセルずつの絵（点で拡大する）。pixels は下の行から
        public static Sprite PixelSprite(int width, int height, Color32[] pixels, bool smooth = false)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                filterMode = smooth ? FilterMode.Bilinear : FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return Sprite.Create(texture, new Rect(0, 0, width, height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
        }

        // 週ごとの濃淡（1 行）。遊んだ日の数（0〜7）を濃さにする
        public static Sprite WeekHeat(int[] weeks, float alpha)
        {
            var pixels = new Color32[weeks.Length];
            for (var i = 0; i < weeks.Length; i++)
            {
                pixels[i] = White(alpha * Mathf.Clamp01(weeks[i] / 4f));
            }
            return PixelSprite(weeks.Length, 1, pixels);
        }

        // 日ごとの升（縦 7 = 曜日、上が月曜）。gap は升のあいだの透明なピクセル（升は 3 ピクセル）
        public static Sprite DayHeat(bool[,] cells, float on, float off, bool gap)
        {
            var weeks = cells.GetLength(0);
            var cell = gap ? 4 : 1;
            var width = weeks * cell;
            var height = 7 * cell;
            var pixels = new Color32[width * height];
            for (var w = 0; w < weeks; w++)
            {
                for (var d = 0; d < 7; d++)
                {
                    var color = White(cells[w, d] ? on : off);
                    for (var py = 0; py < cell; py++)
                    {
                        for (var px = 0; px < cell; px++)
                        {
                            var edge = gap && (px == cell - 1 || py == 0);
                            // テクスチャの y は下から上へ。月曜を上の行にする
                            var y = (6 - d) * cell + py;
                            pixels[y * width + w * cell + px] = edge ? new Color32(0, 0, 0, 0) : color;
                        }
                    }
                }
            }
            return PixelSprite(width, height, pixels);
        }

        public static Color32 White(float alpha) => new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(alpha) * 255f));

        // 折れ線と面のグラフの絵。values は 0〜1 の高さ（null はその列に何も描かない）
        public static Sprite StepGraph(IReadOnlyList<float?> values, int height, float fillAlpha, float lineAlpha, bool dashed)
        {
            var width = values.Count;
            var pixels = new Color32[width * height];
            int? previous = null;
            for (var x = 0; x < width; x++)
            {
                if (values[x] == null)
                {
                    previous = null;
                    continue;
                }
                var top = Mathf.Clamp(Mathf.RoundToInt(values[x].Value * (height - 1)), 0, height - 1);
                for (var y = 0; y < top; y++)
                {
                    pixels[y * width + x] = White(fillAlpha);
                }
                var from = previous ?? top;
                var lo = Math.Min(from, top);
                var hi = Math.Max(from, top);
                if (!dashed || (x / 3) % 2 == 0)
                {
                    for (var y = lo; y <= hi; y++)
                    {
                        pixels[y * width + x] = White(lineAlpha);
                    }
                }
                previous = top;
            }
            return PixelSprite(width, height, pixels, true);
        }

        // 点のグラフの絵。点は (0〜1, 0〜1) と濃さ
        public static Sprite Dots(IEnumerable<(float X, float Y, float Alpha)> dots, int width, int height, int radius)
        {
            var pixels = new Color32[width * height];
            foreach (var (fx, fy, alpha) in dots)
            {
                var cx = Mathf.RoundToInt(radius + fx * (width - 1 - 2 * radius));
                var cy = Mathf.RoundToInt(radius + fy * (height - 1 - 2 * radius));
                for (var y = cy - radius; y <= cy + radius; y++)
                {
                    for (var x = cx - radius; x <= cx + radius; x++)
                    {
                        if (x < 0 || y < 0 || x >= width || y >= height || (x - cx) * (x - cx) + (y - cy) * (y - cy) > radius * radius)
                        {
                            continue;
                        }
                        var index = y * width + x;
                        if (pixels[index].a < alpha * 255f)
                        {
                            pixels[index] = White(alpha);
                        }
                    }
                }
            }
            return PixelSprite(width, height, pixels, true);
        }

        // 四角い絵を丸く切り抜いた絵。読めない絵（読み出せないテクスチャ）は null
        public static Sprite Round(Sprite sprite)
        {
            try
            {
                var source = sprite.texture;
                var rect = sprite.textureRect;
                var size = Mathf.Min((int)rect.width, (int)rect.height);
                var read = source.GetPixels32();
                var pixels = new Color32[size * size];
                var r = size / 2f;
                for (var y = 0; y < size; y++)
                {
                    for (var x = 0; x < size; x++)
                    {
                        var c = read[((int)rect.y + y) * source.width + (int)rect.x + x];
                        var dx = x + 0.5f - r;
                        var dy = y + 0.5f - r;
                        var alpha = Mathf.Clamp01(r - Mathf.Sqrt(dx * dx + dy * dy) + 0.5f);
                        c.a = (byte)Mathf.RoundToInt(c.a * alpha);
                        pixels[y * size + x] = c;
                    }
                }
                return PixelSprite(size, size, pixels, true);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static void Clear(Transform parent)
        {
            for (var i = parent.childCount - 1; i >= 0; i--)
            {
                UnityEngine.Object.Destroy(parent.GetChild(i).gameObject);
            }
        }
    }

    internal sealed class Clickable : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
    {
        private Action _click;
        private GameObject _hover;
        private GameObject _line;
        private float _lastClick = -10f;
        private bool _interactable = true;

        public void Setup(Action click, GameObject hover, GameObject line)
        {
            _click = click;
            _hover = hover;
            _line = line;
            Show(false);
        }

        public bool Interactable
        {
            get => _interactable;
            set
            {
                _interactable = value;
                if (!value)
                {
                    Show(false);
                }
            }
        }

        private void Show(bool on)
        {
            if (_hover != null)
            {
                _hover.SetActive(on);
            }
            if (_line != null)
            {
                _line.SetActive(on);
            }
        }

        public void OnPointerEnter(PointerEventData eventData) => Show(_interactable);
        public void OnPointerExit(PointerEventData eventData) => Show(false);
        private void OnDisable() => Show(false);

        public void OnPointerClick(PointerEventData eventData)
        {
            // 続けて届いた押下は無視する
            if (!_interactable || Time.unscaledTime - _lastClick < 0.3f)
            {
                return;
            }
            _lastClick = Time.unscaledTime;
            _click?.Invoke();
        }
    }

    // 指し棒が乗っているか（子の上にあるときも乗っているとみなす）
    // 押して動かすもの（スクロールのつまみ）。位置はこの枠の上端から下向きの距離で渡す。
    // 指し棒が枠の外へ出ても、同じ画面の上にある間は追う（その画面の面に当たった点を使う）
    internal sealed class Draggable : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IInitializePotentialDragHandler, IDragHandler, IPointerEnterHandler, IPointerExitHandler
    {
        public Action<float> Pressed;
        public Action<float> Dragged;
        public Action<bool> Highlight;
        private bool _inside;
        private bool _held;

        public void OnPointerDown(PointerEventData eventData)
        {
            var y = Local(eventData);
            if (y == null)
            {
                return;
            }
            _held = true;
            Highlight?.Invoke(true);
            Pressed?.Invoke(y.Value);
        }

        public void OnInitializePotentialDrag(PointerEventData eventData) => eventData.useDragThreshold = false;

        public void OnDrag(PointerEventData eventData)
        {
            var y = _held ? Local(eventData) : null;
            if (y != null)
            {
                Dragged?.Invoke(y.Value);
            }
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            _held = false;
            Highlight?.Invoke(_inside);
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            _inside = true;
            Highlight?.Invoke(true);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _inside = false;
            Highlight?.Invoke(_held);
        }

        private void OnDisable()
        {
            _inside = false;
            _held = false;
        }

        private float? Local(PointerEventData eventData)
        {
            var hit = eventData.pointerCurrentRaycast;
            if (hit.gameObject == null)
            {
                return null;
            }
            var rect = (RectTransform)transform;
            var local = rect.InverseTransformPoint(hit.worldPosition);
            return rect.rect.yMax - local.y;
        }
    }

    internal sealed class PointerInside : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public bool Inside { get; private set; }
        public void OnPointerEnter(PointerEventData eventData) => Inside = true;
        public void OnPointerExit(PointerEventData eventData) => Inside = false;
        private void OnDisable() => Inside = false;
    }
}
