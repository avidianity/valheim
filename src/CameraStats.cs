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

        internal static void Reset()
        {
            if (frames == 0) return;
            Diagnostics.Event(DiagEvent.CameraFrames, frames, (int)(elapsed * 1000000f / frames),
                (int)(longest * 1000000f), slow);
            Diagnostics.Event(DiagEvent.CameraClip, (int)(near * 1000), changes, lastHidden);
            Plugin.Log.LogInfo(string.Format(
                "First person: frames={0} avgMs={1:F2} peakMs={2:F2} over50ms={3} near={4:F3} clipChanges={5} hidden={6}",
                frames, elapsed * 1000f / frames, longest * 1000f, slow, near, changes, lastHidden));
            frames = slow = changes = 0;
            elapsed = longest = 0f;
        }
    }
}
