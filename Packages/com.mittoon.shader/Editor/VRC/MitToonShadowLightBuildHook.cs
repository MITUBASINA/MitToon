using UnityEngine;
using VRC.SDKBase.Editor.BuildPipeline;

namespace MitToon.VRC
{
    // The shadow light also lights the Default layer so the avatar shows its shadows in the editor (avatars sit on
    // Default there). VRChat moves the avatar to Player / PlayerLocal at runtime, so on upload the light is limited to
    // the avatar layers again and does not light the world.
    public class MitToonShadowLightBuildHook : IVRCSDKPreprocessAvatarCallback
    {
        const int AvatarLayers = (1 << 9) | (1 << 10) | (1 << 18);   // Player, PlayerLocal, MirrorReflection

        public int callbackOrder => 0;

        public bool OnPreprocessAvatar(GameObject avatarGameObject)
        {
            if (Application.isPlaying) return true;   // play mode emulators keep the editor layers
            foreach (var l in avatarGameObject.GetComponentsInChildren<Light>(true))
                if (MitToon.Editor.MitToonShadowLight.IsLight(l))
                {
                    MitToon.Editor.MitToonShadowLight.Migrate(l);   // a light of an earlier version gets the colour signature
                    l.cullingMask &= AvatarLayers;
                    FitRange(l, avatarGameObject);
                }
            return true;
        }

        // the range only has to reach the far end of the avatar (+ margin for poses): other players behind it then
        // neither take the extra light pass nor draw into the shadow map. Never made longer than set.
        static void FitRange(Light l, GameObject avatar)
        {
            Bounds b = default; bool any = false;
            foreach (var r in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                if (any) b.Encapsulate(r.bounds); else { b = r.bounds; any = true; }
            }
            if (!any) return;
            Vector3 p = l.transform.position, mn = b.min, mx = b.max;
            float far = 0;
            for (int i = 0; i < 8; i++)
            {
                var c = new Vector3((i & 1) != 0 ? mx.x : mn.x, (i & 2) != 0 ? mx.y : mn.y, (i & 4) != 0 ? mx.z : mn.z);
                far = Mathf.Max(far, Vector3.Distance(p, c));
            }
            float h = Mathf.Max(b.size.y, 0.5f);
            l.range = Mathf.Min(l.range, far + h * 0.35f);
        }
    }
}
