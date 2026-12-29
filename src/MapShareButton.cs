using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Pin = Minimap.PinData;

namespace ValheimQoL
{
    internal static partial class MapPins
    {
        private static Button shareButton;
        private static TMP_Text shareLabel;
        private static readonly HashSet<Pin> personal = new HashSet<Pin>();
        private static readonly HashSet<Pin> confirmed = new HashSet<Pin>();
        private static readonly HashSet<Pin> uploading = new HashSet<Pin>();
        private static float confirmUntil;
        private static int shownCount = -1;
        private static bool shownConfirm;

        private static void ResetShareButton()
        {
            if (shareButton) UnityEngine.Object.Destroy(shareButton.gameObject);
            shareButton = null;
            shareLabel = null;
            personal.Clear();
            confirmed.Clear();
            uploading.Clear();
            shared.Clear();
            shownCount = -1;
            confirmUntil = 0;
        }

        private static bool Eligible(Pin pin)
        {
            return pin != null && pin.m_save && !Imported(pin) && !Private(pin);
        }

        private static void CollectPersonal(Minimap map)
        {
            personal.Clear();
            uploading.Clear();
            foreach (var entry in Entries.Values)
                if (entry.Local != null && entry.Local.m_save) uploading.Add(entry.Local);
            foreach (var pin in (List<Pin>)Pins.GetValue(map))
                if (Eligible(pin) && !uploading.Contains(pin)) personal.Add(pin);
            personal.ExceptWith(Drafts);
        }

        private static void UpdateShareButton(Minimap map)
        {
            if (!MapSync.CanImport || !map.m_largeRoot || !map.m_largeRoot.activeInHierarchy || Editing.GetValue(map) != null)
            {
                HideButton();
                return;
            }
            CollectPersonal(map);
            if (personal.Count == 0) { HideButton(); return; }
            ShowButton(map);
        }

        private static void ShowButton(Minimap map)
        {
            if (!shareButton) CreateButton(map);
            bool confirm = Time.unscaledTime < confirmUntil && confirmed.SetEquals(personal);
            if (!confirm) confirmed.Clear();
            if (shownCount == personal.Count && shownConfirm == confirm) return;
            shownCount = personal.Count;
            shownConfirm = confirm;
            shareLabel.text = confirm ? "Confirm sharing " + shownCount + "?" :
                "Share personal pins (" + shownCount + ")";
            shareButton.gameObject.SetActive(true);
        }

        private static void HideButton()
        {
            if (shownCount < 0) return;
            if (shareButton) shareButton.gameObject.SetActive(false);
            confirmed.Clear();
            shownCount = -1;
            confirmUntil = 0;
        }

        private static void ShareClicked()
        {
            if (!MapSync.CanImport || !owner || Editing.GetValue(owner) != null) return;
            CollectPersonal(owner);
            if (personal.Count == 0) { HideButton(); return; }
            if (Time.unscaledTime >= confirmUntil || !confirmed.SetEquals(personal))
            {
                confirmed.Clear();
                confirmed.UnionWith(personal);
                confirmUntil = Time.unscaledTime + 8f;
                UpdateShareButton(owner);
                return;
            }

            // Remove a local duplicate only when the matching marker is already
            // acknowledged. Other pins retain their local save flag until echoed.
            IndexShared();
            foreach (Pin pin in personal)
            {
                if (AlreadyShared(pin)) owner.RemovePin(pin);
                else Entries.Add(Guid.NewGuid().ToString("N"), new Entry { Local = pin, Bulk = true });
            }
            shared.Clear();
            Diagnostics.Event(DiagEvent.PinImport, personal.Count);
            Plugin.Log.LogInfo("Personal pins selected for sharing: " + personal.Count);
            HideButton();
        }

        // Index stable markers once per confirmation. Equality uses exactly
        // the same fields as Matches, including altitude and check state.
        private struct PinKey : IEquatable<PinKey>
        {
            private readonly string name;
            private readonly Vector3 position;
            private readonly Minimap.PinType type;
            private readonly bool marked;

            internal PinKey(Pin pin)
            {
                name = pin.m_name;
                position = pin.m_pos;
                type = pin.m_type;
                marked = pin.m_checked;
            }

            public bool Equals(PinKey other)
            {
                return type == other.type && marked == other.marked &&
                    position.Equals(other.position) && name == other.name;
            }

            public override bool Equals(object obj) { return obj is PinKey && Equals((PinKey)obj); }

            public override int GetHashCode()
            {
                return position.GetHashCode() ^ (int)type ^ (marked ? 1024 : 0) ^
                    (name == null ? 0 : name.GetHashCode());
            }
        }

        private static readonly HashSet<PinKey> shared = new HashSet<PinKey>();

        private static void IndexShared()
        {
            shared.Clear();
            foreach (var entry in Entries.Values)
                if (entry.Accepted != null && entry.Pending == null && entry.Deferred == null &&
                    Matches(entry.Local, entry.Accepted))
                    shared.Add(new PinKey(entry.Local));
        }

        private static bool AlreadyShared(Pin pin) { return shared.Contains(new PinKey(pin)); }

        private static void CreateButton(Minimap map)
        {
            var root = new GameObject("Share personal pins", typeof(RectTransform), typeof(Image), typeof(Button));
            var rect = (RectTransform)root.transform;
            rect.SetParent(map.m_largeRoot.transform, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, -24f);
            rect.sizeDelta = new Vector2(300f, 48f);
            var image = root.GetComponent<Image>();
            image.color = new Color(0.13f, 0.08f, 0.05f, 0.96f);
            shareButton = root.GetComponent<Button>();
            shareButton.targetGraphic = image;
            shareButton.onClick.AddListener(ShareClicked);
            var label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            shareLabel = label.GetComponent<TextMeshProUGUI>();
            var textRect = shareLabel.rectTransform;
            textRect.SetParent(rect, false);
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = textRect.offsetMax = Vector2.zero;
            if (map.m_biomeNameLarge) shareLabel.font = map.m_biomeNameLarge.font;
            shareLabel.fontSize = 21f;
            shareLabel.alignment = TextAlignmentOptions.Center;
            shareLabel.color = new Color(1f, 0.8f, 0.38f);
            shareLabel.raycastTarget = false;
            shownCount = -1;
        }
    }
}
