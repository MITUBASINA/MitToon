using System;
using MitToon.Editor;
using UnityEditor;
using UnityEngine;
using VRC.SDKBase.Editor.BuildPipeline;

namespace MitToon.VRC
{
    // Upload optimizer (MitToonBuildOptimizer) on the avatar copy that is uploaded. Runs after NDMF (-1025) has saved its
    // assets, so it also sees materials made by Modular Avatar / other build tools. Never blocks the upload.
    public class MitToonBuildOptimizeHook : IVRCSDKPreprocessAvatarCallback, IVRCSDKPostprocessAvatarCallback
    {
        public int callbackOrder => -1000;

        public bool OnPreprocessAvatar(GameObject avatarGameObject)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return true;
            try
            {
                MitToonBuildOptimizer.CleanTemp();
                var rep = MitToonBuildOptimizer.Process(avatarGameObject, MitToonBuildOptimizer.SaveTemp);
                Debug.Log("[MitToon] upload optimize: " + rep);
            }
            catch (Exception e) { Debug.LogException(e); }
            return true;
        }

        public void OnPostprocessAvatar()
        {
            try { MitToonBuildOptimizer.CleanTemp(); } catch (Exception e) { Debug.LogException(e); }
        }
    }
}
