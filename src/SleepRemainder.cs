using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace ValheimQoL
{
    // Vanilla drops fractional honey/sap time after each unit and lets SapCollector
    // over-drain a root past collector capacity or exact-integer strict CanDrain limits.
    [HarmonyPatch]
    internal static class SleepRemainder
    {
        private static readonly Func<Beehive, int> HiveLevel = SleepBind.Read<Beehive, int>("GetHoneyLevel");
        private static readonly Func<SapCollector, int> SapLevel = SleepBind.Read<SapCollector, int>("GetLevel");
        private static readonly FieldInfo SapRoot = AccessTools.Field(typeof(SapCollector), "m_root");
        private static readonly OpCode[] ShortLoads = { OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Ldloc_2, OpCodes.Ldloc_3 };
        private static readonly OpCode[] ShortStores = { OpCodes.Stloc_0, OpCodes.Stloc_1, OpCodes.Stloc_2, OpCodes.Stloc_3 };

        [HarmonyTranspiler, HarmonyPatch(typeof(Beehive), "UpdateBees")]
        private static IEnumerable<CodeInstruction> KeepHoney(IEnumerable<CodeInstruction> instructions)
        {
            return Patch(instructions, typeof(Beehive), "LeftHive", false);
        }

        [HarmonyTranspiler, HarmonyPatch(typeof(SapCollector), "UpdateTick")]
        private static IEnumerable<CodeInstruction> KeepSap(IEnumerable<CodeInstruction> instructions)
        {
            return Patch(instructions, typeof(SapCollector), "LeftSap", true);
        }

        // Replaces "product = 0" with "product = Left*(this, product, m_secPerUnit)",
        // and for SapCollector caps bulk production count to remaining room & strict drainable sap.
        private static List<CodeInstruction> Patch(IEnumerable<CodeInstruction> instructions, Type owner,
            string helper, bool capSap)
        {
            var code = new List<CodeInstruction>(instructions);
            int unit, wipe, cap = -1;
            if (!FindAnchors(code, owner, out unit, out wipe) || (capSap && !FindSapCap(code, unit + 1, wipe, out cap)))
            {
                Plugin.Log.LogWarning("Unknown honey or sap code. Keeping vanilla production.");
                return code;
            }
            var self = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[wipe]);
            code.RemoveAt(wipe);
            code.InsertRange(wipe, new[] { self, code[unit - 2].Clone(), code[unit - 1].Clone(), code[unit].Clone(),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SleepRemainder), helper)) });
            if (capSap)
                code.InsertRange(cap + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SleepRemainder), "CapSap")) });
            return code;
        }

        private static bool FindAnchors(List<CodeInstruction> code, Type owner, out int unit, out int wipe)
        {
            wipe = -1;
            unit = code.FindIndex(c => c.opcode == OpCodes.Ldfld && FieldOf(c, owner, "m_secPerUnit"));
            if (!ValidCompare(code, unit)) return false;
            int productLocal = LocalIndex(code[unit - 2]);
            int store = code.FindIndex(unit + 1, c => c.opcode == OpCodes.Ldsfld && FieldOf(c, typeof(ZDOVars), "s_product"));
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

        private static bool FindSapCap(List<CodeInstruction> code, int start, int wipe, out int cap)
        {
            cap = -1;
            int matches = 0;
            for (int i = start; i + 1 < wipe; i++)
            {
                if (!IsMinCall(code[i]) || !code[i + 1].IsStloc()) continue;
                cap = i;
                matches++;
            }
            return matches == 1;
        }

        private static bool IsMinCall(CodeInstruction ins)
        {
            if (ins.opcode != OpCodes.Call) return false;
            var method = ins.operand as MethodInfo;
            return method != null && method.Name == "Min" && method.DeclaringType != null &&
                method.DeclaringType.FullName == "UnityEngine.Mathf" && method.ReturnType == typeof(int);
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

        private static int LocalIndex(CodeInstruction ins)
        {
            int index = Array.IndexOf(ShortLoads, ins.opcode);
            if (index < 0) index = Array.IndexOf(ShortStores, ins.opcode);
            if (index >= 0) return index;
            var local = ins.operand as LocalVariableInfo;
            return local != null ? local.LocalIndex : -1;
        }

        private static int CapSap(int count, SapCollector sap)
        {
            if (!FeatureHandshake.SleepProgressAllowed) return count;
            int room = Math.Max(0, sap.m_maxLevel - SapLevel(sap));
            var root = (ResourceRoot)SapRoot.GetValue(sap);
            int drainable = root ? SleepLoaded.DrainableUnits(root) : 0;
            return Math.Min(count, Math.Min(room, drainable));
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
