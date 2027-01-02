using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValheimQoL
{
    // Vanilla tames and breeds only in real time. Credit the part of the night
    // that the animal's last meal before sleep still covered, and deduct consumed meal time.
    internal static class SleepAnimals
    {
        private static readonly Func<Tameable, float> TamingLeft = SleepBind.Read<Tameable, float>("GetRemainingTime");
        private static readonly Action<Tameable> FinishTaming = SleepBind.Tick<Tameable>("Tame");
        private static readonly Action<Procreation> MakePregnant = SleepBind.Tick<Procreation>("MakePregnant");
        private static readonly Action<Tameable, float> SpendTaming = (Action<Tameable, float>)Delegate.CreateDelegate(
            typeof(Action<Tameable, float>), HarmonyLib.AccessTools.Method(typeof(Tameable), "DecreaseRemainingTime"));
        // Snapshot bedtime feeding timestamps before deductions so breeding is order-independent.
        private static readonly Dictionary<ZDO, long> BedtimeFed = new Dictionary<ZDO, long>();

        internal static void BeginPass() { BedtimeFed.Clear(); }
        internal static void EndPass() { BedtimeFed.Clear(); }

        // Seconds of food left when sleep began. An animal that ate during the skip has one meal at most.
        private static double FedLeft(ZDO data, Tameable animal, SleepSpan span)
        {
            long fed;
            if (!BedtimeFed.TryGetValue(data, out fed))
                BedtimeFed[data] = fed = data.GetLong(ZDOVars.s_tameLastFeeding, 0L);
            if (fed <= 0L) return 0.0;
            return Math.Min(0.0, TimeSpan.FromTicks(fed).TotalSeconds - span.StartSec) + animal.m_fedDuration;
        }

        // Deduct credited sleep meal time so post-wake real time cannot double-count one meal.
        private static bool ConsumeMeal(ZDO data, Tameable animal, SleepSpan span, double fedLeft, double credit)
        {
            long fed = data.GetLong(ZDOVars.s_tameLastFeeding, 0L);
            double remain = Math.Max(0.0, fedLeft - (credit + span.RealSec));
            long target = (long)((span.EndSec - (animal.m_fedDuration - remain)) * TimeSpan.TicksPerSecond);
            if (remain <= 0.0) target--;
            target = Math.Max(1L, target);
            if (target >= fed) return false;
            data.Set(ZDOVars.s_tameLastFeeding, target);
            return true;
        }

        // Breeding comes first, so one meal never pays for both taming and breeding.
        internal static bool Advance(ZNetView view, SleepPrefab info, SleepSpan span)
        {
            bool bred = (info.Kinds & SleepKind.Procreation) != 0 && Breed(view, info, span);
            bool tamed = (info.Kinds & SleepKind.Tameable) != 0 && Tame(view, span);
            return bred || tamed;
        }

        private static bool Tame(ZNetView view, SleepSpan span)
        {
            var animal = view.GetComponent<Tameable>();
            var mind = view.GetComponent<MonsterAI>();
            if (animal.IsTamed() || !mind || mind.IsAlerted()) return false;
            var data = view.GetZDO();
            double fedLeft = FedLeft(data, animal, span);
            double credit = span.Unspent(fedLeft);
            if (credit <= 0.0) return false;
            // Match vanilla Tameable.TamingUpdate so night or raid spawns cannot despawn at dawn.
            mind.SetDespawnInDay(false);
            mind.SetEventCreature(false);
            SpendTaming(animal, (float)credit);
            ConsumeMeal(data, animal, span, fedLeft, credit);
            if (TamingLeft(animal) <= 0f) FinishTaming(animal);
            return true;
        }

        private static bool Breed(ZNetView view, SleepPrefab info, SleepSpan span)
        {
            var data = view.GetZDO();
            if (data.GetLong(ZDOVars.s_pregnant, 0L) != 0L) return SleepTimers.Procreation(data, info, span);
            var animal = view.GetComponent<Tameable>();
            var mind = view.GetComponent<BaseAI>();
            if (!animal.IsTamed() || (mind && mind.IsAlerted())) return false;
            var parent = view.GetComponent<Procreation>();
            double ownFed = FedLeft(data, animal, span);
            if (span.Unspent(ownFed) < parent.m_updateInterval || !HasRoom(parent, data)) return false;
            double overlap = Math.Min(ownFed, PartnerFed(parent, data, span));
            int tries = (int)(span.Unspent(overlap) / parent.m_updateInterval);
            if (tries <= 0) return false;
            int used;
            bool changed = TryLove(parent, data, tries, out used);
            bool consumed = ConsumeMeal(data, animal, span, ownFed, used * parent.m_updateInterval);
            return changed || consumed;
        }

        private static bool HasRoom(Procreation parent, ZDO data)
        {
            var scene = ZNetScene.instance;
            var near = parent.transform.position;
            int adults = SpawnSystem.GetNrOfInstances(scene.GetPrefab(data.GetPrefab()), near, parent.m_totalCheckRange);
            int young = SpawnSystem.GetNrOfInstances(scene.GetPrefab(Utils.GetPrefabName(parent.m_offspring)),
                near, parent.m_totalCheckRange);
            return adults + young < parent.m_maxCreatures;
        }

        // Returns the longest fed duration among eligible nearby partners, so breeding
        // only receives attempts while both animals have overlapping food.
        private static double PartnerFed(Procreation parent, ZDO data, SleepSpan span)
        {
            if (parent.m_noPartnerOffspring) return double.PositiveInfinity;
            var kind = parent.m_seperatePartner ? parent.m_seperatePartner : ZNetScene.instance.GetPrefab(data.GetPrefab());
            string match = kind.name + "(Clone)";
            double best = 0.0;
            foreach (var other in BaseAI.BaseAIInstances)
                if (other.gameObject != parent.gameObject && other.gameObject.name == match && InReach(parent, other))
                    best = Math.Max(best, PartnerFedLeft(other, span));
            return best;
        }

        private static bool InReach(Procreation parent, BaseAI other)
        {
            return parent.m_partnerCheckRange <= 0f ||
                Vector3.Distance(parent.transform.position, other.transform.position) <= parent.m_partnerCheckRange;
        }

        private static double PartnerFedLeft(BaseAI other, SleepSpan span)
        {
            if (!other.GetComponent<Procreation>()) return double.PositiveInfinity;
            var view = other.GetComponent<ZNetView>();
            var animal = other.GetComponent<Tameable>();
            if (!view.IsValid() || !animal.IsTamed() || view.GetZDO().GetLong(ZDOVars.s_pregnant, 0L) != 0L) return 0.0;
            return FedLeft(view.GetZDO(), animal, span);
        }

        private static bool TryLove(Procreation parent, ZDO data, int tries, out int used)
        {
            int before = data.GetInt(ZDOVars.s_lovePoints, 0), points = before;
            bool pregnant = false;
            used = 0;
            for (; used < tries && !pregnant; ++used)
            {
                // Vanilla fails the roll at or below this chance, despite the name.
                if (UnityEngine.Random.value <= parent.m_pregnancyChance) continue;
                pregnant = ++points >= parent.m_requiredLovePoints;
            }
            if (points == before) return false;
            data.Set(ZDOVars.s_lovePoints, pregnant ? 0 : points);
            if (pregnant) MakePregnant(parent);
            return true;
        }
    }
}
