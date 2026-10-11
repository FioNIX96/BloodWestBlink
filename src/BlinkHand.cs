using System;
using System.Collections.Generic;
using BepInEx.Logging;
using Game.Realm;
using UnityEngine;

// A temporary additive pose on the game's own first-person left-arm skeleton.
// Every changed rotation is restored before the next game animation update.
internal sealed class BlinkHand
{
    readonly ManualLogSource log;
    PlayerCharacterHandItem item;
    Transform shoulder, elbow, wrist;
    readonly List<Transform> bones = new List<Transform>();
    readonly List<Quaternion> saved = new List<Quaternion>();
    readonly Dictionary<Transform, Quaternion> openFingers = new Dictionary<Transform, Quaternion>();
    SkinnedMeshRenderer mesh;
    bool previousOffscreen, applied;
    Vector3 fingerAxis = Vector3.right, palmAxis = Vector3.forward;
    readonly Dictionary<Transform, Vector3> curlAxes = new Dictionary<Transform, Vector3>();
    float weight, castAt = -100;
    float charge;
    public Transform Wrist => applied ? wrist : null;
    public float Glow => applied ? weight * (0.35f + charge * 0.65f) : 0;

    public BlinkHand(ManualLogSource logger) { log = logger; }
    public void Cast() { castAt = Time.time; }

    public void Restore()
    {
        if (!applied) return;
        for (int i = 0; i < bones.Count; i++) if (bones[i]) bones[i].localRotation = saved[i];
        if (mesh) mesh.updateWhenOffscreen = previousOffscreen;
        applied = false;
    }

    public void Reset()
    {
        Restore();
        weight = 0;
        charge = 0;
        castAt = -100;
        item = null;
        mesh = null;
        bones.Clear(); saved.Clear(); openFingers.Clear(); curlAxes.Clear();
        shoulder = elbow = wrist = null;
    }

    bool Bind(PlayerCharacterHandItem next)
    {
        Reset();
        item = next;
        if (!item || item.HandGeometry == null) return false;
        foreach (Renderer geometry in item.HandGeometry)
        {
            var skin = geometry as SkinnedMeshRenderer;
            if (!skin || !skin.sharedMesh) continue;
            Transform s = null, e = null, w = null;
            foreach (var bone in skin.bones)
            {
                if (!bone) continue;
                if (bone.name == "Shoulder_L" || bone.name == "arm_L") s = bone;
                if (bone.name == "Elbow_L" || bone.name == "forearm_L") e = bone;
                if (bone.name == "Wrist_L" || bone.name == "hand_L") w = bone;
            }
            if (!s || !e || !w) continue;
            mesh = skin; shoulder = s; elbow = e; wrist = w;
            var indices = new Dictionary<Transform, int>();
            var skinBones = skin.bones;
            var bindposes = skin.sharedMesh.bindposes;
            for (int i = 0; i < skinBones.Length; i++) if (skinBones[i]) indices[skinBones[i]] = i;
            // Infer the palm's coordinate frame from this mesh's bind pose.
            // Legacy dagger/bow rigs use different bone axes from the newer weapon rigs.
            Transform indexFinger = null, pinkyFinger = null, middleFinger = null;
            foreach (var bone in skinBones)
            {
                if (!bone) continue;
                string name = bone.name.ToLowerInvariant();
                if (!name.EndsWith("1_l")) continue;
                if (name.Contains("index")) indexFinger = bone;
                if (name.Contains("pinky")) pinkyFinger = bone;
                if (name.Contains("middle")) middleFinger = bone;
            }
            fingerAxis = Vector3.right; palmAxis = Vector3.forward;
            int wi = indices[w];
            if (indexFinger && pinkyFinger && middleFinger && bindposes.Length == skinBones.Length)
            {
                Matrix4x4 toWrist = bindposes[wi];
                Vector3 indexPos = (toWrist * bindposes[indices[indexFinger]].inverse).GetColumn(3);
                Vector3 pinkyPos = (toWrist * bindposes[indices[pinkyFinger]].inverse).GetColumn(3);
                Vector3 middlePos = (toWrist * bindposes[indices[middleFinger]].inverse).GetColumn(3);
                Vector3 normal = Vector3.Cross(middlePos.normalized, pinkyPos - indexPos).normalized;
                if (middlePos.sqrMagnitude > 0.00001f && normal.sqrMagnitude > 0.1f)
                { fingerAxis = middlePos.normalized; palmAxis = normal; }
            }
            foreach (var bone in skinBones)
            {
                if (!bone || bones.Contains(bone)) continue;
                bool finger = bone.name.EndsWith("_L", StringComparison.Ordinal) && bone.name.IndexOf("finger", StringComparison.OrdinalIgnoreCase) >= 0;
                if (bone != s && bone != e && bone != w && !finger) continue;
                bones.Add(bone); saved.Add(bone.localRotation);
                int parentIndex, index;
                if (finger && bone.parent && indices.TryGetValue(bone.parent, out parentIndex)
                    && indices.TryGetValue(bone, out index) && index < bindposes.Length && parentIndex < bindposes.Length)
                {
                    openFingers[bone] = (bindposes[parentIndex] * bindposes[index].inverse).rotation;
                    Vector3 bendAxis = Vector3.Cross(fingerAxis, palmAxis).normalized;
                    curlAxes[bone] = (bindposes[index] * bindposes[wi].inverse).MultiplyVector(bendAxis).normalized;
                }
            }
            log.LogInfo("Blink left hand bound: " + item.name + "; rig=" + s.name + "/" + e.name + "/" + w.name + "; finger joints=" + openFingers.Count);
            return true;
        }
        log.LogWarning("Blink gesture unavailable for this item (no supported left-arm mesh): " + item.name);
        return false;
    }

    public void Render(PlayerCharacter player, bool aiming, bool permitted)
    {
        Restore();
        if (!player || !permitted || !player.HandItem || !player.FieldHandCamera)
        { Reset(); return; }
        if (item != player.HandItem) Bind(player.HandItem);
        if (!mesh || !shoulder || !elbow || !wrist || !mesh.gameObject.activeInHierarchy) return;
        float sinceCast = Time.time - castAt;
        bool casting = sinceCast >= 0 && sinceCast < 0.42f;
        charge = Mathf.MoveTowards(charge, aiming || casting ? 1 : 0, Time.deltaTime * 2.8f);
        weight = Mathf.MoveTowards(weight, aiming || casting ? 1 : 0, Time.deltaTime / (aiming || casting ? 0.18f : 0.25f));
        if (weight <= 0) return;
        float blend = weight * weight * (3 - 2 * weight);
        for (int i = 0; i < bones.Count; i++) saved[i] = bones[i].localRotation;
        previousOffscreen = mesh.updateWhenOffscreen;
        mesh.updateWhenOffscreen = true;
        applied = true;
        try
        {
            Transform view = player.FieldHandCamera.transform;
            float pulse = casting ? Mathf.Sin(Mathf.Clamp01(sinceCast / 0.42f) * Mathf.PI) : 0;
            Vector3 desired = view.TransformPoint(new Vector3(-0.24f + pulse * 0.04f, -0.19f + pulse * 0.035f,
                0.47f - charge * 0.045f + pulse * 0.17f));
            desired += view.up * Mathf.Sin(Time.time * 2.1f) * 0.004f;
            SolveArm(desired, view.TransformPoint(new Vector3(-0.65f, -0.50f, 0.18f)));
            Vector3 fingers = (view.forward * 0.65f + view.up * 0.75f + view.right * 0.12f).normalized;
            Vector3 palm = (-view.forward + view.up * 0.65f).normalized;
            wrist.rotation = Quaternion.LookRotation(fingers, palm)
                * Quaternion.Inverse(Quaternion.LookRotation(fingerAxis, palmAxis));
            foreach (var pair in openFingers)
            {
                // Bind pose opens the fingers; a slight curl avoids a rigid flat hand.
                bool thumb = pair.Key.name.IndexOf("thumb", StringComparison.OrdinalIgnoreCase) >= 0;
                float closed = thumb ? 38 : pair.Key.name.Contains("1_L") ? 72 : 88;
                float squeeze = casting ? Mathf.Clamp01(sinceCast / 0.085f) : charge * 0.7f;
                float curl = Mathf.Lerp(thumb ? 0 : 8, closed, squeeze);
                pair.Key.localRotation = pair.Value * Quaternion.AngleAxis(curl, curlAxes[pair.Key]);
            }
            for (int i = 0; i < bones.Count; i++)
                bones[i].localRotation = Quaternion.Slerp(saved[i], bones[i].localRotation, blend);
        }
        catch (Exception ex) { Restore(); weight = 0; log.LogError("Blink hand pose: " + ex); }
    }

    void SolveArm(Vector3 target, Vector3 pole)
    {
        Vector3 root = shoulder.position;
        float upper = Vector3.Distance(root, elbow.position);
        float lower = Vector3.Distance(elbow.position, wrist.position);
        if (upper < 0.001f || lower < 0.001f) return;
        Vector3 direction = target - root;
        float distance = Mathf.Clamp(direction.magnitude, Mathf.Abs(upper - lower) + 0.001f, upper + lower - 0.001f);
        direction.Normalize();
        Vector3 bend = Vector3.ProjectOnPlane(pole - root, direction).normalized;
        if (bend.sqrMagnitude < 0.001f) return;
        float along = (upper * upper - lower * lower + distance * distance) / (2 * distance);
        float height = Mathf.Sqrt(Mathf.Max(0, upper * upper - along * along));
        Vector3 elbowTarget = root + direction * along + bend * height;
        shoulder.rotation = Quaternion.FromToRotation(elbow.position - root, elbowTarget - root) * shoulder.rotation;
        Vector3 wristTarget = root + direction * distance;
        elbow.rotation = Quaternion.FromToRotation(wrist.position - elbow.position, wristTarget - elbow.position) * elbow.rotation;
    }
}
