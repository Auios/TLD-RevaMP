using System;
using UnityEngine;

namespace TLDRevamp.Net
{
    /// The launch guard's rule (Entities.LaunchGuard) in plain numbers: a body's velocity before and after one physics
    /// step and the fastest car near it decide what may remain of the step's change.
    public static class LaunchRules
    {
        /// True when the step gave more than minGain of speed and more than the fastest car near could (partner; a loose
        /// thing up to itemFactor times that) plus slack and a step of falling. `held` is then the velocity with only the
        /// share of the step's change that reaches `allowed`; otherwise it is `after`.
        public static bool Hold(Vector3 before, Vector3 after, float partner, bool vehicle, float minGain, float slack, float itemFactor, float fall,
                                out Vector3 held, out float allowed)
        {
            held = after;
            float vPre = before.magnitude, vPost = after.magnitude;
            allowed = Math.Max(vPre, (vehicle ? 1f : itemFactor) * partner) + slack + fall;
            if (!(vPost - vPre > minGain) || !(vPost > allowed)) return false;
            var dv = after - before;
            held = before + dv * ShrinkTo(before, dv, allowed);
            return true;
        }

        /// The share s of the change dv that brings the speed from |v0| to `to` (|v0 + s dv| = to), 0..1.
        public static float ShrinkTo(Vector3 v0, Vector3 dv, float to)
        {
            double a = (double)dv.x * dv.x + (double)dv.y * dv.y + (double)dv.z * dv.z;
            double b = 2.0 * ((double)v0.x * dv.x + (double)v0.y * dv.y + (double)v0.z * dv.z);
            double c = (double)v0.x * v0.x + (double)v0.y * v0.y + (double)v0.z * v0.z - (double)to * to;
            if (a < 1e-9 || c >= 0) return 0f;
            double s = (-b + Math.Sqrt(Math.Max(0.0, b * b - 4.0 * a * c))) / (2.0 * a);
            return (float)Math.Max(0.0, Math.Min(1.0, s));
        }
    }
}
