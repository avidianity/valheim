using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace ValheimQoL
{
    // Vanilla sets the saved progress to 0 after each unit of honey or sap and
    // drops the time left over. That loses most of a unit after a long skip.
    [HarmonyPatch]
    internal static class SleepRemainder
    {
        private static readonly Func<Beehive, int> HiveLevel = SleepBind.Read<Beehive, int>("GetHoneyLevel");
        private static readonly Func<SapCollector, int> SapLevel = SleepBind.Read<SapCollector, int>("GetLevel");

        [HarmonyTranspiler, HarmonyPatch(typeof(Beehive), "UpdateBees")]
        private static IEnumerable<CodeInstruction> KeepHoney(IEnumerable<CodeInstruction> instructions)
        {
            return Patch(instructions, typeof(Beehive), "LeftHive");
        }

        [HarmonyTranspiler, HarmonyPatch(typeof(SapCollector), "UpdateTick")]
        private static IEnumerable<CodeInstruction> KeepSap(IEnumerable<CodeInstruction> instructions)
        {
            return Patch(instructions, typeof(SapCollector), "LeftSap");
        }

        // Replaces "product = 0" with "product = Left*(this, product, m_secPerUnit)".
        private static List<CodeInstruction> Patch(IEnumerable<CodeInstruction> instructions, Type owner, string helper)
        {
            var code = new List<CodeInstruction>(instructions);
            int unit, wipe;
            if (!FindAnchors(code, owner, out unit, out wipe))
            {
                Plugin.Log.LogWarning("Unknown honey or sap code. Keeping vanilla production.");
                return code;
            }
            var self = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[wipe]);
            code.RemoveAt(wipe);
            code.InsertRange(wipe, new[] { self, code[unit - 2].Clone(), code[unit - 1].Clone(), code[unit].Clone(),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SleepRemainder), helper)) });
            return code;
        }

        private static bool FindAnchors(List<CodeInstruction> code, Type owner, out int unit, out int wipe)
        {
            wipe = -1;
            unit = code.FindIndex(c => c.opcode == OpCodes.Ldfld && FieldOf(c, owner, "m_secPerUnit"));
            if (!ValidCompare(code, unit)) return false;
            int productLocal = LocalIndex(code[unit - 2]);
            int store = code.FindIndex(unit + 1, c => c.opcode == OpCodes.Ldsfld && FieldName(c, "s_product"));
            if (productLocal < 0 || store <= unit + 1) return false;
            return FindUniqueWipe(code, unit + 1, store, productLocal, out wipe);
        }

        private static bool ValidCompare(List<CodeInstruction> code, int unit)
        {
            if (unit < 2 || unit + 1 >= code.Count || !code[unit - 2].IsLdloc() ||
                code[unit - 1].opcode != OpCodes.Ldarg_0) return false;
            var op = code[unit + 1].opcode;
            return op == OpCodes.Ble_Un_S || op == OpCodes.Ble_Un || op == OpCodes.Cgt;
        }

        private static bool FindUniqueWipe(List<CodeInstruction> code, int start, int store, int productLocal, out int wipe)
        {
            wipe = -1;
            int matches = 0;
            for (int i = start; i + 1 < store; i++)
            {
                if (!IsProductWipe(code[i], code[i + 1], productLocal)) continue;
                wipe = i;
                matches++;
            }
            return matches == 1;
        }

        private static bool IsProductWipe(CodeInstruction load, CodeInstruction store, int productLocal)
        {
            return load.opcode == OpCodes.Ldc_R4 && load.operand is float && (float)load.operand == 0f &&
                store.IsStloc() && LocalIndex(store) == productLocal;
        }

        private static bool FieldOf(CodeInstruction ins, Type owner, string name)
        {
            var field = ins.operand as FieldInfo;
            return field != null && field.DeclaringType != null &&
                field.DeclaringType.FullName == owner.FullName && field.Name == name;
        }

        private static bool FieldName(CodeInstruction ins, string name)
        {
            var field = ins.operand as FieldInfo;
            return field != null && field.Name == name;
        }

        private static readonly OpCode[] ShortLoads = { OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Ldloc_2, OpCodes.Ldloc_3 };
        private static readonly OpCode[] ShortStores = { OpCodes.Stloc_0, OpCodes.Stloc_1, OpCodes.Stloc_2, OpCodes.Stloc_3 };

        private static int LocalIndex(CodeInstruction ins)
        {
            int index = Array.IndexOf(ShortLoads, ins.opcode);
            if (index < 0) index = Array.IndexOf(ShortStores, ins.opcode);
            if (index >= 0) return index;
            var local = ins.operand as LocalVariableInfo;
            return local != null ? local.LocalIndex : -1;
        }

        private static float LeftHive(Beehive hive, float product, float secondsPerUnit)
        {
            return HiveLevel(hive) < hive.m_maxHoney ? Left(product, secondsPerUnit) : 0f;
        }

        private static float LeftSap(SapCollector sap, float product, float secondsPerUnit)
        {
            return SapLevel(sap) < sap.m_maxLevel ? Left(product, secondsPerUnit) : 0f;
        }

        private static float Left(float product, float secondsPerUnit)
        {
            return FeatureHandshake.SleepProgressAllowed && secondsPerUnit > 0f ? product % secondsPerUnit : 0f;
        }
    }
}
