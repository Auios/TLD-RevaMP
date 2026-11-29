using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace TLDRevamp.Net
{
    /// The step's last script (after Runner.FixedUpdate has steered the copies and claimed cargo): what it notes is what
    /// the physics step starts from. Its coroutine runs right after the step and its collision callbacks.
    [DefaultExecutionOrder(32000)]
    internal sealed class LaunchGuardRunner : MonoBehaviour
    {
        private static readonly WaitForFixedUpdate AfterStep = new WaitForFixedUpdate();
        private void OnEnable() => StartCoroutine(Steps());
        private void FixedUpdate()
        {
            try { Entities.LaunchGuardBefore(); } catch (System.Exception e) { Entities.LaunchGuardFault(e); }
        }
        private IEnumerator Steps()
        {
            while (true)
            {
                yield return AfterStep;
                try { Entities.LaunchGuardAfter(); } catch (System.Exception e) { Entities.LaunchGuardFault(e); }
            }
        }
    }

    /// Playtest (2026-11-29): "the net code sometimes just bricks" — one bad physics step, most often when another player's
    /// car bumps yours, and the whole car with everything in it goes flying. A friend crashing into you should cost a few
    /// parts (the game's crash roll), not the car and its cargo.
    ///
    /// Where such a step comes from (Entities.Physical, Cargo, PoseInterpolator):
    ///  - A copy near a car simulated here is a real body (a physical copy), but the loose things in it stayed kinematic
    ///    copies: unmovable, at their owner's pose. Bumped, the car was pushed into its own cargo, which gave nowhere, and
    ///    the solver threw it out of the squeeze, mostly upward. The same for a car taken over for a crash
    ///    (CrashAuthority) until its cargo was claimed (one round trip, or the next 0.5 s scan). Now that cargo has no
    ///    collisions while its car is simulated here (CopyCargoScan), and when it is claimed with the car it starts
    ///    where it lies in that car, not where its owner last had it in the world (CargoKeptInCar).
    ///  - The physical copy's servo took the shown pose's change per step as the path's velocity, corrections and clock
    ///    steps included: a car's mass beside ours, set to tens of m/s in one step (EntityPhysics.ServoPathBound).
    ///  - A rest snap put the copy inside the car it had bumped, and the two popped apart at the game's 10 m/s
    ///    depenetration (EntityPhysics.RestSnapsDeferred, CopyDepenetrationMps).
    ///  - A kinematic copy driven faster than its owner says it moves sweeps whatever is in its way with infinite mass
    ///    (CopySweepBound: it is put there instead), and a body handed over got the owner's last velocity unchecked (SaneVel).
    ///
    /// And whatever is left: in a session, a car simulated here, or a loose thing simulated here lying in or on a car, may
    /// not gain more speed in one physics step than the cars around it could give it (their speeds as simulated here, or as their owners report
    /// them: never a glitching copy's) — LaunchMinGainMps at least, and only beyond the fastest of them plus
    /// LaunchSlackMps (twice that for loose things: a light thing hit by a car can leave at twice its speed). The rest of
    /// that step's change is taken back, its velocity and the distance it moved with it. Near an explosion it is left
    /// alone, and loose things right after a gunshot. A crash keeps its real speeds, so the game's own crash damage (DamageStuff, from the car's change of speed)
    /// still takes its parts. Bridge `mp physical` shows the counts and the last one held; the log keeps the first 30.
    /// A/B: LaunchGuardOn false = before.
    public static partial class Entities
    {
        public static bool LaunchGuardOn = true;
        public static float CargoBoxMarginM = 0.3f, LaunchShotS = 0.5f;
        private static float _shotUntil = -10f;
        public static float LaunchMinGainMps = 10f, LaunchSlackMps = 4f, LaunchItemFactor = 2f, LaunchNearM = 15f, LaunchSpinGain = 10f, LaunchBlastS = 1.5f;
        public static long LaunchesHeld, LaunchSpinsHeld, LaunchBlastSkips, LaunchFaults;
        public static float LaunchTopMps;
        public static string LaunchLast = "";
        private static float _launchListAt = -10f;
        private static int _launchLogs;

        private struct Guarded { public Rigidbody Rb; public Ent E; public bool Vehicle, Has; public Vector3 V, W; }
        private struct Partner { public Ent E; public Rigidbody Rb; public float Trusted; public Vector3 At; }
        private struct BlastZone { public Vector3 At; public float R2, Until; }
        private static readonly List<Guarded> _guarded = new List<Guarded>();
        private static readonly List<Partner> _partners = new List<Partner>();
        private static readonly List<BlastZone> _blasts = new List<BlastZone>();

        internal static void LaunchGuardReset()
        {
            _guarded.Clear(); _partners.Clear(); _blasts.Clear(); _launchListAt = -10f;
        }

        internal static void LaunchGuardFault(System.Exception e)
        {
            if (LaunchFaults++ < 5) Plugin.Log.LogError("launch guard: " + e);
        }

        /// An explosion here (explosionscript.Explode, ours or replayed): what it throws is the game's doing.
        internal static void LaunchBlast(Vector3 at, float radius)
        {
            float r = Mathf.Max(radius, 5f) * 2f + 10f;
            _blasts.Add(new BlastZone { At = at, R2 = r * r, Until = Time.time + LaunchBlastS });
        }

        /// A gun went off here (weaponscript.Shot, Entities.ShotFx): a shot pushes what it hits with one impulse — a can in a
        /// pickup's bed may fly. Loose things are left alone for LaunchShotS.
        internal static void LaunchShot() => _shotUntil = Time.time + LaunchShotS;

        private static bool InBlast(Vector3 p)
        {
            foreach (var b in _blasts) if ((b.At - p).sqrMagnitude < b.R2) return true;
            return false;
        }

        private static Rigidbody BodyOf(Ent e)
        {
            if (e.Root == null) return null;
            if (e.Root.car != null && e.Root.car.RB != null) return e.Root.car.RB;
            return e.Root.GetComponent<Rigidbody>();
        }

        /// The velocity a body handed to this machine starts with: its owner's last word, within what the game lets it
        /// have (the car speed cap for a car, the interpolator's cap for anything else).
        internal static Vector3 SaneVel(Ent e)
        {
            var m = mainscript.s;
            float cap = e.Root != null && e.Root.car != null && m != null && m.maxCarVelocity > 1f ? m.maxCarVelocity : 150f;
            if (EntityNumbers.Finite(e.LastVel) && e.LastVel.sqrMagnitude <= cap * cap) return e.LastVel;
            return EntityNumbers.Finite(e.LastVel) ? e.LastVel.normalized * cap : Vector3.zero;
        }

        private static float CarCap()
        {
            var m = mainscript.s;
            return m != null && m.maxCarVelocity > 1f ? m.maxCarVelocity : 70f;
        }

        /// Every car placed here is a partner (its trusted speed); guarded are the cars simulated here and the loose things
        /// simulated here that lie in or on a car (its box grown by CargoBoxMarginM), not in a player's hands.
        private static void RebuildLaunchLists()
        {
            _launchListAt = Time.time;
            _guarded.Clear(); _partners.Clear();
            var pl = mainscript.s != null ? mainscript.s.player : null;
            foreach (var e in Placed())
            {
                if (e.Root == null || e.Root.car == null || e.PartIndex >= 0) continue;
                var rb = BodyOf(e);
                if (rb == null) continue;
                _partners.Add(new Partner { E = e, Rb = rb });
                if (!e.Proxy || e.Physical || e.CrashTaking) _guarded.Add(new Guarded { Rb = rb, E = e, Vehicle = true });
            }
            if (_partners.Count == 0) return;
            foreach (var e in Placed())
            {
                if (e.Proxy || e.Root == null || e.Root.car != null || !EntityCargoInteraction.LooseItem(e)) continue;
                var rb = e.Root.GetComponent<Rigidbody>();
                if (rb == null || rb.isKinematic) continue;
                var p = e.Root.P;
                if (pl != null && p != null && (pl.pickedUp == p || pl.inHandP == p)) continue;   // in our hands: the game moves it
                var at = rb.position;
                foreach (var c in _partners)
                {
                    var car = c.E.Root.car;
                    if ((car.transform.position - at).sqrMagnitude > 225f) continue;   // 15 m: beyond any car's box
                    var b = CarLocalBounds(car);
                    float r = b.extents.magnitude + 1f;
                    if ((car.transform.position - at).sqrMagnitude > r * r) continue;
                    b.Expand(2f * CargoBoxMarginM / Mathf.Max(0.01f, car.transform.lossyScale.x));
                    if (!b.Contains(car.transform.InverseTransformPoint(at))) continue;   // cargo: in or on the car, not beside it
                    _guarded.Add(new Guarded { Rb = rb, E = e });
                    break;
                }
            }
        }

        /// The step's last script: each guarded body's velocity before the step, each car's speed it can be trusted with.
        internal static void LaunchGuardBefore()
        {
            if (!LaunchGuardOn || !InSession) { if (_guarded.Count > 0 || _partners.Count > 0) LaunchGuardReset(); return; }
            if (Time.time - _launchListAt > 0.25f) RebuildLaunchLists();
            for (int i = 0; i < _guarded.Count; i++)
            {
                var g = _guarded[i];
                g.Has = g.Rb != null && !g.Rb.isKinematic;
                if (g.Has) { g.V = g.Rb.velocity; g.W = g.Rb.angularVelocity; }
                _guarded[i] = g;
            }
            for (int i = 0; i < _partners.Count; i++)
            {
                var c = _partners[i];
                if (c.Rb == null || c.E.Root == null) { c.Trusted = 0f; _partners[i] = c; continue; }
                float reported = Mathf.Min(c.E.LastVel.magnitude, CarCap());
                if (!c.Rb.isKinematic && !c.E.Proxy) c.Trusted = c.Rb.velocity.magnitude;   // ours: as simulated here
                else if (!c.Rb.isKinematic && c.E.Physical)
                    c.Trusted = Mathf.Min(c.Rb.velocity.magnitude, Mathf.Max(reported, c.E.Ip != null ? c.E.Ip.SentSpeedNear() : 0f) + LaunchSlackMps);
                else c.Trusted = reported;   // a kinematic copy: what its owner says it does
                c.At = c.Rb.position;
                _partners[i] = c;
            }
        }

        /// Right after the step: what gained more speed than the cars around it can explain gives the excess back.
        internal static void LaunchGuardAfter()
        {
            if (_guarded.Count == 0) return;
            float now = Time.time, dt = Time.fixedDeltaTime;
            for (int i = _blasts.Count - 1; i >= 0; i--) if (now > _blasts[i].Until) _blasts.RemoveAt(i);
            float near2 = LaunchNearM * LaunchNearM, fall = Physics.gravity.magnitude * dt;
            foreach (var g in _guarded)
            {
                if (!g.Has || g.Rb == null || g.Rb.isKinematic) continue;
                var v = g.Rb.velocity;
                float vPre = g.V.magnitude, vPost = v.magnitude;
                var w = g.Rb.angularVelocity;
                bool fast = vPost - vPre > LaunchMinGainMps, spin = (w - g.W).magnitude > LaunchSpinGain && w.magnitude > g.W.magnitude + LaunchSpinGain * 0.5f;
                if (!fast && !spin) continue;
                var p = g.Rb.position;
                if (InBlast(p) || !g.Vehicle && now < _shotUntil) { LaunchBlastSkips++; continue; }
                if (spin)
                {
                    g.Rb.angularVelocity = g.W + Vector3.ClampMagnitude(w - g.W, LaunchSpinGain);
                    LaunchSpinsHeld++;
                }
                if (!fast) continue;
                float partner = 0f; Ent by = null;
                foreach (var c in _partners)
                    if (c.Rb != g.Rb && (c.At - p).sqrMagnitude < near2 && c.Trusted > partner) { partner = c.Trusted; by = c.E; }
                if (!LaunchRules.Hold(g.V, v, partner, g.Vehicle, LaunchMinGainMps, LaunchSlackMps, LaunchItemFactor, fall, out var held, out float allowed)) continue;
                g.Rb.position -= (v - held) * dt;   // the step moved it with the speed it gave: that much is taken back too
                g.Rb.velocity = held;
                LaunchesHeld++;
                if (vPost > LaunchTopMps) LaunchTopMps = vPost;
                string what = g.E.Root != null ? g.E.Root.name : "?";
                LaunchLast = what + " net " + g.E.NetId + ": " + vPre.ToString("F1") + " -> " + vPost.ToString("F1") + " m/s in one step, held at " + held.magnitude.ToString("F1") +
                             " (fastest car near " + partner.ToString("F1") + (by != null ? ", net " + by.NetId : "") + ")";
                SessionLog.Event("launch-held", g.E.NetId, by != null ? by.NetId : 0u, epoch: g.E.Epoch, result: g.Vehicle ? "vehicle" : "cargo", value: vPost, dx: vPre, dy: allowed);
                if (_launchLogs++ < 30)
                    Plugin.Log.LogWarning("launch held: " + LaunchLast + (g.E.Proxy ? (g.E.Physical ? ", a physical copy" : ", a copy") : g.E.CrashTaking ? ", taken for a crash" : "") +
                                          ", up " + v.y.ToString("F1") + " m/s, " + (g.Rb.position.y).ToString("F1") + " m");
            }
        }

        // ------------------------------------------------------------------ cargo of a copy simulated here

        public static long CopyCargoGhosts, CargoKeptInCarClaims;
        public static bool CopyCargoGhost = true;   // A/B: false = before (a physical copy's cargo copies collide with it)

        /// Per physics step, with the cargo scan (CargoNearTick): loose copies in or touching a car that is simulated here
        /// but not ours (a physical copy, a car taken for a crash) have no collisions. They are kinematic, where their
        /// owner has them: the car met them as a wall it couldn't move, inside itself.
        private static void CopyCargoScan()
        {
            if (!CopyCargoGhost || EntityPhysics.SimulatedCopies.Count == 0) return;
            foreach (var e in Placed())
            {
                if (!e.Proxy || e.Root == null || e.Root.car != null || !EntityCargoInteraction.LooseItem(e) || e.Held || e.Stored || e.Physical || e.CrashTaking || !EntityProxyPresentation.CargoBody(e)) continue;
                var irb = e.Root.GetComponent<Rigidbody>();
                if (irb == null || !irb.isKinematic) continue;
                var p = irb.position;
                foreach (var c in EntityPhysics.SimulatedCopies)
                {
                    if (c == e || c.Root == null || c.Root.car == null) continue;
                    var car = c.Root.car;
                    var b = CarLocalBounds(car);
                    float r = b.extents.magnitude + 2f;
                    if ((car.transform.position - p).sqrMagnitude > r * r) continue;
                    var lp = car.transform.InverseTransformPoint(p);
                    var lb = b; lb.Expand(2f * CargoGhostMarginM / Mathf.Max(0.01f, car.transform.lossyScale.x));
                    if (!lb.Contains(lp) && !EntityCargoInteraction.OverlapsCar(e, car, CargoGhostMarginM)) continue;
                    e.CargoGhostTick = _cargoTick;
                    if (!e.CargoGhost || e.GhostCar != c)
                    {
                        // where it lies in that car now, while the car still follows its owner: a claim with the car puts it back there
                        e.GhostCar = c; e.GhostLocal = lp; e.GhostLocalRot = Quaternion.Inverse(car.transform.rotation) * e.Root.transform.rotation;
                        if (!e.CargoGhost) { e.CargoGhost = true; ShowCarriedCollisions(e); CopyCargoGhosts++; }
                    }
                    break;
                }
            }
        }

        /// A claimed copy that was cargo of a car simulated here (CopyCargoScan): put where it lay in that car, moving with
        /// it. False: not such a copy (placed at its owner's newest pose).
        internal static bool CargoKeptInCar(Ent e)
        {
            var c = e.GhostCar;
            e.GhostCar = null;
            if (!e.CargoGhost || c == null || c.Root == null || c.Root.car == null || (c.Proxy && !c.Physical && !c.CrashTaking)) return false;
            var ct = c.Root.car.transform;
            var t = e.Root.transform;
            t.SetPositionAndRotation(ct.TransformPoint(e.GhostLocal), ct.rotation * e.GhostLocalRot);
            var rb = e.Root.GetComponent<Rigidbody>();
            if (rb != null) { rb.position = t.position; rb.rotation = t.rotation; }
            var crb = c.Root.car.RB;
            e.LastVel = crb != null && !crb.isKinematic ? crb.GetPointVelocity(t.position) : SaneVel(c);
            CargoKeptInCarClaims++;
            return true;
        }

        /// The car's ghosted cargo counts as in it (ClaimContents): the car moved in the crash, the copies stayed.
        private static bool GhostIn(Ent e, carscript car) => e.CargoGhost && e.GhostCar != null && e.GhostCar.Root != null && e.GhostCar.Root.car == car;

        // ------------------------------------------------------------------ copies moved by their bodies

        /// A kinematic copy driven farther in a step than its owner's speeds allow (CopySweepFactor x the sent speed plus
        /// CopySweepSlackMps) is put there, not driven there: driven, it sweeps through what is in its way with infinite
        /// mass, at the speed of a correction or a clock step. Before, only 50 m in a step (2,500 m/s) was put. A/B: false = before.
        public static bool CopySweepBound = true;
        public static float CopySweepFactor = 1.5f, CopySweepSlackMps = 15f;
        public static long CopySweepsPlaced;
        private static bool SweepTooFast(Ent e, Vector3 step, float dt)
        {
            if (!CopySweepBound || e.Ip == null) return false;
            float allowed = (e.Ip.SentSpeedNear() * CopySweepFactor + CopySweepSlackMps) * Mathf.Max(dt, 1e-4f);
            return step.sqrMagnitude > allowed * allowed;
        }

        // ------------------------------------------------------------------ rest snaps

        private static readonly Collider[] _snapHits = new Collider[32];
        /// A physical copy put at `target` would overlap a body simulated here (not itself; kinematic copies aside).
        internal static bool SnapIntoSimulated(Ent e, Vector3 target, Quaternion rot)
        {
            var rb = e.Root != null ? e.Root.GetComponent<Rigidbody>() : null;
            if (rb == null) return false;
            var own = e.Root.transform.root;
            var turn = rot * Quaternion.Inverse(rb.rotation);
            foreach (var c in e.Root.GetComponentsInChildren<Collider>())
            {
                if (c == null || !c.enabled || c.isTrigger || c is WheelCollider) continue;
                var b = c.bounds;
                int n = Physics.OverlapBoxNonAlloc(target + turn * (b.center - rb.position), b.extents * 0.9f, _snapHits, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    var h = _snapHits[i];
                    var hb = h != null ? h.attachedRigidbody : null;
                    if (hb == null || hb.isKinematic || h.transform.root == own || OwnBody(e, hb)) continue;
                    return true;
                }
            }
            return false;
        }

        /// One of the copy's own bodies: a part on a joint (made dynamic with it), any member of its group.
        private static bool OwnBody(Ent e, Rigidbody b)
        {
            if (e.JointBodies.Contains(b) || e.MadeKinematic.Contains(b)) return true;
            var r = b.transform.root;
            foreach (var it in e.Items) if (it != null && it.transform.root == r) return true;
            return false;
        }

        public static string LaunchStatus() =>
            "{\"on\":" + (LaunchGuardOn ? "true" : "false") + ",\"held\":" + LaunchesHeld + ",\"spinsHeld\":" + LaunchSpinsHeld + ",\"blastSkips\":" + LaunchBlastSkips +
            ",\"topMps\":" + LaunchTopMps.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + ",\"guarded\":" + _guarded.Count + ",\"cars\":" + _partners.Count +
            ",\"copyCargoGhosts\":" + CopyCargoGhosts + ",\"cargoKeptInCar\":" + CargoKeptInCarClaims + ",\"copySweepsPlaced\":" + CopySweepsPlaced +
            ",\"servoPathClamped\":" + EntityPhysics.ServoPathClamped + ",\"servoSpinClamped\":" + EntityPhysics.ServoSpinClamped + ",\"restSnapsDeferred\":" + EntityPhysics.RestSnapsDeferred +
            ",\"faults\":" + LaunchFaults + ",\"last\":" + Json.Str(LaunchLast) + "}";
    }
}
