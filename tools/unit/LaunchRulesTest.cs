using System;
using TLDRevamp.Net;
using UnityEngine;

/// The launch guard's rule (LaunchRules) and the owner's sent speed it and the physical-copy servo lean on
/// (PoseInterpolator.SentSpeedNear): a bump's real speeds stay, a launch out of one step is held to what the cars near
/// could have given.
static class LaunchRulesTest
{
    internal static void Run(Action<bool, string> check)
    {
        const float minGain = 10f, slack = 4f, itemFactor = 2f, fall = 0.2f;
        // a parked car rear-ended at 100 km/h: up to the rammer's speed is a crash, not a launch
        check(!LaunchRules.Hold(Vector3.zero, new Vector3(20f, 1f, 0f), 27.8f, true, minGain, slack, itemFactor, fall, out _, out _),
              "a parked car hit at 100 km/h keeps the 20 m/s the crash gave it");
        // the playtest: a friend's bump at 5 m/s, and the car leaves at 40 m/s, mostly up
        bool held = LaunchRules.Hold(Vector3.zero, new Vector3(3f, 40f, 0f), 5f, true, minGain, slack, itemFactor, fall, out var v, out float allowed);
        check(held && Math.Abs(v.magnitude - allowed) < 0.01f && allowed < 9.5f, "a 5 m/s bump that threw a car at 40 m/s is held at " + v.magnitude.ToString("F1") + " m/s");
        check(v.y > 0f && Math.Abs(v.x / v.y - 3f / 40f) < 1e-3f, "the held velocity keeps the step's direction");
        // small changes are never looked at, whatever the cars near do
        check(!LaunchRules.Hold(Vector3.zero, new Vector3(0f, 9f, 0f), 0f, true, minGain, slack, itemFactor, fall, out _, out _), "a step that gave less than 10 m/s is left alone");
        // a car already moving fast: its own speed counts
        check(!LaunchRules.Hold(new Vector3(30f, 0f, 0f), new Vector3(33f, 2f, 0f), 0f, true, minGain, slack, itemFactor, fall, out _, out _), "a car's own speed is no launch");
        // a can hit by a car at 20 m/s may leave at twice that, a car may not
        check(!LaunchRules.Hold(Vector3.zero, new Vector3(38f, 3f, 0f), 20f, false, minGain, slack, itemFactor, fall, out _, out _), "a light thing hit by a car may leave at twice its speed");
        check(LaunchRules.Hold(Vector3.zero, new Vector3(38f, 3f, 0f), 20f, true, minGain, slack, itemFactor, fall, out _, out _), "a car hit by a car may not");
        check(LaunchRules.ShrinkTo(new Vector3(5f, 0f, 0f), new Vector3(0f, 50f, 0f), 13f) > 0.23f && LaunchRules.ShrinkTo(new Vector3(5f, 0f, 0f), new Vector3(0f, 50f, 0f), 13f) < 0.25f, "the share solves |v0 + s dv| = to");
        check(LaunchRules.ShrinkTo(new Vector3(5f, 0f, 0f), Vector3.zero, 13f) == 0f && LaunchRules.ShrinkTo(new Vector3(20f, 0f, 0f), new Vector3(1f, 0f, 0f), 13f) == 0f, "no change, or already past it: nothing of the change");

        // the shown pose against the owner's sent speed: a correction blending out moves the shown pose much faster
        // than the object moves, the sent speed doesn't change with it
        var ip = new PoseInterpolator();
        double t = 0;
        for (int i = 0; i < 12; i++, t += 0.05)
            ip.Add(new PoseInterpolator.Sample { T = t, Pos = new Vector3d(10.0 * t, 0, 0), Rot = Quaternion.identity, Vel = new Vector3(10f, 0f, 0f) }, t + 0.01);
        double now = t + 0.01;
        ip.Evaluate(now, 0.02f, out var p0, out _);
        check(Math.Abs(ip.SentSpeedNear() - 10f) < 0.1f, "steady at 10 m/s, the sent speed near the shown time is " + ip.SentSpeedNear().ToString("F2"));
        ip.Absorb(new Vector3d(p0.x - 5, p0.y, p0.z), Quaternion.identity);   // shown 5 m behind: a correction to blend out
        ip.Evaluate(now + 0.02, 0.02f, out var p1, out _);
        ip.Evaluate(now + 0.04, 0.02f, out var p2, out _);
        double shown = Math.Abs(p2.x - p1.x) / 0.02;
        check(shown > 30.0 && Math.Abs(ip.SentSpeedNear() - 10f) < 0.1f, "a correction blending out moves the shown pose at " + shown.ToString("F0") + " m/s, the sent speed stays " + ip.SentSpeedNear().ToString("F1"));
        var one = new PoseInterpolator();
        one.Add(new PoseInterpolator.Sample { T = 1, Pos = new Vector3d(0, 0, 0), Rot = Quaternion.identity, Vel = new Vector3(0f, 0f, 7f) }, 1.01);
        check(Math.Abs(one.SentSpeedNear() - 7f) < 1e-4f && new PoseInterpolator().SentSpeedNear() == 0f, "one state: its speed; none: 0");
    }
}
