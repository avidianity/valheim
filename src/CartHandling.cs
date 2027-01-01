using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class CartHandling
    {
        private static readonly int cart = "Cart".GetStableHashCode();

        [HarmonyPostfix, HarmonyPatch(typeof(Vagon), "Awake")]
        private static void Setup(Vagon __instance, ZNetView ___m_nview, Rigidbody ___m_body)
        {
            if (!FeatureHandshake.CartHandlingAllowed || !___m_nview || !___m_nview.IsValid() ||
                ___m_nview.GetZDO().GetPrefab() != cart || __instance.GetComponent<CartAxle>()) return;

            var wheels = __instance.m_wheels;
            if (!Supported(___m_body, wheels))
            {
                Diagnostics.Count(DiagEvent.CartUnsupported);
                return;
            }

            __instance.gameObject.AddComponent<CartAxle>().Initialize(__instance, ___m_nview, ___m_body, wheels);
            var center = ___m_body.centerOfMass;
            center.y -= 0.12f;
            ___m_body.centerOfMass = center;
            if (___m_body.angularDamping < 0.45f) ___m_body.angularDamping = 0.45f;
            Diagnostics.Count(DiagEvent.CartStabilized);
        }

        private static bool Supported(Rigidbody chassis, Rigidbody[] wheels)
        {
            return chassis && !chassis.isKinematic && wheels != null && wheels.Length == 2 &&
                wheels[0] != wheels[1] && Attached(wheels[0], chassis) && Attached(wheels[1], chassis);
        }

        private static bool Attached(Rigidbody wheel, Rigidbody chassis)
        {
            if (!wheel || wheel == chassis || wheel.isKinematic) return false;
            var joint = wheel.GetComponent<ConfigurableJoint>();
            return joint && joint.connectedBody == chassis;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Vagon), "AttachTo")]
        private static void Hitch(Vagon __instance, ConfigurableJoint ___m_attachJoin, ZNetView ___m_nview)
        {
            if (!___m_attachJoin || !__instance.GetComponent<CartAxle>() ||
                !___m_nview.IsValid() || !___m_nview.IsOwner()) return;

            // Derive from stock values every time. Leave the travel and break force alone.
            var spring = ___m_attachJoin.linearLimitSpring;
            spring.spring = __instance.m_spring * 2.25f;
            spring.damper = __instance.m_springDamping * 1.5f;
            ___m_attachJoin.linearLimitSpring = spring;
            Diagnostics.Count(DiagEvent.CartHitch);
        }

        private struct LiftState
        {
            internal bool Entered;
            internal float Y;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Floating), "TerrainCheck")]
        private static void BeforeLift(Floating __instance, out LiftState __state)
        {
            __state = FeatureHandshake.CartHandlingAllowed
                ? new LiftState { Entered = true, Y = __instance.transform.position.y }
                : default(LiftState);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Floating), "TerrainCheck")]
        private static void AfterLift(Floating __instance, LiftState __state)
        {
            // Vanilla only lifts when buried by over a metre, to one metre above ground.
            if (!__state.Entered || !FeatureHandshake.CartHandlingAllowed ||
                !(__instance.transform.position.y - __state.Y >= 2f)) return;
            var axle = __instance.GetComponent<CartAxle>();
            if (axle) axle.Recover(__instance.transform.position);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Vagon), "SetMass")]
        private static void ScaleMass(Vagon __instance, ref float mass)
        {
            var axle = __instance.GetComponent<CartAxle>();
            if (axle) mass = axle.ScaleMass(mass);
        }
    }

    // Run after the network transform has applied its pose. Only loaded vanilla
    // carts pay this cost. Dynamic wheels keep their native joints and rolling audio.
    [DefaultExecutionOrder(1000)]
    internal sealed class CartAxle : MonoBehaviour
    {
        private const float MinHelperRange = 0.75f;
        private const float MaxHelperRange = 3.0f;
        private const float VerticalRange = 1.8f;

        private Vagon wagon;
        private ZNetView view;
        private Rigidbody chassis;
        private Wheel left, right;
        private bool remote;
        private float baseMass;
        private int haulers = 1;

        private sealed class Wheel
        {
            internal readonly Rigidbody Body;
            private readonly Vector3 offset;
            private readonly bool gravity;

            internal Wheel(Rigidbody body, Rigidbody root)
            {
                Body = body;
                offset = Quaternion.Inverse(root.rotation) * (body.position - root.position);
                gravity = body.useGravity;
            }

            internal void Follow(bool follow)
            {
                if (Body) Body.useGravity = !follow && gravity;
            }

            internal bool Align(Rigidbody root, bool force)
            {
                var target = root.position + root.rotation * offset;
                if (!force && (Body.position - target).sqrMagnitude < 0.01f) return false;
                Body.position = target;
                Body.linearVelocity = root.GetPointVelocity(target);
                return true;
            }
        }

        internal void Initialize(Vagon cart, ZNetView net, Rigidbody body, Rigidbody[] wheels)
        {
            wagon = cart;
            view = net;
            chassis = body;
            left = new Wheel(wheels[0], body);
            right = new Wheel(wheels[1], body);
        }

        internal float ScaleMass(float mass)
        {
            baseMass = mass;
            return FeatureHandshake.CartHandlingAllowed ? mass / haulers : mass;
        }

        private bool DynamicBodies()
        {
            return chassis && left.Body && right.Body &&
                !chassis.isKinematic && !left.Body.isKinematic && !right.Body.isKinematic;
        }

        private void FixedUpdate()
        {
            if (!view || !view.IsValid()) { Release(); return; }
            bool owner = view.IsOwner();
            if (!DynamicBodies()) { Release(); return; }
            if (owner)
            {
                if (remote)
                {
                    Release();
                    Align(true);
                    Diagnostics.Count(DiagEvent.CartHandoff);
                }
                UpdateHaulers();
                return;
            }

            if (!remote)
            {
                remote = true;
                haulers = 1;
                left.Follow(true);
                right.Follow(true);
            }
            if (Align(false)) Diagnostics.Count(DiagEvent.CartWheelCorrection);
        }

        private void UpdateHaulers()
        {
            int next = CountHaulers();
            if (next == haulers) return;
            haulers = next;
            if (baseMass <= 0f) return;
            float perBody = baseMass / (3f * haulers);
            chassis.mass = left.Body.mass = right.Body.mass = perBody;
        }

        private int CountHaulers()
        {
            if (!FeatureHandshake.CartHandlingAllowed || !wagon || !wagon.IsAttached()) return 1;
            var players = Player.GetAllPlayers();
            if (players == null) return 1;
            int count = 1;
            for (int i = 0; i < players.Count; i++)
            {
                if (IsHelper(players[i])) count++;
            }
            return count;
        }

        private bool IsHelper(Player player)
        {
            if (!player || player.IsDead() || player.IsTeleporting() || player.IsSwimming() ||
                player.IsAttached() || wagon.IsAttached(player)) return false;
            var delta = chassis.position - player.transform.position;
            if (Mathf.Abs(delta.y) > VerticalRange) return false;
            delta.y = 0f;
            float sq = delta.sqrMagnitude;
            return sq >= MinHelperRange * MinHelperRange && sq <= MaxHelperRange * MaxHelperRange;
        }

        private bool Align(bool force)
        {
            // Both wheels must be checked even when the first one moved.
            return left.Align(chassis, force) | right.Align(chassis, force);
        }

        internal void Recover(Vector3 target)
        {
            if (!view || !view.IsValid() || !view.IsOwner() || !DynamicBodies()) return;
            Release();
            chassis.position = target;
            chassis.linearVelocity = chassis.angularVelocity = Vector3.zero;
            left.Body.angularVelocity = right.Body.angularVelocity = Vector3.zero;
            Align(true);
            Diagnostics.Count(DiagEvent.CartRecovered);
        }

        private void Release()
        {
            haulers = 1;
            if (!remote) return;
            left.Follow(false);
            right.Follow(false);
            remote = false;
        }

        private void OnDisable() { Release(); }
    }
}
