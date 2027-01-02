Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$path="$PSScriptRoot\..\src\NeckDrop.cs"
$fixture=@'
namespace HarmonyLib {
    class HarmonyPatch : System.Attribute {
        public HarmonyPatch() {}
        public HarmonyPatch(System.Type type, string name) {}
    }
    class HarmonyPrefix : System.Attribute {}
    class HarmonyPostfix : System.Attribute {}
    class HarmonyFinalizer : System.Attribute {}
}
namespace UnityEngine {
    class Object {
        public static implicit operator bool(Object value) { return value != null; }
    }
    class GameObject : Object {
        public string name;
        public object item;
        public GameObject(string value) { name = value; }
        public T GetComponent<T>() where T : class { return item as T; }
    }
}
namespace ValheimQoL {
    using Pair = KeyValuePair<GameObject, int>;
    class ItemDrop : UnityEngine.Object {
        public class ItemData {
            public enum ItemType { Material = 1, Trophy = 13 }
            public class SharedData { public ItemType m_itemType = ItemType.Material; }
            public SharedData m_shared = new SharedData();
        }
        public ItemData m_itemData = new ItemData();
    }
    class Game : UnityEngine.Object {
        public static float m_resourceRate = 1f;
        public static Game instance = new Game();
        public List<ItemDrop.ItemData.ItemType> m_nonScaledDropTypes =
            new List<ItemDrop.ItemData.ItemType> { ItemDrop.ItemData.ItemType.Trophy };
    }
    class CharacterDrop : UnityEngine.Object {
        public GameObject gameObject;
        public class Drop {
            public GameObject m_prefab;
            public float m_chance = .7f;
            public int m_amountMin = 0, m_amountMax = 2;
            public bool m_dontScale;
            public Drop(string name, bool withItem = true) {
                if (name == null) return;
                m_prefab = new GameObject(name);
                if (withItem) m_prefab.item = new ItemDrop();
            }
        }
    }
    class Character : UnityEngine.Object {
        public int Level;
        public int GetLevel() { return Level; }
    }
    static class Utils {
        public static string GetPrefabName(GameObject obj) { return obj.name.Split('(')[0]; }
    }
    static class FeatureHandshake { public static bool NeckDropAllowed = true; }
    enum DiagEvent { NeckDropBoost }
    static class Diagnostics {
        public static readonly List<string> Events = new List<string>();
        public static void Event(DiagEvent id, int a, int b, int c, int d) {
            Events.Add(string.Join(" ", id, a, b, c, d));
        }
    }
    public class NeckTests {
        readonly CharacterDrop.Drop tail = new CharacterDrop.Drop("NeckTail");
        readonly CharacterDrop.Drop trophy = new CharacterDrop.Drop("TrophyNeck");
        readonly CharacterDrop neck = new CharacterDrop();
        readonly List<CharacterDrop.Drop> drops;

        public NeckTests() {
            drops = new List<CharacterDrop.Drop> { null, new CharacterDrop.Drop(null), trophy, tail };
        }
        static void Check(bool ok, string message) {
            if (!ok) throw new System.Exception(message);
        }
        static void Original(CharacterDrop.Drop drop, int expectedMax = 2, float expectedChance = .7f, int expectedMin = 0) {
            bool chanceOk = float.IsNaN(expectedChance) ? float.IsNaN(drop.m_chance) : drop.m_chance == expectedChance;
            Check(chanceOk && drop.m_amountMin == expectedMin && drop.m_amountMax == expectedMax, drop.m_prefab.name);
        }
        void Roll(string name, Character character, List<Pair> result, string expected,
            int boostedMax = 3, bool runOriginal = true, float expectedChance = 1f, int expectedMin = 1) {
            Diagnostics.Events.Clear();
            neck.gameObject = new GameObject(name);
            int origMin = tail.m_amountMin, origMax = tail.m_amountMax;
            float origChance = tail.m_chance;
            NeckDropState state;
            NeckDrop.Boost(neck, drops, character, out state);
            try {
                Original(trophy);
                Check(tail.m_chance == expectedChance && tail.m_amountMin == expectedMin && tail.m_amountMax == boostedMax, "boost " + name);
                if (expected == null) throw new System.InvalidOperationException("failed roll");
                NeckDrop.Record(result, state, runOriginal);
                if (!runOriginal) Check(Diagnostics.Events.Count == 0, "skipped original must not emit");
                else Check(Diagnostics.Events.Count == 1 && Diagnostics.Events[0] == "NeckDropBoost " + expected, name);
            } finally { NeckDrop.Restore(state); }
            Original(tail, origMax, origChance, origMin);
            Original(trophy);
        }
        void FailedRoll() {
            try { Roll("Neck", null, null, null); }
            catch (System.InvalidOperationException ex) {
                Check(ex.Message == "failed roll" && Diagnostics.Events.Count == 0, "failed roll logged");
                Original(tail);
                Original(trophy);
                return;
            }
            throw new System.Exception("lost exception");
        }
        void ScalingModes(List<Pair> result) {
            var one = new Character { Level = 1 };
            Game.m_resourceRate = 2f;
            Roll("Neck", one, result, "1 2 100 2", 2);
            Game.m_resourceRate = 0.5f;
            Roll("Neck", one, result, "1 2 100 2", 2);
            tail.m_dontScale = true;
            Roll("Neck", one, result, "1 2 100 2", 3);
            tail.m_dontScale = false;
            var savedItem = (ItemDrop)tail.m_prefab.item;
            tail.m_prefab.item = null;
            Roll("Neck", one, result, "1 2 100 2", 3);
            tail.m_prefab.item = savedItem;
            var savedData = savedItem.m_itemData;
            savedItem.m_itemData = null;
            Roll("Neck", one, result, "1 2 100 2", 3);
            savedItem.m_itemData = savedData;
            var savedShared = savedData.m_shared;
            savedData.m_shared = null;
            Roll("Neck", one, result, "1 2 100 2", 3);
            savedData.m_shared = savedShared;
            savedShared.m_itemType = ItemDrop.ItemData.ItemType.Trophy;
            Roll("Neck", one, result, "1 2 100 2", 3);
            savedShared.m_itemType = ItemDrop.ItemData.ItemType.Material;
            var savedGame = Game.instance;
            Game.instance = null;
            Roll("Neck", one, result, "1 2 100 2", 2);
            Game.instance = savedGame;
            ModdedDropEdges(one, result);
        }
        void ModdedDropEdges(Character one, List<Pair> result) {
            // Higher modded max, inverted bounds, >1f/NaN chance, and skipped original.
            tail.m_amountMax = 6;
            Roll("Neck", one, result, "1 2 100 6", 6);
            tail.m_amountMin = 4; tail.m_amountMax = 2;
            Roll("Neck", one, result, "1 2 100 4", 2, true, 1f, 4);
            tail.m_amountMin = 0; tail.m_amountMax = 6;
            Game.m_resourceRate = 1f;
            Roll("Neck", one, result, "1 2 100 5", 6);
            tail.m_amountMax = 2;
            tail.m_chance = 2.5f;
            Roll("Neck", one, result, "1 2 100 2", 3, true, 2.5f);
            tail.m_chance = float.NaN;
            Roll("Neck", one, result, "1 2 100 2", 3, true, 1f);
            tail.m_chance = .7f;
            Roll("Neck", one, result, "ignored", 3, false);
        }
        void Ignore(string name, List<CharacterDrop.Drop> entries) {
            neck.gameObject = new GameObject(name);
            NeckDropState state;
            NeckDrop.Boost(name == null ? null : neck, entries, null, out state);
            Check(!state.Active, "unexpected boost " + name);
            Original(tail);
            Original(trophy);
            NeckDrop.Record(null, state, true);
            NeckDrop.Restore(state);
            Check(Diagnostics.Events.Count == 0, "unexpected telemetry");
        }
        public void Run() {
            var result = new List<Pair> { new Pair(trophy.m_prefab, 1), new Pair(tail.m_prefab, 2) };
            Roll("Neck", new Character { Level = 1 }, result, "1 2 100 2");
            ScalingModes(result);
            result.Add(new Pair(tail.m_prefab, 2));
            Roll("Neck(Clone)", new Character { Level = 2 }, result, "2 4 100 2");
            Roll("Neck", null, null, "1 0 100 2");
            FailedRoll();
            Ignore("Greydwarf", drops);
            Ignore("Boar", drops);
            Ignore(null, drops);
            Ignore("Neck", null);
            Ignore("Neck", new List<CharacterDrop.Drop> { trophy });
            FeatureHandshake.NeckDropAllowed = false;
            Ignore("Neck", drops);
        }
    }
}
'@
$source="#line 1 `"$path`"`n" + [IO.File]::ReadAllText($path) + "`n#line default`n" + $fixture
if (Test-Path Function:\Import-CoveredFixture) { Import-CoveredFixture $source }
else { Add-Type -TypeDefinition $source }
[ValheimQoL.NeckTests]::new().Run()
'Passed Neck tail boost, telemetry, restoration and exclusion tests.'
