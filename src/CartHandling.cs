using System;
using System.Collections.Generic;
using System.Reflection.Emit;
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
            int reason = UnsupportedReason(___m_body, wheels);
            if (reason != 0)
            {
                Diagnostics.Event(DiagEvent.CartUnsupported, reason, wheels != null ? wheels.Length : 0, 0, 0);
                return;
            }

            __instance.gameObject.AddComponent<CartAxle>().Initialize(__instance, ___m_nview, ___m_body, wheels);
            var center = ___m_body.centerOfMass;
            center.y -= 0.12f;
            ___m_body.centerOfMass = center;
            if (___m_body.angularDamping < 0.45f) ___m_body.angularDamping = 0.45f;
            Diagnostics.Count(DiagEvent.CartStabilized);
        }

        private static int UnsupportedReason(Rigidbody chassis, Rigidbody[] wheels)
        {
            if (!chassis || chassis.isKinematic) return 1;
            if (wheels == null || wheels.Length != 2) return 2;
            if (wheels[0] == wheels[1]) return 3;
            int left = WheelFailure(wheels[0], chassis);
            return left != 0 ? left : WheelFailure(wheels[1], chassis);
        }

        private static int WheelFailure(Rigidbody wheel, Rigidbody chassis)
        {
            if (!wheel || wheel == chassis || wheel.isKinematic) return 4;
            var joint = wheel.GetComponent<ConfigurableJoint>();
            return joint && joint.connectedBody == chassis ? 0 : 5;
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

        [HarmonyPrefix, HarmonyPatch(typeof(Vagon), "Detach")]
        private static void RecordDetach(Vagon __instance, ConfigurableJoint ___m_attachJoin,
            GameObject ___m_attachedObject, ZNetView ___m_nview)
        {
            if ((!___m_attachJoin && !___m_attachedObject) ||
                !___m_nview || !___m_nview.IsValid() || !___m_nview.IsOwner()) return;
            var axle = __instance.GetComponent<CartAxle>();
            if (axle) axle.RecordDetach((bool)___m_attachJoin);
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
            float lift = __instance.transform.position.y - __state.Y;
            if (!__state.Entered || !FeatureHandshake.CartHandlingAllowed || !(lift >= 1.9f)) return;
            var axle = __instance.GetComponent<CartAxle>();
            if (axle) axle.Recover(__instance.transform.position, lift);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Vagon), "SetMass")]
        private static void ScaleMass(Vagon __instance, ref float mass)
        {
            var axle = __instance.GetComponent<CartAxle>();
            if (axle) mass = axle.ScaleMass(mass);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Container), "Load")]
        private static void RefreshCartMassOnLoad(Container __instance, bool __result)
        {
            if (__result) RefreshCartMass(__instance);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Container), "Save")]
        private static void RefreshCartMassOnSave(Container __instance)
        {
            RefreshCartMass(__instance);
        }

        private static void RefreshCartMass(Container container)
        {
            if (!container || !container.m_wagon) return;
            var axle = container.m_wagon.GetComponent<CartAxle>();
            if (axle) axle.RefreshMass();
        }
    }

    // Run after the network transform has applied its pose. Only loaded vanilla
    // carts pay this cost. Dynamic wheels keep their native joints and rolling audio.
    [DefaultExecutionOrder(1000)]
    internal sealed class CartAxle : MonoBehaviour
    {
        private const float MinHelperRange = 1.15f;
        private const float EnterHelperRange = 3.0f;
        private const float ExitHelperRange = 3.35f;
        private const float VerticalRange = 1.8f;
        private const double AssistLogCooldown = 2.0d;
        private static readonly Func<Vagon, ConfigurableJoint> AttachJoin =
            MakeGetter<Vagon, ConfigurableJoint>("m_attachJoin");
        private static readonly Func<Character, Animator> CharacterAnimator =
            MakeGetter<Character, Animator>("m_animator");

        private static Func<T, TField> MakeGetter<T, TField>(string name)
        {
            var field = AccessTools.Field(typeof(T), name);
            if (field == null) return _ => default(TField);
            var method = new DynamicMethod("get_" + name, typeof(TField), new[] { typeof(T) }, typeof(T), true);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ret);
            return (Func<T, TField>)method.CreateDelegate(typeof(Func<T, TField>));
        }
        private static readonly int EncumberedHash = Animator.StringToHash("encumbered");
        private static readonly int AttachMastHash = Animator.StringToHash("attach_mast");
        private static readonly int AttachDragonHash = Animator.StringToHash("attach_dragon");

        private readonly HashSet<Player> helpers = new HashSet<Player>();
        private readonly List<Player> scratch = new List<Player>();
        private Vagon wagon;
        private ZNetView view;
        private Rigidbody chassis;
        private Wheel left, right;
        private bool remote;
        private float baseMass;
        private int haulers = 1;
        private int lastLoggedHaulers = 1;
        private double lastAssistLog = double.NegativeInfinity;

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
            if (mass > 0f) baseMass = mass;
            return FeatureHandshake.CartHandlingAllowed ? mass / haulers : mass;
        }

        internal void RefreshMass()
        {
            float stock = StockMass();
            if (!(stock > 0f)) return;
            baseMass = stock;
            if (view && view.IsValid() && view.IsOwner() && DynamicBodies())
            {
                float perBody = baseMass / (3f * haulers);
                chassis.mass = left.Body.mass = right.Body.mass = perBody;
            }
        }

        private float StockMass()
        {
            if (!wagon) return 0f;
            float cargo = wagon.m_container && wagon.m_container.GetInventory() != null
                ? wagon.m_container.GetInventory().GetTotalWeight() : 0f;
            return wagon.m_baseMass + cargo * wagon.m_itemWeightMassFactor;
        }

        private Rigidbody PullerBody()
        {
            if (!wagon) return null;
            var joint = AttachJoin(wagon);
            return joint ? joint.connectedBody : null;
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
                    baseMass = 0f;
                    RefreshMass();
                    Align(true);
                    Diagnostics.Count(DiagEvent.CartHandoff);
                }
                UpdateHaulers();
                return;
            }

            if (!remote)
            {
                RestoreMass();
                remote = true;
                left.Follow(true);
                right.Follow(true);
            }
            if (Align(false)) Diagnostics.Count(DiagEvent.CartWheelCorrection);
        }

        private void UpdateHaulers()
        {
            if (baseMass <= 0f)
            {
                float stock = StockMass();
                if (stock > 0f) baseMass = stock;
            }
            int next = CountHaulers();
            if (next != haulers)
            {
                haulers = next;
                ApplyHaulerMass();
            }
            LogAssistIfDue();
        }

        private void ApplyHaulerMass()
        {
            if (baseMass <= 0f) return;
            float perBody = baseMass / (3f * haulers);
            chassis.mass = left.Body.mass = right.Body.mass = perBody;
        }

        private void LogAssistIfDue()
        {
            if (haulers == lastLoggedHaulers) return;
            double now = Time.fixedTimeAsDouble;
            if (now - lastAssistLog < AssistLogCooldown) return;
            int prev = lastLoggedHaulers;
            lastLoggedHaulers = haulers;
            lastAssistLog = now;
            Diagnostics.Event(DiagEvent.CartCoopAssist, prev, haulers, (int)baseMass,
                (int)Math.Round(baseMass / haulers));
        }

        private int CountHaulers()
        {
            var puller = FeatureHandshake.CartHandlingAllowed ? PullerBody() : null;
            if (!puller)
            {
                helpers.Clear();
                return 1;
            }
            var players = Player.GetAllPlayers();
            if (players == null)
            {
                helpers.Clear();
                return 1;
            }
            scratch.Clear();
            var pullerObj = puller.gameObject;
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (IsHelper(p, pullerObj, helpers.Contains(p))) scratch.Add(p);
            }
            helpers.Clear();
            for (int i = 0; i < scratch.Count; i++) helpers.Add(scratch[i]);
            return 1 + helpers.Count;
        }

        private static bool IsBusyRemote(Player player)
        {
            if (player.IsEncumbered() || player.InBed()) return true;
            var anim = CharacterAnimator(player);
            return anim && (anim.GetBool(EncumberedHash) ||
                anim.GetBool(AttachMastHash) || anim.GetBool(AttachDragonHash));
        }

        private static bool IsUnavailable(Player player)
        {
            return player.IsDead() || player.IsTeleporting() || player.IsSwimming() ||
                player.IsAttached() || player.InEmote() || player.IsSitting() || IsBusyRemote(player);
        }

        private bool IsHelper(Player player, GameObject pullerObj, bool alreadyHelping)
        {
            if (!player || player.gameObject == pullerObj || IsUnavailable(player)) return false;
            var delta = chassis.position - player.transform.position;
            if (Mathf.Abs(delta.y) > VerticalRange) return false;
            delta.y = 0f;
            float sq = delta.sqrMagnitude;
            float maxRange = alreadyHelping ? ExitHelperRange : EnterHelperRange;
            return sq >= MinHelperRange * MinHelperRange && sq <= maxRange * maxRange;
        }

        private bool Align(bool force)
        {
            // Both wheels must be checked even when the first one moved.
            return left.Align(chassis, force) | right.Align(chassis, force);
        }

        internal void Recover(Vector3 target, float lift)
        {
            if (!view || !view.IsValid() || !view.IsOwner() || !DynamicBodies()) return;
            ReleaseRemote();
            chassis.position = target;
            chassis.linearVelocity = chassis.angularVelocity = Vector3.zero;
            left.Body.angularVelocity = right.Body.angularVelocity = Vector3.zero;
            Align(true);
            int liftCm = (int)Math.Round(Mathf.Clamp(lift * 100f, 0f, 100000f));
            Diagnostics.Event(DiagEvent.CartRecovered, liftCm, (int)baseMass, haulers, 0);
        }

        internal void RecordDetach(bool hasJoint)
        {
            float speed = chassis ? chassis.linearVelocity.magnitude : 0f;
            int speedCm = !float.IsNaN(speed) && !float.IsInfinity(speed)
                ? (int)Math.Round(Mathf.Clamp(speed * 100f, 0f, 100000f)) : 0;
            Diagnostics.Event(DiagEvent.CartDetach, hasJoint ? 1 : 2, (int)baseMass, haulers, speedCm);
        }

        private void RestoreMass()
        {
            helpers.Clear();
            lastLoggedHaulers = 1;
            if (haulers <= 1) return;
            haulers = 1;
            if (baseMass > 0f && DynamicBodies())
            {
                float perBody = baseMass / 3f;
                chassis.mass = left.Body.mass = right.Body.mass = perBody;
            }
        }

        private void ReleaseRemote()
        {
            if (!remote) return;
            left.Follow(false);
            right.Follow(false);
            remote = false;
        }

        private void Release()
        {
            RestoreMass();
            ReleaseRemote();
        }

        private void OnDisable() { Release(); }
    }
}
