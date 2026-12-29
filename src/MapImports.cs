using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Pin = Minimap.PinData;

namespace ValheimQoL
{
    internal static partial class MapPins
    {
        // Version 2 table pins have no author. Both OnMapLeftClick and UpdateMap
        // select a visible pin, then clear its owner on the first click.
        private sealed class LegacyOwner { internal long Id; }
        private static readonly ConditionalWeakTable<Pin, LegacyOwner> imports =
            new ConditionalWeakTable<Pin, LegacyOwner>();

        private static bool Imported(Pin pin)
        {
            LegacyOwner original;
            return pin.m_ownerID != 0 || pin.m_author.IsValid || imports.TryGetValue(pin, out original);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Minimap), "GetClosestPin")]
        private static void RememberImport(bool __2, Pin __result)
        {
            if (__2 && __result != null && __result.m_save && __result.m_ownerID != 0 &&
                !__result.m_author.IsValid && ProtectPrivatePins)
                imports.GetOrCreateValue(__result).Id = __result.m_ownerID;
        }

        // Use the existing profile field so even a disconnect save retains the
        // original owner. A reload makes this a claimable import again.
        [HarmonyPrefix, HarmonyPatch(typeof(Minimap), "GetMapData")]
        private static void SaveImportOwners(List<Pin> ___m_pins, out List<Pin> __state)
        {
            __state = null;
            foreach (var pin in ___m_pins)
            {
                LegacyOwner original;
                if (!pin.m_save || pin.m_ownerID != 0 || !imports.TryGetValue(pin, out original)) continue;
                if (__state == null) __state = new List<Pin>();
                __state.Add(pin);
                pin.m_ownerID = original.Id;
            }
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Minimap), "GetMapData")]
        private static void RestoreClaims(List<Pin> __state)
        {
            if (__state != null)
                foreach (var pin in __state) pin.m_ownerID = 0;
        }
    }
}
