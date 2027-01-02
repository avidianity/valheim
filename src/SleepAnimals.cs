using System;
using UnityEngine;

namespace ValheimQoL
{
    // Vanilla tames and breeds only in real time. Credit the part of the night
    // that the animal's last meal before sleep still covered.
    internal static class SleepAnimals
    {
        private static readonly Func<Tameable, float> TamingLeft = SleepBind.Read<Tameable, float>("GetRemainingTime");
        private static readonly Action<Tameable> FinishTaming = SleepBind.Tick<Tameable>("Tame");
        private static readonly Action<Procreation> MakePregnant = SleepBind.Tick<Procreation>("MakePregnant");
        private static readonly Action<Tameable, float> SpendTaming = (Action<Tameable, float>)Delegate.CreateDelegate(
            typeof(Action<Tameable, float>), HarmonyLib.AccessTools.Method(typeof(Tameable), "DecreaseRemainingTime"));

        // Seconds of food left when sleep began. An animal that ate during the skip has one meal at most.
        private static double FedLeft(ZDO data, Tameable animal, SleepSpan span)
        {
            long fed = data.GetLong(ZDOVars.s_tameLastFeeding, 0L);
            if (fed <= 0L) return 0.0;
            return Math.Min(0.0, TimeSpan.FromTicks(fed).TotalSeconds - span.StartSec) + animal.m_fedDuration;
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
            double credit = span.Unspent(FedLeft(view.GetZDO(), animal, span));
            if (credit <= 0.0) return false;
            SpendTaming(animal, (float)credit);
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
            int tries = (int)(span.Unspent(FedLeft(data, animal, span)) / parent.m_updateInterval);
            return tries > 0 && HasRoom(parent, data) && HasPartner(parent, data, span) && TryLove(parent, data, tries);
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

        // Vanilla counts partners that are fed now. By morning most have gone hungry,
        // so count the ones that were fed when sleep began. The animal counts itself.
        private static bool HasPartner(Procreation parent, ZDO data, SleepSpan span)
        {
            if (parent.m_noPartnerOffspring) return true;
            var kind = parent.m_seperatePartner ? parent.m_seperatePartner : ZNetScene.instance.GetPrefab(data.GetPrefab());
            int missing = parent.m_seperatePartner ? 1 : 2;
            foreach (var other in BaseAI.BaseAIInstances)
                if (other.gameObject.name == kind.name + "(Clone)" && InReach(parent, other) && WasReady(other, span)) --missing;
            return missing <= 0;
        }

        private static bool InReach(Procreation parent, BaseAI other)
        {
            return parent.m_partnerCheckRange <= 0f ||
                Vector3.Distance(parent.transform.position, other.transform.position) <= parent.m_partnerCheckRange;
        }

        private static bool WasReady(BaseAI other, SleepSpan span)
        {
            if (!other.GetComponent<Procreation>()) return true;
            var view = other.GetComponent<ZNetView>();
            var animal = other.GetComponent<Tameable>();
            return view.IsValid() && animal.IsTamed() && view.GetZDO().GetLong(ZDOVars.s_pregnant, 0L) == 0L &&
                FedLeft(view.GetZDO(), animal, span) > 0.0;
        }

        private static bool TryLove(Procreation parent, ZDO data, int tries)
        {
            int before = data.GetInt(ZDOVars.s_lovePoints, 0), points = before;
            bool pregnant = false;
            for (; tries > 0 && !pregnant; --tries)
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
