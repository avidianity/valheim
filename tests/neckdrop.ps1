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
        public GameObject(string value) { name = value; }
    }
}
namespace ValheimQoL {
    using Pair = KeyValuePair<GameObject, int>;
    class CharacterDrop : UnityEngine.Object {
        public GameObject gameObject;
        public class Drop {
            public GameObject m_prefab;
            public float m_chance = .7f;
            public int m_amountMin = 0, m_amountMax = 2;
            public Drop(string name) { if (name != null) m_prefab = new GameObject(name); }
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
        static void Original(CharacterDrop.Drop drop) {
            Check(drop.m_chance == .7f && drop.m_amountMin == 0 && drop.m_amountMax == 2, drop.m_prefab.name);
        }
        void Roll(string name, Character character, List<Pair> result, string expected) {
            Diagnostics.Events.Clear();
            neck.gameObject = new GameObject(name);
            NeckDropState state;
            NeckDrop.Boost(neck, drops, character, out state);
            try {
                Original(trophy);
                Check(tail.m_chance == 1 && tail.m_amountMin == 1 && tail.m_amountMax == 3, "boost");
                if (expected == null) throw new System.InvalidOperationException("failed roll");
                NeckDrop.Record(result, state);
                Check(Diagnostics.Events.Count == 1 && Diagnostics.Events[0] == "NeckDropBoost " + expected, name);
            } finally { NeckDrop.Restore(state); }
            Original(tail);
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
        void Ignore(string name, List<CharacterDrop.Drop> entries) {
            neck.gameObject = new GameObject(name);
            NeckDropState state;
            NeckDrop.Boost(name == null ? null : neck, entries, null, out state);
            Check(!state.Active, "unexpected boost " + name);
            Original(tail);
            Original(trophy);
            NeckDrop.Record(null, state);
            NeckDrop.Restore(state);
            Check(Diagnostics.Events.Count == 0, "unexpected telemetry");
        }
        public void Run() {
            var result = new List<Pair> { new Pair(trophy.m_prefab, 1), new Pair(tail.m_prefab, 2) };
            Roll("Neck", new Character { Level = 1 }, result, "1 2 100 2");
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
