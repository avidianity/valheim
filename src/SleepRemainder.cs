using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;

namespace ValheimQoL
{
    // Vanilla sets the saved progress to 0 after each unit of honey or sap and
    // drops the time left over. That loses most of a unit after a long skip.
    [HarmonyPatch]
    internal static class SleepRemainder
    {
        [HarmonyTranspiler, HarmonyPatch(typeof(Beehive), "UpdateBees")]
        private static IEnumerable<CodeInstruction> KeepHoney(IEnumerable<CodeInstruction> instructions)
        {
            return Patch(instructions);
        }

        [HarmonyTranspiler, HarmonyPatch(typeof(SapCollector), "UpdateTick")]
        private static IEnumerable<CodeInstruction> KeepSap(IEnumerable<CodeInstruction> instructions)
        {
            return Patch(instructions);
        }

        // Replaces "product = 0" with "product = Left(product, m_secPerUnit)".
        private static List<CodeInstruction> Patch(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            // Both methods compare the product local with this.m_secPerUnit first.
            int unit = code.FindIndex(c => c.opcode == OpCodes.Ldfld && ((System.Reflection.FieldInfo)c.operand).Name == "m_secPerUnit");
            int wipe = code.FindLastIndex(c => c.opcode == OpCodes.Ldc_R4 && (float)c.operand == 0f);
            if (unit < 2 || wipe < unit || !code[wipe + 1].IsStloc())
            {
                Plugin.Log.LogWarning("Unknown honey or sap code. Keeping vanilla production.");
                return code;
            }
            var load = code[unit - 2].Clone().MoveLabelsFrom(code[wipe]);
            code.RemoveAt(wipe);
            code.InsertRange(wipe, new[] { load, code[unit - 1].Clone(), code[unit].Clone(),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SleepRemainder), "Left")) });
            return code;
        }

        private static float Left(float product, float secondsPerUnit)
        {
            return FeatureHandshake.SleepProgressAllowed && secondsPerUnit > 0f ? product % secondsPerUnit : 0f;
        }
    }
}
