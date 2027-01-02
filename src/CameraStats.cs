using System;
using UnityEngine;

namespace ValheimQoL
{
    internal static class CameraStats
    {
        private static int frames, slow, changes, lastHidden;
        private static float elapsed, longest, near;

        internal static void Sample(Camera camera, int hidden)
        {
            if (!Plugin.CameraDiagnostics) return;
            float dt = Time.unscaledDeltaTime;
            float clip = camera.nearClipPlane;
            if (frames > 0 && !Mathf.Approximately(clip, near)) changes++;
            near = clip;
            lastHidden = hidden;
            frames++;
            elapsed += dt;
            longest = Mathf.Max(longest, dt);
            if (dt > 0.05f) slow++;
            if (elapsed >= 10f) Reset();
        }

        private static int Microseconds(double seconds)
        {
            if (!(seconds > 0d)) return 0;
            double us = seconds * 1000000d;
            return us >= int.MaxValue ? int.MaxValue : (int)Math.Min(int.MaxValue, (long)us);
        }

        internal static void Reset()
        {
            if (frames == 0) return;
            Diagnostics.Event(DiagEvent.CameraFrames, frames, Microseconds((double)elapsed / frames),
                Microseconds(longest), slow);
            Diagnostics.Event(DiagEvent.CameraClip, (int)Math.Round(Mathf.Clamp(near * 1000f, 0f, 1000000f)),
                changes, lastHidden);
            Plugin.Log.LogInfo(string.Format(
                "First person: frames={0} avgMs={1:F2} peakMs={2:F2} over50ms={3} near={4:F3} clipChanges={5} hidden={6}",
                frames, elapsed * 1000f / frames, longest * 1000f, slow, near, changes, lastHidden));
            frames = slow = changes = 0;
            elapsed = longest = 0f;
        }
    }
}
