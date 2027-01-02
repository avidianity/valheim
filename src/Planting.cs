using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class Planting
    {
        internal const int BerryMinutes = 150;
        internal const int PickableCost = 5;
        internal static readonly int PlantedBerry = "avidianity.valheim.berry".GetStableHashCode();
        internal static readonly int PlantedPickable = "avidianity.valheim.pickable".GetStableHashCode();
        private static readonly int Raspberry = "RaspberryBush".GetStableHashCode();
        private static readonly int Blueberry = "BlueberryBush".GetStableHashCode();
        private static readonly int Cloudberry = "CloudberryBush".GetStableHashCode();
        private static readonly int Lingonberry = "LingonberryBush".GetStableHashCode();
        private static readonly int Thistle = "Pickable_Thistle".GetStableHashCode();
        private static readonly int Dandelion = "Pickable_Dandelion".GetStableHashCode();
        private static readonly int SmokePuff = "Pickable_SmokePuff".GetStableHashCode();
        private static readonly int Fiddlehead = "Pickable_Fiddlehead".GetStableHashCode();

        // Only the cultivator and its placement preview need Piece components.
        // Never register a new network prefab or add components to wild plants.
        private static readonly Dictionary<GameObject, GameObject> Originals =
            new Dictionary<GameObject, GameObject>();
        private static ZNetScene owner;
        private static PieceTable table;
        private static GameObject templates;

        internal static bool IsBerry(int hash)
        {
            return hash == Raspberry || hash == Blueberry || hash == Cloudberry || hash == Lingonberry;
        }

        internal static bool IsOtherPickable(int hash)
        {
            return hash == Thistle || hash == Dandelion || hash == SmokePuff || hash == Fiddlehead;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ZNetScene), "Awake")]
        private static void BeginScene()
        {
            // Awake can replace the singleton before the old scene's OnDestroy.
            // Remove our old recipes while we still have their original table.
            ClearRecipes();
        }

        // Scene startup precedes the server handshake. SpawnPlayer runs after
        // connection but before Instantiate triggers Player.Awake's recipe scan.
        [HarmonyPrefix, HarmonyPatch(typeof(Game), "SpawnPlayer")]
        private static void BeforeSpawn()
        {
            Register(ZNetScene.instance, FeatureHandshake.PlantingAllowed && !ZNet.instance.IsDedicated());
        }

        private static void Register(ZNetScene scene, bool allowed)
        {
            if (allowed && ReferenceEquals(owner, scene)) return;
            ClearRecipes();
            if (!allowed || !scene) return;
            var tool = scene.GetPrefab("Cultivator");
            if (!tool || !tool.GetComponent<ItemDrop>()) return;
            table = tool.GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces;
            if (!table) return;
            owner = scene;

            // Children keep activeSelf so the game's ghost becomes active when cloned.
            templates = new GameObject("ValheimQoL planting recipes");
            templates.SetActive(false);
            templates.transform.SetParent(scene.transform, false);

            Add("RaspberryBush", "Raspberry bush", 5);
            Add("BlueberryBush", "Blueberry bush", 5);
            Add("CloudberryBush", "Cloudberry bush", 5);
            Add("LingonberryBush", "Lingonberry bush", 5);
            Add("Pickable_Mushroom", "Red mushroom patch", MushroomPatch.Cost);
            Add("Pickable_Mushroom_yellow", "Yellow mushroom patch", MushroomPatch.Cost);
            Add("Pickable_Mushroom_blue", "Blue mushroom patch", MushroomPatch.Cost);
            Add("Pickable_Thistle", "Thistle patch", 5);
            Add("Pickable_Dandelion", "Dandelion patch", 5);
            Add("Pickable_SmokePuff", "Smoke puff patch", 5);
            Add("Pickable_Fiddlehead", "Fiddlehead fern", 5);

            Add("Beech_small1", "Small beech", 1, "BeechSeeds");
            Add("FirTree_small", "Small fir", 1, "FirCone");
            Add("FirTree_small_dead", "Small dead fir", 4, "Wood");
            Add("YggaShoot_small1", "Small Yggdrasil shoot", 5, "YggdrasilWood");
            Add("Bush01", "Meadows bush", 3, "Wood");
            Add("Bush01_heath", "Plains bush", 3, "Wood");
            Add("Bush02_en", "Leafy bush", 3, "Wood");
            Add("Bush01_deepnorth", "Northern bush", 3, "Wood");
            Add("shrub_2", "Meadows shrub", 2, "Wood");
            Add("shrub_2_heath", "Plains shrub", 2, "Wood");
            Add("FernAshlands", "Ashlands fern", 2, "Blackwood");
            Add("vines", "Wall vines", 2, "Wood");

            // Mature trees use their existing, persistent tree prefabs.
            Add("Birch1_aut", "Autumn birch", 2, "BirchSeeds");
            Add("SwampTree1", "Ancient tree", 20, "ElderBark");
            Add("YggaShoot1", "Yggdrasil shoot", 20, "YggdrasilWood");
            Add("AshlandsTree1", "Scorched tree", 20, "Blackwood");
            Diagnostics.Event(DiagEvent.PlantRecipes, Originals.Count);
            ZLog.Log("ValheimQoL registered " + Originals.Count + " cultivator recipes.");
        }

        // Vanilla destroys these once picked, so a planted one could not grow.
        private static bool NeverRegrows(Pickable pickable, string prefab)
        {
            return pickable && pickable.m_respawnTimeMinutes <= 0f && IsOtherPickable(prefab.GetStableHashCode());
        }

        // Plants cost their own harvest unless the recipe names a material.
        private static ItemDrop FindCost(Pickable pickable, string material)
        {
            var item = material != null ? ZNetScene.instance.GetPrefab(material) :
                (pickable ? pickable.m_itemPrefab : null);
            return item ? item.GetComponent<ItemDrop>() : null;
        }

        private static void Add(string prefab, string label, int amount, string material = null)
        {
            var source = ZNetScene.instance.GetPrefab(prefab);
            if (!source || source.GetComponent<Piece>()) return;
            var view = source.GetComponent<ZNetView>();
            if (!view || !view.m_persistent) return;
            var pickable = source.GetComponent<Pickable>();
            if (NeverRegrows(pickable, prefab)) return;
            var cost = FindCost(pickable, material);
            if (!cost || !cost.m_itemData.GetIcon()) return;

            AddRecipe(source, label, amount, cost, pickable);
        }

        private static void AddRecipe(GameObject source, string label, int amount, ItemDrop cost, Pickable pickable)
        {
            var prefab = source.name;
            var recipe = Object.Instantiate(source, templates.transform, false);
            recipe.name = "ValheimQoL_" + prefab;
            var piece = recipe.AddComponent<Piece>();
            piece.m_name = label;
            piece.m_icon = cost.m_itemData.GetIcon();
            int hash = prefab.GetStableHashCode();
            bool mushroom = MushroomPatch.IsMushroom(hash);
            bool berry = IsBerry(hash);
            if (mushroom || berry || IsOtherPickable(hash))
                recipe.AddComponent<MushroomPreview>().Spacing = berry ? 1f : 0.5f;
            piece.m_description = mushroom
                ? "Marked patch. First harvest and regrowth in " + MushroomPatch.Minutes + " minutes. Use Remove inside the ring to uproot."
                : berry
                ? "Regrows after harvest in " + BerryMinutes + " minutes. Use Remove to uproot."
                : pickable && pickable.m_respawnTimeMinutes > 0f
                ? "Regrows after harvest in " + pickable.m_respawnTimeMinutes + " minutes. Use Remove to uproot."
                : "Places a full-sized " + label.ToLowerInvariant() + ".";
            piece.m_category = table.m_categories.Count > 0 ? table.m_categories[0] : Piece.PieceCategory.Misc;
            piece.m_canBeRemoved = false;
            piece.m_noInWater = true;
            piece.m_notOnFloor = prefab == "vines";
            piece.m_groundOnly = piece.m_clipGround = !piece.m_notOnFloor;
            piece.m_resources = new[] { new Piece.Requirement
            {
                m_resItem = cost, m_amount = amount, m_amountPerLevel = 0, m_recover = false
            } };
            Originals.Add(recipe, source);
            table.m_pieces.Add(recipe);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNetScene), "OnDestroy")]
        private static void ClearScene(ZNetScene __instance)
        {
            if (ReferenceEquals(owner, __instance)) ClearRecipes();
        }

        private static void ClearRecipes()
        {
            if (!ReferenceEquals(table, null) && table.m_pieces != null)
                table.m_pieces.RemoveAll(Originals.ContainsKey);
            Originals.Clear();
            if (!ReferenceEquals(templates, null) && templates) Object.Destroy(templates);
            owner = null;
            table = null;
            templates = null;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Player), "TryPlacePiece")]
        private static bool CheckServer(Player __instance, Piece __0, out long __state)
        {
            __state = 0;
            if (!__0 || !Originals.ContainsKey(__0.gameObject)) return true;
            if (FeatureHandshake.PlantingAllowed)
            {
                __state = Diagnostics.StartTimer();
                return true;
            }
            Diagnostics.Count(DiagEvent.PlantBlocked);
            __instance.Message(MessageHud.MessageType.Center, "This server has not enabled ValheimQoL planting.");
            return false;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Player), "TryPlacePiece")]
        private static void EndPlanting(long __state, bool __result, System.Exception __exception)
        {
            if (__state == 0) return;
            Diagnostics.Elapsed(DiagEvent.PlantTiming, __state);
            Diagnostics.Count(__exception == null && __result ? DiagEvent.PlantPlaced : DiagEvent.PlantFailed);
        }

        // Swap just the prefab passed to Instantiate. Valheim still handles building
        // permissions, resource use, animation, effects, ZDO ownership and regrowth.
        private static GameObject Resolve(GameObject recipe)
        {
            GameObject source;
            return Originals.TryGetValue(recipe, out source) ? source : recipe;
        }

        internal static bool IsModRecipe(GameObject recipe)
        {
            return Originals.ContainsKey(recipe);
        }

        internal static int OriginalPrefabHash(GameObject recipe)
        {
            return Resolve(recipe).name.GetStableHashCode();
        }

        private static void MarkPlaced(GameObject spawned, Piece recipe)
        {
            if (!Originals.ContainsKey(recipe.gameObject) || !spawned) return;
            var view = spawned.GetComponent<ZNetView>();
            MushroomPatch.Mark(view);
            MarkBerry(view);
            MarkOtherPickable(view);
        }

        private static void MarkBerry(ZNetView view)
        {
            var crop = MushroomPatch.MarkPlantedCrop(view, IsBerry, PlantedBerry, BerryMinutes);
            if (!crop) return;
            MushroomPatch.StartPlantedTimer(crop, view);
            MushroomPatch.Attach(crop, view, PlantedBerry, PickableCost, 1f, false);
            Diagnostics.Count(DiagEvent.BerryPlanted);
        }

        private static void MarkOtherPickable(ZNetView view)
        {
            var crop = MushroomPatch.MarkPlantedCrop(view, IsOtherPickable, PlantedPickable, 0);
            if (!crop) return;
            MushroomPatch.StartPlantedTimer(crop, view);
            MushroomPatch.Attach(crop, view, PlantedPickable, PickableCost, 0.5f, false);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Pickable), "Awake")]
        private static void RestoreBerry(Pickable __instance, ZNetView ___m_nview)
        {
            if (!MushroomPatch.RestorePlantedCrop(__instance, ___m_nview, IsBerry, PlantedBerry, BerryMinutes)) return;
            MushroomPatch.Attach(__instance, ___m_nview, PlantedBerry, PickableCost, 1f, false);
            Diagnostics.Count(DiagEvent.BerryRestored);
        }

        [HarmonyTranspiler, HarmonyPatch(typeof(Player), "PlacePiece")]
        private static IEnumerable<CodeInstruction> PlaceOriginal(IEnumerable<CodeInstruction> instructions)
        {
            if (!Plugin.PlantingEnabled) return instructions;
            return ReplaceSource(instructions);
        }

        private static IEnumerable<CodeInstruction> ReplaceSource(IEnumerable<CodeInstruction> instructions)
        {
            var getter = AccessTools.PropertyGetter(typeof(Component), "gameObject");
            var output = new List<CodeInstruction>();
            bool resolved = false, marked = false;
            foreach (var instruction in instructions)
            {
                output.Add(instruction);
                var method = instruction.operand as System.Reflection.MethodInfo;
                if (method != null && method.DeclaringType == typeof(Object) &&
                    method.Name == "Instantiate" && method.ReturnType == typeof(GameObject))
                {
                    marked = true;
                    output.Add(new CodeInstruction(OpCodes.Dup));
                    output.Add(new CodeInstruction(OpCodes.Ldarg_1));
                    output.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Planting), "MarkPlaced")));
                }
                if (instruction.Calls(getter))
                {
                    resolved = true;
                    output.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Planting), "Resolve")));
                }
            }
            if (!resolved || !marked) throw new System.InvalidOperationException("Player.PlacePiece layout changed");
            return output;
        }
    }
}
