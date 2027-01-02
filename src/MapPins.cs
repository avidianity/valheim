using System;
using System.Reflection;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Pin = Minimap.PinData;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static partial class MapPins
    {
        private sealed class Entry
        {
            internal Pin Local;
            internal SharedPin Accepted;
            internal SharedPin Pending;
            internal SharedPin Deferred;
            internal float RetryAt;
            internal long SentAt;
            internal bool Bulk;
        }

        private static readonly Dictionary<string, Entry> Entries = new Dictionary<string, Entry>();
        private static readonly List<Pin> Drafts = new List<Pin>();
        private static readonly List<SharedPin> resumed = new List<SharedPin>();
        private static readonly HashSet<Pin> Present = new HashSet<Pin>();
        private static readonly FieldInfo Editing = AccessTools.Field(typeof(Minimap), "m_namePin");
        private static readonly MethodInfo HideInput = AccessTools.Method(typeof(Minimap), "HidePinTextInput", new[] { typeof(bool) });
        private static readonly HashSet<Pin> provisional = new HashSet<Pin>();
        private static Minimap provisionalMap;
        private static readonly FieldInfo Pins = AccessTools.Field(typeof(Minimap), "m_pins");
        private static readonly FieldInfo Filters = AccessTools.Field(typeof(Minimap), "m_visibleIconTypes");
        private static readonly MethodInfo Closest = AccessTools.Method(typeof(Minimap), "GetClosestPinToCursor");
        private static readonly MethodInfo ShowInput = AccessTools.Method(typeof(Minimap), "ShowPinNameInput");
        private static Minimap owner;
        private static Pin rename;
        private static Pin submitting;
        private static bool protectLabel;
        private static MapRemovals removals;

        // Keep private markers off cartography tables even while waiting for
        // the initial map handshake or if the shared store is unavailable.
        private static bool ProtectPrivatePins
        {
            get
            {
                return Plugin.SharedMap && FeatureHandshake.CompatibleWorld &&
                    Multiplayer(ZNet.instance.IsServer(), ZNet.IsOpenServer());
            }
        }

        private static bool Multiplayer(bool host, bool open) { return !host || open; }

        internal static void BeginSession(Minimap map, long world, long player)
        {
            Reset();
            if (provisionalMap != map) ClearProvisional();
            owner = map;
            removals = new MapRemovals(System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "ValheimQoL"), world, player);
        }

        internal static void Reset()
        {
            if (removals != null) removals.Flush();
            removals = null;
            if (owner) ResetMarkers();
            ResetShareButton();
            Entries.Clear();
            Drafts.Clear();
            resumed.Clear();
            Present.Clear();
            owner = null;
            rename = submitting = null;
            reloading = false;
        }

        internal static void ClearProvisional()
        {
            provisional.Clear();
            provisionalMap = null;
        }

        private static void ResetMarkers()
        {
            var editing = (Pin)Editing.GetValue(owner);
            provisionalMap = owner;
            if (editing != null && Drafts.Contains(editing))
            {
                HideInput.Invoke(owner, new object[] { false });
                owner.RemovePin(editing);
            }
            foreach (var entry in Entries.Values)
            {
                var pin = entry.Local;
                if (pin == null) continue;
                if (!pin.m_save)
                {
                    if (pin == editing) HideInput.Invoke(owner, new object[] { false });
                    owner.RemovePin(pin);
                }
                else if (entry.Accepted == null && entry.Pending != null) provisional.Add(pin);
            }
        }

        // Only proposals sent from this live map can be adopted after a lost echo.
        private static Pin Adopt(SharedPin state)
        {
            if (provisional.Count == 0 || owner != provisionalMap) return null;
            foreach (var pin in provisional)
            {
                if (!pin.m_save || pin.m_name != state.Name || (int)pin.m_type != state.Type) continue;
                if (Vector3.Distance(pin.m_pos, state.Position) > 0.01f) continue;
                if (!((List<Pin>)Pins.GetValue(owner)).Contains(pin)) continue;
                provisional.Remove(pin);
                pin.m_pos = state.Position;
                pin.m_checked = state.Checked;
                return pin;
            }
            return null;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Minimap), "OnMapLeftClick")]
        private static bool Rename(Minimap __instance, Pin ___m_namePin, GUIFramework.GuiInputField ___m_nameInput,
            ref float ___m_leftClickTime)
        {
            if (__instance != owner || !MapSync.Ready || ___m_namePin != null ||
                !(ZInput.GetKey(KeyCode.LeftShift, false) || ZInput.GetKey(KeyCode.RightShift, false))) return true;
            Pin target = (Pin)Closest.Invoke(__instance, null);
            if (target == null || target.m_save) return true;
            foreach (var entry in Entries.Values)
            {
                if (entry.Local != target) continue;
                ___m_leftClickTime = -1f;
                rename = target;
                try
                {
                    ShowInput.Invoke(__instance, new object[] { target.m_pos });
                    ___m_nameInput.text = target.m_name;
                }
                finally { rename = null; }
                return false;
            }
            return true;
        }

        // ShowPinNameInput always creates a pin. Reuse the selected one for
        // Shift-click so Enter and Escape keep the normal input behaviour.
        [HarmonyPrefix, HarmonyPatch(typeof(Minimap), "AddPin")]
        private static bool ReusePin(Minimap __instance, ref Pin __result)
        {
            if (rename == null || __instance != owner) return true;
            __result = rename;
            return false;
        }

        // Vanilla clears the text on Escape, then runs the submit callback.
        // Explicit Enter can still create an intentionally unnamed marker.
        private static bool Confirmed(string text, bool cancelled, bool enter)
        {
            return !cancelled && (enter || !String.IsNullOrEmpty(text));
        }

        private static bool NeedsProtection(string text)
        {
            return text != null && (text.IndexOf('<') >= 0 || text.IndexOf('>') >= 0);
        }

        private static bool CancelPressed(GUIFramework.GuiInputField input)
        {
            return input.wasCanceled || ZInput.GetKey(KeyCode.Escape, false) ||
                ZInput.GetKeyDown(KeyCode.Escape, false) || ZInput.GetButton("JoyButtonB");
        }

        private static bool EnterPressed()
        {
            return ZInput.GetKey(KeyCode.Return, false) || ZInput.GetKey(KeyCode.KeypadEnter, false) ||
                ZInput.GetKeyDown(KeyCode.Return, false) || ZInput.GetKeyDown(KeyCode.KeypadEnter, false) ||
                ZInput.IsGamepadActive();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Minimap), "OnPinTextEntered")]
        private static void Submitting(Pin ___m_namePin, GUIFramework.GuiInputField ___m_nameInput)
        {
            submitting = null;
            if (!ProtectPrivatePins || ___m_namePin == null) return;
            string raw = ___m_nameInput.text;
            if (!Confirmed(raw, CancelPressed(___m_nameInput), EnterPressed())) return;
            submitting = ___m_namePin;
            protectLabel = NeedsProtection(raw);
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Minimap), "OnPinTextEntered")]
        private static void Submitted() { submitting = null; }

        private static string PrivateName(string name)
        {
            return name.TrimStart((char[])null).StartsWith("!", StringComparison.Ordinal) ? name : "!" + name;
        }

        private static bool FinishDraft(Minimap map, Pin pin)
        {
            if (!Drafts.Contains(pin)) return true;
            if (submitting == pin)
            {
                pin.m_save = true;
                return true;
            }
            Drafts.Remove(pin);
            map.RemovePin(pin);
            return false;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Minimap), "HidePinTextInput")]
        private static void RefreshLabel(Minimap __instance, Pin ___m_namePin)
        {
            if (!ProtectPrivatePins || ___m_namePin == null) return;
            if (!FinishDraft(__instance, ___m_namePin)) return;
            // Preserve privacy after vanilla replaces angle brackets with spaces.
            bool protect = submitting == ___m_namePin && protectLabel;
            if (protect) ___m_namePin.m_name = PrivateName(___m_namePin.m_name);
            if (!protect && (__instance != owner || ___m_namePin.m_save)) return;
            UpdateName(___m_namePin);
            if (Private(___m_namePin)) CaptureRemovals(__instance);
        }

        private static void UpdateName(Pin pin)
        {
            // A profile save can run before the next sync tick.
            if (Private(pin)) pin.m_save = true;
            var label = pin.m_NamePinData;
            if (label != null && label.PinNameText) label.PinNameText.text = pin.m_name;
        }

        // Vanilla counts and writes all saved non-death pins to the table.
        // Filter both passes without touching the profile's pin save flags.
        [HarmonyPrefix, HarmonyPatch(typeof(Minimap), "GetSharedMapData")]
        private static void FilterTable(ref List<Pin> ___m_pins, out List<Pin> __state)
        {
            __state = null;
            if (!ProtectPrivatePins) return;
            __state = ___m_pins;
            ___m_pins = ___m_pins.FindAll(AllowTablePin);
        }

        private static bool AllowTablePin(Pin pin)
        {
            return !MapStore.Manual((int)pin.m_type) || !Private(pin);
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Minimap), "GetSharedMapData")]
        private static void RestoreTable(ref List<Pin> ___m_pins, List<Pin> __state)
        {
            if (__state != null) ___m_pins = __state;
        }

        // Only the manual placement UI starts a draft. Never infer ownership
        // from a loaded pin's position, icon, name or cartography table data.
        [HarmonyPostfix, HarmonyPatch(typeof(Minimap), "ShowPinNameInput")]
        private static void Placed(Minimap __instance, Pin ___m_namePin)
        {
            if (!MapSync.Ready || ___m_namePin == null || rename != null) return;
            if (owner != __instance) Reset();
            owner = __instance;
            // Keep unfinished drafts out of profile saves and cartography tables.
            ___m_namePin.m_save = false;
            if (!Drafts.Contains(___m_namePin)) Drafts.Add(___m_namePin);
        }

        // Vanilla filters out unsaved pins, even in the interactive map.
        // Include our markers for visible hit tests only, never for imports.
        [HarmonyPostfix, HarmonyPatch(typeof(Minimap), "GetClosestPin")]
        private static void IncludeShared(Minimap __instance, Vector3 __0, float __1,
            bool __2, ref Pin __result)
        {
            if (!__2 || __instance != owner) return;
            float best = __result == null ? __1 : Utils.DistanceXZ(__0, __result.m_pos);
            foreach (var entry in Entries.Values)
            {
                Pin local = entry.Local;
                if (local == null || local.m_save || !local.m_uiElement ||
                    !local.m_uiElement.gameObject.activeInHierarchy) continue;
                float distance = Utils.DistanceXZ(__0, local.m_pos);
                if (distance >= best) continue;
                best = distance;
                __result = local;
            }
        }

        private static bool Private(Pin pin)
        {
            return !MapStore.ValidContent((int)pin.m_type, pin.m_name, pin.m_pos);
        }

        private static bool Matches(Pin local, SharedPin pin)
        {
            return local != null && local.m_name == pin.Name && local.m_checked == pin.Checked &&
                (int)local.m_type == pin.Type && local.m_pos.Equals(pin.Position);
        }

        internal static void Tick(Minimap map)
        {
            if (!MapSync.Ready) return;
            if (map != owner) { Reset(); owner = map; }
            UpdateShareButton(map);
            if (removals != null)
            {
                if (MapSync.CanImport)
                {
                    ClearProvisional();
                    removals.FinishSnapshot(Entries.Keys);
                }
                removals.Save();
            }
            if (Drafts.Count == 0 && Entries.Count == 0) return;
            sendsLeft = 4;
            cancelled.Clear();
            Pin editing = (Pin)Editing.GetValue(map);
            ResumeEdits(map, editing);
            // Reconciliation can recreate a marker. Snapshot only after it finishes.
            Present.Clear();
            List<Pin> pins = (List<Pin>)Pins.GetValue(map);
            for (int i = 0; i < pins.Count; i++) Present.Add(pins[i]);
            CollectDrafts(editing);
            DispatchChanges(editing, Time.unscaledTime);
            foreach (string id in cancelled) Entries.Remove(id);
        }

        private static void ResumeEdits(Minimap map, Pin editing)
        {
            CollectResumed(editing);
            foreach (var pin in resumed) Apply(map, pin);
        }

        private static void CollectResumed(Pin editing)
        {
            resumed.Clear();
            // A private rename detaches Local before the editor closes.
            foreach (var entry in Entries.Values)
                if (entry.Deferred != null && (entry.Local == null || entry.Local != editing))
                    resumed.Add(entry.Deferred);
        }

        private static void CollectDrafts(Pin editing)
        {
            for (int i = Drafts.Count - 1; i >= 0; --i)
            {
                Pin draft = Drafts[i];
                if (draft == editing) continue;
                Drafts.RemoveAt(i);
                if (!draft.m_save || !Present.Contains(draft) || Private(draft)) continue;
                // Keep the vanilla save flag until the server acknowledges creation.
                Entries.Add(Guid.NewGuid().ToString("N"), new Entry { Local = draft });
            }

        }

        // A large import must never consume the budget for a new removal or
        // private rename. Once acknowledged, imported pins get normal priority.
        private static void DispatchChanges(Pin editing, float now)
        {
            foreach (var pair in Entries)
                if (!pair.Value.Bulk || pair.Value.Accepted != null || pair.Value.Local == null)
                    Push(pair.Key, pair.Value, editing, now);
            foreach (var pair in Entries)
            {
                if (sendsLeft == 0) break;
                if (pair.Value.Bulk && pair.Value.Accepted == null && pair.Value.Local != null)
                    Push(pair.Key, pair.Value, editing, now);
            }
        }

        private static void Push(string id, Entry entry, Pin editing, float now)
        {
            Pin local = entry.Local;
            if (local != null && local == editing) return;
            if (!Retain(id, entry)) return;
            if (sendsLeft > 0) Dispatch(id, entry, entry.Local, now);
        }

        private static bool Retain(string id, Entry entry)
        {
            Pin local = entry.Local;
            if (local != null && (!Present.Contains(local) ||
                ((entry.Accepted == null || !Matches(local, entry.Accepted)) && Private(local))))
            {
                if (entry.Accepted == null && entry.Pending == null)
                {
                    cancelled.Add(id);
                    return false;
                }
                Detach(id, entry);
            }
            return true;
        }

        private static void Detach(string id, Entry entry)
        {
            // A private rename keeps a personal copy. Only public states
            // already sent to the server can authorize a removal.
            if (Private(entry.Local)) Diagnostics.Count(DiagEvent.PinPrivate);
            entry.SentAt = 0;
            entry.Local.m_save = true;
            entry.Local = null;
            if (removals != null) removals.Remember(id, entry.Accepted, entry.Pending);
            // Never retry a detached create or edit. A revision-zero deletion
            // only queries the proposal ID. For edits, try the last accepted
            // revision first. Either may return a newer state for Retry to check.
            entry.Pending = entry.Accepted == null
                ? new SharedPin { Id = id, Deleted = true, Name = "" }
                : null;
            entry.RetryAt = 0;
        }

        // Capture UI changes before disconnect or a profile reload can discard
        // the old pin list, even if this import has not had a send slot yet.
        [HarmonyPostfix, HarmonyPatch(typeof(Minimap), "RemovePin", typeof(Vector3), typeof(float))]
        private static void OnRemovePin(Minimap __instance, bool __result)
        {
            if (__result) CaptureRemovals(__instance);
        }

        private static void CaptureRemovals(Minimap map)
        {
            if (map != owner || reloading || Entries.Count == 0) return;
            CapturePresent((List<Pin>)Pins.GetValue(map));
        }

        private static void CapturePresent(List<Pin> pins)
        {
            Present.Clear();
            for (int i = 0; i < pins.Count; i++) Present.Add(pins[i]);
            cancelled.Clear();
            foreach (var pair in Entries) Retain(pair.Key, pair.Value);
            foreach (string id in cancelled) Entries.Remove(id);
        }

        // Keep a large import below the per-peer RPC budget alongside exploration.
        private static readonly List<string> cancelled = new List<string>();
        private static int sendsLeft;

        private static void Dispatch(string id, Entry entry, Pin local, float now)
        {
            if (entry.Pending != null)
            {
                if (now < entry.RetryAt) return;
            }
            else
            {
                SharedPin prior = entry.Accepted;
                if (prior != null && Matches(local, prior)) return;
                entry.Pending = Proposal(id, prior, local);
                if (entry.Pending == null) return;
            }
            Diagnostics.Count(entry.SentAt != 0 ? DiagEvent.PinRetry : DiagEvent.PinAttempt);
            if (entry.SentAt == 0) entry.SentAt = Diagnostics.StartTimer();
            sendsLeft--;
            entry.RetryAt = now + 5f;
            MapSync.SendPin(entry.Pending);
        }

        private static SharedPin Proposal(string id, SharedPin prior, Pin local)
        {
            if (local != null)
                return new SharedPin {
                    Id = id, Revision = prior == null ? 0 : prior.Revision,
                    Name = local.m_name, Position = local.m_pos,
                    Type = (int)local.m_type, Checked = local.m_checked
                };
            if (prior == null) return null;
            var deletion = prior.Copy();
            deletion.Deleted = true;
            return deletion;
        }

        // SetMapData calls ClearPins before restoring the profile's saved pins.
        // Wait for those pins before rebuilding our unsaved shared markers.
        private static bool reloading;

        [HarmonyPrefix, HarmonyPatch(typeof(Minimap), "ClearPins")]
        private static void Clearing(Minimap __instance)
        {
            if (__instance != owner) return;
            CaptureRemovals(__instance);
            Drafts.Clear();
            reloading = true;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Minimap), "SetMapData")]
        internal static void Reloaded(Minimap __instance)
        {
            if (!reloading || __instance != owner) return;
            reloading = false;
            var restored = new List<Pin>((List<Pin>)Pins.GetValue(__instance));
            foreach (var pair in Entries)
            {
                var entry = pair.Value;
                if (entry.Local == null) continue;
                bool saved = entry.Local.m_save;
                var state = Proposal(pair.Key, entry.Accepted, entry.Local);
                var existing = saved ? TakeRestored(restored, state) : null;
                entry.Local = existing ?? Add(__instance, state);
                entry.Local.m_save = saved;
            }
        }

        private static Pin TakeRestored(List<Pin> pins, SharedPin state)
        {
            for (int i = 0; i < pins.Count; i++)
            {
                Pin pin = pins[i];
                if (!pin.m_save || Imported(pin) || !Matches(pin, state)) continue;
                pins.RemoveAt(i);
                return pin;
            }
            return null;
        }

        private static Pin Add(Minimap map, SharedPin pin)
        {
            // AddPin otherwise turns hidden icon categories back on.
            bool[] filters = (bool[])Filters.GetValue(map);
            bool visible = filters[pin.Type];
            filters[pin.Type] = true;
            try
            {
                return map.AddPin(pin.Position, (Minimap.PinType)pin.Type, pin.Name, false, pin.Checked);
            }
            finally { filters[pin.Type] = visible; }
        }

        // Two players may upload the same discovery before either sees the other's
        // marker. Only retire our provisional marker if it still matches exactly.
        internal static void Resolve(Minimap map, string proposal, SharedPin canonical)
        {
            if (canonical != null && canonical.Id == proposal) return;
            Entry entry;
            if (!Entries.TryGetValue(proposal, out entry) || entry.Accepted != null) return;
            Diagnostics.Elapsed(DiagEvent.PinAckTiming, entry.SentAt);
            Retire(proposal);
            Pin pin = entry.Local;
            if (pin == null) return;
            ResolveLocal(map, pin, canonical);
        }

        private static void ResolveLocal(Minimap map, Pin pin, SharedPin canonical)
        {
            if (canonical != null && Matches(pin, canonical) && Editing.GetValue(map) != pin)
                map.RemovePin(pin);
            else pin.m_save = true;
            if (canonical == null)
                Player.m_localPlayer.Message(MessageHud.MessageType.Center, "Pin could not be shared. Kept locally.");
        }

        private static void Retire(string id)
        {
            Entries.Remove(id);
            if (removals != null) removals.Forget(id);
        }

        internal static void Apply(Minimap map, SharedPin pin)
        {
            if (owner != map) Reset();
            owner = map;
            Entry entry = FindEntry(pin);
            if (entry == null) return;
            if (entry.Accepted != null && pin.Revision <= entry.Accepted.Revision) return;
            if (entry.Deferred != null && pin.Revision < entry.Deferred.Revision) return;
            // Replacing the pin while the text box is open would leave the
            // input bound to a removed object, losing even a private rename.
            if (entry.Local != null && entry.Local == (Pin)Editing.GetValue(map))
            {
                entry.Deferred = pin;
                return;
            }
            entry.Deferred = null;
            Reconcile(map, entry, pin);
        }

        private static Entry FindEntry(SharedPin pin)
        {
            Entry entry;
            if (Entries.TryGetValue(pin.Id, out entry)) return entry;
            if (pin.Deleted)
            {
                Retire(pin.Id);
                return null;
            }
            entry = new Entry { Local = Adopt(pin) };
            Entries.Add(pin.Id, entry);
            return entry;
        }

        private static bool Acknowledged(SharedPin sent, SharedPin pin)
        {
            return sent != null && !sent.Deleted && pin.Revision == sent.Revision + 1 &&
                sent.Name == pin.Name && sent.Checked == pin.Checked &&
                sent.Type == pin.Type && sent.Position.Equals(pin.Position);
        }

        private static SharedPin Accept(Entry entry, SharedPin pin)
        {
            if (entry.Local != null && Private(entry.Local)) Detach(pin.Id, entry);
            Diagnostics.Elapsed(DiagEvent.PinAckTiming, entry.SentAt);
            entry.SentAt = 0;
            SharedPin sent = entry.Pending;
            entry.Pending = null;
            entry.Accepted = pin;
            if (entry.Local != null) entry.Local.m_save = false;
            return sent;
        }

        private static void Reconcile(Minimap map, Entry entry, SharedPin pin)
        {
            SharedPin sent = Accept(entry, pin);
            Pin local = entry.Local;
            if (pin.Deleted)
            {
                if (local != null) map.RemovePin(local);
                Retire(pin.Id);
                return;
            }
            if (removals != null && removals.Retry(pin)) return;
            // Do not undo a second click or deletion made while awaiting our echo.
            if (Acknowledged(sent, pin)) return;
            if (Matches(local, pin)) return;
            if (local != null) map.RemovePin(local);
            entry.Local = Add(map, pin);
        }
    }
}
