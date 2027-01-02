using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class BoatPhysics
    {
        private const float Delay = 3f;
        private const float MaxObstructedSeconds = 60f;
        private const float TiltLimit = 0.81915205f; // cos(35 degrees)
        private const float CapsizeRearmY = 0.35f;
        private static readonly ConditionalWeakTable<Ship, Rescue> states = new ConditionalWeakTable<Ship, Rescue>();
        private static readonly Collider[] nearby = new Collider[128];
        // Main-thread scratch space. Snapshot transforms once for both arcs.
        private static readonly List<Collider> parts = new List<Collider>(32);
        private static readonly List<Shape> hull = new List<Shape>(32);
        private static readonly List<Shape> obstacles = new List<Shape>(128);

        private struct Shape
        {
            internal readonly Collider Collider;
            internal readonly Vector3 Position, Center;
            internal readonly float Radius;
            internal readonly Quaternion Rotation;
            internal readonly int Layer;

            internal Shape(Collider collider, Vector3 origin)
            {
                Collider = collider;
                var transform = collider.transform;
                var bounds = collider.bounds;
                Center = bounds.center - origin;
                Radius = bounds.extents.magnitude;
                Position = transform.position - origin;
                Rotation = transform.rotation;
                Layer = collider.gameObject.layer;
            }
        }

        private sealed class Rescue
        {
            internal double LastStep, Retry;
            internal float Inverted, ObstructedAt;
            internal int Kind, BlockReason;
            internal bool Blocked, Yielded, Failed, CapsizeLogged;
            internal WaterVolume Water;
        }

        private static int BoatKind(string prefab)
        {
            switch (prefab)
            {
                case "Raft": return 1;
                case "Karve": return 2;
                case "VikingShip": return 3;
                case "VikingShip_Ashlands": return 4;
                default: return 0;
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Ship), "Awake")]
        private static void Register(Ship __instance, ZNetView ___m_nview)
        {
            if (!FeatureHandshake.BoatHandlingAllowed || !___m_nview || !___m_nview.IsValid()) return;
            int kind = BoatKind(Utils.GetPrefabName(__instance.gameObject));
            if (kind > 0) states.Add(__instance, new Rescue { Kind = kind });
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static int MeasureDepthCm(Rigidbody body)
        {
            WaterVolume volume = null;
            float water = Floating.GetWaterLevel(body.position, ref volume);
            float y = body.position.y;
            if (water <= -9000f || !IsFinite(water) || !IsFinite(y)) return 0;
            return (int)Mathf.Clamp((water - y) * 100f, -100000f, 100000f);
        }

        private static int MeasureSpeedCm(Rigidbody body)
        {
            float speed = body.linearVelocity.magnitude;
            return IsFinite(speed) ? (int)Mathf.Clamp(speed * 100f, 0f, 100000f) : 0;
        }

        private static int DestroyedFlags(Ship ship, Ship.Speed speed, bool ashlandsReady, GameObject ashEffects,
            Rigidbody body)
        {
            int flags = (ship.HasPlayerOnboard() ? 1 : 0) |
                (speed != Ship.Speed.Stop ? 4 : 0) |
                (!ashlandsReady && ashEffects && ashEffects.activeSelf ? 8 : 0);
            if (body && (body.rotation * Vector3.up).y < 0f) flags |= 2;
            return flags;
        }

        private static void SafeMeasure(Rigidbody body, out int depthCm, out int speedCm)
        {
            depthCm = 0;
            speedCm = 0;
            if (!body) return;
            try
            {
                speedCm = MeasureSpeedCm(body);
                depthCm = MeasureDepthCm(body);
            }
            catch (Exception) { depthCm = 0; }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Ship), "OnDestroyed")]
        private static void RecordDestroyed(Ship __instance, ZNetView ___m_nview, Rigidbody ___m_body,
            Ship.Speed ___m_speed, bool ___m_ashlandsReady, GameObject ___m_ashdamageEffects)
        {
            if (!___m_nview || !___m_nview.IsValid() || !___m_nview.IsOwner()) return;
            int kind = BoatKind(Utils.GetPrefabName(__instance.gameObject));
            int flags = DestroyedFlags(__instance, ___m_speed, ___m_ashlandsReady, ___m_ashdamageEffects, ___m_body);
            Rescue state;
            if (states.TryGetValue(__instance, out state))
            {
                if (state.Blocked) flags |= 16;
                if (state.Failed) flags |= 32;
            }
            int depthCm, speedCm;
            SafeMeasure(___m_body, out depthCm, out speedCm);
            Diagnostics.Event(DiagEvent.BoatDestroyed, kind, flags, depthCm, speedCm);
        }

        private static bool YieldObstructed(Ship ship, Rescue state)
        {
            return state.Blocked && state.ObstructedAt > 0f &&
                state.Inverted - state.ObstructedAt >= MaxObstructedSeconds &&
                !ship.HasPlayerOnboard();
        }

        private static bool HandleUpsideDown(Ship ship, float dt, ZNetView view, Rigidbody body, Rescue state,
            ref Ship.Speed speed, ref float rudder, ref float upsideTimer)
        {
            if (state.ObstructedAt > 0f && ship.HasPlayerOnboard())
            {
                state.ObstructedAt = 0f;
                state.Yielded = false;
            }
            if (RescueReady(ship, body, state, dt))
            {
                int depthCm = MeasureDepthCm(body);
                if (Recover(ship, body, view, state))
                {
                    int invertedMs = (int)Math.Round(state.Inverted * 1000f);
                    speed = Ship.Speed.Stop;
                    rudder = 0f;
                    Reset(state);
                    state.CapsizeLogged = false;
                    Diagnostics.Event(DiagEvent.BoatRecovered, state.Kind, invertedMs, depthCm, 0);
                }
            }
            if (YieldObstructed(ship, state))
            {
                if (!state.Yielded)
                {
                    state.Yielded = true;
                    Diagnostics.Event(DiagEvent.BoatObstructed, state.Kind, 6,
                        MeasureDepthCm(body), (int)Math.Round(state.Inverted));
                }
                return true;
            }
            upsideTimer = 0f;
            return false;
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
                if (!CanSimulate(___m_nview, ___m_body)) { Reset(state); return true; }
                var up = ___m_body.rotation * Vector3.up;
                if (!(up.sqrMagnitude > 0.5f)) { Reset(state); return true; }
                if (up.y >= 0f)
                {
                    Reset(state);
                    if (up.y >= CapsizeRearmY) state.CapsizeLogged = false;
                    Stabilize(___m_body, up, state);
                    return true;
                }
                return HandleUpsideDown(__instance, __0, ___m_nview, ___m_body, state,
                    ref ___m_speed, ref ___m_rudderValue, ref ___m_upsideDownDmgTimer);
            }
            catch (Exception error)
            {
                ReportFailure(state, ___m_body, error);
                return true;
            }
        }

        private static void ReportFailure(Rescue state, Rigidbody body, Exception error)
        {
            state.Failed = true;
            Plugin.Log.LogError(error);
            int depthCm, speedCm;
            SafeMeasure(body, out depthCm, out speedCm);
            Diagnostics.Event(DiagEvent.BoatPhysicsFailure, state.Kind, state.Inverted > 0f ? 1 : 0,
                depthCm, speedCm);
        }

        private static bool CanSimulate(ZNetView view, Rigidbody body)
        {
            return view && view.IsValid() && view.IsOwner() && body && !body.isKinematic;
        }

        private static void Reset(Rescue state)
        {
            state.Inverted = 0f;
            state.ObstructedAt = 0f;
            state.Retry = 0d;
            state.Blocked = false;
            state.BlockReason = 0;
            state.Yielded = false;
        }

        private static bool RescueReady(Ship ship, Rigidbody body, Rescue state, float dt)
        {
            // A gap in owner updates must not count as time spent capsized.
            // A float clock jumps by 31.25 ms after ~3 days of server uptime.
            double now = Time.fixedTimeAsDouble;
            if (now - state.LastStep > 1.5f * dt) Reset(state);
            state.LastStep = now;
            if (!state.CapsizeLogged)
            {
                state.CapsizeLogged = true;
                Diagnostics.Event(DiagEvent.BoatCapsized, state.Kind, ship.HasPlayerOnboard() ? 1 : 0,
                    MeasureDepthCm(body), MeasureSpeedCm(body));
            }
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
            long start = Diagnostics.StartTimer();
            try { return TryRecover(ship, body, view, state); }
            finally { Diagnostics.Elapsed(DiagEvent.BoatRecoveryTiming, start); }
        }

        private static bool TryRecover(Ship ship, Rigidbody body, ZNetView view, Rescue state)
        {
            if (ship.HasPlayerOnboard()) return Blocked(body, state, 1);
            WaterVolume volume = null;
            float water = Floating.GetWaterLevel(body.position, ref volume);
            float depth = water - body.position.y;
            if (!(depth >= -3f && depth <= 3f)) return Blocked(body, state, 2);
            var target = body.position + Vector3.up * Mathf.Clamp(depth + 0.25f, 0f, 1.25f);
            var heading = Vector3.ProjectOnPlane(body.rotation * Vector3.forward, Vector3.up);
            if (!(heading.sqrMagnitude >= 0.0001f)) return Blocked(body, state, 3);
            var upright = Quaternion.LookRotation(heading, Vector3.up);
            int clearFail;
            if (!Clear(body, target, upright, out clearFail) || !view.IsOwner())
                return Blocked(body, state, clearFail != 0 ? clearFail : 4);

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

        private static bool Blocked(Rigidbody body, Rescue state, int reason)
        {
            if (reason == 1) state.ObstructedAt = 0f;
            else if (state.ObstructedAt == 0f) state.ObstructedAt = state.Inverted;
            state.Blocked = true;
            if (state.BlockReason != reason)
            {
                state.BlockReason = reason;
                Diagnostics.Event(DiagEvent.BoatObstructed, state.Kind, reason,
                    MeasureDepthCm(body), (int)Math.Round(state.Inverted));
            }
            return false;
        }

        private static int HullLayerMask()
        {
            int mask = 0;
            for (int i = 0; i < hull.Count; ++i)
            {
                int layer = hull[i].Layer;
                for (int other = 0; other < 32; ++other)
                    if (!Physics.GetIgnoreLayerCollision(layer, other)) mask |= 1 << other;
            }
            return mask;
        }

        private static float CollectHullRadius(Rigidbody body, Vector3 origin)
        {
            body.GetComponentsInChildren<Collider>(false, parts);
            float radius = 0f;
            foreach (var part in parts)
            {
                if (!Solid(part, body)) continue;
                var shape = new Shape(part, origin);
                hull.Add(shape);
                radius = Math.Max(radius, shape.Center.magnitude + shape.Radius);
            }
            return radius;
        }

        private static bool HasClearRoll(Rigidbody body, Vector3 origin, Vector3 target, Quaternion upright)
        {
            Vector3 axis;
            float angle;
            (upright * Quaternion.Inverse(body.rotation)).ToAngleAxis(out angle, out axis);
            if (angle > 180f) angle -= 360f;
            return ClearArc(origin, target, axis, angle) ||
                ClearArc(origin, target, axis, angle - Math.Sign(angle) * 360f);
        }

        // Test hypothetical poses without rotating any live collider. Only
        // inverted boats pay for the geometry queries, at most once a second.
        private static bool Clear(Rigidbody body, Vector3 target, Quaternion upright, out int reason)
        {
            reason = 4;
            try
            {
                var origin = body.position;
                float radius = CollectHullRadius(body, origin);
                if (!(radius > 0f)) return false;
                int count = Physics.OverlapSphereNonAlloc(origin, radius + 1.3f, nearby, HullLayerMask(), QueryTriggerInteraction.Ignore);
                if (count == nearby.Length)
                {
                    reason = 5;
                    Diagnostics.Count(DiagEvent.BoatQueryFull);
                    return false;
                }
                for (int i = 0; i < count; ++i)
                    if (nearby[i].attachedRigidbody != body) obstacles.Add(new Shape(nearby[i], Vector3.zero));
                bool ok = obstacles.Count == 0 || HasClearRoll(body, origin, target, upright);
                if (ok) reason = 0;
                return ok;
            }
            finally
            {
                parts.Clear();
                hull.Clear();
                obstacles.Clear();
                Array.Clear(nearby, 0, nearby.Length);
            }
        }

        private static bool Solid(Collider part, Rigidbody body)
        {
            return part.enabled && !part.isTrigger && part.attachedRigidbody == body;
        }

        private static bool ClearArc(Vector3 origin, Vector3 target, Vector3 axis, float angle)
        {
            int steps = (int)Math.Ceiling(Math.Abs(angle) / 4f);
            for (int step = steps; step > 0; --step)
            {
                float t = (float)step / steps;
                var turn = Quaternion.AngleAxis(angle * t, axis);
                var center = Vector3.Lerp(origin, target, t);
                foreach (var part in hull)
                {
                    if (Overlaps(part, center, turn)) return false;
                }
            }
            return steps > 0;
        }

        private static bool Overlaps(Shape part, Vector3 origin, Quaternion turn)
        {
            var center = origin + turn * part.Center;
            var pos = origin + turn * part.Position;
            var rotation = turn * part.Rotation;
            foreach (var other in obstacles)
            {
                // The bounds diagonal encloses the collider at every rotation.
                // Leave a margin for transform precision near the world edge.
                float reach = part.Radius + other.Radius + 0.05f;
                if ((center - other.Center).sqrMagnitude > reach * reach) continue;
                if (Physics.GetIgnoreLayerCollision(part.Layer, other.Layer)) continue;
                Vector3 direction;
                float distance;
                if (Physics.ComputePenetration(part.Collider, pos, rotation, other.Collider, other.Position,
                    other.Rotation, out direction, out distance)) return true;
            }
            return false;
        }
    }
}
