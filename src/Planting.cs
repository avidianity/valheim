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
        private static readonly int PlantedBerry = "avidianity.valheim.berry".GetStableHashCode();
        private static readonly int Raspberry = "RaspberryBush".GetStableHashCode();
        private static readonly int Blueberry = "BlueberryBush".GetStableHashCode();
        private static readonly int Cloudberry = "CloudberryBush".GetStableHashCode();
        private static readonly int Lingonberry = "LingonberryBush".GetStableHashCode();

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

        private static void Add(string prefab, string label, int amount, string material = null)
        {
            var scene = ZNetScene.instance;
            var source = scene.GetPrefab(prefab);
            if (!source || source.GetComponent<Piece>()) return;
            var view = source.GetComponent<ZNetView>();
            if (!view || !view.m_persistent) return;
            var pickable = source.GetComponent<Pickable>();
            var item = material != null ? scene.GetPrefab(material) :
                (pickable ? pickable.m_itemPrefab : null);
            var cost = item ? item.GetComponent<ItemDrop>() : null;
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
            if (mushroom) recipe.AddComponent<MushroomPreview>();
            piece.m_description = mushroom
                ? "Marked patch. First harvest and regrowth in " + MushroomPatch.Minutes + " minutes. Use Remove inside the ring to uproot."
                : berry
                ? "Regrows after harvest in " + BerryMinutes + " minutes."
                : pickable && pickable.m_respawnTimeMinutes > 0f
                ? "Regrows after harvest in " + pickable.m_respawnTimeMinutes + " minutes."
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

        private static void MarkPlaced(GameObject spawned, Piece recipe)
        {
            if (!Originals.ContainsKey(recipe.gameObject) || !spawned) return;
            var view = spawned.GetComponent<ZNetView>();
            MushroomPatch.Mark(view);
            MarkBerry(view);
        }

        private static void MarkBerry(ZNetView view)
        {
            if (!view || !view.IsValid() || !view.IsOwner() || !IsBerry(view.GetZDO().GetPrefab())) return;
            var crop = view.GetComponent<Pickable>();
            if (!crop) return;
            view.GetZDO().Set(PlantedBerry, true);
            crop.m_respawnTimeMinutes = BerryMinutes;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Pickable), "Awake")]
        private static void RestoreBerry(Pickable __instance, ZNetView ___m_nview)
        {
            if (!FeatureHandshake.PlantingAllowed || !__instance || !___m_nview || !___m_nview.IsValid()) return;
            var data = ___m_nview.GetZDO();
            if (!IsBerry(data.GetPrefab()) || !data.GetBool(PlantedBerry, false)) return;
            __instance.m_respawnTimeMinutes = BerryMinutes;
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
