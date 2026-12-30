using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class BoatPhysics
    {
        private const float Delay = 3f;
        private const float TiltLimit = 0.81915205f; // cos(35 degrees)
        private static readonly ConditionalWeakTable<Ship, Rescue> states = new ConditionalWeakTable<Ship, Rescue>();
        private static readonly Collider[] nearby = new Collider[128];

        private sealed class Rescue
        {
            internal double LastStep, Retry;
            internal float Inverted;
            internal bool Blocked, Failed;
            internal WaterVolume Water;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Ship), "Awake")]
        private static void Register(Ship __instance, ZNetView ___m_nview)
        {
            if (!Plugin.BoatHandling || !___m_nview || !___m_nview.IsValid()) return;
            switch (Utils.GetPrefabName(__instance.gameObject))
            {
                case "Raft":
                case "Karve":
                case "VikingShip":
                case "VikingShip_Ashlands":
                    states.Add(__instance, new Rescue());
                    break;
            }
        }

        // This call runs inside the owner's fixed step before buoyancy. Skip only
        // the upside-down timer while rescuing. All other damage paths still run.
        [HarmonyPrefix, HarmonyPatch(typeof(Ship), "UpdateUpsideDmg")]
        private static bool Protect(Ship __instance, float __0, ZNetView ___m_nview, Rigidbody ___m_body,
            ref Ship.Speed ___m_speed, ref float ___m_rudderValue, ref float ___m_upsideDownDmgTimer)
        {
            Rescue state;
            if (!states.TryGetValue(__instance, out state) || state.Failed) return true;
            try
            {
                if (!CanSimulate(___m_nview, ___m_body))
                {
                    Reset(state);
                    return true;
                }
                var up = ___m_body.rotation * Vector3.up;
                if (up.y >= 0f)
                {
                    Reset(state);
                    Stabilize(___m_body, up, state);
                    return true;
                }
                if (RescueReady(state, __0) && Recover(__instance, ___m_body, ___m_nview, state))
                {
                    ___m_speed = Ship.Speed.Stop;
                    ___m_rudderValue = 0f;
                    Reset(state);
                    Diagnostics.Count(DiagEvent.BoatRecovered);
                }
                ___m_upsideDownDmgTimer = 0f;
                return false;
            }
            catch (Exception error)
            {
                state.Failed = true;
                Diagnostics.Event(DiagEvent.BoatPhysicsFailure);
                Plugin.Log.LogError(error);
                return true;
            }
        }

        private static bool CanSimulate(ZNetView view, Rigidbody body)
        {
            return view && view.IsValid() && view.IsOwner() && body && !body.isKinematic;
        }

        private static void Reset(Rescue state)
        {
            state.Inverted = 0f;
            state.Retry = 0d;
            state.Blocked = false;
        }

        private static bool RescueReady(Rescue state, float dt)
        {
            // A gap in owner updates must not count as time spent capsized.
            // A float clock jumps by 31.25 ms after ~3 days of server uptime.
            double now = Time.fixedTimeAsDouble;
            if (now - state.LastStep > 1.5f * dt) Reset(state);
            state.LastStep = now;
            if (state.Inverted == 0f) Diagnostics.Count(DiagEvent.BoatCapsized);
            state.Inverted += dt;
            if (state.Inverted < Delay || now < state.Retry) return false;
            state.Retry = now + 1f;
            return true;
        }

        private static void Stabilize(Rigidbody body, Vector3 up, Rescue state)
        {
            if (up.y >= TiltLimit) return;
            if (Floating.GetWaterLevel(body.position, ref state.Water) < body.position.y - 3f) return;
            // The shortest righting axis is horizontal, so the correction adds no yaw.
            var axis = Vector3.Cross(up, Vector3.up).normalized;
            float rate = Vector3.Dot(body.angularVelocity, axis);
            float strength = Mathf.Clamp((TiltLimit - up.y) * 2.5f, 0f, 1f);
            float correction = Mathf.Clamp(16f - 8f * rate, -30f, 30f);
            body.AddTorque(axis * (strength * correction), ForceMode.Acceleration);
            Diagnostics.Count(DiagEvent.BoatStabilized);
        }

        private static bool Recover(Ship ship, Rigidbody body, ZNetView view, Rescue state)
        {
            if (ship.HasPlayerOnboard()) return Blocked(state);
            WaterVolume volume = null;
            float water = Floating.GetWaterLevel(body.position, ref volume);
            float depth = water - body.position.y;
            if (!(depth >= -3f && depth <= 3f)) return Blocked(state);
            var target = body.position + Vector3.up * Mathf.Clamp(depth + 0.25f, 0f, 1.25f);
            var heading = Vector3.ProjectOnPlane(body.rotation * Vector3.forward, Vector3.up);
            if (heading.sqrMagnitude < 0.0001f) return Blocked(state);
            var upright = Quaternion.LookRotation(heading, Vector3.up);
            if (!Clear(body, target, upright) || !view.IsOwner()) return Blocked(state);

            body.linearVelocity = body.angularVelocity = Vector3.zero;
            body.position = target;
            body.rotation = upright;
            body.transform.SetPositionAndRotation(target, upright);
            var zdo = view.GetZDO();
            zdo.SetPosition(target);
            zdo.SetRotation(upright);
            zdo.Set(ZDOVars.s_forward, 0);
            zdo.Set(ZDOVars.s_rudder, 0f);
            return true;
        }

        private static bool Blocked(Rescue state)
        {
            if (!state.Blocked) Diagnostics.Count(DiagEvent.BoatObstructed);
            state.Blocked = true;
            return false;
        }

        // Test hypothetical poses without rotating any live collider. Only
        // inverted boats pay for the geometry queries, at most once a second.
        private static bool Clear(Rigidbody body, Vector3 target, Quaternion upright)
        {
            var parts = body.GetComponentsInChildren<Collider>();
            float radius = 0f;
            foreach (var part in parts)
            {
                if (!Solid(part, body)) continue;
                var bounds = part.bounds;
                radius = Math.Max(radius, Vector3.Distance(bounds.center, body.position) + bounds.extents.magnitude);
            }
            if (!(radius > 0f)) return false;
            int count = Physics.OverlapSphereNonAlloc(body.position, radius + 1.3f, nearby, ~0, QueryTriggerInteraction.Ignore);
            try
            {
                if (count == nearby.Length) return false;
                int obstacles = 0;
                for (int i = 0; i < count; ++i)
                    if (nearby[i].attachedRigidbody != body) nearby[obstacles++] = nearby[i];
                if (obstacles == 0) return true;
                Vector3 axis;
                float angle;
                (upright * Quaternion.Inverse(body.rotation)).ToAngleAxis(out angle, out axis);
                if (angle > 180f) angle -= 360f;
                return ClearArc(body, parts, target, axis, angle, obstacles) ||
                    ClearArc(body, parts, target, axis, angle - Math.Sign(angle) * 360f, obstacles);
            }
            finally { Array.Clear(nearby, 0, count); }
        }

        private static bool Solid(Collider part, Rigidbody body)
        {
            return part.enabled && !part.isTrigger && part.attachedRigidbody == body;
        }

        private static bool ClearArc(Rigidbody body, Collider[] parts, Vector3 target, Vector3 axis, float angle, int count)
        {
            int steps = (int)Math.Ceiling(Math.Abs(angle) / 4f);
            for (int step = steps; step > 0; --step)
            {
                float t = (float)step / steps;
                var turn = Quaternion.AngleAxis(angle * t, axis);
                var center = Vector3.Lerp(body.position, target, t);
                foreach (var part in parts)
                {
                    if (!Solid(part, body)) continue;
                    var pos = center + turn * (part.transform.position - body.position);
                    if (Overlaps(part, pos, turn * part.transform.rotation, count)) return false;
                }
            }
            return steps > 0;
        }

        private static bool Overlaps(Collider part, Vector3 pos, Quaternion rotation, int count)
        {
            for (int i = 0; i < count; ++i)
            {
                var other = nearby[i];
                if (Physics.GetIgnoreLayerCollision(part.gameObject.layer, other.gameObject.layer)) continue;
                Vector3 direction;
                float distance;
                if (Physics.ComputePenetration(part, pos, rotation, other, other.transform.position,
                    other.transform.rotation, out direction, out distance)) return true;
            }
            return false;
        }
    }
}
